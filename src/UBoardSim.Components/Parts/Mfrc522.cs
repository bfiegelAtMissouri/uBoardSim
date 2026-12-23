// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// References: MFRC522 Standard performance MIFARE and NTAG frontend data sheet, rev. 3.9 (NXP); ISO/IEC 14443-2 and -3 (type A's bit time,
// frames, and frame delay time).

namespace UBoardSim.Components;

/// <summary>
/// An MFRC522 RFID reader, version 2.0, on SPI (as on the RC522 modules) and the <see cref="MifareClassicCard"/> that can be held at it. On SPI, a transaction starts with NSS low; its first byte is an address, (register &lt;&lt; 1) with bit 7
/// set for a read. In a read, each later byte is the next address, and the reader answers each with the register
/// named before it; in a write, each later byte is data for the register. Modeled: every command, the FIFO with its water
/// level, the error, status, and interrupt bits, IRQ, the timer unit, soft power-down, the self-test, CRC_A added and checked by TxModeReg and
/// RxModeReg, and the antenna's drivers, without which no card has power.
/// <para>A frame takes its bits' time at 106 kBd, and the card answers after ISO/IEC 14443-3's frame delay time of a request, about 90 us
/// (for reads, writes, and authentication the standard sets only a minimum, and the time a card takes to program its memory is not
/// modeled). Nothing tells how long a CRC, a self-test, or a memory command takes: none here.</para>
/// <para>What the data sheet leaves open: with RxCRCEn set, the two CRC bytes of an answer stay out of the FIFO; the time the crystal
/// takes to start after a reset is left out. Not modeled: collisions and RxAlign, since there is one card; the speeds above 106 kBd, which
/// a MIFARE Classic card does not answer; the timer's gating by MFIN and AUX1; the test signals; and what the modulation, gain, and
/// threshold registers do to the reading distance, which are memory.</para>
/// <para>Without a clock, everything a command starts is over at once.</para>
/// </summary>
public sealed class Mfrc522 : ISpiDevice, ISelfTimedPart
{
    private const int CommandReg = 0x01, ComIEnReg = 0x02, DivIEnReg = 0x03, ComIrqReg = 0x04, DivIrqReg = 0x05, ErrorReg = 0x06,
        Status1Reg = 0x07, Status2Reg = 0x08, FifoDataReg = 0x09, FifoLevelReg = 0x0A, WaterLevelReg = 0x0B, ControlReg = 0x0C,
        BitFramingReg = 0x0D, CollReg = 0x0E, ModeReg = 0x11, TxModeReg = 0x12, RxModeReg = 0x13, TxControlReg = 0x14, DemodReg = 0x19,
        CrcResultRegH = 0x21, CrcResultRegL = 0x22, TModeReg = 0x2A, TPrescalerReg = 0x2B, TReloadRegH = 0x2C, TReloadRegL = 0x2D,
        TCounterValRegH = 0x2E, TCounterValRegL = 0x2F, AutoTestReg = 0x36, VersionReg = 0x37;

    private const byte Idle = 0x00, Mem = 0x01, GenerateRandomId = 0x02, CalcCrc = 0x03, Transmit = 0x04, NoCommandChange = 0x07,
        ReceiveFrame = 0x08, Transceive = 0x0C, MfAuthent = 0x0E, SoftReset = 0x0F;

    /// <summary>ComIrqReg's bits, which are ComIEnReg's too.</summary>
    private const byte TxIrq = 0x40, RxIrq = 0x20, IdleIrq = 0x10, HiAlertIrq = 0x08, LoAlertIrq = 0x04, ErrIrq = 0x02, TimerIrq = 0x01;

    /// <summary>DivIrqReg's CRCIRq.</summary>
    private const byte CrcIrq = 0x04;

    /// <summary>ErrorReg's bits.</summary>
    private const byte WrErr = 0x80, BufferOvfl = 0x10, CrcErr = 0x04;

    /// <summary>CommandReg's PowerDown, and Status2Reg's MFCrypto1On.</summary>
    private const byte PowerDown = 0x10, Enciphering = 0x08;

    private const int FifoBytes = 64, InternalBytes = 25;

    private const double CarrierHertz = 13.56e6;

    /// <summary>A bit at 106 kBd: 128 periods of the carrier.</summary>
    private const double BitSeconds = 128 / CarrierHertz;

    /// <summary>1024 periods of the 27.12 MHz crystal, after which the chip is ready (sections 8.6.2 and 8.8.2).</summary>
    private const double WakeSeconds = 1024 / 27.12e6;

    /// <summary>The reader's shortest pause between a card's frame and its own next one (ISO/IEC 14443-3).</summary>
    private const double ReaderPauseSeconds = 1172 / CarrierHertz;

    /// <summary>How much early a time counts as reached: a simulation's timers run up to 1 ns early, and the times are rounded.</summary>
    private const double Rounding = 2e-9;

    /// <summary>The registers that do not start at 0 (section 9.3); of the ones whose value the data sheet does not give, CollReg starts with no
    /// collision.</summary>
    private static readonly (int Register, byte Value)[] ResetValues =
    [
        (CommandReg, 0x20), (ComIEnReg, 0x80), (ComIrqReg, 0x14), (WaterLevelReg, 0x08), (ControlReg, 0x10), (CollReg, 0xA0),
        (ModeReg, 0x3F), (TxControlReg, 0x80), (0x16, 0x10), (0x17, 0x84), (0x18, 0x84), (DemodReg, 0x4D), (0x1C, 0x62), (0x1F, 0xEB),
        (CrcResultRegH, 0xFF), (CrcResultRegL, 0xFF), (0x23, 0x88), (0x24, 0x26), (0x25, 0x87), (0x26, 0x48), (0x27, 0x88), (0x28, 0x20),
        (0x29, 0x20), (0x33, 0x80), (AutoTestReg, 0x40), (VersionReg, 0x92), (0x3C, 0xFF), (0x3E, 0x03),
    ];

    /// <summary>What the digital self-test leaves in the FIFO of version 2.0 (section 16.1.1).</summary>
    private static readonly byte[] SelfTestResult =
    [
        0x00, 0xEB, 0x66, 0xBA, 0x57, 0xBF, 0x23, 0x95, 0xD0, 0xE3, 0x0D, 0x3D, 0x27, 0x89, 0x5C, 0xDE,
        0x9D, 0x3B, 0xA7, 0x00, 0x21, 0x5B, 0x89, 0x82, 0x51, 0x3A, 0xEB, 0x02, 0x0C, 0xA5, 0x00, 0x49,
        0x7C, 0x84, 0x4D, 0xB3, 0xCC, 0xD2, 0x1B, 0x81, 0x5D, 0x48, 0x76, 0xD5, 0x71, 0x61, 0x21, 0xA9,
        0x86, 0x96, 0x83, 0x38, 0xCF, 0x9D, 0x5B, 0x6D, 0xDC, 0x15, 0xBA, 0x3E, 0x7D, 0x95, 0x3B, 0x2F,
    ];

    private readonly IDigitalPin select;
    private readonly Func<double>? now;
    private readonly byte[] registers = new byte[64];
    private readonly byte[] internalBuffer = new byte[InternalBytes];
    private readonly Queue<byte> fifo = new();
    private readonly Random random = new(522);
    private int? address;
    private bool reading;
    private bool cardPresent;

    /// <summary>NRSTPD is low.</summary>
    private bool heldInReset;

    /// <summary>The register read for the next byte, or 0.</summary>
    private byte answer;

    /// <summary>The time a reader without a clock is at.</summary>
    private double countedTime;

    /// <summary>When the frame being sent ends, when the card's answer has begun (its fifth bit, which stops the timer) and
    /// ends, when an authentication ends, and when the chip is ready again; infinity for none.</summary>
    private double sentAt = double.PositiveInfinity, answerBeginsAt = double.PositiveInfinity, answeredAt = double.PositiveInfinity,
        authenticatedAt = double.PositiveInfinity, readyAt = double.PositiveInfinity;

    private byte[] frame = [];
    private MifareClassicCard.Reply reply;
    private bool receiving;

    /// <summary>The timer: when it started, the seconds of its steps, and its steps; not running, the count it stopped at.</summary>
    private double timerStartedAt = double.NaN, timerStep = 1;
    private int timerReload, timerCount;

    private bool wasHigh, wasLow;

    /// <param name="select">NSS.</param>
    /// <param name="reset">NRSTPD; low, the chip is off.</param>
    /// <param name="now">The time in seconds; without it, commands take no time.</param>
    public Mfrc522(IDigitalPin select, DigitalSignal? reset = null, Func<double>? now = null)
    {
        this.select = select;
        this.now = now;
        select.DriveChanged += pin =>
        {
            if (PinDrive.Low != pin.Drive)
            {
                address = null;
            }
        };
        if (null != reset)
        {
            reset.Changed += signal =>
            {
                heldInReset = !signal.Level;
                Reset();
                registers[CommandReg] |= PowerDown;
                readyAt = heldInReset ? double.PositiveInfinity : Time + WakeSeconds;
                Update();
            };
        }
        Reset();
    }

    public event Action? Changed;

    /// <summary>The card, which is at the reader while <see cref="CardPresent"/>.</summary>
    public MifareClassicCard Card { get; } = new();

    /// <summary>True while a card is held at the reader. Taking it away and back resets it.</summary>
    public bool CardPresent
    {
        get => cardPresent;
        set
        {
            Advance();
            if (value != cardPresent)
            {
                Card.LoseField();
                answerBeginsAt = answeredAt = double.PositiveInfinity;
                receiving = false;
            }
            cardPresent = value;
        }
    }

    // ----- Time -----

    private double Time => now?.Invoke() ?? countedTime;

    private double TimerEnd => double.IsNaN(timerStartedAt) ? double.PositiveInfinity : timerStartedAt + (timerReload + 1) * timerStep;

    private double NextEvent => Math.Min(Math.Min(Math.Min(sentAt, answerBeginsAt), Math.Min(answeredAt, authenticatedAt)), Math.Min(readyAt, TimerEnd));

    public double NextChange => 0 == (registers[ComIEnReg] & 0x7F) && 0 == (registers[DivIEnReg] & CrcIrq) ? double.PositiveInfinity : NextEvent;

    public void Update()
    {
        Advance();
        Changed?.Invoke();
    }

    private void Advance()
    {
        if (null == now)
        {
            // A timer that restarts itself would never be over.
            while (double.PositiveInfinity != NextEvent && !(TimerEnd == NextEvent && TimerRestarts))
            {
                countedTime = NextEvent;
                RunEvent(countedTime);
            }
            return;
        }
        double time = Time + Rounding;
        for (double next = NextEvent; time >= next; next = NextEvent) RunEvent(next);
    }

    private void RunEvent(double at)
    {
        if (sentAt == at) EndTransmission(at);
        else if (answerBeginsAt == at) BeginAnswer(at);
        else if (answeredAt == at) EndAnswer();
        else if (authenticatedAt == at) EndAuthentication();
        else if (readyAt == at) WakeUp();
        else EndTimer(at);
    }

    private void WakeUp()
    {
        readyAt = double.PositiveInfinity;
        registers[CommandReg] &= unchecked((byte)~PowerDown);
    }

    // ----- The timer unit (section 8.5) -----

    private bool TimerIsAutomatic => 0 != (registers[TModeReg] & 0x80);

    private bool TimerRestarts => 0 != (registers[TModeReg] & 0x10);

    private void StartTimer(double at)
    {
        int prescaler = (registers[TModeReg] & 0x0F) << 8 | registers[TPrescalerReg];
        // DemodReg's TPrescalEven (table 72).
        timerStep = (2 * prescaler + (0 != (registers[DemodReg] & 0x10) ? 2 : 1)) / CarrierHertz;
        timerReload = registers[TReloadRegH] << 8 | registers[TReloadRegL];
        timerStartedAt = at;
    }

    private void StopTimer(double at)
    {
        if (double.IsNaN(timerStartedAt)) return;
        timerCount = TimerCount(at);
        timerStartedAt = double.NaN;
    }

    private void EndTimer(double at)
    {
        Raise(TimerIrq);
        if (TimerRestarts)
        {
            StartTimer(at);
            return;
        }
        timerCount = 0;
        timerStartedAt = double.NaN;
    }

    private int TimerCount(double at) => double.IsNaN(timerStartedAt)
        ? timerCount
        : Math.Clamp(timerReload - (int)((at - timerStartedAt + Rounding) / timerStep), 0, timerReload);

    // ----- Interrupts and IRQ (section 8.4) -----

    private void Raise(byte interrupts) => registers[ComIrqReg] |= interrupts;

    private void Fail(byte error)
    {
        registers[ErrorReg] |= error;
        Raise(ErrIrq);
    }

    private bool InterruptRequested => 0 != (registers[ComIEnReg] & registers[ComIrqReg] & 0x7F)
        || 0 != (registers[DivIEnReg] & registers[DivIrqReg] & 0x14);

    /// <summary>IRQ: the request, inverted with IRqInv (bit 7 of ComIEnReg) set, as it is after a reset.</summary>
    public bool InterruptPinHigh => InterruptRequested != (0 != (registers[ComIEnReg] & 0x80));

    /// <summary>True when IRQ is an open drain instead of push-pull (DivIEnReg's IRQPushPull).</summary>
    public bool InterruptOpenDrain => 0 == (registers[DivIEnReg] & 0x80);

    // ----- The FIFO (section 8.3) -----

    private void Store(byte value)
    {
        if (FifoBytes == fifo.Count) Fail(BufferOvfl);
        else fifo.Enqueue(value);
        NoteLevel();
    }

    private byte Take()
    {
        byte value = fifo.TryDequeue(out byte first) ? first : (byte)0;
        NoteLevel();
        return value;
    }

    private byte[] TakeAll()
    {
        var all = fifo.ToArray();
        fifo.Clear();
        NoteLevel();
        return all;
    }

    private bool HiAlert => FifoBytes - fifo.Count <= registers[WaterLevelReg];

    private bool LoAlert => fifo.Count <= registers[WaterLevelReg];

    /// <summary>Requests the interrupts of HiAlert and LoAlert as they become true.</summary>
    private void NoteLevel()
    {
        if (HiAlert && !wasHigh) Raise(HiAlertIrq);
        if (LoAlert && !wasLow) Raise(LoAlertIrq);
        (wasHigh, wasLow) = (HiAlert, LoAlert);
    }

    // ----- SPI -----

    public bool Selected => PinDrive.Low == select.Drive;

    public byte? Outgoing => Selected && !heldInReset ? answer : null;

    /// <summary>The first byte is an address and whether to read. Reading, each byte names the register that the next one
    /// answers with; a 0 byte, which ends a read, names none.</summary>
    public void Receive(byte mosi)
    {
        if (heldInReset)
        {
            return;
        }
        Advance();
        if (null == address)
        {
            address = mosi >> 1 & 0x3F;
            reading = 0 != (mosi & 0x80);
        }
        else if (!reading)
        {
            WriteRegister(address.Value, mosi);
            if (null == now) Advance();
        }
        answer = reading && 0 != (mosi & 0x80) ? ReadRegister(mosi >> 1 & 0x3F) : (byte)0;
        Changed?.Invoke();
    }

    private void Reset()
    {
        Array.Clear(registers);
        foreach (var (register, value) in ResetValues) registers[register] = value;
        Card.LoseField();
        fifo.Clear();
        (wasHigh, wasLow) = (HiAlert, LoAlert);
        sentAt = answerBeginsAt = answeredAt = authenticatedAt = readyAt = double.PositiveInfinity;
        receiving = false;
        timerStartedAt = double.NaN;
        timerCount = 0;
        address = null;
        answer = 0;
    }

    private byte Command => (byte)(registers[CommandReg] & 0x0F);

    private bool PoweredDown => 0 != (registers[CommandReg] & PowerDown);

    private byte ReadRegister(int register) => register switch
    {
        FifoDataReg => ReadFifo(),
        FifoLevelReg => (byte)fifo.Count,
        // CRCOk while the result is zero, and CRCReady, since a CRC takes no time.
        Status1Reg => (byte)((0 == (registers[CrcResultRegH] | registers[CrcResultRegL]) ? 0x40 : 0) | 0x20 | (InterruptRequested ? 0x10 : 0)
            | (double.IsNaN(timerStartedAt) ? 0 : 0x08) | (HiAlert ? 0x02 : 0) | (LoAlert ? 0x01 : 0)),
        Status2Reg => (byte)(registers[Status2Reg] | ModemState),
        TCounterValRegH => (byte)(TimerCount(Time) >> 8),
        TCounterValRegL => (byte)TimerCount(Time),
        _ => registers[register],
    };

    private byte ReadFifo()
    {
        if (MfAuthent != Command) return Take();
        Fail(WrErr);
        return 0;
    }

    /// <summary>Status2Reg's ModemState (table 38).</summary>
    private int ModemState => double.PositiveInfinity != sentAt ? 3
        : receiving ? 6
        : ReceiveFrame == Command || (Transceive == Command && double.PositiveInfinity != answerBeginsAt) ? 5
        : Transceive == Command ? (awaitsAnswer ? 5 : 1)
        : 0;

    /// <summary>Transceive has sent a frame and has had no answer yet.</summary>
    private bool awaitsAnswer;

    private void WriteRegister(int register, byte value)
    {
        switch (register)
        {
            case CommandReg:
                WriteCommand(value);
                break;
            case ComIrqReg or DivIrqReg:
                // Bit 7 set: the 1 bits written are set; clear: they are cleared.
                registers[register] = 0 != (value & 0x80)
                    ? (byte)(registers[register] | (value & 0x7F))
                    : (byte)(registers[register] & ~(value & 0x7F));
                break;
            case FifoDataReg:
                // An authentication has the FIFO to itself, and between a frame and its answer the host may not write.
                if (MfAuthent == Command && double.PositiveInfinity != authenticatedAt)
                {
                    Fail(WrErr);
                    break;
                }
                if (awaitsAnswer || receiving) Fail(WrErr);
                Store(value);
                RunWithArguments();
                break;
            case FifoLevelReg:
                if (0 != (value & 0x80))
                {
                    fifo.Clear();
                    registers[ErrorReg] &= unchecked((byte)~BufferOvfl);
                    NoteLevel();
                }
                break;
            case WaterLevelReg:
                registers[WaterLevelReg] = (byte)(value & 0x3F);
                NoteLevel();
                break;
            case ControlReg:
                if (0 != (value & 0x80)) StopTimer(Time);
                if (0 != (value & 0x40)) StartTimer(Time);
                break;
            case BitFramingReg:
                registers[BitFramingReg] = (byte)(value & 0x77);
                if (0 != (value & 0x80) && Transceive == Command && double.PositiveInfinity == sentAt)
                {
                    Send();
                }
                break;
            case Status2Reg:
                // Software can only turn the cipher off.
                registers[Status2Reg] = (byte)(value & 0xC0 | registers[Status2Reg] & value & Enciphering);
                break;
            case CollReg:
                registers[CollReg] = (byte)(value & 0x80 | registers[CollReg] & 0x7F);
                break;
            case TxControlReg:
                registers[TxControlReg] = value;
                if (!FieldOn)
                {
                    Card.LoseField();
                }
                break;
            case ErrorReg or Status1Reg or CrcResultRegH or CrcResultRegL or TCounterValRegH or TCounterValRegL or VersionReg:
                break;
            default:
                registers[register] = value;
                break;
        }
    }

    // ----- Commands (section 10) -----

    private void WriteCommand(byte value)
    {
        byte command = (byte)(value & 0x0F);
        if (SoftReset == command)
        {
            Reset();
            Raise(IdleIrq);
            return;
        }
        bool wasDown = PoweredDown;
        bool downBit = 0 != (value & PowerDown);
        registers[CommandReg] = (byte)(value & 0x20 | (downBit || wasDown ? PowerDown : 0)
            | (NoCommandChange == command ? Command : command));
        if (downBit)
        {
            readyAt = double.PositiveInfinity;
            Card.LoseField();
        }
        else if (wasDown && double.PositiveInfinity == readyAt)
        {
            readyAt = Time + WakeSeconds;
        }
        if (NoCommandChange == command) return;

        // A command ends the one before. An answer to a frame that Transmit sent waits for Receive.
        sentAt = authenticatedAt = answeredAt = double.PositiveInfinity;
        if (ReceiveFrame != command) answerBeginsAt = double.PositiveInfinity;
        receiving = awaitsAnswer = false;
        if (Idle == command) return;
        registers[ErrorReg] &= BufferOvfl;
        switch (command)
        {
            case Mem or MfAuthent:
                RunWithArguments();
                break;
            case GenerateRandomId:
                random.NextBytes(internalBuffer.AsSpan(0, 10));
                EndCommand();
                break;
            case CalcCrc when 9 == (registers[AutoTestReg] & 0x0F):
                TakeAll();
                foreach (byte result in SelfTestResult) Store(result);
                registers[DivIrqReg] |= CrcIrq;
                break;
            case CalcCrc:
                crc = (registers[ModeReg] & 3) switch { 0 => 0x0000, 1 => 0x6363, 2 => 0xA671, _ => 0xFFFF };
                RunWithArguments();
                break;
            case Transmit:
                if (0 == fifo.Count) EndCommand();
                else Send();
                break;
            case ReceiveFrame or Transceive:
                break;
            default:
                EndCommand();       // an unknown command (table 30)
                break;
        }
    }

    private void EndCommand()
    {
        registers[CommandReg] &= 0xF0;
        Raise(IdleIrq);
    }

    private ushort crc;

    /// <summary>Runs the command in progress that takes its arguments from the FIFO, once they are there.</summary>
    private void RunWithArguments()
    {
        switch (Command)
        {
            case Mem when 0 == fifo.Count:
                foreach (byte value in internalBuffer) Store(value);
                EndCommand();
                break;
            case Mem when InternalBytes <= fifo.Count:
                for (int i = 0; InternalBytes > i; ++i) internalBuffer[i] = Take();
                EndCommand();
                break;
            case CalcCrc when 0 < fifo.Count && 9 != (registers[AutoTestReg] & 0x0F):
            {
                // The calculation goes on with each byte that comes, until another command.
                bool msbFirst = 0 != (registers[ModeReg] & 0x80);
                foreach (byte value in TakeAll()) crc = MifareClassicCard.CrcA([msbFirst ? Reversed(value) : value], crc);
                byte low = (byte)crc, high = (byte)(crc >> 8);
                registers[CrcResultRegL] = msbFirst ? Reversed(low) : low;
                registers[CrcResultRegH] = msbFirst ? Reversed(high) : high;
                registers[DivIrqReg] |= CrcIrq;
                break;
            }
            case MfAuthent when 12 <= fifo.Count && double.PositiveInfinity == authenticatedAt:
                Authenticate(TakeAll());
                break;
        }
    }

    private static byte Reversed(byte value)
    {
        int reversed = 0;
        for (int bit = 0; 8 > bit; ++bit) reversed |= (value >> bit & 1) << 7 - bit;
        return (byte)reversed;
    }

    /// <summary>The antenna's drivers are on (TxControlReg Tx1RFEn or Tx2RFEn), which gives a card its power.</summary>
    private bool FieldOn => 0 != (registers[TxControlReg] & 3) && !PoweredDown;

    private bool CardHears => cardPresent && FieldOn;

    // ----- Frames -----

    /// <summary>The time of a frame of whole bytes, each with its parity bit, and the start bit; with <paramref name="lastBits"/>, of a last byte
    /// that is short.</summary>
    private static double FrameSeconds(int bytes, int lastBits) =>
        (1 + 9 * bytes - (0 == lastBits ? 0 : 9 - lastBits)) * BitSeconds;

    /// <summary>The frame delay time after a frame whose last bit is 1 or 0: (128 n + 84) / fc or (128 n + 20) / fc, with n = 9.</summary>
    private static double FrameDelay(bool lastBit) => (128 * 9 + (lastBit ? 84 : 20)) / CarrierHertz;

    private bool lastBitSent;

    private void Send()
    {
        frame = TakeAll();
        if (0 != (registers[TxModeReg] & 0x80))
        {
            ushort check = MifareClassicCard.CrcA(frame);
            frame = [.. frame, (byte)check, (byte)(check >> 8)];
        }
        registers[ErrorReg] &= BufferOvfl;
        int lastBits = registers[BitFramingReg] & 7;
        lastBitSent = 0 < frame.Length && 0 != (frame[^1] >> (0 == lastBits ? 7 : lastBits - 1) & 1);
        answerBeginsAt = answeredAt = double.PositiveInfinity;
        receiving = false;
        sentAt = Time + FrameSeconds(frame.Length, lastBits);
    }

    private void EndTransmission(double at)
    {
        sentAt = double.PositiveInfinity;
        Raise(TxIrq);
        if (TimerIsAutomatic) StartTimer(at);
        awaitsAnswer = Transceive == Command;
        // MIFARE Classic cards know 106 kBd only.
        bool heard = CardHears && 0 == (registers[TxModeReg] & 0x70) && 0 < frame.Length;
        bool enciphered = 0 != (registers[Status2Reg] & Enciphering);
        if (heard && Card.Answer(frame, registers[BitFramingReg] & 7, enciphered) is { } answered && 0 == (registers[RxModeReg] & 0x70))
        {
            reply = answered;
            answerBeginsAt = at + FrameDelay(lastBitSent) + 5 * BitSeconds;
        }
        if (Transmit == Command) EndCommand();
    }

    private void BeginAnswer(double at)
    {
        answerBeginsAt = double.PositiveInfinity;
        if (Command is not (ReceiveFrame or Transceive)) return;
        if (TimerIsAutomatic && 0 == (registers[RxModeReg] & 0x04)) StopTimer(at);
        receiving = true;
        awaitsAnswer = false;
        answeredAt = at - 5 * BitSeconds + FrameSeconds(reply.Bytes.Length, reply.LastBits) + BitSeconds;
    }

    private void EndAnswer()
    {
        answeredAt = double.PositiveInfinity;
        receiving = false;
        var data = reply.Bytes;
        if (0 != (registers[RxModeReg] & 0x80))
        {
            bool isWhole = 2 < data.Length && 0 == reply.LastBits;
            if (!isWhole || MifareClassicCard.CrcA(data.AsSpan(..^2)) != (data[^2] | data[^1] << 8)) Fail(CrcErr);
            if (isWhole) data = data[..^2];
        }
        foreach (byte value in data) Store(value);
        registers[ControlReg] = (byte)(registers[ControlReg] & ~7 | reply.LastBits);
        Raise(RxIrq);
        if (ReceiveFrame == Command) EndCommand();
    }

    // ----- MFAuthent (section 10.3.1.9) -----

    private bool authenticates;

    /// <summary>Authenticates with the command, the block, the key, and the card's UID. The reader sends the command with its CRC, the card
    /// 4 bytes, the reader 8, and the card, if it accepts the key, 4. The command ends by itself only then.</summary>
    private void Authenticate(byte[] request)
    {
        registers[Status2Reg] &= unchecked((byte)~Enciphering);
        double firstFrame = Time + FrameSeconds(4, 0);
        double secondFrame = firstFrame + FrameDelay(true) + FrameSeconds(4, 0) + ReaderPauseSeconds + FrameSeconds(8, 0);
        bool answers = CardHears && Card.IsSelected;
        authenticates = CardHears && Card.Authenticate(request[0], request[1], request.AsSpan(2, 6), request.AsSpan(8, 4));
        authenticatedAt = authenticates ? secondFrame + FrameDelay(true) + FrameSeconds(4, 0) : answers ? secondFrame : firstFrame;
    }

    /// <summary>The card has accepted the key; or it has not answered the last frame, and the timer runs from that.</summary>
    private void EndAuthentication()
    {
        double at = authenticatedAt;
        authenticatedAt = double.PositiveInfinity;
        if (!authenticates)
        {
            if (TimerIsAutomatic) StartTimer(at);
            return;
        }
        registers[Status2Reg] |= Enciphering;
        EndCommand();
    }
}
