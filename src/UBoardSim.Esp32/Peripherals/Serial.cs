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
/// Bytes written to the FIFO register wait in the 128-byte transmit FIFO and go out one frame at a time on <see cref="TxLevel"/>: a
/// start bit, BIT_NUM + 5 data bits from the lowest, a parity bit with PARITY_EN (odd with PARITY set), and 1, 1.5, or
/// 2 stop bits (STOP_BIT_NUM 1, 2, 3), each bit lasting the clock CLK_CONF selects divided by SCLK_DIV_NUM + 1 and by
/// CLKDIV + CLKDIV_FRAG / 16 (TXD_INV inverts the line). <see cref="Transmit"/> receives each byte when its stop bit
/// ends. STATUS gives TXFIFO_CNT and the TXD and RXD levels; TXFIFO_EMPTY is raised while the transmit FIFO holds fewer
/// bytes than TXFIFO_EMPTY_THRHD, and TX_DONE when the last frame ends with the FIFO empty. The receiver takes a
/// falling edge on <see cref="RxLine"/> (inverted by RXD_INV, or the transmitter's line with LOOPBACK) as a start bit
/// and samples each bit in its middle: a start bit high again at its middle is ignored, a parity mismatch raises
/// PARITY_ERR, a low stop bit raises FRM_ERR (and BRK_DET when the data bits were all 0 too), and the byte enters the
/// receive FIFO. With RX_TOUT_EN, RXFIFO_TOUT is raised once the line has been idle for RX_TOUT_THRHD bit times after
/// a byte while the FIFO holds bytes. FSM_STATUS gives the transmitter's state (ST_UTX_OUT: 0 idle, 1 the start bit, 2
/// to 9 the data bits, 10 parity, 11 and 12 the stop bits) and the receiver's (ST_URX_OUT, numbered the same way),
/// which the ROM's uart_tx_wait_idle polls before a restart. Not modeled: TX_IDLE_NUM, the RX filter, flow control,
/// and breaks sent.
/// </para>
/// </summary>
public sealed class Uart : EspDevice
{
    /// <summary>The register and bit that enable baud rate detection: the ESP32-S3's CONF0 AUTOBAUD_EN (bit 27) by
    /// default; the ESP32-S2's is AUTOBAUD_EN (bit 0) of its AUTOBAUD register.</summary>
    public (uint Offset, uint Mask) AutobaudControl { get; init; } = (0x20, 1u << 27);

    /// <summary>The field of CONF1 that holds RXFIFO_FULL_THRHD: the ESP32-S3's bits 0 to 9 by default; the
    /// ESP32-S2's are bits 0 to 8, with TXFIFO_EMPTY_THRHD from bit 9.</summary>
    public uint ReceiveThresholdMask { get; init; } = 0x3FF;

    const int ReceiveFifoSize = 128, TransmitFifoSize = 128;
    const uint RxFifoFull = 1u << 0;
    const uint TxFifoEmpty = 1u << 1;
    const uint ParityError = 1u << 2;
    const uint FrameError = 1u << 3;
    const uint RxFifoOverflow = 1u << 4;
    const uint BreakDetected = 1u << 7;
    const uint RxFifoTimeout = 1u << 8;
    const uint TxDone = 1u << 14;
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

    /// <summary>Whether something follows the edges of the TX line now, for <see cref="Timed"/>.</summary>
    public Func<bool>? TxWatched { get; set; }

    /// <summary>Called when the TX line may have changed its level, with how long ago, in seconds.</summary>
    public Action<double>? TxChanged { get; set; }

    public override ClockDomain? Clock => Timed ? ClockDomain.Apb : null;

    readonly Queue<byte> transmitFifo = new();
    // APB ticks since the UART was made, at the end of the last Tick.
    ulong now;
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
    // When the line will have been idle for a character's time, for the bridge (see Received).
    ulong? bridgeIdleAt;

    readonly RegRam ram = new();
    readonly Queue<byte> receive = new();
    uint edges;

    protected override void Clear()
    {
        ram.ModuleReset();
        receive.Clear();
        transmitFifo.Clear();
        edges = InterruptEnable = 0;
        InterruptRaw = TxFifoEmpty;
        shifting = receiving = false;
        rxWasHigh = true;
        rxIdleSince = bridgeIdleAt = null;
        TxChanged?.Invoke(0);
    }

    /// <summary>The bytes the program has sent, in order.</summary>
    public readonly List<byte> Transmitted = [];

    public uint InterruptRaw = TxFifoEmpty | TxDone;
    public uint InterruptEnable;

    /// <summary>Called with each byte the program sends.</summary>
    public Action<byte>? Transmit;

    /// <summary>Called with (lineBreak, idle) for a bridge that takes the received bytes: after the host has sent bytes
    /// or a break, and with <see cref="Timed"/> after each byte from the line (idle false) and once the line has then been
    /// idle for a character's time (idle true).</summary>
    public Action<bool, bool>? Received;

    /// <summary>Sends a byte, as a write to the FIFO register does: at once, or with <see cref="Timed"/> into the
    /// transmit FIFO (a full FIFO drops it).</summary>
    public void Send(byte value)
    {
        if (Timed)
        {
            if (TransmitFifoSize > transmitFifo.Count) transmitFifo.Enqueue(value);
            RefreshTransmit();
            return;
        }
        Transmitted.Add(value);
        Transmit?.Invoke(value);
    }

    /// <summary>Sends bytes a DMA bridge feeds as the transmit FIFO drains: with <see cref="Timed"/> all of them queue,
    /// and go out one after another.</summary>
    public void SendStream(ReadOnlySpan<byte> bytes)
    {
        foreach (byte value in bytes)
        {
            if (Timed) transmitFifo.Enqueue(value);
            else Send(value);
        }
    }

    uint Conf0 => ram.Read(0x20);

    /// <summary>BIT_NUM + 5 data bits.</summary>
    int DataBits => (int)((Conf0 >> 2) & 3) + 5;

    bool ParityEnabled => 0 != (Conf0 & 2);

    /// <summary>The bits of a frame before its stop bits: start, data, parity.</summary>
    int BitsBeforeStop => 1 + DataBits + (ParityEnabled ? 1 : 0);

    /// <summary>STOP_BIT_NUM 1, 2, 3: 1, 1.5, or 2 stop bits.</summary>
    double StopBits => ((Conf0 >> 4) & 3) switch { 2 => 1.5, 3 => 2, _ => 1 };

    /// <summary>The parity bit of <paramref name="value"/>'s data bits: even parity, or odd with PARITY set.</summary>
    bool ParityBit(uint value) => (0 != (System.Numerics.BitOperations.PopCount(value & ((1u << DataBits) - 1)) & 1)) != (0 != (Conf0 & 1));

    /// <summary>One bit time in APB ticks: the cycles per bit of the clock CLK_CONF selects (SCLK_SEL 1 APB, 2 the 17.5
    /// MHz RC clock, 3 the 40 MHz crystal), converted to APB ticks.</summary>
    public double BitTicks
    {
        get
        {
            uint clock = ram.Read(0x78), divider = ram.Read(0x14);
            double apb = ApbHz?.Invoke() ?? 80_000_000;
            double source = ((clock >> 20) & 3) switch { 2 => 17_500_000, 3 => 40_000_000, _ => apb };
            double divisor = (divider & 0xFFF) + ((divider >> 20) & 0xF) / 16.0;
            if (0 >= divisor) return apb / 115_200;
            return divisor * (((clock >> 12) & 255) + 1) * apb / source;
        }
    }

    /// <summary>The TX line's level (with TXD_INV), for <see cref="Timed"/>: high while idle, else the bit of the frame
    /// being sent.</summary>
    public bool TxLevel => FrameLevel() != (0 != (Conf0 & (1u << 22)));

    /// <summary>Reports the edges of the frame being sent up to <paramref name="until"/>, for a stretch of time that ends at
    /// <paramref name="end"/>.</summary>
    void ReportBits(ulong until, ulong end)
    {
        while (shifting && BitsBeforeStop + StopBits >= nextBit)
        {
            ulong at = frameStart + (ulong)Math.Ceiling(nextBit * frameBitTicks);
            if (at > until) return;
            ++nextBit;
            now = at;
            ReportTx(end);
        }
    }

    void ReportTx(ulong end) => TxChanged?.Invoke((end - now) / (ApbHz?.Invoke() ?? 80_000_000));

    // The next bit of the frame to report.
    int nextBit;

    bool FrameLevel()
    {
        if (!shifting) return true;
        int bit = (int)((now - frameStart) / frameBitTicks);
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
    uint MachineStates
    {
        get
        {
            uint transmitter = shifting ? FrameState((int)((now - frameStart) / frameBitTicks)) : 0 < transmitFifo.Count ? 1u : 0u;
            uint receiver = receiving ? FrameState(Math.Max(0, rxBitsSampled - 1)) : 0u;
            return transmitter << 4 | receiver;
        }
    }

    bool RxLevel => 0 != (Conf0 & (1u << 14)) ? TxLevel : (RxLine?.Invoke() ?? true) != (0 != (Conf0 & (1u << 19)));

    /// <summary>TXFIFO_EMPTY_THRHD: the bits of CONF1 above RXFIFO_FULL_THRHD.</summary>
    int TransmitThreshold => (int)((ram.Read(0x24) >> ThresholdBits) & ReceiveThresholdMask);

    void RefreshTransmit()
    {
        if (Timed && transmitFifo.Count < TransmitThreshold) InterruptRaw |= TxFifoEmpty;
    }

    /// <summary>The width of the FIFO threshold fields: 10 bits on the ESP32-S3, 9 on the ESP32-C3.</summary>
    int ThresholdBits => System.Numerics.BitOperations.PopCount(ReceiveThresholdMask);

    /// <summary>RX_TOUT_THRHD bit times, with RX_TOUT_EN set. Both sit above threshold fields: RX_TOUT_EN is CONF1 bit
    /// 23 on the ESP32-S3 and 21 on the ESP32-C3, and RX_TOUT_THRHD starts at MEM_CONF bit 17 and 16.</summary>
    int? TimeoutBits => 0 != (ram.Read(0x24) & (1u << (2 * ThresholdBits + 3)))
        ? (int)((ram.Read(0x60) >> (ThresholdBits + 7)) & 0x3FF) : null;

    public override void Tick(ulong ticks)
    {
        if (!Timed) return;
        ulong end = now + ticks;
        bool watched = (shifting || 0 < transmitFifo.Count) && true == TxWatched?.Invoke();
        // The transmitter: frames that end in this interval leave the FIFO, and the next one starts.
        while (true)
        {
            if (!shifting)
            {
                if (0 == transmitFifo.Count) break;
                frameByte = transmitFifo.Dequeue();
                frameStart = now;
                frameBitTicks = BitTicks;
                shifting = true;
                nextBit = 1;
                if (watched) ReportTx(end);
                RefreshTransmit();
            }
            ulong frameEnd = frameStart + (ulong)Math.Ceiling((BitsBeforeStop + StopBits) * frameBitTicks);
            if (watched) ReportBits(Math.Min(end, frameEnd), end);
            if (frameEnd > end) break;
            shifting = false;
            now = Math.Max(now, frameEnd);
            if (watched) ReportTx(end);
            Transmitted.Add(frameByte);
            Transmit?.Invoke(frameByte);
            if (0 == transmitFifo.Count) InterruptRaw |= TxDone;
        }
        // The receiver: the line holds one level for the interval (the pins change between the chip's rounds).
        now = end - ticks;
        bool high = RxLevel;
        if (!receiving && !high && rxWasHigh)
        {
            receiving = true;
            rxStart = now;
            rxBitTicks = BitTicks;
            rxBitsSampled = 0;
            rxShift = 0;
            rxIdleSince = null;
        }
        while (receiving)
        {
            ulong sampleAt = rxStart + (ulong)((rxBitsSampled + 0.5) * rxBitTicks);
            if (sampleAt >= end) break;
            Sample(high, sampleAt);
        }
        rxWasHigh = high;
        if (TimeoutBits is int bits && rxIdleSince is ulong idle && 0 < receive.Count &&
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
        now = end;
    }

    void Sample(bool high, ulong at)
    {
        int bit = rxBitsSampled++;
        if (0 == bit)
        {
            // A start bit high again at its middle was a glitch.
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
        bool lineBreak = !high && 0 == rxShift;
        if (!high)
        {
            InterruptRaw |= FrameError;
            if (lineBreak) InterruptRaw |= BreakDetected;
        }
        if (ReceiveFifoSize <= receive.Count) InterruptRaw |= RxFifoOverflow;
        else receive.Enqueue((byte)rxShift);
        rxIdleSince = at;
        if (receive.Count >= Threshold) InterruptRaw |= RxFifoFull;
        if (null == Received) return;
        bridgeIdleAt = at + (ulong)(10 * rxBitTicks);
        Received(lineBreak, false);
    }

    public override ulong? NextDeadline
    {
        get
        {
            if (!Timed) return null;
            ulong? best = null;
            void Consider(ulong at) => best = Math.Min(best ?? ulong.MaxValue, Math.Max(1, at > now ? at - now : 1));
            if (shifting)
            {
                ulong bit = (ulong)((now - frameStart) / frameBitTicks) + 1;
                Consider(frameStart + (ulong)Math.Ceiling(bit * frameBitTicks));
            }
            else if (0 < transmitFifo.Count) Consider(now + 1);
            if (receiving) Consider(rxStart + (ulong)((rxBitsSampled + 0.5) * rxBitTicks) + 1);
            if (TimeoutBits is int bits && rxIdleSince is ulong idle && 0 < receive.Count) Consider(idle + (ulong)(bits * rxBitTicks));
            if (bridgeIdleAt is ulong idleAt && !receiving) Consider(idleAt);
            return best;
        }
    }

    /// <summary>Takes all the bytes in the receive FIFO.</summary>
    public byte[] TakeReceived()
    {
        byte[] bytes = receive.ToArray();
        receive.Clear();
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
    public void HostInput(ReadOnlySpan<byte> data)
    {
        if (AutobaudOn) edges = Math.Min(0x3FF, edges + 9 * (uint)data.Length);
        foreach (byte b in data)
        {
            if (ReceiveFifoSize <= receive.Count)
            {
                InterruptRaw |= RxFifoOverflow;
                break;
            }
            receive.Enqueue(b);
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

    int Threshold => Math.Max(1, (int)(ram.Read(0x24) & ReceiveThresholdMask));

    void RefreshReceive()
    {
        if (receive.Count >= Threshold) InterruptRaw |= RxFifoFull;
        // Timed, RXFIFO_TOUT waits for the line to be idle (see Tick).
        if (!Timed && 0 != receive.Count) InterruptRaw |= RxFifoTimeout;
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
        if (AutobaudRegisters <= offset && AutobaudRegisters + 8 >= offset)
        {
            if (AutobaudRegisters + 8 == offset) return edges;
            return AutobaudOn || 0 < edges ? AutobaudPulse : ram.Read(offset);
        }
        switch (offset)
        {
            case 0x0:
            {
                uint b = receive.TryDequeue(out byte value) ? value : 0u;
                if (receive.Count < Threshold) InterruptRaw &= ~RxFifoFull;
                return b;
            }
            case 0x4: return InterruptRaw;
            case 0x8: return InterruptRaw & InterruptEnable;
            case 0xC: return InterruptEnable;
            case 0x1C:
                if (!Timed) return 0xE000_C000 | ((uint)receive.Count & 0x3FF);
                // RXFIFO_CNT (bits 0 to 9), CTSN (14), RXD (15), TXFIFO_CNT (16 to 25), DTRN and RTSN
                // (29, 30), TXD (31).
                return 0x6000_4000 | ((uint)receive.Count & 0x3FF) | (RxLevel ? 1u << 15 : 0) |
                    (uint)Math.Min(TransmitFifoSize, transmitFifo.Count) << 16 | (TxLevel ? 1u << 31 : 0);
            case 0x6C when Timed: return MachineStates;
            default: return ram.Read(offset);
        }
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        if (AutobaudControl.Offset == offset && 0 != (value & AutobaudControl.Mask) && !AutobaudOn) edges = 0;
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
                if (0 != (value & RxFifoReset)) receive.Clear();
                if (0 != (value & TxFifoReset)) transmitFifo.Clear();
                ram.Set(offset, value);
                RefreshTransmit();
                break;
            case 0x24:
                ram.Set(offset, value);
                RefreshReceive();
                RefreshTransmit();
                break;
            default: ram.Set(offset, value); break;
        }
        return WriteEffect.None;
    }

    public override ulong InterruptSources => 0 != (InterruptRaw & InterruptEnable) ? 1ul : 0ul;
}

/// <summary>
/// The USB Serial/JTAG controller with a host connected: a start-of-frame interrupt every millisecond, the
/// transmit FIFO flushed to the host at 64 bytes or WR_DONE, and host bytes delivered as 64-byte packets, one
/// SERIAL_OUT_RECV_PKT interrupt per packet.
/// </summary>
public sealed class UsbSerialJtag : EspDevice
{
    const int PacketSize = 64;
    readonly RegRam ram = new();
    readonly ulong sofPeriod;
    ulong sofCycles;
    readonly List<byte> transmitFifo = [];
    readonly Queue<byte> receive = new();
    readonly Queue<byte[]> receivePackets = new();
    uint interruptRaw;
    uint interruptEnable;
    uint conf0;
    // FRAM_NUM: the number of the host's last frame, one a millisecond.
    const uint FrameNumber = 0x24;
    uint frame;

    public bool Connected = true;

    /// <summary>The bytes the program has sent to the host, in order.</summary>
    public readonly List<byte> Transmitted = [];

    /// <summary>Called with each packet of bytes the program sends.</summary>
    public Action<byte[]>? Transmit;

    public UsbSerialJtag(ulong cpuHz) => sofPeriod = cpuHz / 1000;

    public override ClockDomain? Clock => ClockDomain.Cpu;

    public override void Tick(ulong cycles)
    {
        if (!Connected) return;
        sofCycles += cycles;
        if (sofCycles >= sofPeriod)
        {
            sofCycles -= sofPeriod;
            interruptRaw |= 1u << 1;
            ++frame;
        }
    }

    public void HostInput(ReadOnlySpan<byte> data)
    {
        for (int i = 0; data.Length > i; i += PacketSize)
            receivePackets.Enqueue(data.Slice(i, Math.Min(PacketSize, data.Length - i)).ToArray());
        PresentPacket();
    }

    void PresentPacket()
    {
        if (0 != receive.Count || !receivePackets.TryDequeue(out byte[]? packet)) return;
        foreach (byte b in packet) receive.Enqueue(b);
        interruptRaw |= 1u << 2;
    }

    void Flush()
    {
        byte[] packet = transmitFifo.ToArray();
        Transmitted.AddRange(packet);
        transmitFifo.Clear();
        interruptRaw |= 1u << 3;
        Transmit?.Invoke(packet);
    }

    public override uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x0:
            {
                uint b = receive.TryDequeue(out byte value) ? value : 0u;
                PresentPacket();
                return b;
            }
            case 0x4: return (1u << 1) | (0 == receive.Count ? 0 : 1u << 2);
            case 0x8: return interruptRaw;
            case 0xC: return interruptRaw & interruptEnable;
            case 0x10: return interruptEnable;
            case 0x18: return conf0;
            case FrameNumber: return frame & 0x7FF;
            default: return ram.Read(offset);
        }
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x0:
                transmitFifo.Add((byte)value);
                if (PacketSize <= transmitFifo.Count) Flush();
                break;
            case 0x4:
                if (0 != (value & 1)) Flush();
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
