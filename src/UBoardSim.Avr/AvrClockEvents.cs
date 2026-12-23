// SPDX-License-Identifier: MIT
// Ported from avr8js, src/cpu/cpu.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Avr;

/// <summary>
/// A clock that the sleep modes and the Power Reduction Register can stop. <see cref="System"/> never stops (the
/// watchdog oscillator, the EEPROM timing, and the world outside the chip); <see cref="Io"/> is the I/O clock as the
/// external interrupt edge detection and the analog comparator use it; the others are the clocks of single
/// peripherals.
/// </summary>
public enum ClockDomain { System, Io, Timer0, Timer1, Timer2, Spi, Usart, Twi, Adc, Timer3, Timer4, Timer5, Usart1, Usart2, Usart3, Usi,
    Tca0, Tcb0, Tcb1, Tcb2, Tcb3, Ac0, Ccl }

/// <summary>
/// What a chip's clock has yet to do: actions that its peripherals schedule for a later cycle, each in the clock domain of
/// its peripheral. The sleep modes and the Power Reduction Register stop domains, whose events then wait with the time they
/// have left.
/// </summary>
/// <param name="cpu">The core, whose cycles are the time.</param>
public sealed class AvrClockEvents(AvrCpu cpu)
{
    private ClockEventEntry? nextClockEvent;

    /// <summary>Spent clock-event entries, reused to avoid allocating new ones.</summary>
    private readonly Stack<ClockEventEntry> clockEventPool = new();

    private sealed class ClockEventEntry(long cycles, Action callback)
    {
        public long Cycles = cycles;
        public Action Callback = callback;
        public ClockDomain Domain;
        public ClockEventEntry? Next;
    }

    /// <summary>The events of frozen clock domains, each with the cycles it had left when its domain froze.</summary>
    private readonly List<(ClockEventEntry Entry, long Remaining)> parkedEvents = [];

    /// <summary>One bit for each frozen <see cref="ClockDomain"/>.</summary>
    private int frozenDomains;

    /// <summary>The cycle on which each domain last froze.</summary>
    private readonly long[] frozenSince = new long[Enum.GetValues<ClockDomain>().Length];

    /// <summary>True while the clock of <paramref name="domain"/> is stopped, by the sleep mode or by PRR.</summary>
    public bool IsFrozen(ClockDomain domain) => 0 != (frozenDomains & (1 << (int)domain));

    /// <summary>Raised when a domain's clock runs again, with the number of cycles it was stopped.</summary>
    public event Action<ClockDomain, long>? Resumed;

    /// <summary>
    /// Stops and starts clock domains: <paramref name="mask"/> has bit (1 &lt;&lt; domain) set for each domain to stop.
    /// The clock events of a stopping domain wait with the time they have left, and run that much later after it
    /// starts again. <see cref="ClockDomain.System"/> never stops.
    /// </summary>
    public void SetFrozen(int mask)
    {
        mask &= ~(1 << (int)ClockDomain.System);
        int freezing = mask & ~frozenDomains;
        int thawing = frozenDomains & ~mask;
        frozenDomains = mask;
        if (0 != freezing)
        {
            ClockEventEntry? previous = null;
            for (var clockEvent = nextClockEvent; null != clockEvent;)
            {
                var following = clockEvent.Next;
                if (0 != (freezing & (1 << (int)clockEvent.Domain)))
                {
                    if (null == previous)
                    {
                        nextClockEvent = following;
                    }
                    else
                    {
                        previous.Next = following;
                    }
                    clockEvent.Next = null;
                    parkedEvents.Add((clockEvent, Math.Max(0, clockEvent.Cycles - cpu.Cycles)));
                }
                else
                {
                    previous = clockEvent;
                }
                clockEvent = following;
            }
            foreach (var domain in Enum.GetValues<ClockDomain>())
            {
                if (0 != (freezing & (1 << (int)domain)))
                {
                    frozenSince[(int)domain] = cpu.Cycles;
                }
            }
        }
        if (0 != thawing)
        {
            var resuming = parkedEvents.Where(parked => 0 != (thawing & (1 << (int)parked.Entry.Domain))).ToList();
            parkedEvents.RemoveAll(parked => 0 != (thawing & (1 << (int)parked.Entry.Domain)));
            foreach (var domain in Enum.GetValues<ClockDomain>())
            {
                if (0 != (thawing & (1 << (int)domain)))
                {
                    Resumed?.Invoke(domain, cpu.Cycles - frozenSince[(int)domain]);
                }
            }
            foreach (var (entry, remaining) in resuming)
            {
                Add(entry.Callback, remaining, entry.Domain);
            }
        }
    }

    /// <summary>
    /// Schedules <paramref name="callback"/> to run from <see cref="RunDue"/> once at least <paramref name="cycles"/>
    /// cycles (minimum 1) have passed. Returns the callback, which identifies the event for
    /// <see cref="Update"/> and <see cref="Remove"/>.
    /// </summary>
    public Action Add(Action callback, long cycles) => Add(callback, cycles, ClockDomain.System);

    /// <summary>
    /// Schedules <paramref name="callback"/> in the clock domain <paramref name="domain"/>: while the domain's clock is
    /// stopped, the event waits, and the cycles it has left count only while the clock runs.
    /// </summary>
    public Action Add(Action callback, long cycles, ClockDomain domain)
    {
        if (IsFrozen(domain))
        {
            parkedEvents.Add((new ClockEventEntry(0, callback) { Domain = domain }, Math.Max(1, cycles)));
            return callback;
        }
        cycles = cpu.Cycles + Math.Max(1, cycles);
        ClockEventEntry entry;
        if (clockEventPool.TryPop(out var pooled))
        {
            entry = pooled;
            entry.Cycles = cycles;
            entry.Callback = callback;
        }
        else
        {
            entry = new ClockEventEntry(cycles, callback);
        }
        entry.Domain = domain;
        var clockEvent = nextClockEvent;
        ClockEventEntry? lastItem = null;
        while (null != clockEvent && clockEvent.Cycles < cycles)
        {
            lastItem = clockEvent;
            clockEvent = clockEvent.Next;
        }
        if (null != lastItem)
        {
            lastItem.Next = entry;
            entry.Next = clockEvent;
        }
        else
        {
            nextClockEvent = entry;
            entry.Next = clockEvent;
        }
        return callback;
    }

    /// <summary>Reschedules a pending clock event. Returns false when the event is not scheduled.</summary>
    public bool Update(Action callback, long cycles)
    {
        if (Take(callback, out var domain))
        {
            Add(callback, cycles, domain);
            return true;
        }
        return false;
    }

    /// <summary>Removes a pending clock event. Returns false when the event is not scheduled.</summary>
    public bool Remove(Action callback) => Take(callback, out _);

    private bool Take(Action callback, out ClockDomain domain)
    {
        int parked = parkedEvents.FindIndex(item => item.Entry.Callback == callback);
        if (0 <= parked)
        {
            domain = parkedEvents[parked].Entry.Domain;
            parkedEvents.RemoveAt(parked);
            return true;
        }
        domain = ClockDomain.System;
        var clockEvent = nextClockEvent;
        if (null == clockEvent)
        {
            return false;
        }
        ClockEventEntry? lastItem = null;
        while (null != clockEvent)
        {
            if (clockEvent.Callback == callback)
            {
                domain = clockEvent.Domain;
                if (null != lastItem)
                {
                    lastItem.Next = clockEvent.Next;
                }
                else
                {
                    nextClockEvent = clockEvent.Next;
                }
                if (10 > clockEventPool.Count)
                {
                    clockEventPool.Push(clockEvent);
                }
                return true;
            }
            lastItem = clockEvent;
            clockEvent = clockEvent.Next;
        }
        return false;
    }

    /// <summary>The cycle on which the next event is due, or null when none is scheduled.</summary>
    public long? NextCycles => nextClockEvent?.Cycles;

    /// <summary>Runs every event that is due, in order.</summary>
    public void RunDue()
    {
        // Each event leaves the queue before it runs, so a callback that resets the chip or schedules events changes the
        // queue that remains.
        for (var clockEvent = nextClockEvent; null != clockEvent && clockEvent.Cycles <= cpu.Cycles; clockEvent = nextClockEvent)
        {
            var callback = clockEvent.Callback;
            nextClockEvent = clockEvent.Next;
            if (10 > clockEventPool.Count)
            {
                clockEventPool.Push(clockEvent);
            }
            callback();
        }
    }

    /// <summary>Forgets every event, and lets every clock run, as a reset does.</summary>
    public void Clear()
    {
        nextClockEvent = null;
        parkedEvents.Clear();
        frozenDomains = 0;
    }
}
