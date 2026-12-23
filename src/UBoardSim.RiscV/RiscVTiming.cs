// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Hazard3 documentation, "Instruction Cycle Counts" (doc/sections/instruction_timings.adoc in the Hazard3
// repository), for the Hazard3 values.

namespace UBoardSim.RiscV;

/// <summary>
/// The cycles each kind of instruction takes on a core, assuming memory with no wait states. The core adds them to
/// <see cref="RiscVCpu.Cycles"/> and to mcycle. A 16-bit instruction takes the cycles of the 32-bit instruction it
/// expands to.
/// </summary>
public sealed record RiscVTiming
{
    /// <summary>An instruction with no other entry here: the arithmetic, logic, shift, and bit manipulation
    /// instructions, LUI, AUIPC, WFI, and the CSR instructions.</summary>
    public int Basic { get; init; } = 1;

    /// <summary>A load (LB, LH, LW, LBU, LHU, LR.W).</summary>
    public int Load { get; init; } = 1;

    /// <summary>Added to the instruction after a load when that instruction reads the loaded register as a source other
    /// than the data of a store.</summary>
    public int LoadUseStall { get; init; }

    /// <summary>Whether a store of the value just loaded stalls too.</summary>
    public bool StoresWaitForLoads { get; init; }

    /// <summary>A store (SB, SH, SW, SC.W).</summary>
    public int Store { get; init; } = 1;

    /// <summary>A conditional branch that is not taken.</summary>
    public int BranchNotTaken { get; init; } = 1;

    /// <summary>A conditional branch that is taken.</summary>
    public int BranchTaken { get; init; } = 2;

    /// <summary>
    /// True for a core that predicts the last taken backward branch as taken, as Hazard3 does: a correctly predicted
    /// branch takes <see cref="BranchNotTaken"/> cycles, and a mispredicted one <see cref="BranchTaken"/>.
    /// </summary>
    public bool PredictsBackwardBranches { get; init; }

    /// <summary>JAL and JALR.</summary>
    public int Jump { get; init; } = 2;

    /// <summary>MRET.</summary>
    public int TrapReturn { get; init; } = 2;

    /// <summary>FENCE and FENCE.I.</summary>
    public int Fence { get; init; } = 1;

    /// <summary>A CSR instruction on mstatus.</summary>
    public int StatusRegister { get; init; } = 1;

    /// <summary>Added when a jump or taken branch reaches a 32-bit instruction that is not 4-byte aligned.</summary>
    public int MisalignedTargetPenalty { get; init; }

    /// <summary>MUL.</summary>
    public int Multiply { get; init; } = 1;

    /// <summary>MULH, MULHSU, and MULHU.</summary>
    public int MultiplyHigh { get; init; } = 1;

    /// <summary>Whether each bit of the divisor, from its highest one down, takes a cycle off <see cref="Divide"/> and
    /// <see cref="DivideSigned"/>. A negative divisor has one bit more than its magnitude.</summary>
    public bool DividesByDivisorLength { get; init; }

    /// <summary>DIVU and REMU, and DIV and REM when both operands are not negative.</summary>
    public int Divide { get; init; } = 18;

    /// <summary>DIV and REM when an operand is negative.</summary>
    public int DivideSigned { get; init; } = 18;

    /// <summary>An AMO instruction.</summary>
    public int AtomicMemoryOperation { get; init; } = 2;

    /// <summary>Entering a trap for an exception (including ECALL and EBREAK) or an interrupt.</summary>
    public int TrapEntry { get; init; } = 3;

    /// <summary>CM.PUSH and CM.POP take this plus one per register in the list.</summary>
    public int PushPopBase { get; init; } = 1;

    /// <summary>CM.POPRET takes this plus one per register (but at least 4).</summary>
    public int PopReturnBase { get; init; } = 2;

    /// <summary>CM.POPRETZ takes this plus one per register.</summary>
    public int PopReturnZeroBase { get; init; } = 3;

    /// <summary>CM.MVSA01 and CM.MVA01S.</summary>
    public int DoubleMove { get; init; } = 2;

    /// <summary>
    /// The Hazard3 core as configured for the RP2350, from Hazard3's instruction cycle count table: one cycle for most
    /// instructions and for loads and stores, one stall cycle when the next instruction uses a load's result, 2 cycles
    /// for jumps and mispredicted branches, 1 for correctly predicted branches, 1 more when the target is a 32-bit
    /// instruction that is not 4-byte aligned, 1 for MUL and MULH, 18 for division (19 with sign correction), 4 for
    /// AMOs, 3 for ECALL and EBREAK, and the Zcmp counts of the table. The table does not list interrupt entry or MRET:
    /// interrupt entry is assumed to take the 3 cycles of ECALL, and MRET the 2 of a jump. The table does not say which
    /// operands need sign correction: a negative operand is assumed to. The RP2350's configuration options are assumed
    /// to be those the table assumes (unverified).
    /// </summary>
    public static RiscVTiming Hazard3 { get; } = new()
    {
        LoadUseStall = 1,
        PredictsBackwardBranches = true,
        MisalignedTargetPenalty = 1,
        DivideSigned = 19,
        AtomicMemoryOperation = 4,
    };

    /// <summary>
    /// The ESP32-C3's core as measured on a XIAO ESP32C3 with the cycle counter, from internal memory
    /// (tools/measurements/c3_cycles): 1 cycle for most instructions, MUL among them, 5 for MULH and its like, 35 for a division
    /// less the bits of its divisor, 2 for a jump, 3 for a taken branch, 1 more when either goes to a 32-bit instruction that is not
    /// 4-byte aligned, 1 stall when the next instruction uses a load's result, 4 for a fence and for mstatus, 4 to enter
    /// a trap, and 5 to leave it. Not modeled: the fraction of a cycle that some loads and stores wait because the
    /// core fetches from the same memory. The chip has no AMOs.
    /// </summary>
    public static RiscVTiming Esp32C3 { get; } = new()
    {
        LoadUseStall = 1,
        StoresWaitForLoads = true,
        BranchTaken = 3,
        MisalignedTargetPenalty = 1,
        MultiplyHigh = 5,
        Divide = 35,
        DivideSigned = 35,
        DividesByDivisorLength = true,
        Fence = 4,
        StatusRegister = 4,
        TrapEntry = 4,
        TrapReturn = 5,
    };

    /// <summary>
    /// Estimates for a core whose manual gives no instruction timing, such as the ESP32-C6's (its Technical Reference
    /// Manual does not list cycle counts): one cycle per instruction, 2 for loads, taken branches,
    /// and jumps, 18 for division, 2 for AMOs, and 3 for trap entry. None of these is measured.
    /// </summary>
    public static RiscVTiming Estimated { get; } = new()
    {
        Load = 2,
    };
}
