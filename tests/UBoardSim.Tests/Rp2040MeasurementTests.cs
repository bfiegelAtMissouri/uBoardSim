// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Rp2040;
using UBoardSim.Rp2040.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// The RP2040 behavior measured on a Raspberry Pi Pico by tools/measurements/rp_audit2 (GAPS.md RP-1, RP-3, RP-4, RP-6,
/// RP-8, and RP-13).
/// </summary>
public class Rp2040MeasurementTests
{
    const uint Sram = 0x2000_0000;

    /// <summary>Writes Thumb halfwords to SRAM at <paramref name="address"/>.</summary>
    static void Code(Rp2040Chip chip, uint address, params ushort[] halfwords)
    {
        for (int i = 0; halfwords.Length > i; ++i) chip.Bus.Write16(0, address + 2 * (uint)i, halfwords[i]);
    }

    [Theory(DisplayName = "RP2040: the divider's CSR and QUOTIENT read after n NOPs, as measured on a Pico")]
    [InlineData(0, 2u, 0x01E8_4800u)]
    [InlineData(3, 2u, 0x8480_0002u)]
    [InlineData(6, 2u, 0x0000_22E0u)]
    [InlineData(7, 2u, 0x0002_2E09u)]
    [InlineData(8, 3u, 0x0002_2E09u)]
    [InlineData(9, 3u, 0x0002_2E09u)]
    public void DividerAfterNops(int nops, uint csr, uint quotient)
    {
        var chip = new Rp2040Chip();
        var core = chip.Cores[0];
        // str r0, [r2, #0x60]; str r1, [r2, #0x64]; n NOPs (mov r8, r8); ldr r3, [r2, #0x78]; ldr r4, [r2, #0x70]
        var program = new List<ushort> { 0x6610, 0x6651 };
        program.AddRange(Enumerable.Repeat((ushort)0x46C0, nops));
        program.AddRange([0x6F93, 0x6F14]);
        Code(chip, Sram, [.. program]);
        core.SetRegister(0, 1_000_000);
        core.SetRegister(1, 7);
        core.SetRegister(2, 0xD000_0000);
        core.SetRegister(15, Sram);
        int cycles = 0;
        for (int i = 0; program.Count > i; ++i) cycles += core.Step();
        // Each SIO access takes one cycle on the single-cycle I/O port.
        Assert.Equal(4 + nops, cycles);
        Assert.Equal(csr, core.GetRegister(3));
        Assert.Equal(quotient, core.GetRegister(4));
    }

    [Fact(DisplayName = "RP2040: the divider's partial results, DIRTY, a restart on a new write, and signed results")]
    public void DividerProgress()
    {
        ulong cycle = 1000;
        var sio = new Rp2040Chip().Bus.Sio;
        sio.CoreCycles = _ => cycle;
        sio.Write(0, 0x060, 1_000_000);
        sio.Write(0, 0x064, 7);
        uint[] measured = [0x01E8_4800, 0x1E84_8000, 0xE848_0000, 0x8480_0002, 0x4800_0022, 0x8000_022E, 0x0000_22E0];
        for (int steps = 1; 7 >= steps; ++steps)
        {
            cycle = 1000 + 1 + (ulong)steps;
            Assert.Equal(0u, sio.Read(0, 0x078) & 1);
            Assert.Equal(measured[steps - 1], sio.Read(0, 0x070));
        }
        // Reading QUOTIENT cleared DIRTY.
        Assert.Equal(0u, sio.Read(0, 0x078));
        cycle = 1009;
        Assert.Equal(1u, sio.Read(0, 0x078));
        Assert.Equal(142_857u, sio.Read(0, 0x070));
        Assert.Equal(1u, sio.Read(0, 0x074));
        // A new operand write starts again; the other core's divider is unaffected.
        sio.Write(0, 0x064, 1000);
        Assert.Equal(2u, sio.Read(0, 0x078));
        Assert.Equal(1u, sio.Read(1, 0x078));
        cycle += 9;
        Assert.Equal(1000u, sio.Read(0, 0x070));
        // Signed: -7 / 2.
        sio.Write(0, 0x068, unchecked((uint)-7));
        sio.Write(0, 0x06C, 2);
        cycle += 9;
        Assert.Equal(unchecked((uint)-3), sio.Read(0, 0x070));
        Assert.Equal(unchecked((uint)-1), sio.Read(0, 0x074));
        // Writing QUOTIENT and REMAINDER restores a saved result at once.
        sio.Write(0, 0x060, 50);
        sio.Write(0, 0x070, 0x1234);
        sio.Write(0, 0x074, 0x56);
        Assert.Equal(3u, sio.Read(0, 0x078));
        Assert.Equal(0x1234u, sio.Read(0, 0x070));
        Assert.Equal(0x56u, sio.Read(0, 0x074));
    }

    [Fact(DisplayName = "RP2040: core 0's SYSRESETREQ restarts core 0 from the boot ROM, leaves core 1 running, and keeps SYSCFG, the watchdog, and CHIP_RESET")]
    public void SystemResetRequest()
    {
        var chip = new Rp2040Chip();
        var bus = chip.Bus;
        bus.Write32(0, 0x4000_400C, 1u << 28);                // SYSCFG PROC_IN_SYNC_BYPASS
        bus.Write32(0, 0x4005_8010, 0x1234_5678);             // watchdog SCRATCH1
        bus.Write32(0, 0x4002_4000, 0xFAB_AA0);               // XOSC enabled
        bus.Write32(0, 0x4000_8030, 2);                       // clk_ref from the XOSC
        bus.Write32(0, Sram + 0x100, 0x5555_AAAA);
        // str r1, [r0]; b .
        Code(chip, Sram, 0x6001, 0xE7FE);
        var core = chip.Cores[0];
        core.SetRegister(0, 0xE000_ED0C);                     // AIRCR
        core.SetRegister(1, 0x05FA_0004);                     // VECTKEY, SYSRESETREQ
        core.SetRegister(15, Sram);
        chip.Cores[1].SetRegister(15, Sram + 2);
        chip.RunRound();
        Assert.Equal(1, chip.ResetCount);
        // The boot ROM here is empty, so core 0 starts at its reset vector, 0; core 1 is still in its loop.
        Assert.Equal(0u, chip.Cores[0].Pc);
        Assert.Equal(Sram + 2, chip.Cores[1].Pc);
        Assert.Equal(1u << 28, bus.Read32(0, 0x4000_400C));
        Assert.Equal(0x1234_5678u, bus.Read32(0, 0x4005_8010));
        Assert.Equal(0x100u, bus.Read32(0, 0x4006_4008));      // CHIP_RESET: HAD_POR
        Assert.Equal(0u, bus.Read32(0, 0x4005_8008));          // REASON
        Assert.Equal(12_000_000ul, chip.Clocks.RefHz);
        Assert.Equal(0x5555_AAAAu, bus.Read32(0, Sram + 0x100));
    }

    [Fact(DisplayName = "RP2040: PSM FRCE_OFF.PROC1 holds core 1, which starts from the boot ROM when released, and DONE drops PROC1 meanwhile")]
    public void ForceCore1Off()
    {
        var chip = new Rp2040Chip();
        Code(chip, Sram, 0xE7FE);                             // b .
        chip.Cores[1].SetRegister(15, Sram);
        chip.Cores[0].SetRegister(15, Sram);
        chip.Bus.Write32(0, 0x4001_0004, 1u << 16);
        Assert.Equal(0x1_FFFFu & ~(1u << 16), chip.Bus.Read32(0, 0x4001_000C));
        chip.RunRound();
        Assert.Equal(Sram, chip.Cores[1].Pc);
        chip.Bus.Write32(0, 0x4001_0004, 0);
        Assert.Equal(0x1_FFFFu, chip.Bus.Read32(0, 0x4001_000C));
        Assert.Equal(0u, chip.Cores[1].Pc);
    }

    [Fact(DisplayName = "RP2040: the timer held in reset returns its count, alarms, and DBGPAUSE to their reset values")]
    public void TimerReset()
    {
        var chip = new Rp2040Chip();
        var bus = chip.Bus;
        bus.Write32(0, 0x4000_C000, 0);                       // every block out of reset
        bus.Write32(0, 0x4005_402C, 2);                       // DBGPAUSE
        bus.Write32(0, 0x4005_4010, 1000);                    // ALARM0, armed
        chip.Timer.Count(500);
        Assert.Equal(500u, bus.Read32(0, 0x4005_4028));
        bus.Write32(0, 0x4000_C000, 1u << 21);
        bus.Write32(0, 0x4000_C000, 0);
        Assert.Equal(0u, bus.Read32(0, 0x4005_4028));
        Assert.Equal(0u, bus.Read32(0, 0x4005_4020));
        Assert.Equal(7u, bus.Read32(0, 0x4005_402C));
    }

    [Fact(DisplayName = "RP2040: tools/measurements/rp_reset reads back after SYSRESETREQ what a Pico read: every block's mark, core 1 still counting, the timer reset by the boot ROM, and SIO's GPIO_OUT cleared")]
    public void ResetMeasurement()
    {
        string? rom = Environment.GetEnvironmentVariable("UBOARDSIM_RP2040_ROM");
        Assert.SkipUnless(null != rom && File.Exists(rom), "UBOARDSIM_RP2040_ROM does not name the boot ROM image.");
        string path = Path.Combine(Environment.GetEnvironmentVariable("UBOARDSIM_RP2040_PROGRAMS") ?? "", "rp_reset.uf2");
        Assert.SkipUnless(File.Exists(path), "UBOARDSIM_RP2040_PROGRAMS does not name a folder with rp_reset.uf2.");
        var board = new UBoardSim.Circuit.Boards.PicoBoard(UBoardSim.Circuit.Boards.PicoModel.Pico, File.ReadAllBytes(rom!));
        var text = new System.Text.StringBuilder();
        board.UsbWritten += data => text.Append(System.Text.Encoding.Latin1.GetString(data));
        board.LoadUf2(File.ReadAllBytes(path));
        board.Reset();
        board.Run(3.5);
        string printout = text.ToString();
        int start = printout.IndexOf("RP-3", StringComparison.Ordinal);
        Assert.True(0 <= start, printout);
        string[] lines = printout[start..].Split('\n');
        string Line(string prefix) => lines.First(line => line.StartsWith(prefix, StringComparison.Ordinal)).TrimEnd('\r');
        Assert.Equal("RESETS RESET 0x00000000 RESET_DONE 0x01ffffff", Line("RESETS"));
        Assert.Equal("SRAM mark 0x52535431 (written 0x52535431)", Line("SRAM"));
        Assert.Equal("SIO GPIO_OE 0x00000080 GPIO_OUT 0x00000000 SPINLOCK_ST 0x80000000 FIFO_ST 0x00000002 VTOR 0x10000100", Line("SIO GPIO_OE"));
        // Every marked register kept its mark but DBGPAUSE (the timer reset by the boot ROM) and the NVIC's (core 0's).
        foreach (string line in lines.Where(line => line.Contains("(written", StringComparison.Ordinal) && !line.StartsWith("SRAM", StringComparison.Ordinal)))
        {
            string value = line[(line.IndexOf(": ", StringComparison.Ordinal) + 2)..line.IndexOf(" (", StringComparison.Ordinal)];
            string expected = line.StartsWith("TIMER", StringComparison.Ordinal) ? "0x00000007"
                : line.StartsWith("NVIC", StringComparison.Ordinal) ? "0x00000000"
                : line[(line.IndexOf("written ", StringComparison.Ordinal) + 8)..line.IndexOf(',')];
            Assert.True(expected == value, line);
        }
        // The timer counted from the boot ROM's reset (2528 us on the Pico); core 1 kept counting.
        var timer = System.Text.RegularExpressions.Regex.Match(Line("TIMERAWL"), @"snapshot (\d+)");
        Assert.InRange(int.Parse(timer.Groups[1].Value), 2000, 3000);
        var counts = System.Text.RegularExpressions.Regex.Match(Line("core 1"), @"reset (\d+); at the snapshot (\d+), then (\d+)");
        long before = long.Parse(counts.Groups[1].Value), first = long.Parse(counts.Groups[2].Value), then = long.Parse(counts.Groups[3].Value);
        Assert.True(before < first && first < then, Line("core 1"));
    }

    [Fact(DisplayName = "RP2040: SYSINFO reads a B2's CHIP_ID and the measured GITREF_RP2040")]
    public void SystemInformation()
    {
        var bus = new Rp2040Chip().Bus;
        Assert.Equal(0x2000_2927u, bus.Read32(0, 0x4000_0000));
        Assert.Equal(0xE0C9_12E8u, bus.Read32(0, 0x4000_0040));
    }

    [Fact(DisplayName = "RP2040: the ring oscillator's reset registers and fitted frequency, its range, drive, and divider")]
    public void RingOscillator()
    {
        var chip = new Rp2040Chip();
        var bus = chip.Bus;
        var rosc = chip.Rosc;
        Assert.Equal(0x00FA_BAA0u, bus.Read32(0, 0x4006_0000));
        Assert.Equal(0xAB0u, bus.Read32(0, 0x4006_0010));
        Assert.Equal(0x8u, bus.Read32(0, 0x4006_0014));
        Assert.Equal(5_337_000ul, rosc.OutputHz);
        // FC0 measures ROSC_CLKSRC (source 3) at 5337 kHz, as on the Pico.
        bus.Write32(0, 0x4000_8094, 3);
        Assert.Equal(5337u, bus.Read32(0, 0x4000_809C) >> 5);
        // The boot ROM's USB path writes FREQ_RANGE 0, taken as LOW.
        bus.Write32(0, 0x4006_0000, 0xFAB000);
        Assert.Equal(5_337_000ul, rosc.OutputHz);
        bus.Write32(0, 0x4006_0010, 0xAA0 + 8);
        Assert.Equal(10_674_000ul, rosc.OutputHz);
        bus.Write32(0, 0x4006_0000, 0xFABFA7);                // HIGH: 4 stages
        Assert.Equal(21_348_000ul, rosc.OutputHz);
        // Drive strength on stages 4 to 7 without the password changes nothing; with it each stage's delay halves.
        bus.Write32(0, 0x4006_0008, 0x1111);
        Assert.Equal(21_348_000ul, rosc.OutputHz);
        bus.Write32(0, 0x4006_0008, 0x9696_1111);
        Assert.Equal(42_696_000ul, rosc.OutputHz);
        bus.Write32(0, 0x4006_0010, 0xAA0);                   // 0 divides by 32
        Assert.Equal(10_674_000ul, rosc.OutputHz);
        bus.Write32(0, 0x4006_0000, 0xD1EAA0);                // DISABLE
        Assert.Equal(0ul, rosc.OutputHz);
    }

    [Fact(DisplayName = "RP2040: the XIP cache counts accesses and hits by alias, fills a way chosen at random, and flushes")]
    public void XipCacheCounts()
    {
        var cache = new Rp2040Chip().Bus.XipCache;
        Assert.Equal(3u, cache.Read(0x00));
        Assert.Equal(3u, cache.Read(0x08));                   // STAT: FIFO_EMPTY, FLUSH_READY
        Assert.True(cache.Access(0x1000_0000));               // miss, allocates the line
        Assert.False(cache.Access(0x1000_0002));              // the same word
        Assert.True(cache.Access(0x1000_0004));               // the line's other word, read by a miss of its own
        Assert.False(cache.Access(0x1000_0004));
        Assert.Equal((2u, 4u), (cache.Read(0x0C), cache.Read(0x10)));
        // Non-allocating: looks up but does not fill.
        Assert.False(cache.Access(0x1100_0000));
        Assert.True(cache.Access(0x1100_0010));
        Assert.True(cache.Access(0x1000_0010));
        // Non-cacheable allocating: never hits, but fills.
        Assert.True(cache.Access(0x1200_0020));
        Assert.False(cache.Access(0x1000_0020));
        // Bypass: neither.
        Assert.True(cache.Access(0x1300_0000));
        Assert.Equal((4u, 10u), (cache.Read(0x0C), cache.Read(0x10)));
        // Two ways a set (1024 sets of 8 bytes, so 8 KB apart), filled at random even when the other way is empty: as
        // on a Pico, after a flush, A, then B of the same set, then A hits about half the time.
        int hits = 0;
        for (int trial = 0; 64 > trial; ++trial)
        {
            cache.Write(0x04, 1);
            cache.Access(0x1000_0000);
            cache.Access(0x1000_2000);
            if (!cache.Access(0x1000_0000)) ++hits;
        }
        Assert.InRange(hits, 16, 48);
        cache.Write(0x04, 1);
        // A write clears a counter; FLUSH empties the cache; with EN clear nothing is looked up.
        cache.Write(0x0C, 0);
        cache.Write(0x10, 0);
        Assert.Equal((0u, 0u), (cache.Read(0x0C), cache.Read(0x10)));
        cache.Write(0x04, 1);
        Assert.True(cache.Access(0x1000_0000));
        cache.Write(0x00, 2);
        Assert.True(cache.Access(0x1000_0000));
        Assert.Equal((0u, 2u), (cache.Read(0x0C), cache.Read(0x10)));
    }

    [Fact(DisplayName = "RP2040: a core's XIP fetches count once a word, and once more for the word after a conditional branch that ends a word, and stall it for a word of the SSI's on a miss")]
    public void XipFetchesAndStalls()
    {
        var chip = new Rp2040Chip();
        var bus = new CoreBus(chip.Bus, 0) { StallsOnFlash = true };
        const int wordCycles = 50;
        var cache = chip.Bus.XipCache;
        chip.LoadFlash(0x106, [0xFB, 0xD1]);                   // bne to 0x100
        bus.Fetch16(0x1000_0100);
        bus.Fetch16(0x1000_0102);                              // the same word
        bus.Fetch16(0x1000_0104);                              // the next word, same line: another miss
        Assert.Equal((0u, 2u), (cache.Hits, cache.Accesses));
        Assert.Equal(2 * wordCycles, bus.TakeWaitCycles());
        Assert.Equal(0, bus.TakeWaitCycles());
        bus.Read8(0x1000_0200);
        Assert.Equal(wordCycles, bus.TakeWaitCycles());
        // Debugger reads through the shared bus count nothing.
        chip.Bus.Read32(0, 0x1000_0300);
        Assert.Equal(3u, cache.Accesses);
        // A conditional branch in a word's upper halfword: the core has fetched the next word too. In the lower halfword, or
        // for another branch: not.
        bus.Fetch16(0x1000_0106);                              // the word of 0x104: no new access
        bus.Fetch16(0x1000_0100);                              // 0x108, then 0x100
        Assert.Equal(5u, cache.Accesses);
        bus.Fetch16(0x1000_0104);                              // a branch at 0x100 to 0x104: 0x104 alone
        bus.Fetch16(0x1000_0100);                              // a branch at 0x104 to 0x100: 0x100 alone
        Assert.Equal(7u, cache.Accesses);
        bus.Fetch16(0x1000_0102);
        bus.Fetch16(0x1000_0200);                              // no conditional branch at 0x102: 0x200 alone
        Assert.Equal(8u, cache.Accesses);
    }

    [Fact(DisplayName = "RP2040: an I2C write to an absent address aborts after the address's 9 SCL periods, then STOPs")]
    public void I2cAddressNotAcknowledged()
    {
        var i2c = new I2c(0, false) { SystemHz = 125_000_000 };
        i2c.Write(0x1C, 126);                                  // FS_SCL_HCNT, as pico-sdk sets for 400 kHz
        i2c.Write(0x20, 187);                                  // FS_SCL_LCNT
        i2c.Write(0xA0, 11);                                   // FS_SPKLEN
        i2c.Write(0x04, 0x7F);
        i2c.Write(0x6C, 1);
        i2c.Write(0x10, 0x200);                                // one byte, then STOP
        // 10 cycles, START hold 126 + 11 + 7, then 9 periods of 188 low + 31 rise (250 ns) + 144 high; STOP_DET twice the
        // spike filter's length and 10 cycles after SDA's rise.
        const ulong period = 188 + 31 + 144, abort = 10 + 144 + 9 * period, stop = period + 31 + 2 * 11 + 10;
        i2c.Tick(abort - 1);
        Assert.Equal(0u, i2c.Read(0x34) & 0x240);
        i2c.Tick(1);
        Assert.Equal(0x40u, i2c.Read(0x34) & 0x240);          // TX_ABRT
        Assert.Equal(1u, i2c.Read(0x80) & 1);                 // ABRT_7B_ADDR_NOACK
        i2c.Tick(stop - 1);
        Assert.Equal(0u, i2c.Read(0x34) & 0x200);
        i2c.Tick(1);
        Assert.Equal(0x200u, i2c.Read(0x34) & 0x200);         // STOP_DET
    }
}
