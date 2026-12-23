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
}
