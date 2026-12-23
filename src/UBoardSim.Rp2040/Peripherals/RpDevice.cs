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

/// <summary>
/// A device whose register reads mostly change nothing. The bus recomputes the interrupt lines after a read only when
/// <see cref="ReadHasEffects"/> says the read can change the device (popping a FIFO, clearing a flag).
/// </summary>
public interface IRpReadEffects
{
    bool ReadHasEffects(uint offset);
}

/// <summary>
/// A peripheral that sees the atomic aliases itself rather than as a read and a write: one whose writes carry a
/// password, which an atomic set or clear must carry too, or whose write-one-to-clear registers software clears through
/// the clear alias. <paramref name="alias"/> is 0 for a normal write, 1 XOR, 2 set, 3 clear.
/// </summary>
public interface IRpAtomicDevice : IRpDevice
{
    void WriteAtomic(uint offset, uint value, int alias);
}

/// <summary>
/// A peripheral that takes byte and halfword writes as such, rather than as the word the bus replicates them into:
/// <paramref name="size"/> is 1 or 2, and <paramref name="value"/> the byte or halfword at
/// <paramref name="offset"/>, which may be unaligned within the word.
/// </summary>
public interface IRpNarrowWriteDevice : IRpDevice
{
    void WriteNarrow(uint offset, uint value, int size);
}

/// <summary>
/// A peripheral of the RP2350 that decides itself which accesses reach which of its registers, by their security level: 3 for
/// Secure and privileged, 2 for Secure and unprivileged, 1 for Non-secure and privileged, and 0 for Non-secure and
/// unprivileged.
/// </summary>
public interface ISecurityLevelDevice : IRpDevice
{
    /// <summary>Whether an access of the level ends in a bus error.</summary>
    bool Refuses(uint offset, int level, bool write);

    uint Read(uint offset, int level);

    /// <summary>A write, with the alias as for <see cref="IRpAtomicDevice"/>.</summary>
    void WriteAtomic(uint offset, uint value, int alias, int level);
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
