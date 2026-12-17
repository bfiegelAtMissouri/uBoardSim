// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Circuit.Boards;

/// <summary>The part types of the ESP32 boards a design can hold.</summary>
public static class EspParts
{
    /// <summary>The Seeed Studio XIAO ESP32C3.</summary>
    public const string XiaoEsp32C3 = "seeed-xiao-esp32c3";

    /// <summary>Whether <paramref name="type"/> is an ESP32 board.</summary>
    public static bool IsEsp(string type) => XiaoEsp32C3 == type;
}
