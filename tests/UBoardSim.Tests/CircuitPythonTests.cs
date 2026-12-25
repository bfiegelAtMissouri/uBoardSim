// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using UBoardSim.Esp32.Boards;
using UBoardSim.Components.Storage;

namespace UBoardSim.Tests;

/// <summary>
/// The official CircuitPython firmware on the Feather ESP32-S3 TFT. The firmware image (firmware/circuitpython) and
/// Adafruit's CircuitPython libraries for the sensors (tests/CircuitPythonLibraries) are in this repository;
/// UBOARDSIM_ESP32S3_CIRCUITPYTHON and UBOARDSIM_CIRCUITPYTHON_LIBS can name others. Espressif's ROM ELF file is not:
/// set UBOARDSIM_ESP32S3_ROM_ELF to esp32s3_rev0_rom.elf (espressif/esp-rom-elfs), or run the app once to download it
/// into its firmware cache, which the tests also look in. Without it they are skipped. Each test is a class of its own
/// so that they run in parallel.
/// </summary>
static class CircuitPythonFirmware
{
    public const string RomVariable = "UBOARDSIM_ESP32S3_ROM_ELF";
    public const string CircuitPythonVariable = "UBOARDSIM_ESP32S3_CIRCUITPYTHON";
    public const string LibrariesVariable = "UBOARDSIM_CIRCUITPYTHON_LIBS";

    /// <summary>The repository's root: the folder above the tests that holds UBoardSim.sln.</summary>
    public static string? RepositoryRoot
    {
        get
        {
            for (var folder = new DirectoryInfo(AppContext.BaseDirectory); null != folder; folder = folder.Parent)
                if (File.Exists(Path.Combine(folder.FullName, "UBoardSim.sln"))) return folder.FullName;
            return null;
        }
    }

    /// <summary>The ROM ELF: UBOARDSIM_ESP32S3_ROM_ELF, or the app's firmware cache.</summary>
    public static string? RomPath => Environment.GetEnvironmentVariable(RomVariable)
        ?? Path.Combine(UBoardSim.Esp32.Firmware.FirmwareStore.DefaultFolder, UBoardSim.Esp32.Firmware.FirmwareStore.Esp32S3Rom.Name);

    /// <summary>The CircuitPython image: UBOARDSIM_ESP32S3_CIRCUITPYTHON, or the repository's.</summary>
    public static string? ImagePath => Environment.GetEnvironmentVariable(CircuitPythonVariable)
        ?? (RepositoryRoot is string root ? Path.Combine(root, "firmware", "circuitpython",
            UBoardSim.Esp32.Firmware.FirmwareStore.CircuitPythonFeatherS3Tft.Name) : null);

    /// <summary>The libraries folder: UBOARDSIM_CIRCUITPYTHON_LIBS, or the repository's.</summary>
    public static string? LibrariesPath => Environment.GetEnvironmentVariable(LibrariesVariable)
        ?? (RepositoryRoot is string root ? Path.Combine(root, "tests", "CircuitPythonLibraries") : null);
}

public class LongTurnTests
{
    [Fact(DisplayName = "ESP32-S3: a core that runs alone through several turns at once reaches every register in CircuitPython's start at the same cycle, with the same value, as in single turns")]
    public void SameAccesses()
    {
        string? rom = CircuitPythonFirmware.RomPath, image = CircuitPythonFirmware.ImagePath;
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{CircuitPythonFirmware.RomVariable} does not name the ROM ELF file, and the app has not downloaded it.");
        Assert.SkipUnless(null != image && File.Exists(image), $"{CircuitPythonFirmware.CircuitPythonVariable} does not name the firmware image.");
        // The random number register, no two reads of which are alike, and SPI1's data, which takes such numbers to the flash.
        static bool IsRandom(uint address) => address is 0x6003_507C or >= 0x6000_2058 and < 0x6000_2098;
        const double Seconds = 1.2;
        (long Rounds, long Accesses, List<int> Hashes) Run(ulong busyChunk)
        {
            var board = new FeatherEsp32S3Tft(File.ReadAllBytes(rom!));
            board.LoadFlash(0, File.ReadAllBytes(image!));
            var chip = board.Chip;
            chip.BusyChunk = busyChunk;
            // A hash for each 1024 accesses.
            var hashes = new List<int>();
            long accesses = 0;
            int hash = 0;
            chip.Bus.PeripheralAccess += (address, value, write) =>
            {
                hash = HashCode.Combine(hash, chip.Cycles, address, IsRandom(address) ? 0 : value, write, chip.Cores[0].Pc, chip.Cores[1].Pc);
                if (0 == (++accesses & 1023)) hashes.Add(hash);
            };
            long rounds = 0;
            for (; Seconds * UBoardSim.Esp32.Esp32S3Peripherals.CpuHz > chip.Cycles; ++rounds) chip.RunRound();
            return (rounds, accesses, hashes);
        }
        var single = Run(0);
        var several = Run(4096);
        TestContext.Current.TestOutputHelper?.WriteLine($"{single.Accesses} accesses in {single.Rounds} and {several.Rounds} rounds");
        Assert.True(several.Rounds < single.Rounds - 5000);
        int both = Math.Min(single.Hashes.Count, several.Hashes.Count);
        Assert.True(100 < both);
        Assert.Equal(single.Hashes.Take(both), several.Hashes.Take(both));
    }
}

public class CircuitPythonReplTests
{
    [Fact(DisplayName = "Feather ESP32-S3 TFT: CircuitPython boots, answers at its REPL over USB, and draws it on the TFT")]
    public void CircuitPythonRepl()
    {
        string? rom = CircuitPythonFirmware.RomPath;
        string? image = CircuitPythonFirmware.ImagePath;
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{CircuitPythonFirmware.RomVariable} does not name the ROM ELF file, and the app has not downloaded it.");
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
        string? rom = CircuitPythonFirmware.RomPath;
        string? image = CircuitPythonFirmware.ImagePath;
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{CircuitPythonFirmware.RomVariable} does not name the ROM ELF file, and the app has not downloaded it.");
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
        string? rom = CircuitPythonFirmware.RomPath;
        string? image = CircuitPythonFirmware.ImagePath;
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{CircuitPythonFirmware.RomVariable} does not name the ROM ELF file, and the app has not downloaded it.");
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
        string? rom = CircuitPythonFirmware.RomPath;
        string? image = CircuitPythonFirmware.ImagePath;
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{CircuitPythonFirmware.RomVariable} does not name the ROM ELF file, and the app has not downloaded it.");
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
        // The serial port opened, closes when CircuitPython resets the USB controller as it starts again, and then opens.
        for (double t = 0; 8 > t && 4 > states.Count; t += 0.01)
        {
            board.RunSeconds(0.01);
            if (states[^1] != computer.Open) states.Add(computer.Open);
        }
        Assert.Equal([false, true, false, true], states);
        // ESP-IDF's esp_restart ends in a software CPU reset, which the ROM reports on UART0 (RTC_SW_CPU_RST, 0xC).
        Assert.Contains("rst:0xc (RTC_SW_CPU_RST)", board.Chip.Console.ToString());
    }
}

public class CircuitPythonSensorTests
{
    [Fact(DisplayName = "Feather ESP32-S3 TFT: Adafruit's CircuitPython libraries read the VL53L1X, LSM6DSOX, and BME280 on STEMMA QT")]
    public void SensorsReadThroughAdafruitLibraries()
    {
        string? rom = CircuitPythonFirmware.RomPath;
        string? image = CircuitPythonFirmware.ImagePath;
        string? libraries = CircuitPythonFirmware.LibrariesPath;
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{CircuitPythonFirmware.RomVariable} does not name the ROM ELF file, and the app has not downloaded it.");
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

    [Fact(DisplayName = "Feather ESP32-S3 TFT: Adafruit's CircuitPython libraries read the PMSA003I and LTR390 on STEMMA QT")]
    public void AirQualityAndUvThroughAdafruitLibraries()
    {
        string? rom = CircuitPythonFirmware.RomPath;
        string? image = CircuitPythonFirmware.ImagePath;
        string? libraries = CircuitPythonFirmware.LibrariesPath;
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{CircuitPythonFirmware.RomVariable} does not name the ROM ELF file, and the app has not downloaded it.");
        Assert.SkipUnless(null != image && File.Exists(image), $"{CircuitPythonFirmware.CircuitPythonVariable} does not name the firmware image.");
        Assert.SkipUnless(null != libraries && File.Exists(Path.Combine(libraries, "adafruit_ltr390.py")), $"{CircuitPythonFirmware.LibrariesVariable} does not name a libraries folder with adafruit_ltr390 and adafruit_pm25.");
        var board = new FeatherEsp32S3Tft(File.ReadAllBytes(rom));
        board.LoadFlash(0, File.ReadAllBytes(image));
        var drive = board.OpenFatPartition()!;
        drive.Format();
        foreach (string file in Directory.GetFiles(libraries, "*", SearchOption.AllDirectories))
            if (file.EndsWith(".py") || file.EndsWith(".mpy"))
                drive.WriteAllBytes("lib/" + Path.GetRelativePath(libraries, file).Replace('\\', '/'), File.ReadAllBytes(file));
        drive.WriteAllText("code.py", """
            import time, board
            import adafruit_ltr390
            from adafruit_pm25.i2c import PM25_I2C
            i2c = board.STEMMA_I2C()
            ltr = adafruit_ltr390.LTR390(i2c)
            pm = PM25_I2C(i2c)
            while True:
                q = pm.read()
                print("reading %d %d %d %d %d %.2f %d %.1f" % (q["pm10 standard"], q["pm25 env"], q["pm100 env"], q["particles 03um"], ltr.uvs, ltr.uvi, ltr.light, ltr.lux))
                time.sleep(0.25)
            """);
        double Now() => (double)board.Chip.Cycles / UBoardSim.Esp32.Esp32S3Peripherals.CpuHz;
        board.AddI2cDevice(new UBoardSim.Components.Pmsa003i { Concentration = (4, 12, 15) });
        board.AddI2cDevice(new UBoardSim.Components.Ltr390(Now) { Lux = 300, UvIndex = 1 });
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
        // At the driver's 3x gain and 16 bits, UVI 1 is 24 counts (23.96 rounded) and 300 lux is 375 counts.
        Assert.Equal("reading 4 12 15 900 24 1.00 375 300.0", line.TrimEnd());
    }
}

public class CircuitPythonIoTests
{
    [Fact(DisplayName = "Feather ESP32-S3 TFT: CircuitPython's pwmio, analogio, and CPU temperature on the emulated chip")]
    public void PwmAnalogAndTemperature()
    {
        string? rom = CircuitPythonFirmware.RomPath;
        string? image = CircuitPythonFirmware.ImagePath;
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{CircuitPythonFirmware.RomVariable} does not name the ROM ELF file, and the app has not downloaded it.");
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

public class CircuitPythonBoardIoTests
{
    [Fact(DisplayName = "Feather ESP32-S3 TFT: busio.UART on TX and RX, the BOOT button, the red LED, and the NeoPixel power pin")]
    public void UartButtonLedAndNeoPixelPower()
    {
        string? rom = CircuitPythonFirmware.RomPath;
        string? image = CircuitPythonFirmware.ImagePath;
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{CircuitPythonFirmware.RomVariable} does not name the ROM ELF file, and the app has not downloaded it.");
        Assert.SkipUnless(null != image && File.Exists(image), $"{CircuitPythonFirmware.CircuitPythonVariable} does not name the firmware image.");
        var board = new FeatherEsp32S3Tft(File.ReadAllBytes(rom));
        board.LoadFlash(0, File.ReadAllBytes(image));
        var drive = board.OpenFatPartition()!;
        drive.Format();
        drive.WriteAllText("code.py", """
            import board, busio, digitalio, neopixel_write, time
            uart = busio.UART(board.TX, board.RX, baudrate=9600, timeout=0)
            button = digitalio.DigitalInOut(board.BUTTON)
            button.switch_to_input(pull=digitalio.Pull.UP)
            led = digitalio.DigitalInOut(board.LED)
            led.switch_to_output()
            power = digitalio.DigitalInOut(board.NEOPIXEL_POWER)
            power.switch_to_output(False)
            pixel = digitalio.DigitalInOut(board.NEOPIXEL)
            pixel.direction = digitalio.Direction.OUTPUT
            neopixel_write.neopixel_write(pixel, bytearray([0, 255, 0]))
            uart.write(b"hello")
            while True:
                data = uart.read(32)
                if data:
                    uart.write(data.upper())
                led.value = not button.value
                power.value = not button.value
                time.sleep(0.05)
            """);
        var sent = new StringBuilder();
        board.SerialTransmitted += (pin, b) =>
        {
            if (FeatherEsp32S3Tft.SerialTx == pin) sent.Append((char)b);
        };
        board.PlugIn(new UBoardSim.Esp32.Usb.UsbComputer());
        for (double t = 0; 12 > t && "hello" != sent.ToString(); t += 0.05) board.RunSeconds(0.05);
        Assert.Equal("hello", sent.ToString());
        board.RunSeconds(0.2);
        // The NeoPixel took its color but has no power; the LED is off until the button is pressed.
        Assert.Equal(0, board.NeoPixel);
        Assert.Equal(0, board.DutyCycle(FeatherEsp32S3Tft.RedLed));
        Assert.True(board.SendSerial(FeatherEsp32S3Tft.SerialRx, "ping"u8));
        board.SetBootButton(true);
        board.RunSeconds(0.3);
        Assert.Equal("helloPING", sent.ToString());
        Assert.Equal(1, board.DutyCycle(FeatherEsp32S3Tft.RedLed));
        Assert.Equal(0xFF0000, board.NeoPixel);
        board.SetBootButton(false);
        board.RunSeconds(0.3);
        Assert.Equal(0, board.DutyCycle(FeatherEsp32S3Tft.RedLed));
    }
}

public class CircuitPythonPulseInTests
{
    [Fact(DisplayName = "Feather ESP32-S3 TFT: pulseio.PulseIn measures the pulse widths of a waveform on D5")]
    public void PulseInWidths()
    {
        string? rom = CircuitPythonFirmware.RomPath;
        string? image = CircuitPythonFirmware.ImagePath;
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{CircuitPythonFirmware.RomVariable} does not name the ROM ELF file, and the app has not downloaded it.");
        Assert.SkipUnless(null != image && File.Exists(image), $"{CircuitPythonFirmware.CircuitPythonVariable} does not name the firmware image.");
        var board = new FeatherEsp32S3Tft(File.ReadAllBytes(rom));
        board.LoadFlash(0, File.ReadAllBytes(image));
        var drive = board.OpenFatPartition()!;
        drive.Format();
        drive.WriteAllText("code.py", """
            import board, pulseio, time
            pulses = pulseio.PulseIn(board.D5, maxlen=20, idle_state=True)
            end = time.monotonic() + 10
            while len(pulses) < 6 and time.monotonic() < end:
                print("waiting")
                time.sleep(0.05)
            time.sleep(0.1)
            print("pulses", [pulses[i] for i in range(len(pulses))])
            """);
        var computer = new UBoardSim.Esp32.Usb.UsbComputer();
        var serial = new StringBuilder();
        computer.Received = bytes => serial.Append(Encoding.UTF8.GetString(bytes));
        board.PlugIn(computer);
        var pin = board.GetPin(5);
        pin.Apply(true);
        for (double t = 0; 12 > t && !serial.ToString().Contains("waiting"); t += 0.05) board.RunSeconds(0.05);
        // Low 500 us, high 1000 us, low 1500 us, high 2000 us, low 250 us, then high: the last level runs into the
        // idle threshold, which PulseIn reports as 65535.
        double at = 0.001;
        bool level = false;
        foreach (int widthUs in new[] { 500, 1000, 1500, 2000, 250 })
        {
            bool next = level;
            board.Chip.ScheduleIn(at, () => pin.Apply(next));
            at += widthUs * 1e-6;
            level = !level;
        }
        board.Chip.ScheduleIn(at, () => pin.Apply(true));
        for (double t = 0; 3 > t && !serial.ToString().Contains("pulses"); t += 0.05) board.RunSeconds(0.05);
        board.RunSeconds(0.1);
        string output = serial.ToString();
        int start = output.IndexOf("pulses ", StringComparison.Ordinal);
        Assert.True(0 <= start, output);
        Assert.Equal("pulses [500, 1000, 1500, 2000, 250, 65535]", output[start..].Split('\r', '\n')[0]);
    }
}

public class CircuitPythonAudioTests
{
    static FeatherEsp32S3Tft? Board(string code)
    {
        string? rom = CircuitPythonFirmware.RomPath;
        string? image = CircuitPythonFirmware.ImagePath;
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{CircuitPythonFirmware.RomVariable} does not name the ROM ELF file, and the app has not downloaded it.");
        Assert.SkipUnless(null != image && File.Exists(image), $"{CircuitPythonFirmware.CircuitPythonVariable} does not name the firmware image.");
        var board = new FeatherEsp32S3Tft(File.ReadAllBytes(rom));
        board.LoadFlash(0, File.ReadAllBytes(image));
        var drive = board.OpenFatPartition()!;
        drive.Format();
        drive.WriteAllText("code.py", code);
        return board;
    }

    [Fact(DisplayName = "Feather ESP32-S3 TFT: audiobusio.I2SOut plays a RawSample on D11 at its sample rate")]
    public void I2sOutPlaysSample()
    {
        var board = Board("""
            import array, audiobusio, audiocore, board, time
            wave = array.array("h", [0, 1000, 2000, -1000, -2000, 3000, 4000, -4000])
            i2s = audiobusio.I2SOut(board.D9, board.D10, board.D11)
            start = time.monotonic_ns()
            i2s.play(audiocore.RawSample(wave, sample_rate=8000), loop=True)
            time.sleep(0.5)
            i2s.stop()
            print("played", (time.monotonic_ns() - start) // 1000, "us, stopped")
            """)!;
        var frames = new List<int[]>();
        board.AudioFrameSent += (pin, frame) =>
        {
            if (11 == pin) frames.Add(frame);
        };
        var computer = new UBoardSim.Esp32.Usb.UsbComputer();
        var serial = new StringBuilder();
        computer.Received = bytes => serial.Append(Encoding.UTF8.GetString(bytes));
        board.PlugIn(computer);
        for (double t = 0; 12 > t && !serial.ToString().Contains("stopped"); t += 0.05) board.RunSeconds(0.05);
        Assert.Contains("stopped", serial.ToString());
        // 8000 frames a second for as long as it played (half a second, and the redrawing of the display that play() lets
        // through), give or take the buffers in flight at the start and the stop, less the time play() takes to start.
        int microseconds = int.Parse(System.Text.RegularExpressions.Regex.Match(serial.ToString(), @"played (\d+) us").Groups[1].Value);
        Assert.InRange(microseconds, 500_000, 620_000);
        Assert.InRange(frames.Count, microseconds * 0.008 - 200, microseconds * 0.008 + 100);
        int[] wave = [0, 1000, 2000, -1000, -2000, 3000, 4000, -4000];
        int start = Enumerable.Range(0, frames.Count - 1).First(i => 0 == frames[i][0] && 1000 == frames[i + 1][0]);
        for (int i = 0; 64 > i; ++i) Assert.Equal([wave[i % 8], wave[i % 8]], frames[start + i]);
    }

    [Fact(DisplayName = "Feather ESP32-S3 TFT: audiobusio.PDMIn records the samples of a microphone on D10")]
    public void PdmInRecords()
    {
        var board = Board("""
            import array, audiobusio, board, time
            mic = audiobusio.PDMIn(board.D9, board.D10, sample_rate=16000, bit_depth=16)
            samples = array.array("H", [0] * 16)
            while True:
                mic.record(samples, len(samples))
                print("recorded", list(samples))
                time.sleep(0.2)
            """)!;
        int next = 0;
        board.AudioInput = (pin, slot) => 10 == pin ? ++next & 0x7FFF : 0;
        var computer = new UBoardSim.Esp32.Usb.UsbComputer();
        var serial = new StringBuilder();
        computer.Received = bytes => serial.Append(Encoding.UTF8.GetString(bytes));
        board.PlugIn(computer);
        bool Recorded() => serial.ToString() is var text && text.IndexOf("recorded [", StringComparison.Ordinal) is int at
            && 0 <= at && 0 < text.IndexOf(']', at);
        for (double t = 0; 12 > t && !Recorded(); t += 0.05) board.RunSeconds(0.05);
        string output = serial.ToString();
        int at = output.IndexOf("recorded [", StringComparison.Ordinal);
        Assert.True(0 <= at, output);
        var values = output[(at + 10)..output.IndexOf(']', at)].Split(", ").Select(int.Parse).ToArray();
        Assert.Equal(16, values.Length);
        // Consecutive samples of the microphone's ramp.
        for (int i = 1; values.Length > i; ++i) Assert.Equal(1, values[i] - values[i - 1]);
    }
}

public class CircuitPythonSdCardTests
{
    [Fact(DisplayName = "Feather ESP32-S3 TFT: sdcardio reads and writes files on a microSD card in SPI mode with CS on D10")]
    public void SdCardReadAndWrite()
    {
        string? rom = CircuitPythonFirmware.RomPath;
        string? image = CircuitPythonFirmware.ImagePath;
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{CircuitPythonFirmware.RomVariable} does not name the ROM ELF file, and the app has not downloaded it.");
        Assert.SkipUnless(null != image && File.Exists(image), $"{CircuitPythonFirmware.CircuitPythonVariable} does not name the firmware image.");
        var board = new FeatherEsp32S3Tft(File.ReadAllBytes(rom));
        board.LoadFlash(0, File.ReadAllBytes(image));
        var drive = board.OpenFatPartition()!;
        drive.Format();
        drive.CreateDirectory("sd");
        drive.WriteAllText("code.py", """
            import board, sdcardio, storage, time
            message = ""
            try:
                sd = sdcardio.SDCard(board.SPI(), board.D10)
                storage.mount(storage.VfsFat(sd), "/sd")
                with open("/sd/hello.txt") as f:
                    message = "read: " + f.read()
                with open("/sd/out.txt", "w") as f:
                    f.write("written by CircuitPython")
                storage.umount("/sd")
            except Exception as e:
                message = "error: " + repr(e)
            while True:
                print(message)
                time.sleep(0.2)
            """);
        var card = new byte[4 << 20];
        var volume = new FatVolume(card, 0, card.Length);
        volume.Format("SD");
        volume.WriteAllText("hello.txt", "hello from the card");
        board.AttachSpiSdCard(card, 10);
        var computer = new UBoardSim.Esp32.Usb.UsbComputer();
        var serial = new StringBuilder();
        computer.Received = bytes => serial.Append(Encoding.UTF8.GetString(bytes));
        board.PlugIn(computer);
        for (double t = 0; 15 > t && !serial.ToString().Contains("read:") && !serial.ToString().Contains("error:"); t += 0.05)
            board.RunSeconds(0.05);
        Assert.Contains("read: hello from the card", serial.ToString());
        Assert.Equal("written by CircuitPython", volume.ReadAllText("out.txt"));
    }
}

public class CircuitPythonCounterTests
{
    [Fact(DisplayName = "Feather ESP32-S3 TFT: countio counts pulses on D5 and rotaryio follows a quadrature encoder on D9 and D10")]
    public void CountioAndRotaryio()
    {
        string? rom = CircuitPythonFirmware.RomPath;
        string? image = CircuitPythonFirmware.ImagePath;
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{CircuitPythonFirmware.RomVariable} does not name the ROM ELF file, and the app has not downloaded it.");
        Assert.SkipUnless(null != image && File.Exists(image), $"{CircuitPythonFirmware.CircuitPythonVariable} does not name the firmware image.");
        var board = new FeatherEsp32S3Tft(File.ReadAllBytes(rom));
        board.LoadFlash(0, File.ReadAllBytes(image));
        var drive = board.OpenFatPartition()!;
        drive.Format();
        drive.WriteAllText("code.py", """
            import board, countio, rotaryio, time
            counter = countio.Counter(board.D5, edge=countio.Edge.RISE)
            encoder = rotaryio.IncrementalEncoder(board.D9, board.D10)
            print("ready")
            while True:
                print("count", counter.count, encoder.position)
                time.sleep(0.1)
            """);
        var computer = new UBoardSim.Esp32.Usb.UsbComputer();
        var serial = new StringBuilder();
        computer.Received = bytes => serial.Append(Encoding.UTF8.GetString(bytes));
        board.PlugIn(computer);
        for (double t = 0; 12 > t && !serial.ToString().Contains("count "); t += 0.05) board.RunSeconds(0.05);
        var pulse = board.GetPin(5);
        pulse.Apply(false);
        for (int i = 0; 5 > i; ++i)
        {
            pulse.Apply(true);
            board.RunSeconds(0.005);
            pulse.Apply(false);
            board.RunSeconds(0.005);
        }
        // Two turns of a quadrature encoder, four edges a detent, one way; then one turn back.
        var a = board.GetPin(9);
        var b = board.GetPin(10);
        a.Apply(true);
        b.Apply(true);
        board.RunSeconds(0.01);
        (bool A, bool B)[] forward = [(false, true), (false, false), (true, false), (true, true)];
        foreach (var (x, y) in forward.Concat(forward).Concat(forward.Reverse().Skip(1).Append((true, true))))
        {
            a.Apply(x);
            b.Apply(y);
            board.RunSeconds(0.005);
        }
        serial.Clear();
        string? line = null;
        for (double t = 0; 2 > t && null == line; t += 0.05)
        {
            board.RunSeconds(0.05);
            line = serial.ToString().Split('\n').FirstOrDefault(l => l.StartsWith("count ") && l.EndsWith("\r"));
        }
        Assert.Equal("count 5 1", line?.TrimEnd());
    }
}

public class CircuitPythonTouchTests
{
    [Fact(DisplayName = "Feather ESP32-S3 TFT: touchio takes the first pad for touched after power-on, as on the board, and a second TouchIn reads a touch on D6 and its release")]
    public void TouchPad()
    {
        string? rom = CircuitPythonFirmware.RomPath;
        string? image = CircuitPythonFirmware.ImagePath;
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{CircuitPythonFirmware.RomVariable} does not name the ROM ELF file, and the app has not downloaded it.");
        Assert.SkipUnless(null != image && File.Exists(image), $"{CircuitPythonFirmware.CircuitPythonVariable} does not name the firmware image.");
        var board = new FeatherEsp32S3Tft(File.ReadAllBytes(rom));
        board.LoadFlash(0, File.ReadAllBytes(image));
        var drive = board.OpenFatPartition()!;
        drive.Format();
        drive.WriteAllText("code.py", """
            import board, touchio, time
            pad = touchio.TouchIn(board.D6)
            time.sleep(0.1)
            first = pad.threshold, pad.value
            pad.deinit()
            pad = touchio.TouchIn(board.D6)
            while True:
                print("touch", *first, pad.threshold, pad.value, pad.raw_value)
                time.sleep(0.1)
            """);
        var computer = new UBoardSim.Esp32.Usb.UsbComputer();
        var serial = new StringBuilder();
        computer.Received = bytes => serial.Append(Encoding.UTF8.GetString(bytes));
        board.PlugIn(computer);
        string? Next()
        {
            serial.Clear();
            for (double t = 0; 12 > t; t += 0.05)
            {
                board.RunSeconds(0.05);
                string? line = serial.ToString().Split('\n').FirstOrDefault(l => l.StartsWith("touch ") && l.EndsWith("\r"));
                if (null != line) return line.TrimEnd();
            }
            return null;
        }
        Assert.Equal("touch 99 True 16020 False 15920", Next());
        board.SetTouch(6, true);
        board.RunSeconds(0.2);
        Assert.Equal("touch 99 True 16020 True 20920", Next());
        board.SetTouch(6, false);
        board.RunSeconds(0.2);
        Assert.Equal("touch 99 True 16020 False 15920", Next());
    }
}

public class CircuitPythonSleepTests
{
    [Fact(DisplayName = "Feather ESP32-S3 TFT: on battery, CircuitPython deep sleeps until a TimeAlarm and wakes through a DSLEEP reset")]
    public void DeepSleepWithoutUsb()
    {
        string? rom = CircuitPythonFirmware.RomPath;
        string? image = CircuitPythonFirmware.ImagePath;
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{CircuitPythonFirmware.RomVariable} does not name the ROM ELF file, and the app has not downloaded it.");
        Assert.SkipUnless(null != image && File.Exists(image), $"{CircuitPythonFirmware.CircuitPythonVariable} does not name the firmware image.");
        var board = new FeatherEsp32S3Tft(File.ReadAllBytes(rom));
        board.LoadFlash(0, File.ReadAllBytes(image));
        var drive = board.OpenFatPartition()!;
        drive.Format();
        // No USB host: the sleep is real, not CircuitPython's pretend deep sleep. The LED shows the wake alarm.
        drive.WriteAllText("code.py", """
            import alarm, board, digitalio, time
            led = digitalio.DigitalInOut(board.LED)
            led.switch_to_output(isinstance(alarm.wake_alarm, alarm.time.TimeAlarm))
            time.sleep(0.5)
            alarm.exit_and_deep_sleep_until_alarms(alarm.time.TimeAlarm(monotonic_time=time.monotonic() + 2))
            """);
        bool slept = false;
        for (double t = 0; 15 > t && 0 == board.Chip.Resets; t += 0.05)
        {
            board.RunSeconds(0.05);
            slept |= board.Chip.Bus.Peripherals.Rtc.Sleeping && board.Chip.Bus.Peripherals.Rtc.DeepSleep;
        }
        Assert.True(slept);
        Assert.Equal(1, board.Chip.Resets);
        Assert.Contains("rst:0x5 (DSLEEP)", board.Chip.Console.ToString());
        for (double t = 0; 10 > t && 1 != board.DutyCycle(FeatherEsp32S3Tft.RedLed); t += 0.05) board.RunSeconds(0.05);
        Assert.Equal(1, board.DutyCycle(FeatherEsp32S3Tft.RedLed));
    }
}

public class CircuitPythonTouchAlarmTests
{
    [Fact(DisplayName = "Feather ESP32-S3 TFT: on battery, CircuitPython deep sleeps until a TouchAlarm on D6 and wakes with it as the wake alarm")]
    public void DeepSleepUntilTouch()
    {
        string? rom = CircuitPythonFirmware.RomPath;
        string? image = CircuitPythonFirmware.ImagePath;
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{CircuitPythonFirmware.RomVariable} does not name the ROM ELF file, and the app has not downloaded it.");
        Assert.SkipUnless(null != image && File.Exists(image), $"{CircuitPythonFirmware.CircuitPythonVariable} does not name the firmware image.");
        var board = new FeatherEsp32S3Tft(File.ReadAllBytes(rom));
        board.LoadFlash(0, File.ReadAllBytes(image));
        var drive = board.OpenFatPartition()!;
        drive.Format();
        // No USB host: the sleep is real. The LED shows whether a TouchAlarm woke the board (CircuitPython 10.3.2's
        // TouchAlarm does not expose its pin).
        drive.WriteAllText("code.py", """
            import alarm, board, digitalio, time
            woke = alarm.wake_alarm
            led = digitalio.DigitalInOut(board.LED)
            led.switch_to_output(isinstance(woke, alarm.touch.TouchAlarm))
            time.sleep(0.5)
            alarm.exit_and_deep_sleep_until_alarms(alarm.touch.TouchAlarm(pin=board.D6))
            """);
        bool slept = false;
        for (double t = 0; 15 > t && !slept; t += 0.05)
        {
            board.RunSeconds(0.05);
            slept = board.Chip.Bus.Peripherals.Rtc.Sleeping && board.Chip.Bus.Peripherals.Rtc.DeepSleep;
        }
        Assert.True(slept);
        board.RunSeconds(0.5);
        Assert.Equal(0, board.Chip.Resets);                // untouched, it sleeps on
        board.SetTouch(6, true);
        for (double t = 0; 2 > t && 0 == board.Chip.Resets; t += 0.01) board.RunSeconds(0.01);
        board.SetTouch(6, false);
        Assert.Equal(1, board.Chip.Resets);
        board.RunSeconds(0.05); // the ROM prints its boot line
        Assert.Contains("rst:0x5 (DSLEEP)", board.Chip.Console.ToString());
        for (double t = 0; 10 > t && 1 != board.DutyCycle(FeatherEsp32S3Tft.RedLed); t += 0.05) board.RunSeconds(0.05);
        Assert.Equal(1, board.DutyCycle(FeatherEsp32S3Tft.RedLed));
    }
}

public class CircuitPythonProgramFileTests
{
    [Fact(DisplayName = "Feather ESP32-S3 TFT: CircuitPython runs code.txt before code.py, and FindPrograms lists the program files in that order")]
    public void ProgramFileOrder()
    {
        string? rom = CircuitPythonFirmware.RomPath;
        string? image = CircuitPythonFirmware.ImagePath;
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{CircuitPythonFirmware.RomVariable} does not name the ROM ELF file, and the app has not downloaded it.");
        Assert.SkipUnless(null != image && File.Exists(image), $"{CircuitPythonFirmware.CircuitPythonVariable} does not name the firmware image.");
        var feather = new CircuitPythonFeather(File.ReadAllBytes(rom), File.ReadAllBytes(image), new Dictionary<string, byte[]>
        {
            ["main.py"] = Encoding.UTF8.GetBytes("import time\nwhile True:\n    print('ran main.py')\n    time.sleep(0.5)\n"),
            ["code.py"] = Encoding.UTF8.GetBytes("import time\nwhile True:\n    print('ran code.py')\n    time.sleep(0.5)\n"),
            ["code.txt"] = Encoding.UTF8.GetBytes("import time\nwhile True:\n    print('ran code.txt')\n    time.sleep(0.5)\n"),
        });
        IReadOnlyList<string>? before = null;
        feather.FindPrograms(found => before = found);
        Assert.Equal(new[] { "code.txt", "code.py", "main.py" }, before);
        var serial = new StringBuilder();
        feather.SerialReceived += text => serial.Append(text);
        for (double t = 0; 15 > t && !serial.ToString().Contains("ran "); t += 0.05) feather.Run(0.05);
        feather.Run(1);
        Assert.True(serial.ToString().Contains("ran code.txt"), serial.ToString());
        Assert.DoesNotContain("ran code.py", serial.ToString());
        IReadOnlyList<string>? over = null;
        feather.FindPrograms(found => over = found);
        for (double t = 0; 10 > t && null == over; t += 0.05) feather.Run(0.05);
        Assert.Equal(new[] { "code.txt", "code.py", "main.py" }, over);
    }

    [Fact(DisplayName = "Feather ESP32-S3 TFT: the CIRCUITPY drive carries to a new board, code.py imports a library from lib, and a write that does not fit changes nothing")]
    public void DriveCarriesOver()
    {
        string? rom = CircuitPythonFirmware.RomPath;
        string? image = CircuitPythonFirmware.ImagePath;
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{CircuitPythonFirmware.RomVariable} does not name the ROM ELF file, and the app has not downloaded it.");
        Assert.SkipUnless(null != image && File.Exists(image), $"{CircuitPythonFirmware.CircuitPythonVariable} does not name the firmware image.");
        byte[] romBytes = File.ReadAllBytes(rom), firmware = File.ReadAllBytes(image);
        var first = new CircuitPythonFeather(romBytes, firmware);
        bool? saved = null;
        first.SaveFiles([
            ("lib/greeting.py", Encoding.UTF8.GetBytes("def text():\n    return 'hello from lib'\n")),
            ("code.py", Encoding.UTF8.GetBytes("import time\nimport greeting\nwhile True:\n    print(greeting.text())\n    time.sleep(0.5)\n")),
        ], ok => saved = ok);
        Assert.True(saved);
        // A file larger than the drive is refused, and the drive is left as it was.
        bool? tooBig = null;
        first.SaveFiles([("big.bin", new byte[first.DriveSize])], ok => tooBig = ok);
        Assert.False(tooBig);
        byte[] drive = first.DriveImage();

        var second = new CircuitPythonFeather(romBytes, firmware, drive: drive);
        IReadOnlyList<string>? files = null;
        second.UseDrive(volume => files = volume.ListAll().Select(entry => entry.Path).ToArray(), false);
        Assert.Equal(new[] { "lib", "lib/greeting.py", "sd", "sd/placeholder.txt", "code.py" }, files);
        var serial = new StringBuilder();
        second.SerialReceived += text => serial.Append(text);
        for (double t = 0; 15 > t && !serial.ToString().Contains("hello from lib"); t += 0.05) second.Run(0.05);
        Assert.True(serial.ToString().Contains("hello from lib"), serial.ToString());
    }
}
