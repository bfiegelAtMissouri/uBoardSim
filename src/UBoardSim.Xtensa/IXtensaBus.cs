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

    /// <summary>The 4 bytes at <paramref name="address"/>, the first in bits 0 to 7 (an instruction is 2, 3, or 4 of
    /// them).</summary>
    uint Fetch(uint address);
}

/// <summary>Thrown by a bus for an access it refuses.</summary>
public sealed class XtensaBusException(uint address, bool write = false)
    : Exception($"Bus refused the {(write ? "write to" : "read of")} 0x{address:X8}")
{
    public uint Address { get; } = address;

    /// <summary>True for a store.</summary>
    public bool Write { get; } = write;
}
