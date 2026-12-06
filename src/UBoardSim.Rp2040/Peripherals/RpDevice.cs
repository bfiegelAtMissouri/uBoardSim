// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>
/// A peripheral's registers, by offset within its 4 KB block (the bus has removed the atomic-alias bits). Reads and
/// writes are 32 bits wide.
/// </summary>
public interface IRpDevice
{
    uint Read(uint offset);
    void Write(uint offset, uint value);
}

/// <summary>Registers that hold what is written, with reset values.</summary>
public sealed class RegisterMemory : IRpDevice
{
    readonly Dictionary<uint, uint> values = [];

    public RegisterMemory(params (uint Offset, uint Value)[] resetValues)
    {
        foreach (var (offset, value) in resetValues) values[offset] = value;
    }

    public uint Read(uint offset) => values.GetValueOrDefault(offset);

    public void Write(uint offset, uint value) => values[offset] = value;

    public uint this[uint offset]
    {
        get => Read(offset);
        set => Write(offset, value);
    }
}
