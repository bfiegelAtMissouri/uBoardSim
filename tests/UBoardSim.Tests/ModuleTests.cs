// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit;
using UBoardSim.Circuit.Modules;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.Tests;

/// <summary>The modules and simple parts after Wokwi's parts list (<see cref="ModuleCatalog"/>), and the 74HC shift
/// registers, each on a bench supply.</summary>
public class ModuleTests
{
    private static readonly PartLibrary Library = PartLibrary.Builtin();

    /// <summary>A design of parts joined only by wires, far enough apart that no pin lands on another.</summary>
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

        /// <summary>A 5 V bench supply, "vcc", with its − terminal the ground.</summary>
        public Design Supply(double volts = 5) => Part("vcc", "dc-supply", ("volts", volts));

        /// <summary>A resistor from <paramref name="pin"/> to the supply's − terminal.</summary>
        public Design PullDown(string id, string pin, double ohms = 10_000) =>
            Part(id, "resistor", ("ohms", ohms)).Wire(pin, $"{id}.1").Wire($"{id}.2", "vcc.-");

        /// <summary>A resistor from the supply's + terminal to <paramref name="pin"/>.</summary>
        public Design PullUp(string id, string pin, double ohms = 10_000) =>
            Part(id, "resistor", ("ohms", ohms)).Wire("vcc.+", $"{id}.1").Wire($"{id}.2", pin);

        /// <summary>A slide switch as a logic input: its lever on pin 1 (position 0) gives + and on pin 3 gives −.</summary>
        public Design Input(string id, string pin, double position = 0) =>
            Part(id, "slide-switch", ("position", position)).Wire("vcc.+", $"{id}.1").Wire($"{id}.3", "vcc.-")
                .Wire($"{id}.2", pin);

        public CircuitSimulation Build()
        {
            var simulation = new CircuitSimulation(Project, Library);
            Assert.Empty(simulation.Warnings);
            return simulation;
        }
    }

    private static double V(CircuitSimulation simulation, string pin) => simulation.Volts(PinRef.Parse(pin));

    private static void Level(CircuitSimulation simulation, string id, bool high) =>
        simulation.Part<IPartControls>(id).Set(0, high ? 0 : 1);

    [Fact(DisplayName = "Modules: every module in the catalog has a definition, and its controls name stored settings")]
    public void CatalogIsComplete()
    {
        foreach (var module in ModuleCatalog.All)
        {
            Assert.Equal(module.Definition.Type, Library.Definition(module.Definition.Type).Type);
            Assert.False(string.IsNullOrWhiteSpace(module.Note));
            foreach (var control in module.Controls)
            {
                Assert.Equal(ControlKind.Momentary == control.Kind, 0 == control.Param.Length);
            }
        }
    }

    [Fact(DisplayName = "Modules: a text label builds into a design and connects to nothing")]
    public void TextLabel()
    {
        var simulation = new Design().Supply().Part("text1", "text", ("text", "Hello")).Build();
        Assert.Equal(5, V(simulation, "vcc.+"), 3);
    }

    [Fact(DisplayName = "Modules: the slide switch joins pin 2 to pin 1 or to pin 3, and a click moves the lever")]
    public void SlideSwitch()
    {
        var simulation = new Design().Supply()
            .Part("sw1", "slide-switch", ("position", 0)).Wire("vcc.+", "sw1.1").Wire("sw1.3", "vcc.-")
            .PullDown("r1", "sw1.2", 1_000_000)
            .Build();
        Assert.Equal(5, V(simulation, "sw1.2"), 2);
        simulation.Part<IPartControls>("sw1").Set(0, 1);
        Assert.Equal(0, V(simulation, "sw1.2"), 2);
    }

    [Fact(DisplayName = "Modules: each DIP switch joins its a and b pins while on")]
    public void DipSwitch()
    {
        var simulation = new Design().Supply()
            .Part("dip1", "dip-switch-8", ("s3", 1)).Wire("vcc.+", "dip1.3a", "dip1.4a")
            .PullDown("r1", "dip1.3b").PullDown("r2", "dip1.4b")
            .Build();
        Assert.Equal(5, V(simulation, "dip1.3b"), 2);
        Assert.Equal(0, V(simulation, "dip1.4b"), 2);
        var switches = simulation.Part<DipSwitchState>("dip1");
        switches.Set(2, 0);
        switches.Set(3, 1);
        Assert.Equal(0, V(simulation, "dip1.3b"), 2);
        Assert.Equal(5, V(simulation, "dip1.4b"), 2);
    }

    [Fact(DisplayName = "Modules: the slide potentiometer and the joystick's axes divide their supply, and the stick's press joins SEL to GND")]
    public void Potentiometers()
    {
        var simulation = new Design().Supply()
            .Part("pot1", "slide-potentiometer", ("position", 0.25)).Wire("vcc.+", "pot1.VCC").Wire("pot1.GND", "vcc.-")
            .Part("joy1", "analog-joystick").Wire("vcc.+", "joy1.VCC").Wire("joy1.GND", "vcc.-")
            .PullUp("r1", "joy1.SEL")
            .Build();
        Assert.Equal(1.25, V(simulation, "pot1.SIG"), 2);
        Assert.Equal(2.5, V(simulation, "joy1.HORZ"), 2);
        Assert.Equal(2.5, V(simulation, "joy1.VERT"), 2);
        Assert.Equal(5, V(simulation, "joy1.SEL"), 2);
        var joystick = simulation.Part<IPartControls>("joy1");
        joystick.Set(0, 1);
        joystick.Set(1, 0);
        joystick.Set(2, 1);
        Assert.Equal(5, V(simulation, "joy1.HORZ"), 2);
        Assert.Equal(0, V(simulation, "joy1.VERT"), 2);
        Assert.Equal(0, V(simulation, "joy1.SEL"), 2);
    }

    [Fact(DisplayName = "Modules: the photoresistor module's AO falls as the light rises, and DO goes low past the threshold")]
    public void PhotoresistorModule()
    {
        var simulation = new Design().Supply()
            .Part("ldr1", "photoresistor-sensor", ("lux", 10)).Wire("vcc.+", "ldr1.VCC").Wire("ldr1.GND", "vcc.-")
            .Build();
        // 50 kΩ at 10 lux below 10 kΩ from VCC.
        Assert.Equal(5 * 50.0 / 60, V(simulation, "ldr1.AO"), 2);
        Assert.Equal(5, V(simulation, "ldr1.DO"), 2);
        simulation.Part<IPartControls>("ldr1").Set(0, 10_000);
        double ohms = Photoresistor.Ohms(10_000);
        Assert.Equal(5 * ohms / (ohms + 10_000), V(simulation, "ldr1.AO"), 2);
        Assert.Equal(0, V(simulation, "ldr1.DO"), 2);
    }

    [Fact(DisplayName = "Modules: the NTC module reads half its supply at 25 °C and less as it warms")]
    public void ThermistorModule()
    {
        var simulation = new Design().Supply()
            .Part("ntc1", "ntc-temperature-sensor", ("temperature", 25)).Wire("vcc.+", "ntc1.VCC").Wire("ntc1.GND", "vcc.-")
            .Build();
        Assert.Equal(2.5, V(simulation, "ntc1.OUT"), 2);
        simulation.Part<IPartControls>("ntc1").Set(0, 50);
        // 10 kΩ · e^(3950 (1/323.15 − 1/298.15)) = 3.59 kΩ.
        Assert.InRange(V(simulation, "ntc1.OUT"), 1.30, 1.34);
    }

    [Fact(DisplayName = "Modules: the gas sensor's AOUT rises with the gas, and DOUT goes low above the threshold")]
    public void GasSensorModule()
    {
        var simulation = new Design().Supply()
            .Part("gas1", "gas-sensor", ("ppm", 200)).Wire("vcc.+", "gas1.VCC").Wire("gas1.GND", "vcc.-")
            .Build();
        double low = V(simulation, "gas1.AOUT");
        Assert.Equal(5 * 10_000 / (10_000 + GasSensor.Ohms(200)), low, 2);
        Assert.Equal(5, V(simulation, "gas1.DOUT"), 2);
        simulation.Part<IPartControls>("gas1").Set(0, 5000);
        Assert.True(2.5 < V(simulation, "gas1.AOUT"));
        Assert.Equal(0, V(simulation, "gas1.DOUT"), 2);
    }

    [Fact(DisplayName = "Modules: the PIR sensor's OUT goes to 3.3 V on motion and back to 0 V the delay after it")]
    public void MotionSensorModule()
    {
        var simulation = new Design().Supply()
            .Part("pir1", "pir-motion-sensor", ("delay", 0.5)).Wire("vcc.+", "pir1.VCC").Wire("pir1.GND", "vcc.-")
            .PullDown("r1", "pir1.OUT", 1_000_000)
            .Build();
        Assert.Equal(0, V(simulation, "pir1.OUT"), 2);
        var sensor = simulation.Part<IPartControls>("pir1");
        sensor.Set(0, 1);
        sensor.Set(0, 0);
        Assert.Equal(3.3, V(simulation, "pir1.OUT"), 1);
        simulation.RunMilliseconds(400);
        Assert.Equal(3.3, V(simulation, "pir1.OUT"), 1);
        simulation.RunMilliseconds(200);
        Assert.Equal(0, V(simulation, "pir1.OUT"), 2);
    }

    [Fact(DisplayName = "Modules: the PIR sensor needs 4.5 V on VCC")]
    public void MotionSensorNeedsSupply()
    {
        var simulation = new Design().Supply(3.3)
            .Part("pir1", "pir-motion-sensor").Wire("vcc.+", "pir1.VCC").Wire("pir1.GND", "vcc.-")
            .PullDown("r1", "pir1.OUT", 1_000_000)
            .Build();
        simulation.Part<IPartControls>("pir1").Set(0, 1);
        Assert.Equal(0, V(simulation, "pir1.OUT"), 2);
    }

    [Fact(DisplayName = "Modules: a clockwise detent of the rotary encoder pulls CLK low before DT, 2 ms apart")]
    public void RotaryEncoderModule()
    {
        var simulation = new Design().Supply()
            .Part("enc1", "rotary-encoder").Wire("vcc.+", "enc1.+").Wire("enc1.GND", "vcc.-")
            .PullUp("r1", "enc1.SW")
            .Build();
        var encoder = simulation.Part<RotaryEncoder>("enc1");
        Assert.Equal(5, V(simulation, "enc1.CLK"), 2);
        Assert.Equal(5, V(simulation, "enc1.DT"), 2);
        encoder.Set(1, 1);
        simulation.RunMilliseconds(1);
        Assert.Equal(0, V(simulation, "enc1.CLK"), 2);
        Assert.Equal(5, V(simulation, "enc1.DT"), 2);
        simulation.RunMilliseconds(2);
        Assert.Equal(0, V(simulation, "enc1.CLK"), 2);
        Assert.Equal(0, V(simulation, "enc1.DT"), 2);
        simulation.RunMilliseconds(2);
        Assert.Equal(5, V(simulation, "enc1.CLK"), 2);
        Assert.Equal(0, V(simulation, "enc1.DT"), 2);
        simulation.RunMilliseconds(4);
        Assert.Equal(5, V(simulation, "enc1.CLK"), 2);
        Assert.Equal(5, V(simulation, "enc1.DT"), 2);
        Assert.Equal(1, encoder.Position);
        encoder.Set(0, 1);
        simulation.RunMilliseconds(1);
        Assert.Equal(5, V(simulation, "enc1.CLK"), 2);
        Assert.Equal(0, V(simulation, "enc1.DT"), 2);
        Assert.Equal(0, encoder.Position);
        encoder.Set(2, 1);
        Assert.Equal(0, V(simulation, "enc1.SW"), 2);
    }

    [Fact(DisplayName = "Modules: each color of the RGB LED lights through its own resistor, common cathode or common anode")]
    public void RgbLed()
    {
        var simulation = new Design().Supply()
            .Part("rgb1", "rgb-led").Wire("rgb1.COM", "vcc.-")
            .Part("r1", "resistor", ("ohms", 330)).Wire("vcc.+", "r1.1").Wire("r1.2", "rgb1.R")
            .Part("rgb2", "rgb-led", ("common", "anode")).Wire("vcc.+", "rgb2.COM")
            .Part("r2", "resistor", ("ohms", 180)).Wire("rgb2.B", "r2.1").Wire("r2.2", "vcc.-")
            .Build();
        var (red, green, blue) = simulation.Part<RgbLedState>("rgb1").Milliamps;
        Assert.InRange(red, 8, 10);
        Assert.Equal(0, green, 3);
        Assert.Equal(0, blue, 3);
        var anode = simulation.Part<RgbLedState>("rgb2").Milliamps;
        Assert.InRange(anode.Blue, 9, 11);
        Assert.Equal(0, anode.Red, 3);
    }

    [Fact(DisplayName = "Modules: a bar graph segment lights when its anode is driven through a resistor")]
    public void BarGraph()
    {
        var simulation = new Design().Supply()
            .Part("bar1", "led-bar-graph").Wire("vcc.-", "bar1.C3", "bar1.C4")
            .Part("r1", "resistor", ("ohms", 330)).Wire("vcc.+", "r1.1").Wire("r1.2", "bar1.A3")
            .Build();
        var bars = simulation.Part<BarGraphState>("bar1");
        Assert.True(bars.IsOn(2));
        Assert.False(bars.IsOn(3));
    }

    [Fact(DisplayName = "Modules: the clock generator's square wave sounds the buzzer at its frequency")]
    public void ClockAndBuzzer()
    {
        var simulation = new Design().Supply()
            .Part("clk1", "clock-generator", ("frequency", 1000)).Wire("clk1.GND", "vcc.-")
            .Part("bz1", "buzzer").Wire("clk1.CLK", "bz1.2").Wire("bz1.1", "vcc.-")
            .Build();
        var buzzer = simulation.Part<BuzzerState>("bz1");
        Assert.Equal(5, V(simulation, "clk1.CLK"), 1);
        simulation.RunMilliseconds(0.75);
        Assert.Equal(0, V(simulation, "clk1.CLK"), 1);
        simulation.RunMilliseconds(10);
        Assert.Equal(1000, buzzer.Frequency, 0);
    }

    [Fact(DisplayName = "Modules: the relay module joins COM to NO while IN is high, and the active-low one while IN is low")]
    public void RelayModuleSwitches()
    {
        var simulation = new Design().Supply()
            .Part("k1", "relay-module").Wire("vcc.+", "k1.VCC", "k1.COM").Wire("k1.GND", "vcc.-")
            .PullDown("r1", "k1.NO").PullDown("r2", "k1.NC")
            .Input("in1", "k1.IN")
            .Part("k2", "relay-module", ("trigger", "low")).Wire("vcc.+", "k2.VCC", "k2.COM").Wire("k2.GND", "vcc.-")
            .PullDown("r3", "k2.NO")
            .Wire("in1.2", "k2.IN")
            .Build();
        Assert.Equal(5, V(simulation, "k1.NO"), 2);
        Assert.Equal(0, V(simulation, "k1.NC"), 2);
        Assert.Equal(0, V(simulation, "k2.NO"), 2);
        Level(simulation, "in1", false);
        Assert.Equal(0, V(simulation, "k1.NO"), 2);
        Assert.Equal(5, V(simulation, "k1.NC"), 2);
        Assert.Equal(5, V(simulation, "k2.NO"), 2);
    }

    [Fact(DisplayName = "Modules: the DPDT relay pulls in at 3.75 V across its coil and drops out below 0.5 V")]
    public void DpdtRelaySwitches()
    {
        var simulation = new Design().Supply()
            .Part("k1", "relay-dpdt").Wire("k1.COIL2", "vcc.-").Wire("vcc.+", "k1.P1", "k1.P2")
            .PullDown("r1", "k1.NO1").PullDown("r2", "k1.NC2")
            .Input("in1", "k1.COIL1", 1)
            .Build();
        Assert.Equal(0, V(simulation, "k1.NO1"), 2);
        Assert.Equal(5, V(simulation, "k1.NC2"), 2);
        Level(simulation, "in1", true);
        Assert.True(simulation.Part<DpdtRelay>("k1").Energized);
        Assert.Equal(5, V(simulation, "k1.NO1"), 2);
        Assert.Equal(0, V(simulation, "k1.NC2"), 2);
    }

    [Fact(DisplayName = "Modules: the logic gates, the multiplexer, and the D flip-flops follow their truth tables")]
    public void LogicParts()
    {
        var simulation = new Design().Supply()
            .Input("a", "and1.A").Input("b", "and1.B", 1)
            .Part("and1", "gate-and")
            .Part("xor1", "gate-xor").Wire("a.2", "xor1.A").Wire("b.2", "xor1.B")
            .Part("not1", "gate-not").Wire("b.2", "not1.A")
            .Part("mux1", "mux-2").Wire("a.2", "mux1.A").Wire("b.2", "mux1.B")
            .Input("sel", "mux1.SEL", 1)
            .Part("ff1", "flip-flop-d").Wire("a.2", "ff1.D")
            .Input("clock", "ff1.CLK", 1)
            .Part("ff2", "flip-flop-dsr").Wire("vcc.-", "ff2.D", "ff2.CLK", "ff2.R")
            .Input("set", "ff2.S", 1)
            .Build();
        Assert.Equal(0, V(simulation, "and1.OUT"), 2);
        Assert.Equal(5, V(simulation, "xor1.OUT"), 2);
        Assert.Equal(5, V(simulation, "not1.OUT"), 2);
        Assert.Equal(5, V(simulation, "mux1.OUT"), 2);
        Level(simulation, "b", true);
        Assert.Equal(5, V(simulation, "and1.OUT"), 2);
        Assert.Equal(0, V(simulation, "xor1.OUT"), 2);
        Level(simulation, "a", false);
        Level(simulation, "sel", true);
        Assert.Equal(5, V(simulation, "mux1.OUT"), 2);
        Level(simulation, "b", false);
        Assert.Equal(0, V(simulation, "mux1.OUT"), 2);
        // D is low; a rising clock edge stores it.
        double before = V(simulation, "ff1.Q");
        Level(simulation, "a", true);
        Assert.Equal(before, V(simulation, "ff1.Q"), 2);
        Level(simulation, "clock", true);
        Assert.Equal(5, V(simulation, "ff1.Q"), 2);
        Assert.Equal(0, V(simulation, "ff1.NOTQ"), 2);
        Level(simulation, "a", false);
        Assert.Equal(5, V(simulation, "ff1.Q"), 2);
        Level(simulation, "set", true);
        Assert.Equal(5, V(simulation, "ff2.Q"), 2);
        Level(simulation, "set", false);
        Assert.Equal(5, V(simulation, "ff2.Q"), 2);
    }

    /// <summary>Pulses a switch input high and back low (a clock edge).</summary>
    private static void Pulse(CircuitSimulation simulation, string id)
    {
        Level(simulation, id, true);
        Level(simulation, id, false);
    }

    [Theory(DisplayName = "74HC: the 595 and the NLSF595 shift bits in on SRCLK and show them on RCLK")]
    [InlineData("74hc595", "SER", "SRCLK", "RCLK", "~SRCLR", "~OE", "QH'")]
    [InlineData("nlsf595", "SI", "SCK", "RCK", "SCLR", "OE", "SQH")]
    public void ShiftRegister595(string type, string serial, string shiftClock, string storageClock, string clear,
        string enable, string serialOut)
    {
        string[] outputs = ["QA", "QB", "QC", "QD", "QE", "QF", "QG", "QH"];
        var design = new Design().Supply()
            .Part("u1", type).Wire("vcc.+", "u1.VCC", $"u1.{clear}").Wire("vcc.-", "u1.GND", $"u1.{enable}")
            .Input("ser", $"u1.{serial}", 1).Input("sck", $"u1.{shiftClock}", 1).Input("rck", $"u1.{storageClock}", 1)
            .PullDown("rq", $"u1.{serialOut}", 1_000_000);
        bool openDrain = "nlsf595" == type;
        foreach (string output in outputs)
        {
            // Open-drain outputs need pull-ups; push-pull ones get a light load.
            design = openDrain ? design.PullUp($"r{output}", $"u1.{output}") : design.PullDown($"r{output}", $"u1.{output}", 1_000_000);
        }
        var simulation = design.Build();
        // Shift in 1, 0, 1, 1, 0, 0, 0, 1: the first bit ends in QH.
        int[] bits = [1, 0, 1, 1, 0, 0, 0, 1];
        foreach (int bit in bits)
        {
            Level(simulation, "ser", 1 == bit);
            Pulse(simulation, "sck");
        }
        foreach (string output in outputs)
        {
            Assert.Equal(0, V(simulation, $"u1.{output}"), 1);
        }
        Assert.Equal(5, V(simulation, $"u1.{serialOut}"), 1);
        Pulse(simulation, "rck");
        for (int i = 0; 8 > i; ++i)
        {
            Assert.Equal(1 == bits[7 - i] ? 5 : 0, V(simulation, $"u1.{outputs[i]}"), 1);
        }
    }

    [Fact(DisplayName = "74HC: the 165 loads its inputs while SH/~LD is low and shifts them out on CLK, H first")]
    public void ShiftRegister165()
    {
        string[] inputs = ["A", "B", "C", "D", "E", "F", "G", "H"];
        int[] bits = [1, 1, 0, 1, 0, 0, 1, 0]; // A to H
        var design = new Design().Supply()
            .Part("u1", "74hc165").Wire("vcc.+", "u1.VCC").Wire("vcc.-", "u1.GND", "u1.CLK INH", "u1.SER")
            .Input("load", "u1.SH/~LD").Input("clk", "u1.CLK", 1)
            .PullDown("rq", "u1.QH", 1_000_000);
        for (int i = 0; 8 > i; ++i)
        {
            design = design.Wire(1 == bits[i] ? "vcc.+" : "vcc.-", $"u1.{inputs[i]}");
        }
        var simulation = design.Build();
        Level(simulation, "load", false);
        Level(simulation, "load", true);
        for (int i = 7; 0 <= i; --i)
        {
            Assert.Equal(1 == bits[i] ? 5 : 0, V(simulation, "u1.QH"), 1);
            Assert.Equal(1 == bits[i] ? 0 : 5, V(simulation, "u1.~QH"), 1);
            Pulse(simulation, "clk");
        }
        Assert.Equal(0, V(simulation, "u1.QH"), 1); // SER (low) has shifted in
    }

    [Fact(DisplayName = "74HC: a 74HC chip on more than 6 V draws a warning")]
    public void HcSupplyRange()
    {
        var design = new Design().Supply(9)
            .Part("u1", "74hc595").Wire("vcc.+", "u1.VCC").Wire("vcc.-", "u1.GND");
        var simulation = new CircuitSimulation(design.Project, Library);
        Assert.Contains(simulation.Warnings, warning => warning.StartsWith("u1", StringComparison.Ordinal));
    }
}
