// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using System.Text.RegularExpressions;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// The Arduino Nano ESP32 on the breadboard. The sketch tests need the ESP32-S3's mask ROM (UBOARDSIM_ESP32S3_ROM_ELF) and
/// sketches built with the Arduino-ESP32 core for esp32:esp32:nano_nora with its default options: tests/Sketches/NanoEsp32Check
/// (UBOARDSIM_NANO_ESP32_SKETCH names its .ino.merged.bin), and BleBoards and WifiBoards, each with its .elf beside it
/// (UBOARDSIM_NANO_ESP32_BLE_SKETCH, UBOARDSIM_NANO_ESP32_WIFI_SKETCH). Without them they are skipped. References: Arduino's
/// full pinout, datasheet, and schematic of the ABX00083.
/// </summary>
public class NanoEsp32CircuitTests
{
    private static readonly PartLibrary Library = PartLibrary.Builtin();

    private static string FileOf(string variable)
    {
        string? path = Environment.GetEnvironmentVariable(variable);
        Assert.SkipUnless(null != path && File.Exists(path), $"{variable} does not name a file.");
        return path!;
    }

    [Fact(DisplayName = "Arduino Nano ESP32 part: 30 legs in two rows 0.6 in apart, D13 to VIN down one side from the USB end and D12 to D1 down the other")]
    public void Pins()
    {
        var definition = Library.Definition(EspParts.NanoEsp32);
        Assert.Equal(PartLibrary.MicrocontrollerBoards, definition.Category);
        // Arduino's full pinout, from the USB connector's end.
        string[] left = ["D13", "3V3", "B0", "A0", "A1", "A2", "A3", "A4", "A5", "A6", "A7", "VBUS", "B1", "GND", "VIN"];
        string[] right = ["D12", "D11", "D10", "D9", "D8", "D7", "D6", "D5", "D4", "D3", "D2", "GND2", "RST", "D0", "D1"];
        Assert.Equal(30, definition.Pins.Count);
        for (int place = 0; 15 > place; ++place)
        {
            Assert.Equal((place, 6), (definition.Pin(left[place]).X, definition.Pin(left[place]).Y));
            Assert.Equal((place, 0), (definition.Pin(right[place]).X, definition.Pin(right[place]).Y));
        }
        Assert.Equal(["GND", "GND2"], Assert.Single(definition.InternalConnections));
        foreach (var (pin, _) in EspParts.Supplies(EspParts.NanoEsp32))
        {
            Assert.Contains(definition.Pins, leg => pin == leg.Name);
        }
    }

    [Fact(DisplayName = "Arduino Nano ESP32 part: without the mask ROM the board does nothing, and the design still runs")]
    public void NoRom()
    {
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "nano", Type = EspParts.NanoEsp32, X = 0, Y = 0 });
        var simulation = new CircuitSimulation(project, Library);
        Assert.Contains(simulation.Warnings, warning => warning.Contains("mask ROM", StringComparison.Ordinal));
        simulation.PowerOn();
        simulation.RunMilliseconds(5);
        Assert.Equal(0.005, simulation.Time, 9);
        foreach (var (pin, volts) in new[] { ("3V3", 3.3), ("VBUS", 5.0), ("VIN", 4.7), ("GND2", 0) })
        {
            Assert.Equal(volts, simulation.Volts(new PinRef("nano", pin)), 6);
        }
    }

    /// <summary>The board running tests/Sketches/NanoEsp32Check with an LED behind 330 Ω on D2, pushbuttons to GND on D3, B0,
    /// and RST, 100 kΩ from D4 and D5 to GND, 1.00 V from a bench supply on A0, D11 wired to D12 and D1 to D0, and a BME280
    /// module on A4 (SDA) and A5 (SCL).</summary>
    private static CircuitSimulation Bench()
    {
        string rom = FileOf("UBOARDSIM_ESP32S3_ROM_ELF"), program = FileOf("UBOARDSIM_NANO_ESP32_SKETCH");
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "nano", Type = EspParts.NanoEsp32, X = 0, Y = 0, Program = program });
        void Add(string id, string partType, params (string Name, double Value)[] settings)
        {
            var part = new PartInstance { Id = id, Type = partType, X = 100 * project.Parts.Count, Y = 0 };
            if (Library.Definition(partType).FlexibleLeads)
            {
                var pins = Library.Definition(partType).Pins;
                part.Legs = new() { [pins[0].Name] = new(part.X, 0), [pins[1].Name] = new(part.X + 10, 0) };
            }
            if (0 < settings.Length)
            {
                part.Params = settings.ToDictionary(setting => setting.Name, setting => Project.Value(setting.Value));
            }
            project.Parts.Add(part);
        }
        Add("r1", "resistor", ("ohms", 330));
        Add("led1", "led");
        Add("btn", "pushbutton");
        Add("b0btn", "pushbutton");
        Add("rstbtn", "pushbutton");
        Add("load", "resistor", ("ohms", 100_000));
        Add("pwmload", "resistor", ("ohms", 100_000));
        Add("supply", "dc-supply", ("volts", 1.0));
        Add("bme", "bme280");
        foreach (var (from, to) in new[]
                 {
                     ("nano.D2", "r1.1"), ("r1.2", "led1.A"), ("led1.K", "nano.GND"), ("nano.D3", "btn.1"), ("btn.3", "nano.GND2"),
                     ("nano.B0", "b0btn.1"), ("b0btn.3", "nano.GND"), ("nano.RST", "rstbtn.1"), ("rstbtn.3", "nano.GND"),
                     ("nano.D4", "load.1"), ("load.2", "nano.GND"), ("nano.D5", "pwmload.1"), ("pwmload.2", "nano.GND"),
                     ("supply.+", "nano.A0"), ("supply.-", "nano.GND"), ("nano.D11", "nano.D12"), ("nano.D1", "nano.D0"),
                     ("nano.A4", "bme.SDA"), ("nano.A5", "bme.SCL"), ("nano.3V3", "bme.VIN"), ("nano.GND", "bme.GND"),
                 })
        {
            project.Wires.Add(new Wire { From = from, To = to });
        }
        byte[] romImage = File.ReadAllBytes(rom);
        return new CircuitSimulation(project, Library, espFirmware: _ => romImage);
    }

    // The core's start-up fades the RGB LED for about 0.9 s before setup().
    private const double StartMilliseconds = 1800;

    private static string Ask(CircuitSimulation simulation, List<string> lines, string letter)
    {
        lines.Clear();
        simulation.Terminal!.Send(letter);
        simulation.RunMilliseconds(60);
        return Assert.Single(lines);
    }

    [Fact(DisplayName = "Arduino Nano ESP32 sketch, built with the core's default options: digitalWrite lights an LED on time, INPUT_PULLUP reads a pushbutton, analogWrite, analogRead, Wire, SPI, and Serial0 work on the breadboard by Arduino's pin numbers, and Serial answers over USB")]
    public void Sketch()
    {
        var simulation = Bench();
        Assert.Empty(simulation.Warnings);
        var lines = new List<string>();
        simulation.Terminal!.LineReceived += lines.Add;
        simulation.PowerOn();
        simulation.RunMilliseconds(StartMilliseconds);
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
            Assert.InRange(later - earlier, 0.0485, 0.0515);
        }
        double D4() => simulation.Volts(PinRef.Parse("nano.D4"));
        Assert.InRange(D4(), 0, 0.05);
        simulation.Part<PushbuttonState>("btn").Press();
        simulation.RunMilliseconds(5);
        Assert.InRange(D4(), 3.25, 3.3);
        simulation.Part<PushbuttonState>("btn").Release();
        simulation.RunMilliseconds(5);
        Assert.InRange(D4(), 0, 0.05);
        // D5: 1 kHz at 64 of 256, sampled every 37 us over 10 periods.
        int high = 0, samples = 270;
        for (int sample = 0; samples > sample; ++sample)
        {
            simulation.RunMilliseconds(0.037);
            high += 1.65 < simulation.Volts(PinRef.Parse("nano.D5")) ? 1 : 0;
        }
        Assert.InRange(high, samples / 4 - 8, samples / 4 + 8);
        int reading = int.Parse(Regex.Match(Ask(simulation, lines, "r"), @"^r (\d+),").Groups[1].Value);
        // 1.00 V on A0, by ESP-IDF's calibration at the core's attenuation (0 to 3; 3 is the largest).
        Assert.InRange(SarAdc.Millivolts((uint)reading, 3, false), 990, 1010);
        Assert.Equal("i 60", Ask(simulation, lines, "i"));
        Assert.Equal("s a5", Ask(simulation, lines, "s"));
        Assert.Equal("u nano", Ask(simulation, lines, "u"));
    }

    [Fact(DisplayName = "Arduino Nano ESP32 in a design: LED_BUILTIN and the RGB LED follow their pins, and a button from B0 to GND pulls the pin low and lights the red LED")]
    public void Lights()
    {
        var simulation = Bench();
        var lines = new List<string>();
        simulation.Terminal!.LineReceived += lines.Add;
        simulation.PowerOn();
        simulation.RunMilliseconds(StartMilliseconds);
        var board = simulation.Nanos["nano"];
        Ask(simulation, lines, "l");
        Assert.Equal((1.0, (0.0, 0.0, 1.0)), (board.BuiltinLed, board.RgbLed));
        Ask(simulation, lines, "o");
        Assert.Equal((0.0, (0.0, 0.0, 0.0)), (board.BuiltinLed, board.RgbLed));
        Assert.Equal("b 11", Ask(simulation, lines, "b"));
        simulation.Part<PushbuttonState>("b0btn").Press();
        Assert.Equal("b 01", Ask(simulation, lines, "b"));
        Assert.Equal((1.0, 0.0, 0.0), board.RgbLed);
        simulation.Part<PushbuttonState>("b0btn").Release();
        Assert.Equal("b 11", Ask(simulation, lines, "b"));
        Assert.Equal((0.0, 0.0, 0.0), board.RgbLed);
    }

    [Fact(DisplayName = "Arduino Nano ESP32 in a design: a button from RST to GND holds the chip in reset, its pins free, and the program starts again when it is let go")]
    public void ResetPin()
    {
        var simulation = Bench();
        var lines = new List<string>();
        simulation.Terminal!.LineReceived += lines.Add;
        simulation.PowerOn();
        simulation.RunMilliseconds(StartMilliseconds);
        long Milliseconds() => long.Parse(Ask(simulation, lines, "r").Split(',')[1]);
        Assert.InRange(Milliseconds(), 1000, 2000);
        simulation.Part<PushbuttonState>("btn").Press(); // D4 high
        simulation.RunMilliseconds(5);
        Assert.InRange(simulation.Volts(PinRef.Parse("nano.D4")), 3.25, 3.3);
        simulation.Part<PushbuttonState>("rstbtn").Press();
        double start = simulation.Time;
        simulation.RunMilliseconds(1000);
        Assert.Equal(start + 1, simulation.Time, 6);
        Assert.InRange(simulation.Volts(PinRef.Parse("nano.D4")), 0, 0.05);
        Assert.Equal(1, simulation.Nanos["nano"].Chip.Resets);
        simulation.Part<PushbuttonState>("rstbtn").Release();
        simulation.RunMilliseconds(StartMilliseconds);
        Assert.InRange(Milliseconds(), 1000, 2000);
    }

    [Fact(DisplayName = "Arduino Nano ESP32 in a design: a debugger halts it, and the whole design waits, until it continues")]
    public void Debugger()
    {
        var simulation = Bench();
        simulation.PowerOn();
        simulation.RunMilliseconds(5);
        var (id, stub) = Assert.Single(simulation.DebugStubs());
        Assert.Equal("nano", id);
        stub.Attach();
        Assert.True(simulation.Halted);
        double time = simulation.Time;
        simulation.RunMilliseconds(5);
        Assert.Equal(time, simulation.Time, 6);
        Assert.Null(stub.Handle("c"));
        simulation.RunMilliseconds(5);
        Assert.False(simulation.Halted);
    }

    /// <summary>A Nano ESP32 and a Feather ESP32-S3 TFT running a sketch built for each: a function that types a command to one
    /// of them, runs the design, and returns what both printed.</summary>
    private static Func<string, double, string, (string Nano, string Feather)> Pair(string nanoSketch, string featherSketch, out CircuitSimulation simulation)
    {
        byte[] rom = File.ReadAllBytes(FileOf("UBOARDSIM_ESP32S3_ROM_ELF"));
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "nano", Type = EspParts.NanoEsp32, X = 0, Y = 0, Program = FileOf(nanoSketch) });
        project.Parts.Add(new PartInstance { Id = "feather", Type = EspParts.FeatherS3Tft, X = 0, Y = 60, Program = FileOf(featherSketch) });
        var design = new CircuitSimulation(project, Library, espFirmware: _ => rom);
        Assert.Empty(design.Warnings);
        StringBuilder nano = new(), feather = new();
        design.Nanos["nano"].UsbWritten += data => nano.Append(Encoding.ASCII.GetString(data));
        design.Feathers["feather"].SerialReceived += text => feather.Append(text);
        design.PowerOn();
        design.RunMilliseconds(StartMilliseconds);
        simulation = design;
        return (name, seconds, command) =>
        {
            nano.Clear();
            feather.Clear();
            if ("nano" == name) design.Nanos[name].Type(command + "\n");
            else design.Feathers[name].Type(command + "\n");
            design.RunMilliseconds(1000 * seconds);
            TestContext.Current.TestOutputHelper?.WriteLine($"{command}\nnano: {nano}\nfeather: {feather}");
            return (nano.ToString(), feather.ToString());
        };
    }

    [Fact(DisplayName = "Bluetooth in a design between an Arduino Nano ESP32 and a Feather ESP32-S3: the Feather finds the Nano by its service, connects, reads, and writes")]
    public void Bluetooth()
    {
        var type = Pair("UBOARDSIM_NANO_ESP32_BLE_SKETCH", "UBOARDSIM_BLE_BOARDS_SKETCH", out var simulation);
        Assert.Contains("serving", type("nano", 1, "serve uB one").Nano);
        Assert.Contains($"found uB one {simulation.EspRadios["nano"].BluetoothAddress}", type("feather", 4, "find 3").Feather);
        var said = type("feather", 4, "connect uB one");
        Assert.Contains("client connected", said.Feather);
        Assert.Contains("server connected", said.Nano);
        Assert.Contains(" length=300 ", type("feather", 1, "read long").Feather);
        Assert.Contains("server got hello", type("feather", 1, "write hello").Nano);
    }

    [Fact(DisplayName = "Wi-Fi in a design between an Arduino Nano ESP32 and a Feather ESP32-S3: each joins the network and reaches the other by TCP")]
    public void Wifi()
    {
        var type = Pair("UBOARDSIM_NANO_ESP32_WIFI_SKETCH", "UBOARDSIM_WIFI_BOARDS_SKETCH", out _);
        static string Address(string text) => Regex.Match(text, @"sta ip (\S+)").Groups[1].Value;
        string nano = Address(type("nano", 2.5, "join Lab secret123").Nano);
        string feather = Address(type("feather", 2.5, "join Lab secret123").Feather);
        Assert.Equal(["192.168.50.2", "192.168.50.3"], new[] { nano, feather });
        Assert.Contains("tcp HELLO", type("nano", 2, $"tcp {feather} hello").Nano);
        Assert.Contains("tcp HELLO", type("feather", 2, $"tcp {nano} hello").Feather);
    }
}
