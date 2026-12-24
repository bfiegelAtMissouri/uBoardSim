// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Text.RegularExpressions;

namespace UBoardSim.Tests;

/// <summary>An ESP32-S3's UART1 against what a Feather ESP32-S3 TFT printed (tools/measurements/s3_uart): its FIFOs, breaks, baud
/// rate detection, flow control, AT command detection, and glitch filter. Skipped unless UBOARDSIM_ESP32S3_ROM_ELF names the mask
/// ROM and UBOARDSIM_FEATHER_UART_SKETCH and UBOARDSIM_FEATHER_UART_DETAILS_SKETCH the .ino.merged.bin files of that folder's
/// sketches.</summary>
public partial class Esp32S3UartTests
{
    [GeneratedRegex(@"(?<=[ :,])[-+]?\d+(\.\d)?(?=[ ,;]|$)")]
    private static partial Regex Number();

    /// <summary>Compares two lines' words exactly and their decimal numbers within <paramref name="tolerance"/>.</summary>
    static void AssertClose(string expected, string actual, double tolerance)
    {
        Assert.Equal(Number().Replace(expected, "#"), Number().Replace(actual, "#"));
        double[] Values(string line) => [.. Number().Matches(line).Select(match => double.Parse(match.Value, CultureInfo.InvariantCulture))];
        double[] wanted = Values(expected), had = Values(actual);
        for (int n = 0; wanted.Length > n; ++n)
            Assert.True(tolerance >= Math.Abs(wanted[n] - had[n]), $"\"{actual}\" where the board printed \"{expected}\"");
    }

    /// <summary>The lines without the pulses whose length is within a turn of the CPU (64 cycles, 21 1/3 of the filter's clock) of the
    /// glitch filter's, and without what the receiver made of them: the receiver sees edges to within a turn (GAPS.md S3-14).</summary>
    static string[] PulsesClearOfTheFilter(IEnumerable<string> lines)
    {
        var kept = new List<string>();
        bool close = false;
        foreach (string line in lines)
        {
            if (!line.StartsWith("  received:", StringComparison.Ordinal))
                close = Pulse().Match(line) is { Success: true } pulse
                    && 64 / 3.0 >= Math.Abs(int.Parse(pulse.Groups[1].Value, CultureInfo.InvariantCulture) - int.Parse(pulse.Groups[2].Value, CultureInfo.InvariantCulture));
            if (!close) kept.Add(line);
        }
        return [.. kept];
    }

    [GeneratedRegex(@"GLITCH_FILT ([1-9]\d*), (\d+) cycles")]
    private static partial Regex Pulse();

    [Fact(DisplayName = "ESP32-S3: UART1's FIFOs, breaks, baud rate detection, flow control, AT commands, and glitch filter are as on a real Feather")]
    public void FeaturesAsMeasured()
    {
        string[] said = PulsesClearOfTheFilter(FeatherMeasurement.Run("UBOARDSIM_FEATHER_UART_SKETCH", "UartFeatures"));
        string[] measured = PulsesClearOfTheFilter(FeatherMeasurement.Printed("s3_uart", "measured_feather_esp32s3_tft.txt"));
        Assert.Equal(measured.Length, said.Length);
        string section = "";
        for (int n = 0; measured.Length > n; ++n)
        {
            string line = measured[n];
            if (!line.StartsWith(' ')) section = line;
            // Enabled together with FORCE_XON, a real UART sends a second XON (GAPS.md S3-14).
            if (section.StartsWith("Software flow control for the receiver", StringComparison.Ordinal)) continue;
            // A pulse that ends within a turn of the CPU of the first data bit's sample.
            if (line.StartsWith("  received:", StringComparison.Ordinal) && (measured[n - 1].Contains(", 120 cycles") || measured[n - 1].Contains("GLITCH_FILT 0, 20 cycles"))) continue;
            // The program sees the first edge at any point of the bit, for the baud rate generator runs freely.
            if (line.Contains(": -0.0 ", StringComparison.Ordinal)) AssertClose(line, said[n], 2.5);
            else if ("Baud rate detection" == section) AssertClose(line, said[n], line.Contains("1000000 baud", StringComparison.Ordinal) ? 17 : 1);
            else if (line.Contains("found after", StringComparison.Ordinal)) AssertClose(line, said[n], 20);
            else Assert.Equal(line, said[n]);
        }
    }

    static double[] LastEdges(string line)
    {
        double[] at = [.. Number().Matches(line).Select(match => Math.Abs(double.Parse(match.Value, CultureInfo.InvariantCulture))).TakeLast(3)];
        return [.. at.Select(time => at[^1] - time)];
    }

    // The shortest low, in CPU cycles, that began a frame.
    static int StartLength(string line) => int.Parse(line.Split(' ')[^2], CultureInfo.InvariantCulture);

    [Fact(DisplayName = "ESP32-S3: UART1 sends one XON, keeps RXFIFO_FULL until it is cleared, and samples a bit's middle, as on a real Feather")]
    public void DetailsAsMeasured()
    {
        List<string> said = FeatherMeasurement.Run("UBOARDSIM_FEATHER_UART_DETAILS_SKETCH", "UartDetails");
        string[] measured = FeatherMeasurement.Printed("s3_uart", "measured_details_feather_esp32s3_tft.txt");
        Assert.Equal(measured.Length, said.Count);
        for (int n = 0; measured.Length > n; ++n)
        {
            if (measured[n].Contains(": -0.0 ", StringComparison.Ordinal))
            {
                // The program begins to look at some point of the frame, so its last edges are compared, by their distance.
                var (wanted, had) = (LastEdges(measured[n]), LastEdges(said[n]));
                Assert.All(wanted.Zip(had), pair => Assert.InRange(pair.Second, pair.First - 0.6, pair.First + 0.6));
            }
            else if (measured[n].Contains("CLKDIV", StringComparison.Ordinal)) AssertClose(measured[n], said[n], 60);
            // The first number after the bit's length is that of the shortest pulse the program made.
            else if (measured[n].Contains(" fff ", StringComparison.Ordinal)) Assert.InRange(StartLength(said[n]), StartLength(measured[n]) - 60, StartLength(measured[n]) + 60);
            else Assert.Equal(measured[n], said[n]);
        }
    }
}
