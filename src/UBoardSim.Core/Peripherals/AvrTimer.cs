// SPDX-License-Identifier: MIT
// Ported from avr8js, src/peripherals/timer.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), sections on
// Timer/Counter0, Timer/Counter1, and Timer/Counter2.

using UBoardSim.Core.Cpu;

namespace UBoardSim.Core.Peripherals;

/// <summary>A timer/counter's size, prescaler, interrupt vectors, register addresses, register bits, and pins.</summary>
public sealed record AvrTimerConfig
{
    /// <summary>8 or 16.</summary>
    public required int Bits { get; init; }

    /// <summary>The clock domain of the timer, which the sleep modes and PRR can stop.</summary>
    public ClockDomain Domain { get; init; } = ClockDomain.Io;

    /// <summary>The prescaler divider for each clock select (CSn2:0) value; 0 means stopped or an external clock.</summary>
    public required IReadOnlyList<int> Dividers { get; init; }

    // Interrupt vectors (word addresses); 0 means the timer does not have the interrupt.
    public required byte CaptureInterrupt { get; init; }
    public required byte CompAInterrupt { get; init; }
    public required byte CompBInterrupt { get; init; }
    public byte CompCInterrupt { get; init; }
    public required byte OvfInterrupt { get; init; }

    // Register addresses; 0 means the timer does not have the register.
    public required int TIFR { get; init; }
    public required int OCRA { get; init; }
    public required int OCRB { get; init; }
    public int OCRC { get; init; }
    public int ICR { get; init; }
    public required int TCNT { get; init; }
    public required int TCCRA { get; init; }
    public required int TCCRB { get; init; }
    public int TCCRC { get; init; }
    public required int TIMSK { get; init; }

    // TIFR bits (masks); ICF of 0 means the timer has no input capture unit.
    public byte TOV { get; init; } = 1;
    public byte ICF { get; init; }
    public byte OCFA { get; init; } = 2;
    public byte OCFB { get; init; } = 4;
    public byte OCFC { get; init; }

    // TIMSK bits (masks)
    public byte TOIE { get; init; } = 1;
    public byte OCIEA { get; init; } = 2;
    public byte OCIEB { get; init; } = 4;
    public byte OCIEC { get; init; }
    public byte ICIE { get; init; }

    // Input capture pin: the PORTx address of the port (0 means none), and the pin number.
    public int CapturePort { get; init; }
    public int CapturePin { get; init; }

    // Output compare pins: the PORTx address of the port, and the pin number. A port of 0 means no pin.
    public required int CompPortA { get; init; }
    public required int CompPinA { get; init; }
    public required int CompPortB { get; init; }
    public required int CompPinB { get; init; }
    public int CompPortC { get; init; }
    public int CompPinC { get; init; }

    // External clock input pin: the PORTx address of the port (0 means none), and the pin number.
    public int ExternalClockPort { get; init; }
    public int ExternalClockPin { get; init; }

    /// <summary>
    /// True when TIMSK and TIFR also hold another timer's bits (the ATtiny25/45/85's Timer/Counter0 and
    /// Timer/Counter1): stopping this timer's clock (PRR) then leaves them readable and writable.
    /// </summary>
    public bool SharedInterruptRegisters { get; init; }

    /// <summary>ASSR, for a timer that can be clocked asynchronously from TOSC1 (Timer/Counter2); 0 for none.</summary>
    public int ASSR { get; init; }

    // TOSC1 and TOSC2: the PORTx address of the port (0 means none), and the pin number. With AS2 set they are
    // disconnected from the port, as the oscillator's input and output.
    public int Tosc1Port { get; init; }
    public int Tosc1Pin { get; init; }
    public int Tosc2Port { get; init; }
    public int Tosc2Pin { get; init; }
}

/// <summary>The ATmega328P's timer/counters.</summary>
public static class AvrTimerConfigs
{
    /// <summary>Prescaler dividers of Timer/Counter0 and Timer/Counter1. CS = 6 and 7 select the external clock.</summary>
    private static readonly int[] Timer01Dividers = [0, 1, 8, 64, 256, 1024, 0, 0];

    /// <summary>Timer/Counter0 (8-bit). OC0A is PD6, OC0B is PD5, and the external clock T0 is PD4.</summary>
    public static readonly AvrTimerConfig Timer0 = new()
    {
        Domain = ClockDomain.Timer0,
        Bits = 8,
        CaptureInterrupt = 0,
        CompAInterrupt = 0x1C,
        CompBInterrupt = 0x1E,
        OvfInterrupt = 0x20,
        TIFR = 0x35,
        OCRA = 0x47,
        OCRB = 0x48,
        TCNT = 0x46,
        TCCRA = 0x44,
        TCCRB = 0x45,
        TIMSK = 0x6E,
        Dividers = Timer01Dividers,
        CompPortA = AvrPortConfigs.PortD.PORT,
        CompPinA = 6,
        CompPortB = AvrPortConfigs.PortD.PORT,
        CompPinB = 5,
        ExternalClockPort = AvrPortConfigs.PortD.PORT,
        ExternalClockPin = 4,
    };

    /// <summary>Timer/Counter1 (16-bit). OC1A is PB1, OC1B is PB2, the external clock T1 is PD5, and the input capture pin ICP1 is PB0.</summary>
    public static readonly AvrTimerConfig Timer1 = new()
    {
        Domain = ClockDomain.Timer1,
        Bits = 16,
        CaptureInterrupt = 0x14,
        CompAInterrupt = 0x16,
        CompBInterrupt = 0x18,
        OvfInterrupt = 0x1A,
        TIFR = 0x36,
        OCRA = 0x88,
        OCRB = 0x8A,
        ICR = 0x86,
        TCNT = 0x84,
        TCCRA = 0x80,
        TCCRB = 0x81,
        TCCRC = 0x82,
        TIMSK = 0x6F,
        Dividers = Timer01Dividers,
        CompPortA = AvrPortConfigs.PortB.PORT,
        CompPinA = 1,
        CompPortB = AvrPortConfigs.PortB.PORT,
        CompPinB = 2,
        ExternalClockPort = AvrPortConfigs.PortD.PORT,
        ExternalClockPin = 5,
        ICF = 0x20,
        ICIE = 0x20,
        CapturePort = AvrPortConfigs.PortB.PORT,
        CapturePin = 0,
    };

    /// <summary>Timer/Counter2 (8-bit, with its own prescaler). OC2A is PB3 and OC2B is PD3.</summary>
    public static readonly AvrTimerConfig Timer2 = new()
    {
        Domain = ClockDomain.Timer2,
        Bits = 8,
        CaptureInterrupt = 0,
        CompAInterrupt = 0x0E,
        CompBInterrupt = 0x10,
        OvfInterrupt = 0x12,
        TIFR = 0x37,
        OCRA = 0xB3,
        OCRB = 0xB4,
        TCNT = 0xB2,
        TCCRA = 0xB0,
        TCCRB = 0xB1,
        TIMSK = 0x70,
        Dividers = [0, 1, 8, 32, 64, 128, 256, 1024],
        ASSR = 0xB6,
        Tosc1Port = AvrPortConfigs.PortB.PORT,
        Tosc1Pin = 6,
        Tosc2Port = AvrPortConfigs.PortB.PORT,
        Tosc2Pin = 7,
        CompPortA = AvrPortConfigs.PortB.PORT,
        CompPinA = 3,
        CompPortB = AvrPortConfigs.PortD.PORT,
        CompPinB = 3,
    };
}

/// <summary>
/// A timer/counter: counting with a prescaler or an external clock, the waveform generation modes (normal, CTC, fast
/// PWM, phase correct PWM, and phase and frequency correct PWM), output compare pins, and the overflow and compare
/// match interrupts. A compare match (TCNT equal to OCRnx) sets OCFnx and changes OCnx at the next timer clock, as
/// the datasheet says, and a CPU write to TCNT blocks the compare matches of the timer clock after it, even while the
/// timer is stopped. Timer/Counter1 also has the input capture unit: an edge on ICP1 (or of the analog comparator
/// output, with ACIC set) copies TCNT1 to ICR1 and sets ICF1, after the optional noise canceler. The Tn and ICPn pins
/// pass through a synchronizer and edge detector (<see cref="AvrInputSynchronizer"/>): an edge takes effect three cycles after
/// the pin changes. Timer/Counter2 can count asynchronously (ASSR AS2) from the clock on TOSC1
/// (<see cref="AsynchronousClockHz"/>, a 32.768 kHz watch crystal or an external clock): it then keeps counting in
/// power-save and extended standby, and a write to TCNT2, OCR2A, OCR2B, TCCR2A, or TCCR2B takes effect after two
/// rising edges of TOSC1, with its update busy flag in ASSR set until then. The counter advances only when the CPU
/// reads TCNT or a scheduled clock event runs, so it costs nothing between those times.
/// </summary>
public sealed class AvrTimer
{
    /// <summary>The cycle in which the program last wrote TIFR, as the timer's events see it, and the bits it wrote.</summary>
    private long flagClearCycle = -1;
    private byte flagClearMask;

    /// <summary>
    /// Sets a flag in TIFR, unless the program cleared it by writing 1 in the same cycle: the clear wins, as an Arduino
    /// Uno measured for TIFR0 (tools/measurements/v2b_flags); the datasheet does not say.
    /// </summary>
    private void SetFlag(AvrInterruptConfig flag)
    {
        if (cpu.Cycles == flagClearCycle && 0 != (flagClearMask & flag.FlagMask))
        {
            return;
        }
        cpu.SetInterruptFlag(flag);
    }

    /// <summary>Schedules a clock event in this peripheral's clock domain, which the sleep modes and PRR can stop.</summary>
    private void AddClockEvent(Action callback, long cycles) => cpu.AddClockEvent(callback, cycles, config.Domain);

    /// <summary>
    /// The Tn and ICPn synchronizer: the pin is sampled at the next system clock after it changes, and the edge detector
    /// passes a Tn edge on two cycles later, three cycles in all (the datasheet gives 2.5 to 3.5, depending on where in
    /// the system clock cycle the edge falls; an Arduino Uno and Mega counted an edge that T0 drove as an output in the
    /// third cycle, tools/measurements/v2_timers).
    /// </summary>
    private const int TimerPinSampleCycles = 1, TimerPinEdgeCycles = 2;

    /// <summary>The cycles from the sample of an ICPn edge to the capture: ICRn then holds the count of the cycle after
    /// the edge's sample, one cycle before a Tn edge would count, as an Arduino Uno and Mega measured it
    /// (tools/measurements/v2_timers).</summary>
    private const int CapturePinEdgeCycles = 1;

    /// <summary>Clock select values that count external clock edges on the Tn pin.</summary>
    private const int ExternalClockFallingEdge = 6, ExternalClockRisingEdge = 7;

    private enum TimerMode { Normal, PwmPhaseCorrect, Ctc, FastPwm, PwmPhaseFrequencyCorrect, Reserved }

    private enum TovUpdateMode { Max, Top, Bottom }

    private enum OcrUpdateMode { Immediate, Top, Bottom }

    /// <summary>Marks a mode whose TOP is OCRnA.</summary>
    private const int TopOcrA = 1;

    /// <summary>Marks a mode whose TOP is ICRn.</summary>
    private const int TopIcr = 2;

    /// <summary>In this mode, COMnA = 1 toggles OCnA on compare match (otherwise COMnA = 1 is disconnected in PWM modes).</summary>
    private const int OcToggle = 1;

    private readonly record struct WgmConfig(TimerMode Mode, int TopValue, OcrUpdateMode OcrUpdate, TovUpdateMode TovUpdate, int Flags);

    /// <summary>Waveform generation modes of the 8-bit timers, by WGM value.</summary>
    private static readonly WgmConfig[] WgmModes8Bit =
    [
        /*0*/ new(TimerMode.Normal, 0xFF, OcrUpdateMode.Immediate, TovUpdateMode.Max, 0),
        /*1*/ new(TimerMode.PwmPhaseCorrect, 0xFF, OcrUpdateMode.Top, TovUpdateMode.Bottom, 0),
        /*2*/ new(TimerMode.Ctc, TopOcrA, OcrUpdateMode.Immediate, TovUpdateMode.Max, 0),
        /*3*/ new(TimerMode.FastPwm, 0xFF, OcrUpdateMode.Bottom, TovUpdateMode.Max, 0),
        /*4*/ new(TimerMode.Reserved, 0xFF, OcrUpdateMode.Immediate, TovUpdateMode.Max, 0),
        /*5*/ new(TimerMode.PwmPhaseCorrect, TopOcrA, OcrUpdateMode.Top, TovUpdateMode.Bottom, OcToggle),
        /*6*/ new(TimerMode.Reserved, 0xFF, OcrUpdateMode.Immediate, TovUpdateMode.Max, 0),
        /*7*/ new(TimerMode.FastPwm, TopOcrA, OcrUpdateMode.Bottom, TovUpdateMode.Top, OcToggle),
    ];

    /// <summary>Waveform generation modes of the 16-bit timer, by WGM value (datasheet Table 16-4).</summary>
    private static readonly WgmConfig[] WgmModes16Bit =
    [
        /*0 */ new(TimerMode.Normal, 0xFFFF, OcrUpdateMode.Immediate, TovUpdateMode.Max, 0),
        /*1 */ new(TimerMode.PwmPhaseCorrect, 0x00FF, OcrUpdateMode.Top, TovUpdateMode.Bottom, 0),
        /*2 */ new(TimerMode.PwmPhaseCorrect, 0x01FF, OcrUpdateMode.Top, TovUpdateMode.Bottom, 0),
        /*3 */ new(TimerMode.PwmPhaseCorrect, 0x03FF, OcrUpdateMode.Top, TovUpdateMode.Bottom, 0),
        /*4 */ new(TimerMode.Ctc, TopOcrA, OcrUpdateMode.Immediate, TovUpdateMode.Max, 0),
        /*5 */ new(TimerMode.FastPwm, 0x00FF, OcrUpdateMode.Bottom, TovUpdateMode.Top, 0),
        /*6 */ new(TimerMode.FastPwm, 0x01FF, OcrUpdateMode.Bottom, TovUpdateMode.Top, 0),
        /*7 */ new(TimerMode.FastPwm, 0x03FF, OcrUpdateMode.Bottom, TovUpdateMode.Top, 0),
        /*8 */ new(TimerMode.PwmPhaseFrequencyCorrect, TopIcr, OcrUpdateMode.Bottom, TovUpdateMode.Bottom, 0),
        /*9 */ new(TimerMode.PwmPhaseFrequencyCorrect, TopOcrA, OcrUpdateMode.Bottom, TovUpdateMode.Bottom, OcToggle),
        /*10*/ new(TimerMode.PwmPhaseCorrect, TopIcr, OcrUpdateMode.Top, TovUpdateMode.Bottom, 0),
        /*11*/ new(TimerMode.PwmPhaseCorrect, TopOcrA, OcrUpdateMode.Top, TovUpdateMode.Bottom, OcToggle),
        /*12*/ new(TimerMode.Ctc, TopIcr, OcrUpdateMode.Immediate, TovUpdateMode.Max, 0),
        /*13*/ new(TimerMode.Reserved, 0xFFFF, OcrUpdateMode.Immediate, TovUpdateMode.Max, 0),
        /*14*/ new(TimerMode.FastPwm, TopIcr, OcrUpdateMode.Bottom, TovUpdateMode.Top, OcToggle),
        /*15*/ new(TimerMode.FastPwm, TopOcrA, OcrUpdateMode.Bottom, TovUpdateMode.Top, OcToggle),
    ];

    /// <summary>The output pin action for COMnx = 1, 2, and 3 in the non-PWM modes; 0 is "connected, no action".</summary>
    private static PinOverrideMode CompToOverride(int comp) => comp switch
    {
        1 => PinOverrideMode.Toggle,
        2 => PinOverrideMode.Clear,
        3 => PinOverrideMode.Set,
        _ => PinOverrideMode.Enable,
    };

    // TCCRnB input capture bits
    private const byte ICNC = 0x80; // Input Capture Noise Canceler
    private const byte ICES = 0x40; // Input Capture Edge Select: 1 for a rising edge

    /// <summary>The noise canceler's delay: the input must be the same in 4 successive system clock samples.</summary>
    private const int NoiseCancelerCycles = 4;

    // Force Output Compare (FOC) bits
    private const int FOCA = 1 << 7;
    private const int FOCB = 1 << 6;
    private const int FOCC = 1 << 5;

    private readonly AvrCpu cpu;
    private readonly AvrTimerConfig config;
    private readonly int max;
    private readonly bool hasOcrC;

    /// <summary>The clock event that advances the counter; kept so it can be rescheduled and cleared.</summary>
    private readonly Action countEvent;

    private readonly Action<bool> externalClockCallback;

    /// <summary>The synchronizer and edge detector of the Tn pin, which run whatever clock the timer selects.</summary>
    private readonly AvrInputSynchronizer externalClockSync;

    /// <summary>The synchronizer of the ICPn pin.</summary>
    private readonly AvrInputSynchronizer captureSync;

    /// <summary>The cycle (or, counting asynchronously, the TOSC1 clock edge) up to which the counter has counted.</summary>
    private long lastCycle;
    private int ocrA;
    private int nextOcrA;
    private int ocrB;
    private int nextOcrB;
    private int ocrC;
    private int nextOcrC;
    private OcrUpdateMode ocrUpdateMode = OcrUpdateMode.Immediate;
    private TovUpdateMode tovUpdateMode = TovUpdateMode.Max;
    private int icr; // only for 16-bit timers
    private TimerMode timerMode;
    private int topValue;
    private int tcnt;
    private int tcntNext;
    private int compA;
    private int compB;
    private int compC;
    private bool tcntUpdated;

    /// <summary>True after a TCNT write until the next timer clock, whose compare matches the write blocks.</summary>
    private bool compareBlocked;
    private bool updateDivider;
    private bool countingUp = true;
    private int divider;
    private AvrIoPort? externalClockPort;

    /// <summary>True while ASSR AS2 is set: the counter counts the TOSC1 clock.</summary>
    private bool asynchronous;

    /// <summary>The prescaler whose ticks the counter counts with a prescaled clock (clk/N).</summary>
    private AvrTimerPrescaler prescaler;

    /// <summary>
    /// The prescaler that clocks the timer: its own until the chip's <see cref="AvrPrescalerReset"/> sets the one it
    /// shares (Timer/Counter0 and Timer/Counter1 share one).
    /// </summary>
    public AvrTimerPrescaler Prescaler
    {
        get => prescaler;
        set
        {
            prescaler.Detach(this);
            prescaler = value;
            value.Attach(this);
            if (0 != config.ASSR)
            {
                value.Now = () => Now;
                value.CountsTosc1 = asynchronous;
            }
            updateDivider = true;
            cpu.ClearClockEvent(countEvent);
            AddClockEvent(countEvent, 0);
        }
    }

    /// <summary>Before a prescaler reset: counts up to now with the old prescaler ticks.</summary>
    internal void PrescalerResetting()
    {
        if (!cpu.IsFrozen(config.Domain))
        {
            Count(false);
        }
    }

    /// <summary>After a prescaler reset or a change of its hold: a prescaled clock counts from the new ticks, and TSM
    /// holds or releases clk/1 too, as an Arduino Uno and Mega measured it.</summary>
    /// <param name="startDelay">The cycles after now at which the prescaler starts from 0: 1 for a reset pulse or a
    /// release from TSM, as an Arduino Uno and Mega measured it (tools/measurements/v2_timers).</param>
    /// <param name="clk1Delay">The cycles after now from which a timer at clk/1 counts: 1 for a release from TSM, 0
    /// otherwise.</param>
    internal void PrescalerRestarted(int startDelay, int clk1Delay)
    {
        if (0 >= divider)
        {
            return; // stopped, or an external clock: not from the prescaler
        }
        lastCycle = Now + (1 < divider ? startDelay : clk1Delay);
        cpu.ClearClockEvent(countEvent);
        if (!prescaler.Held)
        {
            AddClockEvent(countEvent, CyclesUntil(lastCycle + divider));
        }
    }

    /// <summary>The CPU cycles until a prescaler reset takes effect: 0, or, counting asynchronously, until the next
    /// TOSC1 edge.</summary>
    internal long PrescalerResetDelay => asynchronous && 0 < asynchronousClockHz ? Math.Max(1, CyclesUntil(Now + 1)) : 0;

    // The time base of the asynchronous clock: the TOSC1 edges counted (with the fraction of the next) at a cycle.
    private long asyncBaseCycle;
    private double asyncBaseTicks;

    /// <summary>Counts asynchronous register writes, so one that a reset abandoned does nothing.</summary>
    private int asyncWriteGeneration;

    /// <summary>
    /// The frequency of the clock on TOSC1, in hertz: a 32.768 kHz watch crystal, or an external clock with ASSR
    /// EXCLK; 0 when nothing is connected (an Uno, whose TOSC1 and TOSC2 carry the 16 MHz crystal, and a Mega, which
    /// does not connect them). Only Timer/Counter2 uses it.
    /// </summary>
    public double AsynchronousClockHz
    {
        get => asynchronousClockHz;
        set
        {
            RebaseAsynchronousClock();
            asynchronousClockHz = value;
            Reschedule();
        }
    }

    private double asynchronousClockHz;

    /// <summary>The system clock, whose frequency relates the TOSC1 clock to CPU cycles; null for 16 MHz.</summary>
    public AvrClock? Clock
    {
        get => clock;
        set
        {
            clock = value;
            if (null != value)
            {
                value.FrequencyChanging += RebaseAsynchronousClock;
            }
        }
    }

    private AvrClock? clock;

    /// <summary>True while the timer counts the TOSC1 clock (ASSR AS2 set).</summary>
    public bool Asynchronous => asynchronous;

    /// <summary>The timer's clock domain.</summary>
    public ClockDomain Domain => config.Domain;

    /// <summary>Raised when ASSR AS2 changes, for the sleep modes, which stop an asynchronous Timer/Counter2 only in
    /// power-down and standby.</summary>
    public event Action? AsynchronousChanged;

    /// <summary>Raised at each compare match A (when OCFA is set), which clocks the ATtiny USI with USICS1:0 = 01.</summary>
    public event Action? CompareMatchA;

    private double CpuHz => clock?.Frequency ?? 16e6;

    /// <summary>The TOSC1 edges since the time base, with the fraction of the next, at <paramref name="cycles"/>.</summary>
    private double AsyncTicks(long cycles) => asyncBaseTicks + (cycles - asyncBaseCycle) * asynchronousClockHz / CpuHz;

    /// <summary>Moves the asynchronous time base to now, before the CPU clock or the TOSC1 clock changes.</summary>
    private void RebaseAsynchronousClock()
    {
        asyncBaseTicks = AsyncTicks(cpu.Cycles);
        asyncBaseCycle = cpu.Cycles;
    }

    /// <summary>Now, in the counter's clock: the CPU cycle, or, counting asynchronously, the TOSC1 edge.</summary>
    private long Now => asynchronous ? (long)Math.Floor(AsyncTicks(cpu.Cycles) + 1e-9) : cpu.Cycles;

    /// <summary>The CPU cycles from now until <paramref name="time"/> in the counter's clock.</summary>
    private long CyclesUntil(long time)
    {
        if (!asynchronous)
        {
            return time - cpu.Cycles;
        }
        double cycle = asyncBaseCycle + (time - asyncBaseTicks) * CpuHz / asynchronousClockHz;
        return Math.Max(0, (long)Math.Ceiling(cycle - 1e-9) - cpu.Cycles);
    }

    /// <summary>Counts up to now and schedules the next count again with the current clock.</summary>
    private void Reschedule()
    {
        updateDivider = true;
        cpu.ClearClockEvent(countEvent);
        AddClockEvent(countEvent, 0);
    }

    // ASSR bits
    private const byte EXCLK = 0x40, AS2 = 0x20, TCN2UB = 0x10, OCR2AUB = 0x08, OCR2BUB = 0x04, TCR2AUB = 0x02,
        TCR2BUB = 0x01;

    /// <summary>The temporary register used to access 16-bit registers (datasheet section 16.3).</summary>
    private byte highByteTemp;

    // Interrupts
    private readonly AvrInterruptConfig ovf;
    private readonly AvrInterruptConfig ocfA;
    private readonly AvrInterruptConfig ocfB;
    private readonly AvrInterruptConfig ocfC;
    private readonly AvrInterruptConfig? icf;

    // Input capture
    private readonly AvrIoPort? capturePort;
    private bool captureFromComparator;
    private bool comparatorOutput;

    /// <summary>The capture input as the edge detector sees it, after the noise canceler.</summary>
    private bool captureInputLevel;

    /// <summary>Counts capture input changes, so a noise canceler check for an earlier change does nothing.</summary>
    private int captureInputGeneration;

    public AvrTimer(AvrCpu cpu, AvrTimerConfig config)
    {
        this.cpu = cpu;
        this.config = config;
        max = 16 == config.Bits ? 0xFFFF : 0xFF;
        hasOcrC = config.OCRC > 0;
        countEvent = () => Count();
        prescaler = new AvrTimerPrescaler(cpu);
        prescaler.Attach(this);
        if (0 != config.ASSR)
        {
            prescaler.Now = () => Now;
        }
        externalClockSync = new AvrInputSynchronizer(cpu, config.Domain, TimerPinSampleCycles, TimerPinEdgeCycles,
            () => null != externalClockPort && externalClockPort.PinLevel(config.ExternalClockPin),
            level =>
            {
                int cs = CS;
                if (0 == divider && (ExternalClockFallingEdge == cs || ExternalClockRisingEdge == cs)
                    && level == (ExternalClockRisingEdge == cs))
                {
                    Count(false, true);
                }
            });
        externalClockCallback = _ => externalClockSync.InputChanged();
        captureSync = new AvrInputSynchronizer(cpu, config.Domain, TimerPinSampleCycles, CapturePinEdgeCycles,
            () => null != capturePort && capturePort.PinLevel(config.CapturePin),
            _ =>
            {
                if (!captureFromComparator)
                {
                    CaptureInputChanged();
                }
            });
        ovf = new AvrInterruptConfig
        {
            Address = config.OvfInterrupt, FlagRegister = (ushort)config.TIFR, FlagMask = config.TOV,
            EnableRegister = (ushort)config.TIMSK, EnableMask = config.TOIE,
        };
        ocfA = new AvrInterruptConfig
        {
            Address = config.CompAInterrupt, FlagRegister = (ushort)config.TIFR, FlagMask = config.OCFA,
            EnableRegister = (ushort)config.TIMSK, EnableMask = config.OCIEA,
        };
        ocfB = new AvrInterruptConfig
        {
            Address = config.CompBInterrupt, FlagRegister = (ushort)config.TIFR, FlagMask = config.OCFB,
            EnableRegister = (ushort)config.TIMSK, EnableMask = config.OCIEB,
        };
        ocfC = new AvrInterruptConfig
        {
            Address = config.CompCInterrupt, FlagRegister = (ushort)config.TIFR, FlagMask = config.OCFC,
            EnableRegister = (ushort)config.TIMSK, EnableMask = config.OCIEC,
        };

        if (0 != config.ICF)
        {
            icf = new AvrInterruptConfig
            {
                Address = config.CaptureInterrupt, FlagRegister = (ushort)config.TIFR, FlagMask = config.ICF,
                EnableRegister = (ushort)config.TIMSK, EnableMask = config.ICIE,
            };
            capturePort = cpu.GpioByPort.GetValueOrDefault(config.CapturePort);
            if (null != capturePort)
            {
                capturePort.PinChanged += (pin, _) =>
                {
                    if (config.CapturePin == pin)
                    {
                        captureSync!.InputChanged();
                    }
                };
            }
            captureSync.Reset();
            captureSync.Reset();
        externalClockSync.Reset();
        captureInputLevel = RawCaptureInput;

            // Reading ICRnL latches ICRnH in the temporary register, which a read of ICRnH returns.
            cpu.ReadHooks[config.ICR] = address =>
            {
                cpu.Data[address + 1] = (byte)(icr >> 8);
                return (byte)(icr & 0xFF);
            };
        }

        cpu.SetRegisterDomain(config.Domain, config.TCCRA, config.TCCRB, config.TCCRC, config.TCNT, config.OCRA,
            config.OCRB);
        if (!config.SharedInterruptRegisters)
        {
            cpu.SetRegisterDomain(config.Domain, config.TIFR, config.TIMSK);
        }
        if (16 == config.Bits)
        {
            // The high bytes; an 8-bit timer's next addresses are other registers (SPL after the ATtiny24/44/84's OCR0B).
            cpu.SetRegisterDomain(config.Domain, config.TCNT + 1, config.OCRA + 1, config.OCRB + 1, config.ICR,
                config.ICR + 1);
        }
        cpu.DomainResumed += (domain, stoppedCycles) =>
        {
            if (config.Domain != domain)
            {
                return;
            }
            // The counter did not count while its clock was stopped.
            if (asynchronous)
            {
                if (0 != divider)
                {
                    lastCycle += (long)Math.Floor(stoppedCycles * AsynchronousClockHz / CpuHz);
                }
            }
            else if (0 != divider)
            {
                // Counts it had not yet made when the clock stopped stay; the next comes at the prescaler's next
                // tick, which the I/O clock's stop (if it stopped too) has already delayed.
                long pending = Math.Max(0, (cpu.Cycles - stoppedCycles - lastCycle) / divider);
                lastCycle = prescaler.LastTick(cpu.Cycles, divider) - pending * divider;
            }
            CaptureInputChanged(); // the edge detector sees the input as it is now
        };

        UpdateWgmConfig();
        cpu.ReadHooks[config.TCNT] = address =>
        {
            if (asynchronous && cpu.Cycles < countStaleUntil)
            {
                return cpu.Data[address] = (byte)countBeforeSleep;
            }
            if (!cpu.IsFrozen(config.Domain))
            {
                Count(false); // while the clock is stopped, the count is as it was when it stopped
            }
            if (16 == config.Bits)
            {
                cpu.Data[address + 1] = (byte)(tcnt >> 8);
            }
            return cpu.Data[address] = (byte)(tcnt & 0xFF);
        };

        // Hooks that return false let the CPU store the written value too.
        cpu.WriteHooks[config.TCNT] = (value, _, _, _) =>
        {
            tcntNext = (highByteTemp << 8) | value;
            countingUp = true;
            tcntUpdated = true;
            if (!cpu.UpdateClockEvent(countEvent, 0))
            {
                // No timer clock is scheduled (stopped, or the external clock): the write takes effect now, so the
                // next external edge counts from the written value.
                Count(false);
            }
            return false;
        };
        cpu.WriteHooks[config.OCRA] = (value, _, _, _) =>
        {
            nextOcrA = (highByteTemp << 8) | value;
            if (OcrUpdateMode.Immediate == ocrUpdateMode)
            {
                ocrA = nextOcrA;
            }
            return false;
        };
        cpu.WriteHooks[config.OCRB] = (value, _, _, _) =>
        {
            nextOcrB = (highByteTemp << 8) | value;
            if (OcrUpdateMode.Immediate == ocrUpdateMode)
            {
                ocrB = nextOcrB;
            }
            return false;
        };
        if (hasOcrC)
        {
            cpu.WriteHooks[config.OCRC] = (value, _, _, _) =>
            {
                nextOcrC = (highByteTemp << 8) | value;
                if (OcrUpdateMode.Immediate == ocrUpdateMode)
                {
                    ocrC = nextOcrC;
                }
                return false;
            };
        }
        if (16 == config.Bits)
        {
            cpu.WriteHooks[config.ICR] = (value, _, _, _) =>
            {
                icr = (highByteTemp << 8) | value;
                return false;
            };
            CpuMemoryHook updateTempRegister = (value, _, _, _) =>
            {
                highByteTemp = value;
                return false;
            };
            CpuMemoryHook updateOcrHighRegister = (value, _, address, _) =>
            {
                highByteTemp = (byte)(value & (OcrMask >> 8));
                cpu.Data[address] = highByteTemp;
                return true;
            };
            cpu.WriteHooks[config.TCNT + 1] = updateTempRegister;
            cpu.WriteHooks[config.OCRA + 1] = updateOcrHighRegister;
            cpu.WriteHooks[config.OCRB + 1] = updateOcrHighRegister;
            if (hasOcrC)
            {
                cpu.WriteHooks[config.OCRC + 1] = updateOcrHighRegister;
            }
            cpu.WriteHooks[config.ICR + 1] = updateTempRegister;
        }
        cpu.WriteHooks[config.TCCRA] = (value, _, _, _) =>
        {
            cpu.Data[config.TCCRA] = value;
            UpdateWgmConfig();
            return true;
        };
        cpu.WriteHooks[config.TCCRB] = (value, _, _, _) =>
        {
            if (0 == config.TCCRC)
            {
                CheckForceCompare(value);
                value &= unchecked((byte)~(FOCA | FOCB));
            }
            byte oldValue = cpu.Data[config.TCCRB];
            cpu.Data[config.TCCRB] = value;
            if (0 != ((oldValue ^ value) & ICNC))
            {
                // Turning the noise canceler on or off: the edge detector sees the input as it is now.
                CaptureInputChanged();
            }
            // The new clock takes effect at the next clock event, at the end of the writing instruction.
            updateDivider = true;
            cpu.ClearClockEvent(countEvent);
            AddClockEvent(countEvent, 0);
            UpdateWgmConfig();
            return true;
        };
        if (0 != config.TCCRC)
        {
            cpu.WriteHooks[config.TCCRC] = (value, _, _, _) =>
            {
                CheckForceCompare(value);
                return false;
            };
        }
        // TIMSK and TIFR shared with another timer (the ATtiny2313A/4313's): its hooks run first.
        var sharedFlagHook = config.SharedInterruptRegisters ? cpu.WriteHooks[config.TIFR] : null;
        var sharedMaskHook = config.SharedInterruptRegisters ? cpu.WriteHooks[config.TIMSK] : null;
        cpu.WriteHooks[config.TIFR] = (value, oldValue, address, mask) =>
        {
            sharedFlagHook?.Invoke(value, oldValue, address, mask);
            // Writing 1 to a flag clears it; writing 0 leaves it.
            cpu.Data[config.TIFR] = (byte)(oldValue & ~value);
            flagClearCycle = cpu.Cycles + 1; // the instruction's cycle: Cycles advances after the write
            flagClearMask = value;
            cpu.ClearInterruptByFlag(ovf, value);
            cpu.ClearInterruptByFlag(ocfA, value);
            cpu.ClearInterruptByFlag(ocfB, value);
            if (hasOcrC)
            {
                cpu.ClearInterruptByFlag(ocfC, value);
            }
            if (null != icf)
            {
                cpu.ClearInterruptByFlag(icf, value);
            }
            return true;
        };
        if (0 != config.ASSR)
        {
            AttachAsynchronousRegisters();
            cpu.SleepChanged += SleepChanged;
        }
        cpu.WriteHooks[config.TIMSK] = (value, oldValue, address, mask) =>
        {
            sharedMaskHook?.Invoke(value, oldValue, address, mask);
            cpu.UpdateInterruptEnable(ovf, value);
            cpu.UpdateInterruptEnable(ocfA, value);
            cpu.UpdateInterruptEnable(ocfB, value);
            if (hasOcrC)
            {
                cpu.UpdateInterruptEnable(ocfC, value);
            }
            if (null != icf)
            {
                cpu.UpdateInterruptEnable(icf, value);
            }
            return false;
        };
    }

    /// <summary>
    /// ASSR, and the update of TCNT2, OCR2A, OCR2B, TCCR2A, and TCCR2B through temporary registers while the timer
    /// counts asynchronously: a write takes effect after two rising edges of TOSC1, with its busy flag set until then.
    /// The datasheet does not say what a register reads during an update; the simulator reads its previous value.
    /// </summary>
    private void AttachAsynchronousRegisters()
    {
        int assr = config.ASSR;
        cpu.SetRegisterDomain(config.Domain, assr);
        cpu.WriteHooks[assr] = (value, oldValue, _, _) =>
        {
            // The update busy flags are read only.
            byte stored = (byte)((value & (EXCLK | AS2)) | (oldValue & ~(EXCLK | AS2)));
            cpu.Data[assr] = stored;
            bool newAsynchronous = 0 != (stored & AS2);
            if (newAsynchronous != asynchronous)
            {
                Count(false); // up to now with the old clock
                RebaseAsynchronousClock();
                asynchronous = newAsynchronous;
                prescaler.CountsTosc1 = newAsynchronous;
                prescaler.Restart(); // the datasheet warns the prescaler's state is undefined after the switch
                Reschedule();
                UpdateOscillatorPins();
                AsynchronousChanged?.Invoke();
            }
            return true;
        };
        (int Address, byte BusyFlag)[] registers =
        [
            (config.TCNT, TCN2UB), (config.OCRA, OCR2AUB), (config.OCRB, OCR2BUB), (config.TCCRA, TCR2AUB),
            (config.TCCRB, TCR2BUB),
        ];
        foreach (var (address, busyFlag) in registers)
        {
            var update = cpu.WriteHooks[address];
            cpu.WriteHooks[address] = (value, oldValue, written, mask) =>
            {
                if (!asynchronous)
                {
                    return update?.Invoke(value, oldValue, written, mask) ?? false;
                }
                cpu.Data[assr] |= busyFlag;
                if (0 >= asynchronousClockHz)
                {
                    return true; // no clock on TOSC1: the write is never latched
                }
                int generation = asyncWriteGeneration;
                AddClockEvent(() =>
                {
                    if (generation != asyncWriteGeneration)
                    {
                        return;
                    }
                    byte previous = cpu.Data[address];
                    if (!(update?.Invoke(value, previous, written, mask) ?? false))
                    {
                        cpu.Data[address] = value;
                    }
                    cpu.Data[assr] &= unchecked((byte)~busyFlag);
                }, Math.Max(1, CyclesUntil(Now + 2)));
                return true;
            };
        }
    }

    /// <summary>True when TOSC1 and TOSC2 are XTAL1 and XTAL2 of the system clock's crystal or external clock: they
    /// stay off their ports whatever AS2 is.</summary>
    public bool OscillatorPinsHeld { get; set; }

    /// <summary>With AS2 set, TOSC1 and TOSC2 are the oscillator's input and output, disconnected from their ports.</summary>
    private void UpdateOscillatorPins()
    {
        if (OscillatorPinsHeld)
        {
            return;
        }
        var mode = asynchronous ? PortFunctionOverride.Disconnected : PortFunctionOverride.None;
        if (cpu.GpioByPort.TryGetValue(config.Tosc1Port, out var tosc1Port))
        {
            tosc1Port.SetPortFunctionOverride(config.Tosc1Pin, mode);
        }
        if (cpu.GpioByPort.TryGetValue(config.Tosc2Port, out var tosc2Port))
        {
            tosc2Port.SetPortFunctionOverride(config.Tosc2Pin, mode);
        }
    }

    // TCNT2 after a wake-up from a sleep while counting asynchronously: it reads its value from before the sleep until
    // the next rising edge of TOSC1.
    private int countBeforeSleep;
    private long countStaleUntil = long.MinValue;

    private void SleepChanged(bool sleeping)
    {
        if (!asynchronous)
        {
            return;
        }
        if (sleeping)
        {
            if (!cpu.IsFrozen(config.Domain))
            {
                Count(false);
            }
            countBeforeSleep = tcnt;
        }
        else if (0 < asynchronousClockHz)
        {
            countStaleUntil = cpu.Cycles + CyclesUntil(Now + 1);
        }
    }

    /// <summary>
    /// Stops the timer and clears its counter and compare registers, and takes the waveform mode and compare output
    /// settings from TCCRnA and TCCRnB (zero after a reset), releasing any output compare pins.
    /// </summary>
    public void Reset()
    {
        divider = 0;
        lastCycle = 0;
        ++asyncWriteGeneration;
        countStaleUntil = long.MinValue;
        if (asynchronous)
        {
            asynchronous = false;
            prescaler.CountsTosc1 = false;
            UpdateOscillatorPins();
            AsynchronousChanged?.Invoke();
        }
        if (0 != config.ASSR)
        {
            cpu.Data[config.ASSR] = 0;
        }
        ocrA = 0;
        nextOcrA = 0;
        ocrB = 0;
        nextOcrB = 0;
        ocrC = 0;
        nextOcrC = 0;
        icr = 0;
        tcnt = 0;
        tcntNext = 0;
        tcntUpdated = false;
        compareBlocked = false;
        countingUp = true; // at BOTTOM the counter counts up (avr8js starts it counting down from 0)
        updateDivider = true;
        highByteTemp = 0;
        captureFromComparator = false;
        ++captureInputGeneration;
        captureInputLevel = RawCaptureInput;
        if (null != icf)
        {
            cpu.ClearInterrupt(icf);
        }
        UpdateWgmConfig();
    }

    /// <summary>
    /// Selects the input capture trigger: the analog comparator output (ACSR.ACIC set) or the ICPn pin. Changing the
    /// source can trigger a capture (datasheet section "Input Capture Trigger Source").
    /// </summary>
    public void SetCaptureSource(bool analogComparator)
    {
        if (analogComparator != captureFromComparator)
        {
            captureFromComparator = analogComparator;
            CaptureInputChanged();
        }
    }

    /// <summary>Called by the analog comparator when its output (ACO) changes.</summary>
    public void ComparatorOutputChanged(bool high)
    {
        comparatorOutput = high;
        if (captureFromComparator)
        {
            CaptureInputChanged();
        }
    }

    /// <summary>The capture input: the comparator output, or the ICPn pin as the synchronizer passes it on.</summary>
    private bool RawCaptureInput => captureFromComparator ? comparatorOutput : captureSync.Level;

    /// <summary>
    /// The capture input changed. With ICNCn set, the edge detector sees the new level only after it has stayed the
    /// same for 4 system clock cycles; otherwise at once.
    /// </summary>
    private void CaptureInputChanged()
    {
        if (null == icf || cpu.IsFrozen(config.Domain))
        {
            return;
        }
        bool level = RawCaptureInput;
        int generation = ++captureInputGeneration;
        if (0 != (cpu.Data[config.TCCRB] & ICNC))
        {
            AddClockEvent(() =>
            {
                if (generation == captureInputGeneration)
                {
                    CaptureEdge(level);
                }
            }, NoiseCancelerCycles);
        }
        else
        {
            CaptureEdge(level);
        }
    }

    /// <summary>
    /// The edge detector: an edge of the selected direction copies TCNTn to ICRn and sets ICFn, except in the modes
    /// that use ICRn as TOP, which disable input capture.
    /// </summary>
    private void CaptureEdge(bool level)
    {
        if (level == captureInputLevel)
        {
            return;
        }
        captureInputLevel = level;
        if (TopIcr == topValue || level != (0 != (cpu.Data[config.TCCRB] & ICES)))
        {
            return;
        }
        Count(false);
        icr = tcnt;
        SetFlag(icf!);
    }

    public byte TCCRA => cpu.Data[config.TCCRA];

    public byte TCCRB => cpu.Data[config.TCCRB];

    public byte TIMSK => cpu.Data[config.TIMSK];

    /// <summary>Clock select bits (CSn2:0).</summary>
    public int CS => TCCRB & 0x7;

    /// <summary>Waveform generation mode bits (WGMn3:0, or WGMn2:0 for an 8-bit timer).</summary>
    public int WGM => ((TCCRB & (16 == config.Bits ? 0x18 : 0x8)) >> 1) | (TCCRA & 0x3);

    /// <summary>The counter's TOP value in the current mode.</summary>
    public int TOP => topValue switch
    {
        TopOcrA => ocrA,
        TopIcr => icr,
        _ => topValue,
    };

    /// <summary>The bits of OCRnx that the current mode uses.</summary>
    private int OcrMask => topValue switch
    {
        TopOcrA or TopIcr => 0xFFFF,
        _ => topValue,
    };

    /// <summary>The counter value without bringing it up to date, for the tests.</summary>
    public int DebugTcnt => tcnt;

    private void UpdateWgmConfig()
    {
        var wgmModes = 16 == config.Bits ? WgmModes16Bit : WgmModes8Bit;
        byte tccra = cpu.Data[config.TCCRA];
        var (mode, top, ocrUpdate, tovUpdate, flags) = wgmModes[WGM];
        timerMode = mode;
        topValue = top;
        ocrUpdateMode = ocrUpdate;
        tovUpdateMode = tovUpdate;

        bool pwmMode = TimerMode.FastPwm == mode || TimerMode.PwmPhaseCorrect == mode
            || TimerMode.PwmPhaseFrequencyCorrect == mode;

        int prevCompA = compA;
        compA = (tccra >> 6) & 0x3;
        if (1 == compA && pwmMode && 0 == (flags & OcToggle))
        {
            compA = 0;
        }
        if ((0 != prevCompA) != (0 != compA))
        {
            UpdateCompA(0 != compA ? PinOverrideMode.Enable : PinOverrideMode.None);
        }

        int prevCompB = compB;
        compB = (tccra >> 4) & 0x3;
        if (1 == compB && pwmMode)
        {
            compB = 0; // Reserved, according to the datasheet
        }
        if ((0 != prevCompB) != (0 != compB))
        {
            UpdateCompB(0 != compB ? PinOverrideMode.Enable : PinOverrideMode.None);
        }

        if (hasOcrC)
        {
            int prevCompC = compC;
            compC = (tccra >> 2) & 0x3;
            if (1 == compC && pwmMode)
            {
                compC = 0; // Reserved, according to the datasheet
            }
            if ((0 != prevCompC) != (0 != compC))
            {
                UpdateCompC(0 != compC ? PinOverrideMode.Enable : PinOverrideMode.None);
            }
        }
    }

    /// <summary>
    /// Brings the counter up to date with the CPU's cycle count (or counts one external clock edge), sets the
    /// interrupt flags and output pins that the counting reaches, and schedules the next count.
    /// </summary>
    private void Count(bool reschedule = true, bool external = false)
    {
        int currentDivider = divider;
        // Held in reset (TSM), the prescaler does not tick: a prescaled clock does not count.
        bool held = 0 < currentDivider && prescaler.Held;
        long delta = Now - lastCycle;
        if (held)
        {
            lastCycle = Now;
        }
        else if ((0 != currentDivider && delta >= currentDivider) || external)
        {
            long counterDelta = external ? 1 : delta / currentDivider;
            lastCycle += counterDelta * currentDivider;
            // A CPU write overrides (has priority over) all counter clear or count operations.
            if (!tcntUpdated)
            {
                Advance(counterDelta);
            }
        }
        if (tcntUpdated)
        {
            tcnt = tcntNext;
            tcntUpdated = false;
            compareBlocked = true; // a TCNT write blocks the compare matches of the next timer clock
            if ((0 == tcnt && OcrUpdateMode.Bottom == ocrUpdateMode)
                || (tcnt == TOP && OcrUpdateMode.Top == ocrUpdateMode))
            {
                ocrA = nextOcrA;
                ocrB = nextOcrB;
                ocrC = nextOcrC;
            }
        }
        if (updateDivider)
        {
            int cs = CS;
            int externalClockPin = config.ExternalClockPin;
            int newDivider = config.Dividers[cs];
            if (asynchronous && 0 >= AsynchronousClockHz)
            {
                newDivider = 0; // nothing on TOSC1: no clock
            }
            // The prescaler runs freely: a prescaled clock counts at its next tick, 1 to N cycles from now.
            bool newHeld = 0 < newDivider && prescaler.Held;
            lastCycle = 0 == newDivider ? 0 : newHeld ? Now : prescaler.LastTick(Now, newDivider);
            updateDivider = false;
            divider = newDivider;
            if (0 != config.ExternalClockPort && null == externalClockPort)
            {
                cpu.GpioByPort.TryGetValue(config.ExternalClockPort, out externalClockPort);
            }
            if (null != externalClockPort && externalClockCallback != externalClockPort.ExternalClockListeners[externalClockPin])
            {
                externalClockPort.ExternalClockListeners[externalClockPin] = externalClockCallback;
                externalClockSync.Reset();
            }
            if (0 != newDivider && !newHeld)
            {
                AddClockEvent(countEvent, CyclesUntil(lastCycle + newDivider));
            }
            return;
        }
        if (reschedule && 0 != currentDivider && !held)
        {
            AddClockEvent(countEvent, CyclesUntil(lastCycle + currentDivider));
        }
    }

    /// <summary>
    /// Counts <paramref name="steps"/> timer clocks. After the counter has gone through every value it can take, the
    /// whole periods that remain change nothing that a step would not already have done, so they are skipped.
    /// </summary>
    private void Advance(long steps)
    {
        long settleSteps = 2L * (max + 1);
        for (long stepped = 0; 0 < steps; --steps)
        {
            if (TimerMode.PwmPhaseCorrect == timerMode || TimerMode.PwmPhaseFrequencyCorrect == timerMode)
            {
                PhaseCorrectStep();
            }
            else
            {
                SingleSlopeStep();
            }
            if (settleSteps == ++stepped && 1 < steps)
            {
                long period = Period;
                steps = 1 + (steps - 1) % period;
            }
        }
    }

    /// <summary>The timer clocks of one counter period in the current mode.</summary>
    private long Period
    {
        get
        {
            int top = TOP;
            bool phase = TimerMode.PwmPhaseCorrect == timerMode || TimerMode.PwmPhaseFrequencyCorrect == timerMode;
            return phase ? Math.Max(1, 2L * top) : top + 1L;
        }
    }

    /// <summary>
    /// The compare matches of a timer clock: a match (TCNT equal to OCRnx before the clock) sets OCFnx and acts on
    /// OCnx at this clock, the timer clock after the match, unless a TCNT write blocks it.
    /// </summary>
    private void CompareMatches(int value, bool blocked)
    {
        if (blocked)
        {
            return;
        }
        if (value == ocrA)
        {
            SetFlag(ocfA);
            CompareMatchA?.Invoke();
            if (0 != compA)
            {
                UpdateCompPin(compA, 'A');
            }
        }
        if (value == ocrB)
        {
            SetFlag(ocfB);
            if (0 != compB)
            {
                UpdateCompPin(compB, 'B');
            }
        }
        if (hasOcrC && value == ocrC)
        {
            SetFlag(ocfC);
            if (0 != compC)
            {
                UpdateCompPin(compC, 'C');
            }
        }
    }

    /// <summary>
    /// One timer clock in the normal, CTC, and fast PWM modes: the counter counts up, and goes from TOP (or, above TOP,
    /// from MAX) to BOTTOM. In CTC mode with OCRnA as TOP, the clear at TOP is a compare match, so a TCNT write blocks
    /// it too, and the counter goes on to MAX.
    /// </summary>
    private void SingleSlopeStep()
    {
        int top = TOP;
        int value = tcnt;
        bool blocked = compareBlocked;
        compareBlocked = false;
        bool clearsAtTop = value == top && !(blocked && TimerMode.Ctc == timerMode && TopOcrA == topValue);
        int next = clearsAtTop ? 0 : (value + 1) & max;
        bool wrapped = 0 == next;
        tcnt = next;
        CompareMatches(value, blocked);
        if (!wrapped)
        {
            return;
        }
        if (TimerMode.FastPwm == timerMode)
        {
            // Fast PWM sets (or, inverting, clears) OCnx at BOTTOM, after the compare match of TOP.
            if (0 != compA)
            {
                UpdateCompPin(compA, 'A', true);
            }
            if (0 != compB)
            {
                UpdateCompPin(compB, 'B', true);
            }
            if (0 != compC)
            {
                UpdateCompPin(compC, 'C', true);
            }
        }
        if (OcrUpdateMode.Bottom == ocrUpdateMode)
        {
            ocrA = nextOcrA;
            ocrB = nextOcrB;
            ocrC = nextOcrC;
        }
        if (TovUpdateMode.Top == tovUpdateMode || max == value)
        {
            SetFlag(ovf);
        }
    }

    /// <summary>
    /// One timer clock in the phase correct modes: the counter counts up to TOP and down to BOTTOM. A compare match
    /// clears OCnx (non-inverting) on a clock that counts up and sets it on one that counts down, so OCRnx at TOP
    /// keeps the output high and at BOTTOM keeps it low.
    /// </summary>
    private void PhaseCorrectStep()
    {
        int top = TOP;
        int value = tcnt;
        bool blocked = compareBlocked;
        compareBlocked = false;
        if (0 == top && 0 == value)
        {
            if (OcrUpdateMode.Top == ocrUpdateMode)
            {
                ocrA = nextOcrA;
                ocrB = nextOcrB;
                ocrC = nextOcrC;
            }
            return;
        }
        if (countingUp && value == top)
        {
            countingUp = false;
        }
        else if (!countingUp && 0 == value)
        {
            countingUp = true;
        }
        CompareMatches(value, blocked); // the direction of this clock decides the output
        // Above TOP (after TOP was lowered, or a TCNT write), the counter counts up to MAX and wraps to BOTTOM.
        int next = countingUp ? (value + 1) & max : value - 1;
        tcnt = next;
        if (countingUp && next == top)
        {
            countingUp = false;
            if (OcrUpdateMode.Top == ocrUpdateMode)
            {
                ocrA = nextOcrA;
                ocrB = nextOcrB;
                ocrC = nextOcrC;
            }
        }
        else if (!countingUp && 0 == next)
        {
            countingUp = true;
            SetFlag(ovf);
            if (OcrUpdateMode.Bottom == ocrUpdateMode)
            {
                ocrA = nextOcrA;
                ocrB = nextOcrB;
                ocrC = nextOcrC;
            }
        }
    }

    private void CheckForceCompare(int value)
    {
        if (TimerMode.FastPwm == timerMode || TimerMode.PwmPhaseCorrect == timerMode
            || TimerMode.PwmPhaseFrequencyCorrect == timerMode)
        {
            // The FOCnA/FOCnB/FOCnC bits are only active when the WGMn3:0 bits specify a non-PWM mode.
            return;
        }
        if (0 != (value & FOCA))
        {
            UpdateCompPin(compA, 'A');
        }
        if (0 != (value & FOCB))
        {
            UpdateCompPin(compB, 'B');
        }
        if (0 != config.CompPortC && 0 != (value & FOCC))
        {
            UpdateCompPin(compC, 'C');
        }
    }

    private void UpdateCompPin(int compValue, char pinName, bool bottom = false)
    {
        var newValue = PinOverrideMode.None;
        bool invertingMode = 3 == compValue;
        bool isSet = countingUp == invertingMode;
        switch (timerMode)
        {
            case TimerMode.Normal:
            case TimerMode.Ctc:
                newValue = CompToOverride(compValue);
                break;

            case TimerMode.FastPwm:
                if (1 == compValue)
                {
                    newValue = bottom ? PinOverrideMode.None : PinOverrideMode.Toggle;
                }
                else
                {
                    newValue = invertingMode != bottom ? PinOverrideMode.Set : PinOverrideMode.Clear;
                }
                break;

            case TimerMode.PwmPhaseCorrect:
            case TimerMode.PwmPhaseFrequencyCorrect:
                if (1 == compValue)
                {
                    newValue = PinOverrideMode.Toggle;
                }
                else
                {
                    newValue = isSet ? PinOverrideMode.Set : PinOverrideMode.Clear;
                }
                break;
        }

        if (PinOverrideMode.None != newValue)
        {
            switch (pinName)
            {
                case 'A':
                    UpdateCompA(newValue);
                    break;
                case 'B':
                    UpdateCompB(newValue);
                    break;
                default:
                    UpdateCompC(newValue);
                    break;
            }
        }
    }

    private void UpdateCompA(PinOverrideMode value) => OverridePin(config.CompPortA, config.CompPinA, value);

    private void UpdateCompB(PinOverrideMode value) => OverridePin(config.CompPortB, config.CompPinB, value);

    private void UpdateCompC(PinOverrideMode value) => OverridePin(config.CompPortC, config.CompPinC, value);

    private void OverridePin(int portAddress, int pin, PinOverrideMode value)
    {
        if (cpu.GpioByPort.TryGetValue(portAddress, out var port))
        {
            port.TimerOverridePin(pin, value, this);
        }
    }
}
