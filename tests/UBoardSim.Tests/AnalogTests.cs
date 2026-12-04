// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.Tests;

public class AnalogTests
{
    private static readonly PartLibrary Library = PartLibrary.Builtin();

    /// <summary>
    /// A design of parts joined only by wires, each part far from the others so no leg lands in another's hole.
    /// Settings follow the part as (name, value) pairs.
    /// </summary>
    private sealed class Design
    {
        public Project Project { get; } = new();

        public Design Part(string id, string type, params (string Name, object Value)[] settings)
        {
            int x = 100 * Project.Parts.Count;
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
                part.Params = settings.ToDictionary(setting => setting.Name, setting => setting.Value is string text
                    ? Project.Value(text)
                    : Project.Value(Convert.ToDouble(setting.Value)));
            }
            Project.Parts.Add(part);
            return this;
        }

        public Design Wire(string from, params string[] to)
        {
            foreach (string end in to)
            {
                Project.Wires.Add(new Wire { From = from, To = end });
            }
            return this;
        }

        public CircuitSimulation Build() => new(Project, Library);
    }

    private static double V(CircuitSimulation simulation, string pin) => simulation.Volts(PinRef.Parse(pin));

    [Fact(DisplayName = "Analog: a capacitor charging through a resistor reaches 63 % of the supply after one time constant")]
    public void RcCharging()
    {
        var simulation = new Design()
            .Part("supply", "dc-supply", ("volts", 5))
            .Part("r1", "resistor", ("ohms", 10_000))
            .Part("c1", "capacitor-electrolytic", ("farads", 100e-6))
            .Wire("supply.+", "r1.1").Wire("r1.2", "c1.+").Wire("c1.-", "supply.-")
            .Build();
        Assert.Empty(simulation.Warnings);
        Assert.Equal(0, V(simulation, "c1.+"), 3);
        simulation.RunMilliseconds(1000); // RC = 1 s
        Assert.Equal(5 * (1 - Math.Exp(-1)), V(simulation, "c1.+"), 1);
        Assert.InRange(V(simulation, "c1.+"), 3.14, 3.18);
        simulation.RunMilliseconds(9000);
        Assert.InRange(V(simulation, "c1.+"), 4.99, 5.0);
    }

    [Fact(DisplayName = "Analog: a potentiometer divides its supply at the wiper's position, and turning it moves the wiper's voltage")]
    public void PotentiometerDivides()
    {
        var simulation = new Design()
            .Part("supply", "dc-supply", ("volts", 5))
            .Part("pot1", "potentiometer", ("ohms", 10_000), ("position", 0.5))
            .Wire("supply.+", "pot1.1").Wire("pot1.3", "supply.-")
            .Build();
        Assert.Empty(simulation.Warnings);
        Assert.Equal(2.5, V(simulation, "pot1.W"), 3);
        var pot = simulation.Part<PotentiometerState>("pot1");
        pot.Position = 0.2;
        Assert.Equal(4.0, V(simulation, "pot1.W"), 3);
        pot.Position = 1.5;
        Assert.Equal(1, pot.Position);
        Assert.Equal(0, V(simulation, "pot1.W"), 3);
    }

    [Fact(DisplayName = "Analog: a pushbutton's legs 1 and 2 are joined, as are 3 and 4, and pressing it joins the pairs")]
    public void PushbuttonJoins()
    {
        var simulation = new Design()
            .Part("supply", "dc-supply", ("volts", 5))
            .Part("r1", "resistor", ("ohms", 10_000))
            .Part("sw1", "pushbutton")
            .Wire("supply.+", "r1.1").Wire("r1.2", "sw1.1").Wire("sw1.4", "supply.-")
            .Build();
        Assert.Equal(5, V(simulation, "sw1.2"), 3);
        Assert.Equal(0, V(simulation, "sw1.3"), 3);
        var button = simulation.Part<PushbuttonState>("sw1");
        button.Press();
        Assert.True(button.IsPressed);
        Assert.Equal(0, V(simulation, "sw1.2"), 3);
        button.Release();
        Assert.Equal(5, V(simulation, "sw1.2"), 3);
    }

    [Fact(DisplayName = "Analog: an NE555 astable at R1 = 1 kΩ, R2 = 10 kΩ, C = 10 µF: high 0.693(R1 + R2)C, low 0.693 R2 C")]
    public void Timer555Astable()
    {
        var simulation = new Design()
            .Part("supply", "dc-supply", ("volts", 5))
            .Part("u1", "ne555")
            .Part("r1", "resistor", ("ohms", 1000))
            .Part("r2", "resistor", ("ohms", 10_000))
            .Part("c1", "capacitor-electrolytic", ("farads", 10e-6))
            .Wire("supply.+", "u1.VCC", "u1.RESET", "r1.1")
            .Wire("supply.-", "u1.GND", "c1.-")
            .Wire("r1.2", "u1.DIS", "r2.1")
            .Wire("r2.2", "u1.THR", "u1.TRIG", "c1.+")
            .Build();
        Assert.Empty(simulation.Warnings);
        // Sample the output every 0.1 ms for 1 s and time the high and low periods after the first.
        var edges = new List<(double Time, bool High)>();
        bool last = V(simulation, "u1.OUT") > 2.5;
        for (int i = 0; 10_000 > i; ++i)
        {
            simulation.RunMilliseconds(0.1);
            bool high = V(simulation, "u1.OUT") > 2.5;
            if (high != last)
            {
                edges.Add((simulation.Time, high));
                last = high;
            }
        }
        Assert.True(4 <= edges.Count, $"{edges.Count} edges");
        var highs = edges.Zip(edges.Skip(1)).Where(pair => pair.First.High).Select(pair => pair.Second.Time - pair.First.Time).ToList();
        var lows = edges.Zip(edges.Skip(1)).Where(pair => !pair.First.High).Select(pair => pair.Second.Time - pair.First.Time).ToList();
        Assert.InRange(highs.Average(), 0.693 * 11_000 * 10e-6 * 0.97, 0.693 * 11_000 * 10e-6 * 1.03);
        Assert.InRange(lows.Average(), 0.693 * 10_000 * 10e-6 * 0.97, 0.693 * 10_000 * 10e-6 * 1.03);
        Assert.InRange(V(simulation, "u1.CV"), 3.3, 3.4); // 2/3 of 5 V
    }

    [Fact(DisplayName = "Analog: an LM358 non-inverting amplifier with a gain of 2, and its output limited 1.5 V below V+")]
    public void OpAmpAmplifier()
    {
        Design Amplifier(double inputVolts) => new Design()
            .Part("supply", "dc-supply", ("volts", 12))
            .Part("source", "dc-supply", ("volts", inputVolts))
            .Part("u1", "lm358")
            .Part("rf", "resistor", ("ohms", 10_000))
            .Part("rg", "resistor", ("ohms", 10_000))
            .Wire("supply.+", "u1.V+").Wire("supply.-", "u1.V-", "source.-", "rg.2")
            .Wire("source.+", "u1.1IN+")
            .Wire("u1.1OUT", "rf.1").Wire("rf.2", "u1.1IN-", "rg.1");
        var linear = Amplifier(2).Build();
        Assert.Empty(linear.Warnings);
        Assert.Equal(4.0, V(linear, "u1.1OUT"), 2);
        Assert.Equal(2.0, V(linear, "u1.1IN-"), 3);
        var saturated = Amplifier(6).Build();
        Assert.InRange(V(saturated, "u1.1OUT"), 10.45, 10.5); // 10.5 V behind 50 Ω, into the 20 kΩ feedback path
    }

    [Fact(DisplayName = "Analog: an LM393 comparator's open-collector output: pulled up while + is above −, low otherwise")]
    public void Comparator()
    {
        Design Compare(double plus, double minus) => new Design()
            .Part("supply", "dc-supply", ("volts", 5))
            .Part("a", "dc-supply", ("volts", plus))
            .Part("b", "dc-supply", ("volts", minus))
            .Part("u1", "lm393")
            .Part("pull", "resistor", ("ohms", 10_000))
            .Wire("supply.+", "u1.VCC", "pull.1").Wire("supply.-", "u1.GND", "a.-", "b.-")
            .Wire("a.+", "u1.1IN+").Wire("b.+", "u1.1IN-").Wire("pull.2", "u1.1OUT");
        Assert.Equal(5.0, V(Compare(3, 2).Build(), "u1.1OUT"), 2);
        Assert.InRange(V(Compare(2, 3).Build(), "u1.1OUT"), 0, 0.05);
    }

    [Fact(DisplayName = "Analog: a 7805 makes 5 V from 12 V and powers what is on its output; too low an input is reported")]
    public void Regulator()
    {
        Design Regulated(double input) => new Design()
            .Part("supply", "dc-supply", ("volts", input))
            .Part("u1", "reg-7805")
            .Part("r1", "resistor", ("ohms", 330))
            .Part("led1", "led", ("color", "red"))
            .Wire("supply.+", "u1.IN").Wire("supply.-", "u1.GND", "led1.K")
            .Wire("u1.OUT", "r1.1").Wire("r1.2", "led1.A");
        var good = Regulated(12).Build();
        Assert.Empty(good.Warnings);
        Assert.Equal(5.0, V(good, "u1.OUT"), 6);
        Assert.True(good.Part<LedState>("led1").IsOn);
        var low = Regulated(6).Build();
        Assert.Single(low.Warnings);
        Assert.Equal(4.0, V(low, "u1.OUT"), 6);
    }

    [Fact(DisplayName = "Analog: a ULN2003A channel sinks a 12 V LED's current while its input is high")]
    public void Darlington()
    {
        Design Driver(bool on) => new Design()
            .Part("supply", "dc-supply", ("volts", 12))
            .Part("logic", "dc-supply", ("volts", on ? 5 : 0))
            .Part("u1", "uln2003")
            .Part("r1", "resistor", ("ohms", 1000))
            .Part("led1", "led", ("color", "red"))
            .Wire("supply.-", "u1.E", "logic.-").Wire("supply.+", "u1.COM", "r1.1")
            .Wire("logic.+", "u1.1B").Wire("r1.2", "led1.A").Wire("led1.K", "u1.1C");
        var on = Driver(true).Build();
        Assert.Empty(on.Warnings);
        Assert.InRange(on.Part<LedState>("led1").Milliamps, 8, 10); // (12 - 1.8 - 0.9) / (1000 + 20 + 10)
        Assert.False(Driver(false).Build().Part<LedState>("led1").IsOn);
    }

    [Fact(DisplayName = "Analog: a bench supply with neither terminal on ground or a supply is reported")]
    public void FloatingSupply()
    {
        var simulation = new Design()
            .Part("uno", "arduino-uno-r3")
            .Part("supply", "dc-supply", ("volts", 9))
            .Build();
        Assert.Contains(simulation.Warnings, warning => warning.StartsWith("supply:", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Analog: a 1N4148 conducts forward at 0.6 V plus 14 Ω and blocks in reverse")]
    public void SignalDiode()
    {
        CircuitSimulation Circuit(bool forward) => new Design()
            .Part("supply", "dc-supply", ("volts", 5))
            .Part("d1", "1n4148")
            .Part("r1", "resistor", ("ohms", 1000))
            .Wire("supply.+", forward ? "d1.A" : "d1.K").Wire(forward ? "d1.K" : "d1.A", "r1.1").Wire("r1.2", "supply.-")
            .Build();
        var on = Circuit(true);
        Assert.Empty(on.Warnings);
        double amps = 4.4 / 1014;
        Assert.Equal(5 - 0.6 - 14 * amps, V(on, "d1.K"), 3);
        var meter = on.CreateAmmeter("d1")!;
        Assert.Equal(amps, meter.Instant, 6);
        Assert.Equal(0, V(Circuit(false), "r1.1"), 3);
    }

    [Fact(DisplayName = "Analog: a 1N4733A zener holds 4.76 V plus 7 Ω times its current, 5.1 V at its 49 mA test current")]
    public void ZenerRegulates()
    {
        // 12 V through 147 Ω: (12 - 4.757) / 154 = 47 mA.
        var simulation = new Design()
            .Part("supply", "dc-supply", ("volts", 12))
            .Part("r1", "resistor", ("ohms", 147))
            .Part("z1", "1n4733a")
            .Wire("supply.+", "r1.1").Wire("r1.2", "z1.K").Wire("z1.A", "supply.-")
            .Build();
        double knee = 5.1 - 0.049 * 7, amps = (12 - knee) / 154;
        Assert.Equal(knee + 7 * amps, V(simulation, "z1.K"), 3);
        Assert.InRange(V(simulation, "z1.K"), 5.07, 5.1);
        Assert.Equal(-amps, simulation.CreateAmmeter("z1")!.Instant, 5);
    }

    [Theory(DisplayName = "Analog: a 2N3904 or 2N3906 with 1 MΩ on its base runs active at beta 200; with 1 kΩ it saturates; with its base open it is off")]
    [InlineData(false)]
    [InlineData(true)]
    public void TransistorRegions(bool pnp)
    {
        // An NPN's emitter on ground and collector through 1 kΩ to 5 V; a PNP's emitter on 5 V and collector through
        // 1 kΩ to ground. The base resistor goes to the other supply.
        CircuitSimulation Circuit(double? baseOhms)
        {
            var design = new Design()
                .Part("supply", "dc-supply", ("volts", 5))
                .Part("q1", pnp ? "2n3906" : "2n3904")
                .Part("rc", "resistor", ("ohms", 1000))
                .Part("rb", "resistor", ("ohms", baseOhms ?? 1000))
                .Wire(pnp ? "supply.+" : "supply.-", "q1.E")
                .Wire("q1.C", "rc.1").Wire("rc.2", pnp ? "supply.-" : "supply.+");
            if (null != baseOhms) design.Wire("q1.B", "rb.1").Wire("rb.2", pnp ? "supply.-" : "supply.+");
            return design.Build();
        }
        double Across(CircuitSimulation simulation) =>
            Math.Abs(V(simulation, "rc.1") - V(simulation, "rc.2"));
        // Active: base current (5 - 0.65) / (1 MΩ + 100 Ω), collector current 200 times it.
        var active = Circuit(1e6);
        Assert.Empty(active.Warnings);
        double collector = 200 * 4.35 / (1e6 + 100);
        Assert.Equal(collector * 1000, Across(active), 3);
        Assert.Equal(collector, active.CreateAmmeter("q1")!.Instant, 6);
        // Saturated: the collector at VCE(sat) (0.2 V, 0.25 V) from the emitter plus 0.1 Ω times about 4.8 mA.
        var saturated = Circuit(1000);
        double vce = Math.Abs(V(saturated, "q1.C") - V(saturated, "q1.E"));
        Assert.InRange(vce, pnp ? 0.25 : 0.2, (pnp ? 0.25 : 0.2) + 0.001);
        Assert.Equal(0, Across(Circuit(null)), 3);
    }
}
