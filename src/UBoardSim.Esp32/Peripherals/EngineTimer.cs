// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>The time an engine works on one operation, after which it does what completes it.</summary>
public sealed class EngineTimer
{
    ulong left;
    Action? completion;

    public bool Busy => null != completion;

    /// <summary>Completes after a number of the engine's clock ticks, or at once after none. An operation still under way is
    /// forgotten.</summary>
    public void Start(ulong ticks, Action complete)
    {
        (left, completion) = (ticks, 0 == ticks ? null : complete);
        if (0 == ticks) complete();
    }

    public void Cancel() => completion = null;

    public void Tick(ulong ticks)
    {
        if (completion is not { } complete) return;
        if (ticks < left)
        {
            left -= ticks;
            return;
        }
        completion = null;
        complete();
    }

    /// <summary>The ticks left, or null when idle.</summary>
    public ulong? Deadline => Busy ? left : null;

    /// <summary>The earlier of two deadlines, either of which can be none.</summary>
    public static ulong? Earliest(ulong? one, ulong? other) => null == one || other < one ? other : one;
}

/// <summary>The timers of a device whose own clock is another than APB, for the chip to count on APB.</summary>
public sealed class EngineTimers(int count) : EspDevice
{
    public readonly EngineTimer[] Timers = [.. Enumerable.Range(0, count).Select(_ => new EngineTimer())];

    public override ClockDomain? Clock => ClockDomain.Apb;

    public override void Tick(ulong ticks)
    {
        foreach (var timer in Timers) timer.Tick(ticks);
    }

    public override ulong? NextDeadline => NextOf(Timers);

    /// <summary>The ticks until the first of some timers ends, or null.</summary>
    public static ulong? NextOf(EngineTimer[] timers)
    {
        ulong? best = null;
        foreach (var timer in timers)
            if (timer.Deadline is ulong left && !(best <= left)) best = left;
        return best;
    }

    public override uint Read(uint offset) => 0;

    public override WriteEffect Write(uint offset, uint value) => WriteEffect.None;
}
