// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C), "FUSES - Configuration and User Fuses".

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>The fuses of a megaAVR 0-series chip, with the values it leaves the factory with where none are given.</summary>
public sealed record XtFuses
{
    /// <summary>The watchdog's CTRLA after a reset.</summary>
    public byte Wdtcfg { get; init; }

    /// <summary>The brown-out detector's CTRLA after a reset, and its level in bits 7 to 5.</summary>
    public byte Bodcfg { get; init; }

    /// <summary>FREQSEL (1 for 16 MHz, 2 for 20 MHz) and OSCLOCK (bit 7).</summary>
    public byte Osccfg { get; init; } = 0x02;

    /// <summary>CRCSRC, RSTPINCFG, and EESAVE.</summary>
    public byte Syscfg0 { get; init; } = 0xE4;

    /// <summary>The start-up time after the power comes on (SUT).</summary>
    public byte Syscfg1 { get; init; } = 0x07;

    /// <summary>The end of the application code section, in blocks of 256 bytes.</summary>
    public byte Append { get; init; }

    /// <summary>The end of the boot section, in blocks of 256 bytes; with 0, all of the flash is the boot section.</summary>
    public byte Bootend { get; init; }

    public byte Lockbit { get; init; } = 0xC5;

    /// <summary>The oscillator's frequency in hertz.</summary>
    public double OscillatorHertz => 1 == (Osccfg & 3) ? 16e6 : 20e6;

    public bool CalibrationLocked => 0 != (Osccfg & 0x80);

    /// <summary>Whether the RESET pin resets the chip, rather than being an I/O pin.</summary>
    public bool ResetPinEnabled => 0 != (Syscfg0 & 0x08);

    /// <summary>The start-up time after the power comes on, in milliseconds.</summary>
    public int StartupMilliseconds => 0 == (Syscfg1 & 7) ? 0 : 1 << (Syscfg1 & 7) - 1;

    /// <summary>The fuse at an offset from the first, as a program reads it.</summary>
    public byte this[int offset] => offset switch
    {
        0 => Wdtcfg,
        1 => Bodcfg,
        2 => Osccfg,
        5 => Syscfg0,
        6 => Syscfg1,
        7 => Append,
        8 => Bootend,
        0x0A => Lockbit,
        _ => 0xFF,
    };
}
