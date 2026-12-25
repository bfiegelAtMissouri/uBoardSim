// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using UBoardSim.Circuit.Boards;

namespace UBoardSim.Tests;

/// <summary>The measurement programs of tools/measurements that time an RP2040's and an RP2350's cores, against what a Pico and a
/// Pico 2 W printed: exceptions, SysTick, a pin's interrupt, and whole loops with the reads of SysTick around them.</summary>
public partial class RpMeasurementTests
{
    const string CoreVariable = "UBOARDSIM_RP_CORE", TimingVariable = "UBOARDSIM_RP2350_TIMING";

    [Theory(DisplayName = "RP cores: exceptions, SysTick, a pin's edge, and barriers take the cycles a Pico's and a Pico 2 W's do")]
    [InlineData(PicoModel.Pico, "UBOARDSIM_RP2040_ROM", "pico.uf2", "measured_rp2040.txt", 2, 27, 25)]
    [InlineData(PicoModel.Pico2, "UBOARDSIM_RP2350_ROM", "pico2_w.uf2", "measured_rp2350.txt", 1, 31, 28)]
    public void CoreCycles(PicoModel model, string romVariable, string program, string measurement, int tolerance, int lines, int exactLines)
    {
        string output = Run(model, romVariable, CoreVariable, program, text => text.Contains("== end"));
        var actual = CoreLine().Matches(output).DistinctBy(line => line.Groups[1].Value).ToDictionary(line => line.Groups[1].Value, Numbers);
        var measured = CoreLine().Matches(Measured("rp_core", measurement));
        Assert.Equal(lines, measured.Count);
        int exact = 0;
        foreach (Match line in measured)
        {
            int[] expected = Numbers(line), simulated = actual[line.Groups[1].Value];
            Assert.Equal(expected.Length, simulated.Length);
            for (int i = 0; expected.Length > i; ++i)
                Assert.True(tolerance >= Math.Abs(expected[i] - simulated[i]), $"{line.Groups[1].Value}: {simulated[i]} cycles, not {expected[i]}");
            if (expected.SequenceEqual(simulated)) ++exact;
        }
        Assert.True(exactLines <= exact, $"{exact} lines have the chip's cycles exactly");
    }

    [Theory(DisplayName = "Cortex-M33 timing: whole loops take a Pico 2 W's cycles, with the reads of SysTick around them")]
    [InlineData("rp2350_timing", 89, 86)]
    [InlineData("rp2350_timing2", 177, 170)]
    public void LoopTotals(string program, int loops, int exactLoops)
    {
        var expected = Totals(Measured(program, "measured_rp2350.txt"));
        Assert.Equal(loops, expected.Count);
        string output = Run(PicoModel.Pico2, "UBOARDSIM_RP2350_ROM", TimingVariable, program + ".uf2", text => loops <= Totals(text).Count);
        var actual = Totals(output);
        int exact = expected.Count(loop => actual[loop.Key] == loop.Value);
        Assert.True(exactLoops <= exact, $"{exact} loops have the chip's cycles exactly");
    }

    [Theory(DisplayName = "SPI as a device: TX and SSPSR at every edge of CSn and SCK, and what is received, as a Pico's and a Pico 2 W's")]
    [InlineData(PicoModel.Pico, "UBOARDSIM_RP2040_ROM", "pico.uf2", "measured_rp2040.txt")]
    [InlineData(PicoModel.Pico2, "UBOARDSIM_RP2350_ROM", "pico2_w.uf2", "measured_rp2350.txt")]
    public void SpiDevice(PicoModel model, string romVariable, string program, string measurement)
    {
        string[] actual = Run(model, romVariable, "UBOARDSIM_RP_SPI_DEVICE", program, text => text.Contains("== end")).Split('\n');
        string[] expected = Measured("rp_spi_device", measurement).Split('\n');
        const int timeoutTolerance = 60;
        int compared = 0;
        for (int i = 0; expected.Length > i && !expected[i].StartsWith("controller"); ++i)
        {
            // The delays of a few cycles from an edge to TX are not modeled.
            if (expected[i].StartsWith("SPI as") || expected[i].Contains("NOPs")) continue;
            ++compared;
            if (!expected[i].StartsWith("receive timeout"))
            {
                Assert.Equal(expected[i], actual[i]);
                continue;
            }
            // The first run of each program's loop has cache misses; the last of the three does not.
            int chip = int.Parse(expected[i].Split(' ')[^2]), simulated = int.Parse(actual[i].Split(' ')[^2]);
            // The chip counts periods of a prescaler that runs all the time, so the first may be short.
            Assert.True(Math.Max(timeoutTolerance, chip / 32) >= Math.Abs(chip - simulated), $"{actual[i]}, not {chip}");
        }
        Assert.Equal(84, compared);
    }

    static string Run(PicoModel model, string romVariable, string programsVariable, string program, Func<string, bool> ended)
    {
        string? rom = Environment.GetEnvironmentVariable(romVariable), programs = Environment.GetEnvironmentVariable(programsVariable);
        Assert.SkipUnless(File.Exists(rom), $"{romVariable} does not name the boot ROM image.");
        Assert.SkipUnless(Directory.Exists(programs), $"{programsVariable} does not name the folder of the measurement programs.");
        var board = new PicoBoard(model, File.ReadAllBytes(rom!));
        var output = new StringBuilder();
        board.UsbWritten += data => output.Append(Encoding.ASCII.GetString(data));
        board.LoadUf2(File.ReadAllBytes(Path.Combine(programs!, program)));
        board.Reset();
        for (int tenth = 0; 80 > tenth && !ended(output.ToString()); ++tenth) board.Run(0.1);
        return output.ToString().Replace("\r", "");
    }

    static string Measured(string folder, string file, [CallerFilePath] string source = "") =>
        File.ReadAllText(Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "tools", "measurements", folder, file));

    static int[] Numbers(Match line) => Number().Matches(line.Groups[2].Value).Select(number => int.Parse(number.Value)).ToArray();

    /// <summary>Each loop's cycles, by its number; the program's last line may be cut short.</summary>
    static Dictionary<int, int> Totals(string text) => LoopLine().Matches(text).DistinctBy(line => line.Groups[1].Value)
        .ToDictionary(line => int.Parse(line.Groups[1].Value), line => int.Parse(line.Groups[2].Value));

    [GeneratedRegex(@"^((?:pend|span|systick): .*): (\d[^:\n]*(?:, in the handler \d+)?)\n", RegexOptions.Multiline)]
    private static partial Regex CoreLine();

    [GeneratedRegex(@"\d+")]
    private static partial Regex Number();

    [GeneratedRegex(@"^ *(\d+) +(\d+)  .*\n", RegexOptions.Multiline)]
    private static partial Regex LoopLine();
}
