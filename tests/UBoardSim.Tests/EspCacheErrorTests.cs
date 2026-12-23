// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32;
using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Tests;

/// <summary>Accesses that an ESP32-S3's cache controller refuses, as tests/Sketches/CacheErrors makes them and ESP-IDF reports
/// them. Skipped unless UBOARDSIM_ESP32S3_ROM_ELF names the mask ROM and UBOARDSIM_S3_CACHE_ERRORS_SKETCH the sketch's
/// .ino.merged.bin.</summary>
public class EspCacheErrorTests
{
    [Fact(DisplayName = "ESP32-S3: a store to flash, a load without an MMU page, and a call into flash with the caches off end in ESP-IDF's cache errors")]
    public void Panics()
    {
        string? rom = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_ROM_ELF"), program = Environment.GetEnvironmentVariable("UBOARDSIM_S3_CACHE_ERRORS_SKETCH");
        Assert.SkipUnless(null != rom && File.Exists(rom), "UBOARDSIM_ESP32S3_ROM_ELF does not name the mask ROM.");
        Assert.SkipUnless(null != program && File.Exists(program), "UBOARDSIM_S3_CACHE_ERRORS_SKETCH does not name the built sketch.");
        var chip = new Esp32S3();
        chip.LoadRom(File.ReadAllBytes(rom!));
        chip.LoadFlash(0, File.ReadAllBytes(program!));
        chip.Reset();
        while (4_000_000_000 > chip.Cycles && !chip.Console.ToString().Contains("done", StringComparison.Ordinal)) chip.RunRound();
        string said = chip.Console.ToString();
        TestContext.Current.TestOutputHelper?.WriteLine(said);
        string[] steps = said.Split("step ");
        Assert.Equal(5, steps.Length);
        Assert.Contains("Core  1 panic'ed (Cache error)", steps[1]);
        Assert.Contains("Dbus write to cache rejected, error address: 0x3c0", steps[1]);
        Assert.Contains("Core  1 panic'ed (Cache error)", steps[3]);
        Assert.Contains("Cache disabled but cached memory region accessed", steps[3]);
        Assert.Contains("(Cache error)", steps[2]);
        Assert.Contains("MMU entry fault error", steps[2]);
        Assert.DoesNotContain("not reached", said);
        Assert.DoesNotContain("went on", said);
    }

    [Fact(DisplayName = "ESP32-S3: the cache controller reports a refused access to its core, once the interrupt is enabled, until it is cleared")]
    public void Registers()
    {
        var caches = new Extmem();
        EspDevice device = caches;
        Assert.True(caches.IsOff(0, true));
        caches.Write(0x60, 1);                  // ICACHE_ENABLE
        Assert.True(caches.IsOff(0, true));     // the cores' buses are shut at reset
        caches.Write(0x64, 2);                  // core 0's open
        Assert.False(caches.IsOff(0, true));
        Assert.True(caches.IsOff(1, true));
        Assert.True(caches.IsOff(0, false));

        Assert.Equal(uint.MaxValue, caches.Read(0x114));
        caches.WriteToFlash(1, 0x3C00_1234, false, false);
        Assert.Equal(0ul, device.InterruptSources);
        caches.Write(0xF4, 0x1F);
        Assert.Equal(4ul, device.InterruptSources); // CACHE_CORE1_ACS
        Assert.Equal(1u << 4, caches.Read(0xFC));
        Assert.Equal(0x3C00_1234u, caches.Read(0x114));
        caches.Write(0xF8, 1 << 4);
        Assert.Equal(0ul, device.InterruptSources);
    }
}
