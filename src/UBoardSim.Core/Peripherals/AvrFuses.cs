// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), sections "Memory
// Programming" (fuse bytes, lock bits, signature bytes, and the boot size configuration) and "Electrical
// Characteristics" (BODLEVEL fuse coding).

namespace UBoardSim.Core.Peripherals;

/// <summary>
/// An ATmega328P's fuse bytes, lock bits, and signature. A fuse or lock bit is programmed when it is 0. The defaults
/// are an Arduino Uno's fuses (low 0xFF, high 0xDE, extended 0xFD), except that BOOTRST is unprogrammed (high 0xDF):
/// no boot loader is loaded, so the program starts at address 0. The lock bits default to unprogrammed (0xFF).
/// </summary>
public sealed record AvrFuses
{
    public byte Low { get; init; } = 0xFF;
    public byte High { get; init; } = 0xDF;
    public byte Extended { get; init; } = 0xFD;
    public byte Lock { get; init; } = 0xFF;

    /// <summary>The signature bytes at signature row addresses 0, 2, and 4: an ATmega328P's are 0x1E, 0x95, 0x0F.</summary>
    public IReadOnlyList<byte> Signature { get; init; } = [0x1E, 0x95, 0x0F];

    /// <summary>
    /// The calibration byte of the internal RC oscillator, at signature row address 1. Each chip's own value is set at
    /// the factory; 0x80 stands in for it.
    /// </summary>
    public byte Calibration { get; init; } = 0x80;

    /// <summary>The fuses as programmed at the factory (low 0x62: the 8 MHz internal oscillator divided by 8).</summary>
    public static AvrFuses Factory => new() { Low = 0x62, High = 0xD9, Extended = 0xFF };

    /// <summary>
    /// The brown-out trigger level VBOT that BODLEVEL2:0 selects (typical values), or null when the BOD is disabled
    /// (111) or the setting is reserved.
    /// </summary>
    public double? BrownOutVolts => (Extended & 0x07) switch
    {
        0b110 => 1.8,
        0b101 => 2.7,
        0b100 => 4.3,
        _ => null,
    };

    /// <summary>The boot loader section size in words that BOOTSZ1:0 selects: 2048, 1024, 512, or 256.</summary>
    public int BootSizeWords => ((High >> 1) & 0x03) switch
    {
        0b11 => 256,
        0b10 => 512,
        0b01 => 1024,
        _ => 2048,
    };

    /// <summary>The word address where the boot loader section starts (in 32 KB of flash): 0x3F00 to 0x3800.</summary>
    public int BootStartWord => 0x4000 - BootSizeWords;

    /// <summary>True when BOOTRST is programmed: reset starts the program at the boot loader section.</summary>
    public bool BootReset => 0 == (High & 0x01);

    /// <summary>The boot lock bits BLB02:01, the protection of the application section (3 = none).</summary>
    public int ApplicationLockMode => (Lock >> 2) & 0x03;

    /// <summary>The boot lock bits BLB12:11, the protection of the boot loader section (3 = none).</summary>
    public int BootLockMode => (Lock >> 4) & 0x03;
}
