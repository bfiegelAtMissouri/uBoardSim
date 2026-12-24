// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>
/// The counter of a timer: a value that goes up or down by one at each tick of a clock that is so many cycles of the peripheral
/// clock. The timer hears of the ticks on which something happens, those that leave one of its <see cref="Marks"/>, the
/// counter's end, or 0 while it counts down, and the value of any other time is computed.
/// </summary>
public sealed class XtCounter
{
    private readonly AvrCpu cpu;
    private readonly ClockDomain domain;
    private readonly int end;
    private readonly Action leave;
    private readonly Action due;

    /// <summary>The cycle of the last tick that <see cref="count"/> includes.</summary>
    private long lastTick;
    private int count;
    private bool scheduled;

    /// <param name="domain">The clock that sleep modes stop.</param>
    /// <param name="end">The highest value: 0xFFFF, or 0xFF.</param>
    /// <param name="leave">Called on the tick that leaves a mark, with <see cref="Value"/> still the mark. It sets the next
    /// value.</param>
    public XtCounter(AvrCpu cpu, ClockDomain domain, int end, Action leave)
    {
        this.cpu = cpu;
        this.domain = domain;
        this.end = end;
        this.leave = leave;
        due = () =>
        {
            scheduled = false;
            Settle();
            Schedule();
        };
        cpu.Events.Resumed += (resumed, stopped) =>
        {
            if (resumed == domain)
            {
                lastTick += stopped;
            }
        };
    }

    /// <summary>The values that the timer hears of.</summary>
    public int[] Marks { get; private set; } = [];

    public bool Down { get; private set; }

    /// <summary>The cycles of a tick, or 0 while the counter stands still.</summary>
    public int TickCycles { get; private set; }

    /// <summary>The cycle of the last tick, for a timer that shares the clock.</summary>
    public long LastTick
    {
        get
        {
            Settle();
            return lastTick;
        }
    }

    public int Value
    {
        get
        {
            Settle();
            return count;
        }
    }

    /// <summary>Changes the value, as a write or a restart does. The ticks stay where they are.</summary>
    public void Set(int value)
    {
        Settle();
        count = value & end;
        Schedule();
    }

    public void SetDirection(bool down)
    {
        if (Down != down)
        {
            Settle();
            Down = down;
            Schedule();
        }
    }

    public void SetMarks(params int[] marks)
    {
        Settle();
        Marks = marks;
        Schedule();
    }

    /// <summary>Starts, stops (0), or changes the clock. A clock that starts has its first tick a tick's time after
    /// <paramref name="since"/>, or after now.</summary>
    public void SetClock(int tickCycles, long? since = null)
    {
        Settle();
        TickCycles = tickCycles;
        lastTick = since ?? cpu.Cycles;
        Schedule();
    }

    /// <summary>Counts one, for a counter whose clock stands still and that counts events.</summary>
    public void Tick()
    {
        if (1 == TicksToLeave())
        {
            leave();
        }
        else
        {
            count += Down ? -1 : 1;
        }
    }

    /// <summary>Forgets the schedule, for a reset, which has cleared the clock events.</summary>
    public void Reset()
    {
        scheduled = false;
        TickCycles = 0;
        count = 0;
        Down = false;
        Marks = [];
    }

    /// <summary>The ticks until the next one that leaves a mark.</summary>
    private int TicksToLeave()
    {
        int nearest = Down ? count : end - count;
        foreach (int mark in Marks)
        {
            int distance = Down ? count - mark : mark - count;
            if (0 <= distance && nearest > distance)
            {
                nearest = distance;
            }
        }
        return nearest + 1;
    }

    private bool settling;

    /// <summary>Counts the ticks to now.</summary>
    private void Settle()
    {
        if (0 == TickCycles || settling || cpu.Events.IsFrozen(domain))
        {
            return;
        }
        settling = true;
        while (0 != TickCycles && (cpu.Cycles - lastTick) / TickCycles is var ticks and > 0)
        {
            int toLeave = TicksToLeave();
            if (toLeave > ticks)
            {
                count += (int)(Down ? -ticks : ticks);
                lastTick += ticks * TickCycles;
                break;
            }
            count += Down ? 1 - toLeave : toLeave - 1;
            lastTick += (long)toLeave * TickCycles;
            leave();
        }
        settling = false;
    }

    private void Schedule()
    {
        if (settling)
        {
            return;
        }
        if (scheduled)
        {
            cpu.Events.Remove(due);
            scheduled = false;
        }
        if (0 != TickCycles)
        {
            scheduled = true;
            cpu.Events.Add(due, lastTick + (long)TicksToLeave() * TickCycles - cpu.Cycles, domain);
        }
    }
}
