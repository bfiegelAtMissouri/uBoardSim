// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text.RegularExpressions;

namespace UBoardSim.Tests;

/// <summary>An ESP32-S3's timer groups and system timer against what a Feather ESP32-S3 TFT printed (tools/measurements/s3_timers).
/// Skipped unless UBOARDSIM_ESP32S3_ROM_ELF names the mask ROM and UBOARDSIM_FEATHER_TIMERS_SKETCH and
/// UBOARDSIM_FEATHER_TIMERS_MORE_SKETCH the folder's sketches.</summary>
public partial class Esp32S3TimerTests
{
    // How far a time may be from the Feather's: the sketches poll, and each poll takes part of a microsecond.
    const long Tolerance = 4;

    // Comparator 0's target is FreeRTOS's next tick; a watchdog without any stage that acts was in one of its stages by chance; and
    // a comparator that is off reads 0, so its distance is the time since the start.
    static bool Varies(string line) => line.StartsWith("systimer register 74") || line.StartsWith("watchdog no stage acts") || line.Contains(", work off: ");

    static void Same(string variable, string first, string file)
    {
        List<string> said = FeatherMeasurement.Run(variable, first);
        string[] printed = FeatherMeasurement.Printed("s3_timers", file);
        Assert.Equal(printed.Length, said.Count);
        for (int n = 0; printed.Length > n; ++n)
        {
            if (Varies(printed[n])) continue;
            // A list of times has as many as fit in the measurement.
            string[] list = printed[n].Split(": ", 2), own = said[n].Split(": ", 2);
            if (printed[n].StartsWith("watchdog ") && 2 == list.Length)
            {
                Assert.Equal(list[0], own[0]);
                string[] times = list[1].Split(' '), ownTimes = own[1].Split(' ');
                Assert.InRange(ownTimes.Length, times.Length - 1, times.Length + 1);
                int shared = Math.Min(times.Length, ownTimes.Length);
                Near(string.Join(' ', times[..shared]), string.Join(' ', ownTimes[..shared]), said[n]);
            }
            else Near(printed[n], said[n], said[n]);
        }
    }

    static void Near(string real, string own, string line)
    {
        Assert.Equal(Number().Replace(real, "#"), Number().Replace(own, "#"));
        foreach (var (a, b) in Number().Matches(real).Zip(Number().Matches(own)))
        {
            long x = long.Parse(a.Value), y = long.Parse(b.Value);
            // A small number is a flag or a count.
            long allowed = 10 > Math.Abs(x) && !line.StartsWith("period") && !line.StartsWith("fired") ? 0 : 100_000 < x ? 200 : 2000 < Math.Abs(x) ? 8 : Tolerance;
            // Comparator flags stand before the distances and must be equal; distances in ticks are 16 a microsecond.
            if (line.StartsWith("fired") && x is 0 or 1) allowed = 0;
            if (line.StartsWith("period") && line.Contains("REAL_TARGET2") && a.Index > real.IndexOf("REAL_TARGET2")) allowed = 16 * Tolerance;
            Assert.True(allowed >= Math.Abs(x - y), $"{x} on the Feather: {line}");
        }
    }

    [Fact(DisplayName = "ESP32-S3: the timers' dividers, alarms, autoreload, and prescalers, the watchdog's stages, and the system timer's comparators act as on a real Feather")]
    public void TimersAsMeasured() => Same("UBOARDSIM_FEATHER_TIMERS_SKETCH", "S3Timers", "measured_feather_esp32s3_tft.txt");

    [Fact(DisplayName = "ESP32-S3: the watchdog's prescaler and feeds, and what makes a system timer comparator fire, are as on a real Feather")]
    public void PrescalersAndComparatorsAsMeasured() => Same("UBOARDSIM_FEATHER_TIMERS_MORE_SKETCH", "S3TimersMore", "measured_more_feather_esp32s3_tft.txt");

    // Hexadecimal register values, which hold letters or eight digits, are compared as text.
    [GeneratedRegex(@"(?<![\w.])-?\d{1,7}(?!\w)")]
    private static partial Regex Number();
}
