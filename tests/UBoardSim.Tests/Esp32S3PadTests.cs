// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text.RegularExpressions;

namespace UBoardSim.Tests;

/// <summary>An ESP32-S3's dedicated GPIO, GPIO matrix, and IO MUX against what a Feather ESP32-S3 TFT printed
/// (tools/measurements/s3_pad_logic). Skipped unless UBOARDSIM_ESP32S3_ROM_ELF names the mask ROM and
/// UBOARDSIM_FEATHER_PADS_SKETCH and UBOARDSIM_FEATHER_SIGNALS_SKETCH the folder's sketches.</summary>
public partial class Esp32S3PadTests
{
    // The signals of SPI2 and SPI3 whose level or enable differs until the controller's first transaction, and signals 1 and 3,
    // which the flash's own activity moves.
    static readonly int[] OtherSignals = [1, 3, 67, 68, 69, 70, 102, 103, 104, 105];

    [Fact(DisplayName = "ESP32-S3: the dedicated GPIO, the matrix's inversions and enables, the IO MUX functions, interrupt enables, pulls, and holds are as on a real Feather")]
    public void PadsAsMeasured()
    {
        List<string> said = FeatherMeasurement.Run("UBOARDSIM_FEATHER_PADS_SKETCH", "S3PadLogic");
        string[] printed = FeatherMeasurement.Printed("s3_pad_logic", "measured_feather_esp32s3_tft.txt");
        Assert.Equal(printed.Length, said.Count);
        for (int n = 0; printed.Length > n; ++n)
        {
            if (SigmaDelta().Match(printed[n]) is { Success: true } real)
            {
                // The modulator's order of bits is not the chip's; its density is.
                Match own = SigmaDelta().Match(said[n]);
                Assert.Equal(real.Groups[1].Value, own.Groups[1].Value);
                Assert.InRange(int.Parse(own.Groups[2].Value), int.Parse(real.Groups[2].Value) - 6, int.Parse(real.Groups[2].Value) + 6);
            }
            else Assert.Equal(WithoutThirdNop().Replace(printed[n], ""), WithoutThirdNop().Replace(said[n], ""));
        }
    }

    [Fact(DisplayName = "ESP32-S3: each output signal with no peripheral in use has a real Feather's level and enable, and each IO MUX function its pin's")]
    public void SignalsAsMeasured()
    {
        List<string> said = FeatherMeasurement.Run("UBOARDSIM_FEATHER_SIGNALS_SKETCH", "S3Signals");
        string[] printed = FeatherMeasurement.Printed("s3_pad_logic", "measured_signals_feather_esp32s3_tft.txt");
        Assert.Equal(printed.Length, said.Count);
        for (int n = 0; printed.Length > n; ++n)
        {
            string name = printed[n].TrimStart().Split(' ')[0];
            if (int.TryParse(name, out int first))
            {
                for (int k = 0; 64 > k; ++k)
                    if (!OtherSignals.Contains((first + k) % 256)) Assert.Equal((first + k, printed[n][4 + k]), (first + k, said[n][4 + k]));
            }
            // SPI2's lines again, and GPIO18's CLK_OUT3, a running clock.
            else if (name is not ("GPIO9" or "GPIO11" or "GPIO14" or "GPIO18" or "GPIO35")) Assert.Equal(printed[n], said[n]);
        }
    }

    [GeneratedRegex(@"^sigma-delta duty (-?\d+): (\d+) of 1024 high")]
    private static partial Regex SigmaDelta();

    // Three instructions after the output, whether the input has followed depends on when the loop's code was fetched.
    [GeneratedRegex(@" 3:\d\d")]
    private static partial Regex WithoutThirdNop();
}
