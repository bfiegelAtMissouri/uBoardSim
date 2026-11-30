// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp-periph/src/efuse.rs, system.rs, regi2c.rs; esp32s3/src/periph.rs), Copyright (c) 2026
// Joakim Eriksson, Alice, and Mattia Fiumara, MIT License.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>The eFuse block, read back as a chip with the given MAC address, wafer version v0.2, and block version 1.
/// Programming and reading complete at once.</summary>
public sealed class Efuse : IEspDevice
{
    public readonly RegRam Ram = new();

    public Efuse(byte[] mac)
    {
        Ram.Set(0x44, (uint)(mac[2] << 24 | mac[3] << 16 | mac[4] << 8 | mac[5]));
        Ram.Set(0x48, (uint)(mac[0] << 8 | mac[1]) | (2u << 18));
        Ram.Set(0x6C, 1);
        Ram.Set(0x1CC, 0x8C);
        Ram.Set(0x1D0, 0);
    }

    public uint Read(uint offset) => Ram.Read(offset);

    public WriteEffect Write(uint offset, uint value)
    {
        if (0x1D4 != offset) Ram.Set(offset, value);
        return WriteEffect.None;
    }
}

/// <summary>The SYSTEM registers, including the four CPU-to-CPU software interrupt latches at 0x30 to 0x3C, which are
/// interrupt sources.</summary>
public sealed class SystemRegisters : IEspDevice
{
    public readonly RegRam Ram = new();
    const uint SoftwareInterruptOffset = 0x30;
    uint softwareInterrupts;

    public SystemRegisters()
    {
        Ram.Set(0x60, 0x000A_8001);
        Ram.Set(0x18, 0xFFFF_FFFF);
        Ram.Set(0x1C, 0xFFFF_FFFF);
    }

    static int? SoftwareBit(uint offset) =>
        SoftwareInterruptOffset <= offset && SoftwareInterruptOffset + 16 > offset ? (int)((offset - SoftwareInterruptOffset) / 4) : null;

    public uint Read(uint offset)
    {
        if (SoftwareBit(offset) is int bit) return (softwareInterrupts >> bit) & 1;
        return 0xFFC == offset ? 0x0210_1220u : Ram.Read(offset);
    }

    public WriteEffect Write(uint offset, uint value)
    {
        if (SoftwareBit(offset) is int bit)
        {
            if (0 != (value & 1)) softwareInterrupts |= 1u << bit;
            else softwareInterrupts &= ~(1u << bit);
        }
        Ram.Set(offset, value);
        return WriteEffect.None;
    }

    public ulong InterruptSources => softwareInterrupts & 0xF;

    /// <summary>SYSTEM_CORE_1_CONTROL_0: core 1's clock enable, reset, and run-stall bits.</summary>
    public (bool Clock, bool Reset, bool Stall) Core1Control
    {
        get
        {
            uint v = Ram.Read(0);
            return (0 != (v & 2), 0 != (v & 4), 0 != (v & 1));
        }
    }
}

/// <summary>EXTMEM, the cache controller: every operation reads as done at once. (The MMU table is in the bus.)
/// </summary>
public sealed class Extmem : IEspDevice
{
    public readonly RegRam Ram = new();

    public uint Read(uint offset)
    {
        uint v = Ram.Read(offset);
        return offset switch
        {
            0x28 => v | (1u << 3),
            0x88 => v | (1u << 1),
            0x40 or 0x94 => v | (1u << 1),
            0x4C or 0xA0 => v | (1u << 3),
            0x34 => v | (1u << 1),
            0x150 or 0x154 => 0 != (v & 1) ? v | (1u << 2) : v & ~(1u << 2),
            0x1C or 0x7C => v | (1u << 2),
            0x130 => 0x1001,
            0x3FC => 0x0210_1070,
            _ => v,
        };
    }

    public WriteEffect Write(uint offset, uint value) => Ram.Write(offset, value);
}

/// <summary>The WDEV (radio) block: only its random number register is modeled (xorshift64).</summary>
public sealed class Wdev : IEspDevice
{
    readonly RegRam ram = new();
    ulong state = 0x9E37_79B9_7F4A_7C15;

    public uint Read(uint offset)
    {
        if (0x7C != offset) return ram.Read(offset);
        ulong x = state;
        x ^= x << 13;
        x ^= x >> 7;
        x ^= x << 17;
        state = x;
        return (uint)(x >> 16);
    }

    public WriteEffect Write(uint offset, uint value) => ram.Write(offset, value);
}

/// <summary>I2C_MST, the master of the analog "regi2c" bus (PLL and ADC trim registers). Bits 23 to 16 of the control
/// word carry data, bit 24 selects a write, and bit 25 is busy. The analog handshakes at 0x40 to 0x5C read as done.
/// </summary>
public sealed class I2cMaster : IEspDevice
{
    readonly RegRam ram = new();
    readonly Dictionary<uint, byte> analog = [];

    public uint Read(uint offset)
    {
        if (0 == offset)
        {
            uint control = ram.Read(0);
            if (0 != (control & (1u << 24))) return control & ~(1u << 25);
            byte data = analog.GetValueOrDefault(control & 0xFFFF);
            return (control & ~(0xFFu << 16) & ~(1u << 25)) | ((uint)data << 16);
        }
        if (0x40 <= offset && 0x5C >= offset) return (ram.Read(offset) & 0x3FFF_FFFF) | (7u << 24);
        return ram.Read(offset);
    }

    public WriteEffect Write(uint offset, uint value)
    {
        if (0 == offset && 0 != (value & (1u << 24))) analog[value & 0xFFFF] = (byte)(value >> 16);
        return ram.Write(offset, value);
    }
}

/// <summary>The one register of the RF front end (FE) block that the WiFi library polls, at +0x174: bit 16 reads as
/// done.</summary>
public sealed class FrontEnd : IEspDevice
{
    uint word;

    public uint Read(uint offset) => word | (1u << 16);

    public WriteEffect Write(uint offset, uint value)
    {
        word = value;
        return WriteEffect.None;
    }
}

/// <summary>The interrupt matrix: for each core, the CPU interrupt number each of the 99 sources is routed to, and the
/// status registers of the live sources.</summary>
public sealed class InterruptMatrix : IEspDevice
{
    public const int Sources = 99;
    public readonly uint[][] Map = [Enumerable.Repeat(6u, Sources).ToArray(), Enumerable.Repeat(6u, Sources).ToArray()];
    readonly RegRam ram = new();
    public uint[] Status = new uint[4];

    public uint Read(uint offset)
    {
        int core = 0x800 <= offset ? 1 : 0;
        uint o = 0x800 <= offset ? offset - 0x800 : offset;
        int index = (int)(o >> 2);
        if (Sources > index) return Map[core][index];
        return o switch
        {
            0x18C => Status[0],
            0x190 => Status[1],
            0x194 => Status[2],
            0x198 => Status[3],
            0x7FC => 0x0200_7210,
            _ => ram.Read(offset),
        };
    }

    public WriteEffect Write(uint offset, uint value)
    {
        int core = 0x800 <= offset ? 1 : 0;
        uint o = 0x800 <= offset ? offset - 0x800 : offset;
        int index = (int)(o >> 2);
        if (Sources > index) Map[core][index] = value & 0x1F;
        else ram.Set(offset, value);
        return WriteEffect.InterruptMap;
    }
}
