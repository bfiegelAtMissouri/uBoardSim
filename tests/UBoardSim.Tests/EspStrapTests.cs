// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Esp32;
using UBoardSim.Esp32.Boards;
using UBoardSim.Esp32.C3;
using UBoardSim.Esp32.C6;
using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Tests;

/// <summary>The strapping pins at a reset: the mask ROMs start from the flash, or wait for a download. The tests that run a ROM
/// are skipped unless UBOARDSIM_ESP32S3_ROM_ELF, UBOARDSIM_ESP32C3_ROM_ELF, and UBOARDSIM_ESP32C6_ROM_ELF name them.</summary>
public class EspStrapTests
{
    private static byte[] Rom(string variable)
    {
        string? path = Environment.GetEnvironmentVariable(variable);
        Assert.SkipUnless(null != path && File.Exists(path), $"{variable} does not name the mask ROM.");
        return File.ReadAllBytes(path!);
    }

    [Theory(DisplayName = "ESP32-S3: the ROM waits for a download when GPIO0 and GPIO46 are low at a reset, and starts from the flash with GPIO0 high")]
    [InlineData(false, false, "boot:0x0 (DOWNLOAD(USB/UART0))")]
    [InlineData(true, false, "boot:0x8 (SPI_FAST_FLASH_BOOT)")]
    [InlineData(true, true, "boot:0xc (SPI_FAST_FLASH_BOOT)")]
    public void S3(bool gpio0, bool gpio46, string mode)
    {
        var chip = new Esp32S3();
        chip.LoadRom(Rom("UBOARDSIM_ESP32S3_ROM_ELF"));
        chip.Bus.Peripherals.Gpio.SetInput(0, gpio0);
        chip.Bus.Peripherals.Gpio.SetInput(46, gpio46);
        chip.Reset();
        while (24_000_000 > chip.Cycles) chip.RunRound();
        Assert.Contains(mode, chip.Console.ToString());
        Assert.Equal(!gpio0, chip.Console.ToString().Contains("waiting for download", StringComparison.Ordinal));
    }

    [Theory(DisplayName = "ESP32-C3 and ESP32-C6: the ROM waits for a download when GPIO9 is low at a reset, and starts from the flash with it high")]
    [InlineData(false, true, "0x4 (DOWNLOAD", "0x64 (DOWNLOAD")]
    [InlineData(true, false, "0x8 (SPI_FAST_FLASH_BOOT)", "0x68 (SPI_FAST_FLASH_BOOT)")]
    [InlineData(true, true, "0xc (SPI_FAST_FLASH_BOOT)", "0x6c (SPI_FAST_FLASH_BOOT)")]
    public void RiscV(bool gpio9, bool gpio8, string c3Mode, string c6Mode)
    {
        var c3 = new Esp32C3();
        c3.LoadRom(Rom("UBOARDSIM_ESP32C3_ROM_ELF"));
        c3.Bus.Peripherals.Gpio.SetInput(9, gpio9);
        c3.Bus.Peripherals.Gpio.SetInput(8, gpio8);
        c3.Reset();
        while (24_000_000 > c3.Cycles) c3.RunRound();
        Assert.Contains("boot:" + c3Mode, c3.UsbConsole.ToString());
        var c6 = new Esp32C6();
        c6.LoadRom(Rom("UBOARDSIM_ESP32C6_ROM_ELF"));
        c6.Bus.Peripherals.Gpio.SetInput(9, gpio9);
        c6.Bus.Peripherals.Gpio.SetInput(8, gpio8);
        c6.Reset();
        while (24_000_000 > c6.Cycles) c6.RunRound();
        Assert.Contains("boot:" + c6Mode, c6.UsbConsole.ToString());
    }

    [Fact(DisplayName = "ESP32-S3: a software reset keeps the strapping register, and a power-on reset samples the pins again")]
    public void SoftwareReset()
    {
        const uint Strapping = 0x6000_4038;
        var chip = new Esp32S3();
        Assert.Equal(8u, chip.Bus.Read32(Strapping));
        chip.Bus.Peripherals.Gpio.SetInput(0, false);
        chip.Reset(RtcControl.ResetSoftwareSystem);
        Assert.Equal(8u, chip.Bus.Read32(Strapping));
        chip.Reset();
        Assert.Equal(0u, chip.Bus.Read32(Strapping));
    }

    [Theory(DisplayName = "XIAO ESP32C3 in a design: D9 wired to ground keeps the program from starting")]
    [InlineData(false, "SPI_FAST_FLASH_BOOT")]
    [InlineData(true, "usb download")]
    public void XiaoInDesign(bool grounded, string expected)
    {
        byte[] rom = Rom("UBOARDSIM_ESP32C3_ROM_ELF");
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "board", Type = EspParts.XiaoEsp32C3, X = 0, Y = 0 });
        project.Wires.Add(new Wire { From = grounded ? "board.D9" : "board.D10", To = "board.GND" });
        var simulation = new CircuitSimulation(project, PartLibrary.Builtin(), espFirmware: _ => rom);
        simulation.PowerOn();
        simulation.RunMilliseconds(100);
        Assert.Contains(expected, simulation.EspBoards["board"].Chip.UsbConsole.ToString());
    }

    [Fact(DisplayName = "Arduino Nano ESP32: B1 grounded at a reset starts the bootloader, though B0 has a resistor to 3.3 V")]
    public void NanoBootloader()
    {
        var board = new ArduinoNanoEsp32(Rom("UBOARDSIM_ESP32S3_ROM_ELF"));
        board.SetB1Grounded(true);
        board.PressReset();
        while (24_000_000 > board.Chip.Cycles) board.Chip.RunRound();
        Assert.Contains("waiting for download", board.Chip.Console.ToString());
    }
}
