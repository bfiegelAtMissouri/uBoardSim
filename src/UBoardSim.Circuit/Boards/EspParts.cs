// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32.Boards;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.Circuit.Boards;

/// <summary>The part types of the ESP32 boards a design can hold.</summary>
public static class EspParts
{
    /// <summary>The Seeed Studio XIAO ESP32C3.</summary>
    public const string XiaoEsp32C3 = "seeed-xiao-esp32c3";

    /// <summary>The Seeed Studio XIAO ESP32C6.</summary>
    public const string XiaoEsp32C6 = "seeed-xiao-esp32c6";

    /// <summary>The Adafruit Feather ESP32-S3 TFT.</summary>
    public const string FeatherS3Tft = "adafruit-feather-esp32s3-tft";

    /// <summary>The Adafruit Feather ESP32-S3 Reverse TFT.</summary>
    public const string FeatherS3ReverseTft = "adafruit-feather-esp32s3-reverse-tft";

    /// <summary>The Arduino Nano ESP32.</summary>
    public const string NanoEsp32 = "arduino-nano-esp32";

    /// <summary>Whether <paramref name="type"/> is an ESP32 board.</summary>
    public static bool IsEsp(string type) => IsXiao(type) || HasEsp32S3(type);

    /// <summary>Whether <paramref name="type"/> is one of the XIAOs, which have the same shape and pin names.</summary>
    public static bool IsXiao(string type) => type is XiaoEsp32C3 or XiaoEsp32C6;

    /// <summary>Whether the board has Wi-Fi and Bluetooth here: the ESP32-C6's are not modeled.</summary>
    public static bool HasRadio(string type) => IsEsp(type) && XiaoEsp32C6 != type;

    /// <summary>The mask ROM of the board's chip.</summary>
    public static FirmwareFile Rom(string type) => type switch
    {
        XiaoEsp32C3 => FirmwareStore.Esp32C3Rom,
        XiaoEsp32C6 => FirmwareStore.Esp32C6Rom,
        _ => FirmwareStore.Esp32S3Rom,
    };

    /// <summary>Whether <paramref name="type"/> is a board with an ESP32-S3, which needs that chip's mask ROM.</summary>
    public static bool HasEsp32S3(string type) => NanoEsp32 == type || null != FeatherLayout(type);

    /// <summary>The Feather a part type is, or null for another part.</summary>
    public static FeatherLayout? FeatherLayout(string type) => type switch
    {
        FeatherS3Tft => Esp32.Boards.FeatherLayout.Tft,
        FeatherS3ReverseTft => Esp32.Boards.FeatherLayout.ReverseTft,
        _ => null,
    };

    /// <summary>The pins of an ESP32 board that its USB cable powers, and their voltages: the regulator's 3.3 V, the
    /// cable's 5 V, and ground; on the Nano ESP32 also VIN, which a Schottky diode feeds from the cable.</summary>
    public static IReadOnlyList<(string Pin, double Volts)> Supplies(string type) => type switch
    {
        NanoEsp32 => [("3V3", 3.3), ("VBUS", 5.0), ("VIN", ArduinoNanoEsp32.UsbPoweredVin), ("GND", 0.0)],
        XiaoEsp32C3 or XiaoEsp32C6 => [("3V3", 3.3), ("5V", 5.0), ("GND", 0.0)],
        _ => [("3V", 3.3), ("3V_2", 3.3), ("USB", 5.0), ("GND", 0.0)],
    };
}
