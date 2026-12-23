// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-C3 Technical Reference Manual, version 1.4, section 1.4 (CSRs) and section 1.5 (interrupt
// controller); ESP32-C6 Technical Reference Manual, version 1.2, section 1.5 (CSRs) and chapter 3 (Low-Power CPU);
// Hazard3 documentation, doc/sections/csr.adoc.

namespace UBoardSim.RiscV;

/// <summary>What differs between the chips that use the RV32 core: extensions, identity CSRs, trap vectors, the CSRs
/// present, and timing.</summary>
public sealed record RiscVCoreConfiguration
{
    /// <summary>The extensions the core implements.</summary>
    public RiscVExtensions Extensions { get; init; } = RiscVExtensions.All;

    /// <summary>The cycles each instruction takes.</summary>
    public RiscVTiming Timing { get; init; } = RiscVTiming.Estimated;

    /// <summary>mvendorid.</summary>
    public uint VendorId { get; init; }

    /// <summary>marchid.</summary>
    public uint ArchitectureId { get; init; }

    /// <summary>mimpid.</summary>
    public uint ImplementationId { get; init; }

    /// <summary>mhartid.</summary>
    public uint HartId { get; init; }

    /// <summary>The PC after reset.</summary>
    public uint ResetVector { get; init; }

    /// <summary>mtvec after reset.</summary>
    public uint ResetTrapVector { get; init; }

    /// <summary>True when mtvec's mode is fixed at vectored (1), as on the ESP32-C3; otherwise mode 0 (direct) and 1
    /// (vectored) can be written, and a write of 2 or 3 keeps the previous mode.</summary>
    public bool VectoredTrapsOnly { get; init; }

    /// <summary>The alignment in bytes of mtvec's base address (a power of 2, at least 4): the low bits of a written
    /// base are cleared. The ESP32-C3's is 256.</summary>
    public uint TrapVectorAlignment { get; init; } = 4;

    /// <summary>True when the core has the mie and mip CSRs. Without them (the ESP32-C3, whose interrupt controller
    /// enables, prioritizes, and masks interrupts outside the core), every interrupt line the chip raises is
    /// enabled.</summary>
    public bool InterruptCsrs { get; init; } = true;

    /// <summary>The bits of mie and mip that exist (interrupt causes 0 to 31). By default the machine software (3),
    /// timer (7), and external (11) interrupts and the platform interrupts 16 to 31.</summary>
    public uint ImplementedInterrupts { get; init; } = 0xFFFF_0888;

    /// <summary>True when the core has mcycle, minstret, their high halves, mcountinhibit, the hardware performance
    /// monitor CSRs (which read 0), and the unprivileged cycle and instret CSRs.</summary>
    public bool Counters { get; init; } = true;

    /// <summary>The number of PMP regions whose pmpcfg and pmpaddr CSRs exist (0, 4, 8, 12, or 16). The registers keep
    /// what is written; accesses are not checked against them.</summary>
    public int PmpRegions { get; init; }

    /// <summary>True when the core performs misaligned loads and stores (as byte accesses on the bus) instead of
    /// raising the load or store/AMO address misaligned exception. LR.W, SC.W, and AMOs are always required to be
    /// aligned.</summary>
    public bool MisalignedAccesses { get; init; }

    /// <summary>True when mtval always reads 0, as on Hazard3.</summary>
    public bool TrapValueReadsZero { get; init; }

    /// <summary>True when mtvec's mode takes bit 0 of what is written (bit 1 reads 0), as on Hazard3, rather than
    /// keeping its value when 2 or 3 is written.</summary>
    public bool TrapVectorModeIsOneBit { get; init; }

    /// <summary>The bits of mcause that exist.</summary>
    public uint CauseMask { get; init; } = uint.MaxValue;

    /// <summary>The bits of mcounteren that exist, in a core with counters.</summary>
    public uint CounterEnableMask { get; init; } = 0x5;

    /// <summary>mcountinhibit after reset.</summary>
    public uint ResetCounterInhibit { get; init; }

    /// <summary>mstatus.MPP after reset, in a core with user mode.</summary>
    public RiscVPrivilege ResetPreviousPrivilege { get; init; } = RiscVPrivilege.User;

    /// <summary>True when a write of 1 or 2 to mstatus.MPP gives the nearer of user (0) and machine mode (3), as on
    /// Hazard3; otherwise 1 gives machine mode and 2 user mode.</summary>
    public bool PreviousPrivilegeRoundsToNearest { get; init; }

    /// <summary>True when mstatus.MIE holds back interrupts in user mode too, where the privileged specification has
    /// them always enabled there: the RP2350's erratum E7.</summary>
    public bool InterruptEnableGatesUserMode { get; init; }

    /// <summary>True when a CM.POPRET of two or more registers whose last load the bus refuses gives mepc the return address in
    /// place of its own: the RP2350's erratum E31.</summary>
    public bool PopReturnFaultsAtReturnAddress { get; init; }

    /// <summary>True when ECALL and EBREAK count in minstret, as on Hazard3 (x_except_counts_as_retire in its
    /// source).</summary>
    public bool TrapInstructionsRetire { get; init; }

    /// <summary>The value misa reads, or null for the value built from <see cref="Extensions"/> (MXL 1 and the
    /// letters A, C, I, M, and U).</summary>
    public uint? Misa { get; init; }

    /// <summary>
    /// The ESP32-C3's core, from its Technical Reference Manual (version 1.4): RV32IMC with user mode; mvendorid
    /// 0x612, marchid 0x80000001, mimpid 1 (Registers 1.1 to 1.3); misa 0x40101104 (Register 1.6); mtvec vectored only,
    /// with its base aligned to 256 bytes (Register 1.7); no mie, mip, or standard counter CSRs (section 1.4.1, which
    /// does not list them); and 16 PMP regions (section 1.2). The manual lists no misaligned load or store cause
    /// (Register 1.10), so the core is assumed to perform misaligned accesses (unverified). The manual does not state
    /// the reset vector; 0x40000000 is the entry point of Espressif's ROM ELF files for the chip (esp-rom-elfs), where
    /// the ROM's _start jumps to its reset code. Instruction timing is <see cref="RiscVTiming.Esp32C3"/>, measured on a
    /// XIAO ESP32C3; the performance counter CSRs at 0x7E0 to 0x7E2 read the same at 0x800 to 0x802, as on that board.
    /// </summary>
    public static RiscVCoreConfiguration Esp32C3 { get; } = new()
    {
        Extensions = RiscVExtensions.Esp32C3,
        Timing = RiscVTiming.Esp32C3,
        VendorId = 0x612,
        ArchitectureId = 0x8000_0001,
        ImplementationId = 1,
        ResetVector = 0x4000_0000,
        ResetTrapVector = 1,
        VectoredTrapsOnly = true,
        TrapVectorAlignment = 256,
        InterruptCsrs = false,
        ImplementedInterrupts = 0xFFFF_FFFE,
        Counters = false,
        PmpRegions = 16,
        MisalignedAccesses = true,
        Misa = 0x4010_1104,
    };

    /// <summary>
    /// The ESP32-C6's high-performance core, from its Technical Reference Manual (version 1.2): RV32IMAC with user
    /// mode; mvendorid 0x612, marchid 0x80000002, mimpid 2 (Registers 1.1 to 1.3); misa 0x40101105 (Register 1.6);
    /// mtvec vectored only, with its base aligned to 256 bytes (Register 1.9); mie and mip for all 32 interrupts
    /// (Registers 1.8 and 1.14: the CLINT's 0, 3, 4, and 7 and the 28 external interrupts); no standard counter CSRs
    /// (section 1.5.1 does not list them); and 16 PMP regions (section 1.2). The manual lists the misaligned store or
    /// AMO cause and no misaligned load cause (Register 1.12); an ESP32-C6 board performs misaligned loads and
    /// stores, and mcycle is an illegal instruction there (tools/measurements/c6_cycles). The manual does not state the reset vector; 0x40000000 is the entry point of Espressif's ROM ELF file for the chip
    /// (esp-rom-elfs). Instruction timing is <see cref="RiscVTiming.Esp32C6"/>, measured on the board.
    /// </summary>
    public static RiscVCoreConfiguration Esp32C6 { get; } = new()
    {
        Timing = RiscVTiming.Esp32C6,
        Extensions = RiscVExtensions.Esp32C6,
        VendorId = 0x612,
        ArchitectureId = 0x8000_0002,
        ImplementationId = 2,
        ResetVector = 0x4000_0000,
        ResetTrapVector = 1,
        VectoredTrapsOnly = true,
        TrapVectorAlignment = 256,
        ImplementedInterrupts = 0xFFFF_FFFF,
        Counters = false,
        PmpRegions = 16,
        MisalignedAccesses = true,
        Misa = 0x4010_1105,
    };

    /// <summary>
    /// The ESP32-C6's low-power core, from its Technical Reference Manual (version 1.2, chapter 3): RV32IMAC without
    /// user mode; mhartid 1 (Register 3.1); misa 0x40001105 (Register 3.3); mtvec vectored only, with its base aligned
    /// to 256 bytes and reset to 0x50000000, and the reset vector 0x50000080 (Register 3.5 and section 3.3); mie and
    /// mip with the one interrupt 30 (Registers 3.4 and 3.10); and mcycle, minstret, and mcountinhibit (section 3.2.1).
    /// The manual lists no PMP and no mvendorid, marchid, or mimpid, which read 0 here (unverified), and the hardware
    /// performance counters 3 to 12, which read 0. Misaligned loads and stores are assumed to be performed, as on the
    /// HP core (unverified). Instruction timing is estimated.
    /// </summary>
    public static RiscVCoreConfiguration Esp32C6Lp { get; } = new()
    {
        Extensions = RiscVExtensions.Esp32C6Lp,
        HartId = 1,
        ResetVector = 0x5000_0080,
        ResetTrapVector = 0x5000_0001,
        VectoredTrapsOnly = true,
        TrapVectorAlignment = 256,
        ImplementedInterrupts = 1u << 30,
        Counters = true,
        MisalignedAccesses = true,
        Misa = 0x4000_1105,
    };

    /// <summary>
    /// A Hazard3 core as on the RP2350, from Hazard3's documentation: marchid 0x1B (Hazard3's registered architecture
    /// ID), misa with the X bit set for its custom extensions, mtval reading 0, the machine software, timer, and
    /// external interrupts only (bits 16 to 31 of mie are reserved), misaligned loads and stores raising exceptions,
    /// and Hazard3's cycle counts. The other values are the RP2350 Datasheet's (sections 3.8.8 and 3.8.9) and those of
    /// Hazard3's source at release v1.0-rc1, which mimpid 0x86FC4E3F names: mvendorid 0x493, mtvec 0x7FFC at reset, the
    /// counters inhibited at reset, and a reset into the boot ROM's RISC-V entry point at 0x7DFC (section 5.1). A core
    /// needs a <see cref="Hazard3Csrs"/> as its <see cref="RiscVCpu.CustomCsrs"/> for its interrupts, its PMP, and its
    /// triggers.
    /// </summary>
    public static RiscVCoreConfiguration Hazard3 { get; } = new()
    {
        Extensions = RiscVExtensions.Hazard3,
        Timing = RiscVTiming.Hazard3,
        VendorId = 0x493,
        ArchitectureId = 0x1B,
        ImplementationId = 0x86FC_4E3F,
        ResetVector = 0x7DFC,
        ResetTrapVector = 0x7FFC,
        TrapVectorModeIsOneBit = true,
        ImplementedInterrupts = 0x888,
        CauseMask = 0x8000_000F,
        CounterEnableMask = 0x7,
        ResetCounterInhibit = 0x5,
        ResetPreviousPrivilege = RiscVPrivilege.Machine,
        PreviousPrivilegeRoundsToNearest = true,
        InterruptEnableGatesUserMode = true,
        PopReturnFaultsAtReturnAddress = true,
        TrapInstructionsRetire = true,
        TrapValueReadsZero = true,
        Misa = 0x4090_1105,
    };
}
