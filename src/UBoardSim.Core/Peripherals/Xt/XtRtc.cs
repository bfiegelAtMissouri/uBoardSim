// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C), "RTC - Real-Time Counter".

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>
/// The real-time counter (RTC) and the periodic interrupt timer (PIT). Both count CLK_RTC through one prescaler, which runs
/// while either is enabled. The clock is not the main clock's, so what a program writes takes effect two of its cycles later,
/// and the PIT runs in every sleep mode.
/// </summary>
public sealed class XtRtc : XtPeripheral
{
    private const byte RunStandby = 0x80, Correct = 0x04, Enable = 0x01;
    private const byte ControlBusy = 0x01, CountBusy = 0x02, PeriodBusy = 0x04, CompareBusy = 0x08;
    private const byte Overflow = 0x01, CompareMatch = 0x02;
    private const byte PitEnable = 0x01, Periodic = 0x01;
    private const byte Slower = 0x80;

    /// <summary>The cycles of CLK_RTC that a write takes to reach its clock domain.</summary>
    private const int SynchronizerCycles = 2;

    private const int CountEnd = 0x10000;

    /// <summary>The divisions of the prescaler that the event system can have: 8192 to 64.</summary>
    private static readonly int[] EventDivisions = [8192, 4096, 2048, 1024, 512, 256, 128, 64];

    private readonly AvrRegister control, status, flags, calibration, clockSelect, pitControl, pitStatus, pitFlags;
    private readonly XtWordRegister count, period, compare;
    private readonly XtSleepControl sleep;
    private readonly XtAlarm counterAlarm, pitAlarm;
    private readonly List<XtAlarm> synchronizers = [];

    /// <summary>What the registers written last have come to in the clock domain of CLK_RTC.</summary>
    private byte activeControl, activePitControl;
    private int activePeriod = 0xFFFF, activeCompare;

    /// <summary>The prescaler's count at <see cref="originNanos"/>, one of its clock's edges.</summary>
    private long originCount;
    private double originNanos;
    private double edgeNanos = double.PositiveInfinity;

    /// <summary>The counter's value after the tick with the number <see cref="ticksCounted"/> of the prescaler.</summary>
    private int counted;
    private long ticksCounted;
    private bool counts;

    /// <summary>The last count of the prescaler up to which the PIT's edges have been given.</summary>
    private long pitCounted;

    /// <param name="counterVector">The vector of the RTC, which the PIT's follows.</param>
    public XtRtc(XtSystem system, int address, int counterVector, XtSleepControl sleep)
        : base(system, address)
    {
        this.sleep = sleep;
        control = Register(0x00, RunStandby | 0x78 | Correct | Enable);
        status = Register(0x01, 0);
        var enables = Register(0x02, CompareMatch | Overflow);
        flags = Register(0x03, CompareMatch | Overflow);
        flags.AddFlags(CompareMatch | Overflow);
        var temp = Register(0x04);
        Register(0x05, 0x01);
        calibration = Register(0x06);
        clockSelect = Register(0x07, 0x03);
        count = Word(0x08, temp);
        period = Word(0x0A, temp, 0xFFFF);
        compare = Word(0x0C, temp);
        pitControl = Register(0x10, 0x79);
        pitStatus = Register(0x11, 0);
        var pitEnables = Register(0x12, Periodic);
        pitFlags = Register(0x13, Periodic);
        pitFlags.AddFlags(Periodic);
        Register(0x15, 0x01);
        system.Interrupts.Add(counterVector, flags, enables, CompareMatch | Overflow);
        system.Interrupts.Add(counterVector + 1, pitFlags, pitEnables, Periodic);
        OverflowSignal = new XtEventSignal(Cpu, synchronous: false);
        CompareSignal = new XtEventSignal(Cpu, synchronous: false);
        PrescalerSignals = EventDivisions.ToDictionary(division => division, _ => new XtEventSignal(Cpu, synchronous: false));
        counterAlarm = Alarm(Count);
        pitAlarm = Alarm(CountPit);

        Synchronize<byte>(control.OnWrite, value => control.Value = value, status, ControlBusy, () =>
        {
            Count();
            activeControl = control.Value;
            ApplyClock();
        });
        Synchronize<ushort>(count.OnWrite, value => written = value, status, CountBusy, () =>
        {
            Count();
            counted = written;
            Schedule();
        });
        Synchronize<ushort>(period.OnWrite, value => period.Value = value, status, PeriodBusy, () =>
        {
            Count();
            activePeriod = period.Value;
            Schedule();
        });
        Synchronize<ushort>(compare.OnWrite, value => compare.Value = value, status, CompareBusy, () =>
        {
            Count();
            activeCompare = compare.Value;
            Schedule();
        });
        Synchronize<byte>(pitControl.OnWrite, value => pitControl.Value = value, pitStatus, ControlBusy, () =>
        {
            CountPit();
            activePitControl = pitControl.Value;
            ApplyClock();
        });
        count.OnRead(() =>
        {
            Count();
            return (ushort)counted;
        });
        calibration.OnWrite(value => { calibration.Value = value; ApplyClock(); });
        clockSelect.OnWrite(value => { clockSelect.Value = value; ApplyClock(); });
        foreach (var signal in PrescalerSignals.Values)
        {
            signal.FollowersChanged += SchedulePit;
        }
        sleep.Changed += ApplyClock;
    }

    /// <summary>What a program wrote to CNT, until it reaches the counter.</summary>
    private ushort written;

    public XtEventSignal OverflowSignal { get; }

    public XtEventSignal CompareSignal { get; }

    /// <summary>The prescaler's clock divided by 64 to 8192, by the division.</summary>
    public IReadOnlyDictionary<int, XtEventSignal> PrescalerSignals { get; }

    /// <summary>Whether the counter or the PIT keeps a clock source running.</summary>
    public bool Uses(XtClockSource source) => 0 != ((control.Value | pitControl.Value) & Enable) && source == (clockSelect.Value & 3) switch
    {
        2 => XtClockSource.Xosc32K,
        3 => XtClockSource.ExtClk,
        _ => XtClockSource.OscUlp32K,
    };

    public override void Reset()
    {
        counterAlarm.Stop();
        pitAlarm.Stop();
        foreach (var synchronizer in synchronizers)
        {
            synchronizer.Stop();
        }
        activeControl = activePitControl = 0;
        activePeriod = 0xFFFF;
        activeCompare = counted = 0;
        originCount = ticksCounted = pitCounted = 0;
        originNanos = 0;
        edgeNanos = double.PositiveInfinity;
        counts = false;
    }

    private bool Runs => 0 != ((activeControl | activePitControl) & Enable);

    private int Division => 1 << (activeControl >> 3 & 15);

    private double ClockHertz => (clockSelect.Value & 3) switch
    {
        0 => XtClock.SlowHertz,
        1 => XtClock.SlowHertz / 32,
        2 => System.Clock.HasCrystal ? XtClock.SlowHertz : 0,
        _ => System.Clock.ExternalHertz,
    };

    /// <summary>The cycles of CLK_RTC that the prescaler has counted.</summary>
    private long Prescaler => double.IsInfinity(edgeNanos)
        ? originCount
        : originCount + (long)Math.Floor((System.Clock.TimeNanos - originNanos) / edgeNanos + 1e-6);

    /// <summary>Gives a register a write that takes effect in the clock domain of CLK_RTC, and shows in a busy flag until
    /// then.</summary>
    private void Synchronize<T>(Action<Action<T>> onWrite, Action<T> store, AvrRegister busy, byte flag, Action take)
    {
        var alarm = Alarm(() =>
        {
            busy.Clear(flag);
            take();
        });
        synchronizers.Add(alarm);
        onWrite(value =>
        {
            store(value);
            double hertz = ClockHertz;
            busy.Set(flag);
            if (0 < hertz && !alarm.Pending)
            {
                alarm.Set((Math.Floor(System.Clock.TimeNanos * hertz / 1e9) + SynchronizerCycles) / hertz * 1e9);
            }
        });
    }

    /// <summary>Takes up a change of the clock, the correction, what is enabled, or the sleep mode.</summary>
    private void ApplyClock()
    {
        Count();
        CountPit();
        long now = Prescaler;
        double hertz = Runs ? ClockHertz : 0;
        double nanos = double.PositiveInfinity;
        if (0 < hertz)
        {
            int partsPerMillion = 0 == (activeControl & Correct) ? 0 : calibration.Value & 0x7F;
            nanos = 1e9 / hertz * (1 + (calibration.Has(Slower) ? -1e-6 : 1e-6) * partsPerMillion);
        }
        if (nanos != edgeNanos)
        {
            // The oscillator's own edges are at whole periods from the start of time.
            originNanos = double.IsInfinity(edgeNanos)
                ? Math.Floor(System.Clock.TimeNanos * hertz / 1e9) / hertz * 1e9
                : originNanos + (now - originCount) * edgeNanos;
            originCount = now;
            edgeNanos = nanos;
        }
        counts = 0 != (activeControl & Enable) && (sleep.Mode is null or 0 || sleep.InStandby && 0 != (activeControl & RunStandby));
        ticksCounted = now / Division;
        Schedule();
        SchedulePit();
    }

    private double TimeOf(long prescaler) => originNanos + (prescaler - originCount) * edgeNanos;

    /// <summary>The ticks until the counter reaches the compare value, or wraps.</summary>
    private int TicksToChange()
    {
        int wrap = (counted <= activePeriod ? activePeriod + 1 : CountEnd) - counted;
        int match = activeCompare - counted;
        return 0 < match && match < wrap ? match : wrap;
    }

    private void Schedule()
    {
        counterAlarm.Stop();
        if (counts && !double.IsInfinity(edgeNanos))
        {
            counterAlarm.Set(TimeOf((ticksCounted + TicksToChange()) * Division));
        }
    }

    /// <summary>Counts the ticks to now.</summary>
    private void Count()
    {
        if (!counts)
        {
            return;
        }
        long ticks = Prescaler / Division - ticksCounted;
        bool changes = false;
        while (0 < ticks)
        {
            int step = TicksToChange();
            if (step > ticks)
            {
                counted += (int)ticks;
                ticksCounted += ticks;
                break;
            }
            ticks -= step;
            ticksCounted += step;
            changes = true;
            counted += step;
            if (activePeriod + 1 == counted)
            {
                flags.Set(Overflow);
                OverflowSignal.Pulse(ClockCycles);
                counted = 0;
            }
            else if (CountEnd == counted)
            {
                counted = 0;
            }
            if (activeCompare == counted)
            {
                flags.Set(CompareMatch);
                CompareSignal.Pulse(ClockCycles);
            }
        }
        if (changes || !counterAlarm.Pending)
        {
            Schedule();
        }
    }

    /// <summary>The cycles of the main clock in one of CLK_RTC, the length of an event.</summary>
    private long ClockCycles => Math.Max(1, (long)(edgeNanos * System.Clock.Frequency / 1e9));

    /// <summary>The cycles of CLK_RTC between the PIT's interrupts, or 0.</summary>
    private int PitPeriod => 0 == (activePitControl & PitEnable) || 0 == activePitControl >> 3 || 15 == activePitControl >> 3 ? 0 : 2 << (activePitControl >> 3);

    /// <summary>Sets the alarm for the next edge of the PIT's output, and of the signals that the event system carries.
    /// </summary>
    private void SchedulePit()
    {
        pitAlarm.Stop();
        if (double.IsInfinity(edgeNanos))
        {
            return;
        }
        long now = Prescaler, next = long.MaxValue;
        if (0 != PitPeriod)
        {
            // The interrupt comes with the rising edge of the PIT's output, half a period into it.
            next = (now + PitPeriod / 2) / PitPeriod * PitPeriod + PitPeriod / 2;
        }
        foreach (var (division, signal) in PrescalerSignals)
        {
            if (signal.Followed)
            {
                signal.Level = 0 != (now & division / 2);
                next = Math.Min(next, (now / (division / 2) + 1) * (division / 2));
            }
        }
        if (long.MaxValue != next)
        {
            pitAlarm.Set(TimeOf(next));
        }
    }

    private void CountPit()
    {
        long now = Prescaler;
        if (0 != PitPeriod && (now + PitPeriod / 2) / PitPeriod != (pitCounted + PitPeriod / 2) / PitPeriod)
        {
            pitFlags.Set(Periodic);
        }
        pitCounted = now;
        SchedulePit();
    }
}
