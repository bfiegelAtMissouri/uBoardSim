// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), sections "Memory
// Programming" (fuse bytes, lock bits, signature bytes, and the boot size configuration) and "Electrical
// Characteristics" (BODLEVEL fuse coding); ATmega640/1280/1281/2560/2561 datasheet (Atmel document 2549Q), sections
// "Boot Loader Support" (boot size configuration) and "Memory Programming" (fuse bytes and signature bytes); ATtiny25/
// 45/85 datasheet (Atmel document 2586Q), section "Memory Programming" (fuse bytes and signature bytes).

namespace UBoardSim.Core.Peripherals;

/// <summary>
/// A chip's fuse bytes, lock bits, signature, and boot loader section sizes. A fuse or lock bit is programmed when it
/// is 0. The defaults are an ATmega328P with an Arduino Uno's fuses (low 0xFF, high 0xDE, extended 0xFD), except that
/// BOOTRST is unprogrammed (high 0xDF): no boot loader is loaded, so the program starts at address 0. The lock bits
/// default to unprogrammed (0xFF). <see cref="Atmega2560"/> gives an ATmega2560 with an Arduino Mega 2560's fuses.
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

    /// <summary>
    /// The second calibration byte, at signature row address 3 on the parts that have one (the ATtiny25/45/85's for
    /// the oscillator at 6.4 MHz, the ATtiny2313A/4313's for the oscillator at 4 MHz). 0x80 stands in for it.
    /// </summary>
    public byte SecondCalibration { get; init; } = 0x80;

    /// <summary>The flash size in words: 0x4000 (32 KB) on the ATmega328P.</summary>
    public int FlashWords { get; init; } = 0x4000;

    /// <summary>The boot loader section size in words for BOOTSZ1:0 = 11, 10, 01, and 00; empty for a part without a
    /// boot loader section (the ATtiny25/45/85).</summary>
    public IReadOnlyList<int> BootSizes { get; init; } = [256, 512, 1024, 2048];

    /// <summary>True when BODLEVEL2:0 are in the high fuse (the ATtiny chips) rather than in the extended fuse.</summary>
    public bool BodLevelInHighFuse { get; init; }

    /// <summary>The position of BODLEVEL0: bit 0, or bit 1 in the ATtiny2313A/4313's high fuse.</summary>
    public int BodLevelShift { get; init; }

    /// <summary>True when BOOTSZ1:0 and BOOTRST are extended fuse bits 2:0 (the ATmega88PA and ATmega168PA) rather
    /// than high fuse bits 2:0.</summary>
    public bool BootFusesInExtended { get; init; }

    /// <summary>
    /// The ATmega48PA, ATmega88PA, or ATmega168PA (<paramref name="flashBytes"/> 4096, 8192, or 16384), with the fuses
    /// of the ATmega328P chip's defaults moved to where these parts keep them: low 0xFF, high 0xDD (BODLEVEL2:0 = 101,
    /// 2.7 V), and extended 0xF9 (BOOTRST unprogrammed, BOOTSZ1:0 = 00) or 0xFF on the ATmega48PA, which has no boot
    /// loader section. The boot loader section is 128 to 1024 words. The signatures are 0x1E 0x92 0x0A, 0x1E 0x93
    /// 0x0F, and 0x1E 0x94 0x0B.
    /// </summary>
    public static AvrFuses AtmegaX8(int flashBytes) => new()
    {
        Low = 0xFF,
        High = 0xDD,
        Extended = 4096 == flashBytes ? (byte)0xFF : (byte)0xF9,
        Signature = flashBytes switch
        {
            4096 => [0x1E, 0x92, 0x0A],
            8192 => [0x1E, 0x93, 0x0F],
            _ => [0x1E, 0x94, 0x0B],
        },
        FlashWords = flashBytes / 2,
        BootSizes = 4096 == flashBytes ? [] : [128, 256, 512, 1024],
        BodLevelInHighFuse = true,
        BootFusesInExtended = true,
    };

    /// <summary>
    /// An ATtiny with <paramref name="flashBytes"/> of flash and the signature bytes <paramref name="signature"/>, with
    /// low fuse <paramref name="low"/> (0xE2, or 0xE4 on the ATtiny2313A/4313: the 8 MHz internal oscillator, CKDIV8
    /// unprogrammed) and the factory high and extended fuses (0xDF and 0xFF: the brown-out detector disabled).
    /// BODLEVEL2:0 are in the high fuse, from bit <paramref name="bodLevelShift"/>, and RSTDISBL is high fuse bit
    /// <paramref name="resetDisableBit"/>.
    /// </summary>
    public static AvrFuses Attiny(int flashBytes, IReadOnlyList<byte> signature, byte low = 0xE2,
        int bodLevelShift = 0, int resetDisableBit = 7, int debugWireBit = 6) => new()
    {
        Low = low,
        ResetDisableBit = resetDisableBit,
        DebugWireBit = debugWireBit,
        BodLevelShift = bodLevelShift,
        High = 0xDF,
        Extended = 0xFF,
        Signature = signature,
        FlashWords = flashBytes / 2,
        BootSizes = [],
        BodLevelInHighFuse = true,
    };

    /// <summary>An ATmega328P's fuses as programmed at the factory (low 0x62: the 8 MHz internal oscillator divided by
    /// 8).</summary>
    public static AvrFuses Factory => new() { Low = 0x62, High = 0xD9, Extended = 0xFF };

    /// <summary>
    /// An ATmega2560 with an Arduino Mega 2560's fuses (low 0xFF, high 0xD8, extended 0xFD), except that BOOTRST is
    /// unprogrammed (high 0xD9), so the program starts at address 0. JTAGEN is unprogrammed. The signature is 0x1E,
    /// 0x98, 0x01; the flash is 0x20000 words (256 KB); the boot loader section is 512 to 4096 words.
    /// </summary>
    public static AvrFuses Atmega2560 => new()
    {
        Low = 0xFF,
        High = 0xD9,
        Extended = 0xFD,
        Signature = [0x1E, 0x98, 0x01],
        ResetDisableBit = -1,
        DebugWireBit = -1,
        FlashWords = 0x20000,
        BootSizes = [512, 1024, 2048, 4096],
    };

    /// <summary>An ATmega2560's fuses as programmed at the factory (low 0x62: the 8 MHz internal oscillator divided by
    /// 8; high 0x99: JTAGEN programmed and a 4096-word boot loader section).</summary>
    public static AvrFuses Atmega2560Factory => Atmega2560 with { Low = 0x62, High = 0x99, Extended = 0xFF };

    /// <summary>
    /// The brown-out trigger level VBOT that BODLEVEL2:0 selects (typical values), or null when the BOD is disabled
    /// (111) or the setting is reserved.
    /// </summary>
    public double? BrownOutVolts => (((BodLevelInHighFuse ? High : Extended) >> BodLevelShift) & 0x07) switch
    {
        0b110 => 1.8,
        0b101 => 2.7,
        0b100 => 4.3,
        _ => null,
    };

    /// <summary>The boot loader section size in words that BOOTSZ1:0 selects: on the ATmega328P 256 (11), 512, 1024, or
    /// 2048 (00).</summary>
    public int BootSizeWords => 0 == BootSizes.Count ? 0 : BootSizes[3 - ((BootFuses >> 1) & 0x03)];

    /// <summary>The fuse byte with BOOTSZ1:0 and BOOTRST.</summary>
    private byte BootFuses => BootFusesInExtended ? Extended : High;

    /// <summary>The word address where the boot loader section starts, at the end of the flash: on the ATmega328P
    /// 0x3F00 to 0x3800.</summary>
    public int BootStartWord => FlashWords - BootSizeWords;

    /// <summary>True when the JTAGEN fuse (high fuse bit 6) is programmed, on parts with a JTAG interface (the
    /// ATmega2560); the ATmega328P has no JTAG interface, and its bit 6 is DWEN, which is not modeled.</summary>
    public bool JtagEnabled => 0 == (High & 0x40);

    /// <summary>The high fuse bit of RSTDISBL: 7, or 0 on the ATtiny2313A/4313; -1 on a chip without one (the
    /// ATmega2560).</summary>
    public int ResetDisableBit { get; init; } = 7;

    /// <summary>True when RSTDISBL is programmed: the RESET pin is a port pin, and external reset does not work.</summary>
    public bool ResetDisabled => 0 <= ResetDisableBit && 0 == (High & (1 << ResetDisableBit));

    /// <summary>The position of DWEN in the high fuse: bit 6, or bit 7 on the ATtiny2313A/4313; -1 on a part without
    /// debugWIRE (the ATmega2560, whose bit 6 is JTAGEN).</summary>
    public int DebugWireBit { get; init; } = 6;

    /// <summary>True when DWEN is programmed and RSTDISBL is not: RESET is the debugWIRE line, an open-drain pin with
    /// its pull-up on, which neither resets the chip nor works as a port pin.</summary>
    public bool DebugWireEnabled =>
        0 <= DebugWireBit && 0 == (High & (1 << DebugWireBit)) && !ResetDisabled;

    /// <summary>True when WDTON (high fuse bit 4 on every supported chip) is programmed: the watchdog is always on, in
    /// system reset mode.</summary>
    public bool WatchdogAlwaysOn => 0 == (High & 0x10);

    /// <summary>True when BOOTRST is programmed: reset starts the program at the boot loader section.</summary>
    public bool BootReset => 0 != BootSizes.Count && 0 == (BootFuses & 0x01);

    /// <summary>The boot lock bits BLB02:01, the protection of the application section (3 = none).</summary>
    public int ApplicationLockMode => (Lock >> 2) & 0x03;

    /// <summary>The boot lock bits BLB12:11, the protection of the boot loader section (3 = none).</summary>
    public int BootLockMode => (Lock >> 4) & 0x03;
}
