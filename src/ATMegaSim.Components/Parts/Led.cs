// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace ATMegaSim.Components;

/// <summary>
/// An LED with its series resistor, anode side driven by <c>anode</c> and cathode at GND: on while the anode is high.
/// Forward voltage, current, and brightness are not modeled.
/// </summary>
public sealed class Led
{
    private readonly DigitalSignal anode;

    /// <summary>Raised when the LED turns on or off.</summary>
    public event Action<Led>? Changed;

    public Led(DigitalSignal anode)
    {
        this.anode = anode;
        anode.Changed += _ => Changed?.Invoke(this);
    }

    public bool IsOn => anode.Level;
}
