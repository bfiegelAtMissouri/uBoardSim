// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Seeed Studio wiki, "Getting Started with Seeed Studio XIAO ESP32C6" (pin map, BOOT button, user LED, RF
// switch, flash size).

using UBoardSim.Components;
using UBoardSim.Esp32.C6;

namespace UBoardSim.Esp32.Boards;

/// <summary>
/// The Seeed Studio XIAO ESP32C6: an ESP32-C6 with 4 MB of flash, a BOOT button on GPIO9, a RESET button, and a user
/// LED on GPIO15 (Seeed's page does not say whether it lights on a low or a high level). The header pins D0 to D10 are
/// GPIO0, 1, 2, 21, 22, 23, 16, 17, 19, 20, and 18 (D4 SDA, D5 SCL, D6 TX, D7 RX, D8 SCK, D9 MISO, D10 MOSI; D0 to D2
/// are also LP_GPIO0 to 2), as Seeed's pin map gives them. GPIO3 powers the RF switch and GPIO14 selects the antenna;
/// no radio waves are modeled, so they are plain GPIOs here. Seeed's page does not say how the USB-C port is wired; it
/// is taken to reach the USB Serial/JTAG controller, as on the XIAO ESP32C3 (not checked against the schematic).
/// </summary>
public sealed class XiaoEsp32C6 : Esp32C6Board
{
    public const int FlashSize = 4 << 20;

    /// <summary>The user LED's GPIO.</summary>
    public const int UserLed = 15;

    /// <summary>The GPIO of each header pin D0 to D10.</summary>
    public static readonly int[] HeaderPins = [0, 1, 2, 21, 22, 23, 16, 17, 19, 20, 18];

    /// <param name="romElf">The ESP32-C6 mask ROM.</param>
    /// <param name="mac">The MAC address in eFuse; null for the chip's default.</param>
    public XiaoEsp32C6(byte[] romElf, byte[]? mac = null)
        : base(romElf, FlashSize, HeaderPins.Select((gpio, index) => ($"D{index}", gpio)), mac)
    {
    }

    /// <summary>Header pin D<paramref name="number"/> (0 to 10).</summary>
    public IDigitalPin GetPin(int number) => Pins[number];
}
