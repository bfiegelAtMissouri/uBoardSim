// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Circuit.Analog;

/// <summary>What a discrete semiconductor is, which decides how the simulator builds it.</summary>
public enum DiscreteKind { Diode, Zener, Npn, Pnp }

/// <summary>
/// A discrete semiconductor, modeled piecewise linear from its datasheet. A diode (and a zener's forward direction)
/// conducts above <see cref="ForwardVolts"/> behind <see cref="OnOhms"/>; a zener also conducts in reverse above
/// <see cref="ZenerKneeVolts"/> behind <see cref="ZenerOhms"/>. A transistor's base-emitter junction conducts above
/// <see cref="BaseEmitterVolts"/> behind <see cref="BaseOhms"/>; its collector current is <see cref="Beta"/> times
/// the base current, or it saturates at <see cref="SaturationVolts"/>.
/// </summary>
public sealed record DiscreteSpec(string Type, string Marking, string Title, DiscreteKind Kind, IReadOnlyList<string> Pins)
{
    public double ForwardVolts { get; init; }

    public double OnOhms { get; init; }

    public double ZenerKneeVolts { get; init; }

    public double ZenerOhms { get; init; }

    public double Beta { get; init; }

    public double BaseEmitterVolts { get; init; }

    public double BaseOhms { get; init; }

    public double SaturationVolts { get; init; }

    public bool IsTransistor => DiscreteKind.Npn == Kind || DiscreteKind.Pnp == Kind;
}

/// <summary>The diodes, zeners, and transistors of the lab's cabinets that the simulator models.</summary>
public static class DiscreteCatalog
{
    private static List<DiscreteSpec>? all;

    public static IReadOnlyList<DiscreteSpec> All => all ??= Build();

    public static bool IsDiscrete(string type) => All.Any(spec => spec.Type == type);

    public static DiscreteSpec Spec(string type) => All.First(spec => spec.Type == type);

    private static DiscreteSpec Diode(string marking, string title, double forwardVolts, double onOhms) =>
        new(marking.ToLowerInvariant(), marking, title, DiscreteKind.Diode, ["A", "K"])
        {
            ForwardVolts = forwardVolts, OnOhms = onOhms,
        };

    /// <summary>A 1N47xxA zener: <paramref name="volts"/> at its test current <paramref name="testAmps"/>, with its
    /// maximum dynamic impedance <paramref name="ohms"/> there; forward, 1.2 V at 200 mA (the series' maximum).</summary>
    private static DiscreteSpec Zener(string marking, double volts, double testAmps, double ohms) =>
        new(marking.ToLowerInvariant(), marking, $"{marking} {volts} V zener, 1 W", DiscreteKind.Zener, ["A", "K"])
        {
            ForwardVolts = 0.7, OnOhms = 2.5, ZenerKneeVolts = volts - testAmps * ohms, ZenerOhms = ohms,
        };

    private static DiscreteSpec Transistor(string marking, string title, bool pnp, double baseEmitterVolts,
        double baseOhms, double saturationVolts) =>
        new(marking.ToLowerInvariant(), marking, title, pnp ? DiscreteKind.Pnp : DiscreteKind.Npn, ["E", "B", "C"])
        {
            Beta = 200, BaseEmitterVolts = baseEmitterVolts, BaseOhms = baseOhms, SaturationVolts = saturationVolts,
        };

    private static List<DiscreteSpec> Build() =>
    [
        // 0.67 V at 5 mA, within the 0.62 to 0.72 V of the 1N4448 (the same die), and 0.74 V at 10 mA, under the
        // 1N4148's 1.0 V maximum.
        Diode("1N4148", "1N4148 switching diode", 0.6, 14),
        // 0.93 V at 1 A, the datasheet's typical value.
        Diode("1N4001", "1N4001 rectifier, 1 A, 50 V", 0.7, 0.23),
        Diode("1N4004", "1N4004 rectifier, 1 A, 400 V", 0.7, 0.23),
        Diode("1N4007", "1N4007 rectifier, 1 A, 1000 V", 0.7, 0.23),
        // Through the datasheet's maximum 0.32 V at 0.1 A and 0.45 V at 1 A (0.74 V at 3 A against 0.75 V).
        Diode("1N5817", "1N5817 Schottky rectifier, 1 A, 20 V", 0.306, 0.144),
        Zener("1N4733A", 5.1, 0.049, 7),
        Zener("1N4735A", 6.2, 0.041, 2),
        Zener("1N4742A", 12, 0.021, 9),
        // Beta 200, the middle of the datasheets' 100 to 300 (at 10 mA for the 2N3904 and 2N3906, 150 mA for the
        // 2222A and 2907A); the base-emitter voltage within each datasheet's VBE(sat) range at its test base current,
        // and VCE(sat) the datasheet's maximum at its test current. Leads E, B, C, left to right from the flat face.
        Transistor("2N3904", "2N3904 NPN transistor, TO-92", false, 0.65, 100, 0.2),
        Transistor("2N3906", "2N3906 PNP transistor, TO-92", true, 0.65, 100, 0.25),
        Transistor("PN2222A", "PN2222A NPN transistor, TO-92", false, 0.6, 10, 0.3),
        Transistor("2N2222A", "2N2222A NPN transistor, TO-18 metal can", false, 0.6, 10, 0.3),
        Transistor("PN2907A", "PN2907A PNP transistor, TO-92", true, 0.6, 10, 0.4),
        Transistor("2N2907A", "2N2907A PNP transistor, TO-18 metal can", true, 0.6, 10, 0.4),
    ];
}
