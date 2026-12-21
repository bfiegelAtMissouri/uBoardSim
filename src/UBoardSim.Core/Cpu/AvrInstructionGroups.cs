// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: AVR Instruction Set Manual (Atmel document 0856), "Instruction Set Summary" and each instruction's
// availability; the Instruction Set Summary of each chip's datasheet.

namespace UBoardSim.Core.Cpu;

/// <summary>
/// The AVR instructions that only some chips have. Every chip has the rest of the AVR instruction set, MOVW, LPM
/// Rd, Z and LPM Rd, Z+, SPM, and BREAK included.
/// </summary>
[Flags]
public enum AvrInstructionGroups
{
    /// <summary>None of the groups: the ATtiny25/45/85, ATtiny24/44/84, and ATtiny2313A/4313 (avr-gcc's avr25).</summary>
    None = 0,

    /// <summary>MUL, MULS, MULSU, FMUL, FMULS, and FMULSU.</summary>
    Multiply = 1,

    /// <summary>JMP and CALL, on parts with more than 8 KB of flash.</summary>
    LongJump = 2,

    /// <summary>ELPM (all three forms), EIJMP, and EICALL, on parts with more than 64 KB (ELPM) or 128 KB of flash.</summary>
    ExtendedProgramMemory = 4,

    /// <summary>SPM Z+, of the AVRxm and AVRxt cores.</summary>
    SpmPostIncrement = 8,

    /// <summary>XCH, LAS, LAC, and LAT, of the AVRxm core.</summary>
    ReadModifyWrite = 16,

    /// <summary>DES, of the AVRxm core, which the CPU does not execute.</summary>
    Des = 32,

    /// <summary>The ATmega48PA and ATmega88PA (avr-gcc's avr4): multiply, but no JMP or CALL.</summary>
    Avr4 = Multiply,

    /// <summary>The ATmega168PA and ATmega328P (avr-gcc's avr5).</summary>
    Avr5 = Multiply | LongJump,

    /// <summary>The ATmega2560 (avr-gcc's avr6).</summary>
    Avr6 = Multiply | LongJump | ExtendedProgramMemory,

    /// <summary>Every instruction the CPU can execute: a CPU with no chip chosen, as the instruction tests use.</summary>
    All = Multiply | LongJump | ExtendedProgramMemory | SpmPostIncrement | ReadModifyWrite,
}

/// <summary>What a chip does with reserved opcodes and with the instructions of other AVR cores, which the datasheets
/// leave undefined.</summary>
public enum AvrUndefinedOpcodes
{
    /// <summary>Not measured: reserved opcodes run as NOP, and the CPU stops at an instruction the chip lacks.</summary>
    Unmeasured,

    /// <summary>
    /// As an Arduino Uno R3 (ATmega328P) and an Arduino Mega 2560 measured them (tools/measurements/g19_opcodes):
    /// reserved opcodes run as their neighbors (<see cref="AvrInstruction.DecodeReservedAsNeighbor"/>) and the
    /// instructions of other cores as <see cref="AvrInstruction.DecodeMissingAsMeasured"/> gives, each reported. ELPM
    /// Rd, Z and ELPM Rd, Z+ were not measured, and the CPU stops at them on a chip without ELPM.
    /// </summary>
    AsAtmega,

    /// <summary>
    /// As an ATtiny84A measured them (tools/measurements/g19_attiny): as <see cref="AsAtmega"/>, and also MUL, MULS,
    /// MULSU, FMUL, FMULS, and FMULSU run as NOP (one cycle), JMP and CALL run as on a chip that has them, and ELPM
    /// Rd, Z and ELPM Rd, Z+ run as LPM Rd, Z and LPM Rd, Z+, each reported.
    /// </summary>
    AsAttiny,
}

/// <summary>Where and why the CPU stopped: an instruction the chip does not have.</summary>
/// <param name="ByteAddress">The flash byte address of the instruction.</param>
/// <param name="Opcode">Its first word.</param>
/// <param name="Mnemonic">Its mnemonic, in upper case.</param>
public sealed record AvrUnsupportedInstruction(int ByteAddress, ushort Opcode, string Mnemonic);

/// <summary>A reserved opcode the CPU ran: an opcode that is no instruction, which the chip runs as another.</summary>
/// <param name="ByteAddress">The flash byte address of the opcode.</param>
/// <param name="Opcode">The opcode.</param>
/// <param name="RanAs">The instruction it ran as: 0x0000 for NOP.</param>
public sealed record AvrReservedOpcode(int ByteAddress, ushort Opcode, ushort RanAs);
