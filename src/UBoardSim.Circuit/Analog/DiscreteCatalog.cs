// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Circuit.Analog;

/// <summary>What a discrete semiconductor is, which decides how the simulator builds it.</summary>
public enum DiscreteKind { Diode, Zener, Npn, Pnp, Nmos, Pmos, Bridge, Scr }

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

    /// <summary>A MOSFET's curves; null for every other part.</summary>
    public MosfetCurves? Mosfet { get; init; }

    /// <summary>A part with three or more leads in a row (a transistor, MOSFET, SCR, or bridge), not two flexible
    /// leads.</summary>
    public bool IsTransistor => DiscreteKind.Diode != Kind && DiscreteKind.Zener != Kind;
}

/// <summary>
/// A MOSFET's typical curves, with a P-channel one's voltages and currents as magnitudes: its gate threshold; its drain current in
/// saturation and its on resistance at gate-source voltages; and its body diode.
/// </summary>
public sealed record MosfetCurves(double ThresholdVolts, (double GateVolts, double Amps)[] Saturation, (double GateVolts, double Ohms)[] OnResistance,
    double BodyDiodeVolts, double BodyDiodeOhms)
{
    /// <summary>The square law from the threshold to the first point, then straight lines, the last of which goes on.</summary>
    public double SaturationAmps(double gateVolts)
    {
        var (firstVolts, firstAmps) = Saturation[0];
        if (firstVolts >= gateVolts)
        {
            double share = Math.Max(0, gateVolts - ThresholdVolts) / (firstVolts - ThresholdVolts);
            return firstAmps * share * share;
        }
        int step = 1;
        while (Saturation.Length - 1 > step && Saturation[step].GateVolts < gateVolts) ++step;
        var (lowVolts, lowAmps) = Saturation[step - 1];
        var (highVolts, highAmps) = Saturation[step];
        return lowAmps + (gateVolts - lowVolts) / (highVolts - lowVolts) * (highAmps - lowAmps);
    }

    /// <summary>The channel's conductance at small drain voltages: none at the threshold, then straight lines through the typical on
    /// resistances; past the last, it stays.</summary>
    public double Siemens(double gateVolts)
    {
        double volts = ThresholdVolts, siemens = 0;
        if (volts >= gateVolts) return 0;
        foreach (var (nextVolts, ohms) in OnResistance)
        {
            if (nextVolts >= gateVolts) return siemens + (gateVolts - volts) / (nextVolts - volts) * (1 / ohms - siemens);
            (volts, siemens) = (nextVolts, 1 / ohms);
        }
        return siemens;
    }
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
    private static DiscreteSpec Zener(string marking, double volts, double testAmps, double ohms, string watts = "1 W",
        double forwardOhms = 2.5) =>
        new(marking.ToLowerInvariant(), marking, $"{marking} {volts} V zener, {watts}", DiscreteKind.Zener, ["A", "K"])
        {
            ForwardVolts = 0.7, OnOhms = forwardOhms, ZenerKneeVolts = volts - testAmps * ohms, ZenerOhms = ohms,
        };

    /// <summary>A transistor whose collector reaches <paramref name="saturationVolts"/> (the datasheet's maximum
    /// VCE(sat)) at the datasheet's test current <paramref name="testAmps"/>, through 0.1 Ω.</summary>
    private static DiscreteSpec Transistor(string marking, string title, bool pnp, double beta, double baseEmitterVolts,
        double baseOhms, double saturationVolts, double testAmps, string[]? pins = null) =>
        new(marking.ToLowerInvariant(), marking, title, pnp ? DiscreteKind.Pnp : DiscreteKind.Npn, pins ?? ["E", "B", "C"])
        {
            Beta = beta, BaseEmitterVolts = baseEmitterVolts, BaseOhms = baseOhms,
            SaturationVolts = saturationVolts - testAmps * Electrical.Bjt.DefaultSaturationOhms,
        };

    private static readonly string[] BaseCollectorEmitter = ["B", "C", "E"];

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
        // Within the datasheet's limits at 10 mA (0.66 to 0.74 V), 100 mA (0.82 to 0.92 V), and 200 mA (0.87 to 1.0 V).
        Diode("1N4150", "1N4150 switching diode", 0.68, 1.5),
        // 1.0 V at 3 A, onsemi's maximum (others give 1.2 V).
        Diode("1N5404", "1N5404 rectifier, 3 A, 400 V", 0.7, 0.1),
        Diode("1N5408", "1N5408 rectifier, 3 A, 1000 V", 0.7, 0.1),
        // The 1N746A series: 5.1 V at 20 mA with up to 17 Ω; forward, 1.5 V at 200 mA.
        Zener("1N751A", 5.1, 0.02, 17, "500 mW", 4),
        Zener("1N4733A", 5.1, 0.049, 7),
        Zener("1N4735A", 6.2, 0.041, 2),
        Zener("1N4742A", 12, 0.021, 9),
        // Beta: the middle of the datasheet's hFE range where it gives one, else its minimum. The base-emitter
        // voltage within the datasheet's VBE(sat) or VBE(on) limits at its test current. Leads E, B, C left to right
        // with the flat face toward you, unless the part lists others (the TO-220 parts are B, C, E).
        Transistor("2N3904", "2N3904 NPN transistor, TO-92", false, 200, 0.65, 100, 0.2, 0.01),
        Transistor("2N3906", "2N3906 PNP transistor, TO-92", true, 200, 0.65, 100, 0.25, 0.01),
        Transistor("PN2222A", "PN2222A NPN transistor, TO-92", false, 200, 0.6, 10, 0.3, 0.15),
        Transistor("2N2222A", "2N2222A NPN transistor, TO-18 metal can", false, 200, 0.6, 10, 0.3, 0.15),
        Transistor("PN2907A", "PN2907A PNP transistor, TO-92", true, 200, 0.6, 10, 0.4, 0.15),
        Transistor("2N2907A", "2N2907A PNP transistor, TO-18 metal can", true, 200, 0.6, 10, 0.4, 0.15),
        Transistor("2N4401", "2N4401 NPN transistor, TO-92", false, 200, 0.65, 10, 0.4, 0.15),
        Transistor("2N4403", "2N4403 PNP transistor, TO-92", true, 200, 0.65, 10, 0.4, 0.15),
        Transistor("2N5401", "2N5401 PNP high-voltage transistor, TO-92", true, 150, 0.65, 100, 0.2, 0.01),
        Transistor("BC547C", "BC547C NPN transistor, TO-92", false, 520, 0.6, 200, 0.25, 0.01, ["C", "B", "E"]),
        Transistor("MPSA06", "MPSA06 NPN transistor, TO-92", false, 100, 0.65, 10, 0.25, 0.1),
        Transistor("MPSA13", "MPSA13 NPN Darlington, TO-92", false, 10000, 1.3, 1000, 1.5, 0.1),
        Transistor("2N3053", "2N3053 NPN transistor, TO-39 metal can", false, 150, 0.65, 10, 1.4, 0.15),
        Transistor("MJE3055T", "MJE3055T NPN power transistor, TO-220", false, 45, 0.7, 1, 1.1, 4, BaseCollectorEmitter),
        Transistor("TIP31A", "TIP31A NPN power transistor, TO-220", false, 25, 0.7, 1, 1.2, 3, BaseCollectorEmitter),
        Transistor("TIP32A", "TIP32A PNP power transistor, TO-220", true, 25, 0.7, 1, 1.2, 3, BaseCollectorEmitter),
        Transistor("TIP102", "TIP102 NPN Darlington, TO-220", false, 1000, 1.2, 10, 2.0, 3, BaseCollectorEmitter),
        Transistor("TIP120", "TIP120 NPN Darlington, TO-220", false, 1000, 1.2, 10, 2.0, 3, BaseCollectorEmitter),
        new("2n7000", "2N7000", "2N7000 N-channel MOSFET, TO-92", DiscreteKind.Nmos, ["S", "G", "D"])
        {
            // The typical threshold; the drain current in saturation, read from onsemi's data sheet, figure 1, at a VDS of 5 V (from 8 V
            // up the figure ends before the current levels off: the last step goes on); the typical on resistances; and the body
            // diode, a straight line through 0.68 V at 10 mA and 0.77 V at 100 mA (figure 8; at 1 mA it gives 0.05 V too much).
            Mosfet = new(2.1, [(3, 0.075), (4, 0.40), (5, 0.82), (6, 1.27), (7, 1.70)], [(4.5, 1.8), (10, 1.2)], 0.67, 1),
        },
        // Diodes Incorporated's data sheet, typical values at 25 °C: the threshold, figure 2, the on resistances, and figure 8. As a MOSFET that
        // joins a battery to a load has it: D at the battery, S at the load, and G at the other supply.
        new("dmg3415u", "DMG3415U", "DMG3415U P-channel MOSFET (SOT-23, virtual leads)", DiscreteKind.Pmos, ["G", "S", "D"])
        {
            Mosfet = new(0.55, [(1, 0.5), (1.25, 2.8), (1.5, 6.8), (2, 15.5)], [(1.8, 0.051), (2.5, 0.040), (4.5, 0.031)], 0.55, 0.08),
        },
        // Each of the four diodes 1.0 V at 1 A, the datasheet's maximum per diode. Leads +, ~, ~, − left to right.
        new("kbp02m", "KBP02M", "KBP02M bridge rectifier, 1.5 A, 200 V", DiscreteKind.Bridge, ["+", "AC1", "AC2", "-"])
        {
            ForwardVolts = 0.7, OnOhms = 0.3,
        },
        // Leads K, A, G (TO-225, the metal back toward you). The gate is a 0.55 V junction behind 1 kΩ to K. It fires
        // at the datasheet's typical gate current (15 µA) and stays on until its current falls below the typical
        // holding current (0.19 mA); on, it is 1.0 V plus 0.3 Ω, 2.2 V at 4 A (the datasheet's maximum).
        new("c106b1", "C106B1", "C106B1 sensitive-gate SCR, 4 A, 200 V", DiscreteKind.Scr, ["K", "A", "G"])
        {
            ForwardVolts = 1.0, OnOhms = 0.3,
        },
    ];
}
