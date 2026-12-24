// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Text.RegularExpressions;

namespace UBoardSim.Tests;

/// <summary>An ESP32-S3's RMT and pulse counter against what a Feather ESP32-S3 TFT printed (tools/measurements/s3_rmt_pcnt): the
/// counter's glitch filter, and the RMT's group clock, dividers, receive filter, and carrier. Skipped unless
/// UBOARDSIM_ESP32S3_ROM_ELF names the mask ROM and UBOARDSIM_FEATHER_RMT_PCNT_SKETCH and UBOARDSIM_FEATHER_RMT_MORE_SKETCH the
/// .ino.merged.bin files of that folder's sketches.</summary>
public partial class Esp32S3RmtPcntTests
{
    [GeneratedRegex(@"(?<=[ :])\d+(?=[ ,:]|$)")]
    private static partial Regex Number();

    static int[] Numbers(string line) => [.. Number().Matches(line).Select(match => int.Parse(match.Value, CultureInfo.InvariantCulture))];

    static void AssertClose(string expected, string actual, Func<int, int> tolerance)
    {
        Assert.Equal(Number().Replace(expected, "#"), Number().Replace(actual, "#"));
        foreach (var (wanted, had) in Numbers(expected).Zip(Numbers(actual)))
            Assert.True(tolerance(wanted) >= Math.Abs(wanted - had), $"\"{actual}\" where the board printed \"{expected}\"");
    }

    // The CPU sees a high's edges to within a turn, and the 17.5 MHz clock is each chip's own.
    static int Cycles(int wanted) => 100 + wanted / 60;

    [Fact(DisplayName = "ESP32-S3: the RMT's clocks, receive filter, and carrier and the counter's glitch filter are as on a real Feather")]
    public void AsMeasured()
    {
        List<string> said = FeatherMeasurement.Run("UBOARDSIM_FEATHER_RMT_PCNT_SKETCH", "S3RmtPcnt");
        string[] measured = FeatherMeasurement.Printed("s3_rmt_pcnt", "measured_feather_esp32s3_tft.txt");
        Assert.Equal(measured.Length, said.Count);
        string section = "";
        for (int n = 0; measured.Length > n; ++n)
        {
            string line = measured[n];
            if (!line.StartsWith(' ')) section = line;
            // The CPU comes to its loop after the shortest high's rise.
            if (line.Contains("APB / 1, DIV_CNT 1:", StringComparison.Ordinal)) continue;
            // A pulse of 1 tick, shorter than the manual allows (GAPS.md S3-18).
            if (line.Contains("FILTER_THRES 1, 1:", StringComparison.Ordinal)) continue;
            if (section.StartsWith("Transmit clock", StringComparison.Ordinal)) AssertClose(line, said[n], Cycles);
            // The dividers run freely, so that a level has a tick more or less; and a start can make one more edge.
            else if (section.StartsWith("Counter filter", StringComparison.Ordinal) && !line.Contains("low pulses", StringComparison.Ordinal)) Assert.Equal(line, said[n]);
            else AssertClose(line, said[n], _ => 1);
        }
    }

    [Fact(DisplayName = "ESP32-S3: the RMT's group clock divides by its fraction as on a real Feather")]
    public void FractionsAsMeasured()
    {
        List<string> said = FeatherMeasurement.Run("UBOARDSIM_FEATHER_RMT_MORE_SKETCH", "S3RmtMore");
        string[] measured = FeatherMeasurement.Printed("s3_rmt_pcnt", "measured_more_feather_esp32s3_tft.txt");
        Assert.Equal(measured.Length, said.Count);
        for (int n = 2; measured[n].StartsWith("  A ", StringComparison.Ordinal); ++n) AssertClose(measured[n], said[n], _ => 100);
        // Levels of 9 cycles, long enough for the transmitter.
        foreach (int n in Enumerable.Range(0, measured.Length).Where(n => measured[n].Contains(", 9:", StringComparison.Ordinal)))
            AssertClose(measured[n], said[n], _ => 1);
    }
}
