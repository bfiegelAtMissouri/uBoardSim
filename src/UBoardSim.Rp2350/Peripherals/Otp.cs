// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, chapter 13 (OTP); pico-sdk src/rp2350/hardware_regs (otp.h, otp_data.h).

using UBoardSim.Rp2040.Peripherals;

namespace UBoardSim.Rp2350.Peripherals;

/// <summary>
/// The one-time-programmable memory: 4096 rows of 24 bits, blank (zero) unless a test or the board programs them
/// with <see cref="Program"/>. A blank chip has no secure boot, no debug restrictions, and the boot ROM's defaults.
/// Software reads a row's 16 data bits through OTP_DATA (two rows a word, with error correction taken as always
/// succeeding) or all 24 bits through OTP_DATA_RAW (one row a word); the guarded windows read the same. The control
/// registers report the critical flags from rows CRIT0 and CRIT1 (each bit set if set in at least three of the eight
/// copies, the majority the boot ROM also uses). Programming through the SBPI interface is not modeled: software
/// writes do not change the rows.
/// </summary>
public sealed class Otp : IRpDevice
{
    public const int Rows = 4096;
    const int Crit0Row = 0x38, Crit1Row = 0x40;
    readonly uint[] rows = new uint[Rows];
    readonly RegisterBlock registers = new(RegisterTables.Otp);
    uint archselStatus;

    /// <summary>Sets a row's 24 bits (as the factory or a programmer would).</summary>
    public void Program(int row, uint value) => rows[row] = value & 0xFF_FFFF;

    public uint Row(int row) => rows[row];

    /// <summary>Restores the control registers and latches the architecture ARCHSEL selected.</summary>
    public void ChipReset()
    {
        archselStatus = registers[0x158] & 1;
        registers.Reset();
    }

    /// <summary>An 8-copy critical flag row: each bit set if set in at least 3 copies.</summary>
    uint Critical(int row)
    {
        uint result = 0;
        for (int bit = 0; 24 > bit; ++bit)
        {
            int count = 0;
            for (int copy = 0; 8 > copy; ++copy)
                if (0 != (rows[row + copy] & (1u << bit))) ++count;
            if (3 <= count) result |= 1u << bit;
        }
        return result;
    }

    public uint Read(uint offset) => offset switch
    {
        0x148 => (Critical(Crit0Row) & 3) << 16 | (Critical(Crit1Row) & 0x7F),
        0x15C => archselStatus,
        _ => registers.Read(offset),
    };

    public void Write(uint offset, uint value) => registers.Write(offset, value);

    /// <summary>A read of OTP_DATA (two rows' 16 data bits a word) at <paramref name="offset"/> from its base.
    /// </summary>
    public uint ReadData(uint offset)
    {
        int row = (int)(offset / 2) & (Rows - 1);
        return (rows[row] & 0xFFFF) | (rows[(row + 1) & (Rows - 1)] & 0xFFFF) << 16;
    }

    /// <summary>A read of OTP_DATA_RAW (one row's 24 bits a word) at <paramref name="offset"/> from its base.</summary>
    public uint ReadRaw(uint offset) => rows[(int)(offset / 4) & (Rows - 1)];
}
