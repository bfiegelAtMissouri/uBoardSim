// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;

namespace UBoardSim.Tests;

/// <summary>An ESP32-S3's MCPWM carrier and fault handler against what a Feather ESP32-S3 TFT printed
/// (tools/measurements/s3_pwm_faults). Skipped unless UBOARDSIM_ESP32S3_ROM_ELF names the mask ROM and
/// UBOARDSIM_FEATHER_PWM_FAULTS_SKETCH the .ino.merged.bin file of that folder's sketch.</summary>
public class Esp32S3PwmFaultTests
{
    [Fact(DisplayName = "ESP32-S3: MCPWM's carrier chops its output, and its fault handler holds it, as on a real Feather")]
    public void AsMeasured()
    {
        List<string> said = FeatherMeasurement.Run("UBOARDSIM_FEATHER_PWM_FAULTS_SKETCH", "S3PwmFaults");
        string[] measured = FeatherMeasurement.Printed("s3_pwm_faults", "measured_feather_esp32s3_tft.txt");
        Assert.Equal(measured.Length, said.Count);
        for (int n = 0; measured.Length > n; ++n)
        {
            int levels = measured[n].IndexOf("levels:", StringComparison.Ordinal);
            if (0 > levels)
            {
                Assert.Equal(measured[n], said[n]);
                continue;
            }
            string[] wanted = measured[n][levels..].Split(' ')[1..], had = said[n][said[n].IndexOf("levels:", StringComparison.Ordinal)..].Split(' ')[1..];
            // The carrier runs freely, so where in it a high ends, and how long the gap is, differ by up to a period.
            string[] steady = wanted[..^Math.Min(wanted.Length, 3)];
            Assert.True(steady.SequenceEqual(had.Take(steady.Length)), $"\"{said[n]}\" where the board printed \"{measured[n]}\"");
            int prescale = int.Parse(measured[n].Split(' ', ',')[3], CultureInfo.InvariantCulture), period = 64 * (prescale + 1);
            Assert.InRange(int.Parse(had[^1][1..], CultureInfo.InvariantCulture), int.Parse(wanted[^1][1..], CultureInfo.InvariantCulture) - period - 32, int.Parse(wanted[^1][1..], CultureInfo.InvariantCulture) + period + 32);
        }
    }
}
