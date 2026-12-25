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

    [Fact(DisplayName = "Pico sketch: a Pico and a Pico 2 send each other lines at 115200 baud through Serial2's pins")]
    public void SerialBetweenBoards()
    {
        string? programs = Environment.GetEnvironmentVariable("UBOARDSIM_PICO_SERIAL");
        Assert.SkipUnless(Directory.Exists(programs), "UBOARDSIM_PICO_SERIAL does not name the folder of tests/Sketches/PicoSerial's builds, pico.uf2 and pico2.uf2.");
        string? rom = Environment.GetEnvironmentVariable("UBOARDSIM_RP2040_ROM"), rom2 = Environment.GetEnvironmentVariable("UBOARDSIM_RP2350_ROM");
        Assert.SkipUnless(File.Exists(rom) && File.Exists(rom2), "UBOARDSIM_RP2040_ROM and UBOARDSIM_RP2350_ROM do not name the boot ROM images.");
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "pico", Type = PicoParts.Pico });
        project.Parts.Add(new PartInstance { Id = "pico2", Type = PicoParts.Pico2, X = 100 });
        foreach (var (from, to) in new[] { ("pico.GP4", "pico2.GP5"), ("pico2.GP4", "pico.GP5"), ("pico.GND", "pico2.GND") })
        {
            project.Wires.Add(new Wire { From = from, To = to });
        }
        var simulation = new CircuitSimulation(project, Library, picoRom: model => File.ReadAllBytes(PicoModel.Pico == model ? rom! : rom2!),
            binaryPrograms: new Dictionary<string, byte[]>
            {
                ["pico"] = File.ReadAllBytes(Path.Combine(programs!, "pico.uf2")),
                ["pico2"] = File.ReadAllBytes(Path.Combine(programs!, "pico2.uf2")),
            });
        Assert.Empty(simulation.Warnings);
        var shown = simulation.Picos.ToDictionary(board => board.Key, _ => new System.Text.StringBuilder());
        foreach (var (id, board) in simulation.Picos)
        {
            board.UsbWritten += data => shown[id].Append(System.Text.Encoding.ASCII.GetString(data));
        }
        simulation.PowerOn();
        simulation.RunMilliseconds(1300);
        foreach (var (id, text) in shown)
        {
            string[] lines = text.ToString().Split("\r\n".ToCharArray(), StringSplitOptions.RemoveEmptyEntries);
            Assert.True(5 <= lines.Length, $"{id} shows \"{text}\"");
            int first = int.Parse(lines[1].Split(' ')[1]);
            Assert.All(lines[1..^1].Select((line, index) => (line, index)), item => Assert.Equal($"line {first + item.index} of the serial link", item.line));
        }
    }

    [Fact(DisplayName = "Pico sketch: Wire on the pins finds a BME280 and a Pico 2 that is a target, reads both, and writes to the Pico 2, at 100 and 400 kHz")]
    public void I2cBus()
    {
        string? programs = Environment.GetEnvironmentVariable("UBOARDSIM_PICO_I2C");
        Assert.SkipUnless(Directory.Exists(programs), "UBOARDSIM_PICO_I2C does not name the folder of tests/Sketches/PicoI2c's builds, pico.uf2 and pico2.uf2.");
        string? rom = Environment.GetEnvironmentVariable("UBOARDSIM_RP2040_ROM"), rom2 = Environment.GetEnvironmentVariable("UBOARDSIM_RP2350_ROM");
        Assert.SkipUnless(File.Exists(rom) && File.Exists(rom2), "UBOARDSIM_RP2040_ROM and UBOARDSIM_RP2350_ROM do not name the boot ROM images.");
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "pico", Type = PicoParts.Pico });
        project.Parts.Add(new PartInstance { Id = "pico2", Type = PicoParts.Pico2, X = 100 });
        project.Parts.Add(new PartInstance { Id = "sensor", Type = "bme280", X = 200 });
        foreach (var (from, to) in new[]
                 {
                     ("pico.GP4", "pico2.GP4"), ("pico.GP5", "pico2.GP5"), ("pico.GND", "pico2.GND"),
                     ("pico.GP4", "sensor.SDA"), ("pico.GP5", "sensor.SCL"), ("pico.3V3", "sensor.VIN"), ("pico.GND", "sensor.GND"),
                 })
        {
            project.Wires.Add(new Wire { From = from, To = to });
        }
        var simulation = new CircuitSimulation(project, Library, picoRom: model => File.ReadAllBytes(PicoModel.Pico == model ? rom! : rom2!),
            binaryPrograms: new Dictionary<string, byte[]>
            {
                ["pico"] = File.ReadAllBytes(Path.Combine(programs!, "pico.uf2")),
                ["pico2"] = File.ReadAllBytes(Path.Combine(programs!, "pico2.uf2")),
            });
        Assert.Empty(simulation.Warnings);
        var shown = simulation.Picos.ToDictionary(board => board.Key, _ => new System.Text.StringBuilder());
        foreach (var (id, board) in simulation.Picos)
        {
            board.UsbWritten += data => shown[id].Append(System.Text.Encoding.ASCII.GetString(data));
        }
        simulation.PowerOn();
        simulation.RunMilliseconds(1600);
        const string found = " kHz: 0x17 0x77, ID 0x60, partner 0 14 \"OVER THE WIRES\"";
        Assert.Contains("100" + found, shown["pico"].ToString());
        Assert.Contains("400" + found, shown["pico"].ToString());
        Assert.Contains("target: \"over the wires\"", shown["pico2"].ToString());
    }

    [Fact(DisplayName = "Pico: pico-examples' spi_flash erases, programs, and reads a W25Q flash on SPI0's pins")]
    public void SerialFlash()
    {
        string? rom = Environment.GetEnvironmentVariable("UBOARDSIM_RP2040_ROM"), programs = Environment.GetEnvironmentVariable("UBOARDSIM_RP2040_PROGRAMS");
        Assert.SkipUnless(null != rom && File.Exists(rom), "UBOARDSIM_RP2040_ROM does not name the boot ROM image.");
        string program = Path.Combine(programs ?? "", "spi_flash.uf2");
        Assert.SkipUnless(File.Exists(program), "UBOARDSIM_RP2040_PROGRAMS does not name a folder with spi_flash.uf2.");
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "pico", Type = PicoParts.Pico });
        project.Parts.Add(new PartInstance { Id = "flash", Type = CircuitSimulation.QspiFlashChip, X = 100 });
        foreach (var (pin, to) in new[] { ("VCC", "3V3"), ("GND", "GND"), ("DO", "GP16"), ("/CS", "GP17"), ("CLK", "GP18"), ("DI", "GP19") })
        {
            project.Wires.Add(new Wire { From = $"flash.{pin}", To = $"pico.{to}" });
        }
        byte[] romImage = File.ReadAllBytes(rom!);
        var simulation = new CircuitSimulation(project, Library, picoRom: _ => romImage,
            binaryPrograms: new Dictionary<string, byte[]> { ["pico"] = File.ReadAllBytes(program) });
        Assert.Empty(simulation.Warnings);
        var lines = new List<string>();
        simulation.Terminal!.LineReceived += lines.Add;
        simulation.PowerOn();
        simulation.RunMilliseconds(330);
        const int linesInPage = 16;
        var pages = lines.Where(line => 3 * linesInPage - 1 == line.Trim().Length).Select(line => line.Trim()).Chunk(linesInPage).ToList();
        Assert.Equal(3, pages.Count);
        string erased = string.Join(' ', Enumerable.Repeat("ff", linesInPage));
        Assert.All(pages[0].Concat(pages[2]), line => Assert.Equal(erased, line));
        Assert.Equal(string.Join(' ', Enumerable.Range(0, 256).Select(value => $"{value:x2}")), string.Join(' ', pages[1]));
    }

    [Fact(DisplayName = "Pico: pico-examples' pio_ws2812 lights 16 WS2812 LEDs in its patterns' colors, its PIO's pulses read by their widths")]
    public void Pixels()
    {
        string? rom = Environment.GetEnvironmentVariable("UBOARDSIM_RP2040_ROM"), programs = Environment.GetEnvironmentVariable("UBOARDSIM_RP2040_PROGRAMS");
        Assert.SkipUnless(null != rom && File.Exists(rom), "UBOARDSIM_RP2040_ROM does not name the boot ROM image.");
        string program = Path.Combine(programs ?? "", "pio_ws2812.uf2");
        Assert.SkipUnless(File.Exists(program), "UBOARDSIM_RP2040_PROGRAMS does not name a folder with pio_ws2812.uf2.");
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "pico", Type = PicoParts.Pico });
        project.Parts.Add(new PartInstance { Id = "ring", Type = "led-ring", X = 100 });
        foreach (var (pin, to) in new[] { ("VCC", "VBUS"), ("GND", "GND"), ("DIN", "GP2") })
        {
            project.Wires.Add(new Wire { From = $"ring.{pin}", To = $"pico.{to}" });
        }
        byte[] romImage = File.ReadAllBytes(rom!);
        var simulation = new CircuitSimulation(project, Library, picoRom: _ => romImage,
            binaryPrograms: new Dictionary<string, byte[]> { ["pico"] = File.ReadAllBytes(program) });
        var ring = simulation.Part<NeoPixelChain>("ring");
        var frames = new List<string>();
        ring.Changed += () => frames.Add(string.Join(' ', Enumerable.Range(0, ring.Count).Select(index => $"{ring.Color(index):x6}")));
        simulation.PowerOn();
        simulation.RunMilliseconds(120);
        // The first pattern sends newlib's rand() from its start, after the two numbers that chose the pattern and its direction: green, red, and blue in
        // bits 23 to 0. Each frame has 150 LEDs, and the ring takes the first 16.
        ulong state = 1;
        uint Random()
        {
            state = unchecked(state * 6364136223846793005 + 1);
            return (uint)(state >> 32);
        }
        Random();
        Random();
        const int ledsInFrame = 150;
        var sent = Enumerable.Range(0, 2 * ledsInFrame).Select(_ => Random()).Select(value => $"{value >> 8 & 0xFF:x2}{value >> 16 & 0xFF:x2}{value & 0xFF:x2}").ToList();
        Assert.Equal([string.Join(' ', sent[..16]), string.Join(' ', sent[ledsInFrame..(ledsInFrame + 16)])], frames);
    }
}
