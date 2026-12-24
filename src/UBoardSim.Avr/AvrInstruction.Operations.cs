// SPDX-License-Identifier: MIT
// Ported from avr8js, src/cpu/instruction.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.
// Reference: AVR Instruction Set Manual (Atmel document 0856). See AvrInstruction.cs.

namespace UBoardSim.Avr;

/// <summary>What each instruction does. <see cref="Execute"/> then goes to the next word and adds a cycle, so an instruction
/// leaves the PC a word before where it goes and adds its cycles beyond the first.</summary>
public static partial class AvrInstruction
{
    /* ADC, 0001 11rd dddd rrrr */
    internal static void Adc(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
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

    /* ADD, 0000 11rd dddd rrrr */
    internal static void Add(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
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

    /* ADIW, 1001 0110 KKdd KKKK */
    internal static void Adiw(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int addr = 2 * ((opcode & 0x30) >> 4) + 24;
        int value = cpu.Pair(addr);
        int R = (value + K6(opcode)) & 0xFFFF;
        cpu.SetPair(addr, R);
        int sreg = data[Sreg] & 0xE0;
        sreg |= 0 == R ? FlagZ : 0;
        sreg |= 0 != (0x8000 & R) ? FlagN : 0;
        sreg |= 0 != (~value & R & 0x8000) ? FlagV : 0;
        sreg |= SignFlag(sreg);
        sreg |= 0 != (~R & value & 0x8000) ? FlagC : 0;
        data[Sreg] = (byte)sreg;
        ++cpu.Cycles;
    }

    /* AND, 0010 00rd dddd rrrr */
    internal static void And(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int R = data[Rd(opcode)] & data[Rr(opcode)];
        data[Rd(opcode)] = (byte)R;
        int sreg = data[Sreg] & 0xE1;
        sreg |= 0 == R ? FlagZ : 0;
        sreg |= 0 != (128 & R) ? FlagN : 0;
        sreg |= SignFlag(sreg);
        data[Sreg] = (byte)sreg;
    }

    /* ANDI, 0111 KKKK dddd KKKK */
    internal static void Andi(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int R = data[RdHigh(opcode)] & K8(opcode);
        data[RdHigh(opcode)] = (byte)R;
        int sreg = data[Sreg] & 0xE1;
        sreg |= 0 == R ? FlagZ : 0;
        sreg |= 0 != (128 & R) ? FlagN : 0;
        sreg |= SignFlag(sreg);
        data[Sreg] = (byte)sreg;
    }

    /* ASR, 1001 010d dddd 0101 */
    internal static void Asr(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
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

    /* BCLR, 1001 0100 1sss 1000 */
    internal static void Bclr(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        data[Sreg] &= (byte)~(1 << ((opcode & 0x70) >> 4));
    }

    /* BLD, 1111 100d dddd 0bbb */
    internal static void Bld(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int b = opcode & 7;
        int d = Rd(opcode);
        data[d] = (byte)((~(1 << b) & data[d]) | (((data[Sreg] >> 6) & 1) << b));
    }

    /* BRBC, 1111 01kk kkkk ksss */
    internal static void Brbc(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        if (0 == (data[Sreg] & (1 << (opcode & 7))))
        {
            cpu.PC += ((opcode & 0x1F8) >> 3) - (0 != (opcode & 0x200) ? 0x40 : 0);
            ++cpu.Cycles;
        }
    }

    /* BRBS, 1111 00kk kkkk ksss */
    internal static void Brbs(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        if (0 != (data[Sreg] & (1 << (opcode & 7))))
        {
            cpu.PC += ((opcode & 0x1F8) >> 3) - (0 != (opcode & 0x200) ? 0x40 : 0);
            ++cpu.Cycles;
        }
    }

    /* BSET, 1001 0100 0sss 1000 */
    internal static void Bset(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        data[Sreg] |= (byte)(1 << ((opcode & 0x70) >> 4));
        if (0x70 == (opcode & 0x70))
        {
            // SEI: the next instruction runs before any pending interrupt.
            cpu.DeferInterruptsOneInstruction();
        }
    }

    /* BST, 1111 101d dddd 0bbb */
    internal static void Bst(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int d = data[Rd(opcode)];
        int b = opcode & 7;
        data[Sreg] = (byte)((data[Sreg] & 0xBF) | (0 != ((d >> b) & 1) ? FlagT : 0));
    }

    /* CALL, 1001 010k kkkk 111k kkkk kkkk kkkk kkkk */
    internal static void Call(AvrCpu cpu, int opcode)
    {
        int k = cpu.ProgramWord(cpu.PC + 1) | ((opcode & 1) << 16) | ((opcode & 0x1F0) << 13);
        PushReturnAddress(cpu, cpu.PC + 2, cpu.Pc22Bits);
        cpu.PC = k - 1;
        cpu.Cycles += cpu.Core.CallCycles - (cpu.Pc22Bits ? 0 : 1);
    }

    /* CBI, 1001 1000 AAAA Abbb */
    internal static void Cbi(AvrCpu cpu, int opcode)
    {
        int target = IoAddress5(cpu, opcode);
        int mask = 1 << (opcode & 7);
        int R = cpu.ReadData(target);
        cpu.WriteData(target, (byte)(R & ~mask), (byte)mask);
        cpu.Cycles += cpu.Core.SetBitCycles - 1;
    }

    /* COM, 1001 010d dddd 0000 */
    internal static void Com(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int d = Rd(opcode);
        int R = 255 - data[d];
        data[d] = (byte)R;
        int sreg = (data[Sreg] & 0xE1) | FlagC;
        sreg |= 0 == R ? FlagZ : 0;
        sreg |= 0 != (128 & R) ? FlagN : 0;
        sreg |= SignFlag(sreg);
        data[Sreg] = (byte)sreg;
    }

    /* CP, 0001 01rd dddd rrrr */
    internal static void Cp(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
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

    /* CPC, 0000 01rd dddd rrrr */
    internal static void Cpc(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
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

    /* CPI, 0011 KKKK dddd KKKK */
    internal static void Cpi(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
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

    /* CPSE, 0001 00rd dddd rrrr */
    internal static void Cpse(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        SkipNextIf(cpu, data[Rd(opcode)] == data[Rr(opcode)]);
    }

    /* DEC, 1001 010d dddd 1010 */
    internal static void Dec(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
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

    /* EICALL, 1001 0101 0001 1001 */
    internal static void Eicall(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int eind = data[Eind];
        PushReturnAddress(cpu, cpu.PC + 1, true);
        cpu.PC = ((eind << 16) | cpu.Pair(ZL)) - 1;
        cpu.Cycles += cpu.Core.ExtendedCallCycles - 1;
    }

    /* EIJMP, 1001 0100 0001 1001 */
    internal static void Eijmp(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int eind = data[Eind];
        cpu.PC = ((eind << 16) | cpu.Pair(ZL)) - 1;
        ++cpu.Cycles;
    }

    /* ELPM, 1001 0101 1101 1000 */
    internal static void Elpm(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int rampz = data[Rampz];
        data[0] = cpu.LpmByte((rampz << 16) | cpu.Pair(ZL));
        cpu.Cycles += 2;
    }

    /* ELPM(REG), 1001 000d dddd 0110 */
    internal static void ElpmRegister(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int rampz = data[Rampz];
        data[Rd(opcode)] = cpu.LpmByte((rampz << 16) | cpu.Pair(ZL));
        cpu.Cycles += 2;
    }

    /* ELPM(INC), 1001 000d dddd 0111 */
    internal static void ElpmIncrement(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int rampz = data[Rampz];
        int i = cpu.Pair(ZL);
        data[Rd(opcode)] = cpu.LpmByte((rampz << 16) | i);
        cpu.SetPair(ZL, i + 1);
        if (0xFFFF == i)
        {
            // RAMPZ wraps at the number of 64 KB flash pages (avr8js computes NaN, stored as 0, when flash is
            // smaller than 64 KB).
            int pages = cpu.ProgramBytesLength >> 16;
            data[Rampz] = (byte)(0 == pages ? 0 : (rampz + 1) % pages);
        }
        cpu.Cycles += 2;
    }

    /* EOR, 0010 01rd dddd rrrr */
    internal static void Eor(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int R = data[Rd(opcode)] ^ data[Rr(opcode)];
        data[Rd(opcode)] = (byte)R;
        int sreg = data[Sreg] & 0xE1;
        sreg |= 0 == R ? FlagZ : 0;
        sreg |= 0 != (128 & R) ? FlagN : 0;
        sreg |= SignFlag(sreg);
        data[Sreg] = (byte)sreg;
    }

    /* FMUL, 0000 0011 0ddd 1rrr */
    internal static void Fmul(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int v1 = data[((opcode & 0x70) >> 4) + 16];
        int v2 = data[(opcode & 7) + 16];
        int R = (v1 * v2) << 1;
        cpu.SetPair(0, R);
        data[Sreg] = (byte)((data[Sreg] & 0xFC)
            | (0 != (0xFFFF & R) ? 0 : FlagZ)
            | (0 != ((v1 * v2) & 0x8000) ? FlagC : 0));
        ++cpu.Cycles;
    }

    /* FMULS, 0000 0011 1ddd 0rrr */
    internal static void Fmuls(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int v1 = (sbyte)data[((opcode & 0x70) >> 4) + 16];
        int v2 = (sbyte)data[(opcode & 7) + 16];
        int R = (v1 * v2) << 1;
        cpu.SetPair(0, R);
        data[Sreg] = (byte)((data[Sreg] & 0xFC)
            | (0 != (0xFFFF & R) ? 0 : FlagZ)
            | (0 != ((v1 * v2) & 0x8000) ? FlagC : 0));
        ++cpu.Cycles;
    }

    /* FMULSU, 0000 0011 1ddd 1rrr */
    internal static void Fmulsu(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int v1 = (sbyte)data[((opcode & 0x70) >> 4) + 16];
        int v2 = data[(opcode & 7) + 16];
        int R = (v1 * v2) << 1;
        cpu.SetPair(0, R);
        data[Sreg] = (byte)((data[Sreg] & 0xFC)
            | (0 != (0xFFFF & R) ? 0 : FlagZ)
            | (0 != ((v1 * v2) & 0x8000) ? FlagC : 0));
        ++cpu.Cycles;
    }

    /* ICALL, 1001 0101 0000 1001 */
    internal static void Icall(AvrCpu cpu, int opcode)
    {
        PushReturnAddress(cpu, cpu.PC + 1, cpu.Pc22Bits);
        cpu.PC = cpu.Pair(ZL) - 1;
        cpu.Cycles += cpu.Core.RelativeCallCycles - (cpu.Pc22Bits ? 0 : 1);
    }

    /* IJMP, 1001 0100 0000 1001 */
    internal static void Ijmp(AvrCpu cpu, int opcode)
    {
        cpu.PC = cpu.Pair(ZL) - 1;
        ++cpu.Cycles;
    }

    /* IN, 1011 0AAd dddd AAAA */
    internal static void In(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        data[Rd(opcode)] = cpu.ReadData(IoAddress6(cpu, opcode));
    }

    /* INC, 1001 010d dddd 0011 */
    internal static void Inc(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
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

    /* JMP, 1001 010k kkkk 110k kkkk kkkk kkkk kkkk */
    internal static void Jmp(AvrCpu cpu, int opcode)
    {
        cpu.PC = (cpu.ProgramWord(cpu.PC + 1) | ((opcode & 1) << 16) | ((opcode & 0x1F0) << 13)) - 1;
        cpu.Cycles += 2;
    }

    /* LAC, 1001 001r rrrr 0110 */
    internal static void Lac(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int r = Rd(opcode);
        int clear = data[r];
        int z = cpu.Pair(ZL);
        byte value = cpu.ReadData(z);
        cpu.WriteData(z, (byte)(value & (255 - clear)));
        data[r] = value;
    }

    /* LAS, 1001 001r rrrr 0101 */
    internal static void Las(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int r = Rd(opcode);
        int set = data[r];
        int z = cpu.Pair(ZL);
        byte value = cpu.ReadData(z);
        cpu.WriteData(z, (byte)(value | set));
        data[r] = value;
    }

    /* LAT, 1001 001r rrrr 0111 */
    internal static void Lat(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int r = data[Rd(opcode)];
        int z = cpu.Pair(ZL);
        byte R = cpu.ReadData(z);
        cpu.WriteData(z, (byte)(r ^ R));
        data[Rd(opcode)] = R;
    }

    /* LDI, 1110 KKKK dddd KKKK */
    internal static void Ldi(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        data[RdHigh(opcode)] = (byte)K8(opcode);
    }

    /* LDS, 1001 000d dddd 0000 kkkk kkkk kkkk kkkk */
    internal static void Lds(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        cpu.Cycles += cpu.Core.LoadDirectCycles - 1;
        data[Rd(opcode)] = cpu.ReadData(cpu.ProgramWord(cpu.PC + 1));
        ++cpu.PC;
    }

    /* LDX, 1001 000d dddd 1100 */
    internal static void LdX(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        ++cpu.Cycles;
        data[Rd(opcode)] = cpu.ReadData(cpu.Pair(XL));
    }

    /* LDX(INC), 1001 000d dddd 1101 */
    internal static void LdXIncrement(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int x = cpu.Pair(XL);
        ++cpu.Cycles;
        data[Rd(opcode)] = cpu.ReadData(x);
        cpu.SetPair(XL, x + 1);
    }

    /* LDX(DEC), 1001 000d dddd 1110 */
    internal static void LdXDecrement(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int x = cpu.Pair(XL) - 1;
        cpu.SetPair(XL, x);
        ++cpu.Cycles;
        data[Rd(opcode)] = cpu.ReadData(x);
    }

    /* LDY(INC), 1001 000d dddd 1001 */
    internal static void LdYIncrement(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int y = cpu.Pair(YL);
        ++cpu.Cycles;
        data[Rd(opcode)] = cpu.ReadData(y);
        cpu.SetPair(YL, y + 1);
    }

    /* LDY(DEC), 1001 000d dddd 1010 */
    internal static void LdYDecrement(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int y = cpu.Pair(YL) - 1;
        cpu.SetPair(YL, y);
        ++cpu.Cycles;
        data[Rd(opcode)] = cpu.ReadData(y);
    }

    /* LDDY, 10q0 qq0d dddd 1qqq */
    internal static void LddY(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        ++cpu.Cycles;
        data[Rd(opcode)] = cpu.ReadData(cpu.Pair(YL) + Displacement(opcode));
    }

    /* LDZ(INC), 1001 000d dddd 0001 */
    internal static void LdZIncrement(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int z = cpu.Pair(ZL);
        ++cpu.Cycles;
        data[Rd(opcode)] = cpu.ReadData(z);
        cpu.SetPair(ZL, z + 1);
    }

    /* LDZ(DEC), 1001 000d dddd 0010 */
    internal static void LdZDecrement(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int z = cpu.Pair(ZL) - 1;
        cpu.SetPair(ZL, z);
        ++cpu.Cycles;
        data[Rd(opcode)] = cpu.ReadData(z);
    }

    /* LDDZ, 10q0 qq0d dddd 0qqq */
    internal static void LddZ(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        ++cpu.Cycles;
        data[Rd(opcode)] = cpu.ReadData(cpu.Pair(ZL) + Displacement(opcode));
    }

    /* LPM, 1001 0101 1100 1000 */
    internal static void Lpm(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        data[0] = cpu.LpmByte(cpu.Pair(ZL));
        cpu.Cycles += 2;
    }

    /* LPM(REG), 1001 000d dddd 0100 */
    internal static void LpmRegister(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        data[Rd(opcode)] = cpu.LpmByte(cpu.Pair(ZL));
        cpu.Cycles += 2;
    }

    /* LPM(INC), 1001 000d dddd 0101 */
    internal static void LpmIncrement(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int i = cpu.Pair(ZL);
        data[Rd(opcode)] = cpu.LpmByte(i);
        cpu.SetPair(ZL, i + 1);
        cpu.Cycles += 2;
    }

    /* LSR, 1001 010d dddd 0110 */
    internal static void Lsr(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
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

    /* MOV, 0010 11rd dddd rrrr */
    internal static void Mov(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        data[Rd(opcode)] = data[Rr(opcode)];
    }

    /* MOVW, 0000 0001 dddd rrrr */
    internal static void Movw(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int r2 = 2 * (opcode & 0xF);
        int d2 = 2 * ((opcode & 0xF0) >> 4);
        data[d2] = data[r2];
        data[d2 + 1] = data[r2 + 1];
    }

    /* MUL, 1001 11rd dddd rrrr */
    internal static void Mul(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int R = data[Rd(opcode)] * data[Rr(opcode)];
        cpu.SetPair(0, R);
        data[Sreg] = (byte)((data[Sreg] & 0xFC)
            | (0 != (0xFFFF & R) ? 0 : FlagZ)
            | (0 != (0x8000 & R) ? FlagC : 0));
        ++cpu.Cycles;
    }

    /* MULS, 0000 0010 dddd rrrr */
    internal static void Muls(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int R = (sbyte)data[RdHigh(opcode)] * (sbyte)data[(opcode & 0xF) + 16];
        cpu.SetPair(0, R);
        data[Sreg] = (byte)((data[Sreg] & 0xFC)
            | (0 != (0xFFFF & R) ? 0 : FlagZ)
            | (0 != (0x8000 & R) ? FlagC : 0));
        ++cpu.Cycles;
    }

    /* MULSU, 0000 0011 0ddd 0rrr */
    internal static void Mulsu(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int R = (sbyte)data[((opcode & 0x70) >> 4) + 16] * data[(opcode & 7) + 16];
        cpu.SetPair(0, R);
        data[Sreg] = (byte)((data[Sreg] & 0xFC)
            | (0 != (0xFFFF & R) ? 0 : FlagZ)
            | (0 != (0x8000 & R) ? FlagC : 0));
        ++cpu.Cycles;
    }

    /* NEG, 1001 010d dddd 0001 */
    internal static void Neg(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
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

    /* NOP, 0000 0000 0000 0000 */
    internal static void Nop(AvrCpu cpu, int opcode)
    {
    }

    /* BREAK, 1001 0101 1001 1000: NOP with on-chip debugging off; a debugger halts before it */
    internal static void Break(AvrCpu cpu, int opcode)
    {
    }

    /* OR, 0010 10rd dddd rrrr */
    internal static void Or(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int R = data[Rd(opcode)] | data[Rr(opcode)];
        data[Rd(opcode)] = (byte)R;
        int sreg = data[Sreg] & 0xE1;
        sreg |= 0 == R ? FlagZ : 0;
        sreg |= 0 != (128 & R) ? FlagN : 0;
        sreg |= SignFlag(sreg);
        data[Sreg] = (byte)sreg;
    }

    /* SBR (ORI), 0110 KKKK dddd KKKK */
    internal static void Ori(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int R = data[RdHigh(opcode)] | K8(opcode);
        data[RdHigh(opcode)] = (byte)R;
        int sreg = data[Sreg] & 0xE1;
        sreg |= 0 == R ? FlagZ : 0;
        sreg |= 0 != (128 & R) ? FlagN : 0;
        sreg |= SignFlag(sreg);
        data[Sreg] = (byte)sreg;
    }

    /* OUT, 1011 1AAr rrrr AAAA */
    internal static void Out(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        cpu.WriteData(IoAddress6(cpu, opcode), data[Rd(opcode)]);
    }

    /* POP, 1001 000d dddd 1111 */
    internal static void Pop(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int value = cpu.SP + 1;
        cpu.SP = value;
        data[Rd(opcode)] = cpu.ReadStack(value, oneByte: true);
        ++cpu.Cycles;
    }

    /* PUSH, 1001 001d dddd 1111 */
    internal static void Push(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int value = cpu.SP;
        cpu.WriteStack(value, data[Rd(opcode)], oneByte: true);
        cpu.SP = value - 1;
        cpu.Cycles += cpu.Core.PushCycles - 1;
    }

    /* RCALL, 1101 kkkk kkkk kkkk */
    internal static void Rcall(AvrCpu cpu, int opcode)
    {
        int k = (opcode & 0x7FF) - (0 != (opcode & 0x800) ? 0x800 : 0);
        PushReturnAddress(cpu, cpu.PC + 1, cpu.Pc22Bits);
        cpu.PC += k;
        cpu.Cycles += cpu.Core.RelativeCallCycles - (cpu.Pc22Bits ? 0 : 1);
    }

    /* RET, 1001 0101 0000 1000 */
    internal static void Ret(AvrCpu cpu, int opcode)
    {
        PopReturnAddress(cpu);
        cpu.Cycles += cpu.Pc22Bits ? 4 : 3;
    }

    /* RETI, 1001 0101 0001 1000 */
    internal static void Reti(AvrCpu cpu, int opcode)
    {
        PopReturnAddress(cpu);
        cpu.Cycles += cpu.Pc22Bits ? 4 : 3;
        cpu.InterruptUnit.Leave(cpu);
        // One more instruction runs after RETI before any pending interrupt.
        cpu.DeferInterruptsOneInstruction();
    }

    /* RJMP, 1100 kkkk kkkk kkkk */
    internal static void Rjmp(AvrCpu cpu, int opcode)
    {
        cpu.PC += (opcode & 0x7FF) - (0 != (opcode & 0x800) ? 0x800 : 0);
        ++cpu.Cycles;
    }

    /* ROR, 1001 010d dddd 0111 */
    internal static void Ror(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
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

    /* SBC, 0000 10rd dddd rrrr */
    internal static void Sbc(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int val1 = data[Rd(opcode)];
        int val2 = data[Rr(opcode)];
        data[Rd(opcode)] = (byte)SubtractWithCarry(data, val1, val2);
    }

    /* SBCI, 0100 KKKK dddd KKKK */
    internal static void Sbci(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int val1 = data[RdHigh(opcode)];
        int val2 = K8(opcode);
        data[RdHigh(opcode)] = (byte)SubtractWithCarry(data, val1, val2);
    }

    /* SBI, 1001 1010 AAAA Abbb */
    internal static void Sbi(AvrCpu cpu, int opcode)
    {
        int target = IoAddress5(cpu, opcode);
        int mask = 1 << (opcode & 7);
        cpu.WriteData(target, (byte)(cpu.ReadData(target) | mask), (byte)mask);
        cpu.Cycles += cpu.Core.SetBitCycles - 1;
    }

    /* SBIC, 1001 1001 AAAA Abbb */
    internal static void Sbic(AvrCpu cpu, int opcode)
    {
        int value = cpu.ReadData(IoAddress5(cpu, opcode));
        SkipNextIf(cpu, 0 == (value & (1 << (opcode & 7))));
    }

    /* SBIS, 1001 1011 AAAA Abbb */
    internal static void Sbis(AvrCpu cpu, int opcode)
    {
        int value = cpu.ReadData(IoAddress5(cpu, opcode));
        SkipNextIf(cpu, 0 != (value & (1 << (opcode & 7))));
    }

    /* SBIW, 1001 0111 KKdd KKKK */
    internal static void Sbiw(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int i = 2 * ((opcode & 0x30) >> 4) + 24;
        int a = cpu.Pair(i);
        int l = K6(opcode);
        int R = a - l;
        cpu.SetPair(i, R);
        int sreg = data[Sreg] & 0xE0; // SBIW does not change H.
        sreg |= 0 == R ? FlagZ : 0;
        sreg |= 0 != (0x8000 & R) ? FlagN : 0;
        sreg |= 0 != (a & ~R & 0x8000) ? FlagV : 0;
        sreg |= SignFlag(sreg);
        sreg |= l > a ? FlagC : 0;
        data[Sreg] = (byte)sreg;
        ++cpu.Cycles;
    }

    /* SBRC, 1111 110r rrrr 0bbb */
    internal static void Sbrc(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        SkipNextIf(cpu, 0 == (data[Rd(opcode)] & (1 << (opcode & 7))));
    }

    /* SBRS, 1111 111r rrrr 0bbb */
    internal static void Sbrs(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        SkipNextIf(cpu, 0 != (data[Rd(opcode)] & (1 << (opcode & 7))));
    }

    /* SLEEP, 1001 0101 1000 1000 */
    internal static void Sleep(AvrCpu cpu, int opcode)
    {
        var sleepControl = cpu.SleepControl;
        byte control = cpu.Bus.Peek(sleepControl.Address);
        if (0 != (control & sleepControl.EnableMask))
        {
            cpu.SleepMode = sleepControl.Mode(control);
            cpu.Sleeping = true;
        }
    }

    /* SPM, 1001 0101 1110 1000: 4 cycles, measured on the ATmega328P and ATmega2560 */
    internal static void Spm(AvrCpu cpu, int opcode)
    {
        cpu.SpmHook?.Invoke(cpu.PC);
        cpu.Cycles += 3;
    }

    /* SPM(INC), 1001 0101 1111 1000 (AVRxm and AVRxt cores only) */
    internal static void SpmIncrement(AvrCpu cpu, int opcode)
    {
        cpu.SpmHook?.Invoke(cpu.PC);
        cpu.SetPair(ZL, cpu.Pair(ZL) + 2);
        cpu.Cycles += 3;
    }

    /* STS, 1001 001d dddd 0000 kkkk kkkk kkkk kkkk */
    internal static void Sts(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        byte value = data[Rd(opcode)];
        int addr = cpu.ProgramWord(cpu.PC + 1);
        cpu.WriteData(addr, value);
        ++cpu.PC;
        ++cpu.Cycles;
    }

    /* STX, 1001 001r rrrr 1100 */
    internal static void StX(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        cpu.WriteData(cpu.Pair(XL), data[Rd(opcode)]);
        cpu.Cycles += cpu.Core.StoreCycles - 1;
    }

    /* STX(INC), 1001 001r rrrr 1101 */
    internal static void StXIncrement(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int x = cpu.Pair(XL);
        cpu.WriteData(x, data[Rd(opcode)]);
        cpu.SetPair(XL, x + 1);
        cpu.Cycles += cpu.Core.StoreCycles - 1;
    }

    /* STX(DEC), 1001 001r rrrr 1110 */
    internal static void StXDecrement(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        byte i = data[Rd(opcode)];
        int x = cpu.Pair(XL) - 1;
        cpu.SetPair(XL, x);
        cpu.WriteData(x, i);
        cpu.Cycles += cpu.Core.StoreCycles - 1;
    }

    /* STY(INC), 1001 001r rrrr 1001 */
    internal static void StYIncrement(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        byte i = data[Rd(opcode)];
        int y = cpu.Pair(YL);
        cpu.WriteData(y, i);
        cpu.SetPair(YL, y + 1);
        cpu.Cycles += cpu.Core.StoreCycles - 1;
    }

    /* STY(DEC), 1001 001r rrrr 1010 */
    internal static void StYDecrement(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        byte i = data[Rd(opcode)];
        int y = cpu.Pair(YL) - 1;
        cpu.SetPair(YL, y);
        cpu.WriteData(y, i);
        cpu.Cycles += cpu.Core.StoreCycles - 1;
    }

    /* STDY, 10q0 qq1r rrrr 1qqq */
    internal static void StdY(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        cpu.WriteData(cpu.Pair(YL) + Displacement(opcode), data[Rd(opcode)]);
        cpu.Cycles += cpu.Core.StoreCycles - 1;
    }

    /* STZ(INC), 1001 001r rrrr 0001 */
    internal static void StZIncrement(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int z = cpu.Pair(ZL);
        cpu.WriteData(z, data[Rd(opcode)]);
        cpu.SetPair(ZL, z + 1);
        cpu.Cycles += cpu.Core.StoreCycles - 1;
    }

    /* STZ(DEC), 1001 001r rrrr 0010 */
    internal static void StZDecrement(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        byte i = data[Rd(opcode)];
        int z = cpu.Pair(ZL) - 1;
        cpu.SetPair(ZL, z);
        cpu.WriteData(z, i);
        cpu.Cycles += cpu.Core.StoreCycles - 1;
    }

    /* STDZ, 10q0 qq1r rrrr 0qqq */
    internal static void StdZ(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        cpu.WriteData(cpu.Pair(ZL) + Displacement(opcode), data[Rd(opcode)]);
        cpu.Cycles += cpu.Core.StoreCycles - 1;
    }

    /* SUB, 0001 10rd dddd rrrr */
    internal static void Sub(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int val1 = data[Rd(opcode)];
        int val2 = data[Rr(opcode)];
        data[Rd(opcode)] = (byte)Subtract(data, val1, val2);
    }

    /* SUBI, 0101 KKKK dddd KKKK */
    internal static void Subi(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int val1 = data[RdHigh(opcode)];
        int val2 = K8(opcode);
        data[RdHigh(opcode)] = (byte)Subtract(data, val1, val2);
    }

    /* SWAP, 1001 010d dddd 0010 */
    internal static void Swap(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int d = Rd(opcode);
        int i = data[d];
        data[d] = (byte)(((15 & i) << 4) | ((240 & i) >> 4));
    }

    /* WDR, 1001 0101 1010 1000 */
    internal static void Wdr(AvrCpu cpu, int opcode)
    {
        cpu.OnWatchdogReset();
    }

    /* XCH, 1001 001r rrrr 0100 */
    internal static void Xch(AvrCpu cpu, int opcode)
    {
        byte[] data = cpu.Registers;
        int r = Rd(opcode);
        byte val1 = data[r];
        int z = cpu.Pair(ZL);
        byte val2 = cpu.Peek(z);
        cpu.Poke(z, val1);
        data[r] = val2;
    }
}
