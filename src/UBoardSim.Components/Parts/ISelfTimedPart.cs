// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Components;

/// <summary>A part that changes on its own as time passes: a sensor's interrupt pin, a scrolling display.</summary>
public interface ISelfTimedPart
{
    /// <summary>Raised when what the part shows or drives, or <see cref="NextChange"/> may have changed.</summary>
    event Action? Changed;

    /// <summary>When the part next has something to do, in seconds; infinity for never.</summary>
    double NextChange { get; }

    /// <summary>Brings the part to the present time.</summary>
    void Update();
}
