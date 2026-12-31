// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Hc11;
namespace UBoardSim.Mc68hc11;

/// <summary>One of the five parallel ports.</summary>
public enum PortId { A, B, C, D, E }

/// <summary>A change of the pins of one port, at a cycle count (for the Pin Scope).</summary>
public readonly record struct PinEvent(long Cycle, PortId Port, byte Pins);

/// <summary>
/// The 68HC11 control registers ($1000-$103F) with the parallel I/O behavior described in the
/// M68HC11 Reference Manual (M68HC11RM Rev. 6.1), chapter 7, for the MC68HC11A8 register layout:
/// <list type="bullet">
/// <item>Port A ($1000): bits 0-2 input only, bits 3-6 output only, bit 7 bidirectional (direction = DDRA7, bit 7 of PACTL at $1026).</item>
/// <item>PIOC ($1002): STAF STAI CWOM HNDS OIN PLS EGA INVB. STAF is read-only.</item>
/// <item>Port C ($1003) bidirectional under DDRC ($1007); PORTCL ($1005) latches port C on an active STRA edge.</item>
/// <item>Port B ($1004) output only. Port D ($1008) 6-bit bidirectional under DDRD ($1009). Port E ($100A) input only.</item>
/// </list>
/// Strobe A uses the simple strobe mode rules: an active STRA edge (rising if EGA = 1, falling if EGA = 0) latches
/// port C into PORTCL and sets STAF; reading PIOC while STAF = 1 arms the clear, and a following read of PORTCL
/// clears STAF. STAF with STAI = 1 requests an IRQ interrupt. The full-output handshake's three-state variation, in which STRA's
/// level turns port C's drivers on, is not simulated.
/// Details that follow Wookie 2.3.6 (observed by running test programs in it):
/// <list type="bullet">
/// <item>A write to a port stores only the bits that are outputs at that moment.</item>
/// <item>A pin switched from output to input keeps the level it had (its external input level becomes the latch bit).</item>
/// <item>With <see cref="WookieBehavior"/>, a write to PIOC can set STAF; it reads back but requests no interrupt (W22).</item>
/// <item>PORTCL reads the port C pins until an STRA edge has latched a value.</item>
/// <item>In Full Memory and the Rug Warrior modes (<see cref="ExpandedMode"/>), as in the 68HC11's expanded mode,
///       PORTB, PORTC, and PORTCL read 0; the other registers work as in Briefcase mode.</item>
/// <item>The main timer (M68HC11 Reference Manual, section 10): TCNT counts E-clock cycles (divided by the TMSK2
///       prescaler); TOF, RTIF, the output-compare flags, and input capture on PA2-PA0 set their flags, and request
///       their interrupts when enabled in TMSK1 and TMSK2. Writing 1 to a TFLG1 or TFLG2 bit clears it. With
///       <see cref="WookieBehavior"/>, output compares set flags but do not change the port A pins.</item>
/// <item>The pulse accumulator (Reference Manual section 11): with PAEN set, PACNT counts PA7 edges (event mode) or
///       E/64 clocks while PA7 is at its gate level (gated mode), setting PAIF and PAOVF and requesting their
///       interrupts when enabled in TMSK2. Wookie counts PA7 edges the same way.</item>
/// <item>The 4-character display: a write to PORTB shows that character at the position given by port C bits 1-0,
///       with position 0 the rightmost character.</item>
/// </list>
/// STRB, the output compares' pins, the SCI, the SPI, and the A/D converter are in IoPorts.Devices.cs. The other registers (the
/// COP timer's, the EEPROM's, ...) are stored but have no behavior; CONFIG has the COP timer off.
/// </summary>
public sealed partial class IoPorts
{
    public const int Base = 0x1000, Count = 0x40;
    public const int PORTA = 0x00, PIOC = 0x02, PORTC = 0x03, PORTB = 0x04, PORTCL = 0x05, DDRC = 0x07,
        PORTD = 0x08, DDRD = 0x09, PORTE = 0x0A, TCNTH = 0x0E, TCNTL = 0x0F, TIC1 = 0x10, TOC1 = 0x16, TCTL2 = 0x21,
        TMSK1 = 0x22, TFLG1 = 0x23, TMSK2 = 0x24, TFLG2 = 0x25, PACTL = 0x26, PACNT = 0x27;

    public const byte STAF = 0x80, STAI = 0x40, EGA = 0x02;

    /// <summary>
    /// Register names by offset from $1000, following the register map in the Freescale M68HC11E Series
    /// Programming Reference Guide (M68HC11ERG). Reserved locations are "". 16-bit registers are split into
    /// their high and low bytes.
    /// </summary>
    public static readonly string[] Names =
    {
        "PORTA", "", "PIOC", "PORTC", "PORTB", "PORTCL", "", "DDRC",
        "PORTD", "DDRD", "PORTE", "CFORC", "OC1M", "OC1D", "TCNT high", "TCNT low",
        "TIC1 high", "TIC1 low", "TIC2 high", "TIC2 low", "TIC3 high", "TIC3 low", "TOC1 high", "TOC1 low",
        "TOC2 high", "TOC2 low", "TOC3 high", "TOC3 low", "TOC4 high", "TOC4 low", "TI4/O5 high", "TI4/O5 low",
        "TCTL1", "TCTL2", "TMSK1", "TFLG1", "TMSK2", "TFLG2", "PACTL", "PACNT",
        "SPCR", "SPSR", "SPDR", "BAUD", "SCCR1", "SCCR2", "SCSR", "SCDR",
        "ADCTL", "ADR1", "ADR2", "ADR3", "ADR4", "BPROT", "EPROG", "",
        "", "OPTION", "COPRST", "PPROG", "HPRIO", "INIT", "", "CONFIG",
    };

    private readonly byte[] regs = new byte[Count];
    private readonly byte[] lastPins = new byte[5];
    private long timerCycle;
    private bool stafArmed;

    /// <summary>Wookie behavior: STAF was written to PIOC (it reads back as set but requests no interrupt).</summary>
    private bool stafWritten;
    private bool straLevel;
    private bool portclLatched;

    /// <summary>Every mode but Briefcase: ports B and C are the external bus, so PORTB, PORTC, and PORTCL read 0.</summary>
    public bool ExpandedMode { get; set; }

    /// <summary>The E-clock cycle count, for TCNT (set by the simulator).</summary>
    public Func<long>? Cycles { get; set; }

    /// <summary>
    /// True when PIOC is not in simple strobe mode with STRB active low (HNDS, OIN, PLS, or INVB set);
    /// Wookie's 4-character display then shows "Incorrect PIOC Setup" and ignores writes to PORTB.
    /// </summary>
    public bool DisplayPiocIncorrect => 0 != (regs[PIOC] & 0x1D);

    /// <summary>Levels driven onto input pins from outside (set by clicking the port LEDs), per port.</summary>
    public byte[] ExternalInputs { get; } = new byte[5];

    /// <summary>
    /// The 4-character display, left to right. A write to PORTB stores that byte at the position given by the low
    /// two bits of the port C pins, where position 0 is the rightmost character (as in Wookie 2.3.6).
    /// </summary>
    public byte[] Display { get; } = new byte[4];

    /// <summary>Pin changes in time order, for the Pin Scope. Cleared by <see cref="Reset"/>.</summary>
    public List<PinEvent> PinLog { get; } = new();

    public IoPorts() => Reset(0);

    /// <summary>Register values after reset. External input levels are kept: they belong to the outside world.</summary>
    public void Reset(long cycle)
    {
        Array.Clear(regs);
        regs[PIOC] = 0x03;     // EGA = 1, INVB = 1 (PLS is "unaffected" by reset; starts at 0 here)
        for (int i = 0x16; 0x1F >= i; ++i) regs[i] = 0xFF;   // TOC1-TOC4 and TI4/O5 reset to $FFFF
        regs[0x28] = 0x04;     // SPCR
        regs[0x2E] = 0xC0;     // SCSR: TDRE and TC set
        regs[0x3D] = 0x01;     // INIT: RAM at $0000, registers at $1000
        regs[0x3F] = 0x0C;     // CONFIG
        if (WookieBehavior)
        {
            // Wookie 2.3.6 starts TFLG1 and TFLG2 at nonzero values that vary from one launch to another (RTIF and
            // PAOVF were always set), and its Reset does not clear them. The simulator uses the first values seen
            // (tests/Hc11Quirks/W17). The Motorola reset value of both is $00.
            regs[TFLG1] = 0x6F;
            regs[TFLG2] = 0x69;
        }
        ResetDevices(cycle);
        stafArmed = false;
        stafWritten = false;
        portclLatched = false;
        timerCycle = cycle;
        Array.Fill(Display, (byte)' ');
        PinLog.Clear();
        for (int p = 0; 5 > p; ++p)
        {
            lastPins[p] = Pins((PortId)p);
            PinLog.Add(new PinEvent(cycle, (PortId)p, lastPins[p]));
        }
        device.StrobeLogged = StrbLevel;
        PinLog.Add(new PinEvent(cycle, StrobePort, (byte)(StrbLevel ? 1 : 0)));
    }

    /// <summary>Everything in the ports at one moment, for stepping back, including the input levels (a program
    /// changes them when it turns an output pin into an input, and stepping back past a click on an input LED returns
    /// that input to its level at the time).</summary>
    public sealed class State
    {
        internal readonly byte[] Regs = new byte[Count];
        internal readonly byte[] LastPins = new byte[5];
        internal readonly byte[] Inputs = new byte[5];
        internal readonly byte[] Display = new byte[4];
        internal long TimerCycle;
        internal bool StafArmed, StafWritten, StraLevel, PortclLatched;
        internal int PinLogCount, SentCount, TypedCount;
        internal readonly double?[] AnalogVolts = new double?[8];
        internal DeviceState Devices;
    }

    /// <summary>Copies the ports' state into <paramref name="state"/> (reused, so a run allocates nothing).</summary>
    public void Save(State state)
    {
        Array.Copy(regs, state.Regs, Count);
        Array.Copy(lastPins, state.LastPins, 5);
        Array.Copy(ExternalInputs, state.Inputs, 5);
        Array.Copy(Display, state.Display, 4);
        state.TimerCycle = timerCycle;
        state.StafArmed = stafArmed;
        state.StafWritten = stafWritten;
        state.StraLevel = straLevel;
        state.PortclLatched = portclLatched;
        state.PinLogCount = PinLog.Count;
        state.SentCount = Sent.Count;
        state.TypedCount = Typed.Count;
        Array.Copy(analogVolts, state.AnalogVolts, analogVolts.Length);
        state.Devices = device;
    }

    public void Restore(State state)
    {
        Array.Copy(state.Regs, regs, Count);
        Array.Copy(state.LastPins, lastPins, 5);
        Array.Copy(state.Inputs, ExternalInputs, 5);
        Array.Copy(state.Display, Display, 4);
        timerCycle = state.TimerCycle;
        stafArmed = state.StafArmed;
        stafWritten = state.StafWritten;
        straLevel = state.StraLevel;
        portclLatched = state.PortclLatched;
        device = state.Devices;
        Array.Copy(state.AnalogVolts, analogVolts, analogVolts.Length);
        if (Sent.Count > state.SentCount) Sent.RemoveRange(state.SentCount, Sent.Count - state.SentCount);
        if (Typed.Count > state.TypedCount) Typed.RemoveRange(state.TypedCount, Typed.Count - state.TypedCount);
        if (PinLog.Count > state.PinLogCount) PinLog.RemoveRange(state.PinLogCount, PinLog.Count - state.PinLogCount);
    }

    public static bool Contains(int address) => address >= Base && address < Base + Count;

    /// <summary>Raw register value without side effects (for display).</summary>
    public byte Peek(int offset) => offset switch
    {
        PORTCL or TCNTH or TCNTL or PORTB or PORTA or PORTC or PORTD or PORTE => ReadPortValue(offset),
        SPDR when !WookieBehavior => device.ShiftReceived,
        _ => regs[offset],
    };

    public bool StafInterruptRequest => 0 != (regs[PIOC] & STAF) && 0 != (regs[PIOC] & STAI);

    // ------------------------------------------------------------------ direction masks (1 = output)

    public byte OutputMask(PortId port) => port switch
    {
        PortId.A => (byte)(0x78 | (0 != (regs[PACTL] & 0x80) ? 0x80 : 0)),
        PortId.B => 0xFF,
        PortId.C => regs[DDRC],
        PortId.D => PortDOutputs(),
        _ => 0x00,
    };

    /// <summary>Bits that exist on the port (port D has six).</summary>
    public static byte PinMask(PortId port) => PortId.D == port ? (byte)0x3F : (byte)0xFF;

    private byte Latch(PortId port) => port switch
    {
        PortId.A => WookieBehavior ? regs[PORTA] : device.PortALevels,
        PortId.B => regs[PORTB],
        PortId.C => regs[PORTC],
        PortId.D => PortDLevels(),
        _ => 0,
    };

    /// <summary>Levels on the pins: output latch where the pin is an output, external input elsewhere.</summary>
    public byte Pins(PortId port)
    {
        byte outMask = OutputMask(port);
        byte inputs = PortId.C == port && KeypadActive ? KeypadInputs() : ExternalInputs[(int)port];
        return (byte)(((Latch(port) & outMask) | (inputs & ~outMask)) & PinMask(port));
    }

    // ------------------------------------------------------------------ keypad

    /// <summary>The DDRC value the keypad requires: PC3-PC0 outputs (rows), PC7-PC4 inputs (columns).</summary>
    public const byte KeypadDdrc = 0x0F;

    /// <summary>
    /// True while the keypad is attached to port C (Wookie's Keypad window is open). It does not change on reset.
    /// </summary>
    public bool KeypadAttached { get; private set; }

    /// <summary>The key held down, 0-15, or -1 for none.</summary>
    public int KeypadKey { get; private set; } = -1;

    /// <summary>True when DDRC is $0F, the only setting with which the keypad drives port C.</summary>
    public bool KeypadDdrcCorrect => regs[DDRC] == KeypadDdrc;

    /// <summary>The keypad drives the column pins: it is attached and DDRC is $0F.</summary>
    public bool KeypadActive => KeypadAttached && KeypadDdrcCorrect;

    /// <summary>
    /// The levels the keypad puts on port C, as in Wookie 2.3.6: the column pins PC7-PC4 read 1, except that while
    /// key k is held, column PC(4 + k mod 4) reads 0 when row PC(k / 4) is driven low. (Key 5 joins row PC1 to column
    /// PC5; key B joins row PC2 to column PC7.) A key press does not set STAF or latch PORTCL.
    /// </summary>
    private byte KeypadInputs()
    {
        byte columns = 0xF0;
        if (0 <= KeypadKey && 0 == (Latch(PortId.C) & (1 << (KeypadKey / 4))))
            columns &= (byte)~(1 << (4 + KeypadKey % 4));
        return (byte)((ExternalInputs[(int)PortId.C] & 0x0F) | columns);
    }

    /// <summary>Attaches or detaches the keypad (opening or closing Wookie's Keypad window).</summary>
    public void AttachKeypad(bool attached, long cycle)
    {
        KeypadAttached = attached;
        if (!attached) KeypadKey = -1;
        Sample(cycle);
    }

    /// <summary>Holds a key down (0-15), or releases it with -1. Keys are momentary, as in Wookie.</summary>
    public void SetKeypadKey(int key, long cycle)
    {
        KeypadKey = KeypadAttached && key is >= 0 and <= 15 ? key : -1;
        Sample(cycle);
    }

    private int Tcnt => (int)(TimerCount(Cycles?.Invoke() ?? 0) & 0xFFFF);

    /// <summary>
    /// Timer counts since reset at an E-cycle count: the cycles plus 2 (so a read matches Wookie's TCNT values),
    /// divided by the prescaler chosen by TMSK2 PR1-PR0 (1, 4, 8, or 16).
    /// </summary>
    private long TimerCount(long cycle) => (cycle + 2) / ((regs[TMSK2] & 3) switch { 0 => 1, 1 => 4, 2 => 8, _ => 16 });

    /// <summary>
    /// True with Hc11Behavior.Wookie. Wookie 2.3.6 sets RTIF 8 E cycles before each multiple of the RTI period, rather
    /// than at it (measured with TCNT over 48 interrupts; tests/Hc11Quirks/W15), starts the timer flags at nonzero
    /// values (W17), and lets a write to PIOC set STAF (W22).
    /// </summary>
    public bool WookieBehavior { get; set; }

    /// <summary>The real-time interrupt period in E cycles: 2^13 times 1, 2, 4, or 8 (PACTL RTR1-RTR0).</summary>
    private int RtiPeriod => 8192 << (regs[PACTL] & 3);

    /// <summary>Sets the timer flags for the E cycles from the last update to <paramref name="cycle"/>.</summary>
    private void AdvanceTimer(long cycle)
    {
        if (cycle <= timerCycle)
        {
            timerCycle = cycle;
            return;
        }
        long from = TimerCount(timerCycle), to = TimerCount(cycle);
        if (to >> 16 != from >> 16) regs[TFLG2] |= 0x80;                         // TOF: TCNT passed $FFFF
        int early = WookieBehavior ? 8 : 0;
        if ((cycle + early) / RtiPeriod != (timerCycle + early) / RtiPeriod) regs[TFLG2] |= 0x40;    // RTIF
        AccumulateGatedTime(cycle);
        long counts = to - from;
        for (int i = 0; 5 > i; ++i)                                               // OC1F-OC4F, I4/O5F (TFLG1 bits 7-3)
        {
            if (4 == i && 0 != (regs[PACTL] & 0x04)) continue;                     // I4/O5 set: TI4/O5 is input capture 4
            int compare = (regs[TOC1 + 2 * i] << 8) | regs[TOC1 + 2 * i + 1];
            if (((compare - from - 1) & 0xFFFF) < counts) regs[TFLG1] |= (byte)(0x80 >> i);
        }
        timerCycle = cycle;
    }

    private const byte PAEN = 0x40, PAMOD = 0x20, PEDGE = 0x10, PAOVF = 0x20, PAIF = 0x10;

    /// <summary>Gated time accumulation: PACNT counts E/64 clocks while PA7 is at the gate level (high when PEDGE = 0).</summary>
    private void AccumulateGatedTime(long cycle)
    {
        byte pactl = regs[PACTL];
        if (0 == (pactl & PAEN) || 0 == (pactl & PAMOD)) return;
        bool pai = 0 != (lastPins[(int)PortId.A] & 0x80);
        bool gateOpen = 0 == (pactl & PEDGE) ? pai : !pai;
        if (!gateOpen) return;
        long ticks = cycle / 64 - timerCycle / 64;
        for (long t = 0; t < ticks; ++t) IncrementPulseCount();
    }

    private void IncrementPulseCount()
    {
        regs[PACNT] = (byte)(regs[PACNT] + 1);
        if (0 == regs[PACNT]) regs[TFLG2] |= PAOVF;
    }

    /// <summary>A PA7 edge: in event mode an active edge counts and sets PAIF; in gated mode the gate's closing sets PAIF.</summary>
    private void PulseAccumulatorEdge(byte oldPins, byte newPins)
    {
        byte pactl = regs[PACTL];
        bool was = 0 != (oldPins & 0x80), now = 0 != (newPins & 0x80);
        if (0 == (pactl & PAEN) || was == now) return;
        bool risingSelected = 0 != (pactl & PEDGE);
        if (0 == (pactl & PAMOD))
        {
            if (now == risingSelected)
            {
                IncrementPulseCount();
                regs[TFLG2] |= PAIF;
            }
        }
        else if (now == risingSelected)                                       // the gate closes: trailing edge
        {
            regs[TFLG2] |= PAIF;
        }
    }

    /// <summary>Input capture: an edge on PA2, PA1, or PA0 selected by TCTL2 latches TCNT into TIC1-TIC3.</summary>
    private void CaptureInputs(byte oldPins, byte newPins)
    {
        for (int i = 0; 3 > i; ++i)                                               // IC1 = PA2, IC2 = PA1, IC3 = PA0
        {
            int bit = 2 - i;
            bool was = 0 != (oldPins >> bit & 1), now = 0 != (newPins >> bit & 1);
            if (was == now) continue;
            int edges = regs[TCTL2] >> (4 - 2 * i) & 3;                          // 01 rising, 10 falling, 11 any
            if (0 == edges || (1 == edges && !now) || (2 == edges && now)) continue;
            regs[TIC1 + 2 * i] = (byte)(Tcnt >> 8);
            regs[TIC1 + 2 * i + 1] = (byte)Tcnt;
            regs[TFLG1] |= (byte)(0x04 >> i);
        }
    }

    /// <summary>
    /// The highest-priority enabled timer interrupt request, in the order of the Reference Manual's interrupt
    /// priority table (RTI, IC1-IC3, OC1-OC4, I4/O5, TOF, pulse accumulator overflow, pulse accumulator input), or null.
    /// </summary>
    /// <summary>True when TMSK1 or TMSK2 enables any timer or pulse accumulator interrupt.</summary>
    public bool TimerInterruptsEnabled => 0 != regs[TMSK1] || 0 != (regs[TMSK2] & 0xF0) || DeviceInterruptsEnabled;

    public (ushort Vector, string Name)? TimerInterrupt
    {
        get
        {
            byte flags2 = (byte)(regs[TFLG2] & regs[TMSK2]), flags1 = (byte)(regs[TFLG1] & regs[TMSK1]);
            if (0 != (flags2 & 0x40)) return (0xFFF0, "RTI");
            if (0 != (flags1 & 0x04)) return (0xFFEE, "IC1");
            if (0 != (flags1 & 0x02)) return (0xFFEC, "IC2");
            if (0 != (flags1 & 0x01)) return (0xFFEA, "IC3");
            if (0 != (flags1 & 0x80)) return (0xFFE8, "OC1");
            if (0 != (flags1 & 0x40)) return (0xFFE6, "OC2");
            if (0 != (flags1 & 0x20)) return (0xFFE4, "OC3");
            if (0 != (flags1 & 0x10)) return (0xFFE2, "OC4");
            if (0 != (flags1 & 0x08)) return (0xFFE0, "I4/O5");
            if (0 != (flags2 & 0x80)) return (0xFFDE, "TOF");
            if (0 != (flags2 & PAOVF)) return (0xFFDC, "PAOV");
            if (0 != (flags2 & PAIF)) return (0xFFDA, "PAI");
            return DeviceInterrupt;
        }
    }

    private byte ReadPortValue(int offset) => offset switch
    {
        PORTA => Pins(PortId.A),
        PORTB => ExpandedMode ? (byte)0 : regs[PORTB],
        PORTC => ExpandedMode ? (byte)0 : Pins(PortId.C),
        PORTCL => ExpandedMode ? (byte)0 : portclLatched ? regs[PORTCL] : Pins(PortId.C),
        PORTD => Pins(PortId.D),
        PORTE => Pins(PortId.E),
        TCNTH => (byte)(Tcnt >> 8),
        TCNTL => (byte)Tcnt,
        _ => regs[offset],
    };

    // ------------------------------------------------------------------ CPU access

    public byte Read(int address)
    {
        int offset = address - Base;
        switch (offset)
        {
            case PIOC:
                if (0 != (regs[PIOC] & STAF)) stafArmed = true;  // step 1 of the STAF clearing sequence
                return stafWritten ? (byte)(regs[PIOC] | STAF) : regs[PIOC];
            case PORTCL:
                // Step 2 in simple strobe mode (HNDS = 0) and full-input handshake (HNDS = 1, OIN = 0).
                if (stafArmed && 0x18 != (regs[PIOC] & 0x18))
                {
                    regs[PIOC] &= unchecked((byte)~STAF);
                    stafArmed = false;
                }
                Strobe(HNDS == (regs[PIOC] & (HNDS | OIN)));
                return ReadPortValue(PORTCL);
            case >= SPCR and <= ADR1 + 3 when !WookieBehavior:
                return ReadDevice(offset);
            default:
                return ReadPortValue(offset);
        }
    }

    public void Write(int address, byte value)
    {
        int offset = address - Base;
        switch (offset)
        {
            case PIOC:
                regs[PIOC] = (byte)((regs[PIOC] & STAF) | (value & 0x7F));  // STAF is read-only
                // Wookie stores a written STAF: PIOC reads it back, but it requests no interrupt (W22).
                stafWritten = WookieBehavior && 0 != (value & STAF);
                CheckStrobe();
                break;
            case DDRC:
            case DDRD:
            case PACTL:
            {
                // A pin turned from output to input keeps the level it had, as Wookie shows it: its input level
                // becomes the latch bit (until an input LED is clicked).
                PortId port = offset == DDRC ? PortId.C : offset == DDRD ? PortId.D : PortId.A;
                byte before = OutputMask(port);
                regs[offset] = value;
                byte nowInput = (byte)(before & ~OutputMask(port));
                ExternalInputs[(int)port] = (byte)((ExternalInputs[(int)port] & ~nowInput) | (Latch(port) & nowInput));
                break;
            }
            case PORTA:
            case PORTC:
                StoreOutputBits(offset == PORTA ? PortId.A : PortId.C, offset, value);
                break;
            case TCNTH:
            case TCNTL:
                break;                                                   // TCNT is read-only (outside test mode)
            case TFLG1:
            case TFLG2:
                regs[offset] &= (byte)~value;                            // writing 1 clears a flag
                break;
            case PORTCL:
                StoreOutputBits(PortId.C, PORTC, value);                 // writes go to the port C output latch
                if (stafArmed && 0x18 == (regs[PIOC] & 0x18))            // full-output handshake clears STAF on write
                {
                    regs[PIOC] &= unchecked((byte)~STAF);
                    stafArmed = false;
                }
                Strobe((HNDS | OIN) == (regs[PIOC] & (HNDS | OIN)));
                break;
            case PORTD:
                StoreOutputBits(PortId.D, PORTD, (byte)(value & 0x3F));
                break;
            case PORTE:
                break;                                                   // input only
            case PORTB:
                regs[PORTB] = value;
                // The display takes the byte only in simple strobe mode with PIOC set correctly: Wookie ignores a
                // write made while it shows "Incorrect PIOC Setup" (tests/Hc11Golden/probes/D_display_pioc*).
                if (!ExpandedMode && !DisplayPiocIncorrect) Display[3 - (Pins(PortId.C) & 3)] = value;
                Strobe(!Has(PIOC, HNDS));
                break;
            default:
                if (!WriteDevice(offset, value)) regs[offset] = value;
                break;
        }
        FollowPortA();
        if (DDRD == offset) CheckModeFault();
    }

    /// <summary>As in Wookie, a port write changes only the latch bits that are outputs at the time.</summary>
    private void StoreOutputBits(PortId port, int offset, byte value)
    {
        byte outMask = OutputMask(port);
        regs[offset] = (byte)((regs[offset] & ~outMask) | (value & outMask));
    }

    // ------------------------------------------------------------------ outside world

    /// <summary>Sets one external input pin level (clicking an input LED).</summary>
    public void SetInput(PortId port, int bit, bool level, long cycle)
    {
        byte mask = (byte)(1 << bit);
        if (level) ExternalInputs[(int)port] |= mask;
        else ExternalInputs[(int)port] &= (byte)~mask;
        if (PortId.E == port) analogVolts[bit] = null;
        Sample(cycle);
        CheckModeFault();
    }

    /// <summary>Current level of the STRA input pin.</summary>
    public bool StraLevel => straLevel;

    /// <summary>
    /// Drives the STRA pin. An active edge (rising when EGA = 1, falling when EGA = 0) latches the port C pins
    /// into PORTCL, sets STAF, and disarms a pending STAF clear.
    /// </summary>
    public void SetStra(bool level)
    {
        if (level == straLevel) return;
        straLevel = level;
        bool risingIsActive = 0 != (regs[PIOC] & EGA);
        if (level == risingIsActive)
        {
            regs[PORTCL] = Pins(PortId.C);
            portclLatched = true;
            regs[PIOC] |= STAF;
            stafArmed = false;
            AnswerStrobe();
        }
    }

    /// <summary>Produces one complete active edge on STRA (the STRA button).</summary>
    public void PulseStra()
    {
        bool active = 0 != (regs[PIOC] & EGA);
        SetStra(!active);
        SetStra(active);
    }

    /// <summary>Records any pin changes at the given cycle count. Called after each instruction.</summary>
    public void Sample(long cycle)
    {
        RunDevices(cycle);
        AdvanceTimer(cycle);
        LogPins(cycle);
    }

    private void LogPins(long cycle)
    {
        for (int p = 0; 5 > p; ++p)
        {
            byte pins = Pins((PortId)p);
            if (pins == lastPins[p]) continue;
            if (p == (int)PortId.A)
            {
                CaptureInputs(lastPins[p], pins);
                PulseAccumulatorEdge(lastPins[p], pins);
            }
            bool lineChanged = (int)PortId.D == p && 0 != ((pins ^ lastPins[p]) & Rxd);
            lastPins[p] = pins;
            if (lineChanged) ReceiveLineEdge(0 != (pins & Rxd), cycle);
            PinLog.Add(new PinEvent(cycle, (PortId)p, pins));
            if (200_000 < PinLog.Count) PinLog.RemoveRange(0, 100_000);
        }
        if (!HasStrb || StrbLevel == device.StrobeLogged) return;
        device.StrobeLogged = StrbLevel;
        PinLog.Add(new PinEvent(cycle, StrobePort, (byte)(StrbLevel ? 1 : 0)));
    }
}
