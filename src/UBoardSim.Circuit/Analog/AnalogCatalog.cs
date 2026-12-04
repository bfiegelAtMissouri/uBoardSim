// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Circuit.Analog;

/// <summary>What an analog part is inside, which decides how the simulator builds it.</summary>
public enum AnalogKind { Timer555, Comparator, OpAmp, DarlingtonArray, Regulator, AdjustableRegulator, Reference }

/// <summary>
/// An analog IC: its pins in package order and its kind. Op-amps carry how close their output gets to each supply
/// rail (<see cref="LowHeadroom"/> above V−, <see cref="HighHeadroom"/> below V+); regulators their output voltage.
/// </summary>
public sealed record AnalogSpec(string Type, string Marking, string Title, AnalogKind Kind, IReadOnlyList<string> Pins)
{
    /// <summary>Each unit: its pins by role (for an op-amp "+", "-", "OUT"; for a 555 "THR", "TRIG", and so on).</summary>
    public IReadOnlyList<IReadOnlyDictionary<string, string>> Units { get; init; } = [];

    public string Supply { get; init; } = "VCC";

    public string Ground { get; init; } = "GND";

    public double LowHeadroom { get; init; }

    public double HighHeadroom { get; init; }

    /// <summary>A CMOS part (the LMC555): outputs reach the rails.</summary>
    public bool Cmos { get; init; }

    /// <summary>A regulator's output voltage (negative for the 79xx); an adjustable regulator's reference voltage
    /// from ADJ to OUT (negative for the LM337); a voltage reference's breakdown voltage.</summary>
    public double RegulatorVolts { get; init; }

    /// <summary>An adjustable regulator's typical ADJ pin current, out of the pin for the LM317 and into it for the
    /// LM337.</summary>
    public double AdjustAmps { get; init; }

    /// <summary>A voltage reference's dynamic impedance, in ohms.</summary>
    public double ReferenceOhms { get; init; }

    /// <summary>A three-lead package in a row (TO-220 or TO-92) rather than a DIP.</summary>
    public bool InLine { get; init; }
}

/// <summary>The analog ICs of the lab's linear cabinet that the simulator models.</summary>
public static class AnalogCatalog
{
    private static List<AnalogSpec>? all;

    public static IReadOnlyList<AnalogSpec> All => all ??= Build();

    public static bool IsAnalog(string type) => All.Any(spec => spec.Type == type);

    public static AnalogSpec Spec(string type) => All.First(spec => spec.Type == type);

    private static Dictionary<string, string> Unit(params (string Role, string Pin)[] pins) =>
        pins.ToDictionary(pin => pin.Role, pin => pin.Pin);

    private static AnalogSpec SingleOpAmp(string type, string marking, string title, double low, double high) =>
        new(type, marking, title, AnalogKind.OpAmp, ["OFFSET N1", "IN-", "IN+", "V-", "OFFSET N2", "OUT", "V+", "NC"])
        {
            Units = [Unit(("+", "IN+"), ("-", "IN-"), ("OUT", "OUT"))], Supply = "V+", Ground = "V-",
            LowHeadroom = low, HighHeadroom = high,
        };

    private static AnalogSpec DualOpAmp(string type, string marking, string title, double low, double high) =>
        new(type, marking, title, AnalogKind.OpAmp, ["1OUT", "1IN-", "1IN+", "V-", "2IN+", "2IN-", "2OUT", "V+"])
        {
            Units = [Unit(("+", "1IN+"), ("-", "1IN-"), ("OUT", "1OUT")), Unit(("+", "2IN+"), ("-", "2IN-"), ("OUT", "2OUT"))],
            Supply = "V+", Ground = "V-", LowHeadroom = low, HighHeadroom = high,
        };

    private static AnalogSpec QuadOpAmp(string type, string marking, string title, double low, double high) =>
        new(type, marking, title, AnalogKind.OpAmp,
            ["1OUT", "1IN-", "1IN+", "V+", "2IN+", "2IN-", "2OUT", "3OUT", "3IN-", "3IN+", "V-", "4IN+", "4IN-", "4OUT"])
        {
            Units = [.. Enumerable.Range(1, 4).Select(i => Unit(("+", $"{i}IN+"), ("-", $"{i}IN-"), ("OUT", $"{i}OUT")))],
            Supply = "V+", Ground = "V-", LowHeadroom = low, HighHeadroom = high,
        };

    private static AnalogSpec Regulator(string marking, double volts, bool to92) =>
        new($"reg-{marking.ToLowerInvariant()}", marking,
            $"{marking} {Math.Abs(volts)} V {(0 < volts ? "positive" : "negative")} regulator{(to92 ? ", TO-92" : "")}",
            AnalogKind.Regulator,
            0 > volts ? ["GND", "IN", "OUT"] : to92 ? ["OUT", "GND", "IN"] : ["IN", "GND", "OUT"])
        {
            RegulatorVolts = volts, InLine = true, Supply = "IN",
        };

    private static Dictionary<string, string> Timer(string suffix) =>
        Unit(("THR", $"THR{suffix}"), ("TRIG", $"TRIG{suffix}"), ("CV", $"CV{suffix}"), ("RESET", $"RESET{suffix}"),
            ("OUT", $"OUT{suffix}"), ("DIS", $"DIS{suffix}"));

    private static List<AnalogSpec> Build() =>
    [
        // Timers.
        new("ne555", "NE555", "NE555 timer", AnalogKind.Timer555, ["GND", "TRIG", "OUT", "RESET", "CV", "THR", "DIS", "VCC"])
        {
            Units = [Timer("")],
        },
        new("lmc555", "LMC555", "LMC555 CMOS timer", AnalogKind.Timer555,
            ["GND", "TRIG", "OUT", "RESET", "CV", "THR", "DIS", "VCC"]) { Units = [Timer("")], Cmos = true },
        new("ne556", "NE556", "NE556 dual timer", AnalogKind.Timer555,
            ["DIS1", "THR1", "CV1", "RESET1", "OUT1", "TRIG1", "GND", "TRIG2", "OUT2", "RESET2", "CV2", "THR2", "DIS2", "VCC"])
        {
            Units = [Timer("1"), Timer("2")],
        },

        // Comparators: open-collector outputs.
        new("lm311", "LM311", "LM311 comparator", AnalogKind.Comparator,
            ["EMIT", "IN+", "IN-", "V-", "BAL", "BAL/STB", "OUT", "V+"])
        {
            Units = [Unit(("+", "IN+"), ("-", "IN-"), ("OUT", "OUT"))], Supply = "V+", Ground = "EMIT",
        },
        new("lm393", "LM393", "LM393 dual comparator", AnalogKind.Comparator,
            ["1OUT", "1IN-", "1IN+", "GND", "2IN+", "2IN-", "2OUT", "VCC"])
        {
            Units = [Unit(("+", "1IN+"), ("-", "1IN-"), ("OUT", "1OUT")), Unit(("+", "2IN+"), ("-", "2IN-"), ("OUT", "2OUT"))],
        },
        new("lm339", "LM339", "LM339 quad comparator", AnalogKind.Comparator,
            ["2OUT", "1OUT", "VCC", "1IN-", "1IN+", "2IN-", "2IN+", "3IN-", "3IN+", "4IN-", "4IN+", "GND", "4OUT", "3OUT"])
        {
            Units = [.. Enumerable.Range(1, 4).Select(i => Unit(("+", $"{i}IN+"), ("-", $"{i}IN-"), ("OUT", $"{i}OUT")))],
        },

        // Op-amps: output swing from each rail, from the datasheets' typical output voltage swing.
        SingleOpAmp("ua741", "UA741", "UA741 op-amp", 1.5, 1.5),
        SingleOpAmp("tl081", "TL081", "TL081 JFET-input op-amp", 1.5, 1.5),
        DualOpAmp("mc1458", "MC1458", "MC1458 dual op-amp", 1.5, 1.5),
        DualOpAmp("lm358", "LM358", "LM358 dual op-amp, single supply", 0.02, 1.5),
        DualOpAmp("lf353", "LF353", "LF353 dual JFET-input op-amp", 1.5, 1.5),
        DualOpAmp("tl072", "TL072", "TL072 dual low-noise JFET-input op-amp", 1.5, 1.5),
        DualOpAmp("tl082", "TL082", "TL082 dual JFET-input op-amp", 1.5, 1.5),
        DualOpAmp("ne5532", "NE5532", "NE5532 dual low-noise op-amp", 2, 2),
        QuadOpAmp("lm324", "LM324", "LM324 quad op-amp, single supply", 0.02, 1.5),
        QuadOpAmp("tl074", "TL074", "TL074 quad low-noise JFET-input op-amp", 1.5, 1.5),
        QuadOpAmp("tl084", "TL084", "TL084 quad JFET-input op-amp", 1.5, 1.5),

        // Darlington arrays: input high sinks the output; clamp diodes to COM.
        new("uln2003", "ULN2003A", "ULN2003A 7-channel Darlington driver", AnalogKind.DarlingtonArray,
            [.. Enumerable.Range(1, 7).Select(i => $"{i}B"), "E", "COM", .. Enumerable.Range(1, 7).Reverse().Select(i => $"{i}C")])
        {
            Units = [.. Enumerable.Range(1, 7).Select(i => Unit(("B", $"{i}B"), ("C", $"{i}C")))], Supply = "COM", Ground = "E",
        },
        new("uln2803", "ULN2803A", "ULN2803A 8-channel Darlington driver", AnalogKind.DarlingtonArray,
            [.. Enumerable.Range(1, 8).Select(i => $"{i}B"), "E", "COM", .. Enumerable.Range(1, 8).Reverse().Select(i => $"{i}C")])
        {
            Units = [.. Enumerable.Range(1, 8).Select(i => Unit(("B", $"{i}B"), ("C", $"{i}C")))], Supply = "COM", Ground = "E",
        },

        // Regulators.
        Regulator("7805", 5, false), Regulator("7806", 6, false), Regulator("7808", 8, false),
        Regulator("7812", 12, false), Regulator("7815", 15, false), Regulator("7824", 24, false),
        Regulator("78L05", 5, true), Regulator("78L12", 12, true),
        Regulator("7905", -5, false), Regulator("7912", -12, false), Regulator("7915", -15, false),

        // Adjustable regulators: OUT held the typical reference voltage from ADJ, with the typical ADJ pin current.
        // Leads left to right with the marking toward you, as TI and onsemi number them (ST's TO-92 LM317LZ differs).
        new("lm317t", "LM317T", "LM317T adjustable regulator, 1.5 A, TO-220", AnalogKind.AdjustableRegulator,
            ["ADJ", "OUT", "IN"]) { RegulatorVolts = 1.25, AdjustAmps = 50e-6, InLine = true },
        new("lm317lz", "LM317LZ", "LM317LZ adjustable regulator, 100 mA, TO-92", AnalogKind.AdjustableRegulator,
            ["ADJ", "OUT", "IN"]) { RegulatorVolts = 1.25, AdjustAmps = 50e-6, InLine = true },
        new("lm337t", "LM337T", "LM337T adjustable negative regulator, 1.5 A, TO-220", AnalogKind.AdjustableRegulator,
            ["ADJ", "IN", "OUT"]) { RegulatorVolts = -1.25, AdjustAmps = 65e-6, InLine = true },

        // A 2.5 V shunt reference: 2.490 V at 1 mA with 0.2 Ω (typical). Leads ADJ, +, − as ST draws them; ADJ is
        // left unmodeled.
        new("lm336-2.5", "LM336Z-2.5", "LM336Z-2.5 2.5 V reference diode, TO-92", AnalogKind.Reference,
            ["ADJ", "+", "-"]) { RegulatorVolts = 2.490, ReferenceOhms = 0.2, InLine = true },
    ];
}
