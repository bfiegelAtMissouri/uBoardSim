// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>The eFuse controllers' registers from CLK (0x1C8) to DATE (0x1FC) that are not 0 after power-on: a XIAO ESP32C3's and an ESP32-C6's
/// as read from the chips, and the ESP32-S3's and S2's from ESP-IDF's efuse_reg.h.</summary>
public static class EfuseResetValues
{
    public static readonly (uint Offset, uint Value)[] Esp32S3 =
        [(0x1C8, 0x2), (0x1E8, 0x1_FE1C), (0x1EC, 0x1200_0000), (0x1F4, 0x28_8000), (0x1F8, 0x190), (0x1FC, 0x210_1290)];

    public static readonly (uint Offset, uint Value)[] Esp32S2 =
    [
        (0x1C8, 0x2), (0x1E8, 0x1_FE1C), (0x1EC, 0x1201_0101), (0x1F0, 0xC8_0101), (0x1F4, 0x28_8001), (0x1F8, 0x190), (0x1FC, 0x1908_1100),
    ];

    public static readonly (uint Offset, uint Value)[] Esp32C3 =
        [(0x1C8, 0x2), (0x1E8, 0x1_FE28), (0x1EC, 0x1200_0000), (0x1F0, 0x28_8000), (0x1F4, 0x190), (0x1FC, 0x200_6300)];

    public static readonly (uint Offset, uint Value)[] Esp32C6 =
    [
        (0x1C8, 0x2), (0x1E8, 0x1_FE1C), (0x1EC, 0x1201_0201), (0x1F0, 0x130_0001), (0x1F4, 0xC8_0190), (0x1F8, 0x2000), (0x1FC, 0x220_6300),
    ];
}
