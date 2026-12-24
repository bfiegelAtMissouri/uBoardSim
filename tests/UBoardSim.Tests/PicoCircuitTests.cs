// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.Tests;

/// <summary>
/// The Raspberry Pi Pico and Pico 2 on the breadboard, running tests/Sketches/PicoCheck built with the Arduino-Pico
/// core (arduino-cli compile --fqbn rp2040:rp2040:rpipico, or rpipico2, --output-dir ...): UBOARDSIM_PICO_SKETCH_UF2
/// and UBOARDSIM_PICO2_SKETCH_UF2 name the UF2 files, and UBOARDSIM_RP2040_ROM and UBOARDSIM_RP2350_ROM the boot ROMs.
/// Without them the sketch tests are skipped. Reference: the Pico and Pico 2 datasheets' pinouts.
/// </summary>
public class PicoCircuitTests
{
    private static readonly PartLibrary Library = PartLibrary.Builtin();

    [Theory(DisplayName = "Pico parts: 40 legs in two rows 0.7 in apart, pin 1 GP0 and pin 40 VBUS, the grounds joined")]
    [InlineData(PicoParts.Pico)]
    [InlineData(PicoParts.Pico2)]
    public void Pins(string type)
    {
        var definition = Library.Definition(type);
        Assert.Equal(PartLibrary.MicrocontrollerBoards, definition.Category);
        Assert.Equal(40, definition.Pins.Count);
        Assert.Equal((0, 7), (definition.Pin("GP0").X, definition.Pin("GP0").Y));
        Assert.Equal((19, 7), (definition.Pin("GP15").X, definition.Pin("GP15").Y));
        Assert.Equal((19, 0), (definition.Pin("GP16").X, definition.Pin("GP16").Y));
        Assert.Equal((0, 0), (definition.Pin("VBUS").X, definition.Pin("VBUS").Y));
        Assert.Contains("AGND", Assert.Single(definition.InternalConnections));
    }

    [Fact(DisplayName = "Pico parts: without the boot ROM the board does nothing, and the design still runs")]
    public void NoRom()
    {
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "pico", Type = PicoParts.Pico, X = 0, Y = 0 });
        var simulation = new CircuitSimulation(project, Library);
        Assert.Contains(simulation.Warnings, warning => warning.Contains("boot ROM", StringComparison.Ordinal));
        simulation.PowerOn();
        simulation.RunMilliseconds(5);
        Assert.Equal(0.005, simulation.Time, 9);
    }

    /// <summary>The board with an LED behind 330 Ω on GP15, a pushbutton from GP14 to GND, 100 kΩ from GP16 to GND,
    /// and 1.00 V from a bench supply on GP26 (A0).</summary>
    private static CircuitSimulation Bench(string type, string romVariable, string programVariable)
    {
        string? rom = Environment.GetEnvironmentVariable(romVariable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{romVariable} does not name the boot ROM image.");
        string? program = Environment.GetEnvironmentVariable(programVariable);
        Assert.SkipUnless(null != program && File.Exists(program), $"{programVariable} does not name a built UF2 file.");
        var project = new Project();
        void Add(string id, string partType, (int X, int Y) at, params (string Name, object Value)[] settings)
        {
            var part = new PartInstance { Id = id, Type = partType, X = at.X, Y = at.Y };
            if (Library.Definition(partType).FlexibleLeads)
            {
                var pins = Library.Definition(partType).Pins;
                part.Legs = new() { [pins[0].Name] = new(at.X, at.Y), [pins[1].Name] = new(at.X + 10, at.Y) };
            }
            if (0 < settings.Length)
            {
                part.Params = settings.ToDictionary(setting => setting.Name, setting => setting.Value is string text
                    ? Project.Value(text)
                    : Project.Value(Convert.ToDouble(setting.Value)));
            }
            project.Parts.Add(part);
        }
        Add("pico", type, (0, 0));
        Add("r1", "resistor", (100, 0), ("ohms", 330));
        Add("led1", "led", (200, 0), ("color", "red"));
        Add("btn", "pushbutton", (300, 0));
        Add("load", "resistor", (400, 0), ("ohms", 100_000));
        Add("supply", "dc-supply", (500, 0), ("volts", 1.0));
        foreach (var (from, to) in new[]
                 {
                     ("pico.GP15", "r1.1"), ("r1.2", "led1.A"), ("led1.K", "pico.GND"), ("pico.GP14", "btn.1"),
                     ("btn.3", "pico.GND2"), ("pico.GP16", "load.1"), ("load.2", "pico.GND3"),
                     ("supply.+", "pico.GP26"), ("supply.-", "pico.AGND"),
                 })
        {
            project.Wires.Add(new Wire { From = from, To = to });
        }
        byte[] romImage = File.ReadAllBytes(rom!);
        return new CircuitSimulation(project, Library, picoRom: _ => romImage,
            binaryPrograms: new Dictionary<string, byte[]> { ["pico"] = File.ReadAllBytes(program!) });
    }

    [Theory(DisplayName = "Pico sketch: digitalWrite lights an LED on the breadboard on time, INPUT_PULLUP reads a pushbutton, analogRead reads the net, and Serial answers")]
    [InlineData(PicoParts.Pico, "UBOARDSIM_RP2040_ROM", "UBOARDSIM_PICO_SKETCH_UF2")]
    [InlineData(PicoParts.Pico2, "UBOARDSIM_RP2350_ROM", "UBOARDSIM_PICO2_SKETCH_UF2")]
    public void Sketch(string type, string romVariable, string programVariable)
    {
        var simulation = Bench(type, romVariable, programVariable);
        Assert.Empty(simulation.Warnings);
        var lines = new List<string>();
        simulation.Terminal!.LineReceived += lines.Add;
        simulation.PowerOn();
        simulation.RunMilliseconds(600); // the core's start-up and the USB host's enumeration
        var led = simulation.Part<LedState>("led1");
        var changes = new List<double>();
        bool was = led.IsOn;
        for (int step = 0; 400 > step; ++step)
        {
            simulation.RunMilliseconds(1);
            if (led.IsOn != was)
            {
                was = led.IsOn;
                changes.Add(simulation.Time);
            }
        }
        Assert.InRange(changes.Count, 7, 9);
        foreach (var (earlier, later) in changes.Zip(changes.Skip(1)))
        {
            Assert.InRange(later - earlier, 0.049, 0.051);
        }
        // GP16 follows the button: low with GP14 pulled up, high while the button pulls GP14 to GND.
        Assert.InRange(simulation.Volts(PinRef.Parse("pico.GP16")), 0, 0.05);
        simulation.Part<PushbuttonState>("btn").Press();
        simulation.RunMilliseconds(5);
        Assert.InRange(simulation.Volts(PinRef.Parse("pico.GP16")), 3.25, 3.3);
        simulation.Part<PushbuttonState>("btn").Release();
        simulation.RunMilliseconds(5);
        Assert.InRange(simulation.Volts(PinRef.Parse("pico.GP16")), 0, 0.05);
        // 1.00 V on A0 of a 3.3 V reference reads 4096 / 3.3 = 1241 at 12 bits.
        // millis() keeps time: two readings 200 ms apart.
        lines.Clear();
        simulation.Terminal.Send("r");
        simulation.RunMilliseconds(200);
        simulation.Terminal.Send("r");
        simulation.RunMilliseconds(20);
        Assert.Equal(2, lines.Count);
        string[] first = lines[0].Split(','), second = lines[1].Split(',');
        Assert.InRange(int.Parse(first[0]), 1236, 1246);
        Assert.InRange(long.Parse(second[1]) - long.Parse(first[1]), 199, 201);
    }
}
