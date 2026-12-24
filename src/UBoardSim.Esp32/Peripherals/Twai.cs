// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>A CAN frame: an 11-bit (standard) or 29-bit (extended) identifier, a remote request flag, the data length
/// code, and up to 8 data bytes.</summary>
public sealed record TwaiFrame(uint Id, bool Extended, bool Remote, byte[] Data, int Dlc = -1)
{
    /// <summary>The data length code: <see cref="Data"/>'s length unless given.</summary>
    public int LengthCode => 0 <= Dlc ? Dlc : Data.Length;

    public bool Equals(TwaiFrame? other) => other is not null && Id == other.Id && Extended == other.Extended
        && Remote == other.Remote && LengthCode == other.LengthCode && Data.AsSpan().SequenceEqual(other.Data);

    public override int GetHashCode() => HashCode.Combine(Id, Extended, Remote, LengthCode);
}

/// <summary>The registers in which the chips' TWAI controllers differ: the bits that BUS_TIMING_0, BUS_TIMING_1, INTERRUPT_ENABLE, and
/// CLOCK_DIVIDER keep, CLOCK_DIVIDER's bits that always read 1, whether the status has MISS_ST, and
/// whether listen-only mode keeps error flags off the bus.</summary>
public sealed record TwaiLayout(uint Timing0, uint Timing1, uint Interrupts, uint Divider, uint DividerOnes = 0, bool HasMissStatus = true, bool ListensInSilence = false)
{
    /// <summary>The classic ESP32: 6 bits of BRP in BUS_TIMING_0, under SJW, doubled by INTERRUPT_ENABLE's BRP_DIV (bit 4).</summary>
    public static readonly TwaiLayout Esp32 = new(0xFF, 0xFF, 0xFF, 0x1FF, HasMissStatus: false);
    public static readonly TwaiLayout Esp32S3 = new(0xDFFF, 0xFF, 0xFF, 0x1FF);
    /// <summary>As a XIAO ESP32C3 kept them (tools/measurements/can_lines).</summary>
    public static readonly TwaiLayout Esp32C3 = new(0xFFFF, 0x3F_FFFF, 0x1FF, 0x1FF, 0x200);
    public static readonly TwaiLayout Esp32C6 = new(0xFFFF, 0xFF, 0x1FF, 0x1FF, 0x200, ListensInSilence: true);

    public bool IsClassic => ReferenceEquals(this, Esp32);
}

/// <summary>
/// The two-wire automotive interface (TWAI), a CAN 2.0 controller with the SJA1000's PeliCAN registers (ESP-IDF
/// soc/esp32s3/include/soc/twai_struct.h), bit by bit on its TX and RX signals. This class keeps the bit time: a time quantum is
/// 2 (BRP + 1) clock cycles, a bit 1 + (TSEG1 + 1) + (TSEG2 + 1) quanta, its sample point after TSEG1; a start of frame's edge
/// starts a bit, and later edges to dominant move the bit by up to SJW + 1 quanta. <see cref="CanProtocol"/> is what happens in
/// the bits. The registers, the interrupts, and the 64-byte receive buffer do what an ESP32-C3's and an ESP32-C6's did
/// (tools/measurements/can_lines): the buffer is a ring that keeps old bytes, and a frame that does not fit is counted, with the
/// bytes that did fit.
/// </summary>
public sealed class Twai : EspDevice, ICanHost
{
    const uint Mode = 0x00, Command = 0x04, Status = 0x08, Interrupt = 0x0C, InterruptEnable = 0x10;
    const uint BusTiming0 = 0x18, BusTiming1 = 0x1C, ArbitrationLost = 0x2C, ErrorCode = 0x30, ErrorWarningLimit = 0x34;
    const uint RxErrors = 0x38, TxErrors = 0x3C, FrameBase = 0x40, RxMessageCount = 0x74, ClockDivider = 0x7C;

    const uint ResetMode = 1, ListenOnly = 2, SelfTest = 4, SingleFilter = 8;
    const uint TransmitCommand = 1, AbortCommand = 2, ReleaseCommand = 4, ClearOverrunCommand = 8, SelfReceptionCommand = 0x10;
    // Interrupt bits.
    const uint ReceiveInterrupt = 1, TransmitInterrupt = 2, ErrorInterrupt = 4, OverrunInterrupt = 8;
    const uint ErrorPassiveInterrupt = 0x20, ArbitrationLostInterrupt = 0x40, BusErrorInterrupt = 0x80;

    const int FifoBytes = 64;

    readonly TwaiLayout layout;
    readonly CanProtocol node;
    readonly uint[] frameRegisters = new uint[13];
    readonly uint[] acceptanceCode = new uint[4], acceptanceMask = [0xFF, 0xFF, 0xFF, 0xFF];
    readonly byte[] fifo = new byte[FifoBytes];
    readonly Queue<(int Bytes, bool Missed)> messages = new();
    int fifoRead, fifoUsed;
    uint mode, interrupt, interruptEnable, busTiming0, busTiming1, warningLimit, clockDivider;
    uint? errorCode, lostAt;
    bool overrun, transmitComplete, warned, wasBusOff, singleShot, selfReception;

    // The bit time, in cycles of the controller's clock.
    readonly List<(ulong Time, bool Level)> levels = [];  // RX's edges, the oldest first, from the last one before the bit on
    ulong now, bitStart;
    int seen;               // the edges that the synchronization has looked at
    int stretch;            // quanta by which synchronization lengthened the bit
    bool sampled, synchronized, lastSample = true;

    public Twai(TwaiLayout? layout = null)
    {
        this.layout = layout ?? TwaiLayout.Esp32S3;
        node = new CanProtocol(this) { EndedAtStart = EndRequest };
        warningLimit = 96;
        Clear();
    }

    /// <summary>The frequency of <see cref="Clock"/>'s ticks.</summary>
    public double ClockHz { get; init; } = 80_000_000;

    /// <summary>The ticks that one cycle of the controller's own clock takes.</summary>
    public uint ClockTicks { get; init; } = 1;

    /// <summary>The level at RX, high for recessive; null: the controller hears what it sends.</summary>
    public Func<bool>? RxLine { get; set; }

    /// <summary>Whether something follows TX's edges.</summary>
    public Func<bool>? TxWatched { get; set; }

    /// <summary>Called when TX changed its level, with the seconds since then.</summary>
    public Action<double>? TxChanged { get; set; }

    /// <summary>TX's level, high for recessive.</summary>
    public bool TxLevel { get; private set; } = true;

    /// <summary>BUS_OFF_ON's level: low while the controller is off the bus.</summary>
    public bool OnBus => !node.BusOff;

    public override ClockDomain? Clock => ClockDomain.Apb;

    public override ulong InterruptSources => 0 != (interrupt & interruptEnable) ? 1ul : 0ul;

    ulong Quantum => 2ul * ClockTicks * (layout.IsClassic && 0 != (interruptEnable & 0x10) ? 2u : 1u) * ((busTiming0 & (layout.IsClassic ? 0x3Fu : 0x1FFF)) + 1);

    /// <summary>The quanta before the sample point, and those of the whole bit.</summary>
    int SampleQuantum => 2 + (int)(busTiming1 & 0xF) + stretch;
    int BitQuanta => SampleQuantum + 1 + (int)(busTiming1 >> 4 & 7);
    int JumpWidth => 1 + (int)(busTiming0 >> (layout.IsClassic ? 6 : 14) & 3);

    /// <summary>Seconds a bit lasts.</summary>
    public double BitSeconds => Quantum * (ulong)(3 + (busTiming1 & 0xF) + (busTiming1 >> 4 & 7)) / ClockHz;

    bool InReset => 0 != (mode & ResetMode);

    // What a reset of the module leaves: the acceptance filter, BUS_TIMING_0, INTERRUPT_ENABLE, and the receive buffer's bytes.
    protected override void Clear()
    {
        node.Restart();
        mode = ResetMode;
        interrupt = busTiming1 = clockDivider = 0;
        errorCode = lostAt = null;
        warningLimit = 96;
        overrun = warned = wasBusOff = singleShot = selfReception = false;
        transmitComplete = true;
        EmptyFifo();
        ShowTx();
    }

    void EmptyFifo()
    {
        messages.Clear();
        fifoRead = fifoUsed = 0;
        overrun = false;
        interrupt &= ~ReceiveInterrupt;
    }

    public override uint Read(uint offset)
    {
        switch (offset)
        {
            case Mode: return mode;
            case Status: return StatusBits();
            case Interrupt:
            {
                // Reading clears every interrupt but the receive interrupt, which follows the FIFO.
                uint value = interrupt;
                interrupt &= ReceiveInterrupt;
                return value;
            }
            case InterruptEnable: return interruptEnable;
            case BusTiming0: return busTiming0;
            case BusTiming1: return busTiming1;
            case ArbitrationLost: return Take(ref lostAt);
            case ErrorCode: return Take(ref errorCode);
            case ErrorWarningLimit: return warningLimit;
            case RxErrors: return (uint)node.RxErrors;
            case TxErrors: return (uint)node.TxErrors;
            case >= FrameBase and < RxMessageCount:
            {
                int index = (int)(offset - FrameBase) / 4;
                if (InReset) return 4 > index ? acceptanceCode[index] : 8 > index ? acceptanceMask[index - 4] : 0;
                return fifo[(fifoRead + index) % FifoBytes];
            }
            case RxMessageCount: return (uint)messages.Count & 0x7F;
            case ClockDivider: return clockDivider | layout.DividerOnes;
            default: return 0;
        }
    }

    /// <summary>A capture register keeps its first value until it is read.</summary>
    static uint Take(ref uint? capture)
    {
        uint value = capture ?? 0;
        capture = null;
        return value;
    }

    uint StatusBits()
    {
        uint status = 0;
        if (0 < messages.Count) status |= 1;
        if (overrun) status |= 2;
        if (!node.Requested) status |= 4;
        if (transmitComplete) status |= 8;
        status |= node.Doing switch
        {
            CanProtocol.Activity.Receiving => 0x10u,
            CanProtocol.Activity.Transmitting => 0x20,
            CanProtocol.Activity.Waiting => 0x30,
            _ => 0,
        };
        if (Warns) status |= 0x40;
        if (node.BusOff) status |= 0x80;
        if (messages.TryPeek(out var first) && first.Missed && layout.HasMissStatus) status |= 0x100;
        return status;
    }

    bool Warns => node.BusOff || warningLimit <= node.RxErrors || warningLimit <= node.TxErrors;

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case Mode: SetMode(value & 0xF); break;
            case Command: Execute(value); break;
            case InterruptEnable: interruptEnable = value & layout.Interrupts; break;
            case BusTiming0 when InReset: busTiming0 = value & layout.Timing0; break;
            case BusTiming1 when InReset: busTiming1 = value & layout.Timing1; break;
            case ErrorWarningLimit when InReset:
                warningLimit = value & 0xFF;
                ((ICanHost)this).CountersChanged();
                break;
            case RxErrors when InReset:
                node.RxErrors = (int)(value & 0xFF);
                ((ICanHost)this).CountersChanged();
                break;
            case TxErrors when InReset:
                node.TxErrors = (int)(value & 0xFF);
                // 255 takes the controller off the bus.
                if (255 == node.TxErrors && !node.BusOff) node.GoBusOff();
                else
                {
                    if (255 != node.TxErrors) node.BusOff = wasBusOff = false;
                    ((ICanHost)this).CountersChanged();
                }
                break;
            case >= FrameBase and < RxMessageCount:
            {
                int index = (int)(offset - FrameBase) / 4;
                if (!InReset) frameRegisters[index] = value & 0xFF;
                else if (4 > index) acceptanceCode[index] = value & 0xFF;
                else if (8 > index) acceptanceMask[index - 4] = value & 0xFF;
                break;
            }
            // CLKOUT's enable and the compatibility bit change in reset mode only.
            case ClockDivider: clockDivider = InReset ? value & layout.Divider : clockDivider & ~0x7Fu | value & 0x7F; break;
        }
        return WriteEffect.None;
    }

    void SetMode(uint value)
    {
        bool wasInReset = InReset;
        mode = value;
        if (InReset && !wasInReset) EnterReset();
        else if (!InReset && wasInReset)
        {
            FollowLine(0);
            node.LeaveReset();
            bitStart = now;
            BeginBit();
        }
    }

    void EnterReset()
    {
        node.EnterReset();
        EmptyFifo();
        ShowTx();
    }

    void Execute(uint command)
    {
        if (0 != (command & ReleaseCommand) && messages.TryDequeue(out var message))
        {
            fifoRead = (fifoRead + message.Bytes) % FifoBytes;
            fifoUsed -= message.Bytes;
            if (0 == messages.Count) interrupt &= ~ReceiveInterrupt;
        }
        if (0 != (command & ClearOverrunCommand)) overrun = false;
        if (0 != (command & (TransmitCommand | SelfReceptionCommand)))
        {
            if (InReset || node.Requested || 0 != (mode & ListenOnly)) return;
            CatchUpIdle(now);
            // The bit's sample has passed unseen on a resting bus; a request has to be there before it to start with the next bit.
            if (Resting && SampleTime <= now) sampled = true;
            node.Requested = true;
            singleShot = 0 != (command & AbortCommand);
            // With both requests the controller sends without hearing itself.
            selfReception = 0 == (command & TransmitCommand);
            transmitComplete = false;
        }
        else if (0 != (command & AbortCommand) && node.Requested)
        {
            transmitComplete = true;
            if (node.Sending) node.EndAtNextStart = true;
            else EndRequest();
        }
    }

    void EndRequest()
    {
        node.Requested = node.EndAtNextStart = false;
        interrupt |= TransmitInterrupt;
    }

    // The bus.

    /// <summary>Connects the controller to the GPIO matrix's signals; the chip calls <see cref="FollowLine"/> for its pins'
    /// edges.</summary>
    public void Connect(Gpio gpio, uint rx, uint tx, uint busOffOn)
    {
        gpio.ConnectSignal(tx, () => TxLevel);
        gpio.ConnectSignal(busOffOn, () => OnBus);
        gpio.ListenOn((int)rx);
        RxLine = () => gpio.InputSignal(rx);
        TxWatched = () => gpio.Watched(tx);
        TxChanged = age => gpio.Report(tx, age);
    }

    /// <summary>RX's line may have changed its level, <paramref name="age"/> seconds ago.</summary>
    public void FollowLine(double age)
    {
        if (null == RxLine) return;
        bool level = RxLine();
        if (level == RxLevel) return;
        ulong ticks = Math.Min(now, (ulong)Math.Round(age * ClockHz)), time = now - ticks;
        if (0 < levels.Count) time = Math.Max(time, levels[^1].Time);
        CatchUpIdle(time);
        levels.Add((time, level));
    }

    /// <summary>Tells TX's followers a change of its level that came at <see cref="bitStart"/>.</summary>
    void ShowTx()
    {
        if (TxLevel == node.Drive) return;
        TxLevel = node.Drive;
        if (null == RxLine) levels.Add((bitStart, TxLevel));
        if (false != TxWatched?.Invoke()) TxChanged?.Invoke(Math.Max(0, (double)now - bitStart) / ClockHz);
    }

    bool LevelAt(ulong time)
    {
        for (int i = levels.Count - 1; 0 <= i; --i)
            if (levels[i].Time <= time) return levels[i].Level;
        return true;
    }

    /// <summary>The bits that passed while nothing happened.</summary>
    void CatchUpIdle(ulong end)
    {
        if (!Resting) return;
        ulong length = Quantum * (ulong)BitQuanta;
        if (end > bitStart + length)
        {
            bitStart += (end - bitStart) / length * length;
            BeginBit();
        }
    }

    bool Resting => node.AtRest && !sampled && lastSample && seen == levels.Count && RxLevel;

    /// <summary>RX's level, as far as its edges are known.</summary>
    bool RxLevel => 0 == levels.Count || levels[^1].Level;

    void BeginBit()
    {
        stretch = 0;
        sampled = synchronized = false;
        // Three samples of a bit look back 2 quanta.
        ulong oldest = bitStart - Math.Min(bitStart, 3 * Quantum);
        while (1 < levels.Count && levels[1].Time <= oldest && 1 < seen)
        {
            levels.RemoveAt(0);
            --seen;
        }
    }

    ulong SampleTime => bitStart + Quantum * (ulong)SampleQuantum;
    ulong BitEnd => bitStart + Quantum * (ulong)BitQuanta;

    public override ulong? NextDeadline => Resting ? null : (ulong)Math.Max(1, (long)(NextEvent - now));

    ulong NextEvent
    {
        get
        {
            ulong next = sampled ? BitEnd : SampleTime;
            return levels.Count > seen ? Math.Min(next, Math.Max(now, levels[seen].Time)) : next;
        }
    }

    public override void Tick(ulong ticks)
    {
        // A pin that the program or another peripheral drives gives no edge of its own accord.
        if (!InReset || !Resting) FollowLine(0);
        now += ticks;
        while (true)
        {
            CatchUpIdle(now);
            if (Resting) return;
            ulong next = sampled ? BitEnd : SampleTime;
            if (levels.Count > seen && levels[seen].Time < next)
            {
                var (time, level) = levels[seen++];
                if (!level) Synchronize(Math.Max(time, bitStart));
                continue;
            }
            if (next > now) return;
            if (!sampled)
            {
                sampled = true;
                lastSample = SampledLevel(next);
                node.Sample(lastSample);
                continue;
            }
            bitStart = next;
            BeginBit();
            if (TxLevel == node.Drive) continue;
            ShowTx();
            // What TX does to RX is known once the lines have settled: the rest of the time passes in the next round.
            if (null != RxLine) return;
        }
    }

    // BUS_TIMING_1's TIME_SAMP (bit 7): the majority of three samples a quantum apart.
    bool SampledLevel(ulong time)
    {
        bool last = LevelAt(time);
        if (0 == (busTiming1 & 0x80)) return last;
        bool first = LevelAt(time - Math.Min(time, 2 * Quantum)), second = LevelAt(time - Math.Min(time, Quantum));
        return first == second ? first : last;
    }

    /// <summary>An edge from recessive to dominant at <paramref name="time"/>, in the current bit.</summary>
    void Synchronize(ulong time)
    {
        if (synchronized || !lastSample) return;
        int at = (int)((time - bitStart) / Quantum);
        if (node.AwaitsStart && TxLevel)
        {
            // A hard synchronization: the edge's quantum becomes the bit's first.
            bitStart += Quantum * (ulong)at;
            BeginBit();
            synchronized = true;
            return;
        }
        if (node.AboutToStart && TxLevel)
        {
            // Another node's start of frame came between the decision to send and the end of the bit: the node's own starts with it.
            stretch -= BitQuanta - at;
            return;
        }
        if (0 == at) return;
        synchronized = true;
        if (!sampled)
        {
            // The edge came late; a node does not follow the edge of its own dominant bit.
            if (TxLevel) stretch = Math.Min(at, JumpWidth);
            return;
        }
        // The edge came early: the bit ends up to SJW quanta sooner.
        int early = BitQuanta - at;
        stretch -= Math.Min(early, JumpWidth);
    }

    // What the protocol reports.

    TwaiFrame ICanHost.FrameToSend => Decode(frameRegisters);
    bool ICanHost.ListenOnly => 0 != (mode & ListenOnly);
    bool ICanHost.ListensInSilence => layout.ListensInSilence;
    bool ICanHost.SelfTest => 0 != (mode & SelfTest);

    void ICanHost.Sent()
    {
        if (node.Requested)
        {
            transmitComplete = true;
            EndRequest();
        }
        if (selfReception) Accept(Decode(frameRegisters));
    }

    void ICanHost.Received(TwaiFrame frame) => Accept(frame);

    void ICanHost.SendingFailed()
    {
        if (singleShot && node.Requested) EndRequest();
    }

    void ICanHost.ArbitrationLost(int bit)
    {
        lostAt ??= (uint)bit;
        interrupt |= ArbitrationLostInterrupt;
        ((ICanHost)this).SendingFailed();
    }

    void ICanHost.BusError(uint code)
    {
        if (InReset) return;
        errorCode ??= code;
        interrupt |= BusErrorInterrupt;
    }

    void ICanHost.CountersChanged()
    {
        if (node.BusOff && !wasBusOff)
        {
            // The error that takes the controller off the bus gives the error interrupt alone.
            mode |= ResetMode;
            interrupt &= ~BusErrorInterrupt;
            EmptyFifo();
        }
        if (Warns != warned || node.BusOff != wasBusOff) interrupt |= ErrorInterrupt;
        warned = Warns;
        wasBusOff = node.BusOff;
    }

    void ICanHost.PassiveChanged() => interrupt |= ErrorPassiveInterrupt;

    /// <summary>Stores a frame that the acceptance filter passes, with as many of its bytes as fit.</summary>
    void Accept(TwaiFrame frame)
    {
        if (InReset || !Passes(frame)) return;
        var bytes = Encode(frame);
        int length = (frame.Extended ? 5 : 3) + (frame.Remote ? 0 : frame.Data.Length), stored = Math.Min(length, FifoBytes - fifoUsed);
        for (int i = 0; stored > i; ++i) fifo[(fifoRead + fifoUsed + i) % FifoBytes] = (byte)bytes[i];
        fifoUsed += stored;
        bool missed = length > stored;
        messages.Enqueue((stored, missed));
        interrupt |= ReceiveInterrupt;
        if (!missed) return;
        overrun = true;
        interrupt |= OverrunInterrupt;
    }

    /// <summary>
    /// The SJA1000 acceptance filter. Single filter: a standard frame's ID and RTR against ACR0 and the top of ACR1,
    /// its first two data bytes against ACR2 and ACR3; an extended frame's ID and RTR against all four. Dual filter:
    /// a standard frame passes filter 1 (ACR0, the top of ACR1, and its first data byte against the low nibbles of
    /// ACR1 and ACR3) or filter 2 (ACR2 and the top of ACR3); an extended frame's top 16 ID bits pass ACR0 and ACR1 or
    /// ACR2 and ACR3. A mask bit of 1 accepts either value.
    /// </summary>
    bool Passes(TwaiFrame frame)
    {
        bool Match(uint value, int register, uint bits = 0xFF) =>
            0 == ((value ^ acceptanceCode[register]) & ~acceptanceMask[register] & bits);
        uint rtr = frame.Remote ? 1u : 0;
        byte Data(int i) => frame.Data.Length > i && !frame.Remote ? frame.Data[i] : (byte)0;
        if (0 != (mode & SingleFilter))
        {
            if (frame.Extended)
            {
                uint id = frame.Id;
                return Match(id >> 21, 0) && Match(id >> 13, 1) && Match(id >> 5, 2) && Match((id & 0x1F) << 3 | rtr << 2, 3, 0xFC);
            }
            uint sid = frame.Id & 0x7FF;
            return Match(sid >> 3, 0) && Match((sid & 7) << 5 | rtr << 4, 1, 0xF0) && Match(Data(0), 2) && Match(Data(1), 3);
        }
        if (frame.Extended)
        {
            uint top = frame.Id >> 13;
            return (Match(top >> 8, 0) && Match(top, 1)) || (Match(top >> 8, 2) && Match(top, 3));
        }
        uint standard = frame.Id & 0x7FF;
        bool first = Match(standard >> 3, 0) && Match((standard & 7) << 5 | rtr << 4 | (uint)Data(0) >> 4, 1)
            && Match(Data(0) & 0xFu, 3, 0x0F);
        bool second = Match(standard >> 3, 2) && Match((standard & 7) << 5 | rtr << 4, 3, 0xF0);
        return first || second;
    }

    /// <summary>The frame registers' layout: frame information (FF bit 7, RTR bit 6, DLC bits 0 to 3), the
    /// identifier (2 bytes, standard; 4 bytes, extended; left-justified), then the data.</summary>
    static uint[] Encode(TwaiFrame frame)
    {
        var bytes = new uint[13];
        bytes[0] = (frame.Extended ? 0x80u : 0) | (frame.Remote ? 0x40u : 0) | (uint)(frame.LengthCode & 0xF);
        int at;
        if (frame.Extended)
        {
            uint id = frame.Id << 3;
            for (int i = 0; 4 > i; ++i) bytes[1 + i] = (id >> (24 - 8 * i)) & 0xFF;
            at = 5;
        }
        else
        {
            uint id = (frame.Id & 0x7FF) << 5;
            bytes[1] = id >> 8;
            bytes[2] = id & 0xE0;
            at = 3;
        }
        if (!frame.Remote)
            for (int i = 0; Math.Min(8, frame.Data.Length) > i; ++i) bytes[at + i] = frame.Data[i];
        return bytes;
    }

    static TwaiFrame Decode(uint[] bytes)
    {
        bool extended = 0 != (bytes[0] & 0x80), remote = 0 != (bytes[0] & 0x40);
        int dlc = (int)(bytes[0] & 0xF);
        uint id;
        int at;
        if (extended)
        {
            id = (bytes[1] << 24 | bytes[2] << 16 | bytes[3] << 8 | bytes[4]) >> 3;
            at = 5;
        }
        else
        {
            id = (bytes[1] << 8 | bytes[2]) >> 5;
            at = 3;
        }
        var data = remote ? [] : Enumerable.Range(0, Math.Min(8, dlc)).Select(i => (byte)bytes[at + i]).ToArray();
        return new TwaiFrame(id, extended, remote, data, dlc);
    }
}
