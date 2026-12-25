// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Esp32.Boards;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.Tests;

/// <summary>A Feather's power from its USB cable and from a battery on its JST socket or its BAT pin. The tests need the ESP32-S3's mask ROM, and
/// one needs CircuitPython for the board.</summary>
public class FeatherBatteryTests
{
    private static CircuitSimulation Bench(string? code, string type, bool battery, bool cable, params (string From, string To)[] wires)
    {
        string? rom = CircuitPythonFirmware.RomPath, image = CircuitPythonFirmware.ImagePath;
        Assert.SkipUnless(null != rom && File.Exists(rom), "The ESP32-S3 mask ROM is not available.");
        Assert.SkipUnless(null == code || (null != image && File.Exists(image)), "CircuitPython for the board is not available.");
        var project = new Project();
        project.Parts.Add(new PartInstance
        {
            Id = "feather", Type = type, X = 0, Y = 0, Program = code, Params = new() { [CircuitSimulation.PluggedInParam] = Project.Value(cable ? 1.0 : 0.0) },
        });
        project.Parts.Add(new PartInstance
        {
            Id = "bat", Type = CircuitSimulation.LithiumBattery, X = 40, Y = 0, Params = new() { [CircuitSimulation.BatteryChargeParam] = Project.Value(60.0) },
        });
        project.Parts.Add(new PartInstance { Id = "load", Type = "resistor", X = 60, Y = 0, Params = new() { ["ohms"] = Project.Value(10_000.0) } });
        if (battery) project.Wires.Add(new Wire { From = "bat.JST", To = "feather.JST" });
        foreach (var (from, to) in wires) project.Wires.Add(new Wire { From = from, To = to });
        var simulation = new CircuitSimulation(project, PartLibrary.Builtin(), espFirmware: file => File.ReadAllBytes(FirmwareStore.Esp32S3Rom == file ? rom! : image!));
        simulation.PowerOn();
        simulation.RunMilliseconds(5);
        return simulation;
    }

    private static double Volts(CircuitSimulation simulation, string pin) => simulation.Volts(new PinRef("feather", pin));

    [Theory(DisplayName = "Feather's power: USB charges the battery on the JST socket, the battery takes over without USB, and with neither the board is off")]
    [InlineData(EspParts.FeatherS3Tft)]
    [InlineData(EspParts.FeatherS3ReverseTft)]
    public void Sources(string type)
    {
        var simulation = Bench(null, type, true, true);
        Assert.Equal(5, Volts(simulation, "USB"), 0.01);
        Assert.Equal(3.3, Volts(simulation, "3V"), 0.01);
        Assert.InRange(simulation.CreateAmmeter("bat")!.Instant, -0.21, -0.18);
        simulation.BoardCables["feather"].Set(0, 0);
        simulation.RunMilliseconds(5);
        Assert.Equal(0, Volts(simulation, "USB"), 0.01);
        Assert.Equal(3.3, Volts(simulation, "3V"), 0.01);
        Assert.InRange(simulation.CreateAmmeter("bat")!.Instant, -0.001, 0.05);
        Assert.True(simulation.HasPower("feather"));
        // An empty cell is under 3.3 V, and so is the regulator's output.
        simulation.Part<LithiumCell>("bat").Set(0, 0);
        simulation.RunMilliseconds(5);
        Assert.InRange(Volts(simulation, "3V"), 3.1, 3.25);

        var bare = Bench(null, type, false, true);
        Assert.DoesNotContain(bare.Warnings, warning => warning.Contains("no battery", StringComparison.Ordinal));
        bare.BoardCables["feather"].Set(0, 0);
        bare.RunMilliseconds(5);
        Assert.False(bare.HasPower("feather"));
        Assert.Equal(0, Volts(bare, "3V"), 0.01);
        Assert.Contains(Bench(null, type, false, false).Warnings, warning => warning.Contains("it has no battery, so it is off", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Feather's power: EN to GND turns it off, and a battery on the BAT pin feeds it")]
    public void Pins()
    {
        Assert.False(Bench(null, EspParts.FeatherS3Tft, true, true, ("feather.EN", "feather.GND")).HasPower("feather"));
        Assert.True(Bench(null, EspParts.FeatherS3Tft, true, true, ("feather.EN", "load.1")).HasPower("feather"));
        var pin = Bench(null, EspParts.FeatherS3Tft, false, false, ("bat.+", "feather.BAT"), ("bat.-", "feather.GND"));
        Assert.True(pin.HasPower("feather"));
        Assert.Equal(3.3, Volts(pin, "3V"), 0.01);
    }

    [Fact(DisplayName = "Feather's power: a CircuitPython program reads the battery's charge, goes on when the cable is pulled, and starts anew after the board was off")]
    public void Program()
    {
        string folder = Directory.CreateTempSubdirectory("uboardsim-battery").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "code.py"), """
                import time, board, digitalio
                led = digitalio.DigitalInOut(board.D5)
                led.switch_to_output(True)
                i2c = board.I2C()
                while not i2c.try_lock():
                    pass
                value = bytearray(2)
                start = time.monotonic()
                while True:
                    i2c.writeto_then_readfrom(0x36, b"\x04", value)
                    print("charge", value[0], "ran", int(time.monotonic() - start), "s")
                    time.sleep(0.2)
                """);
            var simulation = Bench(Path.Combine(folder, "code.py"), EspParts.FeatherS3Tft, true, true, ("feather.D5", "load.1"), ("load.2", "feather.GND"));
            var said = new StringBuilder();
            simulation.Feathers["feather"].SerialReceived += text => said.Append(text);
            void Until(string text)
            {
                for (int i = 0; 200 > i && !said.ToString().Contains(text); ++i) simulation.RunMilliseconds(50);
                Assert.True(said.ToString().Contains(text), $"No \"{text}\": {said}");
            }
            Until("charge 60 ran 2 s");
            Assert.Equal(3.3, Volts(simulation, "D5"), 0.05);
            simulation.BoardCables["feather"].Set(0, 0);
            simulation.RunMilliseconds(100);
            said.Clear();
            simulation.RunMilliseconds(500);
            Assert.Equal("", said.ToString()); // nothing goes over a cable that is out
            Assert.Equal(3.3, Volts(simulation, "D5"), 0.05);
            simulation.BoardCables["feather"].Set(0, 1);
            Until("charge 60 ran 4 s"); // it did not start again
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact(DisplayName = "Feather's power: without a battery, pulling the cable stops the program, and plugging it in starts the program from its beginning")]
    public void Off()
    {
        string folder = Directory.CreateTempSubdirectory("uboardsim-off").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "code.py"), "import time, board, digitalio\nled = digitalio.DigitalInOut(board.D5)\nled.switch_to_output(True)\nwhile True:\n    time.sleep(1)\n");
            var simulation = Bench(Path.Combine(folder, "code.py"), EspParts.FeatherS3Tft, false, true, ("feather.D5", "load.1"), ("load.2", "feather.GND"));
            void UntilHigh()
            {
                for (int i = 0; 200 > i && 3 > Volts(simulation, "D5"); ++i) simulation.RunMilliseconds(50);
                Assert.Equal(3.3, Volts(simulation, "D5"), 0.05);
            }
            UntilHigh();
            simulation.BoardCables["feather"].Set(0, 0);
            simulation.RunMilliseconds(100);
            Assert.Equal(0, Volts(simulation, "D5"), 0.05);
            simulation.BoardCables["feather"].Set(0, 1);
            simulation.RunMilliseconds(20);
            Assert.InRange(Volts(simulation, "D5"), -0.1, 3); // it starts from its beginning
            UntilHigh();
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
