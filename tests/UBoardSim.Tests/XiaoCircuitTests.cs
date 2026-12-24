// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.Tests;

/// <summary>
/// The Seeed XIAO ESP32C3 and XIAO ESP32C6 on the breadboard, running tests/Sketches/XiaoCheck built with the Arduino-ESP32 core
/// (arduino-cli compile --fqbn esp32:esp32:XIAO_ESP32C3 --output-dir ...): UBOARDSIM_XIAO_SKETCH names its
/// .ino.merged.bin, and UBOARDSIM_ESP32C3_ROM_ELF the chip's mask ROM; for the ESP32C6, UBOARDSIM_XIAO_C6_SKETCH and
/// UBOARDSIM_ESP32C6_ROM_ELF. Without them the sketch tests are skipped.
/// Reference: Seeed's XIAO ESP32C3 pin map.
/// </summary>
public class XiaoCircuitTests
{
    private static readonly PartLibrary Library = PartLibrary.Builtin();

    [Theory(DisplayName = "XIAO part: 14 legs in two rows 0.6 in apart, D0 to D6 down one side and D7 to D10, 3V3, GND, and 5V back up the other")]
    [InlineData(EspParts.XiaoEsp32C3)]
    [InlineData(EspParts.XiaoEsp32C6)]
    public void Pins(string type)
    {
        var definition = Library.Definition(type);
        Assert.Equal(PartLibrary.MicrocontrollerBoards, definition.Category);
        Assert.Equal(14, definition.Pins.Count);
        Assert.Equal((0, 6), (definition.Pin("D0").X, definition.Pin("D0").Y));
        Assert.Equal((6, 6), (definition.Pin("D6").X, definition.Pin("D6").Y));
        Assert.Equal((6, 0), (definition.Pin("D7").X, definition.Pin("D7").Y));
        Assert.Equal((0, 0), (definition.Pin("5V").X, definition.Pin("5V").Y));
    }

    /// <summary>The chip's mask ROM and a sketch built for the board, by the environment variables that name them.</summary>
    private static (byte[] Rom, string Program) Firmware(string type, string sketch)
    {
        bool c6 = EspParts.XiaoEsp32C6 == type;
        string romVariable = c6 ? "UBOARDSIM_ESP32C6_ROM_ELF" : "UBOARDSIM_ESP32C3_ROM_ELF", variable = $"UBOARDSIM_XIAO_{(c6 ? "C6_" : "")}{sketch}";
        string? rom = Environment.GetEnvironmentVariable(romVariable), program = Environment.GetEnvironmentVariable(variable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{romVariable} does not name the mask ROM.");
        Assert.SkipUnless(null != program && File.Exists(program), $"{variable} does not name a built sketch.");
        return (File.ReadAllBytes(rom!), program!);
    }

    [Theory(DisplayName = "XIAO part: without the mask ROM the board does nothing, and the design still runs")]
    [InlineData(EspParts.XiaoEsp32C3)]
    [InlineData(EspParts.XiaoEsp32C6)]
    public void NoRom(string type)
    {
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "xiao", Type = type, X = 0, Y = 0 });
        var simulation = new CircuitSimulation(project, Library);
        Assert.Contains(simulation.Warnings, warning => warning.Contains("mask ROM", StringComparison.Ordinal));
        simulation.PowerOn();
        simulation.RunMilliseconds(5);
        Assert.Equal(0.005, simulation.Time, 9);
    }

    /// <summary>The board with an LED behind 330 Ω on D10, a pushbutton from D6 to GND, 100 kΩ from D7 and from D5 to
    /// GND, and 1.00 V from a bench supply on D0 (A0).</summary>
    private static CircuitSimulation Bench(string type)
    {
        var (rom, program) = Firmware(type, "SKETCH");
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
        Add("xiao", type, (0, 0));
        project.Part("xiao").Program = program;
        Add("r1", "resistor", (100, 0), ("ohms", 330));
        Add("led1", "led", (200, 0), ("color", "red"));
        Add("btn", "pushbutton", (300, 0));
        Add("load", "resistor", (400, 0), ("ohms", 100_000));
        Add("pwmload", "resistor", (450, 0), ("ohms", 100_000));
        Add("supply", "dc-supply", (500, 0), ("volts", 1.0));
        foreach (var (from, to) in new[]
                 {
                     ("xiao.D10", "r1.1"), ("r1.2", "led1.A"), ("led1.K", "xiao.GND"), ("xiao.D6", "btn.1"),
                     ("btn.3", "xiao.GND"), ("xiao.D7", "load.1"), ("load.2", "xiao.GND"), ("xiao.D5", "pwmload.1"),
                     ("pwmload.2", "xiao.GND"), ("supply.+", "xiao.D0"), ("supply.-", "xiao.GND"),
                 })
        {
            project.Wires.Add(new Wire { From = from, To = to });
        }
        return new CircuitSimulation(project, Library, espFirmware: _ => rom);
    }

    [Theory(DisplayName = "XIAO sketch: digitalWrite lights an LED on the breadboard on time, INPUT_PULLUP reads a pushbutton, analogWrite drives PWM on the net, analogRead reads the net, and Serial answers")]
    [InlineData(EspParts.XiaoEsp32C3)]
    [InlineData(EspParts.XiaoEsp32C6)]
    public void Sketch(string type)
    {
        var simulation = Bench(type);
        Assert.Empty(simulation.Warnings);
        var lines = new List<string>();
        simulation.Terminal!.LineReceived += lines.Add;
        simulation.PowerOn();
        simulation.RunMilliseconds(600); // the boot loader, the core's start-up, and the USB host's enumeration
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
        // D7 follows the button: low with D6 pulled up, high while the button pulls D6 to GND.
        Assert.InRange(simulation.Volts(PinRef.Parse("xiao.D7")), 0, 0.05);
        simulation.Part<PushbuttonState>("btn").Press();
        simulation.RunMilliseconds(5);
        Assert.InRange(simulation.Volts(PinRef.Parse("xiao.D7")), 3.25, 3.3);
        simulation.Part<PushbuttonState>("btn").Release();
        simulation.RunMilliseconds(5);
        Assert.InRange(simulation.Volts(PinRef.Parse("xiao.D7")), 0, 0.05);
        // D5: 1 kHz at 64 of 256, so high a quarter of the time, sampled every 37 us over 10 periods.
        int high = 0, samples = 270;
        for (int sample = 0; samples > sample; ++sample)
        {
            simulation.RunMilliseconds(0.037);
            if (1.65 < simulation.Volts(PinRef.Parse("xiao.D5")))
            {
                ++high;
            }
        }
        Assert.InRange(high, samples / 4 - 8, samples / 4 + 8);
        // 1.00 V on A0 at the core's 11 dB attenuation reads 1316 at 12 bits by a XIAO ESP32C3's calibration curve, and 975 by an ESP32-C6's. millis() keeps time: two readings 200 ms apart.
        lines.Clear();
        simulation.Terminal.Send("r");
        simulation.RunMilliseconds(200);
        simulation.Terminal.Send("r");
        simulation.RunMilliseconds(20);
        Assert.Equal(2, lines.Count);
        string[] first = lines[0].Split(','), second = lines[1].Split(',');
        Assert.InRange(int.Parse(first[0]) - (EspParts.XiaoEsp32C6 == type ? 975 : 1316), -5, 5);
        Assert.InRange(long.Parse(second[1]) - long.Parse(first[1]), 199, 201);
    }

    /// <summary>The board running tests/Sketches/XiaoBus (UBOARDSIM_XIAO_BUS_SKETCH), alone or with D6 wired to D7,
    /// D2 to D3, and a BME280 module on D4 (SDA) and D5 (SCL), powered from 3V3.</summary>
    private static CircuitSimulation BusBench(string type, bool wired)
    {
        var (rom, program) = Firmware(type, "BUS_SKETCH");
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "xiao", Type = type, X = 0, Y = 0, Program = program });
        if (wired)
        {
            project.Parts.Add(new PartInstance { Id = "bme", Type = "bme280", X = 100, Y = 0 });
            foreach (var (from, to) in new[]
                     {
                         ("xiao.D6", "xiao.D7"), ("xiao.D2", "xiao.D3"), ("xiao.D4", "bme.SDA"), ("xiao.D5", "bme.SCL"),
                         ("xiao.3V3", "bme.VIN"), ("xiao.GND", "bme.GND"),
                     })
            {
                project.Wires.Add(new Wire { From = from, To = to });
            }
        }
        return new CircuitSimulation(project, Library, espFirmware: _ => rom);
    }

    private static string BusReport(CircuitSimulation simulation)
    {
        var lines = new List<string>();
        simulation.Terminal!.LineReceived += lines.Add;
        simulation.PowerOn();
        simulation.RunMilliseconds(600);
        lines.Clear(); // the boot messages
        simulation.Terminal.Send("b");
        simulation.RunMilliseconds(50);
        return Assert.Single(lines);
    }

    [Theory(DisplayName = "XIAO sketch: with nothing wired, the UARTs receive nothing and I2C gets no acknowledge, as on a XIAO")]
    [InlineData(EspParts.XiaoEsp32C3)]
    [InlineData(EspParts.XiaoEsp32C6)]
    public void BusUnwired(string type)
    {
        // tools/measurements/xiao_bus: the same line from a XIAO ESP32C3 with nothing on its pins.
        Assert.Equal("u0=,u1=,id=FFFFFFFF,write=0,none=2", BusReport(BusBench(type, false)));
    }

    [Theory(DisplayName = "XIAO sketch: Serial0 through the IO MUX and Serial1 through the GPIO matrix loop back over wires, and Wire reads a BME280 module on the breadboard")]
    [InlineData(EspParts.XiaoEsp32C3)]
    [InlineData(EspParts.XiaoEsp32C6)]
    public void BusWired(string type)
    {
        Assert.Equal("u0=uart0,u1=uart1,id=60,write=0,none=2", BusReport(BusBench(type, true)));
    }

    [Theory(DisplayName = "XIAO in a design: a debugger halts it, and the whole design waits, until it continues; two Unos have a server each")]
    [InlineData(EspParts.XiaoEsp32C3)]
    [InlineData(EspParts.XiaoEsp32C6)]
    public void Debugger(string type)
    {
        var simulation = Bench(type);
        simulation.PowerOn();
        simulation.RunMilliseconds(5);
        var (id, stub) = Assert.Single(simulation.DebugStubs());
        Assert.Equal("xiao", id);
        stub.Attach();
        Assert.True(simulation.Halted);
        double time = simulation.Time;
        simulation.RunMilliseconds(5);
        Assert.Equal(time, simulation.Time, 6);
        Assert.StartsWith("T02", stub.Handle("?"));
        Assert.Null(stub.Handle("c"));
        simulation.RunMilliseconds(5);
        Assert.False(simulation.Halted);
        Assert.True(time + 0.004 < simulation.Time);

        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "b", Type = "arduino-uno-r3", X = 0, Y = 0 });
        project.Parts.Add(new PartInstance { Id = "a", Type = "arduino-uno-r3", X = 0, Y = 50 });
        Assert.Equal(["a", "b"], new CircuitSimulation(project, PartLibrary.Builtin()).DebugStubs().Select(entry => entry.Id));
    }

    [Theory(DisplayName = "XIAO part: RESET holds the board while it is down, and BOOT down as it comes up leaves the ROM waiting for a download")]
    [InlineData(EspParts.XiaoEsp32C3, false)]
    [InlineData(EspParts.XiaoEsp32C3, true)]
    [InlineData(EspParts.XiaoEsp32C6, false)]
    public void Buttons(string type, bool bootWired)
    {
        var (rom, program) = Firmware(type, "SKETCH");
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "xiao", Type = type, X = 0, Y = 0, Program = program });
        project.Parts.Add(new PartInstance { Id = "load", Type = "resistor", X = 100, Y = 0, Legs = new() { ["1"] = new(100, 0), ["2"] = new(110, 0) }, Params = new() { ["ohms"] = Project.Value(1e6) } });
        // GPIO9, BOOT's pin, is D9 on the XIAO ESP32C3.
        project.Wires.Add(new Wire { From = bootWired ? "xiao.D9" : "xiao.D1", To = "load.1" });
        project.Wires.Add(new Wire { From = "load.2", To = "xiao.3V3" });
        var simulation = new CircuitSimulation(project, Library, espFirmware: _ => rom);
        var said = new System.Text.StringBuilder();
        simulation.Terminal!.LineReceived += line => said.AppendLine(line);
        simulation.PowerOn();
        simulation.RunMilliseconds(700);
        Assert.NotEqual(0, said.Length);

        Assert.True(simulation.HoldReset("xiao", true) && simulation.ResetHeld("xiao"));
        simulation.RunMilliseconds(5);
        int before = said.Length;
        simulation.RunMilliseconds(300);
        Assert.Equal(before, said.Length);
        Assert.Equal(1.005, simulation.Time, 6);

        Assert.True(simulation.HoldBoot("xiao", true) && simulation.BootHeld("xiao"));
        simulation.HoldReset("xiao", false);
        simulation.RunMilliseconds(300);
        // With GPIO8 low as well, which floats here, the ESP32-C3's ROM takes only USB.
        Assert.Matches("waiting for download|wait usb download", said.ToString()[before..]);
        simulation.HoldBoot("xiao", false);

        before = said.Length;
        simulation.HoldReset("xiao", true);
        simulation.RunMilliseconds(5);
        simulation.HoldReset("xiao", false);
        simulation.RunMilliseconds(700);
        Assert.Contains("SPI_FAST_FLASH_BOOT", said.ToString()[before..]);
    }
}
