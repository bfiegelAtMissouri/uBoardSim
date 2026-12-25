// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;
using UBoardSim.Esp32.Boards;
using UBoardSim.Esp32.C6;
using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// The ESP32-C6's GPIO matrix, LEDC, I2C0, SPI2, GDMA, RMT, and ADC controller: by their registers, and under an
/// ESP-IDF program on the ESP32-C6-DevKitC-1, whose RGB LED on GPIO8 shows the RMT's frame. The program test needs
/// Espressif's ROM ELF file and a build of the peripheral program the tests table in docs/reference/tests.md describes, which is not in
/// this repository: set UBOARDSIM_ESP32C6_ROM_ELF to esp32c6_rev0_rom.elf and UBOARDSIM_ESP32C6_PERIPHERALS to a folder
/// that holds bootloader.bin, partition-table.bin, and periph.bin. Without them it is skipped.
/// </summary>
public class Esp32C6PeripheralTests
{
    const string RomVariable = "UBOARDSIM_ESP32C6_ROM_ELF";
    const string ProgramVariable = "UBOARDSIM_ESP32C6_PERIPHERALS";

    const uint Gpio = 0x6009_1000, Ledc = 0x6000_7000, I2cBase = 0x6000_4000, Gdma = 0x6008_0000, Pcr = 0x6009_6000;

    static Esp32C6Peripherals NewPeripherals() => new([0, 0, 0, 0, 0, 1]);

    [Fact(DisplayName = "ESP32-C6: the GPIO matrix takes a 6-bit pin field with constants 0x38 and 0x3C, and an 8-bit output signal with its inversion in bit 8")]
    public void GpioMatrixFields()
    {
        var peripherals = NewPeripherals();
        var gpio = peripherals.Gpio;
        const int SdaIn = (int)Esp32C6Peripherals.I2cSdaSignal;
        gpio.SetInput(30, false);
        peripherals.Write32(Gpio + 0x154 + 4 * SdaIn, 0x80 | 30);
        Assert.Equal((30, false), gpio.Signal(SdaIn));
        peripherals.Write32(Gpio + 0x154 + 4 * SdaIn, 0x80 | 0x40 | 30);
        Assert.Equal((30, true), gpio.Signal(SdaIn));
        peripherals.Write32(Gpio + 0x154 + 4 * SdaIn, 0x80 | 0x38);
        Assert.Equal((-1, true), gpio.Signal(SdaIn));
        peripherals.Write32(Gpio + 0x154 + 4 * SdaIn, 0x80 | 0x3C);
        Assert.Equal((-1, false), gpio.Signal(SdaIn));
        Assert.Equal(0x80u, gpio.OutputSignal(8));
        peripherals.Write32(Gpio + 0x554 + 4 * 8, 0x100 | (uint)Esp32C6Peripherals.RmtSignal0);
        Assert.Equal((uint)Esp32C6Peripherals.RmtSignal0, gpio.OutputSignal(8));
        Assert.True(gpio.OutputInverted(8));
    }

    [Fact(DisplayName = "ESP32-C6: LEDC takes its clock from the PCR, a 5-bit resolution, and fades through the ranges of its gamma RAM")]
    public void LedcClockAndGammaFade()
    {
        var peripherals = NewPeripherals();
        // PCR_LEDC_SCLK_CONF LEDC_SCLK_SEL 1: the 80 MHz PLL clock; LEDC_SCLK_EN (bit 22).
        peripherals.Write32(Pcr + 0x38, 1u << 20 | 1u << 22);
        // Timer 0: 10 bits (DUTY_RES, bits 0 to 4), divider 15.625 (bits 5 to 22), PARA_UP (bit 26).
        peripherals.Write32(Ledc + 0xA0, 10 | 4000u << 5 | 1u << 26);
        // Channel 0, plain duty: one gamma range of DUTY_NUM 1 and SCALE 0.
        WriteGamma(peripherals, 0, 0, increase: false, cycle: 1, scale: 0, steps: 1);
        peripherals.Write32(Ledc + 0x180, 1);
        peripherals.Write32(Ledc + 0x08, 100u << 4);
        peripherals.Write32(Ledc + 0x0C, 1u << 31);
        peripherals.Write32(Ledc + 0x00, 1u << 2 | 1u << 4);
        peripherals.Write32(Gpio + 0x554 + 4 * 1, LedcLayout.Esp32C6.Signal0);
        peripherals.Write32(Gpio + 0x24, 1u << 1);
        peripherals.Tick(Esp32C6Peripherals.ReferenceHz / 2000);
        var (hz, duty) = peripherals.Ledc.Output(peripherals.Gpio, 1)!.Value;
        Assert.Equal(5000, hz, 1);
        Assert.Equal((int)Math.Round(100 * 65535.0 / 1024), duty);
        // A fade of two ranges: up 10 a step for 3 steps, then down 5 a step for 2 steps, from 100 to 120.
        WriteGamma(peripherals, 0, 0, increase: true, cycle: 1, scale: 10, steps: 3);
        WriteGamma(peripherals, 0, 1, increase: false, cycle: 1, scale: 5, steps: 2);
        peripherals.Write32(Ledc + 0x180, 2);
        peripherals.Write32(Ledc + 0xC8, 1u << 4);
        peripherals.Write32(Ledc + 0x0C, 1u << 31);
        peripherals.Write32(Ledc + 0x00, 1u << 2 | 1u << 4);
        peripherals.Tick(Esp32C6Peripherals.ReferenceHz / 500);
        Assert.Equal(120u << 4, peripherals.Read32(Ledc + 0x10));
        Assert.Equal(1u << 4, peripherals.Read32(Ledc + 0xC4) & (1u << 4));
        // GAMMA_RD_ADDR and GAMMA_RD_DATA read an entry back.
        peripherals.Write32(Ledc + 0x108, 1);
        Assert.Equal(5u << 11 | 1u << 1 | 2u << 21, peripherals.Read32(Ledc + 0x10C));
    }

    /// <summary>Writes entry <paramref name="range"/> of a channel's gamma RAM through GAMMA_WR and GAMMA_WR_ADDR.
    /// </summary>
    static void WriteGamma(Esp32C6Peripherals peripherals, int channel, int range, bool increase, uint cycle, uint scale,
        uint steps)
    {
        uint at = Ledc + 0x100 + 0x10 * (uint)channel;
        peripherals.Write32(at, (increase ? 1u : 0) | cycle << 1 | scale << 11 | steps << 21);
        peripherals.Write32(at + 4, (uint)range);
    }

    [Fact(DisplayName = "ESP32-C6: I2C0 at 0x60004000 reads an MPU-6050's WHO_AM_I and raises TRANS_COMPLETE on interrupt source 50")]
    public void I2cReadsDevice()
    {
        var peripherals = NewPeripherals();
        peripherals.I2c.Devices.Add(new Mpu6050());
        // SCL periods of 100 cycles of the 40 MHz crystal (PCR_I2C_SCLK_CONF left at 0).
        peripherals.Write32(I2cBase + 0x00, 100);
        peripherals.Write32(I2cBase + 0x38, 100);
        // Write 0x68 << 1 and register 0x75, restart, read one byte with a NACK, stop.
        peripherals.Write32(I2cBase + 0x1C, 0x68 << 1);
        peripherals.Write32(I2cBase + 0x1C, 0x75);
        peripherals.Write32(I2cBase + 0x1C, 0x68 << 1 | 1);
        peripherals.Write32(I2cBase + 0x58, 6u << 11);
        peripherals.Write32(I2cBase + 0x5C, 1u << 11 | 1u << 8 | 2);
        peripherals.Write32(I2cBase + 0x60, 6u << 11);
        peripherals.Write32(I2cBase + 0x64, 1u << 11 | 1u << 8 | 1);
        peripherals.Write32(I2cBase + 0x68, 3u << 11 | 1u << 10 | 1);
        peripherals.Write32(I2cBase + 0x6C, 2u << 11);
        peripherals.Write32(I2cBase + 0x28, UBoardSim.Esp32.Peripherals.I2c.TransComplete);
        peripherals.Write32(I2cBase + 0x04, 1u << 4 | 1u << 5); // MS_MODE, TRANS_START
        peripherals.Tick(Esp32C6Peripherals.ReferenceHz / 1000);
        Assert.Equal(0x68u, peripherals.Read32(I2cBase + 0x1C));
        Assert.Equal(UBoardSim.Esp32.Peripherals.I2c.TransComplete, peripherals.Read32(I2cBase + 0x2C) & UBoardSim.Esp32.Peripherals.I2c.TransComplete);
        Assert.Equal(1u << (Esp32C6Peripherals.SourceI2c0 - 32),
            peripherals.SourceStatus()[1] & (1u << (Esp32C6Peripherals.SourceI2c0 - 32)));
    }

    [Fact(DisplayName = "ESP32-C6: the GDMA's IN interrupts sit at 0x10 * n and its OUT interrupts at 0x30 + 0x10 * n, on separate sources")]
    public void GdmaRegisters()
    {
        var peripherals = NewPeripherals();
        var gdma = peripherals.Gdma;
        // Channel 2's IN_LINK (0x70 + 2 * 0xC0 + 0x10) with INLINK_START (bit 22): a link into HP SRAM.
        peripherals.Write32(Gdma + 0x70 + 2 * 0xC0 + 0x10, 0x1_2340 | 1u << 22);
        Assert.True(gdma.In[2].Running);
        Assert.Equal(0x4081_2340u, gdma.In[2].Descriptor);
        // IN_INT_ENA_CH2 (0x28) and OUT_INT_ENA_CH2 (0x58).
        peripherals.Write32(Gdma + 0x28, 1u << 1);
        peripherals.Write32(Gdma + 0x58, 1u << 3);
        gdma.In[2].InterruptRaw |= 1u << 1;
        Assert.Equal(1u << 1, peripherals.Read32(Gdma + 0x20));
        Assert.Equal(1u << 1, peripherals.Read32(Gdma + 0x24));
        Assert.Equal(0u, peripherals.Read32(Gdma + 0x50));
        uint[] status = peripherals.SourceStatus();
        Assert.NotEqual(0u, status[2] & (1u << (Esp32C6Peripherals.SourceDmaIn0 + 2 - 64)));
        Assert.Equal(0u, status[2] & (1u << (Esp32C6Peripherals.SourceDmaOut0 + 2 - 64)));
        peripherals.Write32(Gdma + 0x2C, 1u << 1);
        Assert.Equal(0u, peripherals.Read32(Gdma + 0x20));
    }

    [Fact(DisplayName = "ESP32-C6: an ESP-IDF program drives GPIO, LEDC, I2C, SPI2 with and without GDMA, the ADC, and the DevKitC-1's RGB LED through the RMT")]
    public void ProgramDrivesPeripherals()
    {
        string? rom = Environment.GetEnvironmentVariable(RomVariable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{RomVariable} does not name the ROM ELF file.");
        string? folder = Environment.GetEnvironmentVariable(ProgramVariable);
        Assert.SkipUnless(null != folder && File.Exists(Path.Combine(folder, "periph.bin")),
            $"{ProgramVariable} does not name the folder with periph.bin.");
        var board = new Esp32C6DevKitC1(File.ReadAllBytes(rom));
        board.LoadFlash(Esp32C6.BootloaderOffset, File.ReadAllBytes(Path.Combine(folder, "bootloader.bin")));
        board.LoadFlash(Esp32C6.PartitionTableOffset, File.ReadAllBytes(Path.Combine(folder, "partition-table.bin")));
        board.LoadFlash(Esp32C6.ApplicationOffset, File.ReadAllBytes(Path.Combine(folder, "periph.bin")));
        var chip = board.Chip;
        board.AddI2cDevice(new Mpu6050());
        var spiSent = new List<byte[]>();
        board.SpiDevice = (sent, readLength) =>
        {
            spiSent.Add(sent);
            return sent.Select(b => (byte)~b).ToArray();
        };
        board.SetVoltage(0, 1.25);
        RunUntil(chip, "periph: start", 3);
        Assert.Contains("periph: start", chip.Console.ToString());
        Assert.Equal(0, board.RgbLedColor);

        // The program copies GPIO5 (pulled up) to GPIO4 every 10 ms for 2 seconds.
        chip.RunSeconds(0.2);
        Assert.Equal(true, board.OutputLevel(4));
        board.GetPin("GPIO5").Apply(false);
        chip.RunSeconds(0.1);
        Assert.Equal(false, board.OutputLevel(4));
        board.GetPin("GPIO5").Apply(true);
        chip.RunSeconds(0.1);
        Assert.Equal(true, board.OutputLevel(4));
        RunUntil(chip, "periph: done", 6);
        string console = chip.Console.ToString();
        string[] lines = console.Split('\n', StringSplitOptions.TrimEntries);
        Assert.Contains("gpio: 3 levels seen", lines);

        Assert.Contains("ledc: duty 256", lines);
        var (hz, duty) = board.PwmOutput(1)!.Value;
        Assert.Equal(5000, hz, 1);
        Assert.Equal(16384, duty);

        Assert.Contains("i2c: whoami 0x68 (ESP_OK)", lines);
        Assert.Contains("i2c: probe 0x50 ESP_ERR_NOT_FOUND", lines);

        Assert.Equal(2, spiSent.Count);
        Assert.Equal([0x10, 0x11, 0x12, 0x13], spiSent[0]);
        Assert.Equal(Enumerable.Range(0x10, 16).Select(b => (byte)b), spiSent[1]);
        Assert.Contains("spi: ef ee ed ec", lines);
        Assert.Contains("spi-dma: ef ee ed ec eb ea e9 e8 e7 e6 e5 e4 e3 e2 e1 e0", lines);

        // The RMT's frame (green 0x10, red 0x20, blue 0x30) lights the RGB LED on GPIO8.
        Assert.Contains("rmt: ESP_OK", lines);
        Assert.Equal(0x201030, board.RgbLedColor);

        // 1.25 V on GPIO0 (ADC1 channel 0) at 12 dB.
        Assert.Equal(3, lines.Count(line => "adc: raw 1219 (ESP_OK)" == line));
    }

    /// <summary>Runs <paramref name="chip"/> until its console holds <paramref name="text"/>, at most
    /// <paramref name="seconds"/> seconds.</summary>
    static void RunUntil(Esp32C6 chip, string text, double seconds)
    {
        for (double run = 0; seconds > run && !chip.Console.ToString().Contains(text); run += 0.05) chip.RunSeconds(0.05);
    }

    [Fact(DisplayName = "ESP32-C6: LP_IO has the pins LP_AON_GPIO_MUX gives it: its pulls, output, input, and hold, and an edge interrupts and wakes the LP core")]
    public void LowPowerPins()
    {
        const uint Mux = 0x600B_1028, Hold = 0x600B_102C, LpIo = 0x600B_2000, Pad2 = LpIo + 0x50, Pin2 = LpIo + 0x30, PadOfHp = 0x6009_0000 + 0x04 + 4 * 2,
            WakeEnable = 0x600B_0180;
        var chip = new Esp32C6();
        var bus = chip.Bus;
        var gpio = bus.Peripherals.Gpio;
        bus.Write32(PadOfHp, 1u << 9 | 1u << 7);           // the digital pad pulls the pin down
        Assert.False(gpio.Level(2));
        bus.Write32(Pad2, 1u << 9 | 1u << 8);              // FUN_IE and FUN_WPU, of no effect yet
        Assert.False(gpio.Level(2));
        Assert.Equal(0u, bus.Read32(LpIo + 0x24));
        bus.Write32(Mux, 1u << 2);
        Assert.True(gpio.Level(2));
        Assert.Equal(1u << 2, bus.Read32(LpIo + 0x24));
        // Its output, by the registers that set and clear bits.
        bus.Write32(LpIo + 0x10, 1u << 2);
        Assert.False(gpio.Level(2));
        bus.Write32(LpIo + 0x04, 1u << 2);
        Assert.Equal(true, gpio.DrivenLevel(2));
        // Held, the pad keeps the level.
        bus.Write32(Hold, 1u << 2);
        bus.Write32(LpIo + 0x08, 1u << 2);
        Assert.True(gpio.Level(2));
        bus.Write32(Hold, 0);
        Assert.False(gpio.Level(2));
        // A falling edge from outside: LP_IO's interrupt (LPPERI_INTERRUPT_SOURCE bit 0), and the LP core's wakeup.
        bus.Write32(LpIo + 0x14, 1u << 2);
        bus.Write32(WakeEnable, 1u << 2);
        bus.Write32(Pin2, 1u << 10 | 2u << 7);
        Assert.False(bus.Peripherals.LowPower.LpCoreInterrupt);
        gpio.SetInput(2, false);
        Assert.Equal(1u << 2, bus.Read32(LpIo + 0x18));
        Assert.True(bus.Peripherals.LowPower.LpCoreInterrupt);
        Assert.True(bus.Peripherals.LowPower.LpCoreWakeRequested);
        bus.Write32(LpIo + 0x20, 1u << 2);
        Assert.False(bus.Peripherals.LowPower.LpCoreInterrupt);
    }
}
