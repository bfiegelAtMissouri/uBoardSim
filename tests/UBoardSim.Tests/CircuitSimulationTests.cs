// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit;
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
        Assert.Equal(2.5, simulation.Board!.Adc.ChannelValues[6], 3);
    }
}
