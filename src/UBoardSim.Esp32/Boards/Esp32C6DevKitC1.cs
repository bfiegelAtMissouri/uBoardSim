// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Espressif, "ESP32-C6-DevKitC-1 v1.2" user guide in espressif/esp-dev-kits (headers J1 and J3, RGB LED,
// buttons, USB ports, modules); ESP32-C6 Technical Reference Manual, version 1.2, section 9.2.2.

namespace UBoardSim.Esp32.Boards;

/// <summary>
/// Espressif's ESP32-C6-DevKitC-1 (v1.2) with an ESP32-C6-WROOM-1 module (8 MB of flash; the N8 variant, which the
/// DORHEA board also carries). Header J1 holds GPIO4, 5, 6, 7, 0, 1, 8, 10, 11, 2, and 3 (pins 3 to 13) and header J3
/// TX (GPIO16), RX (GPIO17), GPIO15, 23, 22, 21, 20, 19, 18, 9, 13, and 12 (pins 2 to 11, 13, and 14), with the power
/// and ground pins between; each header pin here is named for its GPIO, and TX and RX are GPIO16 and GPIO17. GPIO8
/// drives the addressable RGB LED, which is not modeled (the chip's RMT is not modeled either). The user guide calls
/// the Boot button the download button (hold Boot, press Reset) without naming its GPIO; it is taken to pull GPIO9, the
/// boot-mode strapping pin, low. Of the two USB-C ports, the one marked ESP32-C6 is the chip's own USB port
/// (<see cref="Esp32C6.UsbConsole"/>), and the one marked UART goes through a USB-to-UART bridge, taken to reach UART0
/// on TX and RX (<see cref="Esp32C6.Console"/>); the guide does not name the bridge's pins. GPIO12 and GPIO13 are the
/// USB D- and D+ pins; driving them does not disturb the USB console here.
/// </summary>
public sealed class Esp32C6DevKitC1 : Esp32C6Board
{
    public const int FlashSize = 8 << 20;

    /// <summary>The RGB LED's data pin.</summary>
    public const int RgbLed = 8;

    /// <summary>The GPIO header pins of J1, in order (pins 3 to 13).</summary>
    public static readonly int[] HeaderJ1 = [4, 5, 6, 7, 0, 1, 8, 10, 11, 2, 3];

    /// <summary>The GPIO header pins of J3, in order (pins 2 to 11, 13, and 14).</summary>
    public static readonly int[] HeaderJ3 = [16, 17, 15, 23, 22, 21, 20, 19, 18, 9, 13, 12];

    /// <param name="romElf">The ESP32-C6 mask ROM.</param>
    /// <param name="mac">The MAC address in eFuse; null for the chip's default.</param>
    public Esp32C6DevKitC1(byte[] romElf, byte[]? mac = null)
        : base(romElf, FlashSize, HeaderJ1.Concat(HeaderJ3).Select(gpio => (PinName(gpio), gpio)), mac)
    {
    }

    static string PinName(int gpio) => gpio switch
    {
        16 => "TX",
        17 => "RX",
        _ => $"GPIO{gpio}",
    };
}
