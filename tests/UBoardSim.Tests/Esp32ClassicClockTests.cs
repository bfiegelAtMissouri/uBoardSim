// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32.Classic;

namespace UBoardSim.Tests;

/// <summary>
/// The classic ESP32's clocks (ESP32 Technical Reference Manual section 7.2) and the slow clock's calibration, the reset values
/// of the blocks around them, and I2S1.
/// </summary>
public class Esp32ClassicClockTests
{
    const uint ClockConfig = 0x3FF4_8070, TimeUpdate = 0x3FF4_800C, Time0 = 0x3FF4_8010, Syscon = 0x3FF6_6000, Timg0 = 0x3FF5_F000;
    const uint Calibration = Timg0 + 0x68, CalibrationResult = Timg0 + 0x6C, Ready = 1u << 15, Start = 1u << 31;

    static Esp32Peripherals New() => new([0x24, 0x0A, 0xC4, 0, 0, 1], 4 << 20);

    static void SelectClocks(Esp32Peripherals peripherals, uint cpuSource, uint slowSource) =>
        peripherals.Write32(ClockConfig, peripherals.Read32(ClockConfig) & ~(3u << 27 | 3u << 30) | cpuSource << 27 | slowSource << 30);

    [Fact(DisplayName = "ESP32: the RTC timer counts the slow clock ANA_CLK_RTC_SEL selects: 150 kHz, a 32.768 kHz crystal, or 31.25 kHz")]
    public void SlowClock()
    {
        foreach (var (source, hertz) in new[] { (0u, 150_000u), (1u, 32_768u), (2u, 31_250u) })
        {
            var peripherals = New();
            SelectClocks(peripherals, 0, source);
            peripherals.Tick(Esp32Peripherals.ReferenceHz / 2);
            peripherals.Write32(TimeUpdate, 1u << 31);
            Assert.Equal(hertz / 2, peripherals.Read32(Time0));
        }
    }

    [Fact(DisplayName = "ESP32: the CPU and the APB clock run from the crystal, the PLL, or the 8 MHz RC clock over the predivider, and REF_TICK from the source's own divider")]
    public void CpuClock()
    {
        var peripherals = New();
        Assert.Equal((40_000_000ul, 40_000_000ul, 1_000_000ul), (peripherals.CpuHz, peripherals.ApbHz, peripherals.ReferenceTickHz));
        SelectClocks(peripherals, 2, 0);
        Assert.Equal((8_000_000ul, 8_000_000ul), (peripherals.CpuHz, peripherals.ApbHz));
        peripherals.Write32(Syscon + 0x0C, 7);
        Assert.Equal(1_000_000ul, peripherals.ReferenceTickHz);
        peripherals.Write32(Syscon, 3);
        Assert.Equal((2_000_000ul, 250_000ul), (peripherals.CpuHz, peripherals.ReferenceTickHz));
        SelectClocks(peripherals, 1, 0);
        Assert.Equal((80_000_000ul, 1_000_000ul), (peripherals.ApbHz, peripherals.ReferenceTickHz));
    }

    [Fact(DisplayName = "ESP32: the slow clock's calibration takes RTC_CALI_MAX of its cycles, sets RTC_CALI_RDY then, and counts the crystal's cycles in them")]
    public void SlowClockCalibration()
    {
        var peripherals = New();
        Assert.Equal(0x1_3000u, peripherals.Read32(Calibration));
        peripherals.Tick(Esp32Peripherals.ReferenceHz / 1000);
        Assert.Equal(0x1_3000u | Ready, peripherals.Read32(Calibration));      // RTC_CALI_START_CYCLING goes round and round
        peripherals.Write32(Calibration, 1024u << 16);
        peripherals.Write32(Calibration, 1024u << 16 | Start);
        ulong time = Esp32Peripherals.ReferenceHz * 1024 / 150_000;
        peripherals.Tick(time - 1000);
        Assert.Equal(0u, peripherals.Read32(Calibration) & Ready);
        peripherals.Tick(1006);
        Assert.Equal(Ready, peripherals.Read32(Calibration) & Ready);
        Assert.Equal((uint)(1024ul * 40_000_000 / 150_000), peripherals.Read32(CalibrationResult) >> 7);
    }

    [Fact(DisplayName = "ESP32: the LACT timer counts REF_TICK with LACT_USE_REFTICK, its reset value, and the APB clock without")]
    public void LactClock()
    {
        const uint Config = Timg0 + 0x70, Low = Timg0 + 0x78, Update = Timg0 + 0x80, Enable = 1u << 31, UseReference = 1u << 9;
        foreach (var (useReference, counts) in new[] { (true, 500u), (false, 20_000u) })
        {
            var peripherals = New();
            Assert.Equal(UseReference, peripherals.Read32(Config) & UseReference);
            peripherals.Write32(Config, Enable | 1u << 30 | 2u << 13 | (useReference ? UseReference : 0));
            peripherals.Tick(Esp32Peripherals.ReferenceHz / 1000);
            peripherals.Write32(Update, 1);
            Assert.Equal(counts, peripherals.Read32(Low));
        }
    }

    [Fact(DisplayName = "ESP32: SYSCON, eFuse, UHCI, and the SDIO slave's registers reset to the headers' values, and return to them at a module reset")]
    public void ResetValues()
    {
        var peripherals = New();
        foreach (var (address, value) in new[]
                 {
                     (Syscon + 0x10, 0x7F_8240u), (Syscon + 0x38, 0x0F0F_0F0Fu), (0x3FF5_A0F8u, 0x4052u), (0x3FF5_A118u, 0x28u),
                     (0x3FF4_B020u, 0xFFFF_FFFFu), (0x3FF5_4000u, 0x37_0100u), (0x3FF5_510Cu, 0x3_C044u), (0x3FF5_8060u, 0x30_0078u),
                     (Timg0 + 0xF8, 0x0160_4290u),
                 })
            Assert.Equal(value, peripherals.Read32(address));
        const uint ResetEnable = 0x3FF0_00C4, Uhci0Reset = 1u << 8;
        peripherals.Write32(0x3FF5_4000, 0);
        peripherals.Write32(ResetEnable, Uhci0Reset);
        peripherals.Write32(ResetEnable, 0);
        Assert.Equal(0x37_0100u, peripherals.Read32(0x3FF5_4000));
    }

    [Fact(DisplayName = "ESP32: I2S1 sends its FIFO's frames as I2S0 does and raises interrupt source 33, and STATE reads the transmitter idle while it is stopped")]
    public void SecondI2s()
    {
        const uint i2s = 0x3FF6_D000;
        var peripherals = New();
        Assert.Equal(7u, peripherals.Read32(i2s + 0xBC));
        var frames = new List<I2sFrame>();
        peripherals.I2s1.FrameSent = frames.Add;
        peripherals.Write32(i2s + 0x08, 0x0003_0300 | 1u << 2);                // TX_FIFO_RESET
        Assert.Equal(5u, peripherals.Read32(i2s + 0xBC));
        peripherals.Write32(i2s + 0x08, 0x0003_0300);
        peripherals.Write32(i2s + 0x20, 0x820);                                // the FIFO without DMA
        peripherals.Write32(i2s, 0x8001_7FFE);
        peripherals.Write32(i2s + 0x14, 1u << 1);                              // TX_PUT_DATA
        Assert.Equal(0u, peripherals.SourceStatus(0)[1] & 2);
        peripherals.Write32(i2s + 0x08, 0x0003_0300 | 1u << 4);
        Assert.Equal(6u, peripherals.Read32(i2s + 0xBC));
        Assert.Equal(2u, peripherals.SourceStatus(0)[1] & 2);
        peripherals.Tick(Esp32Peripherals.ReferenceHz / 1000);
        Assert.NotEmpty(frames);
        Assert.Equal(32, frames[0].Length);
    }
}
