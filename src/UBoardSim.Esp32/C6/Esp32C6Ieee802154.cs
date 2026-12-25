// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Espressif does not document this radio's registers in the ESP32-C6 Technical Reference Manual. Their layout and meaning are
// from the driver it publishes in ESP-IDF v5.5: components/soc/esp32c6/register/soc/ieee802154_reg.h and ieee802154_struct.h,
// components/hal/include/hal/ieee802154_common_ll.h, and components/ieee802154/driver. Times and reset values are a real chip's
// (tools/measurements/c6_radio154).

using UBoardSim.Esp32.Network;
using UBoardSim.Esp32.Peripherals;
using UBoardSim.RiscV;

namespace UBoardSim.Esp32.C6;

/// <summary>
/// The ESP32-C6's 802.15.4 radio (0x600A3000), which Zigbee and Thread use: it sends the frame at DMA_TX_ADDR (a length byte, then
/// the frame), with the check sequence and, if asked, encryption added, receives into the buffer at DMA_RX_ADDR (the length byte,
/// the frame, and its strength and quality in place of the check sequence), filters frames by address, sends and awaits
/// acknowledgments, assesses the channel, measures its energy, and has two microsecond timers. Frames reach the other radios on
/// its <see cref="Air"/>.
/// <para>
/// An event is kept in EVENT_STATUS only if EVENT_EN has it, an abort only if its reason is enabled too, and writing 1 clears it.
/// RX_STATUS and TX_STATUS show the same abort reason. Not measured, for want of a second radio: when a receiver reports a frame
/// (here at the times its bits come), and what happens to frames that overlap (here both are lost). The coexistence arbiter with
/// Wi-Fi and Bluetooth, which take no air time here, never refuses.
/// </para>
/// </summary>
public sealed class Esp32C6Ieee802154 : EspDevice, IIeee802154Radio
{
    const uint Command = 0x00, Configuration = 0x04, Addresses = 0x08, AddressStride = 0x10, Channel = 0x48, Power = 0x4C,
        ScanDuration = 0x50, ScanConfiguration = 0x54, AcknowledgmentTimeout = 0x5C, EventEnable = 0x60, EventStatus = 0x64,
        ReceiveAbortEnable = 0x68, Pending = 0x6C, SendAbortEnable = 0x78, EnhancedReady = 0x7C, ReceiveStatus = 0x80, SendStatus = 0x84,
        RadioStatus = 0x88, ScheduleStatus = 0x8C, ReceivedLength = 0xA4, Timers = 0xA8, TimerStride = 8, SendAddress = 0xD0, ReceiveAddress = 0xE0,
        SecurityControl = 0x128, SecurityAddress = 0x12C, SecurityKey = 0x134, CounterClear = 0x180, Version = 0x184;

    // CONF.
    const uint AcknowledgesReceived = 1u << 0, SendsEnhanced = 1u << 1, AwaitsAcknowledgment = 1u << 3, Coordinator = 1u << 6,
        Promiscuous = 1u << 7, AnyVersion = 1u << 11,
        PendingForAll = 1u << 12;
    const int NetworkMask = 28, Networks = 4;

    /// <summary>The commands.</summary>
    const uint SendCommand = 0x41, ReceiveCommand = 0x42, AssessAndSendCommand = 0x43, ScanCommand = 0x44, StopCommand = 0x45,
        Timer0Start = 0x4C, Timer0Stop = 0x4D, Timer1Start = 0x4E, Timer1Stop = 0x4F;

    [Flags]
    enum Events : uint
    {
        Sent = 1 << 0, Received = 1 << 1, AcknowledgmentSent = 1 << 2, AcknowledgmentReceived = 1 << 3, ReceiveAborted = 1 << 4,
        SendAborted = 1 << 5, ScanDone = 1 << 6, Timer0 = 1 << 8, Timer1 = 1 << 9, SendDelimiter = 1 << 11, ReceiveDelimiter = 1 << 12,
        All = 0x1FFF,
    }

    // The abort reasons. The first ones are the reasons of a reception; while it waits for an acknowledgment they abort a send.
    const uint Stopped = 1, WrongCheck = 3, WrongLength = 4, NotAddressed = 5, NotAwaited = 8, NoAcknowledgment = 16,
        AcknowledgmentStopped = 17, SendStopped = 17, SecurityError = 19, ScanStopped = 25, ChannelBusy = 25;

    // The error counters, and their bits in DEBUG_CNT_CLR.
    const uint WrongCheckCount = 0x148, NotAddressedCount = 0x154, NoAcknowledgmentCount = 0x170, SecurityErrorCount = 0x178, ChannelBusyCount = 0x17C;
    static readonly (uint Counter, int Bit)[] CounterBits =
    [
        (0x168, 0), (0x17C, 1), (0x150, 2), (0x14C, 3), (0x178, 4), (0x174, 5), (0x164, 6), (0x170, 7), (0x160, 8), (0x16C, 9), (0x15C, 10),
        (0x158, 11), (0x154, 12), (0x148, 13), (0x144, 14),
    ];

    /// <summary>The registers after a reset, as a chip read them once Espressif's driver had started, without the driver's own values.</summary>
    static readonly (uint Offset, uint Value)[] AtReset =
    [
        (0x04, 0x1208_0002), (0x08, 0xFFFF), (0x0C, 0xFFFF), (0x18, 0xFFFF), (0x1C, 0xFFFF), (0x28, 0xFFFF), (0x2C, 0xFFFF), (0x38, 0xFFFF),
        (0x3C, 0xFFFF), (0x4C, 0x0F), (0x50, 0x0700_0008), (0x54, 0x0080_20AB), (0x58, 0x0280_00C0), (0x5C, 0x6C), (0x6C, 0x006C_0000),
        (0x7C, 0x006C_0000), (0x8C, 0x0014_0000), (0x90, 0x03), (0xC4, 0x0B), (0xC8, 0x001F_001F), (0xCC, 0x0F), (0xD4, 0x0001_0010), (0xE4, 0x0101_0002), (0xF0, 0x01),
        (0x100, 0x12), (0x104, 0x23), (0x108, 0x13), (0x110, 0x32), (0x114, 0x7F), (0x118, 0x02), (0x11C, 0x0001_2020),
    ];

    // The times, in microseconds. A frame's preamble begins so long after the command, or after a clear channel's assessment, that
    // its events come when the measured chip's did: the delimiter's a little before the delimiter is out, the end's with the end.
    const double PreambleAfterCommand = 78, PreambleAfterAssessment = 74, DelimiterEarly = 20, SettlingToReceive = 146, Turnaround = 192;

    // A scan lasts its number of 16-microsecond symbols and this.
    const double ScanOverhead = 101.6, Symbol = 16;
    const double TicksPerMicrosecond = 80;

    // RX_STATUS and TX_STATUS: the preamble detector's bit, which always reads 1, and the states a frame passes through.
    const uint PreambleMatch = 1u << 20, TakingFrame = 2u << 16, SendingFrame = 6;

    enum State
    {
        Idle, Settling, Listening, Assessing, Scanning, Sending, AwaitingAcknowledgment, Acknowledging,
    }

    readonly RegRam registers = new();
    readonly EngineTimer step = new(), hearing = new(), patience = new();
    readonly EngineTimer[] timers = [new(), new()];
    readonly ulong[] timerStarts = new ulong[2];
    ulong now;
    State state;
    uint events, reason;
    Ieee802154Transmission? sending, receiving;
    bool garbled, delimiterSent;
    int scanStrength;
    byte? sentSequence;
    bool enhancedReady, impatient;

    public Esp32C6Ieee802154()
    {
        ResetValues = AtReset;
        foreach (var (offset, value) in AtReset) registers.Set(offset, value);
        Air = new Ieee802154Air();
    }

    /// <summary>The air the radio is on: its own, until a design's boards share one.</summary>
    public Ieee802154Air Air
    {
        get => air;
        set
        {
            if (value == air) return;
            air?.Remove(this);
            air = value;
            air.Add(this);
        }
    }

    Ieee802154Air air = null!;

    /// <summary>The memory the frames are in.</summary>
    public IRiscVBus? Memory { get; set; }

    /// <summary>Called when timer 0 or 1 reaches its threshold, for the radio's event task matrix.</summary>
    public Action<int>? TimerElapsed { get; set; }

    public override ClockDomain? Clock => ClockDomain.Pll80;

    public override ulong InterruptSources => 0 != events ? 1ul : 0;

    public override ulong? NextDeadline
    {
        get
        {
            ulong? best = EngineTimer.Earliest(step.Deadline, hearing.Deadline);
            best = EngineTimer.Earliest(best, patience.Deadline);
            return EngineTimer.Earliest(best, EngineTimers.NextOf(timers));
        }
    }

    public override void Tick(ulong ticks)
    {
        // Each step begins the next, so time goes from one to the next and not past it.
        while (0 < ticks)
        {
            ulong part = NextDeadline is ulong deadline ? Math.Clamp(deadline, 1, ticks) : ticks;
            ticks -= part;
            now += part;
            hearing.Tick(part);
            step.Tick(part);
            patience.Tick(part);
            foreach (var timer in timers) timer.Tick(part);
        }
    }

    static ulong Ticks(double microseconds) => (ulong)Math.Round(microseconds * TicksPerMicrosecond);

    bool Configured(uint bit) => 0 != (registers.Read(Configuration) & bit);

    int Frequency => (int)(registers.Read(Channel) & 0x7F);

    public override uint Read(uint offset)
    {
        switch (offset)
        {
            case Command:
            case CounterClear: return 0;
            case EventStatus: return events;
            case ReceiveStatus: return PreambleMatch | reason << 4 | (receiving is not null && !hearingPreamble ? TakingFrame : 0);
            case SendStatus: return reason << 4 | (delimiterSent ? SendingFrame : 0) | registers.Read(SendStatus);
            // As read while listening and while idle; the other states' values are not measured.
            case RadioStatus: return State.Listening == state ? 0x0005_0205u : 0;
            case Timers + 4: return TimerValue(0);
            case Timers + TimerStride + 4: return TimerValue(1);
            case Version: return 0x0022_0622;
            default: return registers.Read(offset);
        }
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case Command: Run(value & 0xFF); break;
            case EventStatus: events &= ~value; break;
            case EnhancedReady: enhancedReady |= 0 != (value & 1); SendEnhancedIfReady(); break;
            case ScanConfiguration:
                registers.Set(offset, value & 0xFE00_FFFF | registers.Read(offset) & 0x01FF_0000);
                break;
            case CounterClear:
                foreach (var (counter, bit) in CounterBits)
                    if (0 != (value & 1u << bit)) registers.Set(counter, 0);
                break;
            case ReceiveStatus or SendStatus or ScheduleStatus or RadioStatus or Version or Timers + 4 or Timers + TimerStride + 4: break;
            default: registers.Set(offset, value); break;
        }
        return WriteEffect.None;
    }

    protected override void Clear()
    {
        CutSend();
        registers.ModuleReset();
        foreach (var timer in timers) timer.Cancel();
        Array.Clear(timerCounts);
        events = reason = 0;
        ToIdle();
    }

    void Raise(Events happened) => events |= (uint)happened & registers.Read(EventEnable) & (uint)Events.All;

    void Abort(Events kind, uint why)
    {
        reason = why;
        uint enabled = registers.Read(Events.SendAborted == kind ? SendAbortEnable : ReceiveAbortEnable);
        if (0 != (enabled >> (int)(why - 1) & 1)) Raise(kind);
    }

    void Count(uint counter) => registers.Set(counter, registers.Read(counter) + 1);

    /// <summary>Gives the radio a command, as a write to its command register or the event task matrix does.</summary>
    public void Run(uint command)
    {
        switch (command)
        {
            case SendCommand:
                Abandon();
                BeginSend(PreambleAfterCommand);
                break;
            case AssessAndSendCommand:
                Abandon();
                Scan(State.Assessing, Assessed);
                break;
            case ScanCommand:
                Abandon();
                Scan(State.Scanning, () =>
                {
                    ToIdle();
                    Raise(Events.ScanDone);
                });
                break;
            case ReceiveCommand:
                Abandon();
                state = State.Settling;
                step.Start(Ticks(SettlingToReceive), () => state = State.Listening);
                break;
            case StopCommand: Stop(); break;
            case Timer0Start: StartTimer(0, Events.Timer0); break;
            case Timer1Start: StartTimer(1, Events.Timer1); break;
            case Timer0Stop: StopTimer(0); break;
            case Timer1Stop: StopTimer(1); break;
        }
    }

    // Timers.

    readonly uint[] timerCounts = new uint[2];

    uint TimerValue(int n) => timers[n].Busy ? (uint)((now - timerStarts[n]) / (ulong)TicksPerMicrosecond) : timerCounts[n];

    void StartTimer(int n, Events elapsed)
    {
        uint threshold = registers.Read(Timers + TimerStride * (uint)n);
        timerStarts[n] = now;
        timers[n].Start(Ticks(threshold), () =>
        {
            timerCounts[n] = threshold;
            Raise(elapsed);
            TimerElapsed?.Invoke(n);
        });
    }

    void StopTimer(int n)
    {
        timerCounts[n] = TimerValue(n);
        timers[n].Cancel();
    }

    // What the radio does ends.

    void ToIdle()
    {
        state = State.Idle;
        step.Cancel();
        patience.Cancel();
        DropReception();
        delimiterSent = enhancedReady = turnedAround = impatient = false;
    }

    void DropReception()
    {
        hearing.Cancel();
        receiving = null;
        garbled = hearingPreamble = false;
    }

    void CutSend()
    {
        if (sending is { } transmission) air.End(transmission, true);
        sending = null;
    }

    // A new command takes the place of what the radio does.
    void Abandon()
    {
        CutSend();
        ToIdle();
    }

    void Stop()
    {
        var before = state;
        Abandon();
        switch (before)
        {
            case State.Settling or State.Listening: Abort(Events.ReceiveAborted, Stopped); break;
            case State.Sending or State.Assessing: Abort(Events.SendAborted, SendStopped); break;
            case State.AwaitingAcknowledgment: Abort(Events.SendAborted, Stopped); break;
            case State.Acknowledging: Abort(Events.ReceiveAborted, AcknowledgmentStopped); break;
            case State.Scanning: Abort(Events.ReceiveAborted, ScanStopped); break;
        }
    }

    // Channel assessment and energy scans.

    void Scan(State kind, Action done)
    {
        state = kind;
        scanStrength = Ieee802154Air.NoiseDbm;
        foreach (var heard in air.Heard(this, Frequency)) scanStrength = Math.Max(scanStrength, air.StrengthOf(heard));
        step.Start(Ticks(ScanOverhead + Symbol * (registers.Read(ScanDuration) & 0xFF_FFFF)), () =>
        {
            uint configuration = registers.Read(ScanConfiguration);
            bool strong = scanStrength > (sbyte)configuration, carrier = Ieee802154Air.NoiseDbm < scanStrength;
            bool busy = (configuration >> 14 & 3) switch { 0 => carrier, 1 => strong, 2 => carrier || strong, _ => carrier && strong };
            registers.Set(ScanConfiguration, configuration & 0xFE00_FFFF | (uint)(byte)scanStrength << 16 | (busy ? 1u << 24 : 0));
            done();
        });
    }

    void Assessed()
    {
        if (0 == (registers.Read(ScanConfiguration) & 1u << 24))
        {
            BeginSend(PreambleAfterAssessment);
            return;
        }
        ToIdle();
        Count(ChannelBusyCount);
        Abort(Events.SendAborted, ChannelBusy);
    }

    // Sending.

    void BeginSend(double preambleAfter)
    {
        state = State.Sending;
        step.Start(Ticks(preambleAfter), () =>
        {
            if (FrameToSend() is { } frame) PutOnAir(frame, Sent);
        });
    }

    /// <summary>The frame at DMA_TX_ADDR, encrypted if that is asked, with its check sequence; null, with the abort reported, if it
    /// cannot be encrypted.</summary>
    byte[]? FrameToSend()
    {
        uint address = registers.Read(SendAddress);
        int length = Math.Max(ReadMemory(address) & 0x7F, Ieee802154Frame.CheckLength);
        var frame = new byte[length];
        var content = frame.AsSpan(0, length - Ieee802154Frame.CheckLength);
        for (int i = 0; content.Length > i; ++i) content[i] = ReadMemory(address + 1 + (uint)i);
        uint security = registers.Read(SecurityControl);
        if (0 != (security & 1) && !Ieee802154Frame.Secure(content, (int)(security >> 8 & 0x7F), Bytes(SecurityKey, 16), BitConverter.ToUInt64(Bytes(SecurityAddress, 8))))
        {
            const uint ControlNotSet = 1, HeaderError = 3;
            registers.Set(SendStatus, (0 == content.Length || 0 == (content[0] & 1 << 3) ? ControlNotSet : HeaderError) << 16);
            ToIdle();
            Count(SecurityErrorCount);
            Abort(Events.SendAborted, SecurityError);
            return null;
        }
        AddCheck(frame);
        return frame;
    }

    static void AddCheck(byte[] frame)
    {
        ushort check = Ieee802154Frame.Check(frame.AsSpan(0, frame.Length - Ieee802154Frame.CheckLength));
        (frame[^2], frame[^1]) = ((byte)check, (byte)(check >> 8));
    }

    byte[] Bytes(uint offset, int count)
    {
        var bytes = new byte[count];
        for (int i = 0; count > i; ++i) bytes[i] = (byte)(registers.Read(offset + (uint)(i & ~3)) >> 8 * (i & 3));
        return bytes;
    }

    /// <summary>TXPOWER's level in dBm: 3 dB a step from -15 dBm at 3, and 20 dBm at 15.</summary>
    int PowerDbm => Math.Min(20, -15 + 3 * ((int)(registers.Read(Power) & 0x1F) - 3));

    void PutOnAir(byte[] frame, Action<byte[]> done)
    {
        sending = new Ieee802154Transmission(this, Frequency, PowerDbm, frame);
        air.Begin(sending);
        step.Start(Ticks(Ieee802154Transmission.PreambleMicroseconds - DelimiterEarly), () =>
        {
            delimiterSent = true;
            Raise(Events.SendDelimiter);
            step.Start(Ticks(DelimiterEarly + Ieee802154Transmission.ByteMicroseconds * (1 + frame.Length)), () =>
            {
                delimiterSent = false;
                air.End(sending);
                sending = null;
                done(frame);
            });
        });
    }

    void Sent(byte[] frame)
    {
        Raise(Events.Sent);
        var header = new Ieee802154Frame(frame);
        if (!header.AcknowledgmentRequested || !Configured(AwaitsAcknowledgment))
        {
            ToIdle();
            return;
        }
        state = State.AwaitingAcknowledgment;
        sentSequence = header.Sequence;
        patience.Start(Ticks(Symbol * (registers.Read(AcknowledgmentTimeout) & 0xFFFF)), () =>
        {
            // A frame that has begun is heard to its end.
            if (receiving is null) GiveUp();
            else impatient = true;
        });
    }

    void GiveUp()
    {
        ToIdle();
        Count(NoAcknowledgmentCount);
        Abort(Events.SendAborted, NoAcknowledgment);
    }

    // Receiving.

    bool hearingPreamble;

    public void FrameBegins(Ieee802154Transmission transmission)
    {
        if (Frequency != transmission.Frequency) return;
        if (state is State.Scanning or State.Assessing) scanStrength = Math.Max(scanStrength, air.StrengthOf(transmission));
        if (state is not (State.Listening or State.AwaitingAcknowledgment)) return;
        if (receiving is not null || air.Heard(this, Frequency).Any())
        {
            garbled = true;
            return;
        }
        receiving = transmission;
        garbled = false;
        hearingPreamble = true;
        hearing.Start(Ticks(Ieee802154Transmission.PreambleMicroseconds), HearHeader);
    }

    bool Lost => garbled || receiving is not { Cut: false };

    void HearHeader()
    {
        hearingPreamble = false;
        if (Lost)
        {
            ReceptionFailed(null);
            return;
        }
        Raise(Events.ReceiveDelimiter);
        var frame = receiving!.Frame;
        var header = new Ieee802154Frame(frame);
        int heard = 1 + Math.Min(frame.Length, Math.Max(2, header.AddressedLength));
        hearing.Start(Ticks(Ieee802154Transmission.ByteMicroseconds * heard), () =>
        {
            const int Shortest = 3;
            if (Lost || Shortest > frame.Length)
            {
                if (!Lost) ReceptionFailed(WrongLength);
                else HearRest(frame, frame.Length + 1 - heard);
            }
            else if (Refuses(header) is uint why) ReceptionFailed(why);
            else HearRest(frame, frame.Length + 1 - heard);
        });
    }

    void HearRest(byte[] frame, int bytes) => hearing.Start(Ticks(Ieee802154Transmission.ByteMicroseconds * bytes), () =>
    {
        if (Lost) ReceptionFailed(WrongCheck);
        else Take(frame);
    });

    // The radio goes on listening, unless its wait for an acknowledgment is over.
    void ReceptionFailed(uint? why)
    {
        DropReception();
        if (why is uint reported)
        {
            if (WrongCheck == reported) Count(WrongCheckCount);
            if (NotAddressed == reported) Count(NotAddressedCount);
            Abort(State.AwaitingAcknowledgment == state ? Events.SendAborted : Events.ReceiveAborted, reported);
        }
        if (impatient) GiveUp();
    }

    /// <summary>Why the radio does not take a frame with this header, or null if it does.</summary>
    uint? Refuses(in Ieee802154Frame header)
    {
        if (State.AwaitingAcknowledgment == state)
        {
            return Ieee802154FrameType.Acknowledgment == header.Type && header.Complete && header.Sequence == sentSequence ? null : NotAwaited;
        }
        if (Configured(Promiscuous)) return null;
        if (!header.Complete || Ieee802154FrameType.Command < header.Type || 3 == header.Version && !Configured(AnyVersion)) return NotAddressed;
        if (Ieee802154FrameType.Acknowledgment == header.Type) return NotAwaited;
        for (int n = 0; Networks > n; ++n)
            if (Configured(1u << NetworkMask + n) && IsFor((uint)n, header)) return null;
        return NotAddressed;
    }

    // IEEE 802.15.4-2020, 6.6.2: the third level of filtering.
    bool IsFor(uint network, in Ieee802154Frame header)
    {
        uint at = Addresses + AddressStride * network;
        var (shortAddress, pan) = ((ushort)registers.Read(at), (ushort)registers.Read(at + 4));
        ulong extended = registers.Read(at + 8) | (ulong)registers.Read(at + 12) << 32;
        if (Ieee802154FrameType.Beacon == header.Type) return Ieee802154Frame.Broadcast == pan || header.SourcePan == pan;
        if (header.DestinationPan is ushort to && Ieee802154Frame.Broadcast != to && pan != to) return false;
        if (header.DestinationShort is ushort target) return Ieee802154Frame.Broadcast == target || shortAddress == target;
        if (header.DestinationExtended is ulong chip) return extended == chip;
        return header.DestinationPan is not null || Configured(Coordinator) && header.SourcePan == pan;
    }

    void Take(byte[] frame)
    {
        const byte BestQuality = 0xFF;
        sbyte strength = (sbyte)Math.Clamp(air.StrengthOf(receiving!), sbyte.MinValue, sbyte.MaxValue);
        DropReception();
        uint address = registers.Read(ReceiveAddress);
        WriteMemory(address, (byte)frame.Length);
        for (int i = 0; frame.Length - Ieee802154Frame.CheckLength > i; ++i) WriteMemory(address + 1 + (uint)i, frame[i]);
        WriteMemory(address + (uint)frame.Length - 1, (byte)strength);
        WriteMemory(address + (uint)frame.Length, BestQuality);
        registers.Set(ReceivedLength, (uint)frame.Length);
        if (State.AwaitingAcknowledgment == state)
        {
            ToIdle();
            Raise(Events.AcknowledgmentReceived);
            return;
        }
        ToIdle();
        var header = new Ieee802154Frame(frame);
        bool enhanced = 2 == header.Version, requestsData = header.RequestsData(frame);
        if (header.AcknowledgmentRequested && Ieee802154FrameType.Acknowledgment != header.Type && Configured(enhanced ? SendsEnhanced : AcknowledgesReceived))
        {
            state = State.Acknowledging;
            step.Start(Ticks(Turnaround), () =>
            {
                if (enhanced) AwaitEnhanced();
                else Acknowledge(header.Sequence ?? 0, Configured(PendingForAll) || requestsData);
            });
        }
        Raise(Events.Received);
    }

    // Acknowledging.

    // The program says whether data waits for the sender, once the frame is in; the acknowledgment tells it if it asked.
    void Acknowledge(byte sequence, bool tellsPending)
    {
        const byte FramePending = 1 << 4;
        var frame = new byte[3 + Ieee802154Frame.CheckLength];
        frame[0] = (byte)((int)Ieee802154FrameType.Acknowledgment | (tellsPending && 0 != (registers.Read(Pending) & 1) ? FramePending : 0));
        frame[2] = sequence;
        AddCheck(frame);
        PutOnAir(frame, AcknowledgmentSent);
    }

    void AcknowledgmentSent(byte[] frame)
    {
        ToIdle();
        Raise(Events.AcknowledgmentSent);
    }

    // The program makes an enhanced acknowledgment and says when it is ready; if it is late, so is the frame, or it is given up.
    void AwaitEnhanced()
    {
        turnedAround = true;
        patience.Start(Ticks(Symbol * (registers.Read(Pending) >> 16)), () =>
        {
            turnedAround = false;
            ToIdle();
            Abort(Events.ReceiveAborted, NoAcknowledgment);
        });
        SendEnhancedIfReady();
    }

    bool turnedAround;

    void SendEnhancedIfReady()
    {
        if (State.Acknowledging != state)
        {
            enhancedReady = turnedAround = false;
            return;
        }
        if (!turnedAround || !enhancedReady) return;
        turnedAround = enhancedReady = false;
        patience.Cancel();
        if (FrameToSend() is { } frame) PutOnAir(frame, AcknowledgmentSent);
    }

    // Memory. An address without memory reads as 0 and takes nothing.

    byte ReadMemory(uint address)
    {
        try
        {
            return Memory?.Read8(address) ?? 0;
        }
        catch (RiscVBusException)
        {
            return 0;
        }
    }

    void WriteMemory(uint address, byte value)
    {
        try
        {
            Memory?.Write8(address, value);
        }
        catch (RiscVBusException)
        {
        }
    }
}

/// <summary>The radio's own event task matrix (0x600A8800): each channel gives the radio a command when one of its timers elapses, for
/// frames sent and received at a set time. Only the events and tasks Espressif's driver uses are known.</summary>
public sealed class Esp32C6RadioEventMatrix : EspDevice
{
    const uint Enable = 0x00, EnableSet = 0x04, EnableClear = 0x08, Channel0 = 0x18, ChannelStride = 8;
    const int Channels = 16;
    const uint Timer1Event = 58, Timer0Event = 59;
    readonly RegRam registers = new();
    readonly Esp32C6Ieee802154 radio;

    public Esp32C6RadioEventMatrix(Esp32C6Ieee802154 radio)
    {
        this.radio = radio;
        radio.TimerElapsed = timer => Happened(0 == timer ? Timer0Event : Timer1Event);
    }

    void Happened(uint what)
    {
        for (int n = 0; Channels > n; ++n)
        {
            uint at = Channel0 + ChannelStride * (uint)n;
            if (0 == (registers.Read(Enable) & 1u << n) || what != registers.Read(at)) continue;
            // The tasks: assess the channel and send, receive, and send.
            uint command = registers.Read(at + 4) switch { 64 => 0x43u, 65 => 0x42, 68 => 0x41, _ => 0 };
            if (0 != command) radio.Run(command);
        }
    }

    public override uint Read(uint offset) => offset is EnableSet or EnableClear ? 0 : registers.Read(offset);

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case EnableSet: registers.Set(Enable, registers.Read(Enable) | value); break;
            case EnableClear: registers.Set(Enable, registers.Read(Enable) & ~value); break;
            default: registers.Set(offset, value); break;
        }
        return WriteEffect.None;
    }

    protected override void Clear() => registers.ModuleReset();
}
