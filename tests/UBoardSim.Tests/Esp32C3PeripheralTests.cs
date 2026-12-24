// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;
using UBoardSim.Esp32.Boards;
using UBoardSim.Esp32.C3;
using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// The ESP32-C3's GPIO matrix, LEDC, I2C0, SPI2, GDMA, RMT, and ADC controller: by their registers, and under an
/// ESP-IDF program on the XIAO ESP32C3. The program test needs Espressif's ROM ELF file and a build of the peripheral
/// program the tests table in docs/reference/development.md describes, which is not in this repository: set UBOARDSIM_ESP32C3_ROM_ELF to
/// esp32c3_rev3_rom.elf and UBOARDSIM_ESP32C3_PERIPHERALS to a folder that holds bootloader.bin, partition-table.bin,
/// and periph.bin. Without them it is skipped.
/// </summary>
public class Esp32C3PeripheralTests
{
    const string RomVariable = "UBOARDSIM_ESP32C3_ROM_ELF";
    const string ProgramVariable = "UBOARDSIM_ESP32C3_PERIPHERALS";
    const string AuditVariable = "UBOARDSIM_ESP32C3_AUDIT";

    /// <summary>IN_SUC_EOF and OUT_TOTAL_EOF in the halves' own interrupt bits (the ESP32-S3's layout).</summary>
    const uint InSuccessEof = 1u << 1, OutTotalEof = 1u << 3;

    const uint Gpio = 0x6000_4000, Ledc = 0x6001_9000, Rmt = 0x6001_6000, Gdma = 0x6003_F000, Adc = 0x6004_0000;

    /// <summary>SYSTEM_PERIP_CLK_EN0_REG, SYSTEM_PERIP_CLK_EN1_REG, and SYSTEM_PERIP_RST_EN1_REG.</summary>
    const uint ClockEnable0 = 0x600C_0010, ClockEnable1 = 0x600C_0014, Reset1 = 0x600C_001C;

    /// <summary>GPIO_FUNCn_IN_SEL_CFG and GPIO_FUNCn_OUT_SEL_CFG.</summary>
    static uint InSelect(int signal) => Gpio + 0x154 + 4 * (uint)signal;

    static uint OutSelect(int pin) => Gpio + 0x554 + 4 * (uint)pin;

    [Fact(DisplayName = "ESP32-C3: the GPIO matrix takes a 5-bit pin field, inversion in bit 5, SIG_IN_SEL in bit 6, and constants 0x1E (high) and 0x1F (low)")]
    public void GpioMatrixFields()
    {
        var peripherals = new Esp32C3Peripherals([0, 0, 0, 0, 0, 1]);
        var gpio = peripherals.Gpio;
        const int SdaIn = (int)Esp32C3Peripherals.I2cSdaSignal;
        // Without SIG_IN_SEL the signal does not come through the matrix.
        peripherals.Write32(InSelect(SdaIn), 7);
        Assert.Null(gpio.Signal(SdaIn));
        gpio.SetInput(7, false);
        peripherals.Write32(InSelect(SdaIn), 0x40 | 7);
        Assert.Equal((7, false), gpio.Signal(SdaIn));
        peripherals.Write32(InSelect(SdaIn), 0x40 | 0x20 | 7);
        Assert.Equal((7, true), gpio.Signal(SdaIn));
        // GPIO21, the C3's highest pin.
        gpio.SetInput(21, true);
        peripherals.Write32(InSelect(SdaIn), 0x40 | 21);
        Assert.Equal((21, true), gpio.Signal(SdaIn));
        peripherals.Write32(InSelect(SdaIn), 0x40 | 0x1E);
        Assert.Equal((-1, true), gpio.Signal(SdaIn));
        peripherals.Write32(InSelect(SdaIn), 0x40 | 0x1F);
        Assert.Equal((-1, false), gpio.Signal(SdaIn));
        // Output: SIG_GPIO_OUT_IDX (128) is the pin's GPIO_OUT bit; the signal is 8 bits with its inversion in bit 8.
        Assert.Equal(0x80u, gpio.OutputSignal(4));
        peripherals.Write32(OutSelect(4), 0x100 | 45);
        Assert.Equal(45u, gpio.OutputSignal(4));
        Assert.True(gpio.OutputInverted(4));
        // GPIO_OUT and GPIO_ENABLE drive the pin; GPIO_IN reads it back.
        peripherals.Write32(OutSelect(4), 0x80);
        peripherals.Write32(Gpio + 0x24, 1u << 4);
        peripherals.Write32(Gpio + 0x08, 1u << 4);
        Assert.Equal(1u << 4, peripherals.Read32(Gpio + 0x3C) & (1u << 4));
        peripherals.Write32(Gpio + 0x0C, 1u << 4);
        Assert.Equal(0u, peripherals.Read32(Gpio + 0x3C) & (1u << 4));
    }

    [Fact(DisplayName = "ESP32-C3: the pads start as a XIAO ESP32C3's did, GPIO9, 12 to 17, 20, and 21 pulled up; a free pin floats low; IO_MUX's pulls reach the pin")]
    public void PadsAtStart()
    {
        var peripherals = new Esp32C3Peripherals([0, 0, 0, 0, 0, 1]);
        var gpio = peripherals.Gpio;
        uint pulledUp = 0;
        for (int pin = 0; 22 > pin; ++pin)
        {
            if (gpio.Level(pin)) pulledUp |= 1u << pin;
        }
        Assert.Equal(1u << 9 | 0x3Fu << 12 | 3u << 20, pulledUp);
        Assert.Equal(0x0A02u, peripherals.Read32(0x6000_9004 + 4 * 4));
        Assert.Equal(20, peripherals.DriveMilliamps(4));
        Assert.Equal(40, peripherals.DriveMilliamps(18));
        // pinMode(4, INPUT_PULLUP), INPUT_PULLDOWN, and INPUT as the Arduino core writes IO_MUX_GPIO4.
        peripherals.Write32(0x6000_9004 + 4 * 4, 0x1B02);
        Assert.True(gpio.Level(4));
        peripherals.Write32(0x6000_9004 + 4 * 4, 0x1A82);
        Assert.False(gpio.Level(4));
        peripherals.Write32(0x6000_9004 + 4 * 4, 0x1A02);
        Assert.False(gpio.Level(4));
        Assert.Null(gpio.DrivenLevel(4));
    }

    [Fact(DisplayName = "ESP32-C3: LEDC channel 5, the last of six, makes a 5 kHz, 25 percent wave on the pin the matrix routes it to")]
    public void LedcWave()
    {
        var peripherals = new Esp32C3Peripherals([0, 0, 0, 0, 0, 1]);
        // SYSTEM_SYSCLK_CONF SOC_CLK_SEL 1: the PLL, with the 80 MHz APB clock the program runs on.
        peripherals.Write32(0x600C_0058, 1u << 10);
        Assert.Equal(80_000_000ul, peripherals.ApbHz);
        peripherals.Write32(ClockEnable0, 1u << 11);
        // LEDC_CONF: the APB clock. Timer 0: 10 bits, divider 15.625 (4000 / 256), PARA_UP (bit 25).
        peripherals.Write32(Ledc + 0xD0, 1);
        peripherals.Write32(Ledc + 0xA0, 10 | 4000u << 4 | 1u << 25);
        // Channel 5 (the last): duty 256 of 1024, DUTY_START, then SIG_OUT_EN with PARA_UP.
        const uint Channel5 = Ledc + 5 * 0x14;
        peripherals.Write32(Channel5 + 0x08, 256u << 4);
        peripherals.Write32(Channel5 + 0x0C, 1u << 31);
        peripherals.Write32(Channel5 + 0x00, 1u << 2 | 1u << 4);
        peripherals.Write32(OutSelect(3), LedcLayout.Esp32C3.Signal0 + 5);
        peripherals.Write32(Gpio + 0x24, 1u << 3);
        // The duty loads at the timer's first overflow (200 microseconds).
        peripherals.Tick(Esp32C3Peripherals.ReferenceHz / 2000);
        var (hz, duty) = peripherals.Ledc.Output(peripherals.Gpio, 3)!.Value;
        Assert.Equal(5000, hz, 1);
        Assert.Equal(16384, duty);
        Assert.Equal(256u << 4, peripherals.Read32(Channel5 + 0x10));
        // Channel 6 does not exist on the C3.
        peripherals.Write32(OutSelect(3), LedcLayout.Esp32C3.Signal0 + 6);
        Assert.Null(peripherals.Ledc.Output(peripherals.Gpio, 3));
    }

    [Fact(DisplayName = "ESP32-C3: the GDMA's one interrupt per channel combines the IN and OUT halves' bits, and its channel registers start at 0x70")]
    public void GdmaRegisters()
    {
        var peripherals = new Esp32C3Peripherals([0, 0, 0, 0, 0, 1]);
        var gdma = peripherals.Gdma;
        peripherals.Write32(ClockEnable1, 1u << 6);
        peripherals.Write32(Reset1, 0);
        // Channel 1: OUT_LINK (0x70 + 0xC0 + 0x70) with OUTLINK_START (bit 21) starts the OUT half at the address.
        peripherals.Write32(Gdma + 0x70 + 0xC0 + 0x70, 0x8_1230 | 1u << 21);
        Assert.True(gdma.Out[1].Running);
        Assert.Equal(0x3FC8_1230u, gdma.Out[1].Descriptor);
        // PERI_SEL of channel 1's IN half (0x70 + 0xC0 + 0x30) and OUT half (+ 0x90).
        peripherals.Write32(Gdma + 0x70 + 0xC0 + 0x30, 0);
        peripherals.Write32(Gdma + 0x70 + 0xC0 + 0x90, 0);
        Assert.Equal(0u, peripherals.Read32(Gdma + 0x70 + 0xC0 + 0x90));
        // INT_ENA_CH1 (0x18): IN_SUC_EOF (bit 1) and OUT_TOTAL_EOF (bit 8).
        peripherals.Write32(Gdma + 0x18, 1u << 1 | 1u << 8);
        Assert.Equal(InSuccessEof, gdma.In[1].InterruptEnable);
        Assert.Equal(OutTotalEof, gdma.Out[1].InterruptEnable);
        gdma.Out[1].InterruptRaw |= OutTotalEof;
        Assert.Equal(1u << 8, peripherals.Read32(Gdma + 0x10));
        Assert.Equal(1u << 8, peripherals.Read32(Gdma + 0x14));
        Assert.Equal(1u << (Esp32C3Peripherals.SourceDma0 + 1 - 32), peripherals.SourceStatus()[1] & (1u << (Esp32C3Peripherals.SourceDma0 + 1 - 32)));
        peripherals.Write32(Gdma + 0x1C, 1u << 8);
        Assert.Equal(0u, peripherals.Read32(Gdma + 0x10));
    }

    [Fact(DisplayName = "ESP32-C3: RMT transmit channel 1 plays its RAM block and raises TX_END (bit 1); receive channel 3's MEM_SIZE sits in bits 23 to 25")]
    public void RmtTransmit()
    {
        var peripherals = new Esp32C3Peripherals([0, 0, 0, 0, 0, 1]);
        var frames = new List<(int Channel, bool[] Bits)>();
        peripherals.Write32(ClockEnable0, 1u << 9);
        peripherals.Rmt.Model.FrameSent = (channel, bits) => frames.Add((channel, bits));
        // Channel 1's block starts at 0x400 + 48 words: a 1 (high 9, low 3), a 0 (high 3, low 9), and the end marker.
        const uint Block1 = Rmt + 0x400 + 48 * 4;
        peripherals.Write32(Block1, 0x8000 | 9 | 3u << 16);
        peripherals.Write32(Block1 + 4, 0x8000 | 3 | 9u << 16);
        peripherals.Write32(Block1 + 8, 0);
        peripherals.Write32(Rmt + 0x40, 1u << 1);
        // CH1CONF0: TX_START, MEM_RD_RST, DIV_CNT 8, MEM_SIZE 1.
        peripherals.Write32(Rmt + 0x14, 1 | 1u << 1 | 8u << 8 | 1u << 16);
        peripherals.Tick(Esp32C3Peripherals.ReferenceHz / 10_000);
        Assert.Equal(1, frames.Single().Channel);
        Assert.Equal([true, false], frames.Single().Bits);
        Assert.Equal(1u << 1, peripherals.Read32(Rmt + 0x38));
        Assert.Equal(1u << 1, peripherals.Read32(Rmt + 0x3C));
        Assert.Equal(1u << (Esp32C3Peripherals.SourceRmt), peripherals.SourceStatus()[0] & (1u << Esp32C3Peripherals.SourceRmt));
        peripherals.Write32(Rmt + 0x44, 1u << 1);
        Assert.Equal(0u, peripherals.Read32(Rmt + 0x38));
        // CH3CONF0 (0x20): MEM_SIZE 2 in bits 23 to 25 reads back where it was written.
        peripherals.Write32(Rmt + 0x20, 2u << 23 | 0x100u << 8 | 1);
        Assert.Equal(2u << 23 | 0x100u << 8 | 1, peripherals.Read32(Rmt + 0x20));
    }

    [Fact(DisplayName = "ESP32-C3: a one-time ADC sample converts a pin's voltage and raises ADC1_DONE or ADC2_DONE")]
    public void AdcOneTimeSample()
    {
        var peripherals = new Esp32C3Peripherals([0, 0, 0, 0, 0, 1]);
        var volts = new Dictionary<int, double> { [2] = 1.25, [5] = 0.65 };
        peripherals.Adc.PinVolts = pin => volts.GetValueOrDefault(pin);
        // ONETIME_SAMPLE: ADC1 enabled (bit 31), 12 dB (bits 23 and 24), channel 2 (bits 25 to 28), then START.
        uint sample = 1u << 31 | 3u << 23 | 2u << 25;
        peripherals.Write32(Adc + 0x20, sample);
        peripherals.Write32(Adc + 0x20, sample | 1u << 29);
        Assert.Equal(0u, peripherals.Read32(Adc + 0x44));
        peripherals.Tick(Esp32C3Peripherals.ReferenceHz / 10_000);
        Assert.Equal(2048u | 2u << 13, peripherals.Read32(Adc + 0x2C));
        Assert.Equal(1u << 31, peripherals.Read32(Adc + 0x44));
        peripherals.Write32(Adc + 0x4C, 1u << 31);
        Assert.Equal(0u, peripherals.Read32(Adc + 0x44));
        // ADC2 channel 0 is GPIO5: 0.65 V of 1.3 V at 6 dB.
        sample = 1u << 30 | 2u << 23 | 8u << 25;
        peripherals.Write32(Adc + 0x20, sample);
        peripherals.Write32(Adc + 0x20, sample | 1u << 29);
        Assert.Equal(0u, peripherals.Read32(Adc + 0x44));
        peripherals.Tick(Esp32C3Peripherals.ReferenceHz / 10_000);
        Assert.Equal(2048u, peripherals.Read32(Adc + 0x30) & 0xFFF);
        Assert.Equal(1u << 30, peripherals.Read32(Adc + 0x44));
        Assert.Equal(2, peripherals.Adc.Conversions);
    }

    [Fact(DisplayName = "ESP32-C3: an ESP-IDF program drives GPIO, LEDC, I2C, SPI2 with and without GDMA, RMT, and the ADC on the XIAO's pins")]
    public void ProgramDrivesPeripherals()
    {
        string? rom = Environment.GetEnvironmentVariable(RomVariable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{RomVariable} does not name the ROM ELF file.");
        string? folder = Environment.GetEnvironmentVariable(ProgramVariable);
        Assert.SkipUnless(null != folder && File.Exists(Path.Combine(folder, "periph.bin")),
            $"{ProgramVariable} does not name the folder with periph.bin.");
        var board = new XiaoEsp32C3(File.ReadAllBytes(rom));
        board.LoadFlash(Esp32C3.BootloaderOffset, File.ReadAllBytes(Path.Combine(folder, "bootloader.bin")));
        board.LoadFlash(Esp32C3.PartitionTableOffset, File.ReadAllBytes(Path.Combine(folder, "partition-table.bin")));
        board.LoadFlash(Esp32C3.ApplicationOffset, File.ReadAllBytes(Path.Combine(folder, "periph.bin")));
        var chip = board.Chip;
        board.AddI2cDevice(new Mpu6050());
        var spiSent = new List<byte[]>();
        board.SpiDevice = (sent, readLength) =>
        {
            spiSent.Add(sent);
            return sent.Select(b => (byte)~b).ToArray();
        };
        var frames = new List<bool[]>();
        board.RmtFrameSent += (channel, bits) => frames.Add(bits);
        board.SetVoltage(2, 1.25);
        RunUntil(chip, "periph: start", 3);
        Assert.Contains("periph: start", chip.Console.ToString());

        // The program copies D3 (GPIO5, pulled up) to D2 (GPIO4) every 10 ms for 2 seconds.
        chip.RunSeconds(0.2);
        Assert.Equal(true, board.OutputLevel(2));
        board.GetPin(3).Apply(false);
        chip.RunSeconds(0.1);
        Assert.Equal(false, board.OutputLevel(2));
        board.GetPin(3).Apply(true);
        chip.RunSeconds(0.1);
        Assert.Equal(true, board.OutputLevel(2));
        RunUntil(chip, "periph: done", 6);
        string console = chip.Console.ToString();
        Assert.Contains("gpio: 3 levels seen", console);

        // LEDC: 5 kHz at 256 of 1024 on D1 (GPIO3).
        Assert.Contains("ledc: duty 256", console);
        var (hz, duty) = board.PwmOutput(3)!.Value;
        Assert.Equal(5000, hz, 1);
        Assert.Equal(16384, duty);

        // I2C: the MPU-6050 answers WHO_AM_I; nothing acknowledges 0x50.
        Assert.Contains("i2c: whoami 0x68 (ESP_OK)", console);
        Assert.Contains("i2c: probe 0x50 ESP_ERR_NOT_FOUND", console);

        // SPI2: the device returns the complement of each byte, by the CPU and by GDMA.
        Assert.Equal(2, spiSent.Count);
        Assert.Equal([0x10, 0x11, 0x12, 0x13], spiSent[0]);
        Assert.Equal(Enumerable.Range(0x10, 16).Select(b => (byte)b), spiSent[1]);
        string[] lines = console.Split('\n', StringSplitOptions.TrimEntries);
        Assert.Contains("spi: ef ee ed ec", lines);
        Assert.Contains("spi-dma: ef ee ed ec eb ea e9 e8 e7 e6 e5 e4 e3 e2 e1 e0", lines);

        // RMT: one frame of 24 bits, 0x10 0x20 0x30, most significant bit first.
        Assert.Contains("rmt: ESP_OK", console);
        var bits = Assert.Single(frames);
        Assert.Equal(24, bits.Length);
        int value = bits.Aggregate(0, (word, bit) => word << 1 | (bit ? 1 : 0));
        Assert.Equal(0x102030, value);

        // ADC: 1.25 V on A0 (GPIO2, ADC1 channel 2) at 12 dB.
        Assert.Equal(3, console.Split("adc: raw 2048 (ESP_OK)").Length - 1);
    }

    [Fact(DisplayName = "C3 audit matches the XIAO ESP32C3")]
    public void Audit()
    {
        string? rom = Environment.GetEnvironmentVariable(RomVariable);
        string? folder = Environment.GetEnvironmentVariable(AuditVariable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{RomVariable} does not name the ROM ELF.");
        Assert.SkipUnless(null != folder && File.Exists(Path.Combine(folder, "c3_audit.bin")),
            $"{AuditVariable} does not name a folder with bootloader.bin, partition-table.bin and c3_audit.bin.");
        var board = new XiaoEsp32C3(File.ReadAllBytes(rom));
        board.LoadFlash(Esp32C3.BootloaderOffset, File.ReadAllBytes(Path.Combine(folder, "bootloader.bin")));
        board.LoadFlash(Esp32C3.PartitionTableOffset, File.ReadAllBytes(Path.Combine(folder, "partition-table.bin")));
        board.LoadFlash(Esp32C3.ApplicationOffset, File.ReadAllBytes(Path.Combine(folder, "c3_audit.bin")));
        RunUntil(board.Chip, "done", 15);
        string console = board.Chip.Console.ToString();
        // tools/measurements/c3_audit/measured_c3.txt has the XIAO's printout.
        Assert.Contains("mpcer 0x00000001/0x00000001 mpcmr 0x00000001/0x00000001", console);
        Assert.Contains("nop 100; add 100; mul 100; div+li 3300;", console);
        Assert.Contains("beq taken 300; bne not taken 100; jal 200;", console);
        Assert.Contains("RTC_CNTL_STORE0 0x11223344, byte 0xAA at +1: 0x11223344; halfword 0xBBCC at +2: 0x11223344; byte at +2 0x22, halfword at +2 0x1122", console);
        Assert.Contains("GPIO_STRAP 0x00000008", console);
        var ledc = System.Text.RegularExpressions.Regex.Match(console, @"100 rises, (?:98999|9900[01]) us from first to last, (\d+) us high");
        Assert.True(ledc.Success, console);
        Assert.InRange(int.Parse(ledc.Groups[1].Value), 24700, 24800);
        var sleep = System.Text.RegularExpressions.Regex.Match(console, @"light sleep 100000 us: result 0, (\d+) us of esp_timer, wakeup cause 4");
        Assert.True(sleep.Success, console);
        // The board measured 100086 us; GAPS.md E2 records the difference.
        Assert.InRange(int.Parse(sleep.Groups[1].Value), 99500, 100200);
        Assert.Contains("eFuse MAC words at 0x6001A044: 0x00000000 0x00000000", console);
    }

    /// <summary>Runs <paramref name="chip"/> until its console holds <paramref name="text"/>, at most
    /// <paramref name="seconds"/> seconds.</summary>
    static void RunUntil(Esp32C3 chip, string text, double seconds)
    {
        for (double run = 0; seconds > run && !chip.Console.ToString().Contains(text); run += 0.05) chip.RunSeconds(0.05);
    }
}
