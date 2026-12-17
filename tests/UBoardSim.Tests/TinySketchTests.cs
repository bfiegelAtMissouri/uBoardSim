// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Components;

namespace UBoardSim.Tests;

/// <summary>
/// Sketches built with ATTinyCore on the bare ATtiny parts, each on the breadboard with an Uno for power and the chip's
/// Serial Monitor on its serial output pin. The HEX files contain ATTinyCore code and are not part of this repository:
/// build tests/Sketches/TinyCheck with <c>BOARD=attiny85 tools/build_attinycore_sketch.sh ATTinyCore
/// tests/Sketches/TinyCheck/TinyCheck.ino build85</c> (and BOARD=attiny84 and attiny4313), tests/Sketches/TinySlave for
/// the ATtiny85 with LTO=0, and tests/Sketches/TinySlaveMaster for the Uno (<c>tools/build_arduino_sketch.sh</c>); then
/// set
/// UBOARDSIM_TINY_SKETCH_HEX to a folder with tinycheck-attiny85.hex, tinycheck-attiny84.hex, tinycheck-attiny4313.hex,
/// tinyslave-attiny85.hex, and tinyslave-master-uno.hex. Without it, the tests are skipped. TinySlave is built without
/// link-time optimization because, built with it by avr-gcc 7.3.0, the program never stores the callback that
/// Wire.onRequest sets, so the slave cannot answer a read.
/// </summary>
public class TinySketchTests
{
    private const string FolderVariable = "UBOARDSIM_TINY_SKETCH_HEX";

    private static readonly PartLibrary Library = PartLibrary.Builtin();

    private static string Hex(string name)
    {
        string? folder = Environment.GetEnvironmentVariable(FolderVariable);
        string path = Path.Combine(folder ?? "", name);
        Assert.SkipUnless(null != folder && File.Exists(path), $"{FolderVariable} does not name a folder with {name}.");
        return File.ReadAllText(path);
    }

    private static PartInstance Chip(string type, params (string Name, string Value)[] serial)
    {
        var part = new PartInstance { Id = "t", Type = type, X = 60, Y = 0, Params = [] };
        foreach (var (name, value) in serial)
        {
            part.Params[name] = Project.Value(value);
        }
        return part;
    }

    [Theory(DisplayName = "ATTinyCore sketch: Wire on the USI wakes an MPU-6050 and reads WHO_AM_I, and the serial output shows it and millis() on the chip's Serial Monitor, which also sends")]
    [InlineData(BoardKinds.Attiny85, "tinycheck-attiny85.hex", "PB3", "PB4", "PB0", "PB2")]
    [InlineData(BoardKinds.Attiny84, "tinycheck-attiny84.hex", "PA1", "PA2", "PA6", "PA4")]
    [InlineData(BoardKinds.Attiny4313, "tinycheck-attiny4313.hex", "PD1", "PD0", "PB5", "PB7")]
    public void TinyCheck(string type, string hexName, string tx, string rx, string sda, string scl)
    {
        string hex = Hex(hexName);
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "uno", Type = "arduino-uno-r3", X = 0, Y = 20 });
        project.Parts.Add(Chip(type, (BoardKinds.SerialTxParam, tx), (BoardKinds.SerialRxParam, rx)));
        project.Parts.Add(new PartInstance { Id = "m", Type = "mpu6050", X = 100, Y = 0 });
        foreach (var (from, to) in new[]
                 {
                     ("t.VCC", "uno.5V"), ("t.GND", "uno.GND1"), ("m.VCC", "uno.5V"), ("m.GND", "uno.GND1"),
                     ("m.SDA", $"t.{sda}"), ("m.SCL", $"t.{scl}"),
                 })
        {
            project.Wires.Add(new Wire { From = from, To = to });
        }
        var simulation = new CircuitSimulation(project, Library);
        Assert.Empty(simulation.Warnings);
        simulation.Boards["t"].LoadHex(hex);
        var terminal = (SerialTerminal)simulation.Terminals["t"];
        var lines = new List<string>();
        var arrivals = new List<double>();
        terminal.LineReceived += line =>
        {
            lines.Add(line);
            arrivals.Add(simulation.Time);
        };
        simulation.PowerOn();
        simulation.RunMilliseconds(500);
        Assert.Equal(["wake 0", "who 0x68"], lines.Take(2));
        Assert.Equal(0, terminal.ErrorCount);
        // Each pass of loop() prints its line (about 1 ms a character at 9600 baud) and waits 100 times 1 ms, so
        // millis() advances a little over 100 ms a pass, and never past the time since the program started (the
        // 64 ms reset time-out after power-on).
        var times = lines.Select((line, index) => (Line: line, Arrived: arrivals[index]))
            .Where(item => item.Line.StartsWith("ms ", StringComparison.Ordinal))
            .Select(item => (Millis: int.Parse(item.Line[3..]), item.Arrived)).ToArray();
        Assert.True(3 <= times.Length, string.Join('\n', lines));
        Assert.All(times.Zip(times.Skip(1)), pair => Assert.InRange(pair.Second.Millis - pair.First.Millis, 101, 120));
        Assert.All(times, time => Assert.True(time.Millis <= 1000 * time.Arrived - 64));

        lines.Clear();
        terminal.Send("A");
        simulation.RunMilliseconds(150);
        Assert.Contains("rx 65", lines);
    }

    [Fact(DisplayName = "ATTinyCore sketch: an ATtiny85's Wire slave on the USI answers an Uno's Wire master, two microcontrollers on one I2C bus with 4.7 kΩ pull-ups")]
    public void TinySlave()
    {
        string slaveHex = Hex("tinyslave-attiny85.hex");
        string masterHex = Hex("tinyslave-master-uno.hex");
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "uno", Type = "arduino-uno-r3", X = 0, Y = 20 });
        project.Parts.Add(Chip(BoardKinds.Attiny85));
        project.Parts.Add(new PartInstance
        {
            Id = "r1", Type = "resistor", Params = new() { ["ohms"] = Project.Value(4700) },
        });
        project.Parts.Add(new PartInstance
        {
            Id = "r2", Type = "resistor", Params = new() { ["ohms"] = Project.Value(4700) },
        });
        foreach (var (from, to) in new[]
                 {
                     ("t.VCC", "uno.5V"), ("t.GND", "uno.GND1"), ("t.PB0", "uno.A4"), ("t.PB2", "uno.A5"),
                     ("r1.1", "uno.5V"), ("r1.2", "uno.A4"), ("r2.1", "uno.5V"), ("r2.2", "uno.A5"),
                 })
        {
            project.Wires.Add(new Wire { From = from, To = to });
        }
        var simulation = new CircuitSimulation(project, Library, serialBaud: 115200);
        Assert.Empty(simulation.Warnings);
        simulation.Boards["uno"].LoadHex(masterHex);
        simulation.Boards["t"].LoadHex(slaveHex);
        var lines = new List<string>();
        simulation.Terminal!.LineReceived += lines.Add;
        simulation.PowerOn();
        simulation.RunMilliseconds(400);
        // The master's first request can come before the slave's sketch starts (its reset time-out is 64 ms).
        var answered = lines.Where(line => line.EndsWith(" got 1 " + Increment(line), StringComparison.Ordinal))
            .ToArray();
        Assert.True(3 <= answered.Length, string.Join('\n', lines));
        Assert.All(answered, line => Assert.Contains(" status 0 ", line));
    }

    /// <summary>The value the slave answers to a line "sent NN ...": NN + 1, in hexadecimal.</summary>
    private static string Increment(string line) =>
        (Convert.ToInt32(line.Split(' ')[1], 16) + 1).ToString("X");
}
