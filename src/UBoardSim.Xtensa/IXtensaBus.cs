// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Xtensa;

/// <summary>
/// The memory and devices the core reads and writes. Addresses are the core's virtual addresses, which on the ESP32-S3
/// equal the physical addresses. A bus that has nothing at an address throws <see cref="XtensaBusException"/>; the core
/// turns that into the InstructionFetchError, LoadStoreError, or (for a store) LoadStoreError exception.
/// </summary>
public interface IXtensaBus
{
    byte Read8(uint address);
    ushort Read16(uint address);
    uint Read32(uint address);
    void Write8(uint address, byte value);
    void Write16(uint address, ushort value);
    void Write32(uint address, uint value);

    /// <summary>The 4 bytes at <paramref name="address"/>, the first in bits 0 to 7 (an instruction is 2, 3, or 4 of
    /// them).</summary>
    uint Fetch(uint address);
}

/// <summary>Thrown by a bus for an access to an address where nothing responds.</summary>
public sealed class XtensaBusException(uint address) : Exception($"No memory or device at 0x{address:X8}")
{
    public uint Address { get; } = address;
}
