// SPDX-License-Identifier: MIT
// Ported from avr8js, src/cpu/instruction.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.
// Reference: AVR Instruction Set Manual (Atmel document 0856). Instruction timing follows the ATmega328P
// (the Instruction Set Summary at the end of its datasheet). Where avr8js's SREG results differ from the manual,
// this follows the manual (README, "Differences from avr8js").

using System.Runtime.CompilerServices;

namespace UBoardSim.Core.Cpu;

/// <summary>
/// Executes one AVR instruction. The decoder is a chain of opcode-pattern tests in the same order as avr8js; some
/// patterns overlap (for example LD Y and LDD Y+q), so the order matters.
/// </summary>
public static class AvrInstruction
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

    /// <summary>Data-space address for IN and OUT (I/O address 0-63 plus 32): xxxx xAAx xxxx AAAA.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int IoAddress6(int opcode) => ((opcode & 0xF) | ((opcode & 0x600) >> 5)) + 32;

    /// <summary>Data-space address for CBI, SBI, SBIC, and SBIS (I/O address 0-31 plus 32): xxxx xxxx AAAA Axxx.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int IoAddress5(int opcode) => ((opcode & 0xF8) >> 3) + 32;

    /// <summary>S = N xor V, as the S bit (0 or FlagS), from N and V already in <paramref name="sreg"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int SignFlag(int sreg) => 0 != (((sreg >> 2) & 1) ^ ((sreg >> 3) & 1)) ? FlagS : 0;

    /// <summary>V = N xor C, as the V bit (0 or FlagV), for the shift instructions.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ShiftOverflowFlag(int sreg) => 0 != (((sreg >> 2) & 1) ^ (sreg & 1)) ? FlagV : 0;

    /// <summary>True for the 32-bit instructions LDS, STS, CALL, and JMP, which a skip must step over whole.</summary>
    public static bool IsTwoWordInstruction(int opcode) =>
        0x9000 == (opcode & 0xFE0F) /* LDS */ ||
        0x9200 == (opcode & 0xFE0F) /* STS */ ||
        0x940E == (opcode & 0xFE0E) /* CALL */ ||
        0x940C == (opcode & 0xFE0E) /* JMP */;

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
        byte[] data = cpu.Data;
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

        if (0x1C00 == (opcode & 0xFC00))
        {
            /* ADC, 0001 11rd dddd rrrr */
            int d = data[Rd(opcode)];
            int r = data[Rr(opcode)];
            int sum = d + r + (data[Sreg] & 1);
            int R = sum & 255;
            data[Rd(opcode)] = (byte)R;
            int sreg = data[Sreg] & 0xC0;
            sreg |= 0 == R ? FlagZ : 0;
            sreg |= 0 != (128 & R) ? FlagN : 0;
            sreg |= 0 != ((R ^ r) & (d ^ R) & 128) ? FlagV : 0;
            sreg |= SignFlag(sreg);
            sreg |= 0 != (sum & 256) ? FlagC : 0;
            sreg |= 0 != (8 & ((d & r) | (r & ~R) | (~R & d))) ? FlagH : 0;
            data[Sreg] = (byte)sreg;
        }
        else if (0xC00 == (opcode & 0xFC00))
        {
            /* ADD, 0000 11rd dddd rrrr */
            int d = data[Rd(opcode)];
            int r = data[Rr(opcode)];
            int R = (d + r) & 255;
            data[Rd(opcode)] = (byte)R;
            int sreg = data[Sreg] & 0xC0;
            sreg |= 0 == R ? FlagZ : 0;
            sreg |= 0 != (128 & R) ? FlagN : 0;
            sreg |= 0 != ((R ^ r) & (R ^ d) & 128) ? FlagV : 0;
            sreg |= SignFlag(sreg);
            sreg |= 0 != ((d + r) & 256) ? FlagC : 0;
            sreg |= 0 != (8 & ((d & r) | (r & ~R) | (~R & d))) ? FlagH : 0;
            data[Sreg] = (byte)sreg;
        }
        else if (0x9600 == (opcode & 0xFF00))
        {
            /* ADIW, 1001 0110 KKdd KKKK */
            int addr = 2 * ((opcode & 0x30) >> 4) + 24;
            int value = cpu.PeekWord(addr);
            int R = (value + K6(opcode)) & 0xFFFF;
            cpu.PokeWord(addr, R);
            int sreg = data[Sreg] & 0xE0;
            sreg |= 0 == R ? FlagZ : 0;
            sreg |= 0 != (0x8000 & R) ? FlagN : 0;
            sreg |= 0 != (~value & R & 0x8000) ? FlagV : 0;
            sreg |= SignFlag(sreg);
            sreg |= 0 != (~R & value & 0x8000) ? FlagC : 0;
            data[Sreg] = (byte)sreg;
            ++cpu.Cycles;
        }
        else if (0x2000 == (opcode & 0xFC00))
        {
            /* AND, 0010 00rd dddd rrrr */
            int R = data[Rd(opcode)] & data[Rr(opcode)];
            data[Rd(opcode)] = (byte)R;
            int sreg = data[Sreg] & 0xE1;
            sreg |= 0 == R ? FlagZ : 0;
            sreg |= 0 != (128 & R) ? FlagN : 0;
            sreg |= SignFlag(sreg);
            data[Sreg] = (byte)sreg;
        }
        else if (0x7000 == (opcode & 0xF000))
        {
            /* ANDI, 0111 KKKK dddd KKKK */
            int R = data[RdHigh(opcode)] & K8(opcode);
            data[RdHigh(opcode)] = (byte)R;
            int sreg = data[Sreg] & 0xE1;
            sreg |= 0 == R ? FlagZ : 0;
            sreg |= 0 != (128 & R) ? FlagN : 0;
            sreg |= SignFlag(sreg);
            data[Sreg] = (byte)sreg;
        }
        else if (0x9405 == (opcode & 0xFE0F))
        {
            /* ASR, 1001 010d dddd 0101 */
            int value = data[Rd(opcode)];
            int R = (value >> 1) | (128 & value);
            data[Rd(opcode)] = (byte)R;
            int sreg = data[Sreg] & 0xE0;
            sreg |= 0 == R ? FlagZ : 0;
            sreg |= 0 != (128 & R) ? FlagN : 0;
            sreg |= value & 1;
            sreg |= ShiftOverflowFlag(sreg);
            sreg |= SignFlag(sreg);
            data[Sreg] = (byte)sreg;
        }
        else if (0x9488 == (opcode & 0xFF8F))
        {
            /* BCLR, 1001 0100 1sss 1000 */
            data[Sreg] &= (byte)~(1 << ((opcode & 0x70) >> 4));
        }
        else if (0xF800 == (opcode & 0xFE08))
        {
            /* BLD, 1111 100d dddd 0bbb */
            int b = opcode & 7;
            int d = Rd(opcode);
            data[d] = (byte)((~(1 << b) & data[d]) | (((data[Sreg] >> 6) & 1) << b));
        }
        else if (0xF400 == (opcode & 0xFC00))
        {
            /* BRBC, 1111 01kk kkkk ksss */
            if (0 == (data[Sreg] & (1 << (opcode & 7))))
            {
                cpu.PC += ((opcode & 0x1F8) >> 3) - (0 != (opcode & 0x200) ? 0x40 : 0);
                ++cpu.Cycles;
            }
        }
        else if (0xF000 == (opcode & 0xFC00))
        {
            /* BRBS, 1111 00kk kkkk ksss */
            if (0 != (data[Sreg] & (1 << (opcode & 7))))
            {
                cpu.PC += ((opcode & 0x1F8) >> 3) - (0 != (opcode & 0x200) ? 0x40 : 0);
                ++cpu.Cycles;
            }
        }
        else if (0x9408 == (opcode & 0xFF8F))
        {
            /* BSET, 1001 0100 0sss 1000 */
            data[Sreg] |= (byte)(1 << ((opcode & 0x70) >> 4));
            if (0x70 == (opcode & 0x70))
            {
                // SEI: the next instruction runs before any pending interrupt.
                cpu.DeferInterruptsOneInstruction();
            }
        }
        else if (0xFA00 == (opcode & 0xFE08))
        {
            /* BST, 1111 101d dddd 0bbb */
            int d = data[Rd(opcode)];
            int b = opcode & 7;
            data[Sreg] = (byte)((data[Sreg] & 0xBF) | (0 != ((d >> b) & 1) ? FlagT : 0));
        }
        else if (0x940E == (opcode & 0xFE0E))
        {
            /* CALL, 1001 010k kkkk 111k kkkk kkkk kkkk kkkk */
            if (Missing(cpu, AvrInstructionGroups.LongJump, opcode, "CALL"))
            {
                return;
            }
            int k = cpu.ProgramWord(cpu.PC + 1) | ((opcode & 1) << 16) | ((opcode & 0x1F0) << 13);
            PushReturnAddress(cpu, cpu.PC + 2, cpu.Pc22Bits);
            cpu.PC = k - 1;
            cpu.Cycles += cpu.Pc22Bits ? 4 : 3;
        }
        else if (0x9800 == (opcode & 0xFF00))
        {
            /* CBI, 1001 1000 AAAA Abbb */
            int target = IoAddress5(opcode);
            int mask = 1 << (opcode & 7);
            int R = cpu.ReadData(target);
            cpu.WriteData(target, (byte)(R & ~mask), (byte)mask);
        }
        else if (0x9400 == (opcode & 0xFE0F))
        {
            /* COM, 1001 010d dddd 0000 */
            int d = Rd(opcode);
            int R = 255 - data[d];
            data[d] = (byte)R;
            int sreg = (data[Sreg] & 0xE1) | FlagC;
            sreg |= 0 == R ? FlagZ : 0;
            sreg |= 0 != (128 & R) ? FlagN : 0;
            sreg |= SignFlag(sreg);
            data[Sreg] = (byte)sreg;
        }
        else if (0x1400 == (opcode & 0xFC00))
        {
            /* CP, 0001 01rd dddd rrrr */
            int val1 = data[Rd(opcode)];
            int val2 = data[Rr(opcode)];
            int R = val1 - val2;
            int sreg = data[Sreg] & 0xC0;
            sreg |= 0 == R ? FlagZ : 0;
            sreg |= 0 != (128 & R) ? FlagN : 0;
            sreg |= 0 != ((val1 ^ val2) & (val1 ^ R) & 128) ? FlagV : 0;
            sreg |= SignFlag(sreg);
            sreg |= val2 > val1 ? FlagC : 0;
            sreg |= 0 != (8 & ((~val1 & val2) | (val2 & R) | (R & ~val1))) ? FlagH : 0;
            data[Sreg] = (byte)sreg;
        }
        else if (0x400 == (opcode & 0xFC00))
        {
            /* CPC, 0000 01rd dddd rrrr */
            int arg1 = data[Rd(opcode)];
            int arg2 = data[Rr(opcode)];
            int sreg = data[Sreg];
            int r = arg1 - arg2 - (sreg & 1);
            sreg = (sreg & 0xC0)
                | (0 == (r & 0xFF) && 0 != ((sreg >> 1) & 1) ? FlagZ : 0)
                | (arg2 + (sreg & 1) > arg1 ? FlagC : 0);
            sreg |= 0 != (128 & r) ? FlagN : 0;
            sreg |= 0 != ((arg1 ^ arg2) & (arg1 ^ r) & 128) ? FlagV : 0;
            sreg |= SignFlag(sreg);
            sreg |= 0 != (8 & ((~arg1 & arg2) | (arg2 & r) | (r & ~arg1))) ? FlagH : 0;
            data[Sreg] = (byte)sreg;
        }
        else if (0x3000 == (opcode & 0xF000))
        {
            /* CPI, 0011 KKKK dddd KKKK */
            int arg1 = data[RdHigh(opcode)];
            int arg2 = K8(opcode);
            int r = arg1 - arg2;
            int sreg = data[Sreg] & 0xC0;
            sreg |= 0 == r ? FlagZ : 0;
            sreg |= 0 != (128 & r) ? FlagN : 0;
            sreg |= 0 != ((arg1 ^ arg2) & (arg1 ^ r) & 128) ? FlagV : 0;
            sreg |= SignFlag(sreg);
            sreg |= arg2 > arg1 ? FlagC : 0;
            sreg |= 0 != (8 & ((~arg1 & arg2) | (arg2 & r) | (r & ~arg1))) ? FlagH : 0;
            data[Sreg] = (byte)sreg;
        }
        else if (0x1000 == (opcode & 0xFC00))
        {
            /* CPSE, 0001 00rd dddd rrrr */
            SkipNextIf(cpu, data[Rd(opcode)] == data[Rr(opcode)]);
        }
        else if (0x940A == (opcode & 0xFE0F))
        {
            /* DEC, 1001 010d dddd 1010 */
            int value = data[Rd(opcode)];
            int R = value - 1;
            data[Rd(opcode)] = (byte)R;
            int sreg = data[Sreg] & 0xE1;
            sreg |= 0 == R ? FlagZ : 0;
            sreg |= 0 != (128 & R) ? FlagN : 0;
            sreg |= 128 == value ? FlagV : 0;
            sreg |= SignFlag(sreg);
            data[Sreg] = (byte)sreg;
        }
        else if (0x9519 == opcode)
        {
            /* EICALL, 1001 0101 0001 1001 */
            if (Missing(cpu, AvrInstructionGroups.ExtendedProgramMemory, opcode, "EICALL"))
            {
                return;
            }
            int eind = data[Eind];
            PushReturnAddress(cpu, cpu.PC + 1, true);
            cpu.PC = ((eind << 16) | cpu.PeekWord(ZL)) - 1;
            cpu.Cycles += 3;
        }
        else if (0x9419 == opcode)
        {
            /* EIJMP, 1001 0100 0001 1001 */
            if (Missing(cpu, AvrInstructionGroups.ExtendedProgramMemory, opcode, "EIJMP"))
            {
                return;
            }
            int eind = data[Eind];
            cpu.PC = ((eind << 16) | cpu.PeekWord(ZL)) - 1;
            ++cpu.Cycles;
        }
        else if (0x95D8 == opcode)
        {
            /* ELPM, 1001 0101 1101 1000 */
            if (Missing(cpu, AvrInstructionGroups.ExtendedProgramMemory, opcode, "ELPM"))
            {
                return;
            }
            int rampz = data[Rampz];
            data[0] = cpu.LpmByte((rampz << 16) | cpu.PeekWord(ZL));
            cpu.Cycles += 2;
        }
        else if (0x9006 == (opcode & 0xFE0F))
        {
            /* ELPM(REG), 1001 000d dddd 0110 */
            if (Missing(cpu, AvrInstructionGroups.ExtendedProgramMemory, opcode, "ELPM"))
            {
                return;
            }
            int rampz = data[Rampz];
            data[Rd(opcode)] = cpu.LpmByte((rampz << 16) | cpu.PeekWord(ZL));
            cpu.Cycles += 2;
        }
        else if (0x9007 == (opcode & 0xFE0F))
        {
            /* ELPM(INC), 1001 000d dddd 0111 */
            if (Missing(cpu, AvrInstructionGroups.ExtendedProgramMemory, opcode, "ELPM"))
            {
                return;
            }
            int rampz = data[Rampz];
            int i = cpu.PeekWord(ZL);
            data[Rd(opcode)] = cpu.LpmByte((rampz << 16) | i);
            cpu.PokeWord(ZL, i + 1);
            if (0xFFFF == i)
            {
                // RAMPZ wraps at the number of 64 KB flash pages (avr8js computes NaN, stored as 0, when flash is
                // smaller than 64 KB).
                int pages = cpu.ProgramBytesLength >> 16;
                data[Rampz] = (byte)(0 == pages ? 0 : (rampz + 1) % pages);
            }
            cpu.Cycles += 2;
        }
        else if (0x2400 == (opcode & 0xFC00))
        {
            /* EOR, 0010 01rd dddd rrrr */
            int R = data[Rd(opcode)] ^ data[Rr(opcode)];
            data[Rd(opcode)] = (byte)R;
            int sreg = data[Sreg] & 0xE1;
            sreg |= 0 == R ? FlagZ : 0;
            sreg |= 0 != (128 & R) ? FlagN : 0;
            sreg |= SignFlag(sreg);
            data[Sreg] = (byte)sreg;
        }
        else if (0x308 == (opcode & 0xFF88))
        {
            /* FMUL, 0000 0011 0ddd 1rrr */
            if (Missing(cpu, AvrInstructionGroups.Multiply, opcode, "FMUL"))
            {
                return;
            }
            int v1 = data[((opcode & 0x70) >> 4) + 16];
            int v2 = data[(opcode & 7) + 16];
            int R = (v1 * v2) << 1;
            cpu.PokeWord(0, R);
            data[Sreg] = (byte)((data[Sreg] & 0xFC)
                | (0 != (0xFFFF & R) ? 0 : FlagZ)
                | (0 != ((v1 * v2) & 0x8000) ? FlagC : 0));
            ++cpu.Cycles;
        }
        else if (0x380 == (opcode & 0xFF88))
        {
            /* FMULS, 0000 0011 1ddd 0rrr */
            if (Missing(cpu, AvrInstructionGroups.Multiply, opcode, "FMULS"))
            {
                return;
            }
            int v1 = (sbyte)data[((opcode & 0x70) >> 4) + 16];
            int v2 = (sbyte)data[(opcode & 7) + 16];
            int R = (v1 * v2) << 1;
            cpu.PokeWord(0, R);
            data[Sreg] = (byte)((data[Sreg] & 0xFC)
                | (0 != (0xFFFF & R) ? 0 : FlagZ)
                | (0 != ((v1 * v2) & 0x8000) ? FlagC : 0));
            ++cpu.Cycles;
        }
        else if (0x388 == (opcode & 0xFF88))
        {
            /* FMULSU, 0000 0011 1ddd 1rrr */
            if (Missing(cpu, AvrInstructionGroups.Multiply, opcode, "FMULSU"))
            {
                return;
            }
            int v1 = (sbyte)data[((opcode & 0x70) >> 4) + 16];
            int v2 = data[(opcode & 7) + 16];
            int R = (v1 * v2) << 1;
            cpu.PokeWord(0, R);
            data[Sreg] = (byte)((data[Sreg] & 0xFC)
                | (0 != (0xFFFF & R) ? 0 : FlagZ)
                | (0 != ((v1 * v2) & 0x8000) ? FlagC : 0));
            ++cpu.Cycles;
        }
        else if (0x9509 == opcode)
        {
            /* ICALL, 1001 0101 0000 1001 */
            PushReturnAddress(cpu, cpu.PC + 1, cpu.Pc22Bits);
            cpu.PC = cpu.PeekWord(ZL) - 1;
            cpu.Cycles += cpu.Pc22Bits ? 3 : 2;
        }
        else if (0x9409 == opcode)
        {
            /* IJMP, 1001 0100 0000 1001 */
            cpu.PC = cpu.PeekWord(ZL) - 1;
            ++cpu.Cycles;
        }
        else if (0xB000 == (opcode & 0xF800))
        {
            /* IN, 1011 0AAd dddd AAAA */
            data[Rd(opcode)] = cpu.ReadData(IoAddress6(opcode));
        }
        else if (0x9403 == (opcode & 0xFE0F))
        {
            /* INC, 1001 010d dddd 0011 */
            int d = data[Rd(opcode)];
            int r = (d + 1) & 255;
            data[Rd(opcode)] = (byte)r;
            int sreg = data[Sreg] & 0xE1;
            sreg |= 0 == r ? FlagZ : 0;
            sreg |= 0 != (128 & r) ? FlagN : 0;
            sreg |= 127 == d ? FlagV : 0;
            sreg |= SignFlag(sreg);
            data[Sreg] = (byte)sreg;
        }
        else if (0x940C == (opcode & 0xFE0E))
        {
            /* JMP, 1001 010k kkkk 110k kkkk kkkk kkkk kkkk */
            if (Missing(cpu, AvrInstructionGroups.LongJump, opcode, "JMP"))
            {
                return;
            }
            cpu.PC = (cpu.ProgramWord(cpu.PC + 1) | ((opcode & 1) << 16) | ((opcode & 0x1F0) << 13)) - 1;
            cpu.Cycles += 2;
        }
        else if (0x9206 == (opcode & 0xFE0F))
        {
            /* LAC, 1001 001r rrrr 0110 */
            if (Missing(cpu, AvrInstructionGroups.ReadModifyWrite, opcode, "LAC"))
            {
                return;
            }
            int r = Rd(opcode);
            int clear = data[r];
            int z = cpu.PeekWord(ZL);
            byte value = cpu.ReadData(z);
            cpu.WriteData(z, (byte)(value & (255 - clear)));
            data[r] = value;
        }
        else if (0x9205 == (opcode & 0xFE0F))
        {
            /* LAS, 1001 001r rrrr 0101 */
            if (Missing(cpu, AvrInstructionGroups.ReadModifyWrite, opcode, "LAS"))
            {
                return;
            }
            int r = Rd(opcode);
            int set = data[r];
            int z = cpu.PeekWord(ZL);
            byte value = cpu.ReadData(z);
            cpu.WriteData(z, (byte)(value | set));
            data[r] = value;
        }
        else if (0x9207 == (opcode & 0xFE0F))
        {
            /* LAT, 1001 001r rrrr 0111 */
            if (Missing(cpu, AvrInstructionGroups.ReadModifyWrite, opcode, "LAT"))
            {
                return;
            }
            int r = data[Rd(opcode)];
            int z = cpu.PeekWord(ZL);
            byte R = cpu.ReadData(z);
            cpu.WriteData(z, (byte)(r ^ R));
            data[Rd(opcode)] = R;
        }
        else if (0xE000 == (opcode & 0xF000))
        {
            /* LDI, 1110 KKKK dddd KKKK */
            data[RdHigh(opcode)] = (byte)K8(opcode);
        }
        else if (0x9000 == (opcode & 0xFE0F))
        {
            /* LDS, 1001 000d dddd 0000 kkkk kkkk kkkk kkkk */
            ++cpu.Cycles;
            data[Rd(opcode)] = cpu.ReadData(cpu.ProgramWord(cpu.PC + 1));
            ++cpu.PC;
        }
        else if (0x900C == (opcode & 0xFE0F))
        {
            /* LDX, 1001 000d dddd 1100 */
            ++cpu.Cycles;
            data[Rd(opcode)] = cpu.ReadData(cpu.PeekWord(XL));
        }
        else if (0x900D == (opcode & 0xFE0F))
        {
            /* LDX(INC), 1001 000d dddd 1101 */
            int x = cpu.PeekWord(XL);
            ++cpu.Cycles;
            data[Rd(opcode)] = cpu.ReadData(x);
            cpu.PokeWord(XL, x + 1);
        }
        else if (0x900E == (opcode & 0xFE0F))
        {
            /* LDX(DEC), 1001 000d dddd 1110 */
            int x = cpu.PeekWord(XL) - 1;
            cpu.PokeWord(XL, x);
            ++cpu.Cycles;
            data[Rd(opcode)] = cpu.ReadData(x);
        }
        else if (0x8008 == (opcode & 0xFE0F))
        {
            /* LDY, 1000 000d dddd 1000 */
            ++cpu.Cycles;
            data[Rd(opcode)] = cpu.ReadData(cpu.PeekWord(YL));
        }
        else if (0x9009 == (opcode & 0xFE0F))
        {
            /* LDY(INC), 1001 000d dddd 1001 */
            int y = cpu.PeekWord(YL);
            ++cpu.Cycles;
            data[Rd(opcode)] = cpu.ReadData(y);
            cpu.PokeWord(YL, y + 1);
        }
        else if (0x900A == (opcode & 0xFE0F))
        {
            /* LDY(DEC), 1001 000d dddd 1010 */
            int y = cpu.PeekWord(YL) - 1;
            cpu.PokeWord(YL, y);
            ++cpu.Cycles;
            data[Rd(opcode)] = cpu.ReadData(y);
        }
        else if (0x8008 == (opcode & 0xD208) && 0 != Displacement(opcode))
        {
            /* LDDY, 10q0 qq0d dddd 1qqq */
            ++cpu.Cycles;
            data[Rd(opcode)] = cpu.ReadData(cpu.PeekWord(YL) + Displacement(opcode));
        }
        else if (0x8000 == (opcode & 0xFE0F))
        {
            /* LDZ, 1000 000d dddd 0000 */
            ++cpu.Cycles;
            data[Rd(opcode)] = cpu.ReadData(cpu.PeekWord(ZL));
        }
        else if (0x9001 == (opcode & 0xFE0F))
        {
            /* LDZ(INC), 1001 000d dddd 0001 */
            int z = cpu.PeekWord(ZL);
            ++cpu.Cycles;
            data[Rd(opcode)] = cpu.ReadData(z);
            cpu.PokeWord(ZL, z + 1);
        }
        else if (0x9002 == (opcode & 0xFE0F))
        {
            /* LDZ(DEC), 1001 000d dddd 0010 */
            int z = cpu.PeekWord(ZL) - 1;
            cpu.PokeWord(ZL, z);
            ++cpu.Cycles;
            data[Rd(opcode)] = cpu.ReadData(z);
        }
        else if (0x8000 == (opcode & 0xD208) && 0 != Displacement(opcode))
        {
            /* LDDZ, 10q0 qq0d dddd 0qqq */
            ++cpu.Cycles;
            data[Rd(opcode)] = cpu.ReadData(cpu.PeekWord(ZL) + Displacement(opcode));
        }
        else if (0x95C8 == opcode)
        {
            /* LPM, 1001 0101 1100 1000 */
            data[0] = cpu.LpmByte(cpu.PeekWord(ZL));
            cpu.Cycles += 2;
        }
        else if (0x9004 == (opcode & 0xFE0F))
        {
            /* LPM(REG), 1001 000d dddd 0100 */
            data[Rd(opcode)] = cpu.LpmByte(cpu.PeekWord(ZL));
            cpu.Cycles += 2;
        }
        else if (0x9005 == (opcode & 0xFE0F))
        {
            /* LPM(INC), 1001 000d dddd 0101 */
            int i = cpu.PeekWord(ZL);
            data[Rd(opcode)] = cpu.LpmByte(i);
            cpu.PokeWord(ZL, i + 1);
            cpu.Cycles += 2;
        }
        else if (0x9406 == (opcode & 0xFE0F))
        {
            /* LSR, 1001 010d dddd 0110 */
            int value = data[Rd(opcode)];
            int R = value >> 1;
            data[Rd(opcode)] = (byte)R;
            int sreg = data[Sreg] & 0xE0;
            sreg |= 0 == R ? FlagZ : 0;
            sreg |= value & 1;
            sreg |= ShiftOverflowFlag(sreg);
            sreg |= SignFlag(sreg);
            data[Sreg] = (byte)sreg;
        }
        else if (0x2C00 == (opcode & 0xFC00))
        {
            /* MOV, 0010 11rd dddd rrrr */
            data[Rd(opcode)] = data[Rr(opcode)];
        }
        else if (0x100 == (opcode & 0xFF00))
        {
            /* MOVW, 0000 0001 dddd rrrr */
            int r2 = 2 * (opcode & 0xF);
            int d2 = 2 * ((opcode & 0xF0) >> 4);
            data[d2] = data[r2];
            data[d2 + 1] = data[r2 + 1];
        }
        else if (0x9C00 == (opcode & 0xFC00))
        {
            /* MUL, 1001 11rd dddd rrrr */
            if (Missing(cpu, AvrInstructionGroups.Multiply, opcode, "MUL"))
            {
                return;
            }
            int R = data[Rd(opcode)] * data[Rr(opcode)];
            cpu.PokeWord(0, R);
            data[Sreg] = (byte)((data[Sreg] & 0xFC)
                | (0 != (0xFFFF & R) ? 0 : FlagZ)
                | (0 != (0x8000 & R) ? FlagC : 0));
            ++cpu.Cycles;
        }
        else if (0x200 == (opcode & 0xFF00))
        {
            /* MULS, 0000 0010 dddd rrrr */
            if (Missing(cpu, AvrInstructionGroups.Multiply, opcode, "MULS"))
            {
                return;
            }
            int R = (sbyte)data[RdHigh(opcode)] * (sbyte)data[(opcode & 0xF) + 16];
            cpu.PokeWord(0, R);
            data[Sreg] = (byte)((data[Sreg] & 0xFC)
                | (0 != (0xFFFF & R) ? 0 : FlagZ)
                | (0 != (0x8000 & R) ? FlagC : 0));
            ++cpu.Cycles;
        }
        else if (0x300 == (opcode & 0xFF88))
        {
            /* MULSU, 0000 0011 0ddd 0rrr */
            if (Missing(cpu, AvrInstructionGroups.Multiply, opcode, "MULSU"))
            {
                return;
            }
            int R = (sbyte)data[((opcode & 0x70) >> 4) + 16] * data[(opcode & 7) + 16];
            cpu.PokeWord(0, R);
            data[Sreg] = (byte)((data[Sreg] & 0xFC)
                | (0 != (0xFFFF & R) ? 0 : FlagZ)
                | (0 != (0x8000 & R) ? FlagC : 0));
            ++cpu.Cycles;
        }
        else if (0x9401 == (opcode & 0xFE0F))
        {
            /* NEG, 1001 010d dddd 0001 */
            int d = Rd(opcode);
            int value = data[d];
            int R = 0 - value;
            data[d] = (byte)R;
            int sreg = data[Sreg] & 0xC0;
            sreg |= 0 == R ? FlagZ : 0;
            sreg |= 0 != (128 & R) ? FlagN : 0;
            sreg |= 0x80 == (R & 0xFF) ? FlagV : 0;
            sreg |= SignFlag(sreg);
            sreg |= 0 != R ? FlagC : 0;
            sreg |= 0 != (8 & (R | value)) ? FlagH : 0;
            data[Sreg] = (byte)sreg;
        }
        else if (0 == opcode)
        {
            /* NOP, 0000 0000 0000 0000 */
        }
        else if (0x9598 == opcode)
        {
            /* BREAK, 1001 0101 1001 1000: NOP with on-chip debugging off; a debugger halts before it */
        }
        else if (0x2800 == (opcode & 0xFC00))
        {
            /* OR, 0010 10rd dddd rrrr */
            int R = data[Rd(opcode)] | data[Rr(opcode)];
            data[Rd(opcode)] = (byte)R;
            int sreg = data[Sreg] & 0xE1;
            sreg |= 0 == R ? FlagZ : 0;
            sreg |= 0 != (128 & R) ? FlagN : 0;
            sreg |= SignFlag(sreg);
            data[Sreg] = (byte)sreg;
        }
        else if (0x6000 == (opcode & 0xF000))
        {
            /* SBR (ORI), 0110 KKKK dddd KKKK */
            int R = data[RdHigh(opcode)] | K8(opcode);
            data[RdHigh(opcode)] = (byte)R;
            int sreg = data[Sreg] & 0xE1;
            sreg |= 0 == R ? FlagZ : 0;
            sreg |= 0 != (128 & R) ? FlagN : 0;
            sreg |= SignFlag(sreg);
            data[Sreg] = (byte)sreg;
        }
        else if (0xB800 == (opcode & 0xF800))
        {
            /* OUT, 1011 1AAr rrrr AAAA */
            cpu.WriteData(IoAddress6(opcode), data[Rd(opcode)]);
        }
        else if (0x900F == (opcode & 0xFE0F))
        {
            /* POP, 1001 000d dddd 1111 */
            int value = cpu.SP + 1;
            cpu.SP = value;
            data[Rd(opcode)] = cpu.ReadStack(value, oneByte: true);
            ++cpu.Cycles;
        }
        else if (0x920F == (opcode & 0xFE0F))
        {
            /* PUSH, 1001 001d dddd 1111 */
            int value = cpu.SP;
            cpu.WriteStack(value, data[Rd(opcode)], oneByte: true);
            cpu.SP = value - 1;
            ++cpu.Cycles;
        }
        else if (0xD000 == (opcode & 0xF000))
        {
            /* RCALL, 1101 kkkk kkkk kkkk */
            int k = (opcode & 0x7FF) - (0 != (opcode & 0x800) ? 0x800 : 0);
            PushReturnAddress(cpu, cpu.PC + 1, cpu.Pc22Bits);
            cpu.PC += k;
            cpu.Cycles += cpu.Pc22Bits ? 3 : 2;
        }
        else if (0x9508 == opcode)
        {
            /* RET, 1001 0101 0000 1000 */
            PopReturnAddress(cpu);
            cpu.Cycles += cpu.Pc22Bits ? 4 : 3;
        }
        else if (0x9518 == opcode)
        {
            /* RETI, 1001 0101 0001 1000 */
            PopReturnAddress(cpu);
            cpu.Cycles += cpu.Pc22Bits ? 4 : 3;
            data[Sreg] |= FlagI;
            // One more instruction runs after RETI before any pending interrupt.
            cpu.DeferInterruptsOneInstruction();
        }
        else if (0xC000 == (opcode & 0xF000))
        {
            /* RJMP, 1100 kkkk kkkk kkkk */
            cpu.PC += (opcode & 0x7FF) - (0 != (opcode & 0x800) ? 0x800 : 0);
            ++cpu.Cycles;
        }
        else if (0x9407 == (opcode & 0xFE0F))
        {
            /* ROR, 1001 010d dddd 0111 */
            int d = data[Rd(opcode)];
            int r = (d >> 1) | ((data[Sreg] & 1) << 7);
            data[Rd(opcode)] = (byte)r;
            int sreg = data[Sreg] & 0xE0;
            sreg |= 0 == r ? FlagZ : 0;
            sreg |= 0 != (128 & r) ? FlagN : 0;
            sreg |= 0 != (1 & d) ? FlagC : 0;
            sreg |= ShiftOverflowFlag(sreg);
            sreg |= SignFlag(sreg);
            data[Sreg] = (byte)sreg;
        }
        else if (0x800 == (opcode & 0xFC00))
        {
            /* SBC, 0000 10rd dddd rrrr */
            int val1 = data[Rd(opcode)];
            int val2 = data[Rr(opcode)];
            data[Rd(opcode)] = (byte)SubtractWithCarry(data, val1, val2);
        }
        else if (0x4000 == (opcode & 0xF000))
        {
            /* SBCI, 0100 KKKK dddd KKKK */
            int val1 = data[RdHigh(opcode)];
            int val2 = K8(opcode);
            data[RdHigh(opcode)] = (byte)SubtractWithCarry(data, val1, val2);
        }
        else if (0x9A00 == (opcode & 0xFF00))
        {
            /* SBI, 1001 1010 AAAA Abbb */
            int target = IoAddress5(opcode);
            int mask = 1 << (opcode & 7);
            cpu.WriteData(target, (byte)(cpu.ReadData(target) | mask), (byte)mask);
            ++cpu.Cycles;
        }
        else if (0x9900 == (opcode & 0xFF00))
        {
            /* SBIC, 1001 1001 AAAA Abbb */
            int value = cpu.ReadData(IoAddress5(opcode));
            SkipNextIf(cpu, 0 == (value & (1 << (opcode & 7))));
        }
        else if (0x9B00 == (opcode & 0xFF00))
        {
            /* SBIS, 1001 1011 AAAA Abbb */
            int value = cpu.ReadData(IoAddress5(opcode));
            SkipNextIf(cpu, 0 != (value & (1 << (opcode & 7))));
        }
        else if (0x9700 == (opcode & 0xFF00))
        {
            /* SBIW, 1001 0111 KKdd KKKK */
            int i = 2 * ((opcode & 0x30) >> 4) + 24;
            int a = cpu.PeekWord(i);
            int l = K6(opcode);
            int R = a - l;
            cpu.PokeWord(i, R);
            int sreg = data[Sreg] & 0xE0; // SBIW does not change H.
            sreg |= 0 == R ? FlagZ : 0;
            sreg |= 0 != (0x8000 & R) ? FlagN : 0;
            sreg |= 0 != (a & ~R & 0x8000) ? FlagV : 0;
            sreg |= SignFlag(sreg);
            sreg |= l > a ? FlagC : 0;
            data[Sreg] = (byte)sreg;
            ++cpu.Cycles;
        }
        else if (0xFC00 == (opcode & 0xFE08))
        {
            /* SBRC, 1111 110r rrrr 0bbb */
            SkipNextIf(cpu, 0 == (data[Rd(opcode)] & (1 << (opcode & 7))));
        }
        else if (0xFE00 == (opcode & 0xFE08))
        {
            /* SBRS, 1111 111r rrrr 0bbb */
            SkipNextIf(cpu, 0 != (data[Rd(opcode)] & (1 << (opcode & 7))));
        }
        else if (0x9588 == opcode)
        {
            /* SLEEP, 1001 0101 1000 1000 */
            var sleepControl = cpu.SleepControl;
            byte control = data[sleepControl.Address];
            if (0 != (control & sleepControl.EnableMask))
            {
                cpu.SleepMode = sleepControl.Mode(control);
                cpu.Sleeping = true;
            }
        }
        else if (0x95E8 == opcode)
        {
            /* SPM, 1001 0101 1110 1000: 4 cycles, measured on the ATmega328P and ATmega2560 */
            cpu.SpmHook?.Invoke(cpu.PC);
            cpu.Cycles += 3;
        }
        else if (0x95F8 == opcode)
        {
            /* SPM(INC), 1001 0101 1111 1000 (AVRxm and AVRxt cores only; run as SPM without the increment) */
            if (Missing(cpu, AvrInstructionGroups.SpmPostIncrement, opcode, "SPM Z+"))
            {
                return;
            }
            cpu.SpmHook?.Invoke(cpu.PC);
            cpu.Cycles += 3;
        }
        else if (0x9200 == (opcode & 0xFE0F))
        {
            /* STS, 1001 001d dddd 0000 kkkk kkkk kkkk kkkk */
            byte value = data[Rd(opcode)];
            int addr = cpu.ProgramWord(cpu.PC + 1);
            cpu.WriteData(addr, value);
            ++cpu.PC;
            ++cpu.Cycles;
        }
        else if (0x920C == (opcode & 0xFE0F))
        {
            /* STX, 1001 001r rrrr 1100 */
            cpu.WriteData(cpu.PeekWord(XL), data[Rd(opcode)]);
            ++cpu.Cycles;
        }
        else if (0x920D == (opcode & 0xFE0F))
        {
            /* STX(INC), 1001 001r rrrr 1101 */
            int x = cpu.PeekWord(XL);
            cpu.WriteData(x, data[Rd(opcode)]);
            cpu.PokeWord(XL, x + 1);
            ++cpu.Cycles;
        }
        else if (0x920E == (opcode & 0xFE0F))
        {
            /* STX(DEC), 1001 001r rrrr 1110 */
            byte i = data[Rd(opcode)];
            int x = cpu.PeekWord(XL) - 1;
            cpu.PokeWord(XL, x);
            cpu.WriteData(x, i);
            ++cpu.Cycles;
        }
        else if (0x8208 == (opcode & 0xFE0F))
        {
            /* STY, 1000 001r rrrr 1000 */
            cpu.WriteData(cpu.PeekWord(YL), data[Rd(opcode)]);
            ++cpu.Cycles;
        }
        else if (0x9209 == (opcode & 0xFE0F))
        {
            /* STY(INC), 1001 001r rrrr 1001 */
            byte i = data[Rd(opcode)];
            int y = cpu.PeekWord(YL);
            cpu.WriteData(y, i);
            cpu.PokeWord(YL, y + 1);
            ++cpu.Cycles;
        }
        else if (0x920A == (opcode & 0xFE0F))
        {
            /* STY(DEC), 1001 001r rrrr 1010 */
            byte i = data[Rd(opcode)];
            int y = cpu.PeekWord(YL) - 1;
            cpu.PokeWord(YL, y);
            cpu.WriteData(y, i);
            ++cpu.Cycles;
        }
        else if (0x8208 == (opcode & 0xD208) && 0 != Displacement(opcode))
        {
            /* STDY, 10q0 qq1r rrrr 1qqq */
            cpu.WriteData(cpu.PeekWord(YL) + Displacement(opcode), data[Rd(opcode)]);
            ++cpu.Cycles;
        }
        else if (0x8200 == (opcode & 0xFE0F))
        {
            /* STZ, 1000 001r rrrr 0000 */
            cpu.WriteData(cpu.PeekWord(ZL), data[Rd(opcode)]);
            ++cpu.Cycles;
        }
        else if (0x9201 == (opcode & 0xFE0F))
        {
            /* STZ(INC), 1001 001r rrrr 0001 */
            int z = cpu.PeekWord(ZL);
            cpu.WriteData(z, data[Rd(opcode)]);
            cpu.PokeWord(ZL, z + 1);
            ++cpu.Cycles;
        }
        else if (0x9202 == (opcode & 0xFE0F))
        {
            /* STZ(DEC), 1001 001r rrrr 0010 */
            byte i = data[Rd(opcode)];
            int z = cpu.PeekWord(ZL) - 1;
            cpu.PokeWord(ZL, z);
            cpu.WriteData(z, i);
            ++cpu.Cycles;
        }
        else if (0x8200 == (opcode & 0xD208) && 0 != Displacement(opcode))
        {
            /* STDZ, 10q0 qq1r rrrr 0qqq */
            cpu.WriteData(cpu.PeekWord(ZL) + Displacement(opcode), data[Rd(opcode)]);
            ++cpu.Cycles;
        }
        else if (0x1800 == (opcode & 0xFC00))
        {
            /* SUB, 0001 10rd dddd rrrr */
            int val1 = data[Rd(opcode)];
            int val2 = data[Rr(opcode)];
            data[Rd(opcode)] = (byte)Subtract(data, val1, val2);
        }
        else if (0x5000 == (opcode & 0xF000))
        {
            /* SUBI, 0101 KKKK dddd KKKK */
            int val1 = data[RdHigh(opcode)];
            int val2 = K8(opcode);
            data[RdHigh(opcode)] = (byte)Subtract(data, val1, val2);
        }
        else if (0x9402 == (opcode & 0xFE0F))
        {
            /* SWAP, 1001 010d dddd 0010 */
            int d = Rd(opcode);
            int i = data[d];
            data[d] = (byte)(((15 & i) << 4) | ((240 & i) >> 4));
        }
        else if (0x95A8 == opcode)
        {
            /* WDR, 1001 0101 1010 1000 */
            cpu.OnWatchdogReset();
        }
        else if (0x9204 == (opcode & 0xFE0F))
        {
            /* XCH, 1001 001r rrrr 0100 */
            if (Missing(cpu, AvrInstructionGroups.ReadModifyWrite, opcode, "XCH"))
            {
                return;
            }
            int r = Rd(opcode);
            byte val1 = data[r];
            int z = cpu.PeekWord(ZL);
            byte val2 = cpu.Peek(z);
            cpu.Poke(z, val1);
            data[r] = val2;
        }
        else
        {
            // No instruction: a reserved opcode, which runs as NOP.
            cpu.ReportReservedOpcode((ushort)opcode, 0x0000);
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
    /// True when the chip lacks <paramref name="group"/>: then the CPU stops at the instruction, which does not run.
    /// JMP and CALL run, reported, on a chip that runs them as the ATtiny84A does (<see
    /// cref="AvrUndefinedOpcodes.AsAttiny"/>).
    /// </summary>
    private static bool Missing(AvrCpu cpu, AvrInstructionGroups group, int opcode, string mnemonic)
    {
        if (0 != (cpu.Instructions & group))
        {
            return false;
        }
        if (AvrInstructionGroups.LongJump == group && AvrUndefinedOpcodes.AsAttiny == cpu.UndefinedOpcodes)
        {
            cpu.ReportReservedOpcode((ushort)opcode, (ushort)opcode);
            return false;
        }
        cpu.StopAtUnsupportedInstruction((ushort)opcode, mnemonic);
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
