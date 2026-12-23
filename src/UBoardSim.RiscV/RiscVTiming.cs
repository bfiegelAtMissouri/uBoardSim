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

    /// <summary>WFI, and H3.BLOCK, before any wait.</summary>
    public int WaitForInterrupt { get; init; } = 1;

    /// <summary>A load (LB, LH, LW, LBU, LHU, LR.W).</summary>
    public int Load { get; init; } = 1;

    /// <summary>Added to the instruction after a load when that instruction reads the loaded register as a source other
    /// than the data of a store.</summary>
    public int LoadUseStall { get; init; }

    /// <summary>Whether a store of the value just loaded stalls too.</summary>
    public bool StoresWaitForLoads { get; init; }

    /// <summary>Added to <see cref="LoadUseStall"/> when a load or store takes its address from the loaded register.</summary>
    public int LoadAddressStall { get; init; }

    /// <summary>Added to a load or store that is not aligned to its size.</summary>
    public int MisalignedAccess { get; init; }

    /// <summary>LR.W, or null for a <see cref="Load"/>'s time. With a value, the instruction after it never stalls.</summary>
    public int? LoadReserved { get; init; }

    /// <summary>SC.W, or null for a <see cref="Store"/>'s time.</summary>
    public int? StoreConditional { get; init; }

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

    /// <summary>True for a core that expects every backward branch to be taken and every forward branch not to be: a branch that
    /// does as expected takes <see cref="BranchNotTaken"/> cycles, and any other <see cref="BranchTaken"/>. A backward branch
    /// takes one more right after a backward branch or a remembered jump that went as predicted.</summary>
    public bool PredictsByDirection { get; init; }

    /// <summary>How many JAL instructions the core remembers, the first of them forgotten first: one that it remembers takes 1
    /// cycle, or 2 right after a backward branch or a remembered jump that went as predicted.</summary>
    public int RememberedJumps { get; init; }

    /// <summary>JAL.</summary>
    public int Jump { get; init; } = 2;

    /// <summary>JALR, or null for a <see cref="Jump"/>'s time.</summary>
    public int? JumpRegister { get; init; }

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
    /// operands need sign correction: a negative operand is assumed to. The RP2350 Datasheet gives the same table for its
    /// cores (section 3.8.7), with MRET at 2 and WFI at 2 or more. Not modeled: the cycle between two of LR.W, SC.W, and
    /// the AMOs in a row, and the branch predictor staying out of a loop of one aligned 16-bit instruction and its branch.
    /// </summary>
    public static RiscVTiming Hazard3 { get; } = new()
    {
        WaitForInterrupt = 2,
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
    /// The ESP32-C6's high-performance core as measured on an ESP32-C6 board with the cycle counter, from internal memory
    /// (tools/measurements/c6_cycles): 1 cycle for most instructions, MUL among them, 2 for MULH and its like, 10 for a division
    /// of any operands, 2 for JAL and 1 for one of the last four, 3 for JALR, 3 for a branch that is not taken backward or is taken
    /// forward and 1 for any other, 1 more for a prediction right after another, 1 more when a jump or branch goes to a 32-bit instruction that is not 4-byte aligned, 1 stall when the next instruction
    /// uses a load's result and 2 when it takes its address from it, 1 more for a misaligned load or store, 5 for a fence, 4 for mstatus, 3 each for LR.W and SC.W, 6 for
    /// an AMO, 5 to enter a trap, and 6 to leave it. Not modeled: the cycle more that a backward branch takes until the core has seen
    /// it once or twice, or after many others, and the fraction of a cycle that some loads and stores wait because the core fetches from the same memory.
    /// </summary>
    public static RiscVTiming Esp32C6 { get; } = new()
    {
        LoadUseStall = 1,
        LoadAddressStall = 1,
        MisalignedAccess = 1,
        StoresWaitForLoads = true,
        LoadReserved = 3,
        StoreConditional = 3,
        BranchTaken = 3,
        PredictsByDirection = true,
        RememberedJumps = 4,
        JumpRegister = 3,
        MisalignedTargetPenalty = 1,
        MultiplyHigh = 2,
        Divide = 10,
        DivideSigned = 10,
        AtomicMemoryOperation = 6,
        Fence = 5,
        StatusRegister = 4,
        TrapEntry = 5,
        TrapReturn = 6,
    };

    /// <summary>
    /// Estimates for a core whose manual gives no instruction timing, such as the ESP32-C6's low-power core (its Technical
    /// Reference Manual does not list cycle counts): one cycle per instruction, 2 for loads, taken branches,
    /// and jumps, 18 for division, 2 for AMOs, and 3 for trap entry. None of these is measured.
    /// </summary>
    public static RiscVTiming Estimated { get; } = new()
    {
        Load = 2,
    };
}
