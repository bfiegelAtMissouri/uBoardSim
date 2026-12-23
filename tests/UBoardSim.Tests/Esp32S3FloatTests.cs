// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Tests;

/// <summary>An ESP32-S3's floating point unit against what a Feather ESP32-S3 TFT printed (tools/measurements/s3_float): each
/// instruction's result and FSR's flags. Skipped unless UBOARDSIM_ESP32S3_ROM_ELF names the mask ROM and
/// UBOARDSIM_FEATHER_FLOAT_SKETCH and UBOARDSIM_FEATHER_FLOAT_MORE_SKETCH the folder's sketches.</summary>
public class Esp32S3FloatTests
{
    static void Same(string variable, string first, string file)
    {
        List<string> said = FeatherMeasurement.Run(variable, first);
        string[] printed = FeatherMeasurement.Printed("s3_float", file);
        Assert.Equal(printed.Length, said.Count);
        for (int n = 0; printed.Length > n; ++n) Assert.Equal(printed[n], said[n]);
    }

    [Fact(DisplayName = "ESP32-S3: every floating point instruction gives a real Feather's results and flags for special operands, in each rounding mode, and over the approximations' tables")]
    public void InstructionsAsMeasured() => Same("UBOARDSIM_FEATHER_FLOAT_SKETCH", "S3Float", "measured_feather_esp32s3_tft.txt");

    [Fact(DisplayName = "ESP32-S3: DIVN.S's scaling, NaN operands of the multiply-adds, and the library's division and square root in each rounding mode are as on a real Feather")]
    public void SequencesAsMeasured() => Same("UBOARDSIM_FEATHER_FLOAT_MORE_SKETCH", "S3Float2", "measured_more_feather_esp32s3_tft.txt");
}
