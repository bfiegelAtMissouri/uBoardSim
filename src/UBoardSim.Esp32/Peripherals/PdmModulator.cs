// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>A second-order sigma-delta modulator of one PDM channel: the value before this one and this one, between which it goes
/// in a straight line, and the last two bits' errors.</summary>
struct PdmModulator
{
    public double From, To;
    double error, errorBefore;

    /// <summary>The next bit, <paramref name="part"/> of the way from one value to the next. The bits' mean is the value, from -1
    /// (all low) to 1.</summary>
    public bool Next(double part)
    {
        double wanted = From + (To - From) * part - 2 * error + errorBefore;
        bool bit = 0 <= wanted;
        (errorBefore, error) = (error, Math.Clamp((bit ? 1 : -1) - wanted, -2, 2));
        return bit;
    }
}
