// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>Actions of what is outside the chip, each at its time. A reset of the chip and a change of its clock leave the times
/// as they are.</summary>
internal sealed class XtOutsideTimers
{
    private readonly XtClock clock;
    private readonly XtAlarm alarm;
    private readonly PriorityQueue<Action, (double Nanos, long Order)> actions = new();
    private long added;

    public XtOutsideTimers(AvrCpu cpu, XtClock clock)
    {
        this.clock = clock;
        alarm = new XtAlarm(cpu, clock, RunDue);
    }

    /// <summary>Does <paramref name="action"/> after a time. Actions of the same time run in the order they were added.</summary>
    public void Add(double delayNanos, Action action)
    {
        actions.Enqueue(action, (clock.TimeNanos + delayNanos, added++));
        SetAlarm();
    }

    /// <summary>Sets the alarm for the first action. A reset needs this, for it clears the chip's events.</summary>
    public void SetAlarm()
    {
        if (actions.TryPeek(out _, out var first))
        {
            alarm.Set(first.Nanos);
        }
    }

    /// <summary>Starts the clock's time again from 0. The actions keep their distance from it.</summary>
    public void RestartTime()
    {
        double was = clock.TimeNanos;
        clock.RestartTime();
        var pending = actions.UnorderedItems.ToArray();
        actions.Clear();
        foreach (var (action, at) in pending)
        {
            actions.Enqueue(action, (at.Nanos - was, at.Order));
        }
        SetAlarm();
    }

    private void RunDue()
    {
        // The alarm rings on the first cycle at or after its time; half a nanosecond covers the rounding of the time.
        while (actions.TryPeek(out var action, out var first) && first.Nanos <= clock.TimeNanos + 0.5)
        {
            actions.Dequeue();
            action();
        }
        SetAlarm();
    }
}
