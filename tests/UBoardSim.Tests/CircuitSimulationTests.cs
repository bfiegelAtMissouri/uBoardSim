// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit;
using UBoardSim.Circuit.Electrical;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.Tests;

public class CircuitSimulationTests
{
    private static readonly PartLibrary Library = PartLibrary.Builtin();

    /// <summary>An Uno with the parts of <paramref name="json"/>'s project, running <paramref name="source"/>.</summary>
    private static CircuitSimulation Run(string json, string source)
    {
        var simulation = new CircuitSimulation(Project.FromJson(json), Library);
        var assembled = TestAssembler.Assemble(source);
        Assert.Empty(assembled.Errors);
        simulation.Board!.LoadProgram(assembled.Bytes);
        simulation.PowerOn();
        simulation.Board.RunCycles(simulation.Board.ResetTimeout + 1000);
        return simulation;
    }

    /// <summary>D13 to a5; a 330 Ω resistor from a5 to a9; a red LED from b9 to b10; c10 to the GND rail.</summary>
    private const string LedOnD13 = """
        {
          "format": 1,
          "parts": [
            { "id": "bb", "type": "breadboard-400", "x": 0, "y": 0 },
            { "id": "uno", "type": "arduino-uno-r3", "x": 0, "y": 20 },
            { "id": "r1", "type": "resistor", "x": 4, "y": 0, "params": { "ohms": 330 } },
            { "id": "led1", "type": "led", "x": 8, "y": 1, "params": { "color": "red" } }
          ],
          "wires": [
            { "from": "uno.D13", "to": "bb.a5" },
            { "from": "uno.GND3", "to": "bb.tn6" },
            { "from": "bb.c10", "to": "bb.tn9" }
          ]
        }
        """;

    [Fact(DisplayName = "Circuit: an LED and its resistor on a pin light at (5 V - Vf) / R")]
    public void LedOnPin()
    {
        var on = Run(LedOnD13, """
            sbi 0x04, 5
            sbi 0x05, 5
            loop: rjmp loop
            """);
        var led = on.Part<LedState>("led1");
        Assert.True(led.IsOn);
        Assert.InRange(led.Milliamps, 8.0, 9.5); // (5 - 1.8) / (330 + 25 + 10)
        Assert.Empty(on.Warnings);

        var off = Run(LedOnD13, """
            sbi 0x04, 5
            loop: rjmp loop
            """);
        Assert.False(off.Part<LedState>("led1").IsOn);
    }

    /// <summary>The keypad's R1 on D2 and C1 on D6, with the LED on D13 as above.</summary>
    private const string KeypadAndLed = """
        {
          "format": 1,
          "parts": [
            { "id": "bb", "type": "breadboard-400", "x": 0, "y": 0 },
            { "id": "uno", "type": "arduino-uno-r3", "x": 0, "y": 20 },
            { "id": "r1", "type": "resistor", "x": 4, "y": 0, "params": { "ohms": 330 } },
            { "id": "led1", "type": "led", "x": 8, "y": 1 },
            { "id": "keys", "type": "keypad-4x4", "x": 0, "y": 40 }
          ],
          "wires": [
            { "from": "uno.D13", "to": "bb.a5" },
            { "from": "uno.GND3", "to": "bb.tn6" },
            { "from": "bb.c10", "to": "bb.tn9" },
            { "from": "keys.R1", "to": "uno.D2" },
            { "from": "keys.C1", "to": "uno.D6" }
          ]
        }
        """;

    [Fact(DisplayName = "Circuit: a key joins a driven-low row to a pulled-up column; the program reads it")]
    public void KeypadThroughPullUp()
    {
        // D2 low, D6 an input with its pull-up; D13 copies D6.
        var simulation = Run(KeypadAndLed, """
            sbi 0x04, 5
            sbi 0x0A, 2
            sbi 0x0B, 6
            loop:
            sbic 0x09, 6
            sbi 0x05, 5
            sbis 0x09, 6
            cbi 0x05, 5
            rjmp loop
            """);
        var led = simulation.Part<LedState>("led1");
        var keys = simulation.Part<Keypad>("keys");
        Assert.True(led.IsOn);
        keys.Press('1');
        simulation.Board!.RunCycles(100);
        Assert.False(led.IsOn);
        Assert.InRange(simulation.NodeOf(new PinRef("uno", "D6")).Volts, 0, 0.1);
        keys.Press('2'); // another column: no effect
        keys.Release('1');
        simulation.Board.RunCycles(100);
        Assert.True(led.IsOn);
        Assert.InRange(simulation.NodeOf(new PinRef("uno", "D6")).Volts, 4.9, 5.0);
    }

    /// <summary>The LED on D13 as above, a pushbutton from D2 to GND, and D2 wired straight to GND when
    /// <paramref name="grounded"/>.</summary>
    private static string ButtonOnD2(bool grounded) => $$"""
        {
          "format": 1,
          "parts": [
            { "id": "bb", "type": "breadboard-830", "x": 0, "y": 0 },
            { "id": "uno", "type": "arduino-uno-r3", "x": 0, "y": 20 },
            { "id": "r1", "type": "resistor", "x": 4, "y": 0, "legs": { "1": { "x": 4, "y": 0 }, "2": { "x": 8, "y": 0 } }, "params": { "ohms": 330 } },
            { "id": "led1", "type": "led", "x": 8, "y": 1, "legs": { "A": { "x": 8, "y": 1 }, "K": { "x": 9, "y": 1 } } },
            { "id": "sw1", "type": "pushbutton", "x": 19, "y": 4 }
          ],
          "wires": [
            { "from": "uno.D13", "to": "bb.a5" },
            { "from": "uno.GND3", "to": "bb.tn6" },
            { "from": "bb.c10", "to": "bb.tn9" },
            { "from": "uno.D2", "to": "bb.a20" },
            { "from": "bb.a22", "to": "bb.tn20" }{{(grounded ? ",\n    { \"from\": \"bb.c20\", \"to\": \"bb.tn18\" }" : "")}}
          ]
        }
        """;

    /// <summary>D2 an input with its pull-up; D13 lights while D2 reads 0.</summary>
    private const string LedFollowsButton = """
        sbi 0x04, 5
        sbi 0x0B, 2
        loop:
        sbis 0x09, 2
        rjmp pressed
        cbi 0x05, 5
        rjmp loop
        pressed:
        sbi 0x05, 5
        rjmp loop
        """;

    [Fact(DisplayName = "Circuit: a pin whose net is low from the start reads 0 when its pull-up turns on (D2 wired to GND, or a button held through reset)")]
    public void PinLowFromStart()
    {
        // D2 on the GND net: the net never changes, so its level must reach the pin at the start.
        var grounded = Run(ButtonOnD2(true), LedFollowsButton);
        Assert.True(grounded.Part<LedState>("led1").IsOn);

        // The button pressed during the Uno's start-up delay, before the program turns on D2's pull-up: the net is
        // already at 0 V, so the pull-up does not move it.
        var held = new CircuitSimulation(Project.FromJson(ButtonOnD2(false)), Library);
        var assembled = TestAssembler.Assemble(LedFollowsButton);
        Assert.Empty(assembled.Errors);
        held.Board!.LoadProgram(assembled.Bytes);
        held.PowerOn();
        held.Part<PushbuttonState>("sw1").Press();
        held.Board.RunCycles(held.Board.ResetTimeout + 1000);
        Assert.True(held.Part<LedState>("led1").IsOn);
        held.Part<PushbuttonState>("sw1").Release();
        held.Board.RunCycles(100);
        Assert.False(held.Part<LedState>("led1").IsOn);
    }

    [Fact(DisplayName = "Circuit: a CMOS chip without VDD or VSS does nothing and is reported")]
    public void UnpoweredChip()
    {
        var simulation = new CircuitSimulation(Project.FromJson("""
            {
              "format": 1,
              "parts": [
                { "id": "bb", "type": "breadboard-400", "x": 0, "y": 0 },
                { "id": "uno", "type": "arduino-uno-r3", "x": 0, "y": 20 },
                { "id": "u1", "type": "cd4511", "x": 5, "y": 4 }
              ],
              "wires": [ { "from": "uno.GND3", "to": "bb.j13" } ]
            }
            """), Library);
        Assert.Single(simulation.Warnings);
        Assert.StartsWith("u1:", simulation.Warnings[0]);
    }

    [Fact(DisplayName = "Circuit: the CD4511's LE reads high through its 10 kΩ pull-up until the pin drives it low")]
    public void PullUpOnChipInput()
    {
        string json = """
            {
              "format": 1,
              "parts": [
                { "id": "bb", "type": "breadboard-400", "x": 0, "y": 0 },
                { "id": "uno", "type": "arduino-uno-r3", "x": 0, "y": 20 },
                { "id": "u1", "type": "cd4511", "x": 5, "y": 4 },
                { "id": "r1", "type": "resistor", "x": 9, "y": 10, "legs": { "1": { "x": 9, "y": 10 }, "2": { "x": 9, "y": 13 } }, "params": { "ohms": 10000 } }
              ],
              "wires": [
                { "from": "uno.5V", "to": "bb.bp1" },
                { "from": "uno.GND3", "to": "bb.bn1" },
                { "from": "bb.a6", "to": "bb.bp5" },
                { "from": "bb.j13", "to": "bb.bn13" },
                { "from": "uno.A5", "to": "bb.h10" }
              ]
            }
            """;
        // u1 at x 5: VDD (pin 16) in e6, VSS (pin 8) in f13, LE (pin 5) in f10; r1 from i10 to bp (9, 13).
        var released = Run(json, "loop: rjmp loop");
        Assert.Empty(released.Warnings);
        Assert.InRange(released.NodeOf(new PinRef("u1", "LE")).Volts, 4.99, 5.0);
        var low = Run(json, """
            sbi 0x07, 5
            loop: rjmp loop
            """);
        Assert.InRange(low.NodeOf(new PinRef("u1", "LE")).Volts, 0, 0.05);
    }

    [Fact(DisplayName = "Circuit: a Mega 2560 runs a design; its D13 (PB7) lights the LED, and GND reaches the double header")]
    public void MegaRunsDesign()
    {
        string json = LedOnD13.Replace("arduino-uno-r3", "arduino-mega-2560");
        var simulation = Run(json, """
            sbi 0x04, 7
            sbi 0x05, 7
            loop: rjmp loop
            """);
        Assert.IsType<UBoardSim.Core.Boards.ArduinoMega2560>(simulation.Board);
        Assert.True(simulation.Part<LedState>("led1").IsOn);
        Assert.Empty(simulation.Warnings);
        Assert.True(simulation.Netlist.Connected(new PinRef("uno", "GND3"), new PinRef("uno", "GND5")));
        Assert.Equal(5.0, simulation.NodeOf(new PinRef("uno", "5V3")).Volts);
    }

    [Fact(DisplayName = "Circuit: a Nano across the breadboard's gap runs a design from its own legs")]
    public void NanoOnBreadboard()
    {
        // The Nano at (10, 4): pins 1 to 15 in row i (y 10), columns 11 to 25; pins 16 to 30 in row e (y 4), columns
        // 25 down to 11. D13 (pin 16) is in e25 and GND (pin 4) in i14.
        var simulation = Run("""
            {
              "format": 1,
              "parts": [
                { "id": "bb", "type": "breadboard-830", "x": 0, "y": 0 },
                { "id": "nano", "type": "arduino-nano", "x": 10, "y": 4 },
                { "id": "r1", "type": "resistor", "x": 24, "y": 0, "legs": { "1": { "x": 24, "y": 0 }, "2": { "x": 28, "y": 0 } }, "params": { "ohms": 330 } },
                { "id": "led1", "type": "led", "x": 28, "y": 1, "legs": { "A": { "x": 28, "y": 1 }, "K": { "x": 29, "y": 1 } } }
              ],
              "wires": [
                { "from": "bb.j14", "to": "bb.tn20" },
                { "from": "bb.c30", "to": "bb.tn25" }
              ]
            }
            """, """
            sbi 0x04, 5
            sbi 0x05, 5
            loop: rjmp loop
            """);
        Assert.IsType<UBoardSim.Core.Boards.ArduinoNano>(simulation.Board);
        Assert.Empty(simulation.Netlist.UnconnectedLegs);
        Assert.True(simulation.Netlist.Connected(new PinRef("nano", "D13"), new PinRef("bb", "a25")));
        Assert.True(simulation.Netlist.Connected(new PinRef("nano", "GND2"), new PinRef("bb", "j14")));
        Assert.True(simulation.Part<LedState>("led1").IsOn);
    }

    [Fact(DisplayName = "Circuit: the Nano's A6, an analog-only input, reads its net's voltage")]
    public void NanoAnalogOnlyInput()
    {
        var simulation = new CircuitSimulation(Project.FromJson("""
            {
              "format": 1,
              "parts": [
                { "id": "nano", "type": "arduino-nano", "x": 10, "y": 4 },
                { "id": "r1", "type": "resistor", "x": 0, "y": 30, "legs": { "1": { "x": 0, "y": 30 }, "2": { "x": 4, "y": 30 } }, "params": { "ohms": 10000 } },
                { "id": "r2", "type": "resistor", "x": 0, "y": 32, "legs": { "1": { "x": 0, "y": 32 }, "2": { "x": 4, "y": 32 } }, "params": { "ohms": 10000 } }
              ],
              "wires": [
                { "from": "nano.5V", "to": "r1.1" },
                { "from": "r1.2", "to": "nano.A6" },
                { "from": "r2.1", "to": "nano.A6" },
                { "from": "r2.2", "to": "nano.GND1" }
              ]
            }
            """), Library);
        Assert.Equal(2.5, simulation.NodeOf(new PinRef("nano", "A6")).Volts, 3);
        Assert.Equal(2.5, simulation.Board!.Adc!.ChannelValues[6], 3);
    }

    /// <summary>A project: an Uno below an 830-point breadboard with <paramref name="parts"/> and <paramref name="wires"/>.</summary>
    private static Project Bench(IEnumerable<PartInstance> parts, params (string From, string To)[] wires)
    {
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "bb", Type = "breadboard-830" });
        project.Parts.Add(new PartInstance { Id = "uno", Type = "arduino-uno-r3", X = 0, Y = 20 });
        project.Parts.AddRange(parts);
        project.Wires.AddRange(wires.Select(wire => new Wire { From = wire.From, To = wire.To }));
        return project;
    }

    private static PartInstance Leads(string id, string type, (int X, int Y) first, (int X, int Y) second,
        string? param = null, double value = 0)
    {
        var definition = Library.Definition(type);
        var part = new PartInstance
        {
            Id = id, Type = type, X = first.X, Y = first.Y,
            Legs = new Dictionary<string, GridPoint>
            {
                [definition.Pins[0].Name] = new(first.X, first.Y), [definition.Pins[1].Name] = new(second.X, second.Y),
            },
        };
        if (null != param)
        {
            part.Params = new() { [param] = Project.Value(value) };
        }
        return part;
    }

    [Fact(DisplayName = "Circuit: a 74LS00 on the breadboard: a floating input reads high, the output levels are LS levels, and a high output lights an LED")]
    public void TtlGate()
    {
        // The chip at (10, 4): pins 1 to 7 in row f, columns 11 to 17; pins 8 to 14 in row e, columns 17 to 11.
        var simulation = new CircuitSimulation(Bench(
            [
                new PartInstance { Id = "u1", Type = "74ls00", X = 10, Y = 4 },
                Leads("r1", "resistor", (15, 9), (19, 9), "ohms", 330), // from 2Y (column 16) to column 20
                Leads("led1", "led", (19, 10), (20, 10)),
            ],
            ("uno.5V", "bb.a11"), ("uno.GND3", "bb.j17"), // VCC and GND
            ("bb.j11", "uno.5V"), // 1A high, 1B (pin 2) left open
            ("bb.j14", "uno.GND1"), // 2A low
            ("bb.j21", "uno.GND2")), Library);
        Assert.Empty(simulation.Warnings);
        Assert.InRange(simulation.NodeOf(new PinRef("u1", "1B")).Volts, 1.4, 1.6); // open, about 1.5 V
        Assert.InRange(simulation.NodeOf(new PinRef("u1", "1Y")).Volts, 0, 0.1);
        Assert.InRange(simulation.NodeOf(new PinRef("u1", "2Y")).Volts, 2.9, 3.4);
        var led = simulation.Part<UBoardSim.Circuit.Simulation.LedState>("led1");
        Assert.True(led.IsOn);
        Assert.InRange(led.Milliamps, 3, 4); // (3.4 - 1.8) / (330 + 120 + 10)
    }

    [Fact(DisplayName = "Circuit: a 74LS05 open-collector output needs its pull-up to go high; a grounded TTL input reads low")]
    public void OpenCollector()
    {
        var project = Bench(
            [
                new PartInstance { Id = "u1", Type = "74ls05", X = 10, Y = 4 },
                Leads("r1", "resistor", (11, 9), (11, 13), "ohms", 1000), // a pull-up from 1Y (h12) to the bp rail
            ],
            ("uno.5V", "bb.a11"), ("uno.GND3", "bb.j17"), ("uno.5V", "bb.bp1"));
        var open = new CircuitSimulation(project, Library);
        Assert.InRange(open.NodeOf(new PinRef("u1", "1Y")).Volts, 0, 0.2); // 1A open reads high: 1Y low

        project.Wires.Add(new Wire { From = "bb.j11", To = "uno.GND1" }); // 1A grounded
        var grounded = new CircuitSimulation(project, Library);
        Assert.Equal(5.0, grounded.NodeOf(new PinRef("u1", "1Y")).Volts, 2); // released, pulled up
    }

    [Theory(DisplayName = "Circuit: a CD4066B or CD4016B switch passes a voltage through its on resistance while its control is high")]
    [InlineData("cd4066", 470)]
    [InlineData("cd4016", 580)]
    public void AnalogSwitch(string type, double ohms)
    {
        // The chip at (10, 4): 1A pin 1 (j11), 1B pin 2 (j12), VSS pin 7 (j17), 1CTRL pin 13 (a12), VDD pin 14 (a11).
        var project = Bench(
            [
                new PartInstance { Id = "u1", Type = type, X = 10, Y = 4 },
                Leads("r1", "resistor", (11, 10), (11, 14), "ohms", 1000), // 1B to the bn rail
            ],
            ("uno.5V", "bb.a11"), ("uno.GND3", "bb.j17"), ("uno.GND1", "bb.bn1"), ("bb.j11", "uno.5V"));
        var off = new CircuitSimulation(project, Library);
        Assert.InRange(off.NodeOf(new PinRef("u1", "1B")).Volts, 0, 0.01);
        project.Wires.Add(new Wire { From = "bb.a12", To = "uno.5V" });
        var on = new CircuitSimulation(project, Library);
        Assert.Equal(5.0 * 1000 / (1000 + ohms), on.NodeOf(new PinRef("u1", "1B")).Volts, 2);
    }

    [Fact(DisplayName = "Circuit: a chip from the catalog without power is reported and does nothing")]
    public void UnpoweredCatalogChip()
    {
        var simulation = new CircuitSimulation(Bench([new PartInstance { Id = "u1", Type = "74ls04", X = 10, Y = 4 }],
            ("uno.GND3", "bb.j17")), Library);
        Assert.Single(simulation.Warnings);
        Assert.Contains("VCC", simulation.Warnings[0]);
    }

    [Fact(DisplayName = "Circuit: a logic probe records D13 as the program toggles it, at the board's time, and the LED's anode staying below half the supply")]
    public void LogicProbeRecordsPins()
    {
        var simulation = Run(LedOnD13, """
                sbi 0x04, 5
            loop:
                sbi 0x03, 5
                ldi r16, 100
            wait:
                dec r16
                brne wait
                rjmp loop
            """);
        var probe = simulation.CreateLogicProbe();
        int pin = probe.ChannelNames.ToList().IndexOf("uno.D13");
        int anode = probe.ChannelNames.ToList().IndexOf("led1.A");
        Assert.True(0 <= pin && 0 <= anode);
        var capture = probe.Start([pin, anode]);
        simulation.Board!.RunCycles(16_000);
        probe.Stop();
        // Each half period: sbi (2), ldi (1), 99 turns of dec and brne (3) and the last (2), rjmp (2): 304 cycles.
        var edges = capture.EdgesOf(0);
        Assert.InRange(edges.Count, 50, 54);
        for (int k = 1; edges.Count > k; ++k) Assert.Equal(304 / 16e6, edges[k].Seconds - edges[k - 1].Seconds, 9);
        // The LED holds its anode near its forward voltage, below half the supply.
        Assert.Empty(capture.EdgesOf(1));
        Assert.False(capture.StartLevels[1]);
        Assert.Equal(1.0 / 1000 + capture.StartSeconds, capture.EndSeconds, 6);
    }

    [Fact(DisplayName = "Circuit: an ohmmeter reads series, parallel, and bridge resistances through closed switches only, and an open circuit as infinite")]
    public void Resistances()
    {
        var network = new ElectricalNetwork();
        var nodes = Enumerable.Range(0, 5).Select(i => network.AddNode($"n{i}")).ToArray();
        double Ohms(int a, int b) => ElectricalNetwork.Resistance(nodes[a], nodes[b], CircuitSimulation.OpenOhms);
        network.Fix(nodes[3], 5);
        network.Add(new Conductance(nodes[0], nodes[1], 1000));
        network.Add(new Conductance(nodes[1], nodes[3], 3000));
        Assert.Equal(4000, Ohms(0, 3), 6);
        network.Add(new Conductance(nodes[0], nodes[2], 2000));
        network.Add(new Conductance(nodes[2], nodes[3], 1000));
        Assert.Equal(1 / (1 / 4000.0 + 1 / 3000.0), Ohms(0, 3), 6);
        // The bridge's switch closed: 1000 and 2000 in parallel, then 3000 and 1000.
        var bridge = network.Add(new Conductance(nodes[1], nodes[2], CircuitSimulation.OpenOhms));
        Assert.Equal(1 / (1 / 4000.0 + 1 / 3000.0), Ohms(3, 0), 6);
        bridge.SetOhms(1e-3);
        Assert.Equal(2000 / 3.0 + 750, Ohms(3, 0), 2);
        Assert.Equal(double.PositiveInfinity, Ohms(0, 4));
        Assert.Equal(0, Ohms(2, 2));

        var simulation = Run(LedOnD13, "loop:\nrjmp loop\n");
        Assert.True(double.IsInfinity(simulation.Ohms(new("led1", "A"), new("led1", "K"))));
        Assert.Equal(330, simulation.Ohms(new("r1", "1"), new("r1", "2")), 6);
    }

    [Fact(DisplayName = "Circuit: a voltmeter on a pin toggled at 50% reads half its high level on average, and an ammeter on the resistor half its current")]
    public void MetersAverage()
    {
        var simulation = Run(LedOnD13, """
                sbi 0x04, 5
            loop:
                sbi 0x03, 5
                ldi r16, 100
            wait:
                dec r16
                brne wait
                rjmp loop
            """);
        var volts = simulation.CreateVoltmeter(new("uno", "D13"), new("uno", "GND3"));
        var amps = simulation.CreateAmmeter("r1")!;
        Assert.Null(simulation.CreateAmmeter("uno"));
        Assert.Equal(["r1", "led1"], simulation.CurrentParts);
        volts.Read();
        amps.Read();
        // 304 cycles high, 304 low: whole periods in 16 * 608 cycles.
        simulation.Board!.RunCycles(16 * 608);
        var (low, high) = volts.Range;
        Assert.Equal(0, low, 3);
        Assert.InRange(high, 4.7, 4.9);  // 5 V less the pin's 25 Ω drop at about 9 mA
        Assert.Equal(high / 2, volts.Read(), 2);
        Assert.InRange(amps.Read() * 1000, 4.0, 4.8);
        volts.Dispose();
        amps.Dispose();
    }
}
