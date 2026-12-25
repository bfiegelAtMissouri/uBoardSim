// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Circuit.Analog;

/// <summary>What an analog part is inside, which decides how the simulator builds it.</summary>
public enum AnalogKind { Timer555, Comparator, OpAmp, DarlingtonArray, Regulator, AdjustableRegulator, Reference, AudioAmplifier, LineInterface, Monostable, PhaseLockedLoop, NortonAmplifier }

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

    /// <summary>How far a fixed regulator's input must be above its output.</summary>
    public double DropoutVolts { get; init; } = Simulation.CircuitSimulation.RegulatorDropoutVolts;

    /// <summary>An adjustable regulator's typical ADJ pin current, out of the pin for the LM317 and into it for the
    /// LM337.</summary>
    public double AdjustAmps { get; init; }

    /// <summary>An adjustable regulator's minimum load current: it passes no less, so a lighter load lets OUT drift toward IN.</summary>
    public double MinimumLoadAmps { get; init; }

    /// <summary>An adjustable regulator's current limit up to 15 V from IN to OUT, and at <see cref="FarVolts"/>.</summary>
    public double LimitAmps { get; init; }

    public double FarLimitAmps { get; init; }

    public double FarVolts { get; init; }

    /// <summary>A monostable's pulse width over its timing resistance times its timing capacitance.</summary>
    public double PulseConstant { get; init; }

    /// <summary>A monostable that restarts its pulse on a trigger during the pulse.</summary>
    public bool Retriggerable { get; init; }

    /// <summary>A 74LS monostable that a rising CLR triggers while A is low and B high.</summary>
    public bool ClearTriggers { get; init; }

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

        new("lm3900", "LM3900", "LM3900 quad Norton (current-differencing) amplifier", AnalogKind.NortonAmplifier,
            ["1IN+", "2IN+", "2IN-", "2OUT", "1OUT", "1IN-", "GND", "3IN-", "3OUT", "4OUT", "4IN-", "4IN+", "3IN+", "VCC"])
        {
            Units = [.. Enumerable.Range(1, 4).Select(i => Unit(("+", $"{i}IN+"), ("-", $"{i}IN-"), ("OUT", $"{i}OUT")))],
        },

        // Audio amplifier: the datasheet's internal resistors set the gain.
        new("lm386", "LM386", "LM386 low-voltage audio power amplifier", AnalogKind.AudioAmplifier,
            ["GAIN1", "-IN", "+IN", "GND", "VOUT", "VS", "BYPASS", "GAIN8"]) { Supply = "VS" },

        // EIA-232 line drivers and receivers. A driver unit's inputs are "A" (and "B": a NAND) and its output "Y"; a
        // receiver unit's input is "RIN" and its output "ROUT".
        new("mc1488", "MC1488", "MC1488 quad EIA-232 line driver", AnalogKind.LineInterface,
            ["VCC-", "1A", "1Y", "2A", "2B", "2Y", "GND", "3Y", "3A", "3B", "4Y", "4A", "4B", "VCC+"])
        {
            Units =
            [
                Unit(("A", "1A"), ("Y", "1Y")), Unit(("A", "2A"), ("B", "2B"), ("Y", "2Y")),
                Unit(("A", "3A"), ("B", "3B"), ("Y", "3Y")), Unit(("A", "4A"), ("B", "4B"), ("Y", "4Y")),
            ],
            Supply = "VCC+", Ground = "VCC-",
        },
        new("mc1489", "MC1489", "MC1489 quad EIA-232 line receiver", AnalogKind.LineInterface,
            ["1A", "1RC", "1Y", "2A", "2RC", "2Y", "GND", "3Y", "3RC", "3A", "4Y", "4RC", "4A", "VCC"])
        {
            Units = [.. Enumerable.Range(1, 4).Select(i => Unit(("RIN", $"{i}A"), ("ROUT", $"{i}Y")))],
        },
        new("max232", "MAX232", "MAX232 dual EIA-232 driver and receiver", AnalogKind.LineInterface,
            ["C1+", "VS+", "C1-", "C2+", "C2-", "VS-", "T2OUT", "R2IN", "R2OUT", "T2IN", "T1IN", "R1OUT", "R1IN", "T1OUT", "GND", "VCC"])
        {
            Units =
            [
                Unit(("A", "T1IN"), ("Y", "T1OUT")), Unit(("A", "T2IN"), ("Y", "T2OUT")),
                Unit(("RIN", "R1IN"), ("ROUT", "R1OUT")), Unit(("RIN", "R2IN"), ("ROUT", "R2OUT")),
            ],
        },

        // Monostables. A unit's roles: trigger inputs "A" and "A2" (active low), "B" and "B2" (active high), "CLR"
        // (active low), or for the CD4538B "+TR", "-TR", and "CLR"; outputs "Q" and "QN"; the timing capacitor between
        // "CEXT" and "RC", the timing resistor from "RC" to the supply, and the LS122's internal resistor from "RINT".
        new("74ls123", "74LS123", "74LS123 dual retriggerable monostable", AnalogKind.Monostable,
            ["1A", "1B", "~1CLR", "~1Q", "2Q", "2CEXT", "2REXT/CEXT", "GND", "2A", "2B", "~2CLR", "~2Q", "1Q", "1CEXT", "1REXT/CEXT", "VCC"])
        {
            Units = [.. new[] { 1, 2 }.Select(i => Unit(("A", $"{i}A"), ("B", $"{i}B"), ("CLR", $"~{i}CLR"), ("Q", $"{i}Q"),
                ("QN", $"~{i}Q"), ("CEXT", $"{i}CEXT"), ("RC", $"{i}REXT/CEXT")))],
            PulseConstant = 0.45, Retriggerable = true, ClearTriggers = true,
        },
        new("74ls221", "74LS221", "74LS221 dual monostable with Schmitt-trigger input", AnalogKind.Monostable,
            ["1A", "1B", "~1CLR", "~1Q", "2Q", "2CEXT", "2REXT/CEXT", "GND", "2A", "2B", "~2CLR", "~2Q", "1Q", "1CEXT", "1REXT/CEXT", "VCC"])
        {
            Units = [.. new[] { 1, 2 }.Select(i => Unit(("A", $"{i}A"), ("B", $"{i}B"), ("CLR", $"~{i}CLR"), ("Q", $"{i}Q"),
                ("QN", $"~{i}Q"), ("CEXT", $"{i}CEXT"), ("RC", $"{i}REXT/CEXT")))],
            PulseConstant = Math.Log(2),
        },
        new("74ls122", "74LS122", "74LS122 retriggerable monostable", AnalogKind.Monostable,
            ["A1", "A2", "B1", "B2", "~CLR", "~Q", "GND", "Q", "RINT", "NC1", "CEXT", "NC2", "REXT/CEXT", "VCC"])
        {
            Units = [Unit(("A", "A1"), ("A2", "A2"), ("B", "B1"), ("B2", "B2"), ("CLR", "~CLR"), ("Q", "Q"), ("QN", "~Q"),
                ("CEXT", "CEXT"), ("RC", "REXT/CEXT"), ("RINT", "RINT"))],
            PulseConstant = 0.45, Retriggerable = true, ClearTriggers = true,
        },
        new("cd4538", "CD4538B", "CD4538B dual precision monostable", AnalogKind.Monostable,
            ["CX1", "RXCX1", "~CD1", "+TR1", "-TR1", "Q1", "~Q1", "VSS", "~Q2", "Q2", "-TR2", "+TR2", "~CD2", "RXCX2", "CX2", "VDD"])
        {
            Units = [.. new[] { 1, 2 }.Select(i => Unit(("+TR", $"+TR{i}"), ("-TR", $"-TR{i}"), ("CLR", $"~CD{i}"), ("Q", $"Q{i}"),
                ("QN", $"~Q{i}"), ("CEXT", $"CX{i}"), ("RC", $"RXCX{i}")))],
            Supply = "VDD", Ground = "VSS", PulseConstant = 1, Retriggerable = true,
        },

        new("cd4046", "CD4046B", "CD4046B phase-locked loop", AnalogKind.PhaseLockedLoop,
            ["PP", "PC1OUT", "COMPIN", "VCOOUT", "INH", "C1A", "C1B", "VSS", "VCOIN", "SFOUT", "R1", "R2", "PC2OUT", "SIGIN", "ZENER", "VDD"])
        {
            Supply = "VDD", Ground = "VSS",
        },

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

        // A low-dropout regulator for 3.3 V chips on a 5 V supply: 1.1 V typical dropout at 800 mA (ST's data sheet). Leads left to
        // right with the marking toward you.
        new("reg-ld1117v33", "LD1117V33", "LD1117V33 3.3 V low-dropout regulator", AnalogKind.Regulator, ["GND", "OUT", "IN"])
        {
            RegulatorVolts = 3.3, DropoutVolts = 1.1, InLine = true, Supply = "IN",
        },

        // Adjustable regulators: OUT held the typical reference voltage from ADJ, with the typical ADJ pin current.
        // The current limits and minimum load currents are TI's typical values: of the LM317LZ's chips, the one that has them at
        // 35 V too. Leads left to right with the marking toward you, as TI and onsemi number them (ST's TO-92 LM317LZ differs).
        new("lm317t", "LM317T", "LM317T adjustable regulator, 1.5 A, TO-220", AnalogKind.AdjustableRegulator,
            ["ADJ", "OUT", "IN"])
        {
            RegulatorVolts = 1.25, AdjustAmps = 50e-6, MinimumLoadAmps = 3.5e-3, LimitAmps = 2.2, FarLimitAmps = 0.4, FarVolts = 40,
            InLine = true,
        },
        new("lm317lz", "LM317LZ", "LM317LZ adjustable regulator, 100 mA, TO-92", AnalogKind.AdjustableRegulator,
            ["ADJ", "OUT", "IN"])
        {
            RegulatorVolts = 1.25, AdjustAmps = 50e-6, MinimumLoadAmps = 1.5e-3, LimitAmps = 0.2, FarLimitAmps = 0.2, FarVolts = 35,
            InLine = true,
        },
        new("lm337t", "LM337T", "LM337T adjustable negative regulator, 1.5 A, TO-220", AnalogKind.AdjustableRegulator,
            ["ADJ", "IN", "OUT"])
        {
            RegulatorVolts = -1.25, AdjustAmps = 65e-6, MinimumLoadAmps = 1.5e-3, LimitAmps = 2.2, FarLimitAmps = 0.4, FarVolts = 40,
            InLine = true,
        },

        // A 2.5 V shunt reference: 2.490 V at 1 mA with 0.2 Ω (typical). Leads ADJ, +, − as ST draws them.
        new("lm336-2.5", "LM336Z-2.5", "LM336Z-2.5 2.5 V reference diode, TO-92", AnalogKind.Reference,
            ["ADJ", "+", "-"]) { RegulatorVolts = 2.490, ReferenceOhms = 0.2, InLine = true },
    ];
}
