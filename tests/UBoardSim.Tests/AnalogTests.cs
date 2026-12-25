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

    /// <summary>The voltage from the second pin to the first.</summary>
    private static double V(CircuitSimulation simulation, string pin, string reference) => V(simulation, pin) - V(simulation, reference);

    [Fact(DisplayName = "Analog: the KYX-3101B is common anode: a segment lights when its pin is pulled LOW through 330 Ω, and either common pin feeds it")]
    public void Kyx3101bCommonAnode()
    {
        var simulation = new Design()
            .Part("supply", "dc-supply", ("volts", 5))
            .Part("ds1", "kyx-3101b")
            .Part("ra", "resistor", ("ohms", 330))
            .Part("rb", "resistor", ("ohms", 330))
            .Part("rc", "resistor", ("ohms", 330))
            .Part("rd", "resistor", ("ohms", 330))
            .Part("rdp", "resistor", ("ohms", 330))
            .Wire("supply.+", "ds1.COM", "rd.2").Wire("ds1.a", "ra.1").Wire("ds1.b", "rb.1").Wire("ds1.c", "rc.1")
            .Wire("ds1.d", "rd.1").Wire("ds1.LDP", "rdp.1").Wire("supply.-", "ra.2", "rb.2", "rc.2", "rdp.2")
            .Build();
        Assert.Empty(simulation.Warnings);
        simulation.RunMilliseconds(1);
        var display = simulation.Part<SevenSegmentState>("ds1");
        // a, b, and c pulled LOW light (a 7); d held HIGH stays dark; the left decimal point is bit 8.
        Assert.Equal(0b1_0000_0111, display.LitSegments);
        Assert.Equal('7', display.Digit);
        Assert.InRange(simulation.Volts(PinRef.Parse("ds1.COM2")), 4.99, 5.0);
    }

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

    [Fact(DisplayName = "Analog: an inductor's current rises through a resistor with the time constant L / R, to what its winding lets pass, and falls on through a diode")]
    public void InductorCurrent()
    {
        var simulation = new Design()
            .Part("supply", "dc-supply", ("volts", 5))
            .Part("sw", "pushbutton")
            .Part("l1", "inductor", ("henries", 0.1), ("ohms", 10))
            .Part("r1", "resistor", ("ohms", 90))
            .Part("d1", "1n5817")
            .Wire("supply.+", "sw.1").Wire("sw.3", "l1.1", "d1.K").Wire("l1.2", "r1.1").Wire("r1.2", "supply.-", "d1.A")
            .Build();
        Assert.Empty(simulation.Warnings);
        double Amps() => V(simulation, "r1.1") / 90;
        simulation.RunMilliseconds(5);
        Assert.Equal(0, Amps(), 6);
        simulation.Part<PushbuttonState>("sw").Press();
        simulation.RunMilliseconds(1); // L / R = 1 ms
        Assert.InRange(Amps(), 0.049 * (1 - Math.Exp(-1)), 0.051 * (1 - Math.Exp(-1)));
        simulation.RunMilliseconds(20);
        Assert.Equal(0.05, Amps(), 3);
        // The current cannot stop at once: it goes on through the diode, which holds the coil's end below ground.
        simulation.Part<PushbuttonState>("sw").Release();
        simulation.RunMilliseconds(0.1);
        Assert.InRange(Amps(), 0.043, 0.0455);
        Assert.InRange(V(simulation, "l1.1"), -0.36, -0.3);
        simulation.RunMilliseconds(20);
        Assert.Equal(0, Amps(), 5);
    }

    [Fact(DisplayName = "Analog: a capacitor that finished charging long ago discharges from its full voltage along its RC curve when a button connects a resistor across it")]
    public void SettledCapacitorDischarges()
    {
        var simulation = new Design()
            .Part("supply", "dc-supply", ("volts", 5))
            .Part("r1", "resistor", ("ohms", 10_000))
            .Part("r2", "resistor", ("ohms", 10_000))
            .Part("c1", "capacitor-electrolytic", ("farads", 100e-6))
            .Part("sw", "pushbutton")
            .Wire("supply.+", "r1.1").Wire("r1.2", "c1.+", "sw.1").Wire("sw.3", "r2.1").Wire("supply.-", "c1.-", "r2.2")
            .Build();
        Assert.Empty(simulation.Warnings);
        simulation.RunMilliseconds(15_000); // settled after about 10 s; idle for the last 5
        Assert.InRange(V(simulation, "c1.+"), 4.999, 5.0);
        simulation.Part<PushbuttonState>("sw").Press();
        simulation.RunMilliseconds(1);
        // The Thevenin source is 2.5 V behind 5 kOhm, so RC = 0.5 s: 1 ms moves the capacitor 0.2 % of the way.
        Assert.Equal(2.5 + 2.5 * Math.Exp(-0.001 / 0.5), V(simulation, "c1.+"), 0.001);
        simulation.RunMilliseconds(499);
        Assert.Equal(2.5 + 2.5 * Math.Exp(-1), V(simulation, "c1.+"), 0.01);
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

    [Fact(DisplayName = "Analog: an op-amp whose output turns on a transistor that pulls down its own + input never settles, and the run says so once")]
    public void SolverWarnsWhenUnsettled()
    {
        var simulation = new Design()
            .Part("supply", "dc-supply", ("volts", 5))
            .Part("u1", "lm358")
            .Part("q1", "2n3904")
            .Part("rp", "resistor", ("ohms", 10_000))
            .Part("ra", "resistor", ("ohms", 10_000))
            .Part("rb", "resistor", ("ohms", 10_000))
            .Wire("supply.+", "u1.V+", "rp.1", "ra.1").Wire("supply.-", "u1.V-", "q1.E", "rb.2")
            .Wire("ra.2", "rb.1", "u1.1IN-").Wire("rp.2", "u1.1IN+", "q1.C").Wire("u1.1OUT", "q1.B")
            .Build();
        Assert.Empty(simulation.Warnings);
        simulation.PowerOn();
        simulation.RunMilliseconds(5);
        var warning = Assert.Single(simulation.SolverWarnings);
        Assert.Contains("u1.1IN+", warning);
        Assert.Contains("unknown", warning);
        // The op-amp's + input and what its output drives have no voltage; the divider on its - input has.
        foreach (string pin in new[] { "u1.1IN+", "u1.1OUT" })
        {
            Assert.True(simulation.IsUnknown(PinRef.Parse(pin)), pin);
            Assert.InRange(V(simulation, pin), -0.5, 5.5);
        }
        Assert.False(simulation.IsUnknown(PinRef.Parse("u1.1IN-")));
        Assert.Equal(2.5, V(simulation, "u1.1IN-"), 2);
        Assert.DoesNotContain("u1.1IN-", warning);
        using var meter = simulation.CreateVoltmeter(PinRef.Parse("u1.1IN+"), PinRef.Parse("supply.-"));
        Assert.True(meter.Unknown);

        var settled = new Design()
            .Part("supply", "dc-supply", ("volts", 12))
            .Part("u1", "lm358")
            .Part("rf", "resistor", ("ohms", 10_000))
            .Part("rg", "resistor", ("ohms", 10_000))
            .Wire("supply.+", "u1.V+", "u1.1IN+").Wire("supply.-", "u1.V-", "rg.2")
            .Wire("u1.1OUT", "rf.1").Wire("rf.2", "u1.1IN-", "rg.1")
            .Build();
        settled.PowerOn();
        settled.RunMilliseconds(5);
        Assert.Empty(settled.SolverWarnings);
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

    [Fact(DisplayName = "Analog: a bench supply wired into the board's circuit without a common ground is reported; an isolated one grounds its own circuit")]
    public void FloatingSupply()
    {
        var joined = new Design()
            .Part("uno", "arduino-uno-r3")
            .Part("supply", "dc-supply", ("volts", 9))
            .Part("r1", "resistor", ("ohms", 1000))
            .Wire("supply.+", "r1.1").Wire("r1.2", "uno.D2")
            .Build();
        Assert.Contains(joined.Warnings, warning => warning.StartsWith("supply:", StringComparison.Ordinal));
        var isolated = new Design()
            .Part("uno", "arduino-uno-r3")
            .Part("supply", "dc-supply", ("volts", 9))
            .Part("r1", "resistor", ("ohms", 1000))
            .Wire("supply.+", "r1.1").Wire("r1.2", "supply.-")
            .Build();
        Assert.DoesNotContain(isolated.Warnings, warning => warning.StartsWith("supply:", StringComparison.Ordinal));
        Assert.Equal(9, V(isolated, "r1.1"), 3);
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
        // Saturated: the datasheet's maximum VCE(sat) (0.2 V, 0.25 V) is reached at its 10 mA test current; at about
        // 4.8 mA the collector is within 1 mV of it.
        var saturated = Circuit(1000);
        double vce = Math.Abs(V(saturated, "q1.C") - V(saturated, "q1.E"));
        Assert.Equal(pnp ? 0.25 : 0.2, vce, 0.001);
        Assert.Equal(0, Across(Circuit(null)), 3);
    }

    [Fact(DisplayName = "Analog: a TIP120 Darlington runs at beta 1000 and saturates at its datasheet's 2.0 V at 3 A")]
    public void PowerDarlington()
    {
        CircuitSimulation Circuit(double baseOhms) => new Design()
            .Part("supply", "dc-supply", ("volts", 5))
            .Part("q1", "tip120")
            .Part("rc", "resistor", ("ohms", 100))
            .Part("rb", "resistor", ("ohms", baseOhms))
            .Wire("supply.-", "q1.E").Wire("q1.C", "rc.1").Wire("rc.2", "supply.+")
            .Wire("q1.B", "rb.1").Wire("rb.2", "supply.+")
            .Build();
        // Active: (5 - 1.2) / (10 MΩ + 10 Ω) on the base, 1000 times it in the collector.
        double collector = 1000 * 3.8 / (10e6 + 10);
        Assert.Equal(collector, Circuit(10e6).CreateAmmeter("q1")!.Instant, 6);
        // Saturated: 2.0 V less 0.1 Ω times 3 A, plus 0.1 Ω times the collector current.
        var saturated = Circuit(10_000);
        double knee = 2.0 - 3 * 0.1, amps = (5 - knee) / 100.1;
        Assert.Equal(knee + 0.1 * amps, V(saturated, "q1.C"), 3);
    }

    [Fact(DisplayName = "Analog: a 2N7000 is open below 2.1 V on its gate and about 1.72 Ω at 5 V")]
    public void MosfetSwitches()
    {
        CircuitSimulation Circuit(double gateVolts) => new Design()
            .Part("supply", "dc-supply", ("volts", 5))
            .Part("gate", "dc-supply", ("volts", gateVolts))
            .Part("q1", "2n7000")
            .Part("rd", "resistor", ("ohms", 100))
            .Wire("supply.-", "q1.S", "gate.-").Wire("gate.+", "q1.G").Wire("q1.D", "rd.1").Wire("rd.2", "supply.+")
            .Build();
        Assert.Equal(5, V(Circuit(2), "q1.D"), 3);
        // 1/1.8 S at 4.5 V rising to 1/1.2 S at 10 V.
        double siemens = 1 / 1.8 + (5 - 4.5) / (10 - 4.5) * (1 / 1.2 - 1 / 1.8), ohms = 1 / siemens;
        // Its parabola up to the 0.82 A of saturation takes the drain about 1 mV further.
        var on = Circuit(5);
        double drain = V(on, "q1.D"), amps = (5 - drain) / 100;
        Assert.InRange(drain, 5 * ohms / (100 + ohms), 5 * ohms / (100 + ohms) + 0.002);
        Assert.Equal(drain * siemens - drain * drain * siemens * siemens / (4 * 0.82), amps, 5);
        Assert.Equal(amps, on.CreateAmmeter("q1")!.Instant, 5);
    }

    [Theory(DisplayName = "Analog: a 2N7000 in saturation passes the current of its gate voltage, whatever its drain voltage")]
    [InlineData(3, 0.075)]
    [InlineData(4, 0.40)]
    [InlineData(5, 0.82)]
    [InlineData(6, 1.27)]
    [InlineData(8, 2.13)]
    public void MosfetSaturates(double gateVolts, double amps)
    {
        double Amps(double supplyVolts) => new Design()
            .Part("supply", "dc-supply", ("volts", supplyVolts))
            .Part("gate", "dc-supply", ("volts", gateVolts))
            .Part("q1", "2n7000")
            .Part("rd", "resistor", ("ohms", 1))
            .Wire("supply.-", "q1.S", "gate.-").Wire("gate.+", "q1.G").Wire("q1.D", "rd.1").Wire("rd.2", "supply.+")
            .Build().CreateAmmeter("q1")!.Instant;
        Assert.Equal(amps, Amps(10), 4);
        Assert.Equal(amps, Amps(15), 4);
        // At a drain voltage of 0.1 V, near its on resistance, it passes far less.
        Assert.InRange(Amps(0.1), 0.01, 0.6 * 0.1);
    }

    [Fact(DisplayName = "Analog: a 2N7000 as a source follower settles where its channel passes the load's current")]
    public void MosfetSourceFollower()
    {
        // 75 mA through 40 Ω at a VGS of 3 V: the gate at 6 V puts S at 3 V.
        var simulation = new Design()
            .Part("supply", "dc-supply", ("volts", 12))
            .Part("gate", "dc-supply", ("volts", 6))
            .Part("q1", "2n7000")
            .Part("rs", "resistor", ("ohms", 40))
            .Wire("supply.-", "gate.-", "rs.2").Wire("gate.+", "q1.G").Wire("q1.D", "supply.+").Wire("q1.S", "rs.1")
            .Build();
        Assert.Equal(3, V(simulation, "q1.S"), 3);
    }

    [Theory(DisplayName = "Analog: a KBP02M bridge gives the same output with either polarity on its AC leads, less two diode drops")]
    [InlineData(false)]
    [InlineData(true)]
    public void BridgeRectifies(bool reversed)
    {
        var simulation = new Design()
            .Part("supply", "dc-supply", ("volts", 10))
            .Part("br1", "kbp02m")
            .Part("rl", "resistor", ("ohms", 1000))
            .Wire("supply.+", reversed ? "br1.AC2" : "br1.AC1").Wire("supply.-", reversed ? "br1.AC1" : "br1.AC2")
            .Wire("br1.+", "rl.1").Wire("rl.2", "br1.-")
            .Build();
        double amps = (10 - 1.4) / 1000.6;
        Assert.Equal(1000 * amps, V(simulation, "br1.+") - V(simulation, "br1.-"), 3);
    }

    [Fact(DisplayName = "Analog: a C106B1 SCR fires from its gate, stays on with the gate released, and turns off when its anode current stops")]
    public void ScrLatches()
    {
        // 12 V through 1 kΩ to the anode (about 11 mA, above the 0.19 mA holding current); one button feeds the gate
        // through 100 kΩ (about 0.11 mA, above the 15 µA trigger current), the other shorts the anode to the cathode.
        var simulation = new Design()
            .Part("supply", "dc-supply", ("volts", 12))
            .Part("scr", "c106b1")
            .Part("rl", "resistor", ("ohms", 1000))
            .Part("rg", "resistor", ("ohms", 100_000))
            .Part("fire", "pushbutton")
            .Part("reset", "pushbutton")
            .Wire("supply.+", "rl.1", "fire.1").Wire("rl.2", "scr.A", "reset.1").Wire("fire.3", "rg.1").Wire("rg.2", "scr.G")
            .Wire("reset.3", "supply.-").Wire("scr.K", "supply.-")
            .Build();
        Assert.Equal(12, V(simulation, "scr.A"), 3);
        var fire = simulation.Part<PushbuttonState>("fire");
        var reset = simulation.Part<PushbuttonState>("reset");
        fire.Press();
        fire.Release();
        double amps = (12 - 1.0) / 1000.3;
        Assert.Equal(1.0 + 0.3 * amps, V(simulation, "scr.A"), 3);
        Assert.Equal(amps, simulation.CreateAmmeter("scr")!.Instant, 5);
        reset.Press();
        reset.Release();
        Assert.Equal(12, V(simulation, "scr.A"), 3);
    }

    [Theory(DisplayName = "Analog: diodes match their datasheets' forward voltages")]
    [InlineData("1n4150", 0.010, 0.66, 0.74)]
    [InlineData("1n4150", 0.100, 0.82, 0.92)]
    [InlineData("1n4150", 0.200, 0.87, 1.0)]
    [InlineData("1n5404", 3.0, 0.7, 1.0)]
    [InlineData("1n5408", 3.0, 0.7, 1.0)]
    public void DiodeForwardVolts(string type, double amps, double minimum, double maximum)
    {
        // About the test current from the 30 V bench supply through a resistor.
        double supplyVolts = 30, ohms = (supplyVolts - (minimum + maximum) / 2) / amps;
        var simulation = new Design()
            .Part("supply", "dc-supply", ("volts", supplyVolts))
            .Part("d1", type)
            .Part("r1", "resistor", ("ohms", ohms))
            .Wire("supply.+", "r1.1").Wire("r1.2", "d1.A").Wire("d1.K", "supply.-")
            .Build();
        Assert.InRange(V(simulation, "d1.A"), minimum, maximum);
    }

    [Fact(DisplayName = "Analog: a 1N751A holds 5.1 V at its 20 mA test current")]
    public void Zener751()
    {
        var simulation = new Design()
            .Part("supply", "dc-supply", ("volts", 12))
            .Part("r1", "resistor", ("ohms", 345))
            .Part("z1", "1n751a")
            .Wire("supply.+", "r1.1").Wire("r1.2", "z1.K").Wire("z1.A", "supply.-")
            .Build();
        Assert.Equal(5.1, V(simulation, "z1.K"), 2);
    }

    [Theory(DisplayName = "Analog: an LM317 or LM337 with 240 Ω and 720 Ω holds OUT at 1.25 V × (1 + 720 / 240) plus the ADJ current through 720 Ω")]
    [InlineData("lm317t")]
    [InlineData("lm317lz")]
    [InlineData("lm337t")]
    public void AdjustableRegulator(string type)
    {
        // OUT to ADJ through 240 Ω, ADJ to ground through 720 Ω, 1 kΩ of load; IN at ±15 V.
        bool negative = "lm337t" == type;
        var simulation = new Design()
            .Part("supply", "dc-supply", ("volts", 15))
            .Part("u1", type)
            .Part("r1", "resistor", ("ohms", 240))
            .Part("r2", "resistor", ("ohms", 720))
            .Part("rl", "resistor", ("ohms", 1000))
            .Wire(negative ? "supply.-" : "supply.+", "u1.IN")
            .Wire("u1.OUT", "r1.1", "rl.1").Wire("r1.2", "u1.ADJ", "r2.1")
            .Wire("r2.2", "rl.2", negative ? "supply.+" : "supply.-")
            .Build();
        Assert.Empty(simulation.Warnings);
        double ground = negative ? V(simulation, "supply.+") : V(simulation, "supply.-");
        double expected = negative ? -1.25 * 4 - 65e-6 * 720 : 1.25 * 4 + 50e-6 * 720;
        Assert.Equal(expected, V(simulation, "u1.OUT") - ground, 3);
        Assert.Equal(negative ? -1.25 : 1.25, V(simulation, "u1.OUT") - V(simulation, "u1.ADJ"), 3);
    }

    [Fact(DisplayName = "Analog: an LM317 asked for more than its input allows stays 2 V below IN")]
    public void AdjustableRegulatorDropout()
    {
        // 1.25 V × (1 + 2400 / 240) = 13.75 V asked for from 12 V.
        var simulation = new Design()
            .Part("supply", "dc-supply", ("volts", 12))
            .Part("u1", "lm317t")
            .Part("r1", "resistor", ("ohms", 240))
            .Part("r2", "resistor", ("ohms", 2400))
            .Wire("supply.+", "u1.IN").Wire("u1.OUT", "r1.1").Wire("r1.2", "u1.ADJ", "r2.1").Wire("r2.2", "supply.-")
            .Build();
        Assert.InRange(V(simulation, "u1.OUT"), 10 - 0.01, 10);
    }

    [Theory(DisplayName = "Analog: an LM317 or LM337 passes no more than its current limit, and less with over 15 V across it")]
    [InlineData("lm317t", 10, 2.2)]
    [InlineData("lm317t", 30, 1.12)]
    [InlineData("lm317lz", 10, 0.2)]
    [InlineData("lm337t", 10, 2.2)]
    public void AdjustableRegulatorLimit(string type, double inputVolts, double amps)
    {
        // OUT short-circuited through 0.01 Ω, ADJ on the common line: the whole input voltage is across the regulator.
        bool negative = "lm337t" == type;
        var simulation = new Design()
            .Part("supply", "dc-supply", ("volts", inputVolts))
            .Part("u1", type)
            .Part("rl", "resistor", ("ohms", 0.01))
            .Wire(negative ? "supply.-" : "supply.+", "u1.IN")
            .Wire("u1.OUT", "rl.1").Wire("u1.ADJ", "rl.2", negative ? "supply.+" : "supply.-")
            .Build();
        Assert.Equal(negative ? -amps : amps, V(simulation, "u1.OUT", "u1.ADJ") / 0.01, 2);
    }

    [Theory(DisplayName = "Analog: an LM317 or LM337 with less than its minimum load current lets OUT drift toward IN")]
    [InlineData("lm317t", 3.5e-3)]
    [InlineData("lm317lz", 1.5e-3)]
    [InlineData("lm337t", 1.5e-3)]
    public void AdjustableRegulatorMinimumLoad(string type, double minimumAmps)
    {
        // Only a resistor from OUT to ADJ on the common line: OUT is at 1.25 V, or where the minimum current through it puts OUT if that is higher.
        bool negative = "lm337t" == type;
        double Output(double ohms)
        {
            var simulation = new Design()
                .Part("supply", "dc-supply", ("volts", 12))
                .Part("u1", type)
                .Part("rl", "resistor", ("ohms", ohms))
                .Wire(negative ? "supply.-" : "supply.+", "u1.IN")
                .Wire("u1.OUT", "rl.1").Wire("u1.ADJ", "rl.2", negative ? "supply.+" : "supply.-")
                .Build();
            return Math.Abs(V(simulation, "u1.OUT", "u1.ADJ"));
        }
        Assert.Equal(1.25, Output(240), 3);
        Assert.Equal(minimumAmps * 2000, Output(2000), 3);
        // Next to no load: as near to IN as it gets.
        Assert.InRange(Output(1e6), 9.99, 10.01);
    }

    [Theory(DisplayName = "Analog: an LM317 charges an output capacitor at its current limit, then regulates, without solver warnings")]
    [InlineData(1e-6, 47)]
    [InlineData(1e-6, 1e6)]
    [InlineData(1000e-6, 1000)]
    public void AdjustableRegulatorStart(double farads, double loadOhms)
    {
        var simulation = new Design()
            .Part("supply", "dc-supply", ("volts", 9))
            .Part("u1", "lm317t")
            .Part("r1", "resistor", ("ohms", 240)).Part("r2", "resistor", ("ohms", 720))
            .Part("rl", "resistor", ("ohms", loadOhms)).Part("c1", "capacitor", ("farads", farads))
            .Wire("supply.+", "u1.IN").Wire("u1.OUT", "r1.1", "rl.1", "c1.1").Wire("r1.2", "u1.ADJ", "r2.1")
            .Wire("r2.2", "rl.2", "c1.2", "supply.-")
            .Build();
        // 1000 uF at 2.2 A: 2.2 V in the first millisecond.
        simulation.RunMilliseconds(1);
        if (1e-3 == farads) Assert.InRange(V(simulation, "u1.OUT", "supply.-"), 2.0, 2.3);
        simulation.RunMilliseconds(9);
        Assert.InRange(V(simulation, "u1.OUT", "supply.-"), 5.02, 5.06);
        Assert.Empty(simulation.SolverWarnings);
    }

    [Theory(DisplayName = "Analog: an LM336-2.5's ADJ on a 10 kΩ potentiometer trims it by about 120 mV each way, and 70 mV with a diode at each end")]
    [InlineData(false, 0.100, 0.130)]
    [InlineData(true, 0.055, 0.085)]
    public void VoltageReferenceTrim(bool diodes, double least, double most)
    {
        double Volts(double upper, double lower)
        {
            var design = new Design()
                .Part("supply", "dc-supply", ("volts", 5))
                .Part("r1", "resistor", ("ohms", 1000))
                .Part("u1", "lm336-2.5")
                .Part("top", "resistor", ("ohms", upper)).Part("bottom", "resistor", ("ohms", lower))
                .Wire("supply.+", "r1.1").Wire("supply.-", "u1.-")
                .Wire("top.2", "bottom.1", "u1.ADJ");
            if (diodes)
            {
                design.Part("d1", "1n4148").Part("d2", "1n4148")
                    .Wire("r1.2", "u1.+", "d1.A").Wire("d1.K", "top.1").Wire("bottom.2", "d2.A").Wire("d2.K", "u1.-");
            }
            else
            {
                design.Wire("r1.2", "u1.+", "top.1").Wire("bottom.2", "u1.-");
            }
            return V(design.Build(), "u1.+", "u1.-");
        }
        Assert.InRange(Volts(1, 9999) - 2.490, least, most);
        Assert.InRange(2.490 - Volts(9999, 1), least, most);
    }

    [Fact(DisplayName = "Analog: an LM336-2.5 fed 1 mA holds its typical 2.490 V")]
    public void VoltageReference()
    {
        // (5 - 2.49) / 2510 Ω = 1 mA.
        var simulation = new Design()
            .Part("supply", "dc-supply", ("volts", 5))
            .Part("r1", "resistor", ("ohms", 2510))
            .Part("u1", "lm336-2.5")
            .Wire("supply.+", "r1.1").Wire("r1.2", "u1.+").Wire("u1.-", "supply.-")
            .Build();
        Assert.Equal(2.490, V(simulation, "u1.+"), 4);
    }

    [Theory(DisplayName = "Analog: an LM386 on 9 V sits at 4.5 V and gains 20, or 200 with GAIN1 and GAIN8 joined")]
    [InlineData(false, 0.1, 20)]
    [InlineData(true, 0.01, 200)]
    public void AudioAmplifier(bool gainPinsJoined, double inputVolts, double gain)
    {
        var design = new Design()
            .Part("supply", "dc-supply", ("volts", 9))
            .Part("signal", "dc-supply", ("volts", inputVolts))
            .Part("u1", "lm386")
            .Wire("supply.+", "u1.VS").Wire("supply.-", "u1.GND", "u1.-IN", "signal.-").Wire("signal.+", "u1.+IN");
        if (gainPinsJoined) design.Wire("u1.GAIN1", "u1.GAIN8");
        var simulation = design.Build();
        Assert.Empty(simulation.Warnings);
        Assert.Equal(4.5 + gain * inputVolts, V(simulation, "u1.VOUT"), 3);
    }

    [Fact(DisplayName = "Analog: an MC1488 on ±9 V drives its outputs to ±7 V, inverting (a NAND for its two-input units), and an MC1489 turns its output low above 1.25 V and high again below 1.0 V")]
    public void LineDriverAndReceiver()
    {
        // The driver's ±9 V from two supplies around ground; the receiver's input from a third supply.
        var simulation = new Design()
            .Part("plus", "dc-supply", ("volts", 9))
            .Part("minus", "dc-supply", ("volts", 9))
            .Part("logic", "dc-supply", ("volts", 5))
            .Part("u1", "mc1488")
            .Part("u2", "mc1489")
            .Part("level", "potentiometer", ("ohms", 10_000))
            .Wire("plus.-", "minus.+", "logic.-", "u1.GND", "u2.GND", "u1.1A", "u1.2A", "level.1")
            .Wire("plus.+", "u1.VCC+").Wire("minus.-", "u1.VCC-")
            .Wire("logic.+", "u2.VCC", "u1.2B", "u1.3A", "u1.3B", "level.3").Wire("level.W", "u2.1A")
            .Build();
        Assert.Empty(simulation.Warnings);
        Assert.Equal(7, V(simulation, "u1.1Y"), 3);
        Assert.Equal(7, V(simulation, "u1.2Y"), 3);
        Assert.Equal(-7, V(simulation, "u1.3Y"), 3);
        var level = simulation.Part<PotentiometerState>("level");
        // The wiper's voltage with the receiver's 5 kΩ on it, from the bottom of the track.
        double Wiper(double position)
        {
            double top = 10e3 * (1 - position), bottom = 10e3 * position, load = bottom * 5e3 / (bottom + 5e3);
            return 5 * load / (top + load);
        }
        double Position(double volts)
        {
            double lowPosition = 0, highPosition = 1;
            for (int i = 0; 60 > i; ++i)
            {
                double middle = (lowPosition + highPosition) / 2;
                if (Wiper(middle) < volts) lowPosition = middle; else highPosition = middle;
            }
            return lowPosition;
        }
        level.Position = Position(0.9);
        Assert.Equal(4, V(simulation, "u2.1Y"), 3);
        level.Position = Position(1.2);
        Assert.Equal(4, V(simulation, "u2.1Y"), 3);
        level.Position = Position(1.3);
        Assert.Equal(0.2, V(simulation, "u2.1Y"), 3);
        level.Position = Position(1.1);
        Assert.Equal(0.2, V(simulation, "u2.1Y"), 3);
        level.Position = Position(0.95);
        Assert.Equal(4, V(simulation, "u2.1Y"), 3);
    }

    [Fact(DisplayName = "Analog: a MAX232's driver puts ±7 V on its output, and a receiver wired to it gives the input back")]
    public void Max232Loopback()
    {
        CircuitSimulation Circuit(bool high) => new Design()
            .Part("logic", "dc-supply", ("volts", 5))
            .Part("u1", "max232")
            .Wire("logic.+", "u1.VCC").Wire("logic.-", "u1.GND").Wire(high ? "logic.+" : "logic.-", "u1.T1IN")
            .Wire("u1.T1OUT", "u1.R1IN")
            .Build();
        var high = Circuit(true);
        Assert.Equal(-7, V(high, "u1.T1OUT"), 1);
        Assert.Equal(3.5, V(high, "u1.R1OUT"), 3);
        var low = Circuit(false);
        Assert.Equal(7, V(low, "u1.T1OUT"), 1);
        Assert.Equal(0.4, V(low, "u1.R1OUT"), 3);
    }

    [Theory(DisplayName = "Analog: monostables with 10 kΩ and 10 µF give K × R × C, and the retriggerable ones restart on a second trigger 30 ms in")]
    [InlineData("74ls123", 0.45, true)]
    [InlineData("74ls122", 0.45, true)]
    [InlineData("74ls221", 0.693, false)]
    [InlineData("cd4538", 1.0, true)]
    public void Monostable(string type, double constant, bool retriggerable)
    {
        // A pushbutton to ground makes the trigger: on release for the 74LS chips (B rising, with A on ground), on the
        // press for the CD4538B (−TR falling, with +TR on ground).
        bool cmos = "cd4538" == type;
        string Pin(string name) => $"u1.{name}";
        var design = new Design()
            .Part("supply", "dc-supply", ("volts", 5))
            .Part("u1", type)
            .Part("rt", "resistor", ("ohms", 10_000))
            .Part("ct", "capacitor-electrolytic", ("farads", 10e-6))
            .Part("sw1", "pushbutton")
            .Wire("supply.-", "sw1.3")
            .Wire("supply.+", "rt.1");
        if (cmos)
        {
            design.Part("pull", "resistor", ("ohms", 10_000))
                .Wire("supply.+", Pin("VDD"), Pin("~CD1"), "pull.1").Wire("pull.2", Pin("-TR1"), "sw1.1")
                .Wire("supply.-", Pin("VSS"), Pin("CX1"), Pin("+TR1"), "ct.-").Wire("rt.2", Pin("RXCX1"), "ct.+");
        }
        else if ("74ls122" == type)
        {
            design.Wire("supply.+", Pin("VCC")).Wire("supply.-", Pin("GND"), Pin("A1"), "ct.-").Wire("sw1.1", Pin("B1"))
                .Wire("rt.2", Pin("REXT/CEXT"), "ct.+");
        }
        else
        {
            design.Wire("supply.+", Pin("VCC")).Wire("supply.-", Pin("GND"), Pin("1A"), "ct.-").Wire("sw1.1", Pin("1B"))
                .Wire("rt.2", Pin("1REXT/CEXT"), "ct.+");
        }
        var simulation = design.Build();
        Assert.Empty(simulation.Warnings);
        string q = cmos ? "u1.Q1" : "74ls122" == type ? "u1.Q" : "u1.1Q";
        var button = simulation.Part<PushbuttonState>("sw1");
        bool High() => V(simulation, q) > 2.5;
        simulation.RunMilliseconds(1);
        Assert.False(High());
        double width = constant * 10_000 * 10e-6;
        double Trigger()
        {
            button.Press();
            button.Release();
            return simulation.Time;
        }
        double start = Trigger();
        Assert.True(High());
        double second = 0;
        while (High() && 1 > simulation.Time - start)
        {
            if (0 == second && 0.030 <= simulation.Time - start) second = Trigger();
            simulation.RunMilliseconds(0.1);
        }
        double expected = retriggerable ? second - start + width : width;
        Assert.InRange(simulation.Time - start, expected * 0.98, expected * 1.02 + 0.0002);
    }

    [Fact(DisplayName = "Analog: a CD4046B's VCO with 100 kΩ and 500 pF runs at 10 kHz at VDD / 2, and a second CD4046B locks to it through phase comparator II")]
    public void PhaseLockedLoop()
    {
        // u1 runs free at VCOIN = 2.5 V (a 10 kΩ divider); u2 follows it, PC2OUT through 10 kΩ onto 1 µF at VCOIN.
        var design = new Design()
            .Part("supply", "dc-supply", ("volts", 5))
            .Part("u1", "cd4046").Part("u2", "cd4046")
            .Part("top", "resistor", ("ohms", 10_000)).Part("bottom", "resistor", ("ohms", 10_000))
            .Part("r1a", "resistor", ("ohms", 100_000)).Part("c1a", "capacitor", ("farads", 500e-12))
            .Part("r1b", "resistor", ("ohms", 100_000)).Part("c1b", "capacitor", ("farads", 500e-12))
            .Part("r3", "resistor", ("ohms", 10_000)).Part("c2", "capacitor", ("farads", 1e-6))
            .Wire("supply.+", "u1.VDD", "u2.VDD", "top.1")
            .Wire("supply.-", "u1.VSS", "u2.VSS", "u1.INH", "u2.INH", "bottom.2", "r1a.2", "r1b.2", "c2.2", "u1.SIGIN")
            .Wire("top.2", "bottom.1", "u1.VCOIN")
            .Wire("u1.R1", "r1a.1").Wire("u1.C1A", "c1a.1").Wire("u1.C1B", "c1a.2")
            .Wire("u2.R1", "r1b.1").Wire("u2.C1A", "c1b.1").Wire("u2.C1B", "c1b.2")
            .Wire("u1.VCOOUT", "u1.COMPIN", "u2.SIGIN").Wire("u2.VCOOUT", "u2.COMPIN")
            .Wire("u2.PC2OUT", "r3.1").Wire("r3.2", "c2.1", "u2.VCOIN");
        var simulation = design.Build();
        Assert.Empty(simulation.Warnings);
        double Hertz(string pin, double seconds)
        {
            int rising = 0;
            bool last = V(simulation, pin) > 2.5;
            double start = simulation.Time;
            while (seconds > simulation.Time - start)
            {
                simulation.RunMilliseconds(0.01);
                bool now = V(simulation, pin) > 2.5;
                if (now && !last) ++rising;
                last = now;
            }
            return rising / seconds;
        }
        Assert.InRange(Hertz("u1.VCOOUT", 0.1), 9_900, 10_100);
        simulation.RunMilliseconds(300);
        Assert.InRange(Hertz("u2.VCOOUT", 0.1), 9_900, 10_100);
        Assert.InRange(V(simulation, "u2.VCOIN"), 2.4, 2.6);
    }

    [Theory(DisplayName = "Analog: a CD4046B's SFOUT follows VCOIN 1.8 V below it, and INH turns it off")]
    [InlineData(4, false, 2.2)]
    [InlineData(3, false, 1.2)]
    [InlineData(1, false, 0)]
    [InlineData(4, true, 0)]
    public void PhaseLockedLoopFollower(double inputVolts, bool inhibited, double expected)
    {
        var simulation = new Design()
            .Part("supply", "dc-supply", ("volts", 5))
            .Part("input", "dc-supply", ("volts", inputVolts))
            .Part("u1", "cd4046")
            .Part("r1", "resistor", ("ohms", 100_000)).Part("c1", "capacitor", ("farads", 1e-9))
            .Part("rs", "resistor", ("ohms", 10_000))
            .Wire("supply.+", "u1.VDD").Wire("supply.-", "u1.VSS", "input.-", "rs.2", "r1.2", "u1.SIGIN", "u1.COMPIN")
            .Wire(inhibited ? "supply.+" : "supply.-", "u1.INH")
            .Wire("input.+", "u1.VCOIN").Wire("u1.R1", "r1.1").Wire("u1.C1A", "c1.1").Wire("u1.C1B", "c1.2")
            .Wire("u1.SFOUT", "rs.1")
            .Build();
        Assert.Equal(expected, V(simulation, "u1.SFOUT", "u1.VSS"), 1);
    }

    [Fact(DisplayName = "Analog: a CD4046B's zener holds 5.5 V at 50 µA and 40 Ω more a further milliampere")]
    public void PhaseLockedLoopZener()
    {
        double Volts(double amps) => V(new Design()
            .Part("supply", "dc-supply", ("volts", 12))
            .Part("u1", "cd4046").Part("rz", "resistor", ("ohms", (12 - 5.5) / amps))
            .Wire("supply.+", "u1.VDD", "rz.1").Wire("supply.-", "u1.VSS").Wire("rz.2", "u1.ZENER")
            .Build(), "u1.ZENER", "u1.VSS");
        Assert.Equal(5.5, Volts(50e-6), 3);
        Assert.Equal(5.5 + 40 * 1e-3, Volts(1.05e-3), 3);
    }

    [Theory(DisplayName = "Analog: an LM3900 inverting amplifier biased by 2 MΩ into its + input sets its output from the difference of its input currents")]
    [InlineData(1.0)]
    [InlineData(1.2)]
    public void NortonAmplifier(double inputVolts)
    {
        // 15 V; + input through 2 MΩ from VCC; the source through 100 kΩ and the output through 1 MΩ into the − input.
        var simulation = new Design()
            .Part("supply", "dc-supply", ("volts", 15))
            .Part("source", "dc-supply", ("volts", inputVolts))
            .Part("u1", "lm3900")
            .Part("rb", "resistor", ("ohms", 2e6)).Part("rin", "resistor", ("ohms", 100e3)).Part("rf", "resistor", ("ohms", 1e6))
            .Wire("supply.+", "u1.VCC", "rb.1").Wire("supply.-", "u1.GND", "source.-")
            .Wire("rb.2", "u1.1IN+").Wire("source.+", "rin.1").Wire("rin.2", "u1.1IN-", "rf.1").Wire("rf.2", "u1.1OUT")
            .Build();
        Assert.Empty(simulation.Warnings);
        // Ideally the − input sits at 0.6 V and the feedback current makes up the difference of the input currents; the
        // open-loop gain of 2,800 moves it a few millivolts, and the output by up to 50 mV.
        double mirrored = (15 - 0.6) / (2e6 + 100), input = (inputVolts - 0.6) / 100e3;
        double expected = 0.6 + 1e6 * (mirrored + 30e-9 - input);
        Assert.Equal(expected, V(simulation, "u1.1OUT"), 0.05);
        Assert.Equal(0.6, V(simulation, "u1.1IN-"), 0.01);
    }

    /// <summary>A DC motor across a bench supply, + to + unless <paramref name="reversed"/>.</summary>
    private static CircuitSimulation MotorOn(double volts, bool reversed = false)
    {
        var simulation = new Design()
            .Part("supply", "dc-supply", ("volts", volts))
            .Part("m1", "dc-motor")
            .Wire("supply.+", reversed ? "m1.-" : "m1.+").Wire("supply.-", reversed ? "m1.+" : "m1.-")
            .Build();
        Assert.Empty(simulation.Warnings);
        return simulation;
    }

    [Fact(DisplayName = "Motor: at start the RF-300FA draws its stall current, the supply over its winding resistance, the datasheet's 0.39 A at 3 V")]
    public void MotorStallCurrent()
    {
        var simulation = MotorOn(3);
        var motor = simulation.Part<MotorState>("m1");
        var spec = UBoardSim.Circuit.Electrical.DcMotorSpec.Rf300fa;
        Assert.Equal(0, motor.Rpm);
        // The current rises through the winding's inductance (0.2 ms) while the rotor has barely moved (its
        // mechanical time constant is about 26 ms): its peak is within 6 % of V / R.
        double peak = 0;
        for (int i = 0; 30 > i; ++i)
        {
            simulation.RunMilliseconds(0.1);
            peak = Math.Max(peak, motor.Milliamps / 1000);
        }
        Assert.InRange(peak, 0.94 * 3 / spec.Ohms, 3 / spec.Ohms);
        Assert.Equal(0.39, 3 / spec.Ohms, 0.005);
        Assert.InRange(motor.Rpm, 1, 1000); // turning, and speeding up
    }

    [Fact(DisplayName = "Motor: with no load at its nominal 3 V the RF-300FA reaches the datasheet's 3500 RPM drawing 22 mA")]
    public void MotorNoLoad()
    {
        var simulation = MotorOn(3);
        var motor = simulation.Part<MotorState>("m1");
        simulation.RunMilliseconds(100);
        double partWay = motor.Rpm;
        simulation.RunMilliseconds(300);
        Assert.InRange(partWay, 2500, motor.Rpm);
        Assert.InRange(motor.Rpm, 3500 * 0.98, 3500 * 1.02);
        Assert.InRange(motor.Milliamps, 22 * 0.98, 22 * 1.02);
        Assert.InRange(motor.Turns, 15, 25); // about 0.4 s at up to 58 revolutions a second
    }

    [Fact(DisplayName = "Motor: reversing the supply's polarity turns the motor the other way at the same speed")]
    public void MotorReverses()
    {
        var forward = MotorOn(3);
        var backward = MotorOn(3, reversed: true);
        forward.RunMilliseconds(400);
        backward.RunMilliseconds(400);
        double ahead = forward.Part<MotorState>("m1").Rpm, behind = backward.Part<MotorState>("m1").Rpm;
        Assert.InRange(ahead, 3400, 3600);
        Assert.Equal(-ahead, behind, 1);
        Assert.Equal(-forward.Part<MotorState>("m1").Milliamps, backward.Part<MotorState>("m1").Milliamps, 0.01);
        Assert.True(0 > backward.Part<MotorState>("m1").Turns);
    }

    [Fact(DisplayName = "Motor: a spinning motor cut off from its supply shows its back EMF, proportional to its speed, across its leads as it coasts to a stop")]
    public void MotorBackEmf()
    {
        var simulation = new Design()
            .Part("supply", "dc-supply", ("volts", 3))
            .Part("sw", "pushbutton")
            .Part("m1", "dc-motor")
            .Wire("supply.+", "sw.1").Wire("sw.3", "m1.+").Wire("supply.-", "m1.-")
            .Build();
        Assert.Empty(simulation.Warnings);
        var motor = simulation.Part<MotorState>("m1");
        var spec = UBoardSim.Circuit.Electrical.DcMotorSpec.Rf300fa;
        simulation.Part<PushbuttonState>("sw").Press();
        double Across() => V(simulation, "m1.+") - V(simulation, "m1.-");
        simulation.RunMilliseconds(400);
        // Running, the voltage across the leads is the winding's drop plus the back EMF.
        Assert.Equal(Across(), motor.Milliamps / 1000 * spec.Ohms + motor.Motor.BackEmf, 0.001);
        simulation.Part<PushbuttonState>("sw").Release();
        simulation.RunMilliseconds(1);
        double radians = motor.Rpm * 2 * Math.PI / 60;
        Assert.InRange(Across(), 2.7, 2.9);
        Assert.Equal(spec.TorqueConstant * radians, Across(), 0.01);
        Assert.InRange(Math.Abs(motor.Milliamps), 0, 0.01);
        simulation.RunMilliseconds(200);
        double slower = motor.Rpm * 2 * Math.PI / 60;
        Assert.InRange(slower, 1, 0.9 * radians);
        Assert.Equal(spec.TorqueConstant * slower, Across(), 0.01);
        simulation.RunMilliseconds(2000);
        Assert.Equal(0, motor.Rpm);
        Assert.Equal(0, Across(), 0.001);
    }
}
