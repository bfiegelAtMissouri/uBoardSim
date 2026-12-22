// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text.RegularExpressions;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.Tests;

/// <summary>MCPWM's and I2S's lines on a Feather's pins, against what a Feather ESP32-S3 TFT printed
/// (tools/measurements/motor_and_sound). Skipped unless UBOARDSIM_ESP32S3_ROM_ELF names the mask ROM and
/// UBOARDSIM_FEATHER_MOTOR_SKETCH tests/Sketches/MotorAndSound's .ino.merged.bin.</summary>
public class EspMotorAndSoundTests
{
    // The gaps between a line's edges and the edge before each, from a list such as "B-0 A+8 A-4008".
    private static HashSet<string> Gaps(string line)
    {
        var edges = Regex.Matches(line[line.LastIndexOf(':')..], @"([AB])([+-])(\d+)").Select(m => (Line: m.Groups[1].Value, Level: m.Groups[2].Value, At: int.Parse(m.Groups[3].Value))).ToList();
        return [.. edges.Zip(edges.Skip(1), (one, next) => $"{one.Line}{one.Level} {next.Line}{next.Level} {next.At - one.At}")];
    }

    [Fact(DisplayName = "Feather ESP32-S3 TFT: a sketch's MCPWM waves, shadow updates, forces, dead time, and synchronized timers, and its I2S frames in three formats, are as a real one timed them")]
    public void AsMeasured()
    {
        string? rom = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_ROM_ELF"), program = Environment.GetEnvironmentVariable("UBOARDSIM_FEATHER_MOTOR_SKETCH");
        Assert.SkipUnless(null != rom && File.Exists(rom), "UBOARDSIM_ESP32S3_ROM_ELF does not name the mask ROM.");
        Assert.SkipUnless(null != program && File.Exists(program), "UBOARDSIM_FEATHER_MOTOR_SKETCH does not name the built sketch.");
        byte[] romImage = File.ReadAllBytes(rom!);
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "board", Type = EspParts.FeatherS3Tft, X = 0, Y = 0, Program = program });
        var simulation = new CircuitSimulation(project, PartLibrary.Builtin(), espFirmware: _ => romImage);
        var said = new List<string>();
        simulation.Terminal!.LineReceived += line => said.Add(line.Trim());
        simulation.PowerOn();
        for (int t = 0; 120 > t && !said.Contains("end"); ++t) simulation.RunMilliseconds(100);
        said.RemoveRange(0, said.IndexOf("MotorAndSound"));
        TestContext.Current.TestOutputHelper?.WriteLine(string.Join('\n', said));
        string Line(string title) => said.Single(line => line.StartsWith(title, StringComparison.Ordinal));
        Assert.Equal("first edge of A: rising, after the first half period", said[1]);
        // B toggles at the period's end, one count before A rises.
        Assert.Subset(new HashSet<string> { "B- A+ 8", "B+ A+ 8", "A+ A- 4000", "A- B+ 11992", "A- B- 11992" }, Gaps(Line("up,")));
        foreach (string title in new[] { "compare", "released" })
            Assert.Subset(new HashSet<string> { "B- A+ 8", "B+ A+ 8", "A+ A- 12000", "A- B+ 19992", "A- B- 19992" }, Gaps(Line(title)));
        Assert.Equal("held 1: reads 1, 0 edges", Line("held 1"));
        Assert.Equal("held 0: reads 0, 0 edges", Line("held 0"));
        Assert.Equal(new HashSet<string> { "B- A+ 158", "A+ A- 4642", "A- B+ 238", "B+ B- 2962" }, Gaps(Line("half bridge")));
        // A quarter period apart, to the count: the prescalers' phases are the program's.
        Assert.All(Regex.Matches(Line("in phase"), @"\d+"), at => Assert.InRange((int.Parse(at.Value) + 8) % 4000, 0, 16));
        const string Halves = "WS   0000000000000000111111111111111100000000", Late = "data 1100001000010000111110000000011011000010";
        foreach (var (title, select, data) in new[]
        {
            ("Philips", Halves, Late),
            ("MSB", Halves, "data 1000010000100001111100000000110110000100"),
            ("PCM", "WS   1000000000000000000000000000000010000000", Late),
        })
        {
            int at = said.IndexOf(Line(title));
            Assert.Equal([$"{title}: 4166.7 ticks a clock, WS and data within 0 ticks of the falling edge", select, data, "heard 8421 f00d 8421 f00d 8421 f00d"], said.GetRange(at, 4));
        }
    }
}
