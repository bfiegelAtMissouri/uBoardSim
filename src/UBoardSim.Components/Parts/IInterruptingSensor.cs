// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Components;

/// <summary>A sensor whose interrupt pin changes on its own as time passes.</summary>
public interface IInterruptingSensor
{
    /// <summary>Raised when the pin or <see cref="NextChange"/> may have changed.</summary>
    event Action? Changed;

    /// <summary>When the sensor next has something to do, in seconds; infinity for never.</summary>
    double NextChange { get; }

    /// <summary>Brings the sensor to the present time.</summary>
    void Update();
}
