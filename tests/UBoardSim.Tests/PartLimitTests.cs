// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.Tests;

/// <summary>Where a part's data sheet sets how a circuit around it behaves: thresholds, output levels, timing.</summary>
public class PartLimitTests
{
    private static readonly PartLibrary Library = PartLibrary.Builtin();

    /// <summary>A design of parts joined only by wires, each part far from the others.</summary>
    private sealed class Design
    {
        private readonly Project project = new();

        public Design Part(string id, string type, params (string Name, double Value)[] settings)
        {
            int x = 100 * project.Parts.Count;
            var definition = Library.Definition(type);
            var part = new PartInstance { Id = id, Type = type, X = x, Y = 0 };
            if (definition.FlexibleLeads)
            {
                part.Legs = new()
                {
                    [definition.Pins[0].Name] = new(x, 0), [definition.Pins[1].Name] = new(x + 10, 0),
                };
            }
            if (0 < settings.Length)
            {
                part.Params = settings.ToDictionary(setting => setting.Name, setting => Project.Value(setting.Value));
            }
            project.Parts.Add(part);
            return this;
        }

        public Design Wire(string from, params string[] to)
        {
            foreach (string end in to)
            {
                project.Wires.Add(new Wire { From = from, To = end });
            }
            return this;
        }

        public CircuitSimulation Build() => new(project, Library);
    }

    private static double V(CircuitSimulation simulation, string pin) => simulation.Volts(PinRef.Parse(pin));

    /// <summary>The mean lengths, in seconds, of <paramref name="pin"/>'s whole high and low periods.</summary>
    private static (double High, double Low) Periods(CircuitSimulation simulation, string pin, double level,
        double milliseconds, double stepMilliseconds)
    {
        var edges = new List<(double Time, bool High)>();
        bool last = level < V(simulation, pin);
        for (double at = 0; milliseconds > at; at += stepMilliseconds)
        {
            simulation.RunMilliseconds(stepMilliseconds);
            bool high = level < V(simulation, pin);
            if (high != last)
            {
                edges.Add((simulation.Time, high));
                last = high;
            }
        }
        var periods = edges.Zip(edges.Skip(1), (start, end) => (start.High, Seconds: end.Time - start.Time)).ToList();
        return (periods.Where(period => period.High).Average(period => period.Seconds),
            periods.Where(period => !period.High).Average(period => period.Seconds));
    }

    [Theory(DisplayName = "Part limits: a Schmitt-trigger gate with a resistor and a capacitor oscillates between the data sheet's typical thresholds")]
    [InlineData("cd40106", "A", "G", null, 1.9, 2.9)]
    [InlineData("cd4093", "A", "J", null, 1.9, 2.9)] // the other input high
    [InlineData("cd4093", "A", "J", "B", 2.3, 3.3)] // both inputs together
    public void CmosRelaxationOscillator(string type, string input, string output, string? tied, double negative, double positive)
    {
        var design = new Design().Part("supply", "dc-supply", ("volts", 5)).Part("u1", type)
            .Part("r1", "resistor", ("ohms", 100_000)).Part("c1", "capacitor", ("farads", 1e-6))
            .Wire("supply.+", "u1.VDD").Wire("supply.-", "u1.VSS", "c1.2")
            .Wire($"u1.{output}", "r1.1").Wire($"u1.{input}", "r1.2", "c1.1");
        if ("cd4093" == type)
        {
            design.Wire(null == tied ? "supply.+" : $"u1.{input}", "u1.B");
        }
        var simulation = design.Build();
        Assert.Empty(simulation.Warnings);
        var (high, low) = Periods(simulation, $"u1.{output}", 2.5, 500, 0.1);
        const double Seconds = 0.1; // R C
        Assert.Equal(Seconds * Math.Log((5 - negative) / (5 - positive)), high, 0.02 * high);
        Assert.Equal(Seconds * Math.Log(positive / negative), low, 0.02 * low);
    }

    [Fact(DisplayName = "Part limits: a 74LS14 input rising slowly switches at 1.6 V and falling at 0.8 V, and reads high when open")]
    public void TtlSchmittThresholds()
    {
        var simulation = new Design().Part("supply", "dc-supply", ("volts", 5)).Part("u1", "74ls14")
            .Part("pot", "potentiometer", ("ohms", 1000), ("position", 0))
            .Wire("supply.+", "u1.VCC", "pot.3").Wire("supply.-", "u1.GND", "pot.1").Wire("pot.W", "u1.1A").Build();
        var pot = simulation.Part<PotentiometerState>("pot");
        double SwitchingVolts(bool rising)
        {
            for (int step = 0; 1000 >= step; ++step)
            {
                pot.Position = (rising ? step : 1000 - step) / 1000.0;
                if (rising == V(simulation, "u1.1Y") < 1) return V(simulation, "u1.1A");
            }
            return double.NaN;
        }
        Assert.InRange(SwitchingVolts(true), 1.6, 1.62);
        Assert.InRange(SwitchingVolts(false), 0.78, 0.8);
        Assert.InRange(V(simulation, "u1.2Y"), 0, 0.1); // 2A is open
    }

    [Theory(DisplayName = "Part limits: a CD4511B lights a segment through a resistor with the data sheet's typical output voltage, at 3.3, 5, and 10 V")]
    [InlineData(5, 100)]
    [InlineData(5, 220)]
    [InlineData(10, 470)]
    [InlineData(3.3, 47)]
    public void Cd4511Drive(double supplyVolts, double ohms)
    {
        var simulation = new Design().Part("supply", "dc-supply", ("volts", supplyVolts)).Part("u1", "cd4511")
            .Part("r1", "resistor", ("ohms", ohms)).Part("led", "led")
            .Wire("supply.+", "u1.VDD", "u1.LT", "u1.BL", "u1.A").Wire("supply.-", "u1.VSS", "u1.LE", "u1.B", "u1.C", "u1.D", "led.K")
            .Wire("u1.b", "r1.1").Wire("r1.2", "led.A").Build();
        Assert.Empty(simulation.Warnings);
        double milliamps = simulation.Part<LedState>("led").Milliamps, drop = supplyVolts - V(simulation, "u1.b");
        Assert.InRange(V(simulation, "u1.a"), 0, 0.01); // a 1 has no segment a
        // The data sheet's typical drops at 5 V and at 10 V, by current.
        double[] amps = [5, 10, 15, 20, 25], at5 = [0.75, 0.90, 1.05, 1.25, 1.45], at10 = [0.75, 0.85, 0.95, 1.10, 1.25];
        Assert.InRange(milliamps, 5, 25);
        var expected = 10 == supplyVolts ? at10 : at5;
        int upper = Array.FindIndex(amps, point => point >= milliamps);
        double fraction = (milliamps - amps[upper - 1]) / 5;
        Assert.Equal(expected[upper - 1] + fraction * (expected[upper] - expected[upper - 1]), drop, 0.06);
    }

    [Fact(DisplayName = "Part limits: a CD4015B's two registers in a chain shift a bit through eight stages, one a clock, at 3.3 V")]
    public void Cd4015Chain()
    {
        var simulation = new Design().Part("supply", "dc-supply", ("volts", 3.3)).Part("u1", "cd4015")
            .Part("clock", "slide-switch").Part("data", "slide-switch", ("position", 1))
            .Wire("supply.+", "u1.VDD", "clock.3", "data.3").Wire("supply.-", "u1.VSS", "u1.RSTA", "u1.RSTB", "clock.1", "data.1")
            .Wire("clock.2", "u1.CLKA", "u1.CLKB").Wire("data.2", "u1.DA").Wire("u1.Q4A", "u1.DB").Build();
        Assert.Empty(simulation.Warnings);
        string[] stages = ["Q1A", "Q2A", "Q3A", "Q4A", "Q1B", "Q2B", "Q3B", "Q4B"];
        for (int clock = 0; 8 > clock; ++clock)
        {
            simulation.Part<IPartControls>("clock").Set(0, 1);
            Assert.Equal([clock], Enumerable.Range(0, 8).Where(stage => 1.65 < V(simulation, $"u1.{stages[stage]}")));
            simulation.Part<IPartControls>("clock").Set(0, 0);
            simulation.Part<IPartControls>("data").Set(0, 0);
        }
    }

    [Theory(DisplayName = "Part limits: a 555's output is as far from its supplies as in the data sheet, at the current its load takes")]
    [InlineData("ne555", 360, 1.40, 495, 0.05)]      // 10 mA each way
    [InlineData("ne555", 180, 1.43, 245, 0.10)]      // 20 mA each way
    [InlineData("lmc555", 2350, 0.3, 587.5, 0.3)]    // 2 mA high, 8 mA low
    public void TimerOutput(string type, double highOhms, double highDrop, double lowOhms, double low)
    {
        // Each switch position puts one load across the output; TRIG and THR together make the timer an inverter.
        var simulation = new Design().Part("supply", "dc-supply", ("volts", 5)).Part("u1", type).Part("input", "slide-switch")
            .Part("side", "slide-switch").Part("up", "resistor", ("ohms", lowOhms)).Part("down", "resistor", ("ohms", highOhms))
            .Wire("supply.+", "u1.VCC", "u1.RESET", "input.1", "up.1").Wire("supply.-", "u1.GND", "input.3", "down.1")
            .Wire("input.2", "u1.TRIG", "u1.THR").Wire("u1.OUT", "side.2").Wire("side.1", "up.2").Wire("side.3", "down.2").Build();
        Assert.Empty(simulation.Warnings);
        Assert.Equal(low, V(simulation, "u1.OUT"), 0.01);
        simulation.Part<IPartControls>("side").Set(0, 1);
        simulation.Part<IPartControls>("input").Set(0, 1);
        Assert.Equal(highDrop, 5 - V(simulation, "u1.OUT"), 0.03);
    }

    [Theory(DisplayName = "Part limits: a closed analog switch has the data sheet's typical resistance at its supply, VEE included")]
    [InlineData("cd4066", "1A", "1B", 5, 0, 470)]
    [InlineData("cd4066", "1A", "1B", 10, 0, 180)]
    [InlineData("cd4066", "1A", "1B", 15, 0, 125)]
    [InlineData("cd4016", "1A", "1B", 10, 0, 250)]
    [InlineData("cd4051", "COM", "CH0", 5, 0, 470)]
    [InlineData("cd4051", "COM", "CH0", 5, 5, 180)]
    [InlineData("cd4053", "ACOM", "AX", 5, 10, 125)]
    public void SwitchResistance(string type, string from, string to, double supplyVolts, double negativeVolts, double ohms)
    {
        bool multiplexer = type is "cd4051" or "cd4053";
        var design = new Design().Part("supply", "dc-supply", ("volts", supplyVolts)).Part("u1", type)
            .Part("load", "resistor", ("ohms", 1000))
            .Wire("supply.+", "u1.VDD", $"u1.{from}").Wire("supply.-", "u1.VSS", "load.2").Wire($"u1.{to}", "load.1");
        if (!multiplexer)
        {
            design.Wire("supply.+", "u1.1CTRL");
        }
        else
        {
            design.Wire("supply.-", "u1.INH", "u1.A", "u1.B", "u1.C");
            if (0 < negativeVolts)
            {
                design.Part("negative", "dc-supply", ("volts", negativeVolts)).Wire("negative.+", "supply.-")
                    .Wire("negative.-", "u1.VEE");
            }
            else
            {
                design.Wire("supply.-", "u1.VEE");
            }
        }
        var simulation = design.Build();
        Assert.Empty(simulation.Warnings);
        Assert.Equal(supplyVolts * 1000 / (1000 + ohms), V(simulation, "load.1"), 0.01);
    }

    [Fact(DisplayName = "Part limits: a multiplexer with VEE open works with a warning, and with VEE above VSS does nothing")]
    public void MultiplexerNegativeSupply()
    {
        Design Mux() => new Design().Part("supply", "dc-supply", ("volts", 5)).Part("u1", "cd4051")
            .Part("load", "resistor", ("ohms", 1000)).Wire("supply.+", "u1.VDD", "u1.COM")
            .Wire("supply.-", "u1.VSS", "u1.INH", "u1.A", "u1.B", "u1.C", "load.2").Wire("u1.CH0", "load.1");
        var open = Mux().Build();
        Assert.Contains("VEE", Assert.Single(open.Warnings));
        Assert.InRange(V(open, "load.1"), 3.3, 3.5);
        var high = Mux().Wire("supply.+", "u1.VEE").Build();
        Assert.Contains("VEE", Assert.Single(high.Warnings));
        Assert.InRange(V(high, "load.1"), 0, 0.01);
    }

    [Fact(DisplayName = "Part limits: a 2N7000's body diode conducts from source to drain with the gate off")]
    public void MosfetBodyDiode()
    {
        CircuitSimulation Bench(string positive, string negative) => new Design().Part("supply", "dc-supply", ("volts", 5))
            .Part("q1", "2n7000").Part("r1", "resistor", ("ohms", 432)).Wire("supply.+", "r1.1").Wire("r1.2", $"q1.{positive}")
            .Wire("supply.-", $"q1.{negative}").Wire($"q1.S", "q1.G").Build();
        var forward = Bench("S", "D");
        Assert.Equal(0.68, V(forward, "q1.S") - V(forward, "q1.D"), 0.01); // 10 mA
        var blocked = Bench("D", "S");
        Assert.InRange(V(blocked, "q1.D"), 4.9, 5);
    }

    [Fact(DisplayName = "Part limits: a 2N7000 between two pull-ups shifts levels both ways between 3.3 V and 5 V")]
    public void MosfetLevelShifter()
    {
        var simulation = new Design().Part("low", "dc-supply", ("volts", 3.3)).Part("high", "dc-supply", ("volts", 5))
            .Part("q1", "2n7000").Part("r1", "resistor", ("ohms", 10_000)).Part("r2", "resistor", ("ohms", 10_000))
            .Part("lowSide", "slide-switch", ("position", 1)).Part("highSide", "slide-switch", ("position", 1))
            .Wire("low.-", "high.-", "lowSide.1", "highSide.1").Wire("low.+", "q1.G", "r1.1").Wire("high.+", "r2.1")
            .Wire("q1.S", "r1.2", "lowSide.2").Wire("q1.D", "r2.2", "highSide.2").Build();
        Assert.InRange(V(simulation, "q1.S"), 3.2, 3.31);
        Assert.InRange(V(simulation, "q1.D"), 4.9, 5);
        simulation.Part<IPartControls>("lowSide").Set(0, 0);
        Assert.InRange(V(simulation, "q1.D"), 0, 0.1);
        simulation.Part<IPartControls>("lowSide").Set(0, 1);
        simulation.Part<IPartControls>("highSide").Set(0, 0);
        Assert.InRange(V(simulation, "q1.S"), 0, 0.1);
    }
}
