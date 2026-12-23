// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>An action at a time that does not depend on the main clock, such as an edge of the 32.768 kHz oscillator: it comes
/// at its time also when the program changes the main clock's frequency before it.</summary>
public sealed class XtAlarm
{
    private readonly AvrCpu cpu;
    private readonly XtClock clock;
    private readonly Action ring;
    private double? dueNanos;

    public XtAlarm(AvrCpu cpu, XtClock clock, Action action)
    {
        this.cpu = cpu;
        this.clock = clock;
        ring = () =>
        {
            dueNanos = null;
            action();
        };
        clock.FrequencyChanged += () =>
        {
            if (null != dueNanos)
            {
                cpu.Events.Remove(ring);
                Schedule();
            }
        };
    }

    public bool Pending => null != dueNanos;

    /// <summary>The cycle on which a pending alarm rings, if the frequency stays as it is.</summary>
    public long DueCycle { get; private set; }

    /// <summary>Sets the time, as <see cref="XtClock.TimeNanos"/> counts it, in place of an earlier one.</summary>
    public void Set(double nanos)
    {
        Stop();
        dueNanos = nanos;
        Schedule();
    }

    /// <summary>Forgets the time. A reset has cleared the clock events, so it needs this too.</summary>
    public void Stop()
    {
        if (null != dueNanos)
        {
            cpu.Events.Remove(ring);
            dueNanos = null;
        }
    }

    private void Schedule()
    {
        long cycles = Math.Max(1, (long)Math.Ceiling((dueNanos!.Value - clock.TimeNanos) * clock.Frequency / 1e9));
        DueCycle = cpu.Cycles + cycles;
        cpu.Events.Add(ring, cycles);
    }
}
