// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Text.RegularExpressions;
using UBoardSim.Circuit.Boards;

namespace UBoardSim.Tests;

/// <summary>
/// The programs of tools/measurements/rp_bus and rp_dma_bus, whose printouts from a Pico and a Pico 2 W the simulator must
/// repeat. They run where UBOARDSIM_RP2040_ROM and UBOARDSIM_RP2350_ROM name the boot ROM images and
/// UBOARDSIM_RP2040_PROGRAMS and UBOARDSIM_RP2350_PROGRAMS folders with the programs' UF2 files.
/// </summary>
public class RpBusMeasurementTests
{
    /// <summary>The lines of the first repetition of a program's printout, by what stands before their numbers.</summary>
    static Dictionary<string, string> Run(string program, bool rp2350)
    {
        string chip = rp2350 ? "RP2350" : "RP2040";
        string? rom = Environment.GetEnvironmentVariable($"UBOARDSIM_{chip}_ROM");
        Assert.SkipUnless(null != rom && File.Exists(rom), $"UBOARDSIM_{chip}_ROM does not name the boot ROM image.");
        string path = Path.Combine(Environment.GetEnvironmentVariable($"UBOARDSIM_{chip}_PROGRAMS") ?? "", $"{program}.uf2");
        Assert.SkipUnless(File.Exists(path), $"UBOARDSIM_{chip}_PROGRAMS does not name a folder with {program}.uf2.");
        var board = new PicoBoard(rp2350 ? PicoModel.Pico2 : PicoModel.Pico, File.ReadAllBytes(rom!));
        var text = new System.Text.StringBuilder();
        board.UsbWritten += data => text.Append(System.Text.Encoding.Latin1.GetString(data));
        board.LoadUf2(File.ReadAllBytes(path));
        board.Reset();
        const string end = "== end";
        for (int tenth = 0; 100 > tenth && !text.ToString().Contains(end, StringComparison.Ordinal); ++tenth) board.Run(0.1);
        string printout = text.ToString();
        Assert.Contains(end, printout, StringComparison.Ordinal);
        var lines = new Dictionary<string, string>();
        foreach (string line in printout[..printout.IndexOf(end, StringComparison.Ordinal)].Split('\n'))
        {
            // A kind, a test's name, and its values, each with ": " between.
            string trimmed = line.TrimEnd('\r');
            int kind = trimmed.IndexOf(": ", StringComparison.Ordinal);
            int colon = 0 > kind ? -1 : trimmed.IndexOf(": ", kind + 1, StringComparison.Ordinal);
            if (0 < colon) lines[trimmed[..colon]] = trimmed[(colon + 2)..];
        }
        return lines;
    }

    static int[] Numbers(string values) =>
        [.. Regex.Matches(values, @"-?\d+").Select(match => int.Parse(match.Value, CultureInfo.InvariantCulture))];

    [Fact(DisplayName = "RP2040: tools/measurements/rp_bus prints a Pico's bus wait states, cache misses, and stream times")]
    public void BusAndCache()
    {
        var lines = Run("rp_bus", false);
        foreach (var (name, cycles) in new (string, int)[]
        {
            ("ldr SRAM", 64), ("ldr ROM", 64), ("ldr SIO GPIO_IN", 32), ("ldr XIP hit", 64), ("ldr XIP_CTRL CTR_HIT", 64), ("ldr SSI SR", 128),
            ("ldr SYSINFO", 128), ("str UART0 IBRD", 160), ("set UART0 IBRD", 224), ("set I2C0 INTR_MASK", 224), ("ldr PWM CC", 128), ("set PWM CC", 160),
            ("str WATCHDOG SCRATCH2", 160), ("ldr USB RAM", 96), ("str USB RAM", 64), ("ldr PIO0 FSTAT", 64), ("ldr SCRATCH2; adds", 160),
            ("str SCRATCH2; adds; adds; adds", 256),
        })
            Assert.Equal(cycles, Assert.Single(Numbers(lines[$"bus: 32 of {name}"])));
        Assert.InRange(Assert.Single(Numbers(lines["bus: 32 of ldr ADC CS"])), 720, 740);

        // Each group: BAUDR, cycles, hits, accesses. The first transfer starts on an edge of the SSI's clock.
        void Cache(string name, params int[] pico)
        {
            const int perDivider = 4;
            int[] simulated = Numbers(lines[$"xip: {name}"]);
            Assert.Equal(pico.Length, simulated.Length);
            for (int i = 0; pico.Length > i; ++i)
            {
                int tolerance = 1 == i % perDivider ? pico[i - 1] : 0;
                Assert.True(tolerance >= Math.Abs(pico[i] - simulated[i]), $"{name}: {lines[$"xip: {name}"]}");
            }
        }
        Cache("miss 1 word at +4", 2, 52, 0, 1, 4, 94, 0, 1, 6, 138, 0, 1);
        Cache("miss, the word's other bytes", 2, 58, 3, 4, 4, 100, 3, 4, 6, 144, 3, 4);
        Cache("miss, the line's other word", 2, 104, 0, 2, 4, 192, 0, 2, 6, 276, 0, 2);
        Cache("miss, the line's other word, both again", 2, 108, 2, 4, 4, 194, 2, 4, 6, 280, 2, 4);
        Cache("miss 8 words (4 lines)", 2, 416, 0, 8, 4, 766, 0, 8, 6, 1104, 0, 8);
        Cache("no-cache, no-allocate alias, 8 words", 2, 400, 0, 8, 4, 738, 0, 8, 6, 1056, 0, 8);
        Cache("128 adds in flash, cold", 2, 3379, 0, 73, 4, 6237, 0, 73, 6, 8967, 0, 73);
        Cache("128 adds in flash, warm", 2, 128, 73, 73, 4, 128, 73, 73, 6, 128, 73, 73);
        Cache("16 of 4 ldr SRAM in flash, cold", 2, 1779, 0, 41, 4, 3165, 0, 41, 6, 4551, 0, 41);
        Cache("16 branches 16 bytes on in flash, cold", 2, 913, 0, 25, 4, 1629, 0, 25, 6, 2343, 0, 25);
        Assert.Equal("100000", lines["words: after word 0"]);
        Assert.Equal("000100", lines["words: after word 3"]);
    }

    [Theory(DisplayName = "RP2040 and RP2350: tools/measurements/rp_dma_bus prints a Pico's and a Pico 2 W's times of the DMA on the bus")]
    [InlineData(false)]
    [InlineData(true)]
    public void DmaOnTheBus(bool rp2350)
    {
        var lines = Run("rp_dma_bus", rp2350);

        // The cycles of 1, 2, 3, 4, 8, 64, and 256 transfers with their channels' starts and ends.
        void Chain(string name, params int[] cycles) => Assert.Equal(cycles, Numbers(lines[$"chain: {name}"]));
        Chain("SRAM to SRAM", 14, 15, 16, 17, 21, 77, 269);
        Chain("SRAM to SRAM, bytes", 14, 15, 17, 19, 25, 109, 397);
        Chain("SYSINFO to SRAM", 16, 19, 22, 25, 37, 205, 781);
        if (rp2350)
        {
            Chain("SRAM to SRAM two banks on", 14, 15, 17, 18, 22, 78, 270);
            Chain("SRAM to PWM CC", 17, 21, 25, 29, 45, 269, 1037);
            Chain("SRAM to SPI1 CPSR, set alias", 19, 25, 31, 37, 61, 397, 1549);
            Chain("flash to SRAM, cold", 124, 125, 176, 177, 281, 1737, 6729);
            Assert.InRange(Numbers(lines["chain: SRAM to SHA256 WDATA by its DREQ"])[^1], 1936, 1940);
            Assert.EndsWith("unfinished unfinished", lines["chain: SRAM to SHA256 WDATA by its DREQ, bytes"], StringComparison.Ordinal);
        }
        else
        {
            Chain("SRAM to SRAM two banks on", 14, 15, 17, 18, 24, 108, 396);
            Chain("SRAM to PWM CC", 16, 20, 24, 28, 44, 268, 1036);
            Chain("SRAM to SPI1 CPSR, set alias", 18, 24, 30, 36, 60, 396, 1548);
            Assert.InRange(Numbers(lines["chain: flash to SRAM, cold"])[^1], 13324, 13326);
        }

        // Two channels of 256 transfers together: the cycles to the end of each.
        void Pair(string name, int first, int second) => Assert.Equal([first, second], Numbers(lines[$"pair: {name}"]));
        Pair("SRAM to SRAM, SRAM to SRAM", 524, 527);
        Pair("SRAM to SRAM, SYSINFO to SRAM", 1034, 1037);
        Pair("SYSINFO to SRAM, SRAM to PWM CC2", 1804, 1807);
        Pair("SRAM to SRAM, SRAM to SRAM high", 527, 524);

        Assert.StartsWith("0 3 6 9 12", lines["trace: timer 1/2"], StringComparison.Ordinal);
        Assert.StartsWith("0 5 10 15 20", lines["trace: timer 1/5"], StringComparison.Ordinal);

        // The cycles of a core's 64 accesses with equal priorities, the DMA's high, and core 0's high, each with the
        // transfers made meanwhile.
        void Core(string name, int equal, int dmaHigh, int coreHigh)
        {
            int[] simulated = Numbers(lines[$"core: 64 {name}"]);
            const int tolerance = 5;
            Assert.True(tolerance >= Math.Abs(equal - simulated[0]) && tolerance >= Math.Abs(dmaHigh - simulated[2]) && tolerance >= Math.Abs(coreHigh - simulated[4]),
                $"{name}: {lines[$"core: 64 {name}"]}");
        }
        if (rp2350)
        {
            Core("ldr SRAM bank 0, DMA nothing", 67, 67, 67);
            Core("ldr SRAM bank 0, DMA SRAM bank 0 to bank 1", 130, 16951, 67);
            Core("ldr SRAM bank 2, DMA SRAM bank 0 to bank 1", 67, 67, 67);
            Core("ldr SYSINFO, DMA SYSINFO to SRAM bank 0", 386, 386, 386);
        }
        else
        {
            Core("ldr SRAM bank 0, DMA nothing", 130, 130, 130);
            Core("ldr SRAM bank 0, DMA SYSINFO to SRAM bank 0", 193, 193, 130);
            Core("ldr SYSINFO, DMA SYSINFO to SRAM bank 0", 385, 385, 385);
            Core("str PWM CC2, DMA SRAM bank 0 to PWM TOP3", 513, 513, 513);
        }
    }
}
