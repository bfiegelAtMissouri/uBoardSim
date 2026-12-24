// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Esp32.Boards;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.Tests;

/// <summary>
/// The Adafruit Feather ESP32-S3 TFT and Reverse TFT on the breadboard. The CircuitPython tests need the ESP32-S3's
/// mask ROM (UBOARDSIM_ESP32S3_ROM_ELF, or the app's firmware cache) and CircuitPython 10.3.2 for the board: the
/// repository's image for the TFT, and UBOARDSIM_ESP32S3_REVERSE_CIRCUITPYTHON (or the app's firmware cache) for the
/// Reverse TFT. Without them they are skipped. References: Adafruit's schematics and board files for both boards,
/// and CircuitPython's board definitions.
/// </summary>
public class FeatherCircuitTests
{
    private static readonly PartLibrary Library = PartLibrary.Builtin();

    [Fact(DisplayName = "Feather ESP32-S3 parts: 28 legs, the long header (RST to DB) and the short header (BAT to SDA, four places in from the USB end) 0.8 in apart")]
    public void Pins()
    {
        var tft = Library.Definition(EspParts.FeatherS3Tft);
        Assert.Equal(PartLibrary.MicrocontrollerBoards, tft.Category);
        Assert.Equal(28, tft.Pins.Count);
        Assert.Equal((0, 0), (tft.Pin("RST").X, tft.Pin("RST").Y));
        Assert.Equal((15, 0), (tft.Pin("DB").X, tft.Pin("DB").Y));
        Assert.Equal((4, 8), (tft.Pin("BAT").X, tft.Pin("BAT").Y));
        Assert.Equal((15, 8), (tft.Pin("SDA").X, tft.Pin("SDA").Y));
        var reverse = Library.Definition(EspParts.FeatherS3ReverseTft);
        Assert.Equal(tft.Pins.Select(pin => (pin.Name, pin.X, pin.Y)), reverse.Pins.Select(pin => (pin.Name, pin.X, pin.Y)));
        // The headers' GPIOs differ only in TX, RX, SCL, and SDA.
        var tftPins = FeatherLayout.Tft.HeaderPins.ToDictionary(pin => pin.Name, pin => pin.Gpio);
        var reversePins = FeatherLayout.ReverseTft.HeaderPins.ToDictionary(pin => pin.Name, pin => pin.Gpio);
        Assert.Equal((1, 2, 41, 42), (tftPins["TX"], tftPins["RX"], tftPins["SCL"], tftPins["SDA"]));
        Assert.Equal((39, 38, 4, 3), (reversePins["TX"], reversePins["RX"], reversePins["SCL"], reversePins["SDA"]));
        Assert.Equal((18, 8, 43), (tftPins["A0"], tftPins["A5"], reversePins["DB"]));
        foreach (var (name, _) in FeatherLayout.Tft.HeaderPins)
        {
            Assert.Contains(tft.Pins, pin => name == pin.Name);
        }
    }

    [Fact(DisplayName = "Feather ESP32-S3 part: without the mask ROM the board does nothing, and the design still runs")]
    public void NoRom()
    {
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "feather", Type = EspParts.FeatherS3ReverseTft, X = 0, Y = 0 });
        var simulation = new CircuitSimulation(project, Library);
        Assert.Contains(simulation.Warnings, warning => warning.Contains("mask ROM", StringComparison.Ordinal));
        simulation.PowerOn();
        simulation.RunMilliseconds(5);
        Assert.Equal(0.005, simulation.Time, 9);
    }

    /// <summary>The CircuitPython program of the breadboard tests: D5 blinks every 50 ms; D9 copies D6, which has its
    /// pull-up on; on the Reverse TFT, D10 and D11 copy the D1 and D2 buttons (GPIO1 and GPIO2, pulled down) and D12 the
    /// D0 button (GPIO0, pulled up); "r" at the REPL prints A0's reading; "ready" is printed once a second.</summary>
    private const string Program = """
        import time
        import board
        import digitalio
        import analogio
        import supervisor
        import sys

        def output(pin):
            line = digitalio.DigitalInOut(pin)
            line.switch_to_output(False)
            return line

        def input(pin, pull):
            line = digitalio.DigitalInOut(pin)
            line.switch_to_input(pull=pull)
            return line

        blink = output(board.D5)
        copy = output(board.D9)
        button = input(board.D6, digitalio.Pull.UP)
        reverse = hasattr(board, "D0")
        if reverse:
            pressed = [(input(board.D1, digitalio.Pull.DOWN), output(board.D10)),
                       (input(board.D2, digitalio.Pull.DOWN), output(board.D11)),
                       (input(board.D0, digitalio.Pull.UP), output(board.D12))]
        a0 = analogio.AnalogIn(board.A0)
        last = time.monotonic()
        told = last
        while True:
            now = time.monotonic()
            if 1 <= now - told:
                print("ready")
                told = now
            if 0.05 <= now - last:
                blink.value = not blink.value
                last += 0.05
            copy.value = button.value
            if reverse:
                for source, target in pressed:
                    target.value = source.value
            if supervisor.runtime.serial_bytes_available:
                if "r" == sys.stdin.read(1):
                    print("a0", a0.value)
        """;

    /// <summary>A Feather running <see cref="Program"/>, with 100 kΩ from D5, D9, D10, D11, and D12 to GND, a
    /// pushbutton from D6 to GND, and 1.00 V from a bench supply on A0.</summary>
    internal static CircuitSimulation Bench(string type, string folder)
    {
        string? rom = CircuitPythonFirmware.RomPath;
        Assert.SkipUnless(null != rom && File.Exists(rom), "The ESP32-S3 mask ROM is not available.");
        var layout = EspParts.FeatherLayout(type)!;
        string? image = FeatherLayout.ReverseTft == layout
            ? Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_REVERSE_CIRCUITPYTHON")
                ?? Path.Combine(FirmwareStore.DefaultFolder, FirmwareStore.CircuitPythonFeatherS3ReverseTft.Name)
            : CircuitPythonFirmware.ImagePath;
        Assert.SkipUnless(null != image && File.Exists(image), $"CircuitPython for the {layout.Name} is not available.");
        Directory.CreateDirectory(folder);
        string program = Path.Combine(folder, "code.py");
        File.WriteAllText(program, Program);
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "feather", Type = type, X = 0, Y = 0, Program = program });
        void Add(string id, string partType, params (string Name, object Value)[] settings)
        {
            var part = new PartInstance { Id = id, Type = partType, X = 100 + 20 * project.Parts.Count, Y = 0 };
            if (0 < settings.Length)
            {
                part.Params = settings.ToDictionary(setting => setting.Name, setting => Project.Value(Convert.ToDouble(setting.Value)));
            }
            project.Parts.Add(part);
        }
        var wires = new List<(string, string)> { ("feather.D6", "btn.1"), ("btn.3", "feather.GND"),
            ("supply.+", "feather.A0"), ("supply.-", "feather.GND") };
        foreach (string pin in new[] { "D5", "D9", "D10", "D11", "D12" })
        {
            Add("load" + pin, "resistor", ("ohms", 100_000));
            wires.Add(($"feather.{pin}", $"load{pin}.1"));
            wires.Add(($"load{pin}.2", "feather.GND"));
        }
        Add("btn", "pushbutton");
        Add("supply", "dc-supply", ("volts", 1.0));
        foreach (var (from, to) in wires)
        {
            project.Wires.Add(new Wire { From = from, To = to });
        }
        byte[] romImage = File.ReadAllBytes(rom!), firmware = File.ReadAllBytes(image!);
        return new CircuitSimulation(project, Library, espFirmware: file => FirmwareStore.Esp32S3Rom == file ? romImage : firmware);
    }

    internal static double Volts(CircuitSimulation simulation, string pin) => simulation.Volts(PinRef.Parse("feather." + pin));

    /// <summary>Runs the bench until CircuitPython prints "ready"; returns the lines it printed after.</summary>
    internal static List<string> Start(CircuitSimulation simulation)
    {
        Assert.Empty(simulation.Warnings);
        var lines = new List<string>();
        simulation.Terminal!.LineReceived += line => lines.Add(line.Trim());
        simulation.PowerOn();
        for (int step = 0; 300 > step && !lines.Contains("ready"); ++step)
        {
            simulation.RunMilliseconds(50);
        }
        Assert.Contains("ready", lines);
        lines.Clear();
        simulation.Terminal.LineReceived += line =>
        {
            if ("ready" == line.Trim())
            {
                lines.Remove("ready");
            }
        };
        return lines;
    }

    internal static void CheckPins(CircuitSimulation simulation, List<string> lines)
    {
        // D5 blinks every 50 ms on the breadboard.
        var changes = new List<double>();
        bool was = 1.65 < Volts(simulation, "D5");
        for (int step = 0; 300 > step; ++step)
        {
            simulation.RunMilliseconds(1);
            bool now = 1.65 < Volts(simulation, "D5");
            if (now != was)
            {
                was = now;
                changes.Add(simulation.Time);
            }
        }
        Assert.InRange(changes.Count, 5, 7);
        Assert.InRange(Volts(simulation, "D9"), 3.2, 3.3);
        simulation.Part<PushbuttonState>("btn").Press();
        simulation.RunMilliseconds(20);
        Assert.InRange(Volts(simulation, "D9"), 0, 0.05);
        simulation.Part<PushbuttonState>("btn").Release();
        simulation.RunMilliseconds(20);
        Assert.InRange(Volts(simulation, "D9"), 3.2, 3.3);
        // 1.00 V on A0: CircuitPython scales the 12-bit reading to 16 bits.
        simulation.Terminal!.Send("r");
        simulation.RunMilliseconds(100);
        string reading = Assert.Single(lines, line => line.StartsWith("a0 ", StringComparison.Ordinal));
        Assert.InRange(int.Parse(reading[3..]), 18_000, 28_000);
    }
}

/// <summary>The Feather ESP32-S3 TFT running CircuitPython on the breadboard (a class of its own, so that it runs in
/// parallel with the Reverse TFT's).</summary>
public class FeatherTftCircuitTests
{
    [Fact(DisplayName = "Feather ESP32-S3 TFT on the breadboard: CircuitPython's code.py blinks a header pin on time, reads a pushbutton with the pull-up, and reads A0's voltage")]
    public void TftCircuitPython()
    {
        var simulation = FeatherCircuitTests.Bench(EspParts.FeatherS3Tft, Path.Combine(Path.GetTempPath(), "uboardsim-feather-tft"));
        FeatherCircuitTests.CheckPins(simulation, FeatherCircuitTests.Start(simulation));
    }
}

/// <summary>The Feather ESP32-S3 Reverse TFT running CircuitPython on the breadboard.</summary>
public class FeatherReverseTftCircuitTests
{
    [Fact(DisplayName = "Feather ESP32-S3 Reverse TFT on the breadboard: the same, and its D0, D1, and D2 buttons read low, high, and high when pressed")]
    public void ReverseTftCircuitPython()
    {
        var simulation = FeatherCircuitTests.Bench(EspParts.FeatherS3ReverseTft, Path.Combine(Path.GetTempPath(), "uboardsim-feather-reverse"));
        var lines = FeatherCircuitTests.Start(simulation);
        FeatherCircuitTests.CheckPins(simulation, lines);
        var session = simulation.Feathers["feather"];
        var buttons = session.Board.Layout.Buttons;
        Assert.Equal(["D0", "D1", "D2"], buttons.Select(button => button.Label));
        foreach (string pin in new[] { "D10", "D11" })
        {
            Assert.InRange(FeatherCircuitTests.Volts(simulation, pin), 0, 0.05);
        }
        Assert.InRange(FeatherCircuitTests.Volts(simulation, "D12"), 3.2, 3.3);
        foreach (var button in buttons)
        {
            session.Board.SetButton(button, true);
        }
        simulation.RunMilliseconds(20);
        Assert.InRange(FeatherCircuitTests.Volts(simulation, "D10"), 3.2, 3.3);
        Assert.InRange(FeatherCircuitTests.Volts(simulation, "D11"), 3.2, 3.3);
        Assert.InRange(FeatherCircuitTests.Volts(simulation, "D12"), 0, 0.05);
        foreach (var button in buttons)
        {
            session.Board.SetButton(button, false);
        }
        simulation.RunMilliseconds(20);
        Assert.InRange(FeatherCircuitTests.Volts(simulation, "D10"), 0, 0.05);
        Assert.InRange(FeatherCircuitTests.Volts(simulation, "D12"), 3.2, 3.3);
    }
}
