// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.RiscV;

/// <summary>
/// The memory and devices the core reads and writes, at physical addresses. A bus that refuses an access (nothing at
/// the address, a read-only region, or a width the device does not take) throws <see cref="RiscVBusException"/>; the
/// core turns that into the instruction, load, or store/AMO access fault exception.
/// </summary>
public interface IRiscVBus
{
    byte Read8(uint address);
    ushort Read16(uint address);
    uint Read32(uint address);
    void Write8(uint address, byte value);
    void Write16(uint address, ushort value);
    void Write32(uint address, uint value);

    /// <summary>The 16-bit parcel of an instruction at <paramref name="address"/> (a 32-bit instruction is two
    /// parcels, the first holding bits 0 to 15).</summary>
    ushort Fetch16(uint address) => Read16(address);

    /// <summary>
    /// The memory that holds the code at <paramref name="address"/>, for the core to fetch from directly: the array,
    /// the offset in it of <paramref name="start"/>, and the address range [<paramref name="start"/>,
    /// <paramref name="end"/>) it covers. The core keeps using the range until <see cref="RiscVCpu.InvalidateCode"/>
    /// tells it the mapping changed. False if the bus has no such region; the core then calls <see cref="Fetch16"/>.
    /// </summary>
    bool TryMapCode(uint address, out byte[] memory, out int offset, out uint start, out uint end)
    {
        memory = [];
        offset = 0;
        start = end = 0;
        return false;
    }
}

/// <summary>Thrown by a bus for an access it refuses.</summary>
public sealed class RiscVBusException(uint address, bool write = false)
    : Exception($"Bus refused the {(write ? "write to" : "read of")} 0x{address:X8}")
{
    public uint Address { get; } = address;

    /// <summary>True for a store or an AMO.</summary>
    public bool Write { get; } = write;

    /// <summary>True when memory protection stopped the access before it reached the bus.</summary>
    public bool Protection { get; init; }
}

/// <summary>
/// CSRs that a chip adds to the core, such as the ESP32-C3's performance counter and GPIO CSRs or Hazard3's interrupt
/// controller CSRs. The core asks these before its own CSRs, so a chip can also replace a standard CSR. The core checks
/// the privilege level and the read-only rule from the CSR number before calling them.
/// </summary>
public interface IRiscVCustomCsrs
{
    /// <summary>True if CSR <paramref name="number"/> exists here.</summary>
    bool Implements(int number);

    /// <summary>
    /// The value a CSR instruction reads from CSR <paramref name="number"/>. <paramref name="operand"/> is the
    /// instruction's source value (rs1 or the immediate), or 0 for an instruction that does not write, for CSRs whose
    /// read depends on it (as Hazard3's interrupt array windows do).
    /// </summary>
    uint Read(int number, uint operand);

    /// <summary>Writes CSR <paramref name="number"/>, after <see cref="Read(int, uint)"/> for the same instruction.
    /// </summary>
    void Write(int number, uint value);

    /// <summary>As <see cref="Read(int, uint)"/>, for a CSR whose read also depends on the kind of instruction.</summary>
    uint Read(int number, uint operand, RiscVCsrOperation operation) => Read(number, operand);

    /// <summary>As <see cref="Write(int, uint)"/>, for a CSR whose write also depends on the instruction's source value
    /// and kind: <paramref name="value"/> is the result (for CSRRS, the old value with the bits set).</summary>
    void Write(int number, uint value, uint operand, RiscVCsrOperation operation) => Write(number, value);

    /// <summary>The core entered the trap handler for <paramref name="cause"/> (mcause's value).</summary>
    void TrapEntered(uint cause) { }

    /// <summary>The core executed MRET.</summary>
    void TrapReturned() { }
}

/// <summary>The kinds of CSR instruction, with the register and the immediate form of each.</summary>
public enum RiscVCsrOperation
{
    /// <summary>CSRRW and CSRRWI.</summary>
    Write = 1,

    /// <summary>CSRRS and CSRRSI.</summary>
    Set = 2,

    /// <summary>CSRRC and CSRRCI.</summary>
    Clear = 3,
}
