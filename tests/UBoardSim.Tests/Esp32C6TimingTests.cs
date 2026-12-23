// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using UBoardSim.Esp32.C6;

namespace UBoardSim.Tests;

/// <summary>The cycles an ESP32-C6's instructions, peripheral accesses, and cache misses take, against those an ESP32-C6 board
/// printed (tools/measurements/c6_cycles). Skipped unless UBOARDSIM_ESP32C6_ROM_ELF names the mask ROM and UBOARDSIM_C6_CYCLES
/// a folder with the .ino.merged.bin of that folder's three sketches.</summary>
public class Esp32C6TimingTests
{
    private static string Measured([CallerFilePath] string source = "") =>
        Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "tools", "measurements", "c6_cycles", "measured_esp32c6.txt");

    private static double[] Numbers(string text) =>
        [.. Regex.Matches(text, @"\b\d+\b").Select(m => double.Parse(m.Value, CultureInfo.InvariantCulture))];

    // Not modeled: the fetches that take turns with loads and stores at the same memory, what more than a few backward branches
    // make of the core's memory of them, and code that is asked for while another line of it arrives.
    private static readonly string[] Apart =
    [
        "lw, nop, use:", "lw, 2 nops:", "lw 32-bit:", "lbu:", "sw", "sb:", "lw, sw:", "lw IRAM:", "amo", "lw at an odd halfword:",
        "32 backward branches taken:", "100 times: 5 jumps:", "code from word 0 to 7, in the cache:",
    ];

    // Of a line of several numbers, one may differ: a line of the sketch's own code may be on its way at that moment.
    // A long one may hold FreeRTOS's tick, or not.
    private static bool Agree(double[] real, double[] simulated) =>
        (6 <= real.Length ? 1 : 0) >= real.Zip(simulated).Count(pair => Math.Max(2, 0.035 * pair.First) + (10_000 < pair.First ? 1500 : 0) < Math.Abs(pair.First - pair.Second));

    [Theory(DisplayName = "ESP32-C6: instructions, peripheral accesses, and cache misses take a real one's cycles")]
    [InlineData("InstructionTimes", 95)]
    [InlineData("LineArrival", 8)]
    [InlineData("BranchTimes", 40)]
    public void AsMeasured(string sketch, int least)
    {
        string? rom = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32C6_ROM_ELF"), folder = Environment.GetEnvironmentVariable("UBOARDSIM_C6_CYCLES");
        Assert.SkipUnless(null != rom && File.Exists(rom), "UBOARDSIM_ESP32C6_ROM_ELF does not name the mask ROM.");
        string program = Path.Combine(folder ?? "", $"{sketch}.ino.merged.bin");
        Assert.SkipUnless(null != folder && File.Exists(program), "UBOARDSIM_C6_CYCLES does not name the folder of the built sketches.");
        var chip = new Esp32C6();
        chip.LoadRom(File.ReadAllBytes(rom!));
        chip.LoadFlash(0, File.ReadAllBytes(program));
        chip.Reset();
        while (2_000_000_000 > chip.Cycles && !chip.UsbConsole.ToString().Contains("\nend", StringComparison.Ordinal)) chip.RunRound();
        string[] measured = [.. File.ReadLines(Measured()).Where(line => line.Contains(": "))];
        var wrong = new List<string>();
        int compared = 0;
        foreach (string simulated in chip.UsbConsole.ToString().Split('\n').Select(line => line.Trim()).Distinct())
        {
            int at = simulated.LastIndexOf(": ", StringComparison.Ordinal);
            if (0 > at || Apart.Any(simulated.StartsWith)) continue;
            string? real = measured.FirstOrDefault(line => line.StartsWith(simulated[..(at + 2)], StringComparison.Ordinal));
            if (null == real) continue;
            ++compared;
            if (!Agree(Numbers(real[at..]), Numbers(simulated[at..])))
                wrong.Add($"{real} | {simulated[at..]}");
        }
        Assert.True(least <= compared, $"{compared} lines: {chip.UsbConsole}");
        Assert.True(0 == wrong.Count, string.Join('\n', wrong));
    }
}
