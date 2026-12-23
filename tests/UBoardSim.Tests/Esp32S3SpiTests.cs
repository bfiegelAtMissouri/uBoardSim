// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Text.RegularExpressions;

namespace UBoardSim.Tests;

/// <summary>An ESP32-S3's SPI2 as a master against what a Feather ESP32-S3 TFT printed (tools/measurements/s3_spi): its seven lines
/// in each clock mode, with chip select's setup and hold, other clock duties, bit orders, and dual and quad phases, and what a read
/// leaves in the buffer. Skipped unless UBOARDSIM_ESP32S3_ROM_ELF names the mask ROM and UBOARDSIM_FEATHER_SPI_LINES_SKETCH and
/// UBOARDSIM_FEATHER_SPI_LENGTHS_SKETCH the folder's sketches.</summary>
public partial class Esp32S3SpiTests
{
    // A line that is let go takes up to half a microsecond to reach its pull's level, and the program looks about every 0.4 us.
    const double Rise = 1, Tolerance = 1.1;

    [GeneratedRegex(@" (\d+\.\d):([01]{7}|done|idle)")]
    private static partial Regex Event();

    /// <summary>The lines' settled levels and the ends, each with its time.</summary>
    static (List<(double At, string Lines)> Edges, double Done, double Idle) Events(string line)
    {
        List<(double At, string Lines)> edges = [];
        double done = 0, idle = 0;
        foreach (Match match in Event().Matches(line))
        {
            double at = double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            string what = match.Groups[2].Value;
            if ("done" == what) done = at;
            else if ("idle" == what) idle = at;
            else if (0 < edges.Count && Rise > at - edges[^1].At) edges[^1] = (edges[^1].At, what);
            else edges.Add((at, what));
        }
        return (edges, done, idle);
    }

    [Fact(DisplayName = "ESP32-S3: SPI2's lines in every mode, setup, hold, duty, bit order, and width, and what its reads leave in the buffer, are as on a real Feather")]
    public void LinesAsMeasured()
    {
        List<string> said = FeatherMeasurement.Run("UBOARDSIM_FEATHER_SPI_LINES_SKETCH", "SpiLines");
        string[] printed = FeatherMeasurement.Printed("s3_spi", "measured_lines_feather_esp32s3_tft.txt");
        Assert.Equal(printed.Length, said.Count);
        Assert.Equal(printed[1], said[1]);
        int compared = 0, missed = 0;
        // The first transaction comes as the board's pulls still raise the lines.
        for (int n = 4; printed.Length - 1 > n; n += 2)
        {
            string name = printed[n][..printed[n].IndexOf(": ", StringComparison.Ordinal)];
            Assert.StartsWith(name + ": ", said[n], StringComparison.Ordinal);
            // One bit more than whole bytes goes out wrong on the board (GAPS.md S3-16), and the program misses 0.2 us pulses.
            if (name.StartsWith("1 bits", StringComparison.Ordinal) || name.StartsWith("17 bits", StringComparison.Ordinal) || name.Contains("H 0,", StringComparison.Ordinal)) continue;
            var (wanted, done, idle) = Events(printed[n]);
            var (got, doneHere, idleHere) = Events(said[n]);
            // The program also misses a pulse now and then, by where its loop is as the pulse comes.
            if (wanted.Count != got.Count && 3 > missed++) continue;
            Assert.True(wanted.Count == got.Count, $"{name}: {got.Count} edges, {wanted.Count} on the board");
            foreach (var (one, other) in wanted.Zip(got))
                Assert.True(one.Lines == other.Lines && Tolerance >= Math.Abs(one.At - other.At), $"{name}: {other.Lines} at {other.At}, {one.Lines} at {one.At} on the board");
            Assert.InRange(doneHere, done - Tolerance, done + Tolerance);
            Assert.InRange(idleHere, idle - Tolerance, idle + Tolerance);
            Assert.True(printed[n + 1] == said[n + 1], $"{name}: {said[n + 1]}, {printed[n + 1]} on the board");
            ++compared;
        }
        Assert.Equal(141, compared + missed);
    }

    [Fact(DisplayName = "ESP32-S3: SPI2 sends and reads data of any length but 8n + 1 bits as a real Feather does")]
    public void LengthsAsMeasured()
    {
        List<string> said = FeatherMeasurement.Run("UBOARDSIM_FEATHER_SPI_LENGTHS_SKETCH", "SpiLengths");
        static string[] Sure(IEnumerable<string> lines) => [.. lines.Where(line => 1 != int.Parse(line[..line.IndexOf(' ')], CultureInfo.InvariantCulture) % 8)];
        string[] wanted = Sure(FeatherMeasurement.Printed("s3_spi", "measured_lengths_feather_esp32s3_tft.txt")[1..^1]);
        Assert.NotEmpty(wanted);
        Assert.Equal(wanted, Sure(said.Skip(1).SkipLast(1)));
    }
}
