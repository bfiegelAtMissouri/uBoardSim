// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Rp2040.Peripherals;

namespace UBoardSim.Rp2350.Peripherals;

/// <summary>A register: its offset, reset value, the bits software can write, and the bits a write of 1 clears.
/// </summary>
public readonly record struct RegisterSpec(uint Offset, uint Reset, uint Writable, uint WriteOneClears);

/// <summary>
/// A peripheral's registers as the datasheet lists them (<see cref="RegisterTables"/>): each starts at its reset
/// value, writes change only its writable bits, and a 1 written to a write-one-to-clear bit clears it. Read-only bits
/// keep their reset values unless the peripheral that owns the block sets them (<see cref="this[uint]"/>). Offsets
/// with no register read as 0 and ignore writes. Peripherals with behavior wrap a block and handle their own
/// registers first.
/// </summary>
public sealed class RegisterBlock : IRpDevice
{
    /// <summary>The registers, and their values, at a quarter of their offsets; null where there is none.</summary>
    readonly RegisterSpec?[] specs;
    readonly uint[] values;

    public RegisterBlock(RegisterSpec[] table)
    {
        int words = 0 == table.Length ? 0 : (int)table.Max(spec => spec.Offset) / 4 + 1;
        specs = new RegisterSpec?[words];
        values = new uint[words];
        foreach (var spec in table) specs[spec.Offset / 4] = spec;
        Reset();
    }

    public void Reset()
    {
        foreach (var spec in specs)
            if (spec is { } register) values[register.Offset / 4] = register.Reset;
    }

    /// <summary>The place of a register among <see cref="values"/>, or -1 where there is none.</summary>
    int Place(uint offset) => 0 == (offset & 3) && (uint)specs.Length > offset / 4 && null != specs[offset / 4] ? (int)(offset / 4) : -1;

    /// <summary>The register's value, read and written without the write masks (for the peripheral itself).</summary>
    public uint this[uint offset]
    {
        get => Read(offset);
        set
        {
            if (Place(offset) is >= 0 and int place) values[place] = value;
        }
    }

    // The value where there is no register is always 0.
    public uint Read(uint offset) => 0 == (offset & 3) && (uint)values.Length > offset / 4 ? values[offset / 4] : 0;

    public void Write(uint offset, uint value)
    {
        if (Place(offset) is not (>= 0 and int place)) return;
        var spec = specs[place]!.Value;
        uint current = (values[place] & ~spec.Writable) | (value & spec.Writable);
        values[place] = current & ~(value & spec.WriteOneClears);
    }
}
