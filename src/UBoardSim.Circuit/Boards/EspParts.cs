// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32.Boards;

namespace UBoardSim.Circuit.Boards;

/// <summary>The part types of the ESP32 boards a design can hold.</summary>
public static class EspParts
{
    /// <summary>The Seeed Studio XIAO ESP32C3.</summary>
    public const string XiaoEsp32C3 = "seeed-xiao-esp32c3";

    /// <summary>The Adafruit Feather ESP32-S3 TFT.</summary>
    public const string FeatherS3Tft = "adafruit-feather-esp32s3-tft";

    /// <summary>The Adafruit Feather ESP32-S3 Reverse TFT.</summary>
    public const string FeatherS3ReverseTft = "adafruit-feather-esp32s3-reverse-tft";

    /// <summary>Whether <paramref name="type"/> is an ESP32 board.</summary>
    public static bool IsEsp(string type) => XiaoEsp32C3 == type || null != FeatherLayout(type);

    /// <summary>The Feather a part type is, or null for another part.</summary>
    public static FeatherLayout? FeatherLayout(string type) => type switch
    {
        FeatherS3Tft => Esp32.Boards.FeatherLayout.Tft,
        FeatherS3ReverseTft => Esp32.Boards.FeatherLayout.ReverseTft,
        _ => null,
    };

    /// <summary>The pins of an ESP32 board that its USB cable powers, and their voltages: the regulator's 3.3 V, the
    /// cable's 5 V, and ground.</summary>
    public static IReadOnlyList<(string Pin, double Volts)> Supplies(string type) => null != FeatherLayout(type)
        ? [("3V", 3.3), ("3V_2", 3.3), ("USB", 5.0), ("GND", 0.0)]
        : [("3V3", 3.3), ("5V", 5.0), ("GND", 0.0)];
}
