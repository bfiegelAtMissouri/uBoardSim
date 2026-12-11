// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32;
using UBoardSim.Esp32.Boards;
using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// The Arduino Nano ESP32: its pin map and header against the arduino-esp32 core's variant (io_pin_remap.cpp,
/// pins_arduino.h) and Arduino's datasheet, its LEDs, its 16 MB of flash, and its 8 MB of octal PSRAM. The tests that
/// run the chip need Espressif's ROM ELF file (UBOARDSIM_ESP32S3_ROM_ELF); the boot tests also need esp32sim's
/// web/wasm/fw/public folder (UBOARDSIM_ESP32S3_HELLO), with hello_world and pocket-tank, an ESP-IDF program built for
/// a board with an ESP32-S3R8 (octal PSRAM). Without them they are skipped.
/// </summary>
public class NanoEsp32Tests
{
    const string RomVariable = "UBOARDSIM_ESP32S3_ROM_ELF";
    const string HelloVariable = "UBOARDSIM_ESP32S3_HELLO";

    static byte[] Rom()
    {
        string? rom = Environment.GetEnvironmentVariable(RomVariable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{RomVariable} does not name the ROM ELF file.");
        return File.ReadAllBytes(rom);
    }

    static string Firmware(string file)
    {
        string? folder = Environment.GetEnvironmentVariable(HelloVariable);
        Assert.SkipUnless(null != folder && File.Exists(Path.Combine(folder, file)),
            $"{HelloVariable} does not name a folder with {file}.");
        return folder;
    }

    [Fact(DisplayName = "Nano ESP32: Arduino pin numbers map to the GPIOs of the core's io_pin_remap.cpp")]
    public void ArduinoPinMap()
    {
        int[] toGpioNumber = [44, 43, 5, 6, 7, 8, 9, 10, 17, 18, 21, 38, 47, 48, 46, 0, 45, 1, 2, 3, 4, 11, 12, 13, 14];
        Assert.Equal(toGpioNumber, ArduinoNanoEsp32.ArduinoPins.Select(pin => pin.Gpio));
        for (int pin = 0; 14 > pin; ++pin) Assert.Equal($"D{pin}", ArduinoNanoEsp32.ArduinoPins[pin].Name);
        for (int pin = 0; 8 > pin; ++pin) Assert.Equal($"A{pin}", ArduinoNanoEsp32.ArduinoPins[17 + pin].Name);
        Assert.Equal(48, ArduinoNanoEsp32.GpioOf("LED_BUILTIN"));
        Assert.Equal(48, ArduinoNanoEsp32.GpioOf("D13"));
        Assert.Equal(11, ArduinoNanoEsp32.GpioOf("A4"));
        Assert.Equal(-1, ArduinoNanoEsp32.GpioOf("D14"));
        Assert.Equal(13, ArduinoNanoEsp32.ArduinoPinOf(48));
        Assert.Equal(15, ArduinoNanoEsp32.ArduinoPinOf(0));
        Assert.Equal(-1, ArduinoNanoEsp32.ArduinoPinOf(19));
        Assert.Equal((ArduinoNanoEsp32.SerialTx, ArduinoNanoEsp32.SerialRx), (ArduinoNanoEsp32.GpioOf("D1"), ArduinoNanoEsp32.GpioOf("D0")));
        Assert.Equal((ArduinoNanoEsp32.LedRed, ArduinoNanoEsp32.LedGreen, ArduinoNanoEsp32.LedBlue),
            (ArduinoNanoEsp32.GpioOf("LED_RED"), ArduinoNanoEsp32.GpioOf("LED_GREEN"), ArduinoNanoEsp32.GpioOf("LED_BLUE")));
    }

    [Fact(DisplayName = "Nano ESP32: the board's two 15-pin headers carry the datasheet's labels with the core's GPIOs")]
    public void Headers()
    {
        Assert.Equal(["D13", "3V3", "B0", "A0", "A1", "A2", "A3", "A4", "A5", "A6", "A7", "VBUS", "B1", "GND", "VIN"],
            ArduinoNanoEsp32.AnalogHeader.Select(pin => pin.Label));
        Assert.Equal(["D12", "D11", "D10", "D9", "D8", "D7", "D6", "D5", "D4", "D3", "D2", "GND", "RST", "D0", "D1"],
            ArduinoNanoEsp32.DigitalHeader.Select(pin => pin.Label));
        foreach (var pin in ArduinoNanoEsp32.AnalogHeader.Concat(ArduinoNanoEsp32.DigitalHeader))
        {
            if (pin.Label is "B0" or "B1" || 0 > pin.Gpio) continue;
            Assert.Equal(ArduinoNanoEsp32.GpioOf(pin.Label), pin.Gpio);
        }
        Assert.Equal(ArduinoNanoEsp32.BootPin0, ArduinoNanoEsp32.AnalogHeader[2].Gpio);
        Assert.Equal(ArduinoNanoEsp32.BootPin1, ArduinoNanoEsp32.AnalogHeader[12].Gpio);
        Assert.Equal("D13 (GPIO48)", ArduinoNanoEsp32.AnalogHeader[0].Text);
        Assert.Equal("VIN", ArduinoNanoEsp32.AnalogHeader[14].Text);
        // The module's flash and PSRAM pins (GPIO26 to GPIO37) and the USB pins (GPIO19, GPIO20) are not on the header.
        var used = ArduinoNanoEsp32.AnalogHeader.Concat(ArduinoNanoEsp32.DigitalHeader).Select(pin => pin.Gpio).ToHashSet();
        for (int gpio = 26; 37 >= gpio; ++gpio) Assert.DoesNotContain(gpio, used);
        Assert.DoesNotContain(19, used);
        Assert.DoesNotContain(20, used);
    }

    [Fact(DisplayName = "Nano ESP32: LED_BUILTIN lights high; the common-anode RGB LED lights low, dims by PWM, and is dark undriven")]
    public void Leds()
    {
        var board = new ArduinoNanoEsp32(Rom());
        var gpio = board.Chip.Bus.Peripherals.Gpio;
        Assert.Equal(16 << 20, board.Chip.Bus.Flash.Length);
        Assert.Equal(8 << 20, board.Chip.Bus.Psram.Length);
        Assert.Equal(0, board.BuiltinLed);
        Assert.Equal((0.0, 0.0, 0.0), board.RgbLed);
        Assert.Equal("D13", board.GetPin(ArduinoNanoEsp32.LedBuiltin).Name);
        Assert.Equal("B1", board.GetPin("LED_GREEN").Name);
        var changed = new List<string>();
        board.GetPin(ArduinoNanoEsp32.LedBuiltin).DriveChanged += pin => changed.Add(pin.Name);
        // GPIO_ENABLE1_W1TS and GPIO_OUT1_W1TS: GPIO48 (bit 16 of the upper bank) drives high.
        gpio.Write(0x30, 1u << (ArduinoNanoEsp32.LedBuiltin - 32));
        gpio.Write(0x14, 1u << (ArduinoNanoEsp32.LedBuiltin - 32));
        Assert.Equal(1, board.BuiltinLed);
        Assert.NotEmpty(changed);
        Assert.All(changed, name => Assert.Equal("D13", name));
        // The RGB pins as outputs, all high (as variant.cpp leaves them): dark.
        gpio.Write(0x24, 1u << ArduinoNanoEsp32.LedGreen);
        gpio.Write(0x08, 1u << ArduinoNanoEsp32.LedGreen);
        gpio.Write(0x30, 1u << (ArduinoNanoEsp32.LedRed - 32) | 1u << (ArduinoNanoEsp32.LedBlue - 32));
        gpio.Write(0x14, 1u << (ArduinoNanoEsp32.LedRed - 32) | 1u << (ArduinoNanoEsp32.LedBlue - 32));
        Assert.Equal((0.0, 0.0, 0.0), board.RgbLed);
        // GPIO_OUT1_W1TC: red low, lit.
        gpio.Write(0x18, 1u << (ArduinoNanoEsp32.LedRed - 32));
        Assert.Equal((1.0, 0.0, 0.0), board.RgbLed);
        // GPIO_OUT_W1TC: green low as well.
        gpio.Write(0x0C, 1u << ArduinoNanoEsp32.LedGreen);
        Assert.Equal((1.0, 1.0, 0.0), board.RgbLed);
        // GPIO_ENABLE1_W1TC: red no longer driven, dark.
        gpio.Write(0x34, 1u << (ArduinoNanoEsp32.LedRed - 32));
        Assert.Equal((0.0, 1.0, 0.0), board.RgbLed);
        // B1 (GPIO0) grounded reads low; freed, it reads high again.
        gpio.Write(0x28, 1u << ArduinoNanoEsp32.BootPin1);
        board.SetB1Grounded(true);
        Assert.False(gpio.Level(ArduinoNanoEsp32.BootPin1));
        board.SetB1Grounded(false);
        Assert.True(gpio.Level(ArduinoNanoEsp32.BootPin1));
    }

    [Fact(DisplayName = "Nano ESP32: the octal PSRAM's mode register 2 gives the density of the PSRAM's size")]
    public void OctalPsramDensity()
    {
        var spi = new SpiMemory(true);
        Assert.Equal(0x89, spi.OctalDensityRegister(4 << 20));
        Assert.Equal(0x8B, spi.OctalDensityRegister(8 << 20));
        Assert.Equal(0x8D, spi.OctalDensityRegister(16 << 20));
        Assert.Equal(0x8F, spi.OctalDensityRegister(32 << 20));
        Assert.Equal(0x8B, spi.OctalDensityRegister(2 << 20));
        foreach (int size in new[] { 8 << 20, 16 << 20 })
        {
            spi.Write(0x34, 1);                                      // MISC: CS0 off, CS1 (the PSRAM) on
            spi.Write(0x18, (1u << 31) | (1u << 30) | (1u << 28));   // USER: command, address, MISO
            spi.Write(0x1C, 31u << 26);                              // 32 address bits
            spi.Write(0x28, 7);                                      // 8 MISO bits
            spi.Write(0x20, (15u << 28) | 0x4040);                   // the octal mode register read
            spi.Write(0x4, 2);                                       // MR2
            Assert.Equal(WriteEffect.SpiExecute, spi.Write(0x0, 1u << 18));
            spi.Execute([], new byte[size]);
            Assert.Equal(8 << 20 == size ? 0x8Bu : 0x8Du, spi.Read(0x58) & 0xFF);
        }
    }

    [Fact(DisplayName = "Nano ESP32: ESP-IDF's hello_world boots from 16 MB of flash and prints on UART0 (D1, TX)")]
    public void HelloWorldBoots()
    {
        var board = new ArduinoNanoEsp32(Rom());
        string folder = Firmware("hello_world.bin");
        board.LoadFlash(Esp32S3.BootloaderOffset, File.ReadAllBytes(Path.Combine(folder, "hello-bootloader.bin")));
        board.LoadFlash(Esp32S3.PartitionTableOffset, File.ReadAllBytes(Path.Combine(folder, "hello-ptable.bin")));
        board.LoadFlash(Esp32S3.ApplicationOffset, File.ReadAllBytes(Path.Combine(folder, "hello_world.bin")));
        for (double t = 0; 3 > t && !board.Chip.Console.ToString().Contains("Restarting in 9"); t += 0.1) board.RunSeconds(0.1);
        string console = board.Chip.Console.ToString();
        Assert.Contains("Hello world!", console);
        Assert.Contains("Detected size(16384k)", console);
    }

    [Fact(DisplayName = "Nano ESP32: ESP-IDF's octal PSRAM driver finds the board's 8 MB of PSRAM and adds it to the heap")]
    public void OctalPsramStarts()
    {
        var board = new ArduinoNanoEsp32(Rom());
        string folder = Firmware("pocket-tank.bin");
        board.LoadFlash(Esp32S3.BootloaderOffset, File.ReadAllBytes(Path.Combine(folder, "pocket-tank-bootloader.bin")));
        board.LoadFlash(Esp32S3.PartitionTableOffset, File.ReadAllBytes(Path.Combine(folder, "pocket-tank-ptable.bin")));
        board.LoadFlash(Esp32S3.ApplicationOffset, File.ReadAllBytes(Path.Combine(folder, "pocket-tank.bin")));
        for (double t = 0; 2 > t && !board.Chip.Console.ToString().Contains("PSRAM total"); t += 0.05) board.RunSeconds(0.05);
        string console = board.Chip.Console.ToString();
        Assert.Contains("octal_psram: density      : 0x03 (64 Mbit)", console);
        Assert.Contains("esp_psram: Found 8MB PSRAM device", console);
        Assert.Contains("esp_psram: Adding pool of 8192K of PSRAM memory to heap allocator", console);
        Assert.Contains("PSRAM total 8192 KB", console);
    }
}
