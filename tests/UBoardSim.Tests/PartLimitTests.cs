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
}
