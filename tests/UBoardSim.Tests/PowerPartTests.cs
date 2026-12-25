// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.Tests;

/// <summary>The parts that power a board from USB or a battery: a lithium cell, its charger, a low-dropout regulator, and the MOSFET and diode
/// that choose between the two.</summary>
public class PowerPartTests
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
                part.Legs = new() { [definition.Pins[0].Name] = new(x, 0), [definition.Pins[1].Name] = new(x + 10, 0) };
            }
            if (0 < settings.Length) part.Params = settings.ToDictionary(setting => setting.Name, setting => Project.Value(setting.Value));
            project.Parts.Add(part);
            return this;
        }

        public Design Wire(string from, params string[] to)
        {
            foreach (string end in to) project.Wires.Add(new Wire { From = from, To = end });
            return this;
        }

        public CircuitSimulation Build() => new(project, Library);
    }

    private static double V(CircuitSimulation simulation, string pin) => simulation.Volts(PinRef.Parse(pin));

    private static double Amps(CircuitSimulation simulation, string part) => simulation.CreateAmmeter(part)!.Instant;

    [Theory(DisplayName = "Power: an AP2112K holds 3.3 V, follows a low input 0.42 Ω below it, and folds back to 50 mA into a short")]
    [InlineData(5, 33, 3.3, 0.1)]
    [InlineData(3.4, 6.6, 3.198, 0.4845)]
    [InlineData(5, 0.1, 0.0051, 0.0508)]
    [InlineData(2.4, 33, 0, 0)]
    public void Ap2112(double volts, double ohms, double output, double amps)
    {
        var simulation = new Design().Part("supply", "dc-supply", ("volts", volts)).Part("u1", "ap2112k-3.3").Part("load", "resistor", ("ohms", ohms))
            .Wire("supply.+", "u1.VIN", "u1.EN").Wire("supply.-", "u1.GND", "load.2").Wire("u1.VOUT", "load.1").Build();
        Assert.Empty(simulation.Warnings);
        Assert.Equal(output, V(simulation, "u1.VOUT"), 0.002);
        Assert.Equal(amps, Amps(simulation, "u1"), 0.002);
    }

    [Fact(DisplayName = "Power: an AP2112K is off with EN open or low, and discharges its output")]
    public void Ap2112Enable()
    {
        var open = new Design().Part("supply", "dc-supply", ("volts", 5)).Part("u1", "ap2112k-3.3").Part("up", "resistor", ("ohms", 10_000))
            .Wire("supply.+", "u1.VIN", "up.1").Wire("supply.-", "u1.GND").Wire("up.2", "u1.VOUT").Build();
        Assert.InRange(V(open, "u1.VOUT"), 0, 0.05);
        var switched = new Design().Part("supply", "dc-supply", ("volts", 5)).Part("u1", "ap2112k-3.3").Part("s", "slide-switch", ("position", 0))
            .Wire("supply.+", "u1.VIN", "s.1").Wire("supply.-", "u1.GND", "s.3").Wire("s.2", "u1.EN").Build();
        double first = V(switched, "u1.VOUT");
        switched.Part<IPartControls>("s").Set(0, 1);
        double second = V(switched, "u1.VOUT");
        Assert.Equal([0, 3.3], new[] { first, second }.Order(), (expected, actual) => 0.01 > Math.Abs(expected - actual));
    }

    [Theory(DisplayName = "Power: a DMG3415U has its typical on resistance at each gate voltage, and is open with the gate at the source")]
    [InlineData(4.5, 0.031)]
    [InlineData(2.5, 0.040)]
    [InlineData(1.8, 0.051)]
    [InlineData(0, 1e6)]
    public void PChannel(double gateVolts, double ohms)
    {
        var simulation = new Design().Part("supply", "dc-supply", ("volts", 5)).Part("gate", "dc-supply", ("volts", 5 - gateVolts))
            .Part("q1", "dmg3415u").Part("load", "resistor", ("ohms", 50))
            .Wire("supply.+", "q1.S").Wire("supply.-", "gate.-", "load.2").Wire("gate.+", "q1.G").Wire("q1.D", "load.1").Build();
        if (1 < ohms)
        {
            Assert.InRange(V(simulation, "q1.D"), 0, 0.001);
            return;
        }
        // The channel's parabola bends a little below the resistance at no current.
        Assert.Equal(ohms, (5 - V(simulation, "q1.D")) / (V(simulation, "q1.D") / 50), 0.0005);
        Assert.Equal(-0.1, Amps(simulation, "q1"), 0.001);
    }

    /// <summary>A Feather's supply: USB through a Schottky diode, or the battery through a P-channel MOSFET that USB turns off, to a regulator.</summary>
    private static CircuitSimulation Feather(double plugged) => new Design()
        .Part("usb", CircuitSimulation.UsbConnector, (CircuitSimulation.PluggedInParam, plugged))
        .Part("bat", CircuitSimulation.LithiumBattery, (CircuitSimulation.BatteryChargeParam, 60))
        .Part("d", "1n5817").Part("q", "dmg3415u").Part("rg", "resistor", ("ohms", 10_000)).Part("ldo", "ap2112k-3.3").Part("ren", "resistor", ("ohms", 10_000))
        .Part("load", "resistor", ("ohms", 33))
        .Part("chg", "mcp73831").Part("rprog", "resistor", ("ohms", 2000))
        .Wire("usb.VBUS", "d.A", "q.G", "rg.1", "chg.VDD").Wire("usb.GND", "rg.2", "ldo.GND", "load.2", "bat.-", "chg.VSS", "rprog.2")
        .Wire("d.K", "q.S", "ldo.VIN", "ren.1").Wire("ren.2", "ldo.EN").Wire("bat.+", "q.D", "chg.VBAT").Wire("ldo.VOUT", "load.1").Wire("chg.PROG", "rprog.1")
        .Build();

    [Fact(DisplayName = "Power: a Feather's supply runs from USB and charges its battery, then from the battery when the cable is pulled out")]
    public void UsbOrBattery()
    {
        var simulation = Feather(1);
        Assert.Empty(simulation.Warnings);
        Assert.Equal(3.3, V(simulation, "ldo.VOUT"), 0.002);
        Assert.InRange(V(simulation, "ldo.VIN"), 4.6, 4.75);
        Assert.Equal(0.5, Amps(simulation, "chg"), 0.001);
        Assert.Equal(-0.5, Amps(simulation, "bat"), 0.001);
        Assert.Equal(LithiumCharger.Stage.Charging, simulation.Part<LithiumCharger>("chg").State);

        var cable = simulation.Part<UsbCable>("usb");
        cable.Set(0, 0);
        Assert.Equal(0, V(simulation, "usb.VBUS"), 0.001);
        Assert.Equal(3.3, V(simulation, "ldo.VOUT"), 0.002);
        Assert.InRange(V(simulation, "ldo.VIN"), 3.8, 3.87);
        Assert.Equal(0.1, Amps(simulation, "bat"), 0.001);
        Assert.Equal(LithiumCharger.Stage.Off, simulation.Part<LithiumCharger>("chg").State);

        // Nearly empty, the battery takes the regulator into dropout.
        simulation.Part<LithiumCell>("bat").Set(0, 0);
        Assert.InRange(V(simulation, "ldo.VOUT"), 3.15, 3.25);
        cable.Set(0, 1);
        Assert.Equal(3.3, V(simulation, "ldo.VOUT"), 0.002);
        Assert.Equal(LithiumCharger.Stage.Charging, simulation.Part<LithiumCharger>("chg").State);

        // Started with the cable out, it is the same.
        Assert.Equal(3.3, V(Feather(0), "ldo.VOUT"), 0.002);
    }

    /// <summary>A charger at 5 V with an LED from VDD to STAT, and the cell or a resistor in its place.</summary>
    private static CircuitSimulation Charger(Func<Design, Design> load, double programOhms = 2000) => load(new Design()
        .Part("supply", "dc-supply", ("volts", 5)).Part("chg", "mcp73831").Part("rprog", "resistor", ("ohms", programOhms))
        .Part("led", "led").Part("r", "resistor", ("ohms", 1000))
        .Wire("supply.+", "chg.VDD", "r.1").Wire("r.2", "led.A").Wire("led.K", "chg.STAT").Wire("supply.-", "chg.VSS", "rprog.2").Wire("chg.PROG", "rprog.1")).Build();

    [Fact(DisplayName = "Power: an MCP73831 charges to 4.2 V by its PROG resistor, stops at 7.5 % of the current, and shows it on STAT")]
    public void ChargerStages()
    {
        CircuitSimulation WithCell(double charge, double programOhms = 2000) => Charger(design => design
            .Part("bat", CircuitSimulation.LithiumBattery, (CircuitSimulation.BatteryChargeParam, charge)).Wire("chg.VBAT", "bat.+").Wire("supply.-", "bat.-"), programOhms);

        var charging = WithCell(50);
        Assert.Equal(0.5, Amps(charging, "chg"), 0.001);
        Assert.True(charging.Part<LedState>("led").IsOn);
        Assert.Equal(0.1, Amps(WithCell(50, 10_000), "chg"), 0.001);
        // Near full, the voltage is held and the current falls.
        var topping = WithCell(97);
        Assert.Equal(4.2, V(topping, "chg.VBAT"), 0.002);
        Assert.InRange(Amps(topping, "chg"), 0.1, 0.25);
        var full = WithCell(100);
        Assert.Equal(LithiumCharger.Stage.Complete, full.Part<LithiumCharger>("chg").State);
        Assert.Equal(0, Amps(full, "chg"), 0.0001);
        Assert.False(full.Part<LedState>("led").IsOn);
        Assert.InRange(V(full, "chg.STAT"), 4.9, 5);
        // It charges again once the cell is below 96.5 % of 4.2 V.
        full.Part<LithiumCell>("bat").Set(0, 85);
        Assert.Equal(LithiumCharger.Stage.Complete, full.Part<LithiumCharger>("chg").State);
        full.Part<LithiumCell>("bat").Set(0, 60);
        Assert.Equal(LithiumCharger.Stage.Charging, full.Part<LithiumCharger>("chg").State);
    }

    [Fact(DisplayName = "Power: an MCP73831 sees that no battery is there, gives a flat cell a tenth of the current, and is off with PROG open")]
    public void ChargerLimits()
    {
        var none = Charger(design => design);
        Assert.Equal(LithiumCharger.Stage.NoBattery, none.Part<LithiumCharger>("chg").State);
        Assert.False(none.Part<LedState>("led").IsOn);
        // 20 Ω in the cell's place: 50 mA leaves it at 1 V, under the 2.8 V where the full current starts.
        var flat = Charger(design => design.Part("cell", "resistor", ("ohms", 20)).Wire("chg.VBAT", "cell.1").Wire("supply.-", "cell.2"));
        Assert.Equal(LithiumCharger.Stage.Precondition, flat.Part<LithiumCharger>("chg").State);
        Assert.Equal(0.05, Amps(flat, "chg"), 0.0005);
        Assert.True(flat.Part<LedState>("led").IsOn);
        var open = Charger(design => design, 10e6);
        Assert.Equal(LithiumCharger.Stage.Off, open.Part<LithiumCharger>("chg").State);
    }

    [Fact(DisplayName = "Power: a 7805 and a 7905 on nets that are not supplies regulate as on supplies, and a battery alone is its circuit's ground")]
    public void RegulatorsBehindResistors()
    {
        CircuitSimulation Behind(string type, double ohms, string high, string low) => new Design().Part("supply", "dc-supply", ("volts", 12))
            .Part("rs", "resistor", ("ohms", ohms)).Part("u1", type).Part("load", "resistor", ("ohms", 50))
            .Wire($"supply.{high}", "rs.1").Wire("rs.2", "u1.IN").Wire($"supply.{low}", "u1.GND", "load.2").Wire("u1.OUT", "load.1").Build();
        var positive = Behind("reg-7805", 10, "+", "-");
        Assert.Empty(positive.Warnings);
        Assert.Equal(5, V(positive, "u1.OUT"), 0.002);
        Assert.Equal(11, V(positive, "u1.IN"), 0.002);
        // 100 Ω leaves too little: 12 V = 100 Ω of the load's current, 2 V of dropout, and the load.
        Assert.Equal(10 / 150.05 * 50, V(Behind("reg-7805", 100, "+", "-"), "u1.OUT"), 0.002);
        var negative = Behind("reg-7905", 10, "-", "+");
        Assert.Equal(-5, V(negative, "u1.OUT") - V(negative, "u1.GND"), 0.002);
        Assert.Equal(-11, V(negative, "u1.IN") - V(negative, "u1.GND"), 0.002);

        var alone = new Design().Part("bat", CircuitSimulation.LithiumBattery, (CircuitSimulation.BatteryChargeParam, 100)).Part("r", "resistor", ("ohms", 41.85))
            .Wire("bat.+", "r.1").Wire("bat.-", "r.2").Build();
        Assert.Empty(alone.Warnings);
        Assert.Equal(0, V(alone, "bat.-"), 6);
        Assert.Equal(0.1, Amps(alone, "bat"), 0.0001);
    }
}
