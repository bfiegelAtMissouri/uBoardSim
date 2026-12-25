// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// References: ESP32-S3 Series Datasheet v2.2 (tables 2-1, 2-11, 2-14, 5-2, and 5-3); ESP32-C3 Series Datasheet v2.5 (tables 2-1, 2-9, 2-12, 5-2,
// and 5-3); ESP32-C6 Series Datasheet v1.6 (tables 2-1, 2-13, 2-16, 5-2, and 5-3).

using UBoardSim.Esp32.Firmware;

namespace UBoardSim.Circuit.Boards;

/// <summary>A bare ESP32 as a virtual DIP: its package's pins, and which of them a design must supply. The variants without flash inside.
/// </summary>
/// <param name="Type">The part type.</param>
/// <param name="Name">The chip's name.</param>
/// <param name="Millimeters">The side of its QFN.</param>
/// <param name="Pins">The package's pins from pin 1 on, by the data sheet's names; a name's second pin ends in _2.</param>
/// <param name="Enable">The pin that is high to run the chip and low to reset it.</param>
/// <param name="FlashSource">The supply pin that VDD_SPI comes from, and the resistance between them.</param>
/// <param name="UsbMinus">The USB pins.</param>
/// <param name="Boot">The strapping pin that a BOOT button pulls low.</param>
/// <param name="NamedGpios">The GPIOs of the pins whose names do not say them.</param>
public sealed record BareEspChip(string Type, string Name, EspChip Kind, int Millimeters, IReadOnlyList<string> Pins, string Enable,
    (string Pin, double Ohms) FlashSource, string UsbMinus, string UsbPlus, string Boot, IReadOnlyDictionary<string, int> NamedGpios)
{
    /// <summary>The part types.</summary>
    public const string S3Type = "esp32-s3-virtual-dip", C3Type = "esp32-c3-virtual-dip", C6Type = "esp32-c6-virtual-dip";

    /// <summary>The pin that supplies the flash.</summary>
    public const string FlashSupply = "VDD_SPI";

    /// <summary>The crystal's pins.</summary>
    public const string CrystalIn = "XTAL_P", CrystalOut = "XTAL_N";

    /// <summary>The pins that need 3.0 to 3.6 V.</summary>
    public IReadOnlyList<string> Supplies { get; } =
        [.. Pins.Where(pin => pin.StartsWith("VDD", StringComparison.Ordinal) && FlashSupply != pin)];

    /// <summary>The GPIO of a pin, or null for a supply, the crystal, the antenna, or the enable pin.</summary>
    public int? Gpio(string pin) => NamedGpios.TryGetValue(pin, out int gpio) ? gpio
        : pin.StartsWith("GPIO", StringComparison.Ordinal) ? int.Parse(pin.AsSpan(4), System.Globalization.CultureInfo.InvariantCulture) : null;

    public static readonly BareEspChip Esp32S3 = new(S3Type, "ESP32-S3", EspChip.Esp32S3, 7,
        [
            "LNA_IN", "VDD3P3", "VDD3P3_2", "CHIP_PU", "GPIO0", "GPIO1", "GPIO2", "GPIO3", "GPIO4", "GPIO5", "GPIO6", "GPIO7", "GPIO8", "GPIO9",
            "GPIO10", "GPIO11", "GPIO12", "GPIO13", "GPIO14", "VDD3P3_RTC", "XTAL_32K_P", "XTAL_32K_N", "GPIO17", "GPIO18", "GPIO19", "GPIO20",
            "GPIO21", "SPICS1",
            "VDD_SPI", "SPIHD", "SPIWP", "SPICS0", "SPICLK", "SPIQ", "SPID", "SPICLK_N", "SPICLK_P", "GPIO33", "GPIO34", "GPIO35", "GPIO36", "GPIO37",
            "GPIO38", "MTCK", "MTDO", "VDD3P3_CPU", "MTDI", "MTMS", "U0TXD", "U0RXD", "GPIO45", "GPIO46", "XTAL_N", "XTAL_P", "VDDA", "VDDA_2",
        ],
        "CHIP_PU", ("VDD3P3_RTC", 14), "GPIO19", "GPIO20", "GPIO0", new Dictionary<string, int>
        {
            ["XTAL_32K_P"] = 15, ["XTAL_32K_N"] = 16, ["SPICS1"] = 26, ["SPICLK_P"] = 47, ["SPICLK_N"] = 48, ["MTCK"] = 39, ["MTDO"] = 40,
            ["MTDI"] = 41, ["MTMS"] = 42, ["U0TXD"] = 43, ["U0RXD"] = 44,
        });

    public static readonly BareEspChip Esp32C3 = new(C3Type, "ESP32-C3", EspChip.Esp32C3, 5,
        [
            "LNA_IN", "VDD3P3", "VDD3P3_2", "XTAL_32K_P", "XTAL_32K_N", "GPIO2", "CHIP_EN", "GPIO3", "MTMS", "MTDI", "VDD3P3_RTC", "MTCK", "MTDO",
            "GPIO8", "GPIO9", "GPIO10",
            "VDD3P3_CPU", "VDD_SPI", "SPIHD", "SPIWP", "SPICS0", "SPICLK", "SPID", "SPIQ", "GPIO18", "GPIO19", "U0RXD", "U0TXD", "XTAL_N", "XTAL_P",
            "VDDA", "VDDA_2",
        ],
        "CHIP_EN", ("VDD3P3_CPU", 7.5), "GPIO18", "GPIO19", "GPIO9", new Dictionary<string, int>
        {
            ["XTAL_32K_P"] = 0, ["XTAL_32K_N"] = 1, ["MTMS"] = 4, ["MTDI"] = 5, ["MTCK"] = 6, ["MTDO"] = 7, ["U0RXD"] = 20, ["U0TXD"] = 21,
        });

    public static readonly BareEspChip Esp32C6 = new(C6Type, "ESP32-C6", EspChip.Esp32C6, 5,
        [
            "ANT", "VDDA3P3", "VDDA3P3_2", "CHIP_PU", "VDDPST1", "XTAL_32K_P", "XTAL_32K_N", "GPIO2", "GPIO3", "MTMS", "MTDI", "MTCK", "MTDO", "GPIO8",
            "GPIO9", "GPIO10", "GPIO11", "GPIO12", "GPIO13", "SPICS0",
            "SPIQ", "SPIWP", "VDD_SPI", "SPIHD", "SPICLK", "SPID", "GPIO15", "VDDPST2", "U0TXD", "U0RXD", "SDIO_CMD", "SDIO_CLK", "SDIO_DATA0",
            "SDIO_DATA1", "SDIO_DATA2", "SDIO_DATA3", "VDDA1", "XTAL_N", "XTAL_P", "VDDA2",
        ],
        "CHIP_PU", ("VDDPST2", 3), "GPIO12", "GPIO13", "GPIO9", new Dictionary<string, int>
        {
            ["XTAL_32K_P"] = 0, ["XTAL_32K_N"] = 1, ["MTMS"] = 4, ["MTDI"] = 5, ["MTCK"] = 6, ["MTDO"] = 7, ["U0TXD"] = 16, ["U0RXD"] = 17,
            ["SDIO_CMD"] = 18, ["SDIO_CLK"] = 19, ["SDIO_DATA0"] = 20, ["SDIO_DATA1"] = 21, ["SDIO_DATA2"] = 22, ["SDIO_DATA3"] = 23,
        });

    public static readonly IReadOnlyList<BareEspChip> All = [Esp32S3, Esp32C3, Esp32C6];

    /// <summary>The bare chip that a part type is, or null for another part.</summary>
    public static BareEspChip? Of(string type) => All.FirstOrDefault(chip => type == chip.Type);
}
