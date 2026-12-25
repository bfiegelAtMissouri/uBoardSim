// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Arm;

/// <summary>
/// The memory and devices a core reads and writes, other than its own System Control Space (0xE000E000 to 0xE000EFFF),
/// which the core handles. A bus that refuses an access (nothing at the address, a read-only region, or a width the
/// device does not take) throws <see cref="ArmBusException"/>; the core turns that into a HardFault.
/// </summary>
public interface IArmBus
{
    byte Read8(uint address);
    ushort Read16(uint address);
    uint Read32(uint address);
    void Write8(uint address, byte value);
    void Write16(uint address, ushort value);
    void Write32(uint address, uint value);

    /// <summary>The halfword of an instruction at <paramref name="address"/>.</summary>
    ushort Fetch16(uint address) => Read16(address);

    /// <summary>The cycles a core's data access of <paramref name="size"/> bytes to <paramref name="address"/> waits beyond the access's own cycle
    /// (bus wait states); 0 unless the chip gives some region a slower bus.</summary>
    int AccessWaitCycles(uint address, int size, bool write) => 0;

    /// <summary>The wait states the accesses since the last call added, which the core adds to the instruction's
    /// cycles; the count starts again at 0.</summary>
    int TakeWaitCycles() => 0;

    /// <summary>The core loads from or stores to its own registers, which are not on the chip's bus.</summary>
    void PrivateAccess() { }

    /// <summary>The core's security state and privilege from now on, which a chip's access control filters accesses by.
    /// </summary>
    void SetSecurity(bool nonSecure, bool privileged) { }
}

/// <summary>Thrown by a bus for an access it refuses.</summary>
public sealed class ArmBusException(uint address, bool write = false)
    : Exception($"Bus refused the {(write ? "write to" : "read of")} 0x{address:X8}")
{
    public uint Address { get; } = address;

    /// <summary>True for a store.</summary>
    public bool Write { get; } = write;
}
