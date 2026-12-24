// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Text.RegularExpressions;

namespace UBoardSim.Tests;

/// <summary>An ESP32-S3's touch sensor against what a Feather ESP32-S3 TFT printed (tools/measurements/s3_touch). Skipped unless
/// UBOARDSIM_ESP32S3_ROM_ELF names the mask ROM and UBOARDSIM_FEATHER_TOUCH_SKETCHES the folder with the .ino.merged.bin files of
/// that folder's sketches.</summary>
public partial class Esp32S3TouchTests
{
    [GeneratedRegex(@"\d+")]
    private static partial Regex Number();

    static (string[] Measured, List<string> Said) Run(string sketch, string printed)
    {
        string? folder = Environment.GetEnvironmentVariable("UBOARDSIM_FEATHER_TOUCH_SKETCHES");
        Assert.SkipUnless(null != folder && Directory.Exists(folder), "UBOARDSIM_FEATHER_TOUCH_SKETCHES does not name the sketches' folder.");
        return (FeatherMeasurement.Printed("s3_touch", printed), FeatherMeasurement.RunProgram(Path.Combine(folder!, sketch + ".ino.merged.bin"), sketch));
    }

    static int[] Numbers(string line) => [.. Number().Matches(line).Select(match => int.Parse(match.Value, CultureInfo.InvariantCulture))];

    [Fact(DisplayName = "ESP32-S3: a touch scan's time by pads, charge cycles, and sleep, and the pads' readings, as on a real Feather")]
    public void Scans()
    {
        var (measured, said) = Run("S3Touch", "measured_feather_esp32s3_tft.txt");
        Assert.Equal(measured.Length, said.Count);
        int compared = 0;
        for (int n = 0; measured.Length > n; ++n)
        {
            bool first = measured[n].StartsWith("The first", StringComparison.Ordinal), scan = measured[n].Contains(" in 8 scans", StringComparison.Ordinal);
            if (!first && !scan) continue;
            ++compared;
            // The time is the number before "us". The board's slow clock ran 5 % faster than its nominal 136 kHz.
            int Time(string line) => int.Parse(Regex.Match(line, @"(\d+) us").Groups[1].Value, CultureInfo.InvariantCulture);
            Assert.InRange(Time(said[n]), Time(measured[n]) * 0.94, Time(measured[n]) * 1.06);
            if (first) Assert.Equal(Numbers(measured[n])[^1], Numbers(said[n])[^1]); // all ones, before the first scan ends
        }
        Assert.Equal(11, compared);
    }

    [Fact(DisplayName = "ESP32-S3: a touch measurement that software starts takes a real Feather's time, one pad at a time")]
    public void StartedBySoftware()
    {
        var (measured, said) = Run("S3TouchOnce", "measured_once_feather_esp32s3_tft.txt");
        Assert.Equal(measured.Length, said.Count);
        for (int n = 0; measured.Length > n; ++n)
        {
            Assert.Equal(Number().Replace(measured[n], "#"), Number().Replace(said[n], "#"));
            int[] a = Numbers(measured[n]), b = Numbers(said[n]);
            for (int k = 0; a.Length > k; ++k) Assert.InRange(b[k], a[k] - 25, a[k] + 25);
        }
    }

    [Fact(DisplayName = "ESP32-S3: the touch sensor's benchmark, smoothed reading, and active state scan by scan, as on a real Feather")]
    public void Filters()
    {
        var (measured, said) = Run("S3TouchFilter", "measured_filter_feather_esp32s3_tft.txt");
        int compared = 0;
        for (int n = 0; measured.Length > n; ++n)
        {
            if (!measured[n].Contains('/') || !measured[n].StartsWith("  ", StringComparison.Ordinal)) continue;
            int from = measured[n].IndexOf(':', StringComparison.Ordinal);
            Assert.Equal(measured[n][..from], said[n][..from]);
            string[] a = measured[n][(from + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries), b = said[n][(from + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(a.Length, b.Length);
            for (int k = 0; a.Length > k; ++k)
            {
                ++compared;
                Assert.True(a[k].EndsWith('*') == b[k].EndsWith('*'), $"{measured[n][..from]}, scan {k + 1}: {b[k]} where the board printed {a[k]}");
                // The benchmark's and the smoothed reading's distances from the raw reading; the board's pad drifted by some counts.
                int[] x = Numbers(a[k]), y = Numbers(b[k]);
                for (int m = 1; 3 > m; ++m)
                    Assert.True(14 + x[0] / 200 >= Math.Abs(y[m] - y[0] - (x[m] - x[0])), $"{measured[n][..from]}, scan {k + 1}: {b[k]} where the board printed {a[k]}");
            }
        }
        Assert.InRange(compared, 350, 600);
    }
}
