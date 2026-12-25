// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.Tests;

/// <summary>The cycles an ESP32-S3's instructions and cache misses take, against those a Feather ESP32-S3 TFT printed
/// (tools/measurements/s3_cycles). Skipped unless UBOARDSIM_ESP32S3_ROM_ELF names the mask ROM and
/// UBOARDSIM_FEATHER_CYCLES_SKETCH the .ino.merged.bin of that folder's InstructionTimes.</summary>
public class EspInstructionTimeTests
{
    // Not as measured: loads through the instruction bus, whose stalls are approximate; and CALL4 to a function made for
    // CALL8, which overwrites the counter.
    private static readonly string[] Apart = ["IRAM as data", "call4"];

    private static string Measured([CallerFilePath] string source = "") =>
        Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "tools", "measurements", "s3_cycles", "measured_feather_esp32s3_tft.txt");

    private static int[] Numbers(string text) => [.. Regex.Matches(text, @"\b\d+\b").Select(m => int.Parse(m.Value))];

    [Fact(DisplayName = "Feather ESP32-S3 TFT: instructions, the waits between them, peripheral accesses, and cache misses take the cycles a real one's do")]
    public void AsMeasured()
    {
        string? rom = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_ROM_ELF"), program = Environment.GetEnvironmentVariable("UBOARDSIM_FEATHER_CYCLES_SKETCH");
        Assert.SkipUnless(null != rom && File.Exists(rom), "UBOARDSIM_ESP32S3_ROM_ELF does not name the mask ROM.");
        Assert.SkipUnless(null != program && File.Exists(program), "UBOARDSIM_FEATHER_CYCLES_SKETCH does not name the built sketch.");
        byte[] romImage = File.ReadAllBytes(rom!);
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "board", Type = EspParts.FeatherS3Tft, X = 0, Y = 0, Program = program });
        var simulation = new CircuitSimulation(project, PartLibrary.Builtin(), espFirmware: _ => romImage);
        var said = new List<string>();
        simulation.Terminal!.LineReceived += line => said.Add(line.Trim());
        simulation.PowerOn();
        for (int t = 0; 80 > t && !said.Contains("end"); ++t) simulation.RunMilliseconds(100);
        var wrong = new List<string>();
        int compared = 0;
        foreach (string measured in File.ReadLines(Measured()).Where(line => line.Contains(": ")))
        {
            if (Apart.Any(measured.StartsWith)) continue;
            int at = measured.LastIndexOf(": ", StringComparison.Ordinal);
            string? simulated = said.FirstOrDefault(line => line.StartsWith(measured[..(at + 2)], StringComparison.Ordinal));
            ++compared;
            if (null == simulated || !Numbers(measured[at..]).Zip(Numbers(simulated[at..])).All(pair => Math.Max(2, 0.03 * pair.First) >= Math.Abs(pair.First - pair.Second)))
                wrong.Add($"{measured} | {simulated}");
        }
        Assert.True(150 < compared, $"{compared}");
        Assert.True(0 == wrong.Count, string.Join('\n', wrong));
    }

    [Fact(DisplayName = "Feather ESP32-S3 TFT: the vector instructions and the waits between them take exactly the cycles a real one's do")]
    public void Vectors()
    {
        static string[] Instructions(IEnumerable<string> lines) => [.. lines.Where(line => Regex.IsMatch(line, @"for \d+$"))];
        string[] measured = Instructions(FeatherMeasurement.Printed("s3_vector_times", "measured_feather_esp32s3_tft.txt"));
        Assert.True(200 < measured.Length);
        Assert.Equal(measured, Instructions(FeatherMeasurement.Run("UBOARDSIM_FEATHER_VECTOR_SKETCH", "VectorTimes")));
    }
}
