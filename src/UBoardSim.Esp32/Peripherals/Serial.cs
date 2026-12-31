// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp-periph/src/uart.rs, usb_serial_jtag.rs), Copyright (c) 2026 Joakim Eriksson, Alice, and
// Mattia Fiumara, MIT License.
// Reference: ESP32-C3 Technical Reference Manual, chapter 26 (UART Controller).

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// A UART: transmitted bytes go to the host at once (the transmitter reads as idle: its FIFO count is 0 and
/// TXFIFO_EMPTY and TX_DONE stay raised), and host bytes enter the 128-byte receive FIFO. RXFIFO_FULL is a level that
/// follows the FIFO count against the threshold, and RXFIFO_TOUT is raised while the FIFO holds bytes (with no idle
/// delay). The register map is the ESP32-S3's; the ESP32-S2 reaches it through an offset map, and its autobaud enable
/// is elsewhere (<see cref="AutobaudControl"/>).
/// <para>
/// With <see cref="Timed"/> (the ESP32-C3's and the ESP32-S3's), the UART works on its TX and RX lines in time instead.
/// Bytes written to the FIFO register wait in the transmit FIFO, of the size MEM_CONF gives, and go out one frame at a time on <see cref="TxLevel"/>: a
/// start bit, BIT_NUM + 5 data bits from the lowest, a parity bit with PARITY_EN (odd with PARITY set), and 1, 1.5, or
/// 2 stop bits (STOP_BIT_NUM 1, 2, 3), each bit lasting the clock CLK_CONF selects divided by SCLK_DIV_NUM + 1 and by
/// CLKDIV + CLKDIV_FRAG / 16 (TXD_INV inverts the line). <see cref="Transmit"/> receives each byte when its stop bit
/// ends. STATUS gives TXFIFO_CNT and the TXD and RXD levels; TXFIFO_EMPTY is raised while the transmit FIFO holds fewer
/// bytes than TXFIFO_EMPTY_THRHD, and TX_DONE when the last frame ends with the FIFO empty. The receiver takes a
/// falling edge on <see cref="RxLine"/> (inverted by RXD_INV, or the transmitter's line with LOOPBACK) as a start bit,
/// unless the line is low for less than RX_FILT's time or is high again by the start bit's middle, and samples each data bit in its middle: a parity mismatch raises
/// PARITY_ERR, a low stop bit raises FRM_ERR (or BRK_DET when the data bits were all 0 too), and the byte enters the
/// receive FIFO, where RXFIFO_FULL stays raised until the program clears it with fewer bytes left than its threshold. With RX_TOUT_EN, RXFIFO_TOUT is raised once the line has been idle for RX_TOUT_THRHD bit times after
/// a byte while the FIFO holds bytes. FSM_STATUS gives the transmitter's state (ST_UTX_OUT: 0 idle, 1 the start bit, 2
/// to 9 the data bits, 10 parity, 11 and 12 the stop bits) and the receiver's (ST_URX_OUT, numbered the same way),
/// which the ROM's uart_tx_wait_idle polls before a restart. The transmitter sends TXD_BRK's break after its last byte, and
/// waits for CTS with TX_FLOW_EN and for XON with SW_FLOW_CON_EN; RTS and the XON and XOFF it sends follow the receive FIFO;
/// AT_CMD_CHAR_DET finds a run of characters with silence around it; and AUTOBAUD_EN measures the line's shortest pulses. All
/// are as a Feather ESP32-S3 TFT showed (tools/measurements/s3_uart). RS485_CONF and IRDA_EN work as an ESP32-C3 and an ESP32-C6
/// showed (tools/measurements/c3_c6_rs485): with RS485_EN, DTR is high while the transmitter sends, for the driver's enable. Not
/// modeled: wakeup from sleep. The classic ESP32's UART (<see cref="Classic.ClassicUart"/>) is this one with its own registers.
/// </para>
/// </summary>
public class Uart : EspDevice
{
    /// <summary>The register and bit that enable baud rate detection: the ESP32-S3's CONF0 AUTOBAUD_EN (bit 27) by
    /// default; the ESP32-S2's is AUTOBAUD_EN (bit 0) of its AUTOBAUD register.</summary>
    public (uint Offset, uint Mask) AutobaudControl { get; init; } = (0x20, 1u << 27);

    /// <summary>The field of CONF1 that holds RXFIFO_FULL_THRHD: the ESP32-S3's bits 0 to 9 by default; the
    /// ESP32-S2's are bits 0 to 8, with TXFIFO_EMPTY_THRHD from bit 9.</summary>
    public uint ReceiveThresholdMask { get; init; } = 0x3FF;

    /// <summary>The bytes of a block of the memory the UARTs share.</summary>
    protected const int FifoBlock = 128;

    // MEM_CONF gives each FIFO a number of 128-byte blocks of the memory that the UARTs share.
    int FifoSize(int shift) => FifoBlock * (Timed ? Math.Max(1, (int)(ram.Read(0x60) >> shift) & 7) : 1);

    protected virtual int ReceiveFifoSize => FifoSize(1);
    protected virtual int TransmitFifoSize => FifoSize(4);

    /// <summary>Where this UART's transmit and receive FIFOs begin in the shared memory, which MEM_TX_STATUS and
    /// MEM_RX_STATUS tell; null leaves those registers as they are.</summary>
    public (uint Transmit, uint Receive)? Memory { get; init; }

    const uint RxFifoFull = 1u << 0;
    protected const uint TxFifoEmpty = 1u << 1;
    const uint ParityError = 1u << 2;
    const uint FrameError = 1u << 3;
    const uint RxFifoOverflow = 1u << 4;
    const uint BreakDetected = 1u << 7;
    const uint RxFifoTimeout = 1u << 8;
    const uint CtsChanged = 1u << 6;
    const uint XonReceived = 1u << 9;
    const uint XoffReceived = 1u << 10;
    const uint BreakSent = 1u << 12;
    const uint Clash = 1u << 17;
    const uint CommandDetected = 1u << 18;
    const uint TxDone = 1u << 14;

    /// <summary>WAKEUP: the receiver's edges woke the chip.</summary>
    public const uint Wakeup = 1u << 19;
    const uint TimedAlwaysRaised = 0;
    uint AlwaysRaised => Timed ? TimedAlwaysRaised : TxFifoEmpty | TxDone;
    const uint RxFifoReset = 1u << 17;
    const uint TxFifoReset = 1u << 18;
    const uint AutobaudRegisters = 0x28;

    /// <summary>Whether the UART shifts its frames on its lines in time (see the class summary); false sends each byte
    /// to the host at once.</summary>
    public bool Timed { get; init; }

    /// <summary>The APB clock's frequency, which <see cref="Tick"/> counts, for <see cref="Timed"/>; null for 80 MHz.
    /// </summary>
    public Func<double>? ApbHz { get; set; }

    /// <summary>The level of the RX input signal, for <see cref="Timed"/>; null reads an idle (high) line.</summary>
    public Func<bool>? RxLine { get; set; }

    /// <summary>The level of the CTS input signal, for <see cref="Timed"/>; null reads it high.</summary>
    public Func<bool>? CtsLine { get; set; }

    /// <summary>Called when the RTS line has changed its level, for <see cref="Timed"/>.</summary>
    public Action? RtsChanged { get; set; }

    /// <summary>Called when the DTR line has changed its level, with how long ago, in seconds, for <see cref="Timed"/>.</summary>
    public Action<double>? DtrChanged { get; set; }

    /// <summary>Whether something follows the edges of the TX line now, for <see cref="Timed"/>.</summary>
    public Func<bool>? TxWatched { get; set; }

    /// <summary>Called when the TX line may have changed its level, with how long ago, in seconds.</summary>
    public Action<double>? TxChanged { get; set; }

    public override ClockDomain? Clock => Timed ? ClockDomain.Apb : null;

    readonly Queue<byte> transmitFifo = new();
    // How far the program has written and the transmitter has read, for MEM_TX_STATUS.
    int transmitWritten, transmitRead;
    // The byte taken from the FIFO to follow the frame on the line, and the flow control character to send before it.
    byte? nextByte, control;
    // The transmitter holds the line low for a break, which follows the last frame.
    bool breaking, breakDue;
    // An XOFF received stops the transmitter.
    bool stopped;
    // APB ticks since the UART was made, at the end of the last Tick.
    ulong now;
    /// <summary>APB ticks since the UART was made, up to the moment being worked on.</summary>
    protected ulong Now
    {
        get => now;
        set => now = value;
    }

    // The frame on the TX line: its byte, when its start bit began, and its bit time in APB ticks.
    byte frameByte;
    ulong frameStart;
    double frameBitTicks;
    bool shifting;
    // The receiver: the line's level at the end of the last Tick, the frame being sampled, and when the line went idle
    // after the last byte.
    bool rxWasHigh = true, receiving;
    ulong rxStart;
    double rxBitTicks;
    int rxBitsSampled;
    uint rxShift;
    ulong? rxIdleSince;
    // When the line will have been idle for RX_IDLE_THRHD, for the bridge (see Received).
    ulong? bridgeIdleAt;

    readonly RegRam ram;
    /// <summary>The registers that hold what the program writes.</summary>
    protected RegRam Registers => ram;

    public Uart() : this(new RegRam())
    {
    }

    /// <summary>A UART whose registers are <paramref name="registers"/>, which have their reset values.</summary>
    protected Uart(RegRam registers) => ram = registers;

    // The receive FIFO is a ring: a byte that comes when it is full takes the place after the last, though the count and the
    // place to read stay as they are.
    byte[] received = new byte[FifoBlock];
    int receiveWritten, receiveRead, receiveCount;

    // The baud rate detection: the line's edges since AUTOBAUD_EN, of which the first two do not count, and the shortest times
    // in the UART's clock cycles, less 1, between them.
    protected virtual uint LongestPulse => 0xFFF;
    uint edges, shortestLow = 0xFFF, shortestHigh = 0xFFF, shortestRise = 0xFFF, shortestFall = 0xFFF;
    int edgesSeen;
    bool detected;
    ulong roseAt, fellAt;

    // The run of AT_CMD_CHAR now being received; null after a character that spoiled it, until the line is idle long enough.
    int? commandLength = 0;
    ulong? lastCharacterEnd;

    bool ctsWasHigh, rtsWasHigh = true, wantedXon, wantedXoff;

    protected override void Clear()
    {
        ram.ModuleReset();
        EmptyReceiver();
        EmptyTransmitter();
        edges = InterruptEnable = 0;
        edgesSeen = 0;
        detected = false;
        InterruptRaw = TxFifoEmpty;
        shifting = receiving = breaking = breakDue = stopped = wantedXon = wantedXoff = false;
        nextByte = control = null;
        commandLength = 0;
        lastCharacterEnd = null;
        rxWasHigh = true;
        rxIdleSince = bridgeIdleAt = null;
        receiverFreeAt = spaceUntil = 0;
        TxChanged?.Invoke(0);
        RefreshDtr(now);
        RefreshRts();
    }

    void EmptyReceiver() => receiveWritten = receiveRead = receiveCount = 0;

    void EmptyTransmitter()
    {
        transmitFifo.Clear();
        transmitWritten = transmitRead = 0;
    }

    /// <summary>RXFIFO_RST and TXFIFO_RST.</summary>
    protected virtual void ResetFifos(bool receiver, bool transmitter)
    {
        if (receiver) EmptyReceiver();
        if (transmitter) EmptyTransmitter();
    }

    /// <summary>Puts a byte in the receive FIFO.</summary>
    void Store(byte value)
    {
        int size = ReceiveFifoSize;
        if (size > received.Length) Array.Resize(ref received, size);
        received[receiveWritten % size] = value;
        receiveWritten = (receiveWritten + 1) % size;
        if (size > receiveCount) ++receiveCount;
        else InterruptRaw |= RxFifoOverflow;
        ReceiveCountChanged();
    }

    byte TakeOne()
    {
        if (0 == receiveCount) return 0;
        byte value = received[receiveRead % received.Length];
        receiveRead = (receiveRead + 1) % ReceiveFifoSize;
        --receiveCount;
        ReceiveCountChanged();
        return value;
    }

    /// <summary>The bytes in the receive FIFO, or its registers, have changed: RTS and the flow control characters follow.
    /// </summary>
    protected void ReceiveCountChanged()
    {
        RefreshRts();
        RefreshXonXoff();
    }

    uint Conf1 => ram.Read(0x24);

    /// <summary>RTSN: with RX_FLOW_EN high while the receive FIFO holds RX_FLOW_THRHD bytes or more, else SW_RTS's opposite.
    /// </summary>
    public bool RtsLevel
    {
        get
        {
            bool high = FlowThreshold is uint threshold ? receiveCount >= threshold : 0 == (Conf0 & (1u << 6));
            return high != (0 != (Conf0 & (1u << 23)));
        }
    }

    /// <summary>RX_FLOW_THRHD, with RX_FLOW_EN set, which is just below RX_TOUT_EN.</summary>
    protected virtual uint? FlowThreshold =>
        0 != (Conf1 & (1u << (2 * ThresholdBits + 2))) ? (ram.Read(0x60) >> 7) & ReceiveThresholdMask : null;

    void RefreshRts()
    {
        if (!Timed || RtsLevel == rtsWasHigh) return;
        rtsWasHigh = !rtsWasHigh;
        RtsChanged?.Invoke();
    }

    /// <summary>RS485_CONF.</summary>
    protected virtual uint Rs485 => ram.Read(0x4C);

    /// <summary>RS485_EN.</summary>
    protected bool Rs485On => 0 != (Rs485 & 1);

    // DL0_EN and DL1_EN: a bit at rest before each frame's start bit, and another stop bit. They work without RS485_EN too.
    int BitsBeforeFrame => (int)(Rs485 >> 1) & 1;
    int BitsAfterFrame => (int)(Rs485 >> 2) & 1;

    /// <summary>DTRN: SW_DTR's opposite, inverted by DTR_INV; with RS485_EN, high while the transmitter sends, whatever those two are.
    /// </summary>
    public bool DtrLevel => Rs485On ? shifting : (0 == (Conf0 & (1u << 7))) != (0 != (Conf0 & (1u << 24)));

    bool dtrWasHigh = true;

    void RefreshDtr(ulong end)
    {
        if (!Timed || DtrLevel == dtrWasHigh) return;
        dtrWasHigh = !dtrWasHigh;
        DtrChanged?.Invoke((end - now) / (ApbHz?.Invoke() ?? 80_000_000));
    }

    // With RS485_EN, a frame waits until the receiver has had its last stop bit's middle and a bit more, or 3 with RS485_RX_DLY_NUM. With
    // RS485RXBY_TX_EN it does not wait: a frame that starts while another comes in raises RS485_CLASH.
    ulong receiverFreeAt;
    bool SendsWhileReceiving => 0 != (Rs485 & 0x10);
    bool WaitsForReceiver => Rs485On && !SendsWhileReceiving && (receiving || now < receiverFreeAt);

    /// <summary>Whether the receiver hears nothing: while the transmitter sends with RS485_EN and not RS485TX_RX_EN, or with IrDA's
    /// transmitter on and not IRDA_DPLX.</summary>
    protected bool Deaf => (Rs485On && shifting && 0 == (Rs485 & 8)) || (IrdaOn && IrdaSends && 0 == (Conf0 & (1u << 9)));

    // CONF0's IRDA_EN and IRDA_TX_EN.
    bool IrdaOn => 0 != (Conf0 & (1u << 16));
    bool IrdaSends => 0 != (Conf0 & (1u << 10));

    // A 0 is a pulse from the 9th sixteenth of the bit on, 3 sixteenths long, or 4 with IRDA_WCTL.
    const double PulseStart = 9 / 16.0;
    double PulseEnd => (0 != (Conf0 & (1u << 11)) ? 13 : 12) / 16.0;

    // The receiver takes a pulse's start, a rise or with IRDA_RX_INV a fall, for a bit's time of 0.
    bool wasMark;
    ulong spaceUntil;

    bool DecodePulse(bool high)
    {
        bool mark = high != (0 != (Conf0 & (1u << 13)));
        if (mark && !wasMark) spaceUntil = now + (ulong)BitTicks;
        wasMark = mark;
        return now >= spaceUntil;
    }

    protected bool CtsLevel => (CtsLine?.Invoke() ?? true) != (0 != (Conf0 & (1u << 20)));

    // FLOW_CONF: SW_FLOW_CON_EN, XONOFF_DEL, FORCE_XON, FORCE_XOFF.
    uint FlowControl => ram.Read(0x34);
    protected bool SoftwareFlow => 0 != (FlowControl & 1);

    /// <summary>XON_THRESHOLD and XON_CHAR, and XOFF_THRESHOLD and XOFF_CHAR.</summary>
    protected virtual (uint Threshold, byte Character) Xon => FlowCharacter(ram.Read(0x40));
    protected virtual (uint Threshold, byte Character) Xoff => FlowCharacter(ram.Read(0x3C));

    (uint, byte) FlowCharacter(uint register) => (register & ReceiveThresholdMask, (byte)(register >> ThresholdBits));

    /// <summary>Sends a flow control character before the bytes that wait in the FIFO.</summary>
    protected void SendControl(byte character) => control = character;

    // An XON goes out when the receive FIFO comes to hold fewer than XON_THRESHOLD bytes, and an XOFF when it comes to hold more
    // than XOFF_THRESHOLD.
    void RefreshXonXoff()
    {
        if (!Timed) return;
        var (xon, xoff) = (Xon, Xoff);
        bool wantsXon = SoftwareFlow && receiveCount < xon.Threshold, wantsXoff = SoftwareFlow && receiveCount > xoff.Threshold;
        if (wantsXon && !wantedXon) SendControl(xon.Character);
        if (wantsXoff && !wantedXoff) SendControl(xoff.Character);
        (wantedXon, wantedXoff) = (wantsXon, wantsXoff);
    }

    bool TransmitterHeld => (0 != (Conf0 & (1u << 15)) && CtsLevel)
        || (SoftwareFlow && (0 != (FlowControl & 8) || (stopped && 0 == (FlowControl & 4))));

    void TakeNextByte()
    {
        if (null != nextByte || 0 == transmitFifo.Count || TransmitterHeld) return;
        nextByte = transmitFifo.Dequeue();
        transmitRead = (transmitRead + 1) % TransmitFifoSize;
        RefreshTransmit();
        TransmitRoomMade?.Invoke();
    }

    void Queue(byte value)
    {
        transmitFifo.Enqueue(value);
        transmitWritten = (transmitWritten + 1) % TransmitFifoSize;
    }

    /// <summary>Starts what the transmitter sends next; false if there is nothing, or flow control holds it.</summary>
    bool StartFrame()
    {
        if (control is byte character)
        {
            control = null;
            frameByte = character;
        }
        else
        {
            TakeNextByte();
            if (nextByte is byte next)
            {
                if (TransmitterHeld || WaitsForReceiver) return false;
                if (Rs485On && receiving) InterruptRaw |= Clash;
                nextByte = null;
                frameByte = next;
                breakDue = true;
            }
            else
            {
                if (!breakDue || 0 == (Conf0 & (1u << 8)) || 0 < transmitFifo.Count) return false;
                breaking = true;
                breakDue = false;
            }
        }
        frameBitTicks = BitTicks;
        frameStart = now + (breaking ? 0 : (ulong)(BitsBeforeFrame * frameBitTicks));
        shifting = true;
        nextEdge = 0;
        return true;
    }

    // The bits of the frame after which the transmitter takes the byte that follows it (measured between 3 and 5.5).
    const double BitsBeforeNextByte = 4;

    /// <summary>The bits the transmitter is busy with: a frame's, or TX_BRK_NUM of a break.</summary>
    double FrameBits => breaking ? BreakBits : BitsBeforeStop + StopBits;

    /// <summary>TX_BRK_NUM.</summary>
    protected virtual uint BreakBits => ram.Read(0x44) & 0xFF;

    /// <summary>The bytes the program has sent, in order.</summary>
    public readonly List<byte> Transmitted = [];

    public uint InterruptRaw = TxFifoEmpty | TxDone;
    public uint InterruptEnable;

    /// <summary>Called with each byte the program sends.</summary>
    public Action<byte>? Transmit;

    /// <summary>Called with (lineBreak, idle) for a bridge that takes the received bytes: after the host has sent bytes
    /// or a break, and with <see cref="Timed"/> after each byte from the line (idle false) and once the line has then been
    /// idle for RX_IDLE_THRHD (idle true).</summary>
    public Action<bool, bool>? Received;

    /// <summary>Sends a byte, as a write to the FIFO register does: at once, or with <see cref="Timed"/> into the
    /// transmit FIFO (a full FIFO drops it).</summary>
    public void Send(byte value)
    {
        if (Timed)
        {
            if (TransmitFifoSize > transmitFifo.Count) Queue(value);
            RefreshTransmit();
            return;
        }
        Transmitted.Add(value);
        Transmit?.Invoke(value);
    }

    /// <summary>The bytes that the transmit FIFO has room for.</summary>
    public int TransmitRoom => Timed ? Math.Max(0, TransmitFifoSize - transmitFifo.Count) : 4096;

    /// <summary>Called when the transmitter has taken a byte from its FIFO.</summary>
    public Action? TransmitRoomMade;

    /// <summary>Sends bytes a DMA bridge feeds as the transmit FIFO drains: with <see cref="Timed"/> all of them queue,
    /// and go out one after another.</summary>
    public void SendStream(ReadOnlySpan<byte> bytes)
    {
        foreach (byte value in bytes)
        {
            if (Timed) Queue(value);
            else Send(value);
        }
    }

    protected uint Conf0 => ram.Read(0x20);

    /// <summary>BIT_NUM + 5 data bits.</summary>
    int DataBits => (int)((Conf0 >> 2) & 3) + 5;

    bool ParityEnabled => 0 != (Conf0 & 2);

    /// <summary>The bits of a frame before its stop bits: start, data, parity.</summary>
    protected int BitsBeforeStop => 1 + DataBits + (ParityEnabled ? 1 : 0);

    /// <summary>STOP_BIT_NUM 1, 2, 3: 1, 1.5, or 2 stop bits.</summary>
    double SetStopBits => ((Conf0 >> 4) & 3) switch { 2 => 1.5, 3 => 2, _ => 1 };

    /// <summary>The stop bits the transmitter sends.</summary>
    double StopBits => SetStopBits + BitsAfterFrame;

    /// <summary>The parity bit of <paramref name="value"/>'s data bits: even parity, or odd with PARITY set.</summary>
    bool ParityBit(uint value) => (0 != (System.Numerics.BitOperations.PopCount(value & ((1u << DataBits) - 1)) & 1)) != (0 != (Conf0 & 1));

    /// <summary>One bit time in APB ticks: the cycles per bit of the clock CLK_CONF selects (SCLK_SEL 1 APB, 2 the 17.5
    /// MHz RC clock, 3 the 40 MHz crystal), converted to APB ticks.</summary>
    public double BitTicks
    {
        get
        {
            uint divider = ram.Read(0x14);
            double apb = ApbHz?.Invoke() ?? 80_000_000;
            var (source, prescaler) = ClockSource(apb);
            double divisor = (divider & DividerMask) + ((divider >> 20) & 0xF) / 16.0;
            if (0 >= divisor) return apb / 115_200;
            return divisor * prescaler * apb / source;
        }
    }

    /// <summary>CLKDIV's bits.</summary>
    protected virtual uint DividerMask => 0xFFF;

    /// <summary>The frequency of the clock the registers select, with the APB clock's at <paramref name="apb"/>, and what divides
    /// it before CLKDIV does.</summary>
    protected virtual (double Hz, uint Prescaler) ClockSource(double apb)
    {
        uint clock = ram.Read(0x78);
        return (((clock >> 20) & 3) switch { 2 => 17_500_000, 3 => 40_000_000, _ => apb }, ((clock >> 12) & 255) + 1);
    }

    /// <summary>The TX line's level (with TXD_INV), for <see cref="Timed"/>: high while idle, else the bit of the frame
    /// being sent.</summary>
    public bool TxLevel => (IrdaOn ? PulseLevel() != (0 != (Conf0 & (1u << 12))) : FrameLevel()) != (0 != (Conf0 & (1u << 22)));

    bool PulseLevel() => IrdaSends && !FrameLevel() && FramePosition % 1 is var part && PulseStart <= part && PulseEnd > part;

    // The bits of the frame that have passed; below 0 before its start bit.
    double FramePosition => now < frameStart ? -1 : (now - frameStart) / frameBitTicks;

    // The position in the frame of the nth place where the line can change: each bit's start, or each IrDA pulse's start and end.
    double EdgePosition(int n) => !IrdaOn ? n : (n >> 1) + (0 == (n & 1) ? PulseStart : PulseEnd);

    /// <summary>Reports the edges of the frame being sent up to <paramref name="until"/>, for a stretch of time that ends at
    /// <paramref name="end"/>.</summary>
    void ReportBits(ulong until, ulong end)
    {
        while (shifting && !breaking && EdgePosition(nextEdge) is var edge && BitsBeforeStop + StopBits >= edge)
        {
            ulong at = frameStart + (ulong)Math.Ceiling(edge * frameBitTicks);
            if (at > until) return;
            ++nextEdge;
            now = at;
            ReportTx(end);
        }
    }

    /// <summary>The TX line may have changed its level at <see cref="Now"/>, in a stretch of time that ends at <paramref name="end"/>.
    /// </summary>
    protected virtual void ReportTx(ulong end) => TxChanged?.Invoke((end - now) / (ApbHz?.Invoke() ?? 80_000_000));

    // The next place of the frame to report.
    int nextEdge;

    bool FrameLevel()
    {
        if (!shifting) return true;
        if (breaking) return false;
        if (now < frameStart) return true;
        int bit = (int)FramePosition;
        if (0 == bit) return false;
        if (DataBits >= bit) return 0 != ((frameByte >> (bit - 1)) & 1);
        if (ParityEnabled && DataBits + 1 == bit) return ParityBit(frameByte);
        return true;
    }

    /// <summary>A frame state machine's state for bit <paramref name="bit"/> of a frame (0 the start bit): 1, 2 to 9 for
    /// the data bits, 10 for parity, 11 and 12 for the stop bits.</summary>
    uint FrameState(int bit) => 0 == bit ? 1u : DataBits >= bit ? 1u + (uint)bit : ParityEnabled && DataBits + 1 == bit ? 10u
        : BitsBeforeStop == bit ? 11u : 12u;

    /// <summary>FSM_STATUS: ST_UTX_OUT in bits 4 to 7, ST_URX_OUT in bits 0 to 3.</summary>
    protected uint MachineStates
    {
        get
        {
            uint transmitter = shifting ? FrameState(Math.Max(0, (int)FramePosition)) : 0 < transmitFifo.Count ? 1u : 0u;
            uint receiver = receiving ? FrameState(Math.Max(0, rxBitsSampled - 1)) : 0u;
            return transmitter << 4 | receiver;
        }
    }

    /// <summary>LOOPBACK: the receiver hears the transmitter's line.</summary>
    protected bool Loopback => 0 != (Conf0 & (1u << 14));

    protected virtual bool RxLevel => Deaf || (Loopback ? TxLevel : (RxLine?.Invoke() ?? true) != (0 != (Conf0 & (1u << 19))));

    /// <summary>TXFIFO_EMPTY_THRHD: the bits of CONF1 above RXFIFO_FULL_THRHD.</summary>
    protected virtual int TransmitThreshold => (int)((ram.Read(0x24) >> ThresholdBits) & ReceiveThresholdMask);

    protected virtual void RefreshTransmit()
    {
        if (Timed && transmitFifo.Count < TransmitThreshold) InterruptRaw |= TxFifoEmpty;
    }

    /// <summary>The width of the FIFO threshold fields: 10 bits on the ESP32-S3, 9 on the ESP32-C3.</summary>
    int ThresholdBits => System.Numerics.BitOperations.PopCount(ReceiveThresholdMask);

    /// <summary>RX_TOUT_THRHD bit times, with RX_TOUT_EN set. Both sit above threshold fields: RX_TOUT_EN is CONF1 bit
    /// 23 on the ESP32-S3 and 21 on the ESP32-C3, and RX_TOUT_THRHD starts at MEM_CONF bit 17 and 16.</summary>
    protected virtual double? TimeoutBits => 0 != (ram.Read(0x24) & (1u << (2 * ThresholdBits + 3)))
        ? (int)((ram.Read(0x60) >> (ThresholdBits + 7)) & 0x3FF) : null;

    public override void Tick(ulong ticks)
    {
        if (!Timed) return;
        if (Loopback && (Transmitting || receiving))
        {
            // The receiver follows the transmitter's edges however long the chip's round was.
            ulong step = Math.Max(1, (ulong)(BitTicks / 4));
            for (; step < ticks; ticks -= step) Advance(step);
        }
        Advance(ticks);
    }

    void Advance(ulong ticks)
    {
        ulong start = now, end = now + ticks;
        FollowCts();
        TransmitThrough(end);
        // The line holds one level for the interval (the pins change between the chip's rounds).
        now = start;
        ReceiveInterval(start, end, IrdaOn ? DecodePulse(RxLevel) : RxLevel);
        ReceiveSilence(end);
        now = end;
    }

    /// <summary>CTS_CHG for a change of the CTS line since it was last asked for.</summary>
    protected void FollowCts()
    {
        if (CtsLevel == ctsWasHigh) return;
        ctsWasHigh = !ctsWasHigh;
        InterruptRaw |= CtsChanged;
    }

    /// <summary>The transmitter sends a frame, or has something to send.</summary>
    protected bool Transmitting => shifting || null != nextByte || null != control || 0 < transmitFifo.Count;

    /// <summary>Whether something follows the edges of the frames being sent.</summary>
    protected virtual bool FollowsTx => true == TxWatched?.Invoke();

    /// <summary>The transmitter's work up to <paramref name="end"/>, where <see cref="Now"/> is then.</summary>
    protected void TransmitThrough(ulong end)
    {
        bool watched = Transmitting && FollowsTx;
        // The transmitter: frames that end in this interval leave the FIFO, and the next one starts.
        while (true)
        {
            if (!shifting)
            {
                bool started = StartFrame();
                RefreshDtr(end);
                if (!started) break;
                if (watched && breaking) ReportTx(end);
            }
            ulong frameEnd = frameStart + (ulong)Math.Ceiling(FrameBits * frameBitTicks);
            if (watched) ReportBits(Math.Min(end, frameEnd), end);
            if (!breaking && end >= frameStart + (ulong)(BitsBeforeNextByte * frameBitTicks)) TakeNextByte();
            if (frameEnd > end) break;
            shifting = false;
            now = Math.Max(now, frameEnd);
            if (watched) ReportTx(end);
            if (breaking)
            {
                breaking = false;
                InterruptRaw |= BreakSent;
                continue;
            }
            Transmitted.Add(frameByte);
            Transmit?.Invoke(frameByte);
            if (0 == transmitFifo.Count && null == nextByte) InterruptRaw |= TxDone;
        }
        now = end;
    }

    /// <summary>The receiver's work between two times through which its line keeps one level.</summary>
    protected void ReceiveInterval(ulong start, ulong end, bool high)
    {
        now = start;
        if (high != rxWasHigh && AutobaudOn) MeasureEdge(high);
        if (receiving && high && !startSeen)
        {
            startSeen = true;
            if (now - rxStart < ShortestStart) receiving = false;
        }
        if (!receiving && !high && rxWasHigh)
        {
            receiving = true;
            rxStart = now;
            rxBitTicks = BitTicks;
            rxBitsSampled = 0;
            rxShift = 0;
            rxIdleSince = null;
            startSeen = false;
        }
        while (receiving)
        {
            ulong sampleAt = rxStart + (ulong)((rxBitsSampled + 0.5) * rxBitTicks);
            if (sampleAt >= end) break;
            Sample(high, sampleAt);
        }
        rxWasHigh = high;
        now = end;
    }

    /// <summary>Whether the receiver has yet to see that its line is at <paramref name="high"/>.</summary>
    protected bool EdgeWaits(bool high) => high != rxWasHigh;

    /// <summary>The shortest times between two rises and between two falls, once the baud rate detection has begun.</summary>
    protected (uint Rises, uint Falls)? ShortestPeriods => detected ? (shortestRise, shortestFall) : null;

    /// <summary>Whether the receiver, on a line at <paramref name="high"/>, waits for nothing but an edge.</summary>
    protected bool ReceiverAtRest(bool high) => !receiving && high == rxWasHigh && null == CommandEnds && null == bridgeIdleAt
        && (null == rxIdleSince || 0 == receiveCount || null == TimeoutBits);

    /// <summary>RX_FILT: GLITCH_FILT_EN, and the clock cycles below which a low pulse is no start bit, in APB ticks.</summary>
    protected virtual double ShortestStart => ram.Read(0x18) is var filter && 0 != (filter & 0x100) ? (filter & 0xFF) * ClockTicks : 0;

    /// <summary>What the receiver finds in the line's silence up to <paramref name="end"/>: the end of an AT command, and
    /// RXFIFO_TOUT.</summary>
    protected void ReceiveSilence(ulong end)
    {
        if (CommandEnds is ulong silence && !receiving && end >= silence)
        {
            commandLength = null;
            InterruptRaw |= CommandDetected;
        }
        if (TimeoutBits is double bits && rxIdleSince is ulong idle && 0 < receiveCount &&
            end >= idle + (ulong)(bits * rxBitTicks))
        {
            InterruptRaw |= RxFifoTimeout;
            rxIdleSince = null;
        }
        if (bridgeIdleAt is ulong idleAt && !receiving && end >= idleAt)
        {
            bridgeIdleAt = null;
            Received?.Invoke(false, true);
        }
    }

    bool startSeen; // the line has been high again since the start bit began

    /// <summary>A cycle of the UART's clock, which CLKDIV divides, in APB ticks.</summary>
    double ClockTicks
    {
        get
        {
            double apb = ApbHz?.Invoke() ?? 80_000_000;
            var (source, prescaler) = ClockSource(apb);
            return prescaler * apb / source;
        }
    }

    /// <summary>The baud rate detection takes an edge of the line, at <see cref="Now"/>.</summary>
    protected virtual void MeasureEdge(bool rising) => MeasureEdge(rising, now);

    protected void MeasureEdge(bool rising, ulong at)
    {
        if (0 == edgesSeen)
        {
            detected = true;
            edges = 0;
            shortestLow = shortestHigh = shortestRise = shortestFall = LongestPulse;
        }
        ++edgesSeen;
        if (2 < edgesSeen) edges = Math.Min(0x3FF, edges + 1);
        // The pulses count from the third edge on: that edge is the first after which one is measured.
        uint Shortest(uint shortest, ulong since, int edgesApart) => 2 >= edgesSeen - edgesApart ? shortest
            : Math.Min(shortest, (uint)Math.Clamp(Math.Round((at - since) / ClockTicks) - 1, 0, LongestPulse));
        if (rising)
        {
            shortestLow = Shortest(shortestLow, fellAt, 1);
            shortestRise = Shortest(shortestRise, roseAt, 2);
            roseAt = at;
        }
        else
        {
            shortestHigh = Shortest(shortestHigh, roseAt, 1);
            shortestFall = Shortest(shortestFall, fellAt, 2);
            fellAt = at;
        }
    }

    // AT_CMD_PRECNT, POSTCNT, and GAPTOUT, in bit times.
    ulong CommandTicks(uint offset) => (ulong)((ram.Read(offset) & 0xFFFF) * rxBitTicks);

    /// <summary>The silence an AT command has before it, after it, and at most between its characters, in APB ticks.</summary>
    protected virtual ulong CommandPrecedingSilence => CommandTicks(0x50);
    protected virtual ulong CommandFollowingSilence => CommandTicks(0x54);
    protected virtual ulong CommandLongestGap => CommandTicks(0x58);

    /// <summary>AT_CMD_CHAR, and in bits 8 to 15 how many of the character make the command.</summary>
    protected virtual uint Command => ram.Read(0x5C);

    int CommandCharacters => (int)(Command >> 8) & 0xFF;

    /// <summary>When the silence after a whole command will have lasted long enough.</summary>
    ulong? CommandEnds => 0 < CommandCharacters && commandLength == CommandCharacters && lastCharacterEnd is ulong last ? last + CommandFollowingSilence : null;

    void FollowCommand(byte value, ulong at)
    {
        ulong silence = lastCharacterEnd is ulong last ? rxStart - Math.Min(rxStart, last) : ulong.MaxValue;
        lastCharacterEnd = at;
        if ((byte)Command != value) commandLength = null;
        else if (silence >= CommandPrecedingSilence) commandLength = 1;
        else if (0 < commandLength && silence <= CommandLongestGap) ++commandLength;
        else commandLength = null;
    }

    void Sample(bool high, ulong at)
    {
        int bit = rxBitsSampled++;
        if (0 == bit)
        {
            // A line high again by the middle of the start bit began no frame.
            if (high) receiving = false;
            return;
        }
        if (DataBits >= bit)
        {
            if (high) rxShift |= 1u << (bit - 1);
            return;
        }
        if (ParityEnabled && DataBits + 1 == bit)
        {
            if (high != ParityBit(rxShift)) InterruptRaw |= ParityError;
            return;
        }
        // The stop bit.
        receiving = false;
        receiverFreeAt = at + (ulong)((SetStopBits + (0 != (Rs485 & 0x20) ? 2 : 0)) * rxBitTicks);
        bool lineBreak = !high && 0 == rxShift;
        if (!high) InterruptRaw |= lineBreak ? BreakDetected : FrameError;
        byte value = (byte)rxShift;
        FollowCommand(value, at);
        bool xon = SoftwareFlow && Xon.Character == value, xoff = SoftwareFlow && Xoff.Character == value;
        if (xon || xoff)
        {
            stopped = xoff;
            InterruptRaw |= xoff ? XoffReceived : XonReceived;
        }
        if (!(xon || xoff) || 0 == (FlowControl & 2)) Store(value);
        rxIdleSince = at;
        if (receiveCount >= Threshold) InterruptRaw |= RxFifoFull;
        if (null == Received) return;
        // IDLE_CONF's RX_IDLE_THRHD, in bit times.
        bridgeIdleAt = at + (ulong)((ram.Read(0x48) & 0x3FF) * rxBitTicks);
        Received(lineBreak, false);
    }

    public override ulong? NextDeadline
    {
        get
        {
            if (!Timed) return null;
            ulong? best = null;
            void Consider(ulong at) => best = Math.Min(best ?? ulong.MaxValue, Math.Max(1, at > now ? at - now : 1));
            if (shifting && now < frameStart) Consider(frameStart);
            else if (shifting)
            {
                Consider(frameStart + (ulong)Math.Ceiling((breaking ? FrameBits : NextTransmitBit) * frameBitTicks));
            }
            else if (null != control || ((0 < transmitFifo.Count || null != nextByte) && !TransmitterHeld))
            {
                // The receiver's own moments follow below.
                if (!WaitsForReceiver) Consider(now + 1);
                else if (!receiving) Consider(receiverFreeAt);
            }
            if (IrdaOn && spaceUntil > now) Consider(spaceUntil);
            if (CommandEnds is ulong silence && !receiving) Consider(silence);
            if (receiving) Consider(rxStart + (ulong)((NextSample + 0.5) * rxBitTicks) + 1);
            if (TimeoutBits is double bits && rxIdleSince is ulong idle && 0 < receiveCount) Consider(idle + (ulong)(bits * rxBitTicks));
            if (bridgeIdleAt is ulong idleAt && !receiving) Consider(idleAt);
            return best;
        }
    }

    /// <summary>The bit of the frame being sent whose end is the next moment that matters.</summary>
    protected virtual double NextTransmitBit
    {
        get
        {
            double position = FramePosition, bit = Math.Floor(position);
            if (!IrdaOn) return bit + 1;
            return position < bit + PulseStart ? bit + PulseStart : position < bit + PulseEnd ? bit + PulseEnd : bit + 1;
        }
    }

    /// <summary>The whole bits of the frame being sent that have passed.</summary>
    protected ulong SentBits => (ulong)Math.Max(0, FramePosition);

    /// <summary>The bits a frame being sent has with its stop bits, and those after which the byte that follows it leaves the
    /// FIFO.</summary>
    protected double BitsInFrame => BitsBeforeStop + StopBits;
    protected double? BitsToNextByte => null == nextByte && 0 < transmitFifo.Count && BitsBeforeNextByte > SentBits ? BitsBeforeNextByte : null;

    /// <summary>The bit of the frame being received whose sample is the next moment that matters.</summary>
    protected virtual int NextSample => rxBitsSampled;

    /// <summary>The bytes in the receive and transmit FIFOs.</summary>
    public int Pending => receiveCount;
    protected int TransmitPending => transmitFifo.Count;

    /// <summary>The places in the FIFOs to write and to read next.</summary>
    protected (int Written, int Read) ReceivePlaces => (receiveWritten, receiveRead);
    protected (int Written, int Read) TransmitPlaces => (transmitWritten, transmitRead);

    /// <summary>Whether no byte is on its way and the last one's idle time is over.</summary>
    public bool LineIdle => !receiving && null == bridgeIdleAt;

    /// <summary>Takes all the bytes in the receive FIFO.</summary>
    public byte[] TakeReceived()
    {
        var bytes = new byte[receiveCount];
        for (int n = 0; bytes.Length > n; ++n) bytes[n] = TakeOne();
        InterruptRaw &= ~(RxFifoFull | RxFifoTimeout);
        return bytes;
    }

    /// <summary>The host holds the line low for longer than a frame: BRK_DET.</summary>
    public void HostBreak()
    {
        InterruptRaw |= BreakDetected;
        Received?.Invoke(true, true);
    }

    /// <summary>Bytes from the host into the receive FIFO; what does not fit is dropped and flagged RXFIFO_OVF.</summary>
    public virtual void HostInput(ReadOnlySpan<byte> data)
    {
        if (AutobaudOn)
        {
            // The host's bytes do not come on the line: they are taken as sent at 115200 baud.
            if (!detected) edges = 0;
            detected = true;
            shortestLow = shortestHigh = AutobaudPulse;
            shortestRise = shortestFall = Math.Min(LongestPulse, 2 * AutobaudPulse + 1);
            edges = Math.Min(0x3FF, edges + 9 * (uint)data.Length);
        }
        foreach (byte b in data)
        {
            if (ReceiveFifoSize <= receiveCount)
            {
                InterruptRaw |= RxFifoOverflow;
                break;
            }
            Store(b);
        }
        if (Timed && 0 < data.Length)
        {
            rxBitTicks = BitTicks;
            rxIdleSince = now;
        }
        RefreshReceive();
        Received?.Invoke(false, true);
    }

    bool AutobaudOn => 0 != (ram.Read(AutobaudControl.Offset) & AutobaudControl.Mask);

    protected virtual int Threshold => Math.Max(1, (int)(ram.Read(0x24) & ReceiveThresholdMask));

    void RefreshReceive()
    {
        if (receiveCount >= Threshold) InterruptRaw |= RxFifoFull;
        // Timed, RXFIFO_TOUT waits for the line to be idle (see Tick).
        if (!Timed && 0 != receiveCount) InterruptRaw |= RxFifoTimeout;
    }

    /// <summary>One bit time at 115200 baud in UART core-clock cycles, less one, for the ROM's baud rate detection.
    /// </summary>
    uint AutobaudPulse
    {
        get
        {
            uint clock = ram.Read(0x78);
            uint source = ((clock >> 20) & 3) switch { 2 => 17_500_000u, 3 => 40_000_000u, _ => 80_000_000u };
            uint core = source / (((clock >> 12) & 255) + 1);
            return Math.Min(0xFFF, Math.Max(1, core / 115_200) - 1);
        }
    }

    /// <summary>
    /// The time one 10-bit character takes at the programmed baud rate: the clock CLK_CONF selects (SCLK_SEL 1 the
    /// 80 MHz APB clock, 2 the 17.5 MHz RC clock, 3 the 40 MHz crystal) divided by SCLK_DIV_NUM + 1, then by CLKDIV
    /// plus CLKDIV_FRAG / 16. Before the program sets CLKDIV, 115200 baud.
    /// </summary>
    public double CharacterSeconds
    {
        get
        {
            uint clock = ram.Read(0x78), divider = ram.Read(0x14);
            double source = ((clock >> 20) & 3) switch { 2 => 17_500_000, 3 => 40_000_000, _ => 80_000_000 };
            double core = source / (((clock >> 12) & 255) + 1);
            double divisor = (divider & 0xFFF) + ((divider >> 20) & 0xF) / 16.0;
            return 10 * (0 < divisor ? divisor / core : 1.0 / 115_200);
        }
    }

    public override uint Read(uint offset)
    {
        switch (offset)
        {
            case AutobaudRegisters when detected: return shortestLow;
            case AutobaudRegisters + 4 when detected: return shortestHigh;
            case AutobaudRegisters + 8: return edges;
            case 0x64 when null != Memory: return (Memory.Value.Transmit + (uint)transmitRead) << 11 | (Memory.Value.Transmit + (uint)transmitWritten);
            case 0x68 when null != Memory: return (Memory.Value.Receive + (uint)receiveWritten) << 11 | (Memory.Value.Receive + (uint)receiveRead);
            case 0x70 when detected: return shortestRise;
            case 0x74 when detected: return shortestFall;
            case 0x0:
            {
                uint b = TakeOne();
                // Timed, the raw bit stays until the program clears it with fewer bytes left.
                if (!Timed && receiveCount < Threshold) InterruptRaw &= ~RxFifoFull;
                return b;
            }
            case 0x4: return InterruptRaw;
            case 0x8: return InterruptRaw & InterruptEnable;
            case 0xC: return InterruptEnable;
            case 0x1C:
                if (!Timed) return 0xE000_C000 | ((uint)receiveCount & 0x3FF);
                // RXFIFO_CNT (bits 0 to 9), CTSN (14), RXD (15), TXFIFO_CNT (16 to 25), DTRN and RTSN
                // (29, 30), TXD (31).
                return (DtrLevel ? 1u << 29 : 0) | (RtsLevel ? 1u << 30 : 0) | (CtsLevel ? 1u << 14 : 0) |
                    ((uint)receiveCount & 0x3FF) | (RxLevel ? 1u << 15 : 0) |
                    (uint)Math.Min(TransmitFifoSize, transmitFifo.Count) << 16 | (TxLevel ? 1u << 31 : 0);
            case 0x6C when Timed: return MachineStates;
            default: return ram.Read(offset);
        }
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        bool txWas = TxLevel;
        if (AutobaudControl.Offset == offset && 0 != (value & AutobaudControl.Mask) && !AutobaudOn)
        {
            edgesSeen = 0;
            if (!Timed)
            {
                edges = 0;
                detected = false;
            }
        }
        switch (offset)
        {
            case 0x0:
                Send((byte)value);
                break;
            case 0xC: InterruptEnable = value; break;
            case 0x10:
                InterruptRaw &= ~value | AlwaysRaised;
                RefreshReceive();
                RefreshTransmit();
                break;
            case 0x20:
                ResetFifos(0 != (value & RxFifoReset), 0 != (value & TxFifoReset));
                ram.Set(offset, value);
                RefreshTransmit();
                ReceiveCountChanged();
                break;
            case 0x24:
                ram.Set(offset, value);
                RefreshReceive();
                RefreshTransmit();
                RefreshRts();
                break;
            // UART_ID's REG_UPDATE clears itself once the registers have reached the UART's clock.
            case 0x80 when Timed: ram.Set(offset, value & 0x7FFF_FFFF); break;
            case 0x34: case 0x3C: case 0x40: case 0x60:
                ram.Set(offset, value);
                if (!SoftwareFlow) stopped = false;
                ReceiveCountChanged();
                break;
            default: ram.Set(offset, value); break;
        }
        if (Timed && txWas != TxLevel) TxChanged?.Invoke(0);
        RefreshDtr(now);
        return WriteEffect.None;
    }

    public override ulong InterruptSources => 0 != (InterruptRaw & InterruptEnable) ? 1ul : 0ul;
}

/// <summary>
/// The USB Serial/JTAG controller with a host connected: a start-of-frame interrupt every millisecond, the
/// transmit FIFO sent to the host at 64 bytes or WR_DONE, and host bytes delivered as 64-byte packets, one
/// SERIAL_OUT_RECV_PKT interrupt per packet, each packet in the time a real one takes.
/// </summary>
public sealed class UsbSerialJtag : EspDevice
{
    const int PacketSize = 64;

    // INT_RAW's bits: a frame of the host's, a packet received, the IN endpoint empty again, and a poll it had no data for.
    const uint FrameInterrupt = 1u << 1, ReceivedInterrupt = 1u << 2, SentInterrupt = 1u << 3, PollInterrupt = 1u << 8;

    // FRAM_NUM: the number of the host's last frame, one a millisecond.
    const uint InStatus = 0x2C, OutStatus = 0x3C, FrameNumber = 0x24;

    // What the endpoints' status registers count beside a received packet's bytes: its CRC.
    const uint CrcBytes = 2;

    readonly RegRam ram = new();
    readonly ulong cpuHz;
    ulong frameCycles, pollCycles;

    // A packet on its way to the host, and the cycles until it has it.
    readonly List<byte> transmitFifo = [];
    bool sending;
    ulong sendCycles;

    // The packet the host sent last, how much of it the program has read, and the cycles until the next one waiting is here.
    byte[] received = [];
    int taken;
    readonly Queue<byte[]> receivePackets = new();
    ulong receiveCycles;

    uint interruptRaw;
    uint interruptEnable;
    uint conf0;
    uint frame;

    public bool Connected = true;

    /// <summary>Whether a program on the computer has the port open. While none has, the host takes no packet, and the first one the
    /// chip's program sends keeps the endpoint full.</summary>
    public bool PortOpen { get; set; } = true;

    /// <summary>Whether a packet is on its way to the host.</summary>
    public bool Sending => sending && PortOpen && Connected;

    /// <summary>The bytes the program has sent to the host, in order.</summary>
    public readonly List<byte> Transmitted = [];

    /// <summary>Called with each packet of bytes the program sends.</summary>
    public Action<byte[]>? Transmit;

    public UsbSerialJtag(ulong cpuHz) => this.cpuHz = cpuHz;

    public override ClockDomain? Clock => ClockDomain.Cpu;

    /// <summary>The time a packet takes from the program to the host or back, as a Feather ESP32-S3 TFT on a computer's full-speed port
    /// measured it (tools/measurements/s3_usb): 9 us, and 0.71 us for each byte.</summary>
    ulong PacketCycles(int bytes) => cpuHz / 1_000_000 * (ulong)(900 + 71 * bytes) / 100;

    ulong FramePeriod => cpuHz / 1000;

    // The host asks an endpoint without data about 142 times a millisecond.
    ulong PollPeriod => cpuHz / 142_000;

    public override void Tick(ulong cycles)
    {
        if (!Connected) return;
        frameCycles += cycles;
        if (FramePeriod <= frameCycles)
        {
            frame += (uint)(frameCycles / FramePeriod);
            frameCycles %= FramePeriod;
            interruptRaw |= FrameInterrupt;
        }
        if (0 < receivePackets.Count && AllTaken)
        {
            if (cycles < receiveCycles) receiveCycles -= cycles;
            else PresentPacket();
        }
        if (!PortOpen) return;
        if (sending)
        {
            if (cycles < sendCycles) sendCycles -= cycles;
            else EndSending();
        }
        else if (PollPeriod <= (pollCycles += cycles))
        {
            pollCycles = 0;
            interruptRaw |= PollInterrupt;
        }
    }

    public override ulong? NextDeadline
    {
        get
        {
            if (!Connected) return null;
            ulong? best = PortOpen && sending ? sendCycles : null;
            if (0 < receivePackets.Count && AllTaken) best = Math.Min(best ?? ulong.MaxValue, receiveCycles);
            // The frames and polls matter by themselves only to a program that waits for their interrupts.
            uint awaited = interruptEnable & ~interruptRaw;
            if (0 != (awaited & FrameInterrupt)) best = Math.Min(best ?? ulong.MaxValue, FramePeriod - frameCycles);
            if (0 != (awaited & PollInterrupt) && PortOpen && !sending) best = Math.Min(best ?? ulong.MaxValue, PollPeriod - Math.Min(PollPeriod, pollCycles));
            return best;
        }
    }

    public override bool KeepsDeadline => true;

    bool AllTaken => taken >= received.Length;

    public void HostInput(ReadOnlySpan<byte> data)
    {
        for (int i = 0; data.Length > i; i += PacketSize)
            receivePackets.Enqueue(data.Slice(i, Math.Min(PacketSize, data.Length - i)).ToArray());
        if (AllTaken && 0 == receiveCycles) PresentPacket();
    }

    void PresentPacket()
    {
        receiveCycles = 0;
        if (!receivePackets.TryDequeue(out byte[]? packet)) return;
        (received, taken) = (packet, 0);
        interruptRaw |= ReceivedInterrupt;
    }

    /// <summary>Gives the host the bytes written so far, which may be none.</summary>
    void Send()
    {
        if (sending) return;
        sending = true;
        sendCycles = PacketCycles(transmitFifo.Count);
    }

    void EndSending()
    {
        byte[] packet = [.. transmitFifo];
        transmitFifo.Clear();
        (sending, sendCycles, pollCycles) = (false, 0, 0);
        interruptRaw |= SentInterrupt;
        if (0 == packet.Length) return;
        Transmitted.AddRange(packet);
        Transmit?.Invoke(packet);
    }

    byte Take()
    {
        // An empty endpoint gives the last byte again.
        if (AllTaken) return 0 < received.Length ? received[^1] : (byte)0;
        byte value = received[taken++];
        if (AllTaken && 0 < receivePackets.Count) receiveCycles = PacketCycles(receivePackets.Peek().Length);
        return value;
    }

    // Each endpoint's state in bits 0 and 1, and the addresses of its buffer the packet was written and read up to.
    uint ReceiveStatus() => 0 == received.Length ? ram.Read(OutStatus)
        : (AllTaken ? 0u : 2) | (uint)received.Length + CrcBytes << 2 | (uint)taken << 9 | (uint)received.Length << 16;

    public override uint Read(uint offset) => offset switch
    {
        0x0 => Take(),
        0x4 => (sending ? 0 : 1u << 1) | (AllTaken ? 0 : 1u << 2),
        0x8 => interruptRaw,
        0xC => interruptRaw & interruptEnable,
        0x10 => interruptEnable,
        0x18 => conf0,
        FrameNumber => frame & 0x7FF,
        InStatus => sending ? 2 : 1 | (uint)transmitFifo.Count << 2,
        OutStatus => ReceiveStatus(),
        _ => ram.Read(offset),
    };

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x0:
                // A byte written while a packet is on its way is lost, and a full packet leaves by itself.
                if (sending) break;
                transmitFifo.Add((byte)value);
                if (PacketSize <= transmitFifo.Count) Send();
                break;
            case 0x4:
                if (0 != (value & 1)) Send();
                break;
            case 0x10: interruptEnable = value; break;
            case 0x14: interruptRaw &= ~value; break;
            case 0x18: conf0 = value; break;
            default: ram.Set(offset, value); break;
        }
        return WriteEffect.None;
    }

    public override ulong InterruptSources => 0 != (interruptRaw & interruptEnable) ? 1ul : 0ul;
}
