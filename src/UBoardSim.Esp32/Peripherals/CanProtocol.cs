// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>What a CAN node reports to its registers.</summary>
public interface ICanHost
{
    /// <summary>The frame to send, when its start of frame is about to go out.</summary>
    TwaiFrame FrameToSend { get; }

    bool ListenOnly { get; }

    /// <summary>Whether a listening node's error and overload flags stay off the bus.</summary>
    bool ListensInSilence { get; }

    /// <summary>Whether a frame counts as sent without an acknowledgment.</summary>
    bool SelfTest { get; }

    /// <summary>The frame was sent and acknowledged.</summary>
    void Sent();

    /// <summary>A frame of another node's was valid.</summary>
    void Received(TwaiFrame frame);

    /// <summary>The frame being sent met an error; it is sent again unless this ends the request.</summary>
    void SendingFailed();

    /// <summary>The bit in which arbitration was lost, 0 for the identifier's first.</summary>
    void ArbitrationLost(int bit);

    /// <summary>A bus error, in the SJA1000's coding (error code capture).</summary>
    void BusError(uint code);

    /// <summary>TEC, REC, or bus-off changed.</summary>
    void CountersChanged();

    void PassiveChanged();
}

/// <summary>
/// CAN 2.0's protocol in one node, a bit at a time: <see cref="Sample"/> takes the bus's level at a bit's sample point, and
/// <see cref="Drive"/> is then what the node puts on the bus in the next bit. It stuffs bits, checks and sends the CRC,
/// acknowledges, arbitrates, signals errors and overloads, and counts them (ISO 11898-1). Where the standard leaves
/// something open, and where the chip departs from it, the node does what an ESP32-C3's and an ESP32-C6's TWAI did
/// (tools/measurements/can_lines): the C3's error flags go out in listen-only mode too; the first 11 recessive bits after
/// reset mode count TEC down by 1; and after 128 a node goes error passive only at its next error, its next good frame,
/// or the end of an error delimiter.
/// </summary>
public sealed class CanProtocol(ICanHost host)
{
    enum State { WaitForIdle, Idle, Frame, CrcDelimiter, AckSlot, AckDelimiter, EndOfFrame, Intermission, Suspend, Flag, FlagOver, Delimiter }

    /// <summary>What the status register says of the node: idle, receiving, transmitting, or waiting for the bus to be idle.</summary>
    public enum Activity { Idle, Receiving, Transmitting, Waiting }

    // Error codes: the type in bits 6 and 7, the direction in bit 5 (1 receiving), and the segment.
    const uint BitError = 0, FormError = 1, StuffError = 2, OtherError = 3;
    const uint ActiveFlagSegment = 17, SuperpositionSegment = 19, DelimiterSegment = 23, CrcDelimiterSegment = 24, AckSlotSegment = 25,
        EndOfFrameSegment = 26, AckDelimiterSegment = 27, OverloadSegment = 28;

    const int StandardHeader = 19, ExtendedHeader = 39, CrcBits = 15;

    State state = State.WaitForIdle;
    int count;                      // the bits the state has lasted
    readonly List<bool> bits = [];  // the frame's bits without stuff bits
    bool[] sending = [];
    bool transmitting, wasTransmitter, crcWrong, overload, passiveFlag, flagLevel, lastLevel, ackPassive;
    int run;                        // equal levels at the end of the stuffed bits
    int dominantRun;                // dominant bits since a flag ended

    /// <summary>The level the node drives: true is recessive.</summary>
    public bool Drive { get; private set; } = true;

    public Activity Doing { get; private set; } = Activity.Waiting;

    /// <summary>Whether a frame waits to be sent.</summary>
    public bool Requested { get; set; }

    /// <summary>Whether a frame of the node's own is on the bus.</summary>
    public bool Sending => transmitting;

    /// <summary>Set when the request is to end once its next attempt begins (the attempt is made all the same).</summary>
    public bool EndAtNextStart { get; set; }

    /// <summary>Raised when <see cref="EndAtNextStart"/> took effect.</summary>
    public Action? EndedAtStart { get; set; }

    public int TxErrors { get; set; }
    public int RxErrors { get; set; }
    public bool Passive { get; private set; }
    public bool BusOff { get; set; }

    /// <summary>In reset mode the node neither drives the bus nor waits for it to be idle; a frame under way is still followed.</summary>
    public bool Held { get; private set; } = true;

    /// <summary>Whether nothing happens until the bus's level changes or a frame is to be sent.</summary>
    public bool AtRest => State.Idle == state && !Requested || Held && State.WaitForIdle == state;

    /// <summary>Whether the next recessive to dominant edge is a start of frame.</summary>
    public bool AwaitsStart => state is State.Idle or State.WaitForIdle or State.Suspend || State.Intermission == state && 2 == count;

    /// <summary>Whether the node's own start of frame is due in the next bit.</summary>
    public bool AboutToStart => State.Frame == state && transmitting && 0 == bits.Count;

    /// <summary>The state after a reset of the module.</summary>
    public void Restart()
    {
        state = State.WaitForIdle;
        count = 0;
        Doing = Activity.Waiting;
        Drive = Held = true;
        TxErrors = RxErrors = 0;
        Requested = EndAtNextStart = Passive = BusOff = transmitting = wasTransmitter = false;
    }

    public void EnterReset()
    {
        Held = true;
        Drive = true;
        Requested = EndAtNextStart = false;
        if (!transmitting) return;
        transmitting = wasTransmitter = false;
        Doing = Activity.Receiving;
    }

    public void LeaveReset()
    {
        Held = false;
        if (State.WaitForIdle == state) Doing = Activity.Waiting;
        FollowPassive();
    }

    /// <summary>The node leaves the bus: TEC counts 128 times 11 recessive bits from 128 down.</summary>
    public void GoBusOff()
    {
        BusOff = true;
        Passive = false;
        TxErrors = 128;
        RxErrors = 0;
        EnterReset();
        state = State.WaitForIdle;
        count = 0;
        if (Activity.Waiting != Doing) Doing = Activity.Receiving;
        host.CountersChanged();
    }

    void FollowPassive()
    {
        bool passive = !BusOff && (127 < TxErrors || 127 < RxErrors);
        if (passive == Passive) return;
        Passive = passive;
        host.PassiveChanged();
    }

    void Enter(State next)
    {
        state = next;
        count = 0;
    }

    /// <summary>The bus's level at the sample point of the bit in which the node drove <see cref="Drive"/>.</summary>
    public void Sample(bool level)
    {
        switch (state)
        {
            case State.WaitForIdle: WaitForIdle(level); break;
            case State.Idle or State.Suspend: BetweenFrames(level); break;
            case State.Frame: FrameBit(level); break;
            case State.CrcDelimiter:
                if (!level) Error(FormError, CrcDelimiterSegment);
                else
                {
                    Enter(State.AckSlot);
                    if (!transmitting && !crcWrong && !host.ListenOnly && !Held)
                    {
                        Drive = false;
                        Doing = Activity.Transmitting;
                    }
                }
                break;
            case State.AckSlot: AckSlot(level); break;
            case State.AckDelimiter:
                if (crcWrong) SignalError();
                else if (!level) Error(FormError, AckDelimiterSegment);
                else Enter(State.EndOfFrame);
                break;
            case State.EndOfFrame: EndOfFrame(level); break;
            case State.Intermission: Intermission(level); break;
            case State.Flag: Flag(level); break;
            case State.FlagOver: FlagOver(level); break;
            case State.Delimiter: Delimiter(level); break;
        }
        if (Held) Drive = true;
    }

    void WaitForIdle(bool level)
    {
        if (Held) return;
        if (!level)
        {
            count = 0;
            return;
        }
        if (11 > ++count) return;
        count = 0;
        bool recovered = BusOff && 1 >= TxErrors;
        if (0 < TxErrors) --TxErrors;
        if (BusOff && !recovered) return;
        if (recovered) BusOff = false;
        else
        {
            state = State.Idle;
            Doing = Activity.Idle;
            FollowPassive();
            StartIfRequested();
        }
        host.CountersChanged();
    }

    void BetweenFrames(bool level)
    {
        if (!level) StartReceiving();
        else if (State.Idle == state) StartIfRequested();
        else if (8 == ++count)
        {
            Enter(State.Idle);
            StartIfRequested();
        }
    }

    /// <summary>A start of frame of another node's.</summary>
    void StartReceiving()
    {
        BeginFrame(false);
        Doing = Activity.Receiving;
        FrameBit(false);
    }

    void StartIfRequested()
    {
        if (!Requested || Held) return;
        sending = BitsOf(host.FrameToSend);
        BeginFrame(true);
        Doing = Activity.Transmitting;
        Drive = false;
        if (!EndAtNextStart) return;
        EndAtNextStart = Requested = false;
        EndedAtStart?.Invoke();
    }

    void BeginFrame(bool asTransmitter)
    {
        Enter(State.Frame);
        bits.Clear();
        run = 0;
        transmitting = wasTransmitter = asTransmitter;
        crcWrong = false;
    }

    bool Extended => 13 < bits.Count && bits[13];

    /// <summary>The bits before the CRC, known once the data length code has come.</summary>
    int? Length()
    {
        if (14 > bits.Count) return null;
        int header = Extended ? ExtendedHeader : StandardHeader;
        if (header > bits.Count) return null;
        bool remote = bits[Extended ? 32 : 12];
        return header + (remote ? 0 : 8 * Math.Min(8, (int)Field(header - 4, 4)));
    }

    uint Field(int first, int length)
    {
        uint value = 0;
        for (int i = 0; length > i; ++i) value = value << 1 | (bits[first + i] ? 1u : 0);
        return value;
    }

    void FrameBit(bool level)
    {
        int at = bits.Count;
        // The arbitration field: the identifier through RTR, and an extended frame's SRR and IDE within it.
        bool arbitrates = transmitting && 0 < at && (sending[13] ? 32 : 12) >= at;
        if (5 == run)
        {
            if (level == lastLevel)
            {
                if (transmitting && !arbitrates) Error(BitError, Segment(at));
                else Error(StuffError, Segment(at), counts: !arbitrates);
                return;
            }
            lastLevel = level;
            run = 1;
        }
        else
        {
            if (transmitting && level != Drive)
            {
                if (!arbitrates || level)
                {
                    Error(BitError, Segment(at));
                    return;
                }
                transmitting = wasTransmitter = false;
                Doing = Activity.Receiving;
                host.ArbitrationLost(at - 1);
            }
            run = 0 < at && level == lastLevel ? run + 1 : 1;
            lastLevel = level;
            bits.Add(level);
            if (Length() + CrcBits == bits.Count && Crc(bits, bits.Count) is not 0)
            {
                crcWrong = true;
                host.BusError(OtherError << 6 | 0x20 | CrcDelimiterSegment);
            }
        }
        bool done = Length() + CrcBits == bits.Count && 5 != run;
        if (done) Enter(State.CrcDelimiter);
        Drive = !transmitting || done || (5 == run ? !lastLevel : sending[bits.Count]);
    }

    /// <summary>The CRC register after the first <paramref name="length"/> bits: 0 after a frame and its CRC.</summary>
    static uint Crc(List<bool> bits, int length)
    {
        uint crc = 0;
        for (int i = 0; length > i; ++i)
        {
            bool next = bits[i] != (0 != (crc & 0x4000));
            crc = crc << 1 & 0x7FFF;
            if (next) crc ^= 0x4599;
        }
        return crc;
    }

    static bool[] BitsOf(TwaiFrame frame)
    {
        var bits = new List<bool>();
        void Add(uint value, int length)
        {
            while (0 < length--) bits.Add(0 != (value >> length & 1));
        }
        Add(0, 1);
        if (frame.Extended)
        {
            Add(frame.Id >> 18, 11);
            Add(3, 2);
            Add(frame.Id & 0x3FFFF, 18);
            Add(frame.Remote ? 1u : 0, 1);
            Add(0, 2);
        }
        else
        {
            Add(frame.Id, 11);
            Add(frame.Remote ? 1u : 0, 1);
            Add(0, 2);
        }
        Add((uint)frame.LengthCode, 4);
        if (!frame.Remote)
            foreach (byte value in frame.Data) Add(value, 8);
        Add(Crc(bits, bits.Count), CrcBits);
        return [.. bits];
    }

    TwaiFrame Frame()
    {
        bool extended = Extended, remote = bits[extended ? 32 : 12];
        int header = extended ? ExtendedHeader : StandardHeader, code = (int)Field(header - 4, 4);
        var data = new byte[remote ? 0 : Math.Min(8, code)];
        for (int i = 0; data.Length > i; ++i) data[i] = (byte)Field(header + 8 * i, 8);
        return new TwaiFrame(extended ? Field(1, 11) << 18 | Field(14, 18) : Field(1, 11), extended, remote, data, code);
    }

    /// <summary>The segment of the frame's bit <paramref name="at"/> in the error code.</summary>
    uint Segment(int at) => at switch
    {
        0 => 3,
        <= 8 => 2,
        <= 11 => 6,
        12 => 4,
        13 => 5,
        _ when Length() <= at => 8,
        _ when Extended => at switch { <= 18 => 7, <= 26 => 15, <= 31 => 14, 32 => 12, 33 => 13, 34 => 9, <= 38 => 11, _ => 10 },
        14 => 9,
        <= 18 => 11,
        _ => 10,
    };

    void AckSlot(bool level)
    {
        bool acknowledged = !Drive;
        Drive = true;
        Enter(State.AckDelimiter);
        if (transmitting)
        {
            if (!level || host.SelfTest) return;
            // An error-passive node that hears no acknowledgment, and no dominant bit in its error flag, does not count it.
            ackPassive = 127 < TxErrors;
            Error(OtherError, AckSlotSegment, counts: !ackPassive);
        }
        else if (acknowledged && level) Error(BitError, AckSlotSegment);
        else if (acknowledged && 0 < RxErrors)
        {
            RxErrors = 127 < RxErrors ? 127 : RxErrors - 1;
            host.CountersChanged();
            FollowPassive();
        }
    }

    void EndOfFrame(bool level)
    {
        bool last = 7 == ++count;
        if (!level && (transmitting || !last))
        {
            Error(FormError, EndOfFrameSegment);
            return;
        }
        if (!last) return;
        if (transmitting)
        {
            transmitting = false;
            if (0 < TxErrors)
            {
                --TxErrors;
                host.CountersChanged();
                FollowPassive();
            }
            host.Sent();
        }
        else host.Received(Frame());
        if (level) Enter(State.Intermission);
        else StartOverload();
    }

    void Intermission(bool level)
    {
        if (!level && 2 > count)
        {
            StartOverload();
            return;
        }
        if (3 > ++count && level) return;
        if (!level)
        {
            StartReceiving();
            return;
        }
        Enter(wasTransmitter && Passive ? State.Suspend : State.Idle);
        Doing = Activity.Idle;
        if (State.Idle == state) StartIfRequested();
    }

    void Error(uint type, uint segment, bool counts = true)
    {
        host.BusError(type << 6 | (wasTransmitter ? 0 : 0x20u) | segment);
        SignalError(counts);
    }

    /// <summary>Counts an error and starts its flag.</summary>
    void SignalError(bool counts = true)
    {
        FollowPassive();
        bool sender = transmitting;
        transmitting = false;
        if (counts) Count(wasTransmitter ? 8 : 1);
        if (sender) host.SendingFailed();
        if (BusOff) return;
        StartFlag(false);
    }

    void StartOverload() => StartFlag(true);

    void StartFlag(bool isOverload)
    {
        overload = isOverload;
        passiveFlag = Passive && !isOverload || host.ListenOnly && host.ListensInSilence;
        if (!Held) Doing = Activity.Transmitting;
        Drive = passiveFlag;
        Enter(State.Flag);
    }

    void Count(int errors)
    {
        if (wasTransmitter)
        {
            TxErrors += errors;
            if (255 < TxErrors)
            {
                GoBusOff();
                return;
            }
        }
        else if (host.ListenOnly || 127 < RxErrors) return;
        else RxErrors += errors;
        host.CountersChanged();
    }

    void Flag(bool level)
    {
        if (passiveFlag)
        {
            // Six equal bits end a passive flag.
            count = 0 < count && level == flagLevel ? count + 1 : 1;
            flagLevel = level;
            if (!level && ackPassive)
            {
                ackPassive = false;
                Count(8);
                if (BusOff) return;
            }
        }
        else if (level && !Held)
        {
            // After a CRC error the controller reports no other error of the frame.
            if (!crcWrong) host.BusError((wasTransmitter ? 0 : 0x20u) | (overload ? OverloadSegment : ActiveFlagSegment));
            FollowPassive();
            Count(8);
            if (!BusOff) StartFlag(false);
            return;
        }
        else ++count;
        if (6 > count) return;
        ackPassive = false;
        Drive = true;
        dominantRun = 0;
        Enter(State.FlagOver);
    }

    void FlagOver(bool level)
    {
        if (level)
        {
            Enter(State.Delimiter);
            count = 1;
            return;
        }
        ++dominantRun;
        if (1 == dominantRun && !wasTransmitter && !overload) Count(8);
        if (0 != dominantRun % 8) return;
        if (!crcWrong) host.BusError(FormError << 6 | (wasTransmitter ? 0 : 0x20u) | SuperpositionSegment);
        Count(8);
    }

    void Delimiter(bool level)
    {
        ++count;
        if (!level)
        {
            if (8 == count) StartOverload();
            else Error(FormError, DelimiterSegment);
            return;
        }
        if (8 > count) return;
        FollowPassive();
        Enter(State.Intermission);
    }
}
