// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATtiny25/45/85 datasheet (Atmel document 2586Q), sections "8-bit Timer/Counter1" (TCCR1, GTCCR, TCNT1,
// OCR1A, OCR1B, OCR1C, TIMSK, TIFR, PLLCSR) and "System Clock and Clock Options" (the PLL).

using UBoardSim.Core.Cpu;

namespace UBoardSim.Core.Peripherals;

/// <summary>The register addresses, interrupt vectors, and pins of the ATtiny25/45/85's Timer/Counter1.</summary>
public sealed record AvrTinyTimer1Config
{
    public required int TCCR1 { get; init; }
    public required int TCNT1 { get; init; }
    public required int OCR1A { get; init; }
    public required int OCR1B { get; init; }
    public required int OCR1C { get; init; }
    public required int GTCCR { get; init; }
    public required int PLLCSR { get; init; }

    // The dead time generator: its prescaler, and the dead times of OC1A, /OC1A, OC1B, and /OC1B.
    public required int DTPS1 { get; init; }
    public required int DT1A { get; init; }
    public required int DT1B { get; init; }

    /// <summary>TIMSK and TIFR, which Timer/Counter0 shares.</summary>
    public required int TIMSK { get; init; }
    public required int TIFR { get; init; }

    // Interrupt vectors (word addresses)
    public required byte CompAInterrupt { get; init; }
    public required byte CompBInterrupt { get; init; }
    public required byte OvfInterrupt { get; init; }

    /// <summary>The PORTx address of the port with the output compare pins.</summary>
    public required int CompPort { get; init; }

    // The pins of OC1A, its complement /OC1A, OC1B, and /OC1B.
    public required int CompPinA { get; init; }
    public required int InvertedCompPinA { get; init; }
    public required int CompPinB { get; init; }
    public required int InvertedCompPinB { get; init; }
}

/// <summary>The ATtiny25/45/85's Timer/Counter1.</summary>
public static class AvrTinyTimer1Configs
{
    /// <summary>OC1A is PB1 and /OC1A PB0; OC1B is PB4 and /OC1B PB3.</summary>
    public static readonly AvrTinyTimer1Config Attiny85 = new()
    {
        TCCR1 = 0x50,
        TCNT1 = 0x4F,
        OCR1A = 0x4E,
        OCR1B = 0x4B,
        OCR1C = 0x4D,
        GTCCR = 0x4C,
        PLLCSR = 0x47,
        DTPS1 = 0x43,
        DT1A = 0x45,
        DT1B = 0x44,
        TIMSK = 0x59,
        TIFR = 0x58,
        CompAInterrupt = 3,
        CompBInterrupt = 9,
        OvfInterrupt = 4,
        CompPort = 0x38,
        CompPinA = 1,
        InvertedCompPinA = 0,
        CompPinB = 4,
        InvertedCompPinB = 3,
    };
}

/// <summary>
/// The ATtiny25/45/85's 8-bit Timer/Counter1, which counts up from the CPU clock (synchronous mode) or from the PLL's
/// 64 MHz peripheral clock PCK (asynchronous mode, PLLCSR PCKE), through a prescaler of 1 to 16384 (CS13:0).
/// <list type="bullet">
/// <item>The counter clears after it reaches OCR1C with CTC1 set, or in PWM mode (PWM1A or PWM1B); otherwise it counts
/// to 0xFF. TOV1 is set as the counter passes 0xFF to 0 outside PWM mode, and as it reaches OCR1C in PWM mode. OCF1A
/// and OCF1B are set at the timer clock after it reaches OCR1A and OCR1B.</item>
/// <item>Outside PWM mode, COM1x1:0 toggles, clears, or sets OC1x on a compare match, and FOC1x forces that change
/// without a flag. In PWM mode, OC1x is set as the counter clears and cleared on a compare match: low with OCR1x 0, and
/// high with OCR1x at or above OCR1C. COM1x1:0 = 01 drives /OC1x as its complement too, 10 drives OC1x only, and 11
/// drives OC1x inverted.</item>
/// <item>In PWM mode, OCR1A and OCR1B written take effect as the counter reaches OCR1C; they read the written value.</item>
/// <item>PSR1 resets the prescaler. PLLE starts the PLL and PLOCK is set 100 µs later, the datasheet's time to
/// lock; PCKE can be set only with PLLE set; LSM halves PCK to 32 MHz.</item>
/// <item>In PWM mode the dead time generator (DTPS1, DT1A, DT1B) delays the rising edge of each output pin.</item>
/// <item>In synchronous mode, as an ATtiny85 measured (tools/measurements/t85_audit): a TCNT1 write reaches the
/// counter four CPU cycles later, a TCCR1 write that starts the timer gives its first count five cycles later, and
/// OCF1A and OCF1B (with the compare outputs outside PWM mode) are set at the timer clock after the counter reaches
/// OCR1A or OCR1B. A TCNT1 write takes two cycles in asynchronous mode (the datasheet's most), which is not measured.
/// </item>
/// </list> GTCCR TSM and PSR0 belong to
/// Timer/Counter0's prescaler (<see cref="AvrPrescalerReset"/>).
/// </summary>
public sealed class AvrTinyTimer1
{
    // TCCR1 bits
    private const byte CTC1 = 0x80, PWM1A = 0x40, COM1A_MASK = 0x30, CS_MASK = 0x0F;
    private const int COM1A_SHIFT = 4;

    // GTCCR bits
    private const byte PWM1B = 0x40, COM1B_MASK = 0x30, FOC1B = 0x08, FOC1A = 0x04, PSR1 = 0x02;
    private const int COM1B_SHIFT = 4;

    // TIMSK and TIFR bits
    private const byte OCF1A = 0x40, OCF1B = 0x20, TOV1 = 0x04;

    // PLLCSR bits
    private const byte LSM = 0x80, PCKE = 0x04, PLLE = 0x02, PLOCK = 0x01;

    /// <summary>The PLL's output frequency, 8 times the 8 MHz RC oscillator.</summary>
    public const double PllHz = 64e6;

    /// <summary>The PLL's output frequency in the ATtiny15 compatibility mode, 4 times the RC oscillator at 6.4 MHz.</summary>
    public const double Attiny15PllHz = 25.6e6;

    /// <summary>What the fuses make of the PLL.</summary>
    public enum PllUse
    {
        /// <summary>The PLL clocks only Timer/Counter1, when PLLE starts it.</summary>
        Peripheral,

        /// <summary>The PLL is the system clock (CKSEL3:0 = 0001): PLLE always reads 1, the PLL is locked when the
        /// chip leaves reset, and LSM cannot be set.</summary>
        SystemClock,

        /// <summary>The ATtiny15 compatibility mode (CKSEL3:0 = 0011): the PLL is always on, at 25.6 MHz, and PLLE and
        /// PCKE always read 1.</summary>
        Attiny15Compatibility,
    }

    /// <summary>What the fuses make of the PLL.</summary>
    public PllUse PllMode { get; set; }

    /// <summary>The PLL's output frequency: <see cref="Attiny15PllHz"/> in the ATtiny15 compatibility mode, otherwise
    /// <see cref="PllHz"/>.</summary>
    public double PeripheralClockHz => PllUse.Attiny15Compatibility == PllMode ? Attiny15PllHz : PllHz;

    /// <summary>The time the PLL takes to lock (PLOCK set).</summary>
    public const double PllLockSeconds = 100e-6;

    /// <summary>The prescaler's period in source clock cycles: CS13:0 = 15 divides by 16384.</summary>
    private const double PrescalerPeriod = 16384;

    private readonly AvrCpu cpu;
    private readonly AvrTinyTimer1Config config;
    private readonly Func<double> cpuHz;
    private readonly AvrIoPort? port;
    private readonly AvrInterruptConfig ocfA, ocfB, ovf;
    private readonly Action eventCallback;
    private readonly Action pllLocked;

    private int tcnt;
    private int ocrA, ocrB;
    private long lastCycle;

    /// <summary>The counter reached OCR1A (or OCR1B) at its last count: the flag and the output change at the next
    /// timer clock.</summary>
    private bool matchPendingA, matchPendingB;

    /// <summary>In synchronous mode, the CPU cycles a TCNT1 write takes to reach the counter, and the cycles after the
    /// TCCR1 write that starts a stopped timer before it counts (its first count comes a cycle later), as an ATtiny85
    /// measured (tools/measurements/t85_audit).</summary>
    private const int SynchronousDelay = 4;

    /// <summary>The prescaler's count of source clock cycles, modulo its period.</summary>
    private double prescaler;

    // The output levels that the compare output units drive, and the pins they override.
    private bool outputA, outputB;
    private byte overriddenPins;
    private bool pllRunning;

    /// <param name="cpuHz">The CPU clock frequency now, for the PLL's clock in asynchronous mode.</param>
    public AvrTinyTimer1(AvrCpu cpu, AvrTinyTimer1Config config, Func<double> cpuHz)
    {
        this.cpu = cpu;
        this.config = config;
        this.cpuHz = cpuHz;
        port = cpu.GpioByPort.GetValueOrDefault(config.CompPort);
        eventCallback = OnEvent;
        pllLocked = () => cpu.Data[config.PLLCSR] |= PLOCK;
        ocfA = Interrupt(config.CompAInterrupt, OCF1A);
        ocfB = Interrupt(config.CompBInterrupt, OCF1B);
        ovf = Interrupt(config.OvfInterrupt, TOV1);

        cpu.SetRegisterDomain(ClockDomain.Timer1, config.TCCR1, config.TCNT1, config.OCR1A, config.OCR1B,
            config.OCR1C, config.GTCCR, config.DTPS1, config.DT1A, config.DT1B);
        cpu.WriteHooks[config.DTPS1] = (value, _, _, _) =>
        {
            cpu.Data[config.DTPS1] = (byte)(value & 0x03); // bits 7:2 are reserved
            return true;
        };
        cpu.ReadHooks[config.TCNT1] = _ =>
        {
            Advance();
            return (byte)tcnt;
        };
        cpu.WriteHooks[config.TCNT1] = (value, _, _, _) =>
        {
            // The write passes through the synchronization registers: a CPU cycle, or two with PCK.
            int generation = ++tcntWriteGeneration;
            cpu.AddClockEvent(() =>
            {
                if (generation != tcntWriteGeneration)
                {
                    return;
                }
                Advance();
                tcnt = value;
                UpdateOutputs();
                Schedule();
            }, Asynchronous ? 2 : SynchronousDelay, ClockDomain.Timer1);
            return false;
        };
        cpu.WriteHooks[config.TCCR1] = (value, _, _, _) =>
        {
            Advance();
            bool starting = 0 == Divider && 0 != (value & CS_MASK);
            cpu.Data[config.TCCR1] = value;
            if (starting && !Asynchronous)
            {
                lastCycle = cpu.Cycles + SynchronousDelay; // the start passes through the synchronization registers
            }
            if (!PwmA)
            {
                ocrA = cpu.Data[config.OCR1A];
            }
            UpdateOutputs();
            Schedule();
            return true;
        };
        cpu.WriteHooks[config.GTCCR] = (value, _, _, _) =>
        {
            Advance();
            // FOC1x and PSR1 read as zero. TSM and PSR0 are stored by Timer/Counter0's prescaler reset logic.
            cpu.Data[config.GTCCR] = (byte)(value & (PWM1B | COM1B_MASK));
            if (0 != (value & PSR1))
            {
                prescaler = 0;
            }
            if (!PwmB)
            {
                ocrB = cpu.Data[config.OCR1B];
            }
            if (0 != (value & FOC1A) && !PwmA)
            {
                CompareMatchOutput('A');
            }
            if (0 != (value & FOC1B) && !PwmB)
            {
                CompareMatchOutput('B');
            }
            UpdateOutputs();
            Schedule();
            return true;
        };
        cpu.WriteHooks[config.OCR1A] = (value, _, _, _) =>
        {
            Advance();
            cpu.Data[config.OCR1A] = value;
            if (!PwmA)
            {
                ocrA = value;
            }
            UpdateOutputs();
            Schedule();
            return true;
        };
        cpu.WriteHooks[config.OCR1B] = (value, _, _, _) =>
        {
            Advance();
            cpu.Data[config.OCR1B] = value;
            if (!PwmB)
            {
                ocrB = value;
            }
            UpdateOutputs();
            Schedule();
            return true;
        };
        cpu.WriteHooks[config.OCR1C] = (value, _, _, _) =>
        {
            Advance();
            cpu.Data[config.OCR1C] = value;
            UpdateOutputs();
            Schedule();
            return true;
        };
        cpu.WriteHooks[config.PLLCSR] = (value, oldValue, _, _) =>
        {
            Advance();
            value = PllMode switch
            {
                PllUse.SystemClock => (byte)((value | PLLE) & ~LSM),
                PllUse.Attiny15Compatibility => (byte)(value | PLLE | PCKE),
                _ => value,
            };
            bool pllEnabled = 0 != (value & PLLE);
            byte stored = (byte)(value & (LSM | PLLE));
            if (pllEnabled && 0 != (value & PCKE))
            {
                stored |= PCKE;
            }
            if (pllEnabled && pllRunning)
            {
                stored |= (byte)(oldValue & PLOCK);
            }
            else if (pllEnabled)
            {
                cpu.AddClockEvent(pllLocked, Math.Max(1, (long)Math.Round(PllLockSeconds * cpuHz())));
            }
            else
            {
                cpu.ClearClockEvent(pllLocked);
            }
            pllRunning = pllEnabled;
            cpu.Data[config.PLLCSR] = stored;
            Schedule();
            return true;
        };

        // TIMSK and TIFR hold Timer/Counter0's bits too: its hooks run first.
        var sharedMaskHook = cpu.WriteHooks[config.TIMSK];
        cpu.WriteHooks[config.TIMSK] = (value, oldValue, address, mask) =>
        {
            bool stored = sharedMaskHook?.Invoke(value, oldValue, address, mask) ?? false;
            cpu.UpdateInterruptEnable(ocfA, value);
            cpu.UpdateInterruptEnable(ocfB, value);
            cpu.UpdateInterruptEnable(ovf, value);
            return stored;
        };
        var sharedFlagHook = cpu.WriteHooks[config.TIFR];
        cpu.WriteHooks[config.TIFR] = (value, oldValue, address, mask) =>
        {
            if (!(sharedFlagHook?.Invoke(value, oldValue, address, mask) ?? false))
            {
                cpu.Data[config.TIFR] = (byte)(oldValue & ~value);
            }
            cpu.ClearInterruptByFlag(ocfA, value);
            cpu.ClearInterruptByFlag(ocfB, value);
            cpu.ClearInterruptByFlag(ovf, value);
            return true;
        };

        cpu.DomainResumed += (domain, stoppedCycles) =>
        {
            if (ClockDomain.Timer1 == domain)
            {
                lastCycle += stoppedCycles; // the counter did not count while its clock was stopped
            }
        };
    }

    private AvrInterruptConfig Interrupt(byte vector, byte bit) => new()
    {
        Address = vector, FlagRegister = (ushort)config.TIFR, FlagMask = bit,
        EnableRegister = (ushort)config.TIMSK, EnableMask = bit,
    };

    /// <summary>Clears the registers and stops the timer and the PLL after a reset, releasing the output pins.</summary>
    public void Reset()
    {
        foreach (int address in new[] { config.TCCR1, config.TCNT1, config.OCR1A, config.OCR1B, config.OCR1C,
                     config.GTCCR, config.PLLCSR, config.DTPS1, config.DT1A, config.DT1B })
        {
            cpu.Data[address] = 0;
        }
        tcnt = 0;
        ocrA = 0;
        ocrB = 0;
        matchPendingA = false;
        matchPendingB = false;
        prescaler = 0;
        lastCycle = cpu.Cycles;
        pllRunning = false;
        risingPending = 0;
        ++tcntWriteGeneration;
        for (int pin = 0; pin < deadTimeGeneration.Length; ++pin)
        {
            ++deadTimeGeneration[pin];
        }
        cpu.ClearClockEvent(pllLocked);
        cpu.ClearClockEvent(eventCallback);
        switch (PllMode)
        {
            case PllUse.SystemClock:
                // The CPU runs from the PLL, so it is locked when the chip leaves reset.
                cpu.Data[config.PLLCSR] = PLLE | PLOCK;
                pllRunning = true;
                break;
            case PllUse.Attiny15Compatibility:
                cpu.Data[config.PLLCSR] = PLLE | PCKE;
                pllRunning = true;
                cpu.AddClockEvent(pllLocked, Math.Max(1, (long)Math.Round(PllLockSeconds * cpuHz())));
                break;
        }
        UpdateOutputs();
    }

    /// <summary>Call before the CPU clock frequency changes (CLKPR), while it is still the old one.</summary>
    public void CpuFrequencyChanging()
    {
        Advance();
        // The new frequency changes how many PCK cycles a CPU cycle is: schedule again once it applies.
        cpu.AddClockEvent(Schedule, 1);
    }

    private byte Tccr1 => cpu.Data[config.TCCR1];
    private byte Gtccr => cpu.Data[config.GTCCR];
    private bool PwmA => 0 != (Tccr1 & PWM1A);
    private bool PwmB => 0 != (Gtccr & PWM1B);
    private int ComA => (Tccr1 & COM1A_MASK) >> COM1A_SHIFT;
    private int ComB => (Gtccr & COM1B_MASK) >> COM1B_SHIFT;

    /// <summary>The counter's value.</summary>
    public int Count
    {
        get
        {
            Advance();
            return tcnt;
        }
    }

    /// <summary>True while the PLL clocks the timer (PCKE set).</summary>
    public bool Asynchronous => 0 != (cpu.Data[config.PLLCSR] & PCKE);

    /// <summary>The prescaler division (CS13:0 = n divides by 2^(n-1)), or 0 when the timer is stopped.</summary>
    public int Divider
    {
        get
        {
            int clockSelect = Tccr1 & CS_MASK;
            return 0 == clockSelect ? 0 : 1 << (clockSelect - 1);
        }
    }

    /// <summary>The source clock cycles in one CPU cycle: 1, or PCK over the CPU clock in asynchronous mode.</summary>
    private double SourcePerCpuCycle => Asynchronous
        ? (0 != (cpu.Data[config.PLLCSR] & LSM) ? PeripheralClockHz / 2 : PeripheralClockHz) / cpuHz()
        : 1;

    /// <summary>The value after which the counter clears: OCR1C with CTC1 or in PWM mode, otherwise 0xFF.</summary>
    private int Top => 0 != (Tccr1 & CTC1) || PwmA || PwmB ? cpu.Data[config.OCR1C] : 0xFF;

    /// <summary>Counts the timer clock cycles up to now, handling each event on the way.</summary>
    private void Advance()
    {
        if (cpu.IsFrozen(ClockDomain.Timer1))
        {
            return; // the cycles while the clock is stopped are taken off when it resumes
        }
        long now = cpu.Cycles;
        long elapsed = now - lastCycle;
        if (0 >= elapsed)
        {
            return;
        }
        lastCycle = now;
        double source = elapsed * SourcePerCpuCycle;
        int divider = Divider;
        if (0 == divider)
        {
            prescaler = (prescaler + source) % PrescalerPeriod;
            return;
        }
        double total = prescaler + source;
        long ticks = (long)Math.Floor(total / divider + 1e-9) - (long)Math.Floor(prescaler / divider + 1e-9);
        prescaler = total % PrescalerPeriod;
        while (0 < ticks)
        {
            int step = TicksToNextEvent();
            if (step > ticks)
            {
                tcnt += (int)ticks;
                break;
            }
            ticks -= step;
            Step(step);
        }
    }

    /// <summary>The timer clock cycles until the counter next reaches a value where something happens: OCR1A, OCR1B,
    /// OCR1C (in PWM mode), or 0 after it clears or overflows.</summary>
    private int TicksToNextEvent()
    {
        if (matchPendingA || matchPendingB)
        {
            return 1;
        }
        int top = Top;
        int wrap = tcnt <= top ? top : 0xFF; // a counter above OCR1C counts on to 0xFF
        int toZero = wrap - tcnt + 1;
        int Distance(int value) => value > tcnt && value <= wrap ? value - tcnt
            : value <= top ? toZero + value
            : int.MaxValue;
        int step = toZero;
        step = Math.Min(step, Distance(ocrA));
        step = Math.Min(step, Distance(ocrB));
        if (PwmA || PwmB)
        {
            step = Math.Min(step, Distance(top));
        }
        return Math.Max(1, step);
    }

    /// <summary>Counts <paramref name="step"/> timer clock cycles, the last of which reaches an event value, and
    /// handles it.</summary>
    private void Step(int step)
    {
        int top = Top;
        bool pwm = PwmA || PwmB;
        int wrap = tcnt <= top ? top : 0xFF;
        bool matchedA = matchPendingA, matchedB = matchPendingB;
        matchPendingA = false;
        matchPendingB = false;
        if (tcnt + step > wrap)
        {
            bool overflow = 0xFF == wrap;
            tcnt = tcnt + step - wrap - 1;
            if (overflow && !pwm)
            {
                cpu.SetInterruptFlag(ovf);
            }
        }
        else
        {
            tcnt += step;
        }
        if (pwm && top == tcnt)
        {
            cpu.SetInterruptFlag(ovf);
            // The buffered compare values take effect.
            if (PwmA)
            {
                ocrA = cpu.Data[config.OCR1A];
            }
            if (PwmB)
            {
                ocrB = cpu.Data[config.OCR1B];
            }
        }
        if (matchedA)
        {
            cpu.SetInterruptFlag(ocfA);
            if (!PwmA)
            {
                CompareMatchOutput('A');
            }
        }
        if (matchedB)
        {
            cpu.SetInterruptFlag(ocfB);
            if (!PwmB)
            {
                CompareMatchOutput('B');
            }
        }
        matchPendingA = ocrA == tcnt;
        matchPendingB = ocrB == tcnt;
        UpdateOutputs();
    }

    /// <summary>Applies COM1x1:0 outside PWM mode on a compare match (or FOC1x): toggle, clear, or set OC1x.</summary>
    private void CompareMatchOutput(char unit)
    {
        int com = 'A' == unit ? ComA : ComB;
        bool level = 'A' == unit ? outputA : outputB;
        level = com switch
        {
            1 => !level,
            2 => false,
            3 => true,
            _ => level,
        };
        if ('A' == unit)
        {
            outputA = level;
        }
        else
        {
            outputB = level;
        }
    }

    /// <summary>Drives the pins that the compare output units hold, from the outputs and the counter.</summary>
    private void UpdateOutputs()
    {
        if (null == port)
        {
            return;
        }
        int top = cpu.Data[config.OCR1C];
        var (a, invertedA) = Outputs(PwmA, ComA, ref outputA, ocrA, top);
        var (b, invertedB) = Outputs(PwmB, ComB, ref outputB, ocrB, top);
        int deadTimeA = PwmA ? cpu.Data[config.DT1A] : 0, deadTimeB = PwmB ? cpu.Data[config.DT1B] : 0;
        DriveAfterDeadTime(config.CompPinA, a, deadTimeA >> 4);
        DriveAfterDeadTime(config.InvertedCompPinA, invertedA, deadTimeA & 0x0F);
        DriveAfterDeadTime(config.CompPinB, b, deadTimeB >> 4);
        DriveAfterDeadTime(config.InvertedCompPinB, invertedB, deadTimeB & 0x0F);
    }

    /// <summary>The levels that one compare output unit drives on OC1x and /OC1x, or null for a pin it leaves to the
    /// port.</summary>
    private (bool? Output, bool? Inverted) Outputs(bool pwm, int com, ref bool output, int ocr, int top)
    {
        if (0 == com)
        {
            return (null, null);
        }
        if (!pwm)
        {
            return (output, null);
        }
        bool high = ocr >= top || tcnt < ocr; // set as the counter clears, cleared on the compare match
        output = 3 == com ? !high : high;
        return 1 == com ? (high, !high) : (output, null);
    }

    private void Drive(int pin, bool? level)
    {
        byte pinMask = (byte)(1 << pin);
        if (null == level)
        {
            if (0 != (overriddenPins & pinMask))
            {
                overriddenPins &= (byte)~pinMask;
                port!.TimerOverridePin(pin, PinOverrideMode.None, this);
            }
            return;
        }
        bool wasOverridden = 0 != (overriddenPins & pinMask);
        bool wasHigh = 0 != (drivenHigh & pinMask);
        if (wasOverridden && wasHigh == level.Value)
        {
            return;
        }
        overriddenPins |= pinMask;
        drivenHigh = (byte)(level.Value ? drivenHigh | pinMask : drivenHigh & ~pinMask);
        port!.TimerOverridePin(pin, level.Value ? PinOverrideMode.Set : PinOverrideMode.Clear, this);
    }

    private byte drivenHigh;

    /// <summary>Counts TCNT1 writes, so a pending one that a reset abandoned does nothing.</summary>
    private int tcntWriteGeneration;

    // The dead time generator of each pin: a rising edge that waits, and a count of the waits so a cancelled one does
    // nothing.
    private byte risingPending;
    private readonly int[] deadTimeGeneration = new int[8];

    /// <summary>
    /// The dead time generator: a rising edge of an output reaches its pin <paramref name="deadClocks"/> dead time
    /// clocks later (the Timer/Counter1 source clock, CK or PCK, divided by 1, 2, 4, or 8 by DTPS1), and a falling edge
    /// at once; an output that falls again before then never rises. The wait ends on a whole CPU cycle.
    /// </summary>
    private void DriveAfterDeadTime(int pin, bool? level, int deadClocks)
    {
        byte pinMask = (byte)(1 << pin);
        if (true != level || 0 == deadClocks)
        {
            ++deadTimeGeneration[pin];
            risingPending &= (byte)~pinMask;
            Drive(pin, level);
            return;
        }
        if (0 != (risingPending & pinMask) || (0 != (overriddenPins & pinMask) && 0 != (drivenHigh & pinMask)))
        {
            return; // already waiting, or already high
        }
        Drive(pin, false);
        risingPending |= pinMask;
        int generation = ++deadTimeGeneration[pin];
        int prescale = 1 << (cpu.Data[config.DTPS1] & 0x03);
        long cycles = (long)Math.Ceiling(deadClocks * prescale / SourcePerCpuCycle - 1e-9);
        cpu.AddClockEvent(() =>
        {
            if (generation == deadTimeGeneration[pin])
            {
                risingPending &= (byte)~pinMask;
                Drive(pin, true);
            }
        }, Math.Max(1, cycles), ClockDomain.Timer1);
    }

    /// <summary>Schedules the next event: the CPU cycle on which the counter reaches its next event value.</summary>
    private void Schedule()
    {
        cpu.ClearClockEvent(eventCallback);
        int divider = Divider;
        if (0 == divider)
        {
            return;
        }
        double sourceNeeded = (Math.Floor(prescaler / divider + 1e-9) + TicksToNextEvent()) * divider - prescaler;
        long cycles = (long)Math.Ceiling(sourceNeeded / SourcePerCpuCycle - 1e-9);
        cpu.AddClockEvent(eventCallback, Math.Max(1, cycles), ClockDomain.Timer1);
    }

    private void OnEvent()
    {
        Advance();
        Schedule();
    }
}
