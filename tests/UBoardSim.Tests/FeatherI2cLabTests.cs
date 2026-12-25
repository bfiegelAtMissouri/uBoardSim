// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.Tests;

/// <summary>
/// The digital electronics labs' first Feather work: CircuitPython with Adafruit's own libraries (tests/CircuitPythonLibraries)
/// and Adafruit's I2C boards, wired to SCL, SDA, 3V, and GND in a design. Skipped without the ESP32-S3 mask ROM or CircuitPython
/// for the board.
/// </summary>
public class FeatherI2cLabTests
{
    private const string Program = """
        import time, board
        import adafruit_drv2605, adafruit_ltr390, adafruit_vl53l1x
        from adafruit_bme280 import basic as adafruit_bme280
        from adafruit_lsm6ds.lsm6dsox import LSM6DSOX
        from adafruit_pm25.i2c import PM25_I2C
        i2c = board.I2C()
        while not i2c.try_lock():
            pass
        found = " ".join("%02x" % address for address in i2c.scan())
        i2c.unlock()
        bme = adafruit_bme280.Adafruit_BME280_I2C(i2c)
        imu = LSM6DSOX(i2c)
        tof = adafruit_vl53l1x.VL53L1X(i2c)
        tof.start_ranging()
        air = PM25_I2C(i2c)
        light = adafruit_ltr390.LTR390(i2c)
        motor = adafruit_drv2605.DRV2605(i2c)
        motor.sequence[0] = adafruit_drv2605.Effect(47)
        while True:
            while not tof.data_ready:
                pass
            distance = tof.distance
            tof.clear_interrupt()
            print("scan", found)
            print("reading %.1f %.1f %.1f %.1f %.1f %.1f %d %d" % (bme.temperature, bme.pressure, bme.relative_humidity,
                imu.acceleration[2], distance, light.lux, air.read()["pm25 env"], light.uvs))
            motor.play()
            time.sleep(0.5)
        """;

    // Each board's part type and the values its sliders are set to first.
    private static readonly (string Type, double[] Values)[] Boards =
    [
        ("bme280", [21.5, 990.5, 37]), ("lsm6dsox", [1, 2, 9.8]), ("vl53l1x", [123.4]), ("pmsa003i", [4, 12, 15]), ("ltr390", [300, 1]), ("drv2605l", []),
    ];

    [Theory(DisplayName = "Feather labs: CircuitPython with Adafruit's libraries finds six Adafruit I2C boards on one breadboard, reads each, follows a changed value, and runs the vibration motor")]
    [InlineData(EspParts.FeatherS3Tft)]
    [InlineData(EspParts.FeatherS3ReverseTft)]
    public void SixBoards(string type)
    {
        string? rom = CircuitPythonFirmware.RomPath, libraries = CircuitPythonFirmware.LibrariesPath;
        string? image = EspParts.FeatherS3ReverseTft == type ? Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_REVERSE_CIRCUITPYTHON") : CircuitPythonFirmware.ImagePath;
        Assert.SkipUnless(null != rom && File.Exists(rom), "The ESP32-S3 mask ROM is not available.");
        Assert.SkipUnless(null != image && File.Exists(image), "CircuitPython for the board is not available.");
        Assert.SkipUnless(null != libraries && File.Exists(Path.Combine(libraries, "adafruit_drv2605.py")), "Adafruit's libraries are not available.");
        string folder = Directory.CreateTempSubdirectory("uboardsim-lab").FullName;
        try
        {
            // As a student's folder: code.py, and a lib folder beside it.
            File.WriteAllText(Path.Combine(folder, "code.py"), Program);
            foreach (string file in Directory.GetFiles(libraries, "*.py", SearchOption.AllDirectories))
            {
                string to = Path.Combine(folder, "lib", Path.GetRelativePath(libraries, file));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(file, to);
            }
            var project = new Project();
            project.Parts.Add(new PartInstance { Id = "feather", Type = type, X = 0, Y = 0, Program = Path.Combine(folder, "code.py") });
            foreach (var (index, (part, _)) in Boards.Index())
            {
                project.Parts.Add(new PartInstance { Id = part, Type = part, X = 100, Y = 20 * index });
                foreach (var (from, to) in new[] { ("3V", "VIN"), ("GND", "GND"), ("SCL", "SCL"), ("SDA", "SDA") })
                {
                    project.Wires.Add(new Wire { From = $"feather.{from}", To = $"{part}.{to}" });
                }
            }
            var simulation = new CircuitSimulation(project, PartLibrary.Builtin(),
                espFirmware: file => File.ReadAllBytes(FirmwareStore.Esp32S3Rom == file ? rom! : image!));
            Assert.Empty(simulation.Warnings);
            foreach (var (part, values) in Boards)
            {
                for (int i = 0; values.Length > i; ++i)
                {
                    simulation.Part<SensorControls>(part).Set(i, values[i]);
                }
            }
            var said = new StringBuilder();
            simulation.Feathers["feather"].SerialReceived += text => said.Append(text);
            void Until(string text, double seconds)
            {
                for (double t = 0; seconds > t && !said.ToString().Contains(text); t += 0.05)
                {
                    simulation.RunMilliseconds(50);
                }
                Assert.Contains(text, said.ToString());
            }
            simulation.PowerOn();
            // The Feather's own battery gauge is at 0x36.
            Until("scan 12 29 36 53 5a 6a 77", 15);
            Until("reading 21.5 990.5 37.0 9.8 12.3 300.0 12 24", 3);
            Assert.True(simulation.Part<HapticMotorDriver>("drv2605l").Chip.Playing);
            simulation.Part<SensorControls>("bme280").Set(0, 30);
            Until("reading 30.0 990.5", 3);
            Assert.DoesNotContain("Traceback", said.ToString());
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact(DisplayName = "Feather labs: the example design's program reads its boards over STEMMA QT cables, buzzes the motor when something is near, and says when nothing is in range")]
    public void Example()
    {
        string? rom = CircuitPythonFirmware.RomPath, image = CircuitPythonFirmware.ImagePath, libraries = CircuitPythonFirmware.LibrariesPath;
        Assert.SkipUnless(null != rom && File.Exists(rom), "The ESP32-S3 mask ROM is not available.");
        Assert.SkipUnless(null != image && File.Exists(image), "CircuitPython for the board is not available.");
        Assert.SkipUnless(null != libraries && File.Exists(Path.Combine(libraries, "adafruit_drv2605.py")), "Adafruit's libraries are not available.");
        string projects = Path.Combine(AppContext.BaseDirectory, "Projects"), folder = Directory.CreateTempSubdirectory("uboardsim-example").FullName;
        try
        {
            File.Copy(Path.Combine(projects, "feather-i2c-sensors", "code.py"), Path.Combine(folder, "code.py"));
            foreach (string file in Directory.GetFiles(libraries, "*.py", SearchOption.AllDirectories))
            {
                string to = Path.Combine(folder, "lib", Path.GetRelativePath(libraries, file));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(file, to);
            }
            var project = Project.FromJson(File.ReadAllText(Path.Combine(projects, "feather-i2c-sensors.ubsim")));
            project.Parts.Single(part => "feather" == part.Id).Program = Path.Combine(folder, "code.py");
            var simulation = new CircuitSimulation(project, PartLibrary.Builtin(),
                espFirmware: file => File.ReadAllBytes(FirmwareStore.Esp32S3Rom == file ? rom! : image!));
            Assert.Empty(simulation.Warnings);
            var said = new StringBuilder();
            simulation.Feathers["feather"].SerialReceived += text => said.Append(text);
            void Until(string text, double seconds)
            {
                for (double t = 0; seconds > t && !said.ToString().Contains(text); t += 0.05)
                {
                    simulation.RunMilliseconds(50);
                }
                Assert.Contains(text, said.ToString());
            }
            simulation.PowerOn();
            Until("Distance: 50.0 cm", 15);
            Assert.Contains("Temperature: 22.0 C   Humidity: 45 %   Pressure: 1013 hPa", said.ToString());
            Assert.Contains("Acceleration: 0.0, 0.0, 9.8 m/s^2", said.ToString());
            Assert.Contains("Light: 300 lux   UV index: 1.0", said.ToString());
            Assert.Contains("Dust: PM1.0 5, PM2.5 8, PM10 10 ug/m^3", said.ToString());
            Assert.Contains("10 um: [900, 270, 50, 6, 2, 0]", said.ToString());
            Assert.False(simulation.Part<HapticMotorDriver>("motor").Chip.Playing);
            simulation.Part<SensorControls>("distance").Set(0, 100);
            Until("Too close!", 4);
            simulation.RunMilliseconds(20);
            Assert.True(simulation.Part<HapticMotorDriver>("motor").Chip.Playing);
            simulation.Part<SensorControls>("distance").Set(0, 5000);
            Until("nothing in range", 4);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact(DisplayName = "STEMMA QT: TFT_I2C_POWER switches the socket's supply, and the cabled sensor starts over when it comes back")]
    public void SocketPower()
    {
        string? rom = CircuitPythonFirmware.RomPath, image = CircuitPythonFirmware.ImagePath;
        Assert.SkipUnless(null != rom && File.Exists(rom), "The ESP32-S3 mask ROM is not available.");
        Assert.SkipUnless(null != image && File.Exists(image), "CircuitPython for the board is not available.");
        string folder = Directory.CreateTempSubdirectory("uboardsim-socket").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "code.py"), """
                import time, board, digitalio
                i2c = board.I2C()
                while not i2c.try_lock():
                    pass
                def oversampling():
                    value = bytearray(1)
                    i2c.writeto_then_readfrom(0x77, bytes([0xF4]), value)
                    return value[0]
                i2c.writeto(0x77, bytes([0xF4, 0x24]))
                before = oversampling()
                power = digitalio.DigitalInOut(board.TFT_I2C_POWER)
                power.switch_to_output(False)
                time.sleep(0.1)
                try:
                    oversampling()
                except OSError:
                    print("no answer")
                power.value = True
                time.sleep(0.1)
                print("before %02x after %02x" % (before, oversampling()))
                """);
            var project = new Project();
            project.Parts.Add(new PartInstance { Id = "feather", Type = EspParts.FeatherS3Tft, X = 0, Y = 0, Program = Path.Combine(folder, "code.py") });
            project.Parts.Add(new PartInstance { Id = "bme", Type = "bme280", X = 40, Y = 0 });
            project.Wires.Add(new Wire { From = "feather.QT", To = "bme.QT" });
            var simulation = new CircuitSimulation(project, PartLibrary.Builtin(),
                espFirmware: file => File.ReadAllBytes(FirmwareStore.Esp32S3Rom == file ? rom! : image!));
            var said = new StringBuilder();
            simulation.Feathers["feather"].SerialReceived += text => said.Append(text);
            simulation.PowerOn();
            for (int i = 0; 200 > i && !said.ToString().Contains("after") && !said.ToString().Contains("Traceback"); ++i) simulation.RunMilliseconds(50);
            simulation.RunMilliseconds(50);
            string text = said.ToString();
            Assert.True(text.Contains("no answer") && text.Contains("before 24 after 00"), text);
            // The pin switches the display's supply too, and CircuitPython sets the display up only at its start.
            Assert.False(simulation.Feathers["feather"].Board.Display.DisplayOn);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact(DisplayName = "STEMMA QT: the breakout takes a cable's power, SDA, and SCL to a breadboard, and a breadboard's power to the cable's boards, with its light and pull-ups")]
    public void Breakout()
    {
        var project = Project.FromJson("""
            {
              "format": 1,
              "parts": [
                { "id": "bb", "type": "breadboard-830", "x": 0, "y": 0 },
                { "id": "vcc", "type": "dc-supply", "x": 80, "y": 0, "params": { "volts": 3.3 } },
                { "id": "qt", "type": "stemma-qt-breakout", "x": 10, "y": 5 },
                { "id": "off", "type": "stemma-qt-breakout", "x": 30, "y": 5 },
                { "id": "bme", "type": "bme280", "x": 90, "y": 30 }
              ],
              "wires": [{ "from": "vcc.+", "to": "qt.VIN" }, { "from": "vcc.-", "to": "qt.GND" }, { "from": "vcc.-", "to": "off.GND" }, { "from": "qt.QT", "to": "bme.QT" }]
            }
            """);
        var nets = Netlist.Build(project, PartLibrary.Builtin());
        foreach (string pin in new[] { "VIN", "GND", "SDA", "SCL" }) Assert.True(nets.Connected(new PinRef("qt", pin), new PinRef("bme", pin)));
        Assert.False(nets.Connected(PinRef.Parse("qt.SDA"), PinRef.Parse("qt.SCL")));
        var simulation = new CircuitSimulation(project, PartLibrary.Builtin());
        simulation.PowerOn();
        simulation.RunMilliseconds(5);
        Assert.True(simulation.Part<StemmaBreakout>("qt").Lit);
        Assert.False(simulation.Part<StemmaBreakout>("off").Lit);
        Assert.InRange(simulation.NodeOf(PinRef.Parse("bme.VIN")).Volts, 3.2, 3.31);
        Assert.InRange(simulation.NodeOf(PinRef.Parse("bme.SDA")).Volts, 3.2, 3.31);
        Assert.InRange(simulation.NodeOf(PinRef.Parse("off.SDA")).Volts, -0.1, 0.1);
    }

    [Fact(DisplayName = "STEMMA QT: CircuitPython on a Feather reads a sensor on a breadboard through a cable to the breakout")]
    public void ThroughBreakout()
    {
        string? rom = CircuitPythonFirmware.RomPath, image = CircuitPythonFirmware.ImagePath;
        Assert.SkipUnless(null != rom && File.Exists(rom), "The ESP32-S3 mask ROM is not available.");
        Assert.SkipUnless(null != image && File.Exists(image), "CircuitPython for the board is not available.");
        string folder = Directory.CreateTempSubdirectory("uboardsim-breakout").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "code.py"), """
                import time, board
                time.sleep(1)  # until the computer's serial port is open
                i2c = board.STEMMA_I2C()
                while not i2c.try_lock():
                    pass
                print("found", [hex(address) for address in i2c.scan()], "done")
                """);
            var project = new Project();
            project.Parts.Add(new PartInstance { Id = "feather", Type = EspParts.FeatherS3Tft, X = 0, Y = 0, Program = Path.Combine(folder, "code.py") });
            project.Parts.Add(new PartInstance { Id = "qt", Type = StemmaBreakout.Type, X = 40, Y = 0 });
            project.Parts.Add(new PartInstance { Id = "bme", Type = "bme280", X = 60, Y = 0 });
            project.Wires.Add(new Wire { From = "feather.QT", To = "qt.QT" });
            foreach (string pin in new[] { "VIN", "GND", "SDA", "SCL" }) project.Wires.Add(new Wire { From = $"qt.{pin}", To = $"bme.{pin}" });
            var simulation = new CircuitSimulation(project, PartLibrary.Builtin(),
                espFirmware: file => File.ReadAllBytes(FirmwareStore.Esp32S3Rom == file ? rom! : image!));
            var said = new StringBuilder();
            simulation.Feathers["feather"].SerialReceived += text => said.Append(text);
            simulation.PowerOn();
            for (int i = 0; 200 > i && !said.ToString().Contains("done") && !said.ToString().Contains("Traceback"); ++i) simulation.RunMilliseconds(50);
            Assert.True(said.ToString().Contains("0x77"), said.ToString());
            Assert.True(simulation.Part<StemmaBreakout>("qt").Lit);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact(DisplayName = "STEMMA QT: a cable joins two boards' ground, power, SDA, and SCL; one from a socket to a header pin is refused")]
    public void Cable()
    {
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "a", Type = "bme280", X = 0, Y = 0 });
        project.Parts.Add(new PartInstance { Id = "b", Type = EspParts.FeatherS3ReverseTft, X = 20, Y = 0 });
        project.Wires.Add(new Wire { From = "b.QT", To = "a.QT2" });
        var nets = Netlist.Build(project, PartLibrary.Builtin());
        foreach (var (one, other) in new[] { ("a.GND", "b.GND"), ("a.VIN", $"b.{CableSocket.SwitchedSupply}"), ("a.SDA", "b.SDA"), ("a.SCL", "b.SCL") })
        {
            Assert.True(nets.Connected(PinRef.Parse(one), PinRef.Parse(other)));
        }
        Assert.False(nets.Connected(PinRef.Parse("a.SDA"), PinRef.Parse("a.SCL")));
        Assert.False(nets.Connected(PinRef.Parse("a.VIN"), PinRef.Parse("b.3V")));
        project.Wires.Add(new Wire { From = "a.QT", To = "b.SDA" });
        Assert.Throws<FormatException>(() => Netlist.Build(project, PartLibrary.Builtin()));
    }
}
