// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: M68HC11 Reference Manual (M68HC11RM Rev. 6.1), sections 7.5.1 (port A pin logic), 7.5.3 and 7.6 (STRB), 8 (SPI), 9 (SCI),
// 10.6 (output compare), and 12 (A/D converter).

namespace UBoardSim.Mc68hc11;

/// <summary>
/// The peripherals that act on pins by themselves: strobe B (STRB), the output compares' pins, the serial communications interface (SCI), the
/// serial peripheral interface (SPI) as master, and the A/D converter. Each event happens at its own E cycle. Wookie has none
/// of them, so <see cref="WookieBehavior"/> turns them off.
/// </summary>
public sealed partial class IoPorts
{
    public const int CFORC = 0x0B, OC1M = 0x0C, OC1D = 0x0D, TCTL1 = 0x20, SPCR = 0x28, SPSR = 0x29, SPDR = 0x2A,
        BAUD = 0x2B, SCCR1 = 0x2C, SCCR2 = 0x2D, SCSR = 0x2E, SCDR = 0x2F, ADCTL = 0x30, ADR1 = 0x31, OPTION = 0x39;

    private const byte TDRE = 0x80, TC = 0x40, RDRF = 0x20, IDLE = 0x10, OR = 0x08, NF = 0x04, FE = 0x02,
        TE = 0x08, RE = 0x04, RWU = 0x02, SBK = 0x01, R8 = 0x80, T8 = 0x40, M = 0x10, WAKE = 0x08,
        SPIF = 0x80, WCOL = 0x40, MODF = 0x10, SPIE = 0x80, SPE = 0x40, MSTR = 0x10, CPOL = 0x08, CPHA = 0x04,
        CCF = 0x80, SCAN = 0x20, MULT = 0x10, ADPU = 0x80;

    private const byte Rxd = 0x01, Txd = 0x02, Miso = 0x04, Mosi = 0x08, Sck = 0x10, Ss = 0x20;

    private const long Never = long.MaxValue;

    /// <summary>The highest voltage of an analog input, VDD and VRH.</summary>
    public const double SupplyVolts = 5;

    /// <summary>What the peripherals hold besides their registers, copied whole for stepping back.</summary>
    internal struct DeviceState
    {
        /// <summary>The E cycle up to which the peripherals have run.</summary>
        public long Time;

        /// <summary>The levels port A's output drivers hold, which the port's latch or the output compares set.</summary>
        public byte PortALevels;

        public byte ForcedCompares;
        public long ForceAt;

        public long SendAt, ReceiveAt, IdleAt, TerminalAt;
        public int SendShift, SendBits, ReceiveShift, ReceiveBit, TerminalShift, TerminalBits, TerminalNext;
        public byte SendData, StatusSeen;
        public bool SendLow, PreambleQueued, Receiving;

        public long ShiftAt;
        public int ShiftEdges;
        public byte ShiftOut, ShiftIn, ShiftReceived, SpiStatusSeen;
        public bool ClockLevel, DataLevel;

        public long ConvertAt;
        public int Conversion;

        /// <summary>When STRB goes to its active level, and when it leaves it by itself.</summary>
        public long StrobeAt, StrobeEndAt;

        public bool StrobeActive, StrobeLogged;
    }

    private DeviceState device;

    private readonly double?[] analogVolts = new double?[8];

    /// <summary>The bytes the program has sent through the SCI, oldest first.</summary>
    public List<byte> Sent { get; } = new();

    /// <summary>The bytes the terminal has been given to send to the program, those already sent among them.</summary>
    public List<byte> Typed { get; } = new();

    private void ResetDevices(long cycle)
    {
        // The terminal does not lose what it still has to send when the chip is reset, but its frame on the line is over.
        Typed.RemoveRange(0, Math.Min(Typed.Count, device.TerminalNext));
        device = new DeviceState
        {
            Time = cycle, ForceAt = Never, SendAt = Never, ReceiveAt = Never, IdleAt = Never, TerminalAt = Never, ShiftAt = Never, ConvertAt = Never,
            StrobeAt = Never, StrobeEndAt = Never,
        };
        Sent.Clear();
    }

    private bool Has(int register, byte bits) => 0 != (regs[register] & bits);

    // ------------------------------------------------------------------ pins

    /// <summary>The port A pins whose levels the output compares decide, not the port's latch.</summary>
    private byte ComparePins
    {
        get
        {
            if (WookieBehavior) return 0;
            int pins = regs[OC1M] & 0xF8;
            for (int k = 1; 5 > k; ++k)
            {
                if (0 != CompareAction(k)) pins |= 0x80 >> k;
            }
            return (byte)pins;
        }
    }

    /// <summary>OMx:OLx of output compare 2 to 5 (k = 1 to 4): 0 nothing, 1 toggle, 2 clear, 3 set.</summary>
    private int CompareAction(int k) => 4 == k && Has(PACTL, 0x04) ? 0 : regs[TCTL1] >> (8 - 2 * k) & 3;

    private void FollowPortA() => device.PortALevels = (byte)((device.PortALevels & ComparePins) | (regs[PORTA] & ~ComparePins));

    private bool SpiMaster => !WookieBehavior && (SPE | MSTR) == (regs[SPCR] & (SPE | MSTR));

    private bool Sending => !WookieBehavior && (Has(SCCR2, TE) || 0 < device.SendBits);

    /// <summary>Port D's directions: the SCI and the SPI take their pins, whatever DDRD says, but the SPI drives an output only
    /// where DDRD makes it one.</summary>
    private byte PortDOutputs()
    {
        int outputs = regs[DDRD] & 0x3F;
        if (WookieBehavior) return (byte)outputs;
        if (Has(SCCR2, RE)) outputs &= ~Rxd;
        if (Sending) outputs |= Txd;
        if (Has(SPCR, SPE)) outputs &= Has(SPCR, MSTR) ? ~Miso : ~(Mosi | Sck | Ss);
        return (byte)outputs;
    }

    private byte PortDLevels()
    {
        int levels = regs[PORTD];
        if (Sending) levels = device.SendLow ? levels & ~Txd : levels | Txd;
        if (SpiMaster)
        {
            levels = device.DataLevel ? levels | Mosi : levels & ~Mosi;
            levels = device.ClockLevel ? levels | Sck : levels & ~Sck;
        }
        return (byte)levels;
    }

    // ------------------------------------------------------------------ strobe B

    /// <summary>The port of <see cref="PinLog"/>'s entries for STRB, which is their bit 0.</summary>
    public const PortId StrobePort = (PortId)5;

    private const byte HNDS = 0x10, OIN = 0x08, PLS = 0x04, INVB = 0x01;

    private const int StrobeCycles = 2;

    /// <summary>False in the modes where the pin is R/W for the external bus.</summary>
    public bool HasStrb => !WookieBehavior && !ExpandedMode;

    /// <summary>The level of the STRB pin.</summary>
    public bool StrbLevel => device.StrobeActive == Has(PIOC, INVB);

    /// <summary>Without HNDS every strobe is a pulse; with it, PLS chooses a pulse or a level that waits for STRA.</summary>
    private bool StrobePulses => !Has(PIOC, HNDS) || Has(PIOC, PLS);

    /// <summary>An access that strobes when PIOC selects its mode: a write to PORTB (simple strobe), a read of PORTCL (full-input
    /// handshake), or a write to PORTCL (full-output handshake).</summary>
    private void Strobe(bool selected)
    {
        if (!selected || !HasStrb) return;
        RunDevices(Cycles?.Invoke() ?? device.Time);
        device.StrobeAt = device.Time;
    }

    private void StartStrobe()
    {
        device.StrobeAt = Never;
        device.StrobeActive = true;
        device.StrobeEndAt = StrobePulses ? device.Time + StrobeCycles : Never;
    }

    private void EndStrobe()
    {
        device.StrobeEndAt = Never;
        device.StrobeActive = false;
    }

    /// <summary>A write to PIOC that turns the interlocked mode off ends a strobe that waits for STRA.</summary>
    private void CheckStrobe()
    {
        if (device.StrobeActive && Never == device.StrobeEndAt && StrobePulses) device.StrobeEndAt = device.Time + 1;
    }

    /// <summary>The active edge of STRA answers a strobe that waits for it.</summary>
    private void AnswerStrobe()
    {
        if (!device.StrobeActive || StrobePulses) return;
        EndStrobe();
        LogPins(device.Time);
    }

    // ------------------------------------------------------------------ time

    /// <summary>Runs the peripherals to an E cycle, one event after another, each pin change logged at its own cycle.</summary>
    private void RunDevices(long cycle)
    {
        while (!WookieBehavior)
        {
            var (compareAt, compares) = NextCompare(cycle);
            long at = Math.Min(Math.Min(Math.Min(compareAt, device.ForceAt), Math.Min(device.SendAt, device.ReceiveAt)),
                Math.Min(Math.Min(device.IdleAt, device.TerminalAt), Math.Min(device.ShiftAt, device.ConvertAt)));
            at = Math.Min(at, Math.Min(device.StrobeAt, device.StrobeEndAt));
            if (cycle < at) break;
            device.Time = at;
            if (compareAt == at) ActOnPins(compares);
            if (device.ForceAt == at)
            {
                ActOnPins(device.ForcedCompares);
                device.ForcedCompares = 0;
                device.ForceAt = Never;
            }
            if (device.TerminalAt == at) TerminalBit();
            if (device.SendAt == at) SendBit();
            if (device.ShiftAt == at) ShiftEdge();
            if (device.StrobeEndAt == at) EndStrobe();
            if (device.StrobeAt == at) StartStrobe();
            LogPins(at);
            if (device.ReceiveAt == at) ReceiveBit();
            if (device.IdleAt == at) LineIdle();
            if (device.ConvertAt == at) Convert();
        }
        device.Time = Math.Max(device.Time, cycle);
    }

    private int Prescale => (regs[TMSK2] & 3) switch { 0 => 1, 1 => 4, 2 => 8, _ => 16 };

    /// <summary>The first match, after what has run and up to a cycle, of an output compare that has a pin, and which compares match
    /// there (bit 7 for the first).</summary>
    private (long At, byte Compares) NextCompare(long until)
    {
        if (0 == ComparePins || device.Time >= until) return (Never, 0);
        long from = TimerCount(device.Time), best = Never;
        int which = 0;
        for (int k = 0; 5 > k; ++k)
        {
            if (0 == k ? 0 == (regs[OC1M] & 0xF8) : 0 == CompareAction(k)) continue;
            int compare = regs[TOC1 + 2 * k] << 8 | regs[TOC1 + 2 * k + 1];
            long at = (from + 1 + ((compare - from - 1) & 0xFFFF)) * Prescale - 2;
            if (at > until || at > best) continue;
            which = at < best ? 0x80 >> k : which | 0x80 >> k;
            best = at;
        }
        return (best, (byte)which);
    }

    /// <summary>What a match or a forced compare does to its pins. Output compare 1 comes last, for it overrides the others.</summary>
    private void ActOnPins(byte compares)
    {
        int levels = device.PortALevels;
        for (int k = 1; 5 > k; ++k)
        {
            int pin = 0x80 >> k;
            if (0 == (compares & pin)) continue;
            levels = CompareAction(k) switch { 1 => levels ^ pin, 2 => levels & ~pin, 3 => levels | pin, _ => levels };
        }
        if (0 != (compares & 0x80)) levels = (levels & ~(regs[OC1M] & 0xF8)) | (regs[OC1D] & regs[OC1M] & 0xF8);
        device.PortALevels = (byte)levels;
    }

    // ------------------------------------------------------------------ SCI

    /// <summary>E cycles a bit: 16 times the prescaler (1, 3, 4, or 13) times a power of 2.</summary>
    public long SciBitCycles => 16L * ((regs[BAUD] >> 4 & 3) switch { 0 => 1, 1 => 3, 2 => 4, _ => 13 }) << (regs[BAUD] & 7);

    public bool SciSends => Has(SCCR2, TE);

    public bool SciReceives => Has(SCCR2, RE);

    public int SciDataBits => Has(SCCR1, M) ? 9 : 8;

    private int CharacterBits => SciDataBits + 2;

    /// <summary>The next edge of the bit clock, which runs freely.</summary>
    private long NextBitClock => (device.Time / SciBitCycles + 1) * SciBitCycles;

    private void SendBit()
    {
        if (0 < device.SendBits)
        {
            device.SendLow = 0 == (device.SendShift & 1);
            device.SendShift >>= 1;
            --device.SendBits;
            device.SendAt += SciBitCycles;
            return;
        }
        // The last stop bit has ended: the next character, or none.
        if (device.PreambleQueued)
        {
            device.PreambleQueued = false;
            (device.SendShift, device.SendBits) = (0xFFF, CharacterBits);
        }
        else if (Has(SCCR2, TE) && Has(SCCR2, SBK))
        {
            (device.SendShift, device.SendBits) = (0, CharacterBits);
        }
        else if (Has(SCCR2, TE) && !Has(SCSR, TDRE))
        {
            int data = device.SendData | (!Has(SCCR1, M) ? 0x100 : Has(SCCR1, T8) ? 0x300 : 0x200); // the ninth bit and the stop bit
            (device.SendShift, device.SendBits) = (data << 1, CharacterBits);
            regs[SCSR] |= TDRE;
            Sent.Add(device.SendData);
        }
        else
        {
            device.SendLow = false;
            device.SendAt = Never;
            if (Has(SCSR, TDRE)) regs[SCSR] |= TC;
            return;
        }
        regs[SCSR] &= unchecked((byte)~TC);
        SendBit();
    }

    private void StartSending()
    {
        if (Never == device.SendAt) device.SendAt = NextBitClock;
    }

    /// <summary>The terminal at the other end of RxD: it sends what has been typed while the receiver is on, at the program's
    /// own baud rate.</summary>
    private void TerminalBit()
    {
        if (0 == device.TerminalBits)
        {
            if (!SciReceives || Typed.Count <= device.TerminalNext)
            {
                device.TerminalAt = Never;
                return;
            }
            device.TerminalShift = (Typed[device.TerminalNext++] | (Has(SCCR1, M) ? 0x200 : 0x100)) << 1;
            device.TerminalBits = CharacterBits;
        }
        SetLevel(PortId.D, Rxd, 0 != (device.TerminalShift & 1));
        device.TerminalShift >>= 1;
        --device.TerminalBits;
        device.TerminalAt += SciBitCycles;
    }

    private void SetLevel(PortId port, byte pin, bool high) =>
        ExternalInputs[(int)port] = (byte)(high ? ExternalInputs[(int)port] | pin : ExternalInputs[(int)port] & ~pin);

    /// <summary>Gives the terminal bytes to send.</summary>
    public void Type(IReadOnlyList<byte> bytes)
    {
        Typed.AddRange(bytes);
        StartTerminal();
    }

    private void StartTerminal()
    {
        if (SciReceives && Never == device.TerminalAt && Typed.Count > device.TerminalNext) device.TerminalAt = device.Time + SciBitCycles;
    }

    /// <summary>RxD has changed: a falling edge starts a character, and a rising one the wait for an idle line.</summary>
    private void ReceiveLineEdge(bool high, long cycle)
    {
        if (!SciReceives) return;
        device.IdleAt = high ? cycle + CharacterBits * SciBitCycles : Never;
        if (high || device.Receiving) return;
        device.Receiving = true;
        device.ReceiveBit = device.ReceiveShift = 0;
        device.ReceiveAt = cycle + SciBitCycles / 2;
    }

    /// <summary>The middle of a bit.</summary>
    private void ReceiveBit()
    {
        bool high = 0 != (lastPins[(int)PortId.D] & Rxd);
        int bit = device.ReceiveBit++;
        device.ReceiveAt += SciBitCycles;
        if (0 == bit)
        {
            if (high) EndReceiving(); // too short for a start bit
            return;
        }
        if (SciDataBits >= bit)
        {
            if (high) device.ReceiveShift |= 1 << (bit - 1);
            return;
        }
        EndReceiving();
        bool addressMark = 0 != (device.ReceiveShift >> (SciDataBits - 1) & 1);
        if (Has(SCCR2, RWU))
        {
            if (!Has(SCCR1, WAKE) || !addressMark) return;
            regs[SCCR2] &= unchecked((byte)~RWU);
        }
        if (Has(SCSR, RDRF))
        {
            regs[SCSR] |= OR;
            return;
        }
        regs[SCDR] = (byte)device.ReceiveShift;
        if (Has(SCCR1, M)) regs[SCCR1] = (byte)((regs[SCCR1] & ~R8) | (0 != (device.ReceiveShift & 0x100) ? R8 : 0));
        regs[SCSR] |= (byte)(RDRF | (high ? 0 : FE));
    }

    private void EndReceiving()
    {
        device.Receiving = false;
        device.ReceiveAt = Never;
    }

    private void LineIdle()
    {
        device.IdleAt = Never;
        if (Has(SCCR2, RWU))
        {
            if (!Has(SCCR1, WAKE)) regs[SCCR2] &= unchecked((byte)~RWU);
            return;
        }
        regs[SCSR] |= IDLE;
    }

    // ------------------------------------------------------------------ SPI

    private int ShiftHalfPeriod => (regs[SPCR] & 3) switch { 0 => 1, 1 => 2, 2 => 8, _ => 16 };

    /// <summary>An edge of SCK. With CPHA 0 the odd edges sample and the even ones change the data, and with CPHA 1 the other way
    /// around.</summary>
    private void ShiftEdge()
    {
        int edge = 17 - device.ShiftEdges;
        device.ClockLevel = !device.ClockLevel;
        bool first = 1 == (edge & 1);
        if (first != Has(SPCR, CPHA)) device.ShiftIn = (byte)(device.ShiftIn << 1 | (0 != (Pins(PortId.D) & Miso) ? 1 : 0));
        else if (Has(SPCR, CPHA) || 16 > edge)
        {
            device.DataLevel = 0 != (device.ShiftOut & 0x80);
            device.ShiftOut <<= 1;
        }
        device.ShiftAt += ShiftHalfPeriod;
        if (0 < --device.ShiftEdges) return;
        device.ShiftAt = Never;
        device.ShiftReceived = device.ShiftIn;
        regs[SPSR] |= SPIF;
    }

    private void WriteSpiData(byte value)
    {
        if (0 < device.ShiftEdges)
        {
            regs[SPSR] |= WCOL;
            return;
        }
        ClearSpiStatus();
        if (!SpiMaster) return;
        device.ShiftOut = value;
        device.ShiftIn = 0;
        device.ShiftEdges = 16;
        device.ShiftAt = device.Time + ShiftHalfPeriod;
        if (Has(SPCR, CPHA)) return;
        device.DataLevel = 0 != (value & 0x80);
        device.ShiftOut <<= 1;
    }

    /// <summary>An access of SPDR after a read of SPSR clears the flags that were set in that read.</summary>
    private void ClearSpiStatus()
    {
        regs[SPSR] &= (byte)~(device.SpiStatusSeen & (SPIF | WCOL));
        device.SpiStatusSeen &= MODF;
    }

    /// <summary>A master whose SS pin is an input held low meets another master, and gives up the pins.</summary>
    private void CheckModeFault()
    {
        if (!SpiMaster || Has(DDRD, Ss) || 0 != (Pins(PortId.D) & Ss)) return;
        regs[SPSR] |= MODF;
        regs[SPCR] &= unchecked((byte)~(SPE | MSTR));
        regs[DDRD] &= unchecked((byte)~(Miso | Mosi | Sck | Ss));
        device.ShiftEdges = 0;
        device.ShiftAt = Never;
    }

    // ------------------------------------------------------------------ A/D converter

    /// <summary>The voltage applied to PE0 to PE7.</summary>
    public double AnalogVoltage(int pin) => analogVolts[pin] ?? (0 != (ExternalInputs[(int)PortId.E] >> pin & 1) ? SupplyVolts : 0);

    /// <summary>Applies a voltage to PE0 to PE7. The digital input reads 1 from 0.7 VDD, 0 up to 0.2 VDD, and between them what it had.</summary>
    public void SetAnalogVoltage(int pin, double volts, long cycle)
    {
        double value = Math.Clamp(volts, 0, SupplyVolts);
        if (0.7 * SupplyVolts <= value) SetLevel(PortId.E, (byte)(1 << pin), true);
        else if (0.2 * SupplyVolts >= value) SetLevel(PortId.E, (byte)(1 << pin), false);
        analogVolts[pin] = value;
        Sample(cycle);
    }

    private void StartConversions()
    {
        device.Conversion = 0;
        // Without ADPU the converter has no power: no result comes.
        device.ConvertAt = Has(OPTION, ADPU) ? device.Time + FirstResultCycles : Never;
    }

    private const int FirstResultCycles = 34, ConversionCycles = 32;

    private void Convert()
    {
        int channel = regs[ADCTL] & 0x0F;
        if (Has(ADCTL, MULT)) channel = (channel & 0x0C) | device.Conversion;
        double volts = channel switch { < 8 => AnalogVoltage(channel), 12 => SupplyVolts, 14 => SupplyVolts / 2, _ => 0 };
        regs[ADR1 + device.Conversion] = (byte)Math.Min(255, Math.Round(256 * volts / SupplyVolts, MidpointRounding.AwayFromZero));
        device.Conversion = (device.Conversion + 1) & 3;
        device.ConvertAt += ConversionCycles;
        if (0 != device.Conversion) return;
        regs[ADCTL] |= CCF;
        if (!Has(ADCTL, SCAN)) device.ConvertAt = Never;
    }

    // ------------------------------------------------------------------ registers

    private static bool IsDeviceRegister(int offset) => offset is >= SPCR and <= ADR1 + 3;

    private byte ReadDevice(int offset)
    {
        RunDevices(Cycles?.Invoke() ?? device.Time);
        byte value = Peek(offset);
        switch (offset)
        {
            case SCSR:
                device.StatusSeen = value;
                break;
            case SCDR:
                regs[SCSR] &= (byte)~(device.StatusSeen & (RDRF | IDLE | OR | NF | FE));
                device.StatusSeen &= TDRE | TC;
                break;
            case SPSR:
                device.SpiStatusSeen = value;
                break;
            case SPDR:
                ClearSpiStatus();
                break;
        }
        return value;
    }

    /// <summary>Writes a peripheral's register; false when it is an ordinary one, which the caller stores.</summary>
    private bool WriteDevice(int offset, byte value)
    {
        if (WookieBehavior) return false;
        if (IsDeviceRegister(offset) || CFORC == offset) RunDevices(Cycles?.Invoke() ?? device.Time);
        switch (offset)
        {
            case CFORC:
                device.ForcedCompares |= (byte)(value & 0xF8);
                if (0 != device.ForcedCompares) device.ForceAt = (TimerCount(device.Time) + 1) * Prescale - 2;
                return true;
            case OC1M:
            case OC1D:
                regs[offset] = (byte)(value & 0xF8);
                return true;
            case SPCR:
                regs[SPSR] &= (byte)~(device.SpiStatusSeen & MODF);
                device.SpiStatusSeen &= unchecked((byte)~MODF);
                regs[SPCR] = value;
                if (0 == device.ShiftEdges) device.ClockLevel = Has(SPCR, CPOL);
                if (!SpiMaster)
                {
                    device.ShiftEdges = 0;
                    device.ShiftAt = Never;
                }
                CheckModeFault();
                return true;
            case SPSR:
            case SCSR:
            case ADR1 or ADR1 + 1 or ADR1 + 2 or ADR1 + 3:
                return true; // read-only
            case SPDR:
                WriteSpiData(value);
                return true;
            case BAUD:
                regs[BAUD] = (byte)(value & 0x37); // TCLR and RCKB are for test modes
                return true;
            case SCCR1:
                regs[SCCR1] = (byte)((regs[SCCR1] & R8) | (value & (T8 | M | WAKE)));
                return true;
            case SCCR2:
            {
                int on = value & ~regs[SCCR2];
                regs[SCCR2] = value;
                if (0 != (on & TE))
                {
                    device.PreambleQueued = true;
                    StartSending();
                }
                if (0 != (value & TE) && 0 != (on & SBK)) StartSending();
                if (0 != (on & RE))
                {
                    SetLevel(PortId.D, Rxd, true); // the terminal's line rests high
                    StartTerminal();
                }
                if (0 == (value & RE))
                {
                    EndReceiving();
                    device.IdleAt = Never;
                }
                return true;
            }
            case SCDR:
                device.SendData = value;
                // Without a read of SCSR before it, the write does not clear TDRE, and the byte is not sent.
                if (0 == (device.StatusSeen & regs[SCSR] & TDRE)) return true;
                regs[SCSR] &= (byte)~(device.StatusSeen & (TDRE | TC));
                device.StatusSeen &= unchecked((byte)~(TDRE | TC));
                if (Has(SCCR2, TE)) StartSending();
                return true;
            case ADCTL:
                regs[ADCTL] = (byte)(value & 0x3F);
                StartConversions();
                return true;
            default:
                return false;
        }
    }

    /// <summary>The SPI's or the SCI's enabled interrupt request, which come after the timer's, or null.</summary>
    private (ushort Vector, string Name)? DeviceInterrupt
    {
        get
        {
            if (WookieBehavior) return null;
            if (Has(SPCR, SPIE) && Has(SPSR, SPIF | MODF)) return (0xFFD8, "SPI");
            int wanted = regs[SCCR2] & 0xF0; // TIE, TCIE, RIE, and ILIE are over TDRE, TC, RDRF, and IDLE
            if (Has(SCSR, OR) && 0 != (wanted & RDRF)) return (0xFFD6, "SCI");
            return 0 != (regs[SCSR] & wanted) ? (0xFFD6, "SCI") : null;
        }
    }

    private bool DeviceInterruptsEnabled => !WookieBehavior && (Has(SPCR, SPIE) || Has(SCCR2, 0xF0));
}
