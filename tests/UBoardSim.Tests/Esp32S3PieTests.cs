// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Tests;

/// <summary>An ESP32-S3's Processor Instruction Extensions against what a Feather ESP32-S3 TFT printed
/// (tools/measurements/s3_pie): the registers and memory each instruction changes. Skipped unless UBOARDSIM_ESP32S3_ROM_ELF
/// names the mask ROM and UBOARDSIM_FEATHER_PIE_SKETCH and UBOARDSIM_FEATHER_PIE_MORE_SKETCH the folder's sketches.</summary>
public class Esp32S3PieTests
{
    static void Same(string variable, string first, string file)
    {
        List<string> said = FeatherMeasurement.Run(variable, first);
        string[] printed = FeatherMeasurement.Printed("s3_pie", file);
        Assert.Equal(printed.Length, said.Count);
        for (int n = 0; printed.Length > n; ++n) Assert.Equal(printed[n], said[n]);
    }

    [Fact(DisplayName = "ESP32-S3: every vector instruction changes registers and memory as on a real Feather, for random operands and addresses")]
    public void InstructionsAsMeasured() => Same("UBOARDSIM_FEATHER_PIE_SKETCH", "S3Pie", "measured_feather_esp32s3_tft.txt");

    [Fact(DisplayName = "ESP32-S3: the vector instructions' shifts by every amount, rounding, bit reversal widths, and coinciding registers are as on a real Feather")]
    public void ShiftsAndCoincidencesAsMeasured() => Same("UBOARDSIM_FEATHER_PIE_MORE_SKETCH", "S3PieMore", "measured_more_feather_esp32s3_tft.txt");
}
