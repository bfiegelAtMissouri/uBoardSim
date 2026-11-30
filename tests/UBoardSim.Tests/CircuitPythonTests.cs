// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using UBoardSim.Esp32.Boards;

namespace UBoardSim.Tests;

/// <summary>
/// The official CircuitPython firmware on the Feather ESP32-S3 TFT. These tests need Espressif's ROM ELF file and the
/// firmware, which are not in this repository: set UBOARDSIM_ESP32S3_ROM_ELF to esp32s3_rev0_rom.elf
/// (espressif/esp-rom-elfs) and UBOARDSIM_ESP32S3_CIRCUITPYTHON to the full flash image for the Adafruit Feather
/// ESP32-S3 TFT (circuitpython.org). Without them they are skipped. The sensor test also needs Adafruit's CircuitPython
/// libraries for the sensors, as .py or .mpy files in the layout of a CIRCUITPY lib folder (adafruit_bus_device,
/// adafruit_register, adafruit_lsm6ds, adafruit_bme280, and adafruit_vl53l1x), in the folder that
/// UBOARDSIM_CIRCUITPYTHON_LIBS names. Each test is a class of its own so that they run in parallel.
/// </summary>
static class CircuitPythonFirmware
{
    public const string RomVariable = "UBOARDSIM_ESP32S3_ROM_ELF";
    public const string CircuitPythonVariable = "UBOARDSIM_ESP32S3_CIRCUITPYTHON";
    public const string LibrariesVariable = "UBOARDSIM_CIRCUITPYTHON_LIBS";
}

public class CircuitPythonReplTests
{
    [Fact(DisplayName = "Feather ESP32-S3 TFT: CircuitPython boots, answers at its REPL over USB, and draws it on the TFT")]
    public void CircuitPythonRepl()
    {
        string? rom = Environment.GetEnvironmentVariable(CircuitPythonFirmware.RomVariable);
        string? image = Environment.GetEnvironmentVariable(CircuitPythonFirmware.CircuitPythonVariable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{CircuitPythonFirmware.RomVariable} does not name the ROM ELF file.");
        Assert.SkipUnless(null != image && File.Exists(image), $"{CircuitPythonFirmware.CircuitPythonVariable} does not name the firmware image.");
        var board = new FeatherEsp32S3Tft(File.ReadAllBytes(rom));
        board.LoadFlash(0, File.ReadAllBytes(image));
        var host = new UBoardSim.Esp32.Usb.UsbComputer();
        var serial = new StringBuilder();
        host.Received = bytes => serial.Append(Encoding.UTF8.GetString(bytes));
        board.PlugIn(host);

        bool RunUntil(Func<bool> condition, double seconds)
        {
            for (double t = 0; seconds > t; t += 0.05)
            {
                if (condition()) return true;
                board.RunSeconds(0.05);
            }
            return condition();
        }

        Assert.True(RunUntil(() => host.Open, 10), "The serial port did not open.");
        Assert.Contains((2, 2, 0), host.Interfaces.Select(f => (f.Class, f.Subclass, f.Protocol)));
        board.RunSeconds(0.5);
        host.Type("\r");
        Assert.True(RunUntil(() => serial.ToString().Contains(">>> "), 3), "No REPL prompt: " + serial);
        Assert.Contains("Adafruit CircuitPython", serial.ToString());
        serial.Clear();
        host.Type("print(6*7)\r");
        Assert.True(RunUntil(() => serial.ToString().Contains("\r\n42\r\n"), 3), "No answer: " + serial);

        // The console is on the screen too: white text on black.
        Assert.True(board.Display.DisplayOn);
        int white = 0;
        for (int y = 0; FeatherEsp32S3Tft.ScreenHeight > y; ++y)
            for (int x = 0; FeatherEsp32S3Tft.ScreenWidth > x; ++x)
                if (0xFFFFFF == board.GetScreenPixel(x, y)) ++white;
        Assert.InRange(white, 500, FeatherEsp32S3Tft.ScreenWidth * FeatherEsp32S3Tft.ScreenHeight / 2);
    }
}

public class CircuitPythonPreloadedDriveTests
{
    [Fact(DisplayName = "Feather ESP32-S3 TFT: CircuitPython runs the code.py put on a preloaded CIRCUITPY drive")]
    public void CircuitPythonRunsPreloadedCode()
    {
        string? rom = Environment.GetEnvironmentVariable(CircuitPythonFirmware.RomVariable);
        string? image = Environment.GetEnvironmentVariable(CircuitPythonFirmware.CircuitPythonVariable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{CircuitPythonFirmware.RomVariable} does not name the ROM ELF file.");
        Assert.SkipUnless(null != image && File.Exists(image), $"{CircuitPythonFirmware.CircuitPythonVariable} does not name the firmware image.");
        var board = new FeatherEsp32S3Tft(File.ReadAllBytes(rom));
        board.LoadFlash(0, File.ReadAllBytes(image));
        var drive = board.OpenFatPartition();
        Assert.NotNull(drive);
        drive.Format();
        drive.WriteAllText("code.py", """
            import board, digitalio, neopixel_write, time
            power = digitalio.DigitalInOut(board.NEOPIXEL_POWER)
            power.switch_to_output(True)
            pixel = digitalio.DigitalInOut(board.NEOPIXEL)
            pixel.direction = digitalio.Direction.OUTPUT
            neopixel_write.neopixel_write(pixel, bytearray([16, 32, 64]))
            n = 0
            while True:
                print("tick", n)
                n += 1
                time.sleep(0.25)
            """);
        var host = new UBoardSim.Esp32.Usb.UsbComputer();
        var serial = new StringBuilder();
        host.Received = bytes => serial.Append(Encoding.UTF8.GetString(bytes));
        board.PlugIn(host);
        for (double t = 0; 10 > t && !serial.ToString().Contains("tick 3"); t += 0.05) board.RunSeconds(0.05);
        Assert.Contains("tick 3", serial.ToString());
        // neopixel_write sends green, red, blue.
        Assert.Equal(0x201040, board.NeoPixel);
        // CircuitPython did not add its default files to the drive; it writes boot_out.txt at every start.
        Assert.Equal(["boot_out.txt", "code.py"], drive.List().Select(e => e.Name).Order());
    }
}

public class CircuitPythonDriveEditTests
{
    [Fact(DisplayName = "Feather ESP32-S3 TFT: saving code.py over USB mass storage makes CircuitPython reload and run it")]
    public void CircuitPythonReloadsEditedCode()
    {
        string? rom = Environment.GetEnvironmentVariable(CircuitPythonFirmware.RomVariable);
        string? image = Environment.GetEnvironmentVariable(CircuitPythonFirmware.CircuitPythonVariable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{CircuitPythonFirmware.RomVariable} does not name the ROM ELF file.");
        Assert.SkipUnless(null != image && File.Exists(image), $"{CircuitPythonFirmware.CircuitPythonVariable} does not name the firmware image.");
        var board = new FeatherEsp32S3Tft(File.ReadAllBytes(rom));
        board.LoadFlash(0, File.ReadAllBytes(image));
        var drive = board.OpenFatPartition()!;
        drive.Format();
        const string program = """
            import time
            while True:
                print("version 1")
                time.sleep(0.25)
            """;
        drive.WriteAllText("code.py", program);
        var computer = new UBoardSim.Esp32.Usb.UsbComputer();
        var serial = new StringBuilder();
        computer.Received = bytes => serial.Append(Encoding.UTF8.GetString(bytes));
        board.PlugIn(computer);

        bool RunUntil(Func<bool> condition, double seconds)
        {
            for (double t = 0; seconds > t; t += 0.05)
            {
                if (condition()) return true;
                board.RunSeconds(0.05);
            }
            return condition();
        }

        Assert.True(RunUntil(() => serial.ToString().Contains("version 1"), 10), "code.py did not run: " + serial);
        bool? saved = null;
        computer.EditDrive(volume => volume.WriteAllText("code.py", program.Replace("version 1", "version 2")), ok => saved = ok);
        Assert.True(RunUntil(() => null != saved, 10), "The drive edit did not finish.");
        Assert.True(saved);
        Assert.True(computer.DriveMounted);
        Assert.True(RunUntil(() => serial.ToString().Contains("version 2"), 5), "No reload: " + serial);
        Assert.Contains("auto-reload", serial.ToString());
        // The program's own view of its flash holds the new file too.
        Assert.Contains("version 2", board.OpenFatPartition()!.ReadAllText("code.py"));
    }
}

public class CircuitPythonResetTests
{
    [Fact(DisplayName = "Feather ESP32-S3 TFT: microcontroller.reset() reboots the chip, and the computer enumerates it again")]
    public void CircuitPythonResets()
    {
        string? rom = Environment.GetEnvironmentVariable(CircuitPythonFirmware.RomVariable);
        string? image = Environment.GetEnvironmentVariable(CircuitPythonFirmware.CircuitPythonVariable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{CircuitPythonFirmware.RomVariable} does not name the ROM ELF file.");
        Assert.SkipUnless(null != image && File.Exists(image), $"{CircuitPythonFirmware.CircuitPythonVariable} does not name the firmware image.");
        var board = new FeatherEsp32S3Tft(File.ReadAllBytes(rom));
        board.LoadFlash(0, File.ReadAllBytes(image));
        var drive = board.OpenFatPartition()!;
        drive.Format();
        drive.WriteAllText("code.py", """
            import microcontroller, time
            time.sleep(0.5)
            microcontroller.reset()
            """);
        var computer = new UBoardSim.Esp32.Usb.UsbComputer();
        board.PlugIn(computer);
        var states = new List<bool>();
        for (double t = 0; 12 > t && 1 > board.Chip.Resets; t += 0.05)
        {
            board.RunSeconds(0.05);
            if (0 == states.Count || states[^1] != computer.Open) states.Add(computer.Open);
        }
        Assert.Equal(1, board.Chip.Resets);
        // The serial port opened, closed when the device went away, and opens again after the reboot.
        for (double t = 0; 8 > t && !computer.Open; t += 0.05) board.RunSeconds(0.05);
        Assert.True(computer.Open);
        Assert.Equal([false, true, false], states.Take(3));
        // ESP-IDF's esp_restart ends in a software CPU reset, which the ROM reports on UART0 (RTC_SW_CPU_RST, 0xC).
        Assert.Contains("rst:0xc (RTC_SW_CPU_RST)", board.Chip.Console.ToString());
    }
}

public class CircuitPythonSensorTests
{
    [Fact(DisplayName = "Feather ESP32-S3 TFT: Adafruit's CircuitPython libraries read the VL53L1X, LSM6DSOX, and BME280 on STEMMA QT")]
    public void SensorsReadThroughAdafruitLibraries()
    {
        string? rom = Environment.GetEnvironmentVariable(CircuitPythonFirmware.RomVariable);
        string? image = Environment.GetEnvironmentVariable(CircuitPythonFirmware.CircuitPythonVariable);
        string? libraries = Environment.GetEnvironmentVariable(CircuitPythonFirmware.LibrariesVariable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{CircuitPythonFirmware.RomVariable} does not name the ROM ELF file.");
        Assert.SkipUnless(null != image && File.Exists(image), $"{CircuitPythonFirmware.CircuitPythonVariable} does not name the firmware image.");
        Assert.SkipUnless(null != libraries && Directory.Exists(libraries), $"{CircuitPythonFirmware.LibrariesVariable} does not name the libraries folder.");
        var board = new FeatherEsp32S3Tft(File.ReadAllBytes(rom));
        board.LoadFlash(0, File.ReadAllBytes(image));
        var drive = board.OpenFatPartition()!;
        drive.Format();
        foreach (string file in Directory.GetFiles(libraries, "*", SearchOption.AllDirectories))
            if (file.EndsWith(".py") || file.EndsWith(".mpy"))
                drive.WriteAllBytes("lib/" + Path.GetRelativePath(libraries, file).Replace('\\', '/'), File.ReadAllBytes(file));
        drive.WriteAllText("code.py", """
            import time, board
            import adafruit_vl53l1x
            from adafruit_lsm6ds.lsm6dsox import LSM6DSOX
            from adafruit_bme280 import basic as adafruit_bme280
            i2c = board.STEMMA_I2C()
            tof = adafruit_vl53l1x.VL53L1X(i2c)
            tof.start_ranging()
            imu = LSM6DSOX(i2c)
            bme = adafruit_bme280.Adafruit_BME280_I2C(i2c)
            while True:
                while not tof.data_ready:
                    pass
                d = tof.distance
                tof.clear_interrupt()
                a = imu.acceleration
                g = imu.gyro
                print("reading %s %.2f %.2f %.2f %.3f %.3f %.3f %.2f %.2f %.2f" % (d, a[0], a[1], a[2], g[0], g[1], g[2], bme.temperature, bme.pressure, bme.relative_humidity))
                time.sleep(0.25)
            """);
        board.AddI2cDevice(new UBoardSim.Components.Vl53l1x { Distance = 123.4 });
        board.AddI2cDevice(new UBoardSim.Components.Lsm6dsox { Acceleration = (1, 2, 9.8), AngularRate = (10, -20, 30) });
        board.AddI2cDevice(new UBoardSim.Components.Bme280 { Temperature = 21.5, Pressure = 990.5, Humidity = 37.25 });
        var computer = new UBoardSim.Esp32.Usb.UsbComputer();
        var serial = new StringBuilder();
        computer.Received = bytes => serial.Append(Encoding.UTF8.GetString(bytes));
        board.PlugIn(computer);
        string? line = null;
        for (double t = 0; 15 > t && null == line; t += 0.05)
        {
            board.RunSeconds(0.05);
            line = serial.ToString().Split('\n').FirstOrDefault(l => l.StartsWith("reading ") && l.EndsWith("\r"));
        }
        Assert.True(null != line, "No reading: " + serial);
        // The distance in cm (from 123 mm), acceleration in m/s², the angular rate in rad/s, °C, hPa, and %RH.
        Assert.Equal("reading 12.3 1.00 2.00 9.80 0.175 -0.349 0.524 21.50 990.50 37.25", line.TrimEnd());
    }
}

public class CircuitPythonIoTests
{
    [Fact(DisplayName = "Feather ESP32-S3 TFT: CircuitPython's pwmio, analogio, and CPU temperature on the emulated chip")]
    public void PwmAnalogAndTemperature()
    {
        string? rom = Environment.GetEnvironmentVariable(CircuitPythonFirmware.RomVariable);
        string? image = Environment.GetEnvironmentVariable(CircuitPythonFirmware.CircuitPythonVariable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{CircuitPythonFirmware.RomVariable} does not name the ROM ELF file.");
        Assert.SkipUnless(null != image && File.Exists(image), $"{CircuitPythonFirmware.CircuitPythonVariable} does not name the firmware image.");
        var board = new FeatherEsp32S3Tft(File.ReadAllBytes(rom));
        board.LoadFlash(0, File.ReadAllBytes(image));
        var drive = board.OpenFatPartition()!;
        drive.Format();
        drive.WriteAllText("code.py", """
            import board, pwmio, analogio, microcontroller, time
            led = pwmio.PWMOut(board.D13, frequency=1000, duty_cycle=16384)
            a0 = analogio.AnalogIn(board.A0)
            a5 = analogio.AnalogIn(board.A5)
            while True:
                print("io %.3f %.3f %.1f" % (a0.value * 3.3 / 65535, a5.value * 3.3 / 65535, microcontroller.cpu.temperature))
                time.sleep(0.25)
            """);
        board.SetVoltage(18, 1.0);   // A0, on ADC2
        board.SetVoltage(8, 2.5);    // A5, on ADC1
        board.DieTemperature = 41;
        var computer = new UBoardSim.Esp32.Usb.UsbComputer();
        var serial = new StringBuilder();
        computer.Received = bytes => serial.Append(Encoding.UTF8.GetString(bytes));
        board.PlugIn(computer);
        string? line = null;
        for (double t = 0; 12 > t && null == line; t += 0.05)
        {
            board.RunSeconds(0.05);
            line = serial.ToString().Split('\n').FirstOrDefault(l => l.StartsWith("io ") && l.EndsWith("\r"));
        }
        Assert.Equal("io 1.000 2.500 41.0", line?.TrimEnd());
        Assert.Equal((1000.0, 16384), board.PwmOutput(13));
        // CircuitPython drives the backlight with PWM at full brightness.
        Assert.InRange(board.Backlight, 0.99, 1.0);
    }
}
