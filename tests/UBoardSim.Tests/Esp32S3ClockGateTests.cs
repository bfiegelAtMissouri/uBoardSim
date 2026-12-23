// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text.RegularExpressions;

namespace UBoardSim.Tests;

/// <summary>What an ESP32-S3's peripherals do without their clock, and its timers with a core stalled, against what a Feather ESP32-S3
/// TFT printed (tools/measurements/s3_clock_gates). Skipped unless UBOARDSIM_ESP32S3_ROM_ELF names the mask ROM and
/// UBOARDSIM_FEATHER_CLOCK_SKETCHES the folder with the sketches' merged programs.</summary>
public partial class Esp32S3ClockGateTests
{
    [Theory(DisplayName = "ESP32-S3: registers without a clock keep their values, and timers stand or go on, as on a real Feather")]
    [InlineData("S3ClockGates", "measured_feather_esp32s3_tft.txt")]
    [InlineData("S3ClockMore", "measured_more_feather_esp32s3_tft.txt")]
    [InlineData("S3StallTimer", "measured_stall_feather_esp32s3_tft.txt")]
    public void AsMeasured(string sketch, string file)
    {
        string? folder = Environment.GetEnvironmentVariable("UBOARDSIM_FEATHER_CLOCK_SKETCHES");
        Assert.SkipUnless(null != folder, "UBOARDSIM_FEATHER_CLOCK_SKETCHES does not name the sketches' folder.");
        List<string> said = FeatherMeasurement.RunProgram(Path.Combine(folder!, sketch + ".ino.merged.bin"), sketch);
        string[] printed = FeatherMeasurement.Printed("s3_clock_gates", file);
        Assert.Equal(printed.Length, said.Count);
        foreach (var (real, own) in printed.Zip(said))
        {
            // Lines with counts and times: the sketch polls, and a poll takes part of a microsecond.
            if (!Counts().IsMatch(real))
            {
                Assert.Equal(real, own);
                continue;
            }
            Assert.Equal(Number().Replace(real, "#"), Number().Replace(own, "#"));
            foreach (var (a, b) in Number().Matches(real).Zip(Number().Matches(own)))
            {
                long x = long.Parse(a.Value), y = long.Parse(b.Value);
                Assert.True(Math.Max(3, x / 500) >= Math.Abs(x - y), $"{x} on the Feather: {own}");
            }
        }
    }

    [GeneratedRegex("^bit|^CPU|unit 0|^watchdog")]
    private static partial Regex Counts();

    [GeneratedRegex(@"\b\d+\b")]
    private static partial Regex Number();
}
