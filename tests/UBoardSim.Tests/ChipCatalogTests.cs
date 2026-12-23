// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit.Chips;

namespace UBoardSim.Tests;

/// <summary>A catalog chip on test pins: inputs set by the test, outputs read back, switches recorded.</summary>
internal sealed class ChipBench : IChipIo
{
    private readonly Dictionary<string, bool> levels = [];
    private readonly Dictionary<string, bool?> outputs = [];
    private readonly Dictionary<int, bool> switches = [];

    public ChipSpec Spec { get; }

    public LogicChip Chip { get; }

    public IReadOnlyList<string> InputPins => Spec.Inputs;

    public ChipBench(string type, params (string Pin, bool Level)[] start)
    {
        Spec = ChipCatalog.Spec(type);
        foreach (string pin in Spec.Inputs)
        {
            levels[pin] = false;
        }
        foreach (var (pin, level) in start)
        {
            Assert.Contains(pin, Spec.Inputs);
            levels[pin] = level;
        }
        Chip = Spec.Create();
        Chip.Attach(this);
        Chip.Evaluate();
    }

    public bool In(string pin) => levels[pin];

    public void Out(string pin, bool? level)
    {
        Assert.Contains(pin, Spec.Outputs);
        outputs[pin] = level;
    }

    public void Switch(int index, bool closed) => switches[index] = closed;

    /// <summary>Sets inputs, then lets the chip update, as a change on any input does.</summary>
    public ChipBench Set(params (string Pin, bool Level)[] changes)
    {
        foreach (var (pin, level) in changes)
        {
            Assert.Contains(pin, Spec.Inputs);
            levels[pin] = level;
        }
        Chip.Evaluate();
        return this;
    }

    /// <summary>A rising then falling edge on <paramref name="pin"/>, each an update.</summary>
    public ChipBench Pulse(string pin) => Set((pin, true)).Set((pin, false));

    public bool? this[string pin] => outputs[pin];

    public bool Closed(int index) => switches.GetValueOrDefault(index);

    /// <summary>The outputs as a number, least significant first.</summary>
    public int Number(params string[] pins) =>
        pins.Select((pin, i) => true == outputs[pin] ? 1 << i : 0).Sum();
}

public class ChipCatalogTests
{
    private static readonly HashSet<string> Inventory74 =
    [
        "74ls00", "74ls02", "74ls04", "74ls05", "74ls08", "74ls10", "74ls11", "74ls14", "74ls20", "74ls30", "74ls32",
        "74ls47", "74ls73", "74ls75", "74ls74", "74ls85", "74ls86", "74ls90", "74ls112", "74ls125", "74ls138", "74ls139",
        "74ls151", "74ls157", "74ls173", "74ls174", "74ls175", "74ls240", "74ls244", "74ls245", "74ls257", "74ls273",
    ];

    [Fact(DisplayName = "Chip catalog: every output of every chip has a propagation delay, longer at a lower CMOS supply")]
    public void EveryOutputHasDelay()
    {
        foreach (var spec in ChipCatalog.All)
        {
            foreach (string pin in spec.Outputs)
            {
                double delay = PropagationDelays.Nanoseconds(spec, pin, 5);
                Assert.InRange(delay, 5, 2000);
                Assert.Equal(ChipFamily.Ttl == spec.Family ? delay : 2 * delay, PropagationDelays.Nanoseconds(spec, pin, 2.5), 1e-9);
            }
        }
    }

    [Fact(DisplayName = "Chips: each package has 14, 16, or 20 pins, unique names, and its supply pins where the datasheet puts them")]
    public void Packages()
    {
        Assert.Superset(Inventory74, ChipCatalog.All.Where(spec => ChipFamily.Ttl == spec.Family)
            .Select(spec => spec.Type).ToHashSet());
        foreach (var spec in ChipCatalog.All)
        {
            int count = spec.Pins.Count;
            Assert.Contains(count, new[] { 14, 16, 20 });
            Assert.Equal(count, spec.Pins.Distinct().Count());
            int supply = spec.Pins.ToList().IndexOf(spec.Supply) + 1, ground = spec.Pins.ToList().IndexOf(spec.Ground) + 1;
            (int Supply, int Ground) expected = spec.Type switch
            {
                "74ls73" => (4, 11),
                "74ls75" => (5, 12),
                "74ls90" => (5, 10),
                "cd4049" => (1, 8),
                _ => (count, count / 2),
            };
            Assert.True(expected == (supply, ground), $"{spec.Type}: supply on pin {supply}, ground on pin {ground}");
            foreach (string output in spec.Outputs)
            {
                Assert.Contains(output, spec.Pins);
            }
            // Every other pin is an input, an analog switch terminal, VEE, or unconnected.
            var switchPins = spec.Switches.SelectMany(pair => new[] { pair.A, pair.B }).ToHashSet();
            foreach (string pin in spec.Pins.Where(pin => pin != spec.Supply && pin != spec.Ground))
            {
                Assert.True(spec.Inputs.Contains(pin) || spec.Outputs.Contains(pin) || switchPins.Contains(pin) ||
                    "VEE" == pin || pin.StartsWith("NC", StringComparison.Ordinal), $"{spec.Type}: pin {pin}");
            }
        }
    }

    public static TheoryData<string, string, string[], string> GateTable => new()
    {
        { "74ls00", "1Y", ["1A", "1B"], "nand" }, { "74ls00", "3Y", ["3A", "3B"], "nand" },
        { "74ls02", "1Y", ["1A", "1B"], "nor" }, { "74ls02", "4Y", ["4A", "4B"], "nor" },
        { "74ls04", "6Y", ["6A"], "not" }, { "74ls05", "2Y", ["2A"], "not" }, { "74ls14", "4Y", ["4A"], "not" },
        { "74ls08", "2Y", ["2A", "2B"], "and" }, { "74ls32", "4Y", ["4A", "4B"], "or" },
        { "74ls86", "3Y", ["3A", "3B"], "xor" },
        { "74ls10", "1Y", ["1A", "1B", "1C"], "nand" }, { "74ls11", "3Y", ["3A", "3B", "3C"], "and" },
        { "74ls20", "2Y", ["2A", "2B", "2C", "2D"], "nand" },
        { "74ls30", "Y", ["A", "B", "C", "D", "E", "F", "G", "H"], "nand" },
        { "cd4001", "J", ["A", "B"], "nor" }, { "cd4001", "M", ["G", "H"], "nor" },
        { "cd4011", "K", ["C", "D"], "nand" },
        { "cd4023", "J", ["A", "B", "C"], "nand" }, { "cd4023", "K", ["D", "E", "F"], "nand" },
        { "cd4023", "L", ["G", "H", "I"], "nand" }, { "cd4093", "L", ["E", "F"], "nand" },
        { "cd4070", "J", ["A", "B"], "xor" }, { "cd4071", "M", ["G", "H"], "or" }, { "cd4081", "K", ["C", "D"], "and" },
        { "cd4049", "G", ["A"], "not" }, { "cd4049", "L", ["F"], "not" },
        { "cd4069", "K", ["E"], "not" }, { "cd40106", "I", ["C"], "not" },
    };

    [Theory(DisplayName = "Chips: gate truth tables")]
    [MemberData(nameof(GateTable))]
    public void GateTruthTables(string type, string output, string[] inputs, string kind)
    {
        var bench = new ChipBench(type);
        for (int combination = 0; 1 << inputs.Length > combination; ++combination)
        {
            var levels = inputs.Select((_, i) => 0 != (combination & 1 << i)).ToArray();
            bench.Set(inputs.Zip(levels).ToArray());
            bool expected = kind switch
            {
                "nand" => !levels.All(level => level),
                "nor" => !levels.Any(level => level),
                "and" => levels.All(level => level),
                "or" => levels.Any(level => level),
                "xor" => 1 == levels.Count(level => level) % 2,
                _ => !levels[0],
            };
            Assert.Equal(expected, bench[output]);
        }
    }

    [Fact(DisplayName = "Chips: 74LS74 D flip-flop stores D on the rising edge; ~PRE and ~CLR override; both low give Q = ~Q = high")]
    public void DFlipFlop74()
    {
        var ff = new ChipBench("74ls74", ("~1PRE", true), ("~1CLR", true), ("~2PRE", true), ("~2CLR", true));
        ff.Set(("1D", true));
        Assert.Equal(false, ff["1Q"]);
        ff.Set(("1CLK", true));
        Assert.Equal(true, ff["1Q"]);
        Assert.Equal(false, ff["~1Q"]);
        ff.Set(("1D", false)).Set(("1CLK", false));
        Assert.Equal(true, ff["1Q"]); // the falling edge does nothing
        ff.Set(("~1CLR", false));
        Assert.Equal(false, ff["1Q"]);
        ff.Set(("~1PRE", false));
        Assert.Equal(true, ff["1Q"]);
        Assert.Equal(true, ff["~1Q"]);
        Assert.Equal(false, ff["2Q"]);
    }

    [Fact(DisplayName = "Chips: CD4013B D flip-flop with set and reset active high")]
    public void DFlipFlop4013()
    {
        var ff = new ChipBench("cd4013");
        ff.Set(("D2", true)).Set(("CLK2", true));
        Assert.Equal(true, ff["Q2"]);
        ff.Set(("R2", true));
        Assert.Equal(false, ff["Q2"]);
        Assert.Equal(true, ff["~Q2"]);
        ff.Set(("R2", false), ("S1", true));
        Assert.Equal(true, ff["Q1"]);
    }

    [Fact(DisplayName = "Chips: 74LS73 and 74LS112 JK flip-flops act on the falling edge (hold, set, reset, toggle); CD4027B on the rising edge")]
    public void JkFlipFlops()
    {
        var ff = new ChipBench("74ls73", ("~1CLR", true), ("~2CLR", true));
        ff.Set(("1J", true)).Set(("1CLK", true));
        Assert.Equal(false, ff["1Q"]);
        ff.Set(("1CLK", false));
        Assert.Equal(true, ff["1Q"]);
        ff.Set(("1K", true)).Pulse("1CLK");
        Assert.Equal(false, ff["1Q"]); // toggled
        ff.Pulse("1CLK");
        Assert.Equal(true, ff["1Q"]);
        ff.Set(("1J", false)).Pulse("1CLK");
        Assert.Equal(false, ff["1Q"]); // reset
        ff.Set(("1K", false)).Pulse("1CLK");
        Assert.Equal(false, ff["1Q"]); // hold

        var preset = new ChipBench("74ls112", ("~1PRE", true), ("~1CLR", true), ("~2PRE", true), ("~2CLR", true));
        preset.Set(("~2PRE", false));
        Assert.Equal(true, preset["2Q"]);

        var cmos = new ChipBench("cd4027");
        cmos.Set(("J1", true), ("K1", true)).Set(("CLK1", true));
        Assert.Equal(true, cmos["Q1"]);
        cmos.Set(("CLK1", false));
        Assert.Equal(true, cmos["Q1"]);
        cmos.Set(("R1", true));
        Assert.Equal(false, cmos["Q1"]);
    }

    [Fact(DisplayName = "Chips: 74LS90 counts 0 to 9 with QA clocking CKB; R0 resets to 0 and R9 sets 9")]
    public void Counter90()
    {
        var counter = new ChipBench("74ls90");
        for (int count = 1; 12 >= count; ++count)
        {
            counter.Set(("CKA", true)).Set(("CKA", false));
            if (false == counter["QA"])
            {
                // QA's fall clocks the divide-by-5 section, as QA wired to CKB does.
                counter.Set(("CKB", true)).Set(("CKB", false));
            }
            Assert.Equal(count % 10, counter.Number("QA", "QB", "QC", "QD"));
        }
        counter.Set(("R0(1)", true), ("R0(2)", true));
        Assert.Equal(0, counter.Number("QA", "QB", "QC", "QD"));
        counter.Set(("R9(1)", true), ("R9(2)", true));
        Assert.Equal(9, counter.Number("QA", "QB", "QC", "QD"));
    }

    [Fact(DisplayName = "Chips: CD4017B decade counter: one output high, CO for 0 to 4, CLK INH, and RST")]
    public void Counter4017()
    {
        var counter = new ChipBench("cd4017");
        Assert.Equal(true, counter["Q0"]);
        Assert.Equal(true, counter["CO"]);
        for (int i = 1; 7 >= i; ++i)
        {
            counter.Pulse("CLK");
        }
        Assert.Equal(true, counter["Q7"]);
        Assert.Equal(false, counter["Q0"]);
        Assert.Equal(false, counter["CO"]);
        counter.Set(("CLKINH", true)).Pulse("CLK");
        Assert.Equal(true, counter["Q7"]);
        counter.Set(("CLKINH", false)).Pulse("CLK").Pulse("CLK").Pulse("CLK");
        Assert.Equal(true, counter["Q0"]); // 8, 9, then 0
        counter.Pulse("CLK").Set(("RST", true));
        Assert.Equal(true, counter["Q0"]);
    }

    [Fact(DisplayName = "Chips: CD4543B decodes with tails on 6 and 9, latches with LD low, blanks with BI and codes above 9, and complements with PH")]
    public void Decoder4543()
    {
        var decoder = new ChipBench("cd4543", ("LD", true));
        string[] segments = ["a", "b", "c", "d", "e", "f", "g"];
        decoder.Set(("B", true), ("C", true)); // 6
        Assert.Equal(0b1111101, decoder.Number(segments));
        decoder.Set(("B", false), ("C", false), ("A", true), ("D", true)); // 9
        Assert.Equal(0b1101111, decoder.Number(segments));
        decoder.Set(("LD", false)).Set(("D", false)); // holds 9
        Assert.Equal(0b1101111, decoder.Number(segments));
        decoder.Set(("PH", true));
        Assert.Equal(0b0010000, decoder.Number(segments));
        decoder.Set(("PH", false), ("BI", true));
        Assert.Equal(0, decoder.Number(segments));
        decoder.Set(("BI", false), ("LD", true), ("B", true), ("D", true)); // 11
        Assert.Equal(0, decoder.Number(segments));
    }

    [Fact(DisplayName = "Chips: 74LS75 latches follow D while their enable is high and hold when it goes low")]
    public void Latch75()
    {
        var latch = new ChipBench("74ls75");
        latch.Set(("1C2C", true), ("1D", true), ("3D", true));
        Assert.Equal(true, latch["1Q"]);
        Assert.Equal(false, latch["~1Q"]);
        Assert.Equal(false, latch["3Q"]);       // 3C4C is low: latch 3 holds
        latch.Set(("1C2C", false)).Set(("1D", false), ("2D", true));
        Assert.Equal(true, latch["1Q"]);
        Assert.Equal(false, latch["2Q"]);
        latch.Set(("3C4C", true));
        Assert.Equal(true, latch["3Q"]);
        Assert.Equal(true, latch["~4Q"]);
    }

    [Theory(DisplayName = "Chips: CD4029B's delays at 5, 10, and 15 V are the data sheet's, and lie between them at other supplies")]
    [InlineData(5, 250, 320)]
    [InlineData(10, 120, 145)]
    [InlineData(15, 90, 105)]
    public void Cd4029Delays(double supplyVolts, double toOutput, double toCarry)
    {
        var spec = ChipCatalog.All.Single(chip => "cd4029" == chip.Type);
        Assert.Equal(toOutput, PropagationDelays.Nanoseconds(spec, "Q1", supplyVolts), 6);
        Assert.Equal(toCarry, PropagationDelays.Nanoseconds(spec, "~CO", supplyVolts), 6);
        Assert.InRange(PropagationDelays.Nanoseconds(spec, "Q1", 7), 121, 249);
    }

    [Fact(DisplayName = "Chips: CD4029B counts up and down in binary and decades, presets from the JAM inputs, and drives CARRY OUT")]
    public void Counter4029()
    {
        var counter = new ChipBench("cd4029", ("UP/~DOWN", true), ("BIN/~DEC", true));
        string[] q = ["Q1", "Q2", "Q3", "Q4"];
        for (int i = 1; 15 >= i; ++i)
        {
            counter.Pulse("CLK");
            Assert.Equal(i, counter.Number(q));
            Assert.Equal(15 != i, counter["~CO"]);
        }
        counter.Pulse("CLK");
        Assert.Equal(0, counter.Number(q));
        counter.Set(("BIN/~DEC", false));
        for (int i = 0; 9 > i; ++i) counter.Pulse("CLK");
        Assert.Equal(9, counter.Number(q));
        Assert.Equal(false, counter["~CO"]);
        counter.Pulse("CLK");
        Assert.Equal(0, counter.Number(q));
        counter.Set(("UP/~DOWN", false));
        Assert.Equal(false, counter["~CO"]);    // counting down, 0 is the last count
        counter.Pulse("CLK");
        Assert.Equal(9, counter.Number(q));
        counter.Set(("~CI", true)).Pulse("CLK");
        Assert.Equal(9, counter.Number(q));     // CARRY IN high stops the count
        Assert.Equal(true, counter["~CO"]);
        counter.Set(("~CI", false), ("JAM1", true), ("JAM3", true)).Set(("PE", true));
        Assert.Equal(5, counter.Number(q));
        counter.Pulse("CLK");
        Assert.Equal(5, counter.Number(q));     // PRESET ENABLE high stops the count
    }

    [Fact(DisplayName = "Chips: CD4020B and CD4040B count on the clock's falling edge")]
    public void RippleCounters()
    {
        var c4020 = new ChipBench("cd4020");
        c4020.Set(("CLK", true));
        Assert.Equal(false, c4020["Q1"]);
        c4020.Set(("CLK", false));
        Assert.Equal(true, c4020["Q1"]);
        for (int i = 1; 8 > i; ++i)
        {
            c4020.Pulse("CLK");
        }
        Assert.Equal(true, c4020["Q4"]); // 8
        Assert.Equal(false, c4020["Q1"]);

        var c4040 = new ChipBench("cd4040");
        for (int i = 0; 2048 > i; ++i)
        {
            c4040.Pulse("CLK");
        }
        Assert.Equal(true, c4040["Q12"]);
        Assert.Equal(0, c4040.Number([.. Enumerable.Range(1, 11).Select(i => $"Q{i}")]));
        c4040.Set(("RST", true));
        Assert.Equal(false, c4040["Q12"]);
    }

    [Fact(DisplayName = "Chips: 74LS138 and 74LS139 decoders: the selected output low while enabled")]
    public void Decoders()
    {
        var d138 = new ChipBench("74ls138", ("G1", true));
        d138.Set(("A", true), ("C", true)); // 5
        for (int i = 0; 8 > i; ++i)
        {
            Assert.Equal(5 != i, d138[$"~Y{i}"]);
        }
        d138.Set(("~G2B", true));
        Assert.Equal(true, d138["~Y5"]);

        var d139 = new ChipBench("74ls139", ("~1G", false), ("~2G", true));
        d139.Set(("1B", true));
        Assert.Equal(false, d139["~1Y2"]);
        Assert.Equal(true, d139["~2Y0"]);
    }

    [Fact(DisplayName = "Chips: 74LS47 lights each value's segments (low outputs), blanks 15, and obeys ~LT, ~BI, and ~RBI")]
    public void Decoder47()
    {
        int[] lit = [0x3F, 0x06, 0x5B, 0x4F, 0x66, 0x6D, 0x7C, 0x07, 0x7F, 0x67, 0x58, 0x4C, 0x62, 0x69, 0x78, 0x00];
        var decoder = new ChipBench("74ls47", ("~LT", true), ("~BI/~RBO", true), ("~RBI", true));
        for (int value = 0; 16 > value; ++value)
        {
            decoder.Set(("A", 0 != (value & 1)), ("B", 0 != (value & 2)), ("C", 0 != (value & 4)), ("D", 0 != (value & 8)));
            Assert.Equal(0x7F & ~lit[value], decoder.Number("a", "b", "c", "d", "e", "f", "g"));
        }
        decoder.Set(("~LT", false));
        Assert.Equal(0, decoder.Number("a", "b", "c", "d", "e", "f", "g"));
        decoder.Set(("~LT", true), ("A", false), ("B", false), ("C", false), ("D", false), ("~RBI", false));
        Assert.Equal(0x7F, decoder.Number("a", "b", "c", "d", "e", "f", "g")); // a zero blanked
        decoder.Set(("~RBI", true), ("~BI/~RBO", false));
        Assert.Equal(0x7F, decoder.Number("a", "b", "c", "d", "e", "f", "g"));
    }

    [Fact(DisplayName = "Chips: 74LS151, 74LS157, and 74LS257 selectors")]
    public void Selectors()
    {
        var s151 = new ChipBench("74ls151", ("D6", true));
        s151.Set(("B", true), ("C", true));
        Assert.Equal(true, s151["Y"]);
        Assert.Equal(false, s151["W"]);
        s151.Set(("~G", true));
        Assert.Equal(false, s151["Y"]);

        var s157 = new ChipBench("74ls157", ("2B", true));
        Assert.Equal(false, s157["2Y"]);
        s157.Set(("S", true));
        Assert.Equal(true, s157["2Y"]);
        s157.Set(("~G", true));
        Assert.Equal(false, s157["2Y"]);
        var s257 = new ChipBench("74ls257", ("~G", true));
        Assert.Null(s257["1Y"]);
    }

    [Fact(DisplayName = "Chips: 74LS85 compares A and B and follows the cascade inputs when they are equal")]
    public void Comparator85()
    {
        var comparator = new ChipBench("74ls85", ("IA=B", true));
        comparator.Set(("A3", true));
        Assert.Equal((true, false, false), (comparator["OA>B"], comparator["OA<B"], comparator["OA=B"]));
        comparator.Set(("B3", true), ("B0", true));
        Assert.Equal((false, true, false), (comparator["OA>B"], comparator["OA<B"], comparator["OA=B"]));
        comparator.Set(("B0", false));
        Assert.Equal((false, false, true), (comparator["OA>B"], comparator["OA<B"], comparator["OA=B"]));
        comparator.Set(("IA=B", false), ("IA>B", true));
        Assert.Equal((true, false, false), (comparator["OA>B"], comparator["OA<B"], comparator["OA=B"]));
        comparator.Set(("IA<B", true));
        Assert.Equal((false, false, false), (comparator["OA>B"], comparator["OA<B"], comparator["OA=B"]));
        comparator.Set(("IA<B", false), ("IA>B", false));
        Assert.Equal((true, true, false), (comparator["OA>B"], comparator["OA<B"], comparator["OA=B"]));
    }

    [Fact(DisplayName = "Chips: 3-state buffers (74LS125, 240, 244) and the 74LS245's directions")]
    public void Buffers()
    {
        var b125 = new ChipBench("74ls125", ("~2OE", true), ("~3OE", true), ("~4OE", true), ("1A", true));
        Assert.Equal(true, b125["1Y"]);
        Assert.Null(b125["2Y"]);
        var b240 = new ChipBench("74ls240", ("2A3", true), ("~1G", true));
        Assert.Equal(false, b240["2Y3"]);
        Assert.Null(b240["1Y1"]);
        var b244 = new ChipBench("74ls244", ("1A4", true), ("~2G", true));
        Assert.Equal(true, b244["1Y4"]);

        var transceiver = new ChipBench("74ls245", ("DIR", true), ("A3", true));
        Assert.Equal(true, transceiver["B3"]);
        Assert.Null(transceiver["A3"]);
        transceiver.Set(("DIR", false), ("B5", true));
        Assert.Equal(true, transceiver["A5"]);
        Assert.Null(transceiver["B5"]);
        transceiver.Set(("~G", true));
        Assert.Null(transceiver["A5"]);
        Assert.Null(transceiver["B5"]);
    }

    [Fact(DisplayName = "Chips: registers 74LS173 (enables, 3-state outputs, CLR high), 74LS174, 74LS175, 74LS273")]
    public void Registers()
    {
        var r173 = new ChipBench("74ls173", ("2D", true));
        r173.Pulse("CLK");
        Assert.Equal(true, r173["2Q"]);
        r173.Set(("G1", true), ("2D", false)).Pulse("CLK");
        Assert.Equal(true, r173["2Q"]); // not enabled: kept
        r173.Set(("M", true));
        Assert.Null(r173["2Q"]);
        r173.Set(("M", false), ("CLR", true));
        Assert.Equal(false, r173["2Q"]);

        var r175 = new ChipBench("74ls175", ("~CLR", true), ("3D", true));
        r175.Pulse("CLK");
        Assert.Equal(true, r175["3Q"]);
        Assert.Equal(false, r175["~3Q"]);
        Assert.Equal(true, r175["~1Q"]);
        r175.Set(("~CLR", false));
        Assert.Equal(false, r175["3Q"]);

        var r174 = new ChipBench("74ls174", ("~CLR", true), ("6D", true));
        r174.Pulse("CLK");
        Assert.Equal(true, r174["6Q"]);
        var r273 = new ChipBench("74ls273", ("~CLR", true), ("8D", true));
        r273.Pulse("CLK");
        Assert.Equal(true, r273["8Q"]);
        Assert.Equal(false, r273["7Q"]);
    }

    [Fact(DisplayName = "Chips: CD4066B switches follow their controls; CD4051B and CD4053B select channels; INH opens all")]
    public void AnalogSwitches()
    {
        var quad = new ChipBench("cd4066", ("3CTRL", true));
        Assert.True(quad.Closed(2));
        Assert.False(quad.Closed(0));
        Assert.Equal(("3A", "3B"), quad.Spec.Switches[2]);

        var mux = new ChipBench("cd4051");
        mux.Set(("A", true), ("C", true)); // channel 5
        Assert.Equal(("COM", "CH5"), mux.Spec.Switches[5]);
        Assert.True(mux.Closed(5));
        Assert.Equal(1, Enumerable.Range(0, 8).Count(mux.Closed));
        mux.Set(("INH", true));
        Assert.Equal(0, Enumerable.Range(0, 8).Count(mux.Closed));

        var triple = new ChipBench("cd4053", ("B", true));
        Assert.True(triple.Closed(0)); // ACOM to AX
        Assert.True(triple.Closed(3)); // BCOM to BY
        Assert.False(triple.Closed(2));
    }
}
