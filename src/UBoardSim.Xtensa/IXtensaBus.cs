// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Xtensa;

/// <summary>
/// The memory and devices the core reads and writes. Addresses are the core's virtual addresses, which on the ESP32-S3
/// equal the physical addresses. A bus that refuses an access (nothing at the address, a read-only region, or a width
/// the device does not take) throws <see cref="XtensaBusException"/>; the core turns that into the InstructionFetchError,
/// LoadProhibited, or StoreProhibited exception, as esp32sim does.
/// </summary>
public interface IXtensaBus
{
    byte Read8(uint address);
    ushort Read16(uint address);
    uint Read32(uint address);
    void Write8(uint address, byte value);
    void Write16(uint address, ushort value);
    void Write32(uint address, uint value);

    /// <summary>Throws for an address where the core cannot exchange a word in one access (S32C1I).</summary>
    void CheckExchange(uint address)
    {
    }

    /// <summary>The 4 bytes at <paramref name="address"/>, the first in bits 0 to 7 (an instruction is 2, 3, or 4 of
    /// them).</summary>
    uint Fetch(uint address);

    /// <summary>
    /// The memory that holds the code at <paramref name="address"/>, for the core to fetch from directly: the array,
    /// the offset in it of <paramref name="start"/>, and the address range [<paramref name="start"/>,
    /// <paramref name="end"/>) it covers. The core keeps using the range until <see cref="InvalidateCode"/> tells it
    /// the mapping changed. False if the bus has no such region; the core then calls <see cref="Fetch"/>.
    /// </summary>
    bool TryMapCode(uint address, out byte[] memory, out int offset, out uint start, out uint end)
    {
        memory = [];
        offset = 0;
        start = end = 0;
        return false;
    }

    /// <summary>
    /// The memory at <paramref name="address"/> for the core to load from and, if <paramref name="writable"/>, store to
    /// directly, as <see cref="TryMapCode"/> gives code. False for a device's registers, or a bus that has to see each access.
    /// </summary>
    bool TryMapData(uint address, out byte[] memory, out int offset, out uint start, out uint end, out bool writable)
    {
        memory = [];
        offset = 0;
        start = end = 0;
        writable = false;
        return false;
    }
}

/// <summary>What stops a core between two instructions: something outside changed what its next one may do, such as an
/// interrupt line.</summary>
public sealed class XtensaAttention
{
    public bool Wanted = true;
}

/// <summary>Thrown by a bus for an access it refuses.</summary>
public sealed class XtensaBusException(uint address, bool write = false)
    : Exception($"Bus refused the {(write ? "write to" : "read of")} 0x{address:X8}")
{
    public uint Address { get; } = address;

    /// <summary>True for a store.</summary>
    public bool Write { get; } = write;

    /// <summary>For an instruction fetch: the bus raises an interrupt, and the core takes no exception for the fetch.</summary>
    public bool Interrupts { get; init; }

    /// <summary>The exception's cause (EXCCAUSE), or null for the cause of an address that the core may not reach.</summary>
    public int? Cause { get; init; }

    /// <summary>The number of the core's own watchpoint that the access reached, if one stopped it.</summary>
    public int? Watchpoint { get; init; }
}
