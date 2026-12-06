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
    readonly Dictionary<uint, RegisterSpec> specs = [];
    readonly Dictionary<uint, uint> values = [];

    public RegisterBlock(RegisterSpec[] table)
    {
        foreach (var spec in table) specs[spec.Offset] = spec;
        Reset();
    }

    public void Reset()
    {
        foreach (var spec in specs.Values) values[spec.Offset] = spec.Reset;
    }

    /// <summary>The register's value, read and written without the write masks (for the peripheral itself).</summary>
    public uint this[uint offset]
    {
        get => values.GetValueOrDefault(offset);
        set
        {
            if (specs.ContainsKey(offset)) values[offset] = value;
        }
    }

    public uint Read(uint offset) => values.GetValueOrDefault(offset);

    public void Write(uint offset, uint value)
    {
        if (!specs.TryGetValue(offset, out var spec)) return;
        uint current = values[offset];
        current = (current & ~spec.Writable) | (value & spec.Writable);
        current &= ~(value & spec.WriteOneClears);
        values[offset] = current;
    }
}

/// <summary>
/// A peripheral that sees the atomic aliases itself rather than as a read and a write: one whose writes carry a
/// password, which an atomic set or clear must carry too. <paramref name="alias"/> is 0 for a normal write, 1 XOR,
/// 2 set, 3 clear.
/// </summary>
public interface IRpAtomicDevice : IRpDevice
{
    void WriteAtomic(uint offset, uint value, int alias);
}
