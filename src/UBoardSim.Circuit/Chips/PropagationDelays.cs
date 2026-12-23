// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Circuit.Chips;

/// <summary>
/// The time each catalog chip takes from an input to an output, in nanoseconds: its data sheet's typical value (the mean of the
/// rising and falling output's, and the slower where a chip has several paths to a pin), at 5 V for the 74LS and CD4000
/// chips and 4.5 V for the 74HC ones. Where a data sheet gives only a maximum (the 74LS47), it is that.
/// </summary>
public static class PropagationDelays
{
    private static readonly Dictionary<string, double> ByChip = new()
    {
        ["74ls00"] = 10, ["74ls02"] = 10, ["74ls04"] = 10, ["74ls05"] = 16, ["74ls08"] = 9, ["74ls10"] = 10, ["74ls11"] = 9,
        ["74ls14"] = 15, ["74ls20"] = 10, ["74ls30"] = 11, ["74ls32"] = 14, ["74ls86"] = 12, ["74ls47"] = 100, ["74ls85"] = 24,
        ["74ls138"] = 20, ["74ls139"] = 20, ["74ls151"] = 24, ["74ls157"] = 15, ["74ls257"] = 14, ["74ls75"] = 14,
        ["74ls73"] = 15, ["74ls74"] = 19, ["74ls112"] = 15, ["74ls173"] = 20, ["74ls174"] = 20, ["74ls175"] = 16,
        ["74ls273"] = 18, ["74ls125"] = 9, ["74ls240"] = 10, ["74ls244"] = 12, ["74ls245"] = 8,
        ["cd4001"] = 125, ["cd4011"] = 125, ["cd4023"] = 125, ["cd4049"] = 60, ["cd4069"] = 55, ["cd4070"] = 140,
        ["cd4071"] = 125, ["cd4081"] = 125, ["cd4093"] = 190, ["cd40106"] = 140, ["cd4013"] = 150, ["cd4017"] = 325,
        ["cd4027"] = 150, ["cd4029"] = 250, ["cd4543"] = 550, ["cd4015"] = 160, ["cd4511"] = 590,
        ["74hc595"] = 17, ["74hc165"] = 17, ["nlsf595"] = 17,
    };

    /// <summary>The ripple counters: each output follows the one before it.</summary>
    private static readonly Dictionary<(string Type, string Pin), double> ByPin = new()
    {
        [("74ls90", "QA")] = 11, [("74ls90", "QB")] = 12, [("74ls90", "QC")] = 22, [("74ls90", "QD")] = 22,
    };

    private const double Cd4000FirstStage = 180, Cd4000EachStage = 100;

    /// <summary>The delay of a chip's output pin; <paramref name="supplyVolts"/> speeds a CMOS chip up in proportion.</summary>
    public static double Nanoseconds(ChipSpec spec, string pin, double supplyVolts)
    {
        double delay = ByPin.TryGetValue((spec.Type, pin), out double own) ? own
            : spec.Type is "cd4020" or "cd4040" ? Cd4000FirstStage + Cd4000EachStage * (int.Parse(pin.TrimStart('Q')) - 1)
            : ByChip[spec.Type];
        return ChipFamily.Ttl == spec.Family ? delay : delay * 5 / supplyVolts;
    }
}
