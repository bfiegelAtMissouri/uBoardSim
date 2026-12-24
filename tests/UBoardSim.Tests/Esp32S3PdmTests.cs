// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Text.RegularExpressions;

namespace UBoardSim.Tests;

/// <summary>An ESP32-S3's I2S master clock and PDM lines against what a Feather ESP32-S3 TFT printed (tools/measurements/s3_pdm).
/// Skipped unless UBOARDSIM_ESP32S3_ROM_ELF names the mask ROM and UBOARDSIM_FEATHER_PDM_SKETCHES the folder with the
/// .ino.merged.bin files of that folder's sketches.</summary>
public partial class Esp32S3PdmTests
{
    [GeneratedRegex(@"[+-]?\d+")]
    private static partial Regex Number();

    static (string[] Measured, List<string> Said) Run(string sketch, string printed)
    {
        string? folder = Environment.GetEnvironmentVariable("UBOARDSIM_FEATHER_PDM_SKETCHES");
        Assert.SkipUnless(null != folder && Directory.Exists(folder), "UBOARDSIM_FEATHER_PDM_SKETCHES does not name the sketches' folder.");
        List<string> said = FeatherMeasurement.RunProgram(Path.Combine(folder!, sketch + ".ino.merged.bin"), sketch);
        string[] measured = FeatherMeasurement.Printed("s3_pdm", printed);
        Assert.Equal(measured.Length, said.Count);
        return (measured, said);
    }

    static int[] Numbers(string line) => [.. Number().Matches(line).Select(match => int.Parse(match.Value, CultureInfo.InvariantCulture))];

    /// <summary>The lines are the same but for their numbers, which differ by no more than <paramref name="most"/>.</summary>
    static void Near(string wanted, string had, int most)
    {
        Assert.Equal(Number().Replace(wanted, "#"), Number().Replace(had, "#"));
        int[] a = Numbers(wanted), b = Numbers(had);
        for (int n = 0; a.Length > n; ++n) Assert.True(most >= Math.Abs(a[n] - b[n]), $"\"{had}\" where the board printed \"{wanted}\"");
    }

    [Fact(DisplayName = "ESP32-S3: I2S's master clock, and PDM's clock, density of ones, and samples, as on a real Feather")]
    public void AsMeasured()
    {
        var (measured, said) = Run("S3Pdm", "measured_feather_esp32s3_tft.txt");
        for (int n = 0; measured.Length > n; ++n)
        {
            // The order of the ones is the modulator's own, and the first samples depend on when the receiver starts.
            if (measured[n].StartsWith("  data:", StringComparison.Ordinal)) continue;
            int settled = measured[n].IndexOf("; then", StringComparison.Ordinal);
            if (0 <= settled) Near(measured[n][settled..], said[n][said[n].IndexOf("; then", StringComparison.Ordinal)..], 2);
            else Near(measured[n], said[n], measured[n].Contains("high-pass", StringComparison.Ordinal) ? 40 : 3);
        }
    }

    [Fact(DisplayName = "ESP32-S3: the PDM receiver's samples are linear in the density of ones, and wrap near all ones, as on a real Feather")]
    public void ReceivedDensities()
    {
        var (measured, said) = Run("S3PdmIn", "measured_in_feather_esp32s3_tft.txt");
        string[] densities = [.. measured.Where(line => line.Contains(" to ", StringComparison.Ordinal) && line.StartsWith("  ", StringComparison.Ordinal))];
        Assert.Equal(11, densities.Length);
        foreach (string wanted in densities)
        {
            int[] a = Numbers(wanted), b = Numbers(said[Array.IndexOf(measured, wanted)]);
            Assert.Equal(a[0], b[0]);
            int most = 248 == a[0] ? 200 : 5;
            foreach (int mean in new[] { 1, 4 }) Assert.InRange(b[mean], a[mean] - most, a[mean] + most);
        }
    }

    [Fact(DisplayName = "ESP32-S3: PDM's slots on one line and on two, and its high-pass filter, as on a real Feather")]
    public void SlotsAndHighPass()
    {
        var (measured, said) = Run("S3PdmOut", "measured_out_feather_esp32s3_tft.txt");
        for (int n = 0; measured.Length > n; ++n)
        {
            if (!measured[n].StartsWith("  cut-off", StringComparison.Ordinal))
            {
                Near(measured[n], said[n], 25);
                continue;
            }
            int from = measured[n].IndexOf(':', StringComparison.Ordinal);
            Assert.Equal(measured[n][..from], said[n][..from]);
            int[] a = Numbers(measured[n][from..]), b = Numbers(said[n][from..]);
            Assert.Equal(a.Length, b.Length);
            // A window near one of the square wave's edges averages over it, wherever in the window it comes.
            int compared = 0;
            for (int k = 2; a.Length - 2 > k; ++k)
            {
                if (Enumerable.Range(k - 2, 4).Any(m => 300 < Math.Abs(a[m + 1] - a[m]))) continue;
                ++compared;
                Assert.InRange(b[k], a[k] - 80, a[k] + 80);
            }
            Assert.InRange(compared, 60, a.Length);
        }
    }
}
