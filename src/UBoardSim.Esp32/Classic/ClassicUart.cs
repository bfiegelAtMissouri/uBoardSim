// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Register layout from ESP-IDF v4.4.7 components/soc/esp32/include/soc/uart_reg.h; ESP32 Technical Reference Manual, chapter 19
// (UART Controller).

using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Esp32.Classic;

/// <summary>
/// A classic ESP32 UART: the ESP32-S3's (<see cref="Uart"/>), with this chip's registers. TICK_REF_ALWAYS_ON picks the APB clock or
/// REF_TICK, which CLKDIV's 20 bits and CLKDIV_FRAG's sixteenths divide. The thresholds of the FIFOs lie in CONF1 and SWFC_CONF with
/// their high bits in MEM_CONF, which also gives each FIFO its blocks of the 1,024 bytes the three UARTs share (section 19.3.3).
/// RX_TOUT_THRHD counts 8 bit times, or tenths of one on REF_TICK; the silences around an AT command are counted in APB cycles
/// (section 19.3.6). DL0_EN and DL1_EN each add a stop bit. SEND_XON and SEND_XOFF send a flow control character at once. The baud
/// rate detection measures up to 20 bits and leaves out pulses shorter than GLITCH_FILT (section 19.3.4), which the receiver itself
/// does not filter. DTR and DSR are lines without a function of their own but DSR_CHG, and LOOPBACK joins RTS to CTS and DTR to DSR
/// as it joins TXD to RXD.
/// <para>
/// The receiver follows its line's edges at their own times: <see cref="RxChanged"/> takes them during a stretch of time, and
/// <see cref="Settle"/> ends the stretch. <see cref="HostInput"/> puts bytes on the line in place of the pin, one frame after
/// another at the programmed baud rate, as a USB converter does.
/// </para>
/// Not modeled: RS485, IrDA, TX_IDLE_NUM, wakeup from light sleep, and FIFOs that grow into each other in the shared memory.
/// </summary>
public sealed class ClassicUart : Uart
{
    /// <summary>The reset values of ESP-IDF's uart_reg.h: CLKDIV, AUTOBAUD, CONF0 (TICK_REF_ALWAYS_ON), CONF1, the pulse
    /// counters (LOWPULSE, HIGHPULSE, POSPULSE, and NEGPULSE, at their maximum count), SLEEP_CONF, SWFC_CONF, IDLE_CONF, the
    /// AT command registers, MEM_CONF (128 bytes for each FIFO), DATE, and ID.</summary>
    static readonly (uint, uint)[] AtReset =
    [
        (ClockDivider, 0x2B6), (Autobaud, 0x1000), (0x20, 0x0800_001C), (Config1, 0x0000_6060), (LowPulse, LongestCount),
        (HighPulse, LongestCount), (0x38, 0xF0), (FlowCharacters, 0x1311_E000), (IdleConfig, 0x00A4_0100), (CommandPreceding, 0x0018_6A00),
        (CommandFollowing, 0x0018_6A00), (CommandGap, 0x1E00), (CommandCharacter, 0x32B), (MemoryConfig, 0x88),
        (PositivePulse, LongestCount), (NegativePulse, LongestCount), (0x78, 0x1512_2500), (0x7C, 0x500),
    ];

    const uint ClockDivider = 0x14, Autobaud = 0x18, Status = 0x1C, Config1 = 0x24, LowPulse = 0x28, HighPulse = 0x2C, EdgeCount = 0x30,
        FlowConfig = 0x34, FlowCharacters = 0x3C, IdleConfig = 0x40, Rs485Config = 0x44, CommandPreceding = 0x48,
        CommandFollowing = 0x4C, CommandGap = 0x50, CommandCharacter = 0x54, MemoryConfig = 0x58, MemoryTxStatus = 0x5C,
        MemoryRxStatus = 0x60, MemoryCounts = 0x64, PositivePulse = 0x68, NegativePulse = 0x6C;

    const uint LongestCount = 0xF_FFFF;
    const uint DsrChanged = 1u << 5;
    const uint SendXon = 1u << 4, SendXoff = 1u << 5;
    const int MemoryBlocks = 8;

    // The bits of a frame from the host: a start bit, 8 data bits, and a stop bit.
    const int HostFrameBits = 10;

    readonly uint transmitMemory, receiveMemory;

    /// <summary>A UART whose FIFOs begin at <paramref name="transmitMemory"/> and <paramref name="receiveMemory"/> in the shared
    /// memory (Figure 19.3-2).</summary>
    public ClassicUart(uint transmitMemory, uint receiveMemory) : base(new RegRam { ResetValues = AtReset })
    {
        (this.transmitMemory, this.receiveMemory) = (transmitMemory, receiveMemory);
        Timed = true;
        AutobaudControl = (Autobaud, 1);
        CtsLine = () => Loopback ? RtsLevel : ctsHigh;
        FollowCts();
        ModuleReset();
    }

    /// <summary>REF_TICK's frequency.</summary>
    public Func<double> ReferenceTickHz { get; set; } = () => 1_000_000;

    /// <summary>The UARTs whose FIFOs this one's RXFIFO_RST and TXFIFO_RST empty: UART0's empty its own, UART1's its own and
    /// UART2's, and UART2's none (section 19.3.3).</summary>
    public ClassicUart[] ResetsFifosOf { get; set; } = [];

    /// <summary>Called when the DTR line has changed its level.</summary>
    public Action? DtrChanged { get; set; }

    /// <summary>Called with each byte from <see cref="HostInput"/> when its frame has ended on the line, and how many APB ticks ago
    /// that was.</summary>
    public Action<byte, double>? HostByteReceived { get; set; }

    // The levels of the RXD, CTS, and DSR pins.
    bool pinHigh = true, ctsHigh = true, dsrHigh = true;
    bool dsrWasHigh = true, dtrWasHigh = true, controlLinesMoved;
    // The receiver's line after its inversion, and the time up to which the receiver has worked on it.
    bool lineHigh = true;
    ulong settled;
    // Whether the clock has run since the reset, before which INT_RAW is 0.
    bool clocked;
    // The line's last edge, until it is old enough to be none of a glitch's.
    (ulong At, bool Rising)? newestEdge;

    // The host's frames: what waits, and the one on the line, with its start and its bit time in APB ticks.
    readonly Queue<byte> incoming = new();
    byte hostByte;
    double hostStart, hostBitTicks;
    int? hostBit;
    bool hostHigh = true;

    protected override void Clear()
    {
        base.Clear();
        InterruptRaw = 0;
        clocked = false;
        newestEdge = null;
        LineMoved(Now);
    }

    protected override int ReceiveFifoSize => FifoBlock * Math.Clamp((int)(Registers.Read(MemoryConfig) >> 3) & 0xF, 1, MemoryBlocks);
    protected override int TransmitFifoSize => FifoBlock * Math.Clamp((int)(Registers.Read(MemoryConfig) >> 7) & 0xF, 1, MemoryBlocks);

    /// <summary>A threshold of 7 bits in CONF1, with 3 more in MEM_CONF.</summary>
    uint Threshold10(int shift, int highShift) =>
        ((Registers.Read(Config1) >> shift) & 0x7F) | ((Registers.Read(MemoryConfig) >> highShift) & 7) << 7;

    protected override int Threshold => (int)Math.Max(1, Threshold10(0, 25));
    // The ROM leaves TXFIFO_EMPTY_THRHD at 0 and ESP-IDF's driver does not set it, yet counts on the interrupt of an empty FIFO.
    protected override int TransmitThreshold => (int)Math.Max(1, Threshold10(8, 28));
    protected override uint? FlowThreshold => 0 != (Registers.Read(Config1) & 1u << 23) ? Threshold10(16, 15) : null;

    // With REF_TICK the count runs with the APB clock's cycles for REF_TICK's, a tenth of a bit for each at 1 MHz and 80 MHz.
    protected override double? TimeoutBits => 0 == (Registers.Read(Config1) & 1u << 31) ? null
        : Threshold10(24, 18) * 8 * (OnReferenceTick ? ReferenceTickHz() / Apb : 1);

    protected override (uint Threshold, byte Character) Xon => FlowCharacter(0, 21);
    protected override (uint Threshold, byte Character) Xoff => FlowCharacter(8, 23);

    (uint, byte) FlowCharacter(int shift, int highShift)
    {
        uint register = Registers.Read(FlowCharacters);
        return (((register >> shift) & 0xFF) | ((Registers.Read(MemoryConfig) >> highShift) & 3) << 8, (byte)(register >> (16 + shift)));
    }

    protected override uint BreakBits => (Registers.Read(IdleConfig) >> 20) & 0xFF;

    protected override double StopBits => base.StopBits + System.Numerics.BitOperations.PopCount(Registers.Read(Rs485Config) & 0b110);

    double Apb => ApbHz?.Invoke() ?? 80_000_000;
    bool OnReferenceTick => 0 == (Conf0 & 1u << 27);

    protected override uint DividerMask => 0xF_FFFF;
    protected override (double Hz, uint Prescaler) ClockSource(double apb) => (OnReferenceTick ? ReferenceTickHz() : apb, 1);

    /// <summary>The baud rate the clock divider gives.</summary>
    public double Baud => Apb / BitTicks;

    protected override uint LongestPulse => LongestCount;
    protected override double ShortestStart => 0;

    protected override ulong CommandPrecedingSilence => Registers.Read(CommandPreceding) & 0xFF_FFFF;
    protected override ulong CommandFollowingSilence => Registers.Read(CommandFollowing) & 0xFF_FFFF;
    protected override ulong CommandLongestGap => Registers.Read(CommandGap) & 0xFF_FFFF;
    protected override uint Command => Registers.Read(CommandCharacter);

    protected override void ResetFifos(bool receiver, bool transmitter)
    {
        foreach (var uart in ResetsFifosOf) uart.EmptyFifos(receiver, transmitter);
    }

    void EmptyFifos(bool receiver, bool transmitter)
    {
        base.ResetFifos(receiver, transmitter);
        ReceiveCountChanged();
        RefreshTransmit();
    }

    protected override void RefreshTransmit()
    {
        if (clocked) base.RefreshTransmit();
    }

    /// <summary>DTRN: SW_DTR's opposite, or SW_DTR with DTR_INV.</summary>
    public bool DtrLevel => (0 == (Conf0 & 1u << 7)) != (0 != (Conf0 & 1u << 24));

    bool DsrLevel => (Loopback ? DtrLevel : dsrHigh) != (0 != (Conf0 & 1u << 21));

    /// <summary>The CTS or DSR pin has a new level.</summary>
    public void CtsChangedTo(bool high) => (ctsHigh, controlLinesMoved) = (high, true);
    public void DsrChangedTo(bool high) => (dsrHigh, controlLinesMoved) = (high, true);

    void FollowControlLines()
    {
        controlLinesMoved = false;
        FollowCts();
        if (DsrLevel == dsrWasHigh) return;
        dsrWasHigh = !dsrWasHigh;
        InterruptRaw |= DsrChanged;
    }

    // The receiver's line.

    bool LineLevel => Loopback ? TxLevel : (null != hostBit ? hostHigh : pinHigh) != (0 != (Conf0 & 1u << 19));

    protected override bool RxLevel => LineLevel;

    /// <summary>The RXD pin has a new level since <paramref name="age"/> seconds.</summary>
    public void RxChanged(bool high, double age)
    {
        pinHigh = high;
        LineMoved(Now - Math.Min(Now, (ulong)Math.Round(age * Apb)));
    }

    /// <summary>The line may have a new level since <paramref name="at"/>: the receiver works up to there with the old one.</summary>
    void LineMoved(ulong at)
    {
        bool level = LineLevel;
        if (level == lineHigh) return;
        ReceiveTo(at);
        lineHigh = level;
    }

    void ReceiveTo(ulong at)
    {
        if (at <= settled) return;
        ulong now = Now;
        ReceiveInterval(settled, at, lineHigh);
        settled = at;
        Now = now;
    }

    protected override void ReportTx(ulong end)
    {
        base.ReportTx(end);
        if (Loopback) LineMoved(Now);
    }

    protected override bool FollowsTx => Loopback || base.FollowsTx;

    public override void Tick(ulong ticks)
    {
        if (!clocked)
        {
            clocked = true;
            RefreshTransmit();
        }
        if (controlLinesMoved || Loopback) FollowControlLines();
        TransmitThrough(Now + ticks);
    }

    /// <summary>Ends a stretch of time, once the pins' edges in it are told: the receiver works up to <see cref="Uart.Now"/>.
    /// </summary>
    public void Settle()
    {
        if (null != hostBit || 0 < incoming.Count) SendHostFrames();
        if (ReceiverAtRest(lineHigh))
        {
            settled = Now;
            return;
        }
        ReceiveTo(Now);
        ReceiveSilence(Now);
    }

    /// <summary>Bytes from the host, which come on the receiver's line one frame after another at the programmed baud rate, with 8
    /// data bits, no parity, and one stop bit.</summary>
    public override void HostInput(ReadOnlySpan<byte> data)
    {
        if (null == hostBit && 0 == incoming.Count) hostStart = Now;
        foreach (byte value in data) incoming.Enqueue(value);
    }

    void SendHostFrames()
    {
        while (true)
        {
            if (null == hostBit)
            {
                if (hostStart > Now || !incoming.TryDequeue(out hostByte)) return;
                (hostBit, hostBitTicks) = (0, BitTicks);
            }
            while (HostFrameBits > hostBit)
            {
                double at = hostStart + hostBit.Value * hostBitTicks;
                if (at > Now) return;
                hostHigh = hostBit switch { 0 => false, HostFrameBits - 1 => true, _ => 0 != (hostByte >> (hostBit.Value - 1) & 1) };
                LineMoved((ulong)at);
                ++hostBit;
            }
            double end = hostStart + HostFrameBits * hostBitTicks;
            if (end > Now) return;
            hostBit = null;
            hostStart = end;
            LineMoved((ulong)end);
            HostByteReceived?.Invoke(hostByte, Now - end);
        }
    }

    // The next moments that matter: with nothing on the TX line's pin, the frame's end and the FIFO's next byte, and in the
    // receiver the stop bit.
    protected override double NextTransmitBit => FollowsTx ? base.NextTransmitBit : BitsToNextByte ?? BitsInFrame;
    protected override int NextSample => BitsBeforeStop;

    public override ulong? NextDeadline
    {
        get
        {
            ulong? best = base.NextDeadline;
            void Consider(double at) => best = Math.Min(best ?? ulong.MaxValue, (ulong)Math.Max(1, at - Now));
            if (!clocked || EdgeWaits(lineHigh)) Consider(Now);
            // The stop bit's sample, then the frame's end.
            if (null != hostBit || 0 < incoming.Count)
            {
                double bit = null != hostBit ? hostBitTicks : BitTicks, sampled = hostStart + (HostFrameBits - 0.5) * bit + 1;
                Consider(sampled > Now ? sampled : hostStart + HostFrameBits * bit + 1);
            }
            return best;
        }
    }

    // The baud rate detection leaves out a pulse shorter than GLITCH_FILT cycles: an edge counts once the line has kept its level
    // that long.
    protected override void MeasureEdge(bool rising)
    {
        if (newestEdge is var (at, _) && Now - at < GlitchTicks) newestEdge = null;
        else
        {
            CountNewestEdge();
            newestEdge = (Now, rising);
        }
    }

    ulong GlitchTicks => (Registers.Read(Autobaud) >> 8) & 0xFF;

    void CountNewestEdge()
    {
        if (newestEdge is not var (at, rising) || settled < at + GlitchTicks) return;
        MeasureEdge(rising, at);
        newestEdge = null;
    }

    static uint Places(uint memory, (int Written, int Read) places) => (memory + (uint)places.Written) << 13 | (memory + (uint)places.Read) << 2;

    public override uint Read(uint offset)
    {
        switch (offset)
        {
            // RXFIFO_CNT, ST_URX_OUT, DSRN, CTSN, and RXD, and the transmitter's TXFIFO_CNT, ST_UTX_OUT, DTRN, RTSN, and TXD.
            case Status:
                return (uint)(Pending & 0xFF) | (MachineStates & 0xF) << 8 | (DsrLevel ? 1u << 13 : 0) | (CtsLevel ? 1u << 14 : 0)
                    | (RxLevel ? 1u << 15 : 0) | (uint)(TransmitPending & 0xFF) << 16 | (MachineStates >> 4) << 24
                    | (DtrLevel ? 1u << 29 : 0) | (RtsLevel ? 1u << 30 : 0) | (TxLevel ? 1u << 31 : 0);
            case MemoryTxStatus: return Places(transmitMemory, TransmitPlaces);
            case MemoryRxStatus: return Places(receiveMemory, ReceivePlaces);
            case MemoryCounts: return (uint)(Pending >> 8) | (uint)(TransmitPending >> 8) << 3;
            case LowPulse or HighPulse or EdgeCount:
                CountNewestEdge();
                return base.Read(offset);
            case PositivePulse or NegativePulse:
                CountNewestEdge();
                return ShortestPeriods is var (rises, falls) ? PositivePulse == offset ? rises : falls : LongestCount;
            case >= 0x70 and < 0x78: return 0;
            default: return base.Read(offset);
        }
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        bool txWas = TxLevel;
        switch (offset)
        {
            case Status or LowPulse or HighPulse or EdgeCount or MemoryTxStatus or MemoryRxStatus or MemoryCounts or PositivePulse
                or NegativePulse: break;
            case FlowConfig:
                base.Write(offset, value & ~(SendXon | SendXoff));
                if (0 != (value & SendXon)) SendControl(Xon.Character);
                if (0 != (value & SendXoff)) SendControl(Xoff.Character);
                break;
            case MemoryConfig:
                Registers.Set(offset, value);
                ReceiveCountChanged();
                RefreshTransmit();
                break;
            case Autobaud:
                if (0 == (value & 1)) CountNewestEdge();
                base.Write(offset, value);
                newestEdge = null;
                break;
            default: base.Write(offset, value); break;
        }
        controlLinesMoved = true;
        if (txWas != TxLevel) TxChanged?.Invoke(0);
        if (DtrLevel != dtrWasHigh)
        {
            dtrWasHigh = !dtrWasHigh;
            DtrChanged?.Invoke();
        }
        LineMoved(Now);
        return WriteEffect.None;
    }
}
