// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// References: SN74LS14 data sheet (Texas Instruments SDLS049), electrical characteristics; CD40106B (SCHS097F) and
// CD4093B (SCHS115) data sheets, static electrical characteristics.

namespace UBoardSim.Circuit.Chips;

/// <summary>
/// The switching thresholds of the Schmitt-trigger inputs: the data sheets' typical values. An input goes low at the
/// negative-going threshold and high at the positive-going one, and keeps its level between them. The CMOS thresholds
/// are given at VDD = 5, 10, and 15 V; between these they follow straight lines, and below 5 V they are taken in
/// proportion to VDD.
/// </summary>
public static class SchmittThresholds
{
    /// <summary>A 74LS14 input as it loads what drives it: the line through the typical input currents at the two
    /// thresholds (0.14 mA at 1.6 V and 0.18 mA at 0.8 V), as a voltage behind a resistance.</summary>
    public const double TtlInputVolts = 4.4, TtlInputOhms = 20_000;

    private static readonly double[] Supplies = [0, 5, 10, 15];

    // One input moving with the others high, for both chips, and a CD4093B gate's two inputs moving together.
    private static readonly double[] Negative = [0, 1.9, 3.9, 5.8], Positive = [0, 2.9, 5.9, 8.8];
    private static readonly double[] TiedNegative = [0, 2.3, 5.1, 7.3], TiedPositive = [0, 3.3, 7.0, 9.4];

    /// <summary>The thresholds of a chip's inputs, or null for a chip without Schmitt-trigger inputs.</summary>
    /// <param name="tied">Whether the gate's inputs are on one net.</param>
    public static (double Negative, double Positive)? Of(ChipSpec spec, double supplyVolts, bool tied) => spec.Type switch
    {
        "74ls14" => (0.8, 1.6),
        "cd4093" when tied => (At(TiedNegative, supplyVolts), At(TiedPositive, supplyVolts)),
        "cd4093" or "cd40106" => (At(Negative, supplyVolts), At(Positive, supplyVolts)),
        _ => null,
    };

    private static double At(double[] volts, double supplyVolts)
    {
        int upper = 1;
        while (Supplies.Length - 1 > upper && Supplies[upper] < supplyVolts)
        {
            ++upper;
        }
        double fraction = (supplyVolts - Supplies[upper - 1]) / (Supplies[upper] - Supplies[upper - 1]);
        return volts[upper - 1] + fraction * (volts[upper] - volts[upper - 1]);
    }
}
