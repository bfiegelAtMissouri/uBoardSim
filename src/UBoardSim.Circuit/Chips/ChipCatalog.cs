// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Circuit.Chips;

public enum ChipFamily
{
    /// <summary>74LS low-power Schottky TTL at VCC = 5 V.</summary>
    Ttl,

    /// <summary>CD4000B-series CMOS, supplied by VDD and VSS.</summary>
    Cmos,

    /// <summary>74HC high-speed CMOS, and parts built like it, at VCC = 2 to 6 V.</summary>
    Hc,
}

/// <summary>
/// A logic chip in the catalog: its pins in package order (pin 1 first), its family, which pins it drives, and its
/// behavior. Pin names follow the datasheet, with ~ marking an active-low pin (~1CLR) and NC1, NC2 for pins with no
/// connection. Analog switches join pin pairs through <see cref="SwitchOhms"/> while closed.
/// </summary>
public sealed record ChipSpec(string Type, string Marking, string Title, ChipFamily Family, IReadOnlyList<string> Pins,
    IReadOnlyList<string> Outputs, Func<LogicChip> Create)
{
    public bool OpenCollector { get; init; }

    /// <summary>The outputs that are open-drain when only some are (the NLSF595's QA to QH); null for all or none, by
    /// <see cref="OpenCollector"/>.</summary>
    public IReadOnlyList<string>? OpenDrainPins { get; init; }

    public bool IsOpenDrain(string pin) => OpenDrainPins?.Contains(pin) ?? OpenCollector;

    public IReadOnlyList<(string A, string B)> Switches { get; init; } = [];

    /// <summary>A closed switch's typical resistance with 5, 10, and 15 V from VSS (or VEE, on a chip that has it) to
    /// VDD.</summary>
    public (double At5V, double At10V, double At15V) SwitchOhms { get; init; }

    /// <summary>A closed switch's resistance at a supply: its conductance follows a straight line between the data
    /// sheet's supplies. Below 5 V the line goes on, which no data sheet confirms.</summary>
    public double ClosedOhms(double supplyVolts)
    {
        double low = 1 / SwitchOhms.At5V, middle = 1 / SwitchOhms.At10V, high = 1 / SwitchOhms.At15V;
        double siemens = 10 > supplyVolts
            ? low + (middle - low) * (supplyVolts - 5) / 5
            : middle + (high - middle) * (Math.Min(supplyVolts, 15) - 10) / 5;
        return 1 / Math.Max(siemens, 1e-5);
    }

    /// <summary>What a high output is at a supply, as volts below the supply behind a resistance, for a chip whose
    /// outputs are not its family's; null for the family's.</summary>
    public Func<double, (double DropVolts, double Ohms)>? HighOutput { get; init; }

    /// <summary>Whether the output pins are also read, as a bus transceiver's are (each side is an input or an output by
    /// direction).</summary>
    public bool Bidirectional { get; init; }

    public string Supply => ChipFamily.Cmos == Family ? "VDD" : "VCC";

    public string Ground => ChipFamily.Cmos == Family ? "VSS" : "GND";

    /// <summary>The pins the chip reads: all but the supplies, unconnected pins, analog switch terminals, and (unless
    /// <see cref="Bidirectional"/>) outputs.</summary>
    public IReadOnlyList<string> Inputs => Pins.Where(pin => pin != Supply && pin != Ground && "VEE" != pin &&
        !pin.StartsWith("NC", StringComparison.Ordinal) && !Switches.Any(pair => pair.A == pin || pair.B == pin) &&
        (Bidirectional || !Outputs.Contains(pin))).ToList();
}

/// <summary>The logic chips of the lab's 74LS and CD4000 drawers that the simulator models.</summary>
public static class ChipCatalog
{
    private static List<ChipSpec>? all;

    public static IReadOnlyList<ChipSpec> All => all ??= Build();

    private static ChipSpec? Find(string type) => All.FirstOrDefault(spec => spec.Type == type);

    public static bool IsChip(string type) => null != Find(type);

    public static ChipSpec Spec(string type) => Find(type) ?? throw new ArgumentException($"No chip {type}.", nameof(type));

    private static ChipSpec Gates(string type, string title, ChipFamily family, string[] pins,
        (string Output, string[] Inputs)[] gates, GateKind kind) =>
        new(type, Marking(type), title, family, pins, gates.Select(gate => gate.Output).ToList(),
            () => new Gates(gates.Select(gate => (gate.Output, gate.Inputs, kind)).ToList()));

    private static string Marking(string type) => type.ToUpperInvariant();

    // The 74LS00 pinout, shared by the 08, 32, and 86.
    private static readonly string[] Quad2Ttl = ["1A", "1B", "1Y", "2A", "2B", "2Y", "GND", "3Y", "3A", "3B", "4Y", "4A", "4B", "VCC"];
    private static readonly (string, string[])[] Quad2TtlGates =
        [("1Y", ["1A", "1B"]), ("2Y", ["2A", "2B"]), ("3Y", ["3A", "3B"]), ("4Y", ["4A", "4B"])];

    // The 74LS04 pinout, shared by the 05 and 14.
    private static readonly string[] HexTtl = ["1A", "1Y", "2A", "2Y", "3A", "3Y", "GND", "4Y", "4A", "5Y", "5A", "6Y", "6A", "VCC"];
    private static readonly (string, string[])[] HexTtlGates =
        [("1Y", ["1A"]), ("2Y", ["2A"]), ("3Y", ["3A"]), ("4Y", ["4A"]), ("5Y", ["5A"]), ("6Y", ["6A"])];

    // The CD4001B pinout, shared by the 4011, 4070, 4071, 4081, and 4093: J = A, B; K = C, D; L = E, F; M = G, H.
    private static readonly string[] Quad2Cmos = ["A", "B", "J", "K", "C", "D", "VSS", "E", "F", "L", "M", "G", "H", "VDD"];
    private static readonly (string, string[])[] Quad2CmosGates =
        [("J", ["A", "B"]), ("K", ["C", "D"]), ("L", ["E", "F"]), ("M", ["G", "H"])];

    // The CD4069UB pinout, shared by the CD40106B: G = not A, and so on.
    private static readonly string[] HexCmos = ["A", "G", "B", "H", "C", "I", "VSS", "J", "D", "K", "E", "L", "F", "VDD"];
    private static readonly (string, string[])[] HexCmosGates =
        [("G", ["A"]), ("H", ["B"]), ("I", ["C"]), ("J", ["D"]), ("K", ["E"]), ("L", ["F"])];

    private static List<ChipSpec> Build()
    {
        var ttl = ChipFamily.Ttl;
        var cmos = ChipFamily.Cmos;
        string[] triple3 = ["1A", "1B", "2A", "2B", "2C", "2Y", "GND", "3Y", "3A", "3B", "3C", "1Y", "1C", "VCC"];
        (string, string[])[] triple3Gates = [("1Y", ["1A", "1B", "1C"]), ("2Y", ["2A", "2B", "2C"]), ("3Y", ["3A", "3B", "3C"])];
        var chips = new List<ChipSpec>
        {
            // 74LS gates.
            Gates("74ls00", "74LS00 quad 2-input NAND", ttl, Quad2Ttl, Quad2TtlGates, GateKind.Nand),
            Gates("74ls02", "74LS02 quad 2-input NOR", ttl,
                ["1Y", "1A", "1B", "2Y", "2A", "2B", "GND", "3A", "3B", "3Y", "4A", "4B", "4Y", "VCC"],
                [("1Y", ["1A", "1B"]), ("2Y", ["2A", "2B"]), ("3Y", ["3A", "3B"]), ("4Y", ["4A", "4B"])], GateKind.Nor),
            Gates("74ls04", "74LS04 hex inverter", ttl, HexTtl, HexTtlGates, GateKind.Not),
            Gates("74ls05", "74LS05 hex inverter, open collector", ttl, HexTtl, HexTtlGates, GateKind.Not) with
            {
                OpenCollector = true,
            },
            Gates("74ls08", "74LS08 quad 2-input AND", ttl, Quad2Ttl, Quad2TtlGates, GateKind.And),
            Gates("74ls10", "74LS10 triple 3-input NAND", ttl, triple3, triple3Gates, GateKind.Nand),
            Gates("74ls11", "74LS11 triple 3-input AND", ttl, triple3, triple3Gates, GateKind.And),
            Gates("74ls14", "74LS14 hex Schmitt-trigger inverter", ttl, HexTtl, HexTtlGates, GateKind.Not),
            Gates("74ls20", "74LS20 dual 4-input NAND", ttl,
                ["1A", "1B", "NC1", "1C", "1D", "1Y", "GND", "2Y", "2A", "2B", "NC2", "2C", "2D", "VCC"],
                [("1Y", ["1A", "1B", "1C", "1D"]), ("2Y", ["2A", "2B", "2C", "2D"])], GateKind.Nand),
            Gates("74ls30", "74LS30 8-input NAND", ttl,
                ["A", "B", "C", "D", "E", "F", "GND", "Y", "NC1", "NC2", "G", "H", "NC3", "VCC"],
                [("Y", ["A", "B", "C", "D", "E", "F", "G", "H"])], GateKind.Nand),
            Gates("74ls32", "74LS32 quad 2-input OR", ttl, Quad2Ttl, Quad2TtlGates, GateKind.Or),
            Gates("74ls86", "74LS86 quad 2-input XOR", ttl, Quad2Ttl, Quad2TtlGates, GateKind.Xor),

            // 74LS decoders, selectors, and comparator.
            new("74ls47", "74LS47", "74LS47 BCD to 7-segment decoder, open collector", ttl,
                ["B", "C", "~LT", "~BI/~RBO", "~RBI", "D", "A", "GND", "e", "d", "c", "b", "a", "g", "f", "VCC"],
                ["a", "b", "c", "d", "e", "f", "g"], () => new Decoder47()) { OpenCollector = true },
            new("74ls85", "74LS85", "74LS85 4-bit magnitude comparator", ttl,
                ["B3", "IA<B", "IA=B", "IA>B", "OA>B", "OA=B", "OA<B", "GND", "B0", "A0", "B1", "A1", "A2", "B2", "A3", "VCC"],
                ["OA>B", "OA=B", "OA<B"], () => new Comparator85()),
            new("74ls138", "74LS138", "74LS138 3-to-8 decoder", ttl,
                ["A", "B", "C", "~G2A", "~G2B", "G1", "~Y7", "GND", "~Y6", "~Y5", "~Y4", "~Y3", "~Y2", "~Y1", "~Y0", "VCC"],
                Enumerable.Range(0, 8).Select(i => $"~Y{i}").ToList(), () => new Decoder138()),
            new("74ls139", "74LS139", "74LS139 dual 2-to-4 decoder", ttl,
                ["~1G", "1A", "1B", "~1Y0", "~1Y1", "~1Y2", "~1Y3", "GND", "~2Y3", "~2Y2", "~2Y1", "~2Y0", "2B", "2A", "~2G", "VCC"],
                ["~1Y0", "~1Y1", "~1Y2", "~1Y3", "~2Y0", "~2Y1", "~2Y2", "~2Y3"], () => new Decoder139()),
            new("74ls151", "74LS151", "74LS151 8-to-1 data selector", ttl,
                ["D3", "D2", "D1", "D0", "Y", "W", "~G", "GND", "C", "B", "A", "D7", "D6", "D5", "D4", "VCC"],
                ["Y", "W"], () => new Selector151()),
            new("74ls157", "74LS157", "74LS157 quad 2-to-1 selector", ttl,
                ["S", "1A", "1B", "1Y", "2A", "2B", "2Y", "GND", "3Y", "3B", "3A", "4Y", "4B", "4A", "~G", "VCC"],
                ["1Y", "2Y", "3Y", "4Y"], () => new Selector157(false)),
            new("74ls257", "74LS257", "74LS257 quad 2-to-1 selector, 3-state", ttl,
                ["S", "1A", "1B", "1Y", "2A", "2B", "2Y", "GND", "3Y", "3B", "3A", "4Y", "4B", "4A", "~G", "VCC"],
                ["1Y", "2Y", "3Y", "4Y"], () => new Selector157(true)),

            // 74LS flip-flops, latches, counters, and registers.
            new("74ls75", "74LS75", "74LS75 4-bit latch", ttl,
                ["~1Q", "1D", "2D", "3C4C", "VCC", "3D", "4D", "~4Q", "4Q", "3Q", "~3Q", "GND", "1C2C", "~2Q", "2Q", "1Q"],
                ["1Q", "~1Q", "2Q", "~2Q", "3Q", "~3Q", "4Q", "~4Q"], () => new Latch75()),
            new("74ls73", "74LS73", "74LS73 dual JK flip-flop with clear", ttl,
                ["1CLK", "~1CLR", "1K", "VCC", "2CLK", "~2CLR", "2J", "~2Q", "2Q", "2K", "GND", "1Q", "~1Q", "1J"],
                ["1Q", "~1Q", "2Q", "~2Q"],
                () => new JkFlipFlops([("1CLK", "1J", "1K", null, "~1CLR", "1Q", "~1Q"),
                    ("2CLK", "2J", "2K", null, "~2CLR", "2Q", "~2Q")], activeLow: true, risingEdge: false)),
            new("74ls74", "74LS74", "74LS74 dual D flip-flop with preset and clear", ttl,
                ["~1CLR", "1D", "1CLK", "~1PRE", "1Q", "~1Q", "GND", "~2Q", "2Q", "~2PRE", "2CLK", "2D", "~2CLR", "VCC"],
                ["1Q", "~1Q", "2Q", "~2Q"],
                () => new DFlipFlops([("1CLK", "1D", "~1PRE", "~1CLR", "1Q", "~1Q"),
                    ("2CLK", "2D", "~2PRE", "~2CLR", "2Q", "~2Q")], activeLow: true)),
            new("74ls90", "74LS90", "74LS90 decade counter", ttl,
                ["CKB", "R0(1)", "R0(2)", "NC1", "VCC", "R9(1)", "R9(2)", "QC", "QB", "GND", "QD", "QA", "NC2", "CKA"],
                ["QA", "QB", "QC", "QD"], () => new Counter90()),
            new("74ls112", "74LS112", "74LS112 dual JK flip-flop with preset and clear", ttl,
                ["1CLK", "1K", "1J", "~1PRE", "1Q", "~1Q", "~2Q", "GND", "2Q", "~2PRE", "2J", "2K", "2CLK", "~2CLR", "~1CLR", "VCC"],
                ["1Q", "~1Q", "2Q", "~2Q"],
                () => new JkFlipFlops([("1CLK", "1J", "1K", "~1PRE", "~1CLR", "1Q", "~1Q"),
                    ("2CLK", "2J", "2K", "~2PRE", "~2CLR", "2Q", "~2Q")], activeLow: true, risingEdge: false)),
            new("74ls173", "74LS173", "74LS173 4-bit register, 3-state", ttl,
                ["M", "N", "1Q", "2Q", "3Q", "4Q", "CLK", "GND", "G1", "G2", "4D", "3D", "2D", "1D", "CLR", "VCC"],
                ["1Q", "2Q", "3Q", "4Q"], () => new Register173()),
            new("74ls174", "74LS174", "74LS174 hex D flip-flop with clear", ttl,
                ["~CLR", "1Q", "1D", "2D", "2Q", "3D", "3Q", "GND", "CLK", "4Q", "4D", "5Q", "5D", "6D", "6Q", "VCC"],
                ["1Q", "2Q", "3Q", "4Q", "5Q", "6Q"],
                () => new DRegister("CLK", "~CLR", Enumerable.Range(1, 6).Select(i => ($"{i}D", $"{i}Q", (string?)null)).ToList())),
            new("74ls175", "74LS175", "74LS175 quad D flip-flop with clear", ttl,
                ["~CLR", "1Q", "~1Q", "1D", "2D", "~2Q", "2Q", "GND", "CLK", "3Q", "~3Q", "3D", "4D", "~4Q", "4Q", "VCC"],
                ["1Q", "~1Q", "2Q", "~2Q", "3Q", "~3Q", "4Q", "~4Q"],
                () => new DRegister("CLK", "~CLR", Enumerable.Range(1, 4).Select(i => ($"{i}D", $"{i}Q", (string?)$"~{i}Q")).ToList())),
            new("74ls273", "74LS273", "74LS273 octal D flip-flop with clear", ttl,
                ["~CLR", "1Q", "1D", "2D", "2Q", "3Q", "3D", "4D", "4Q", "GND", "CLK", "5Q", "5D", "6D", "6Q", "7Q", "7D", "8D", "8Q", "VCC"],
                Enumerable.Range(1, 8).Select(i => $"{i}Q").ToList(),
                () => new DRegister("CLK", "~CLR", Enumerable.Range(1, 8).Select(i => ($"{i}D", $"{i}Q", (string?)null)).ToList())),

            // 74LS buffers.
            new("74ls125", "74LS125", "74LS125 quad 3-state buffer", ttl,
                ["~1OE", "1A", "1Y", "~2OE", "2A", "2Y", "GND", "3Y", "3A", "~3OE", "4Y", "4A", "~4OE", "VCC"],
                ["1Y", "2Y", "3Y", "4Y"],
                () => new Buffers(Enumerable.Range(1, 4).Select(i => ($"{i}A", $"{i}Y", $"~{i}OE")).ToList(), inverting: false)),
            new("74ls240", "74LS240", "74LS240 octal inverting buffer, 3-state", ttl, OctalBufferPins,
                OctalBufferOutputs, () => new Buffers(OctalBuffers, inverting: true)),
            new("74ls244", "74LS244", "74LS244 octal buffer, 3-state", ttl, OctalBufferPins,
                OctalBufferOutputs, () => new Buffers(OctalBuffers, inverting: false)),
            new("74ls245", "74LS245", "74LS245 octal bus transceiver", ttl,
                ["DIR", "A1", "A2", "A3", "A4", "A5", "A6", "A7", "A8", "GND", "B8", "B7", "B6", "B5", "B4", "B3", "B2", "B1", "~G", "VCC"],
                [.. Enumerable.Range(1, 8).Select(i => $"A{i}"), .. Enumerable.Range(1, 8).Select(i => $"B{i}")],
                () => new Transceiver245()) { Bidirectional = true },

            // CD4000 gates.
            Gates("cd4001", "CD4001B quad 2-input NOR", cmos, Quad2Cmos, Quad2CmosGates, GateKind.Nor),
            Gates("cd4011", "CD4011B quad 2-input NAND", cmos, Quad2Cmos, Quad2CmosGates, GateKind.Nand),
            Gates("cd4023", "CD4023B triple 3-input NAND", cmos,
                ["A", "B", "D", "E", "F", "K", "VSS", "C", "J", "L", "G", "H", "I", "VDD"],
                [("J", ["A", "B", "C"]), ("K", ["D", "E", "F"]), ("L", ["G", "H", "I"])], GateKind.Nand),
            Gates("cd4049", "CD4049UB hex inverting buffer", cmos,
                ["VDD", "G", "A", "H", "B", "I", "C", "VSS", "D", "J", "E", "K", "NC1", "F", "L", "NC2"],
                [("G", ["A"]), ("H", ["B"]), ("I", ["C"]), ("J", ["D"]), ("K", ["E"]), ("L", ["F"])], GateKind.Not),
            Gates("cd4069", "CD4069UB hex inverter", cmos, HexCmos, HexCmosGates, GateKind.Not),
            Gates("cd4070", "CD4070B quad 2-input XOR", cmos, Quad2Cmos, Quad2CmosGates, GateKind.Xor),
            Gates("cd4071", "CD4071B quad 2-input OR", cmos, Quad2Cmos, Quad2CmosGates, GateKind.Or),
            Gates("cd4081", "CD4081B quad 2-input AND", cmos, Quad2Cmos, Quad2CmosGates, GateKind.And),
            Gates("cd4093", "CD4093B quad 2-input NAND, Schmitt trigger", cmos, Quad2Cmos, Quad2CmosGates, GateKind.Nand),
            Gates("cd40106", "CD40106B hex Schmitt-trigger inverter", cmos, HexCmos, HexCmosGates, GateKind.Not),

            // CD4000 flip-flops and counters.
            new("cd4013", "CD4013B", "CD4013B dual D flip-flop with set and reset", cmos,
                ["Q1", "~Q1", "CLK1", "R1", "D1", "S1", "VSS", "S2", "D2", "R2", "CLK2", "~Q2", "Q2", "VDD"],
                ["Q1", "~Q1", "Q2", "~Q2"],
                () => new DFlipFlops([("CLK1", "D1", "S1", "R1", "Q1", "~Q1"), ("CLK2", "D2", "S2", "R2", "Q2", "~Q2")],
                    activeLow: false)),
            new("cd4017", "CD4017B", "CD4017B decade counter with 10 decoded outputs", cmos,
                ["Q5", "Q1", "Q0", "Q2", "Q6", "Q7", "Q3", "VSS", "Q8", "Q4", "Q9", "CO", "CLKINH", "CLK", "RST", "VDD"],
                [.. Enumerable.Range(0, 10).Select(i => $"Q{i}"), "CO"], () => new Counter4017()),
            new("cd4020", "CD4020B", "CD4020B 14-stage binary counter", cmos,
                ["Q12", "Q13", "Q14", "Q6", "Q5", "Q7", "Q4", "VSS", "Q1", "CLK", "RST", "Q9", "Q8", "Q10", "Q11", "VDD"],
                [.. new[] { 1, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14 }.Select(i => $"Q{i}")],
                () => new RippleCounter(14, [1, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14])),
            new("cd4027", "CD4027B", "CD4027B dual JK flip-flop with set and reset", cmos,
                ["Q2", "~Q2", "CLK2", "R2", "K2", "J2", "S2", "VSS", "S1", "J1", "K1", "R1", "CLK1", "~Q1", "Q1", "VDD"],
                ["Q1", "~Q1", "Q2", "~Q2"],
                () => new JkFlipFlops([("CLK1", "J1", "K1", "S1", "R1", "Q1", "~Q1"), ("CLK2", "J2", "K2", "S2", "R2", "Q2", "~Q2")],
                    activeLow: false, risingEdge: true)),
            new("cd4029", "CD4029B", "CD4029B presettable up/down counter, binary or decade", cmos,
                ["PE", "Q4", "JAM4", "JAM1", "~CI", "Q1", "~CO", "VSS", "BIN/~DEC", "UP/~DOWN", "Q2", "JAM2", "JAM3", "Q3", "CLK", "VDD"],
                ["Q1", "Q2", "Q3", "Q4", "~CO"], () => new Counter4029()),
            new("cd4040", "CD4040B", "CD4040B 12-stage binary counter", cmos,
                ["Q12", "Q6", "Q5", "Q7", "Q4", "Q3", "Q2", "VSS", "Q1", "CLK", "RST", "Q9", "Q8", "Q10", "Q11", "VDD"],
                [.. Enumerable.Range(1, 12).Select(i => $"Q{i}")], () => new RippleCounter(12, [.. Enumerable.Range(1, 12)])),

            new("cd4015", "CD4015B", "CD4015B dual 4-stage shift register", cmos,
                ["CLKB", "Q4B", "Q3A", "Q2A", "Q1A", "RSTA", "DA", "VSS", "CLKA", "Q4A", "Q3B", "Q2B", "Q1B", "RSTB", "DB", "VDD"],
                ["Q1A", "Q2A", "Q3A", "Q4A", "Q1B", "Q2B", "Q3B", "Q4B"], () => new ShiftRegister4015()),

            new("cd4511", "CD4511B", "CD4511B BCD to 7-segment latch, decoder, driver", cmos,
                ["B", "C", "LT", "BL", "LE", "D", "A", "VSS", "e", "d", "c", "b", "a", "g", "f", "VDD"],
                ["a", "b", "c", "d", "e", "f", "g"], () => new Decoder4511())
            {
                HighOutput = Cd4511HighOutput,
            },
            new("cd4543", "CD4543B", "CD4543B BCD to 7-segment latch, decoder, driver for LCDs", cmos,
                ["LD", "C", "B", "D", "A", "PH", "BI", "VSS", "a", "b", "c", "d", "e", "g", "f", "VDD"],
                ["a", "b", "c", "d", "e", "f", "g"], () => new Decoder4543()),

            // CD4000 analog switches and multiplexers (closed resistances: TI's typical figures, SCHS051J for the
            // CD4066B and SCHS047O for the CD4051B and CD4053B).
            new("cd4066", "CD4066B", "CD4066B quad bilateral switch", cmos,
                ["1A", "1B", "2B", "2A", "2CTRL", "3CTRL", "VSS", "3A", "3B", "4B", "4A", "4CTRL", "1CTRL", "VDD"],
                [], () => new QuadSwitch(["1CTRL", "2CTRL", "3CTRL", "4CTRL"]))
            {
                Switches = [("1A", "1B"), ("2A", "2B"), ("3A", "3B"), ("4A", "4B")], SwitchOhms = (470, 180, 125),
            },
            // The CD4016B has the CD4066B's pins. Its resistances are TI's (SCHS026E); at 10 V and 15 V they are for
            // signals at VSS or VDD, and nearer the middle a real one's is higher.
            new("cd4016", "CD4016B", "CD4016B quad bilateral switch", cmos,
                ["1A", "1B", "2B", "2A", "2CTRL", "3CTRL", "VSS", "3A", "3B", "4B", "4A", "4CTRL", "1CTRL", "VDD"],
                [], () => new QuadSwitch(["1CTRL", "2CTRL", "3CTRL", "4CTRL"]))
            {
                Switches = [("1A", "1B"), ("2A", "2B"), ("3A", "3B"), ("4A", "4B")], SwitchOhms = (580, 250, 200),
            },
            new("cd4051", "CD4051B", "CD4051B 8-channel analog multiplexer", cmos,
                ["CH4", "CH6", "COM", "CH7", "CH5", "INH", "VEE", "VSS", "C", "B", "A", "CH3", "CH0", "CH1", "CH2", "VDD"],
                [], () => new AnalogMultiplexer([.. Enumerable.Range(0, 8).Select(i =>
                    (i, (Func<AnalogMultiplexer, bool>)(chip => !chip.Input("INH") && i == chip.Select("A", "B", "C"))))]))
            {
                Switches = [.. Enumerable.Range(0, 8).Select(i => ("COM", $"CH{i}"))], SwitchOhms = (470, 180, 125),
            },
            new("cd4053", "CD4053B", "CD4053B triple 2-channel analog multiplexer", cmos,
                ["BY", "BX", "CY", "CCOM", "CX", "INH", "VEE", "VSS", "C", "B", "A", "AX", "AY", "ACOM", "BCOM", "VDD"],
                [], () => new AnalogMultiplexer(
                [
                    (0, chip => !chip.Input("INH") && !chip.Input("A")), (1, chip => !chip.Input("INH") && chip.Input("A")),
                    (2, chip => !chip.Input("INH") && !chip.Input("B")), (3, chip => !chip.Input("INH") && chip.Input("B")),
                    (4, chip => !chip.Input("INH") && !chip.Input("C")), (5, chip => !chip.Input("INH") && chip.Input("C")),
                ]))
            {
                Switches = [("ACOM", "AX"), ("ACOM", "AY"), ("BCOM", "BX"), ("BCOM", "BY"), ("CCOM", "CX"), ("CCOM", "CY")],
                SwitchOhms = (470, 180, 125),
            },
        };
        var hc = ChipFamily.Hc;
        string[] qOutputs = ["QA", "QB", "QC", "QD", "QE", "QF", "QG", "QH"];
        chips.AddRange(
        [
            new("74hc595", "74HC595", "74HC595 8-bit shift register with output latches", hc,
                ["QB", "QC", "QD", "QE", "QF", "QG", "QH", "GND", "QH'", "~SRCLR", "SRCLK", "RCLK", "~OE", "SER", "QA", "VCC"],
                [.. qOutputs, "QH'"], () => new ShiftLatch595("SER", "SRCLK", "~SRCLR", "RCLK", "~OE", "QH'")),
            new("74hc165", "74HC165", "74HC165 8-bit parallel-load shift register", hc,
                ["SH/~LD", "CLK", "E", "F", "G", "H", "~QH", "GND", "QH", "SER", "A", "B", "C", "D", "CLK INH", "VCC"],
                ["QH", "~QH"], () => new ParallelLoad165()),
            new("nlsf595", "NLSF595", "NLSF595 tri-color LED driver (open-drain 595)", hc,
                ["QB", "QC", "QD", "QE", "QF", "QG", "QH", "GND", "SQH", "SCLR", "SCK", "RCK", "OE", "SI", "QA", "VCC"],
                [.. qOutputs, "SQH"], () => new ShiftLatch595("SI", "SCK", "SCLR", "RCK", "OE", "SQH"))
            {
                OpenDrainPins = qOutputs,
            },
        ]);
        return chips;
    }

    /// <summary>
    /// The CD4511B's bipolar output drivers: a straight line through the data sheet's typical VOH from 5 to 25 mA at
    /// VDD = 5 V (4.25 V to 3.55 V) and at 10 and 15 V (0.75 V to 1.25 V below VDD), to within 0.05 V. The data sheet
    /// gives nothing below 5 V, where the 5 V resistance is taken.
    /// </summary>
    private static (double DropVolts, double Ohms) Cd4511HighOutput(double supplyVolts) =>
        (0.58, 34 - 9 * Math.Clamp((supplyVolts - 5) / 5, 0, 1));

    // The 74LS240 and 74LS244 pinout: 1G drives 1Y1 to 1Y4 from 1A1 to 1A4, and 2G the second set.
    private static readonly string[] OctalBufferPins =
    [
        "~1G", "1A1", "2Y4", "1A2", "2Y3", "1A3", "2Y2", "1A4", "2Y1", "GND",
        "2A1", "1Y4", "2A2", "1Y3", "2A3", "1Y2", "2A4", "1Y1", "~2G", "VCC",
    ];

    private static readonly List<string> OctalBufferOutputs =
        [.. Enumerable.Range(1, 4).Select(i => $"1Y{i}"), .. Enumerable.Range(1, 4).Select(i => $"2Y{i}")];

    private static readonly List<(string Input, string Output, string Enable)> OctalBuffers =
    [
        .. Enumerable.Range(1, 4).Select(i => ($"1A{i}", $"1Y{i}", "~1G")),
        .. Enumerable.Range(1, 4).Select(i => ($"2A{i}", $"2Y{i}", "~2G")),
    ];
}
