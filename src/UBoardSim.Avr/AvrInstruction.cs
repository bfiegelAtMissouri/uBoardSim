// SPDX-License-Identifier: MIT
// Ported from avr8js, src/cpu/instruction.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.
// Reference: AVR Instruction Set Manual (Atmel document 0856). Instruction timing follows the ATmega328P
// (the Instruction Set Summary at the end of its datasheet). Where avr8js's SREG results differ from the manual,
// this follows the manual (docs/reference/avr.md, "Differences from avr8js").

using System.Runtime.CompilerServices;

namespace UBoardSim.Avr;

/// <summary>
/// Executes one AVR instruction: what each does, for the rows of <see cref="AvrInstructionSet"/>, which decodes.
/// </summary>
public static partial class AvrInstruction
{
    // SREG bits.
    private const int FlagC = 0x01, FlagZ = 0x02, FlagN = 0x04, FlagV = 0x08, FlagS = 0x10, FlagH = 0x20,
        FlagT = 0x40, FlagI = 0x80;

    private const int Sreg = AvrCpu.StatusRegisterAddress;
    private const int XL = AvrCpu.XAddress, YL = AvrCpu.YAddress, ZL = AvrCpu.ZAddress;
    private const int Rampz = AvrCpu.RampzAddress, Eind = AvrCpu.EindAddress;

    /// <summary>Destination register Rd (0-31) from bits 8-4: xxxx xxxd dddd xxxx.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Rd(int opcode) => (opcode & 0x1F0) >> 4;

    /// <summary>Source register Rr (0-31) from bits 9 and 3-0: xxxx xxrx xxxx rrrr.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Rr(int opcode) => (opcode & 0xF) | ((opcode & 0x200) >> 5);

    /// <summary>Destination register R16-R31 from bits 7-4: xxxx xxxx dddd xxxx.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int RdHigh(int opcode) => ((opcode & 0xF0) >> 4) + 16;

    /// <summary>8-bit immediate K from bits 11-8 and 3-0: xxxx KKKK xxxx KKKK.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int K8(int opcode) => (opcode & 0xF) | ((opcode & 0xF00) >> 4);

    /// <summary>6-bit immediate K for ADIW and SBIW: xxxx xxxx KKxx KKKK.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int K6(int opcode) => (opcode & 0xF) | ((opcode & 0xC0) >> 2);

    /// <summary>Displacement q (0-63) for LDD and STD: xxqx qqxx xxxx xqqq.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Displacement(int opcode) => (opcode & 7) | ((opcode & 0xC00) >> 7) | ((opcode & 0x2000) >> 8);

    /// <summary>Data-space address for IN and OUT (I/O address 0-63 from <see cref="AvrCore.IoBase"/>): xxxx xAAx xxxx AAAA.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int IoAddress6(AvrCpu cpu, int opcode) => ((opcode & 0xF) | ((opcode & 0x600) >> 5)) + cpu.Core.IoBase;

    /// <summary>Data-space address for CBI, SBI, SBIC, and SBIS (I/O address 0-31 from
    /// <see cref="AvrCore.IoBase"/>): xxxx xxxx AAAA Axxx.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int IoAddress5(AvrCpu cpu, int opcode) => ((opcode & 0xF8) >> 3) + cpu.Core.IoBase;

    /// <summary>S = N xor V, as the S bit (0 or FlagS), from N and V already in <paramref name="sreg"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int SignFlag(int sreg) => 0 != (((sreg >> 2) & 1) ^ ((sreg >> 3) & 1)) ? FlagS : 0;

    /// <summary>V = N xor C, as the V bit (0 or FlagV), for the shift instructions.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ShiftOverflowFlag(int sreg) => 0 != (((sreg >> 2) & 1) ^ (sreg & 1)) ? FlagV : 0;

    /// <summary>True for the 32-bit instructions LDS, STS, CALL, and JMP, which a skip must step over whole.</summary>
    public static bool IsTwoWordInstruction(int opcode) => 2 == AvrInstructionSet.WordCount(opcode);

    /// <summary>Pushes a return address (low byte at the higher address) and moves SP down 2 or 3 bytes.</summary>
    private static void PushReturnAddress(AvrCpu cpu, int returnAddress, bool threeBytes)
    {
        int sp = cpu.SP;
        cpu.WriteStack(sp, returnAddress & 0xFF);
        cpu.WriteStack(sp - 1, (returnAddress >> 8) & 0xFF);
        if (threeBytes)
        {
            cpu.WriteStack(sp - 2, (returnAddress >> 16) & 0xFF);
            cpu.ChargeReturnAddress(sp - 2);
        }
        cpu.SP = sp - (threeBytes ? 3 : 2);
    }

    /// <summary>If <paramref name="skip"/> is true, skips the next instruction (one or two words) and adds its cycles.</summary>
    private static void SkipNextIf(AvrCpu cpu, bool skip)
    {
        if (skip)
        {
            int skipSize = IsTwoWordInstruction(cpu.ProgramWord(cpu.PC + 1)) ? 2 : 1;
            cpu.PC += skipSize;
            cpu.Cycles += skipSize;
        }
    }

    /// <summary>Executes the instruction at PC, then advances PC and the cycle counter.</summary>
    public static void Execute(AvrCpu cpu)
    {
        if (null != cpu.Unsupported)
        {
            ++cpu.Cycles; // stopped at an instruction the chip does not have
            return;
        }
        int opcode = cpu.ProgramWord(cpu.PC);
        if (AvrUndefinedOpcodes.Unmeasured != cpu.UndefinedOpcodes)
        {
            int ranAs = DecodeMissingAsMeasured(DecodeReservedAsNeighbor(opcode), cpu.Instructions, cpu.UndefinedOpcodes);
            if (ranAs != opcode)
            {
                cpu.ReportReservedOpcode((ushort)opcode, (ushort)ranAs);
                opcode = ranAs;
            }
        }

        var encoding = AvrInstructionSet.Decode(opcode);
        if (null == encoding?.Execute)
        {
            // No instruction: a reserved opcode, which runs as NOP.
            cpu.ReportReservedOpcode((ushort)opcode, 0x0000);
        }
        else if (AvrInstructionGroups.None != encoding.Group && Missing(cpu, encoding, opcode))
        {
            return;
        }
        else
        {
            encoding.Execute(cpu, opcode);
        }

        cpu.PC = (cpu.PC + 1) % cpu.ProgramMemory.Length;
        ++cpu.Cycles;
    }

    /// <summary>
    /// The instruction a reserved opcode runs as on the ATmega328P and ATmega2560, as an Arduino Uno R3 and an Arduino
    /// Mega 2560 measured it (tools/measurements/g19_opcodes): the decoder ignores bits 6 and 5 of RET, RETI (1001 0101 0xx0 1000 is RET,
    /// 0xx1 1000 RETI), IJMP, EIJMP, ICALL, and EICALL (1001 010c 0xxe 1001), and bit 3 of BLD, BST, SBRC, and SBRS
    /// (so 0xFFFF, erased flash, is SBRS r31, 7). Other opcodes are returned as they are.
    /// </summary>
    public static int DecodeReservedAsNeighbor(int opcode)
    {
        if (0x9508 == (opcode & 0xFF8F) || 0x9409 == (opcode & 0xFE8F))
        {
            return opcode & 0xFF9F;
        }
        if (0xF800 == (opcode & 0xF800))
        {
            return opcode & ~0x0008;
        }
        return opcode;
    }

    /// <summary>
    /// The instruction that an instruction of another AVR core runs as on a chip without it, as an Arduino Uno R3
    /// (ATmega328P) and an Arduino Mega 2560 measured it (tools/measurements/g19_opcodes): XCH, LAS, LAC, LAT, and
    /// DES run as NOP (one cycle); SPM Z+ runs as SPM; and, without the extended program memory group, ELPM (r0) runs
    /// as LPM (r0), EIJMP as IJMP, and EICALL as ICALL. As an ATtiny84A measured it (tools/measurements/g19_attiny,
    /// <see cref="AvrUndefinedOpcodes.AsAttiny"/>), also: without the multiply group, MUL, MULS, MULSU, FMUL, FMULS,
    /// and FMULSU run as NOP; and ELPM Rd, Z and ELPM Rd, Z+ run as LPM Rd, Z and LPM Rd, Z+. Other opcodes are
    /// returned as they are.
    /// </summary>
    public static int DecodeMissingAsMeasured(int opcode, AvrInstructionGroups instructions,
        AvrUndefinedOpcodes undefinedOpcodes = AvrUndefinedOpcodes.AsAtmega)
    {
        if (AvrUndefinedOpcodes.AsAttiny == undefinedOpcodes)
        {
            if (0 == (instructions & AvrInstructionGroups.Multiply)
                && (0x9C00 == (opcode & 0xFC00) || 0x0200 == (opcode & 0xFE00)))
            {
                return 0x0000;
            }
            if (0 == (instructions & AvrInstructionGroups.ExtendedProgramMemory) && 0x9006 == (opcode & 0xFE0E))
            {
                return opcode & ~0x0002;
            }
        }
        if (0 == (instructions & AvrInstructionGroups.ReadModifyWrite) && 0x9204 == (opcode & 0xFE0C))
        {
            return 0x0000;
        }
        if (0 == (instructions & AvrInstructionGroups.Des) && 0x940B == (opcode & 0xFF0F))
        {
            return 0x0000;
        }
        if (0 == (instructions & AvrInstructionGroups.SpmPostIncrement) && 0x95F8 == opcode)
        {
            return 0x95E8;
        }
        if (0 == (instructions & AvrInstructionGroups.ExtendedProgramMemory)
            && (0x95D8 == opcode || 0x9419 == opcode || 0x9519 == opcode))
        {
            return opcode & ~0x0010;
        }
        return opcode;
    }

    /// <summary>
    /// True when the chip lacks <paramref name="encoding"/>'s group: then the CPU stops at the instruction, which does not run.
    /// JMP and CALL run, reported, on a chip that runs them as the ATtiny84A does (<see
    /// cref="AvrUndefinedOpcodes.AsAttiny"/>).
    /// </summary>
    private static bool Missing(AvrCpu cpu, AvrEncoding encoding, int opcode)
    {
        if (0 != (cpu.Instructions & encoding.Group))
        {
            return false;
        }
        if (AvrInstructionGroups.LongJump == encoding.Group && AvrUndefinedOpcodes.AsAttiny == cpu.UndefinedOpcodes)
        {
            cpu.ReportReservedOpcode((ushort)opcode, (ushort)opcode);
            return false;
        }
        cpu.StopAtUnsupportedInstruction((ushort)opcode, encoding.Name);
        return true;
    }

    /// <summary>Pops a return address for RET and RETI and sets PC one word before it (Execute then adds 1).</summary>
    private static void PopReturnAddress(AvrCpu cpu)
    {
        int i = cpu.SP + (cpu.Pc22Bits ? 3 : 2);
        cpu.SP = i;
        cpu.PC = (cpu.ReadStack(i - 1) << 8) + cpu.ReadStack(i) - 1;
        if (cpu.Pc22Bits)
        {
            cpu.PC |= cpu.ReadStack(i - 2) << 16;
            cpu.ChargeReturnAddress(i - 2);
        }
    }

    /// <summary>SUB and SUBI: returns val1 - val2 (before truncation to 8 bits) and sets SREG.</summary>
    private static int Subtract(byte[] data, int val1, int val2)
    {
        int R = val1 - val2;
        int sreg = data[Sreg] & 0xC0;
        sreg |= 0 == R ? FlagZ : 0;
        sreg |= 0 != (128 & R) ? FlagN : 0;
        sreg |= 0 != ((val1 ^ val2) & (val1 ^ R) & 128) ? FlagV : 0;
        sreg |= SignFlag(sreg);
        sreg |= val2 > val1 ? FlagC : 0;
        sreg |= 0 != (8 & ((~val1 & val2) | (val2 & R) | (R & ~val1))) ? FlagH : 0;
        data[Sreg] = (byte)sreg;
        return R;
    }

    /// <summary>
    /// SBC and SBCI: returns val1 - val2 - C (before truncation to 8 bits) and sets SREG. Z is only cleared, never
    /// set, so a chain of SUB/SBC (or CP/CPC) gives the right Z for a multibyte value.
    /// </summary>
    private static int SubtractWithCarry(byte[] data, int val1, int val2)
    {
        int sreg = data[Sreg];
        int R = val1 - val2 - (sreg & 1);
        sreg = (sreg & 0xC0)
            | (0 == (R & 0xFF) && 0 != ((sreg >> 1) & 1) ? FlagZ : 0)
            | (val2 + (sreg & 1) > val1 ? FlagC : 0);
        sreg |= 0 != (128 & R) ? FlagN : 0;
        sreg |= 0 != ((val1 ^ val2) & (val1 ^ R) & 128) ? FlagV : 0;
        sreg |= SignFlag(sreg);
        sreg |= 0 != (8 & ((~val1 & val2) | (val2 & R) | (R & ~val1))) ? FlagH : 0;
        data[Sreg] = (byte)sreg;
        return R;
    }
}
