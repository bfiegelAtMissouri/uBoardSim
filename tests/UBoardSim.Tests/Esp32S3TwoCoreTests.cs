// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Text.RegularExpressions;

namespace UBoardSim.Tests;

/// <summary>An ESP32-S3's two cores at work together, by the sketch in tools/measurements/s3_two_cores. Skipped unless
/// UBOARDSIM_ESP32S3_ROM_ELF names the mask ROM and UBOARDSIM_FEATHER_TWO_CORES_SKETCH the built sketch.</summary>
public partial class Esp32S3TwoCoreTests
{
    [GeneratedRegex(@"\d+")]
    private static partial Regex Number();

    [Fact(DisplayName = "ESP32-S3: its cores hand words, a lock, and an interrupt to each other within a few instructions")]
    public void Together()
    {
        var said = FeatherMeasurement.Run("UBOARDSIM_FEATHER_TWO_CORES_SKETCH", "TwoCores");
        int[] Of(string name) => [.. Number().Matches(said.First(line => line.StartsWith(name, StringComparison.Ordinal))[name.Length..])
            .Select(match => int.Parse(match.Value, CultureInfo.InvariantCulture))];
        // A store, and a loop of a load and a branch that sees it, on each core: far less than a round of 64 cycles.
        Assert.All(Of("pingpong"), cycles => Assert.InRange(cycles, 8, 30));
        // The lock goes from core to core at each turn, and none of the 2000 additions is lost.
        Assert.All(Of("lock, 2 x 1000 turns"), cycles => Assert.InRange(cycles, 20_000, 60_000));
        Assert.Equal(0, Of("lock, refused attempts a run")[1]);
        // Each interrupt takes the same time, whenever in a round it comes.
        int[] interrupts = Of("interrupt, the other waits");
        Assert.InRange(interrupts[2] - interrupts[0], 0, 16);
        // What one core does alone, it does as fast beside the other.
        Assert.Equal(Of("additions alone"), Of("additions on both"));
    }
}
