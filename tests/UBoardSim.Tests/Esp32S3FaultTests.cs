// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.Tests;

/// <summary>What an ESP32-S3 does with accesses that it refuses, and with a program's own watchpoints and breakpoints, against
/// what a Feather ESP32-S3 TFT printed (tools/measurements/s3_faults). Skipped unless UBOARDSIM_ESP32S3_ROM_ELF names the mask
/// ROM and UBOARDSIM_FEATHER_FAULTS_SKETCH the .ino.merged.bin of that folder's Faults.</summary>
public partial class Esp32S3FaultTests
{
    static string MeasuredFile([CallerFilePath] string source = "") =>
        Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "tools", "measurements", "s3_faults", "measured_feather_esp32s3_tft.txt");

    // The program counter where a core takes the cache's interrupt depends on when it does; the address in the panic of a
    // watchpoint or a breakpoint is exact, but is of the program that was measured. PS's callers' window is left out.
    [GeneratedRegex(@"^PC .*|^Saved PC.*")]
    private static partial Regex ProgramCounter();

    // The ROM's ELF file does not have these words, and the RTC fast memory holds what was there before.
    static bool Compares(string line) => !line.StartsWith("the ROM's data, load", StringComparison.Ordinal)
        && !line.Contains("load32 at 600ff000", StringComparison.Ordinal) && !line.Contains("load32 at 600fe000", StringComparison.Ordinal);

    static string[] Compared(IEnumerable<string> lines) =>
        [.. lines.Where(line => "" != line && Compares(line) && !ProgramCounter().IsMatch(line))];

    [Fact(DisplayName = "ESP32-S3: refused accesses, watchpoints, a breakpoint, and a stack overflow end as they do on a real Feather")]
    public void AsMeasured()
    {
        string? rom = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_ROM_ELF"), program = Environment.GetEnvironmentVariable("UBOARDSIM_FEATHER_FAULTS_SKETCH");
        Assert.SkipUnless(null != rom && File.Exists(rom), "UBOARDSIM_ESP32S3_ROM_ELF does not name the mask ROM.");
        Assert.SkipUnless(null != program && File.Exists(program), "UBOARDSIM_FEATHER_FAULTS_SKETCH does not name the built sketch.");
        byte[] romImage = File.ReadAllBytes(rom!);
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "board", Type = EspParts.FeatherS3Tft, X = 0, Y = 0, Program = program });
        var simulation = new CircuitSimulation(project, PartLibrary.Builtin(), espFirmware: _ => romImage);
        var said = new List<string>();
        simulation.Terminal!.LineReceived += line => said.Add(line.TrimEnd());
        simulation.PowerOn();
        for (int t = 0; 450 > t && !said.Contains("end"); ++t) simulation.RunMilliseconds(100);
        string[] measured = File.ReadAllLines(MeasuredFile());
        // The measurement leaves out what the ROM says at each start, and the registers.
        var beginnings = measured.Select(line => line.Split(' ')[0]).Append("Debug").ToHashSet();
        Assert.Equal(Compared(measured), Compared(said.Where(line => beginnings.Contains(line.Split(' ')[0]) && "start 0" != line)));
        // The ROM says where core 0 was when a CPU reset stopped it.
        Assert.Equal(measured.Count(line => line.StartsWith("Saved PC", StringComparison.Ordinal)), said.Count(line => line.StartsWith("Saved PC", StringComparison.Ordinal)));
        // An exception from the debug option leaves the PC at the instruction that it stopped.
        static string[] Stops(IEnumerable<string> lines) => [.. lines.SkipWhile(line => "a store watchpoint" != line)
            .Where(line => line.StartsWith("PC ", StringComparison.Ordinal)).Select(line => line[..21])];
        string[] stops = Stops(measured);
        Assert.Equal(4, stops.Length);
        Assert.All(stops, stop => Assert.Contains(stop, Stops(said)));
    }
}
