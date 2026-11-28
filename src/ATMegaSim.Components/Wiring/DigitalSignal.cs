// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace ATMegaSim.Components;

/// <summary>
/// A logic level on a wire: one source drives it, and any number of inputs watch it. Components take their inputs as
/// signals and offer their outputs as signals, so they can be wired to the board and to each other.
/// </summary>
public sealed class DigitalSignal(bool level = false)
{
    /// <summary>True for high (logic 1), false for low.</summary>
    public bool Level { get; private set; } = level;

    /// <summary>Raised after <see cref="Level"/> changes.</summary>
    public event Action<DigitalSignal>? Changed;

    /// <summary>Sets the level; raises <see cref="Changed"/> if it differs.</summary>
    public void Drive(bool level)
    {
        if (level == Level)
        {
            return;
        }
        Level = level;
        Changed?.Invoke(this);
    }

    /// <summary>A signal tied to +5 V.</summary>
    public static DigitalSignal High() => new(true);

    /// <summary>A signal tied to GND.</summary>
    public static DigitalSignal Low() => new(false);
}
