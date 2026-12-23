// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The SPI flash chip beside an ESP32: the first two bytes of its JEDEC ID, and how long it is busy with an erase or a
/// page program, in microseconds. The times come from tools/measurements/flash_times. Without times, erases and programs end
/// at once, and so do the SPI memory controller's transactions. A 32 KB erase takes half a 64 KB block's time, and a chip
/// erase every block's (neither measured).
/// </summary>
/// <param name="Manufacturer">The JEDEC ID's first byte.</param>
/// <param name="MemoryType">The JEDEC ID's second byte.</param>
public sealed record FlashChip(byte Manufacturer, byte MemoryType)
{
    /// <summary>A page program's time without any bytes.</summary>
    public double ProgramBase { get; init; }

    /// <summary>What each byte adds to a page program.</summary>
    public double ProgramPerByte { get; init; }

    /// <summary>The time to erase a 4 KB sector that holds anything but 0xFF.</summary>
    public double SectorErase { get; init; }

    /// <summary>The time to erase a 4 KB sector that is erased already.</summary>
    public double BlankSectorErase { get; init; }

    /// <summary>The time to erase a 64 KB block that holds anything but 0xFF.</summary>
    public double BlockErase { get; init; }

    /// <summary>The time to erase a 64 KB block that is erased already.</summary>
    public double BlankBlockErase { get; init; }

    /// <summary>Whether erases, programs, and transactions take time.</summary>
    public bool IsTimed => 0 < SectorErase;

    /// <summary>The flash of the chips and boards whose flash has not been measured.</summary>
    public static readonly FlashChip Untimed = new(0x20, 0x40);

    /// <summary>The flash of a XIAO ESP32C3, which checks whether a sector is blank before it erases it.</summary>
    public static readonly FlashChip XiaoEsp32C3 = new(0x46, 0x40)
    {
        ProgramBase = 2, ProgramPerByte = 0.5, SectorErase = 14_100, BlankSectorErase = 1_690, BlockErase = 76_900, BlankBlockErase = 29_150,
    };

    /// <summary>The flash of an ESP32-C6 development board, which erases a blank sector as slowly as a written one.</summary>
    public static readonly FlashChip Esp32C6Board = new(0x1C, 0x30)
    {
        ProgramBase = 0, ProgramPerByte = 3.4, SectorErase = 24_500, BlankSectorErase = 24_500, BlockErase = 180_200, BlankBlockErase = 180_200,
    };

    /// <summary>The flash of a Feather ESP32-S3 TFT, a chip as the XIAO's.</summary>
    public static readonly FlashChip FeatherEsp32S3 = new(0x46, 0x40)
    {
        ProgramBase = 2, ProgramPerByte = 0.5, SectorErase = 15_500, BlankSectorErase = 1_690, BlockErase = 83_000, BlankBlockErase = 5_000,
    };
}
