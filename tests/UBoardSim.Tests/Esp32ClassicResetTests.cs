// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32.Classic;
using Esp32Chip = UBoardSim.Esp32.Classic.Esp32;

namespace UBoardSim.Tests;

/// <summary>
/// The classic ESP32's resets (ESP32 Technical Reference Manual chapter 7 and section 11.3.4): which registers each kind
/// of reset clears, which core it restarts, and the cause each core reads. The cores run a branch to itself, so no mask ROM
/// is needed.
/// </summary>
public class Esp32ClassicResetTests
{
    const uint Dport = 0x3FF0_0000, Rtc = 0x3FF4_8000, Ledc = 0x3FF5_9000, Gpio = 0x3FF4_4000, WatchdogGroup0 = 0x3FF5_F000;
    const uint ResetVector = 0x4000_0400, Program = Esp32Bus.IramLow;
    const uint HighPoint = Ledc + 0x04;
    static readonly byte[] BranchToItself = [0x06, 0xFF, 0xFF];

    /// <summary>A chip whose two cores run at <see cref="Program"/>, away from the reset vector, with its flash boot
    /// watchdogs off.</summary>
    static Esp32Chip Running()
    {
        var chip = new Esp32Chip();
        chip.Bus.Load(ResetVector, BranchToItself);
        chip.Bus.Load(Program, BranchToItself);
        chip.Bus.Write32(Rtc + 0x8C, 0);
        chip.Bus.Write32(WatchdogGroup0 + 0x48, 0);
        chip.Bus.Write32(Dport + 0x30, 1);                  // APPCPU_CTRL_B: APPCPU_CLKGATE_EN
        chip.Bus.Write32(Dport + 0x2C, 1);                  // APPCPU_CTRL_A: APPCPU_RESETTING
        chip.RunRound();
        chip.Bus.Write32(Dport + 0x2C, 0);
        foreach (var core in chip.Cores) core.Pc = Program;
        chip.RunRound();
        return chip;
    }

    static uint Cause(Esp32Chip chip, int core) => (chip.Bus.Read32(Rtc + 0x34) >> (6 * core)) & 0x3F;

    [Fact(DisplayName = "ESP32: SW_PROCPU_RST and SW_APPCPU_RST restart one core with cause 12, and the peripherals and the other core go on; DPORT's APPCPU_RESETTING gives cause 14")]
    public void CoreReset()
    {
        var chip = Running();
        Assert.Equal(1u, Cause(chip, 0));
        Assert.Equal(14u, Cause(chip, 1));
        chip.Bus.Write32(HighPoint, 77);
        int reboots = 0;
        chip.Rebooted += () => ++reboots;

        chip.Bus.Write32(Rtc, chip.Bus.Read32(Rtc) | 1u << 4);
        chip.RunRound();
        Assert.Equal((Program, ResetVector), (chip.Cores[0].Pc, chip.Cores[1].Pc));
        Assert.Equal((1u, 12u), (Cause(chip, 0), Cause(chip, 1)));
        Assert.Equal(0, reboots);

        chip.Cores[1].Pc = Program;
        chip.Bus.Write32(Rtc, chip.Bus.Read32(Rtc) | 1u << 5);
        chip.RunRound();
        Assert.Equal((ResetVector, Program), (chip.Cores[0].Pc, chip.Cores[1].Pc));
        Assert.Equal(12u, Cause(chip, 0));
        Assert.Equal(1, reboots);
        Assert.Equal(77u, chip.Bus.Read32(HighPoint));

        // SW_SYS_RST, a core reset, resets both cores and the peripherals.
        chip.Bus.Write32(Rtc, chip.Bus.Read32(Rtc) | 1u << 31);
        chip.RunRound();
        Assert.Equal((3u, 3u), (Cause(chip, 0), Cause(chip, 1)));
        Assert.Equal(0u, chip.Bus.Read32(HighPoint));
    }

    [Fact(DisplayName = "ESP32: a watchdog's CPU reset stage restarts its own core and leaves the peripherals: timer group 0's the PRO CPU and group 1's the APP CPU with cause 11, the RTC's those its PROCPU_RESET_EN and APPCPU_RESET_EN name with cause 13")]
    public void WatchdogCoreReset()
    {
        for (uint group = 0; 2 > group; ++group)
        {
            var chip = Running();
            chip.Bus.Write32(HighPoint, 77);
            uint watchdog = WatchdogGroup0 + 0x1000 * group;
            chip.Bus.Write32(watchdog + 0x4C, 1u << 16);
            chip.Bus.Write32(watchdog + 0x50, 1000);
            chip.Bus.Write32(watchdog + 0x48, 1u << 31 | 2u << 29);
            chip.RunSeconds(100e-6);
            int core = (int)group;
            Assert.Equal(11u, Cause(chip, core));
            Assert.Equal(ResetVector, chip.Cores[core].Pc);
            Assert.Equal(Program, chip.Cores[1 - core].Pc);
            Assert.Equal(77u, chip.Bus.Read32(HighPoint));
        }

        var both = Running();
        both.Bus.Write32(HighPoint, 77);
        both.Bus.Write32(Rtc + 0x90, 3);
        both.Bus.Write32(Rtc + 0x8C, 1u << 31 | 2u << 28 | 1u << 8);          // APPCPU_RESET_EN alone
        both.RunSeconds(100e-6);
        Assert.Equal((1u, 13u), (Cause(both, 0), Cause(both, 1)));
        Assert.Equal((Program, ResetVector), (both.Cores[0].Pc, both.Cores[1].Pc));
        both.Bus.Write32(Rtc + 0x8C, 1u << 31 | 2u << 28 | 1u << 9);          // PROCPU_RESET_EN alone
        both.RunSeconds(100e-6);
        Assert.Equal((13u, 13u), (Cause(both, 0), Cause(both, 1)));
        Assert.Equal(ResetVector, both.Cores[0].Pc);
        Assert.Equal(77u, both.Bus.Read32(HighPoint));
    }

    [Fact(DisplayName = "ESP32: RTC_CNTL's software stall values, as esp_cpu_stall writes them, stop one core and leave the other running")]
    public void SoftwareStall()
    {
        var chip = Running();
        uint options = chip.Bus.Read32(Rtc), stall = chip.Bus.Read32(Rtc + 0xAC);
        foreach (var (core, firstShift, secondShift) in new[] { (0, 2, 26), (1, 0, 20) })
        {
            chip.Bus.Write32(Rtc, options | 2u << firstShift);
            chip.Bus.Write32(Rtc + 0xAC, stall | 0x21u << secondShift);
            long stopped = chip.Cores[core].Cycles, running = chip.Cores[1 - core].Cycles;
            chip.RunRound();
            Assert.Equal(stopped, chip.Cores[core].Cycles);
            Assert.NotEqual(running, chip.Cores[1 - core].Cycles);
            chip.Bus.Write32(Rtc, options);
            chip.Bus.Write32(Rtc + 0xAC, stall);
            chip.RunRound();
            Assert.NotEqual(stopped, chip.Cores[core].Cycles);
        }
    }

    [Fact(DisplayName = "ESP32: DPORT_PERIP_RST_EN and DPORT_PERI_RST_EN give a peripheral its reset values and hold it, taking no writes, until the bit is cleared")]
    public void PeripheralResets()
    {
        var peripherals = new Esp32Peripherals([0x24, 0x0A, 0xC4, 0, 0, 1], 4 << 20);
        const uint Resets = Dport + 0xC4, CryptoResets = Dport + 0x20;
        // A register of each modeled block, its reset bit, its reset value, and another value.
        foreach (var (bit, register, atReset, other) in new (int, uint, uint, uint)[]
                 {
                     (2, 0x3FF4_0014, 0x2B6, 0x1234), (5, 0x3FF5_0014, 0x2B6, 0x1234), (23, 0x3FF6_E014, 0x2B6, 0x1234),
                     (4, 0x3FF4_F0B0, 0x0041_0186, 0x0020_0082), (7, 0x3FF5_3040, 8, 99), (18, 0x3FF6_7040, 8, 99),
                     (9, 0x3FF5_60CC, 0x0040_0040, 5), (11, HighPoint, 0, 77), (15, 0x3FF6_0010, 0, 5),
                     (10, 0x3FF5_7010, 0, 5),
                 })
        {
            peripherals.Write32(register, other);
            Assert.Equal(other, peripherals.Read32(register));
            peripherals.Write32(Resets, 1u << bit);
            Assert.Equal(atReset, peripherals.Read32(register));
            peripherals.Write32(register, other);
            Assert.Equal(atReset, peripherals.Read32(register));
            peripherals.Write32(Resets, 0);
            Assert.Equal(atReset, peripherals.Read32(register));
            peripherals.Write32(register, other);
            Assert.Equal(other, peripherals.Read32(register));
        }
        // AES_KEY_0, by PERI_RST_EN's bit 0.
        peripherals.Write32(0x3FF0_1010, 5);
        peripherals.Write32(CryptoResets, 1);
        peripherals.Write32(CryptoResets, 0);
        Assert.Equal(0u, peripherals.Read32(0x3FF0_1010));
        // A timer held in reset does not count.
        peripherals.Write32(0x3FF6_0000, 1u << 31 | 1u << 30 | 2u << 13);
        peripherals.Tick(6000);
        peripherals.Write32(0x3FF6_000C, 1);
        Assert.NotEqual(0u, peripherals.Read32(0x3FF6_0004));
        peripherals.Write32(Resets, 1u << 15);
        peripherals.Tick(6000);
        peripherals.Write32(Resets, 0);
        peripherals.Write32(0x3FF6_000C, 1);
        Assert.Equal(0u, peripherals.Read32(0x3FF6_0004));
    }

    [Fact(DisplayName = "ESP32: at a flash boot timer group 0's watchdog and the RTC's run by themselves until WDT_FLASHBOOT_MOD_EN is cleared, the RTC's resetting the chip with cause 16; in the download mode neither runs")]
    public void FlashBootProtection()
    {
        Assert.Equal(7u, CauseOfSilence(rtcProtected: false, groupProtected: true, download: false));
        Assert.Equal(16u, CauseOfSilence(rtcProtected: true, groupProtected: false, download: false));
        Assert.Null(CauseOfSilence(rtcProtected: false, groupProtected: false, download: false));
        Assert.Null(CauseOfSilence(rtcProtected: true, groupProtected: true, download: true));

        // The reset a second without a program leads to.
        static uint? CauseOfSilence(bool rtcProtected, bool groupProtected, bool download)
        {
            var peripherals = new Esp32Peripherals([0x24, 0x0A, 0xC4, 0, 0, 1], 4 << 20);
            if (download) peripherals.Gpio.SetInput(0, false);
            if (!rtcProtected) peripherals.Write32(Rtc + 0x8C, 0);
            if (!groupProtected) peripherals.Write32(WatchdogGroup0 + 0x48, 0);
            for (int millisecond = 0; 1000 > millisecond; ++millisecond) peripherals.Tick(Esp32Peripherals.ReferenceHz / 1000);
            return peripherals.ResetRequest;
        }
    }

    [Fact(DisplayName = "ESP32: GPIO_STRAP samples the strapping pins at a reset of the whole chip, and a core reset keeps the sample")]
    public void StrappingPins()
    {
        var chip = Running();
        Assert.Equal(0x13u, chip.Bus.Read32(Gpio + 0x38));
        chip.Bus.Peripherals.Gpio.SetInput(0, false);
        chip.Reset(12);
        Assert.Equal(0x13u, chip.Bus.Read32(Gpio + 0x38));
        chip.Reset();
        Assert.Equal(0x03u, chip.Bus.Read32(Gpio + 0x38));                    // GPIO0 low: download boot
        chip.Bus.Peripherals.Gpio.ReleaseInput(0);
        chip.Bus.Peripherals.Gpio.SetInput(12, true);
        chip.Reset();
        Assert.Equal(0x33u, chip.Bus.Read32(Gpio + 0x38));
    }

    [Fact(DisplayName = "ESP32: a power-on loses every memory, a deep sleep the SRAM and the RTC memories that PWC powers down, and a core reset none")]
    public void MemoryThroughResets()
    {
        const uint Fast = Esp32Bus.RtcFastData, Slow = Esp32Bus.RtcSlowLow, Mark = 0x1234_5678;
        uint[] sram = [0x3FFB_0000, 0x4009_0000, 0x4007_8000];
        var chip = Running();
        void Fill()
        {
            foreach (uint address in (uint[])[.. sram, Fast, Slow]) chip.Bus.Write32(address, Mark);
        }
        bool Kept(uint address) => Mark == chip.Bus.Read32(address);

        Fill();
        chip.Reset(12);
        Assert.All(sram, address => Assert.True(Kept(address)));
        Assert.True(Kept(Fast) && Kept(Slow));

        chip.Reset(5);
        Assert.All(sram, address => Assert.False(Kept(address)));
        Assert.True(Kept(Fast) && Kept(Slow));

        Fill();
        chip.Bus.Write32(Rtc + 0x80, 0x0001_2925 & ~(1u << 13) | 1u << 14);   // FASTMEM_PD_EN, its FORCE_PU clear
        chip.Reset(5);
        Assert.False(Kept(Fast));
        Assert.True(Kept(Slow));
        chip.Bus.Write32(Rtc + 0x80, 0x0001_2925 & ~(1u << 16) | 1u << 17);   // SLOWMEM_PD_EN, its FORCE_PU clear
        chip.Reset(5);
        Assert.False(Kept(Slow));

        Fill();
        chip.Reset();
        Assert.All((uint[])[.. sram, Fast, Slow], address => Assert.False(Kept(address)));
    }
}
