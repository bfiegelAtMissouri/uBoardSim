// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Armv8-M Architecture Reference Manual (DDI 0553), chapter C2.4 (32-bit encodings) and chapter C2.4.x
// (the DSP extension).

using System.Buffers.Binary;
using System.Numerics;

namespace UBoardSim.Arm;

public sealed partial class CortexM33
{
    bool exclusiveSet, exclusiveSupported;
    uint exclusiveAddress;

    /// <summary>ThumbExpandImm_C: the modified immediate of i:imm3:imm8, with the carry out.</summary>
    (uint Value, bool Carry) ThumbExpandImm(uint imm12)
    {
        uint imm8 = imm12 & 0xFF;
        if (0 == (imm12 >> 10))
        {
            uint value = ((imm12 >> 8) & 3) switch
            {
                0 => imm8,
                1 => imm8 << 16 | imm8,
                2 => imm8 << 24 | imm8 << 8,
                _ => imm8 * 0x0101_0101,
            };
            return (value, c);
        }
        uint rotated = BitOperations.RotateRight(0x80 | (imm12 & 0x7F), (int)(imm12 >> 7));
        return (rotated, 0 != (rotated & 0x8000_0000));
    }

    int Execute32(uint address, ushort first, ushort second)
    {
        r[15] = address + 4;
        uint op1 = (uint)(first >> 11) & 3;
        uint op2 = (uint)(first >> 4) & 0x7F;
        switch (op1)
        {
            case 1:
                if (SecureGateway == first && SecureGateway == second) return EnterSecureGateway(address);
                if (0 == (op2 & 0x64)) return LoadStoreMultiple(address, first, second);
                if (0x04 == (op2 & 0x64)) return LoadStoreDualExclusive(address, first, second);
                if (0x20 == (op2 & 0x60)) return DataProcessingShifted(address, first, second);
                return Coprocessor(address, first, second);
            case 2:
                if (0 != (second & 0x8000)) return BranchesAndControl(address, first, second);
                return 0 == (op2 & 0x20) ? DataProcessingModified(address, first, second) : DataProcessingPlain(address, first, second);
            default:
                if (0 != (op2 & 0x40)) return Coprocessor(address, first, second);
                if (0 == (op2 & 0x71)) return StoreSingle(address, first, second);
                if (0x01 == (op2 & 0x67) || 0x03 == (op2 & 0x67) || 0x05 == (op2 & 0x67)) return LoadSingle(address, first, second);
                if (0x20 == (op2 & 0x70)) return DataProcessingRegister(address, first, second);
                if (0x30 == (op2 & 0x78)) return Multiply(address, first, second);
                if (0x38 == (op2 & 0x78)) return LongMultiplyDivide(address, first, second);
                return Undefined(address, first);
        }
    }

    /// <summary>Writes an ALU result to Rd: PC branches (ALUWritePC), SP keeps word alignment.</summary>
    int WriteAluResult(int rd, uint value)
    {
        if (15 == rd)
        {
            flowChanged = true;
            r[15] = value & ~1u;
            return 2;
        }
        WriteRegister(rd, value);
        return 1;
    }

    /// <summary>The ALU operations of the modified-immediate and shifted-register encodings.</summary>
    int AluOperation(uint address, uint operation, bool setFlags, int rn, int rd, uint operand, bool shiftCarry, ushort first)
    {
        uint a = Operand(rn, address);
        uint result;
        switch (operation)
        {
            case 0b0000: result = a & operand; break;
            case 0b0001: result = a & ~operand; break;
            case 0b0010: result = 15 == rn ? operand : a | operand; break;
            case 0b0011: result = 15 == rn ? ~operand : a | ~operand; break;
            case 0b0100: result = a ^ operand; break;
            case 0b1000: return WriteAluArithmetic(rd, AddWithCarry(a, operand, false), setFlags);
            case 0b1010: return WriteAluArithmetic(rd, AddWithCarry(a, operand, c), setFlags);
            case 0b1011: return WriteAluArithmetic(rd, AddWithCarry(a, ~operand, c), setFlags);
            case 0b1101: return WriteAluArithmetic(rd, AddWithCarry(a, ~operand, true), setFlags);
            case 0b1110: return WriteAluArithmetic(rd, AddWithCarry(operand, ~a, true), setFlags);
            default: return Undefined(address, first);
        }
        // TST and TEQ have Rd 15 with S: no result.
        int cycles = 15 == rd && setFlags ? 1 : WriteAluResult(rd, result);
        if (setFlags)
        {
            SetNz(result);
            c = shiftCarry;
        }
        return cycles;
    }

    int WriteAluArithmetic(int rd, (uint Result, bool Carry, bool Overflow) sum, bool setFlags)
    {
        // CMP and CMN have Rd 15 with S.
        int cycles = 15 == rd && setFlags ? 1 : WriteAluResult(rd, sum.Result);
        if (setFlags)
        {
            SetNz(sum.Result);
            c = sum.Carry;
            v = sum.Overflow;
        }
        return cycles;
    }

    int DataProcessingModified(uint address, ushort first, ushort second)
    {
        uint imm12 = (uint)((first >> 10) & 1) << 11 | (uint)((second >> 12) & 7) << 8 | (uint)(second & 0xFF);
        var (operand, carry) = ThumbExpandImm(imm12);
        return AluOperation(address, (uint)(first >> 5) & 15, 0 != (first & 0x10), first & 15, (second >> 8) & 15, operand, carry, first);
    }

    int DataProcessingShifted(uint address, ushort first, ushort second)
    {
        uint operation = (uint)(first >> 5) & 15;
        int rn = first & 15, rd = (second >> 8) & 15, rm = second & 15;
        uint imm5 = (uint)((second >> 12) & 7) << 2 | (uint)((second >> 6) & 3);
        uint type = (uint)(second >> 4) & 3;
        if (0b0110 == operation)
        {
            // PKHBT and PKHTB.
            uint shifted = 0 == type ? r[rm] << (int)imm5 : (uint)((int)r[rm] >> (int)(0 == imm5 ? 31 : imm5));
            r[rd] = 0 == type ? (r[rn] & 0xFFFF) | (shifted & 0xFFFF_0000) : (r[rn] & 0xFFFF_0000) | (shifted & 0xFFFF);
            return 1;
        }
        var (kind, amount) = DecodeImmShift(type, imm5);
        var (operand, carry) = Shift(kind, Operand(rm, address), amount, c);
        return AluOperation(address, operation, 0 != (first & 0x10), rn, rd, operand, carry, first);
    }

    int DataProcessingPlain(uint address, ushort first, ushort second)
    {
        uint operation = (uint)(first >> 4) & 0x1F;
        int rn = first & 15, rd = (second >> 8) & 15;
        uint imm12 = (uint)((first >> 10) & 1) << 11 | (uint)((second >> 12) & 7) << 8 | (uint)(second & 0xFF);
        uint imm3imm2 = (uint)((second >> 12) & 7) << 2 | (uint)((second >> 6) & 3);
        uint widthField = (uint)(second & 0x1F);
        switch (operation)
        {
            case 0b00000:
                return WriteAluResult(rd, 15 == rn ? ((address + 4) & ~3u) + imm12 : r[rn] + imm12);
            case 0b01010:
                return WriteAluResult(rd, 15 == rn ? ((address + 4) & ~3u) - imm12 : r[rn] - imm12);
            case 0b00100:
                r[rd] = (uint)(first & 15) << 12 | imm12;
                return 1;
            case 0b01100:
                r[rd] = (r[rd] & 0xFFFF) | ((uint)(first & 15) << 12 | imm12) << 16;
                return 1;
            case 0b10000: case 0b10010:
                if (0b10010 == operation && 0 == imm3imm2)
                {
                    r[rd] = SaturateHalves(r[rn], (int)widthField + 1, true);
                    return 1;
                }
                r[rd] = SignedSaturate((long)(int)Shift(0 != (first & 0x20) ? 2 : 0, r[rn], imm3imm2, c).Result, (int)widthField + 1);
                return 1;
            case 0b11000: case 0b11010:
                if (0b11010 == operation && 0 == imm3imm2)
                {
                    r[rd] = SaturateHalves(r[rn], (int)widthField, false);
                    return 1;
                }
                r[rd] = UnsignedSaturate((long)(int)Shift(0 != (first & 0x20) ? 2 : 0, r[rn], imm3imm2, c).Result, (int)widthField);
                return 1;
            case 0b10100: case 0b11100:
            {
                int width = (int)widthField + 1;
                uint field = (r[rn] >> (int)imm3imm2) & (32 == width ? 0xFFFF_FFFF : (1u << width) - 1);
                if (0b10100 == operation && 32 > width && 0 != (field & (1u << (width - 1)))) field |= ~((1u << width) - 1);
                r[rd] = field;
                return 1;
            }
            case 0b10110:
            {
                int lsb = (int)imm3imm2, msb = (int)widthField;
                if (msb < lsb) return Undefined(address, first);
                uint mask = (31 == msb - lsb ? 0xFFFF_FFFF : (1u << (msb - lsb + 1)) - 1) << lsb;
                uint source = 15 == rn ? 0 : r[rn] << lsb;
                r[rd] = (r[rd] & ~mask) | (source & mask);
                return 1;
            }
            default:
                return Undefined(address, first);
        }
    }

    uint SignedSaturate(long value, int bits)
    {
        long max = (1L << (bits - 1)) - 1, min = -(1L << (bits - 1));
        if (value > max) { q = true; return (uint)max; }
        if (value < min) { q = true; return (uint)min; }
        return (uint)value;
    }

    uint UnsignedSaturate(long value, int bits)
    {
        long max = (1L << bits) - 1;
        if (value > max) { q = true; return (uint)max; }
        if (0 > value) { q = true; return 0; }
        return (uint)value;
    }

    uint SaturateHalves(uint value, int bits, bool signed)
    {
        uint low = signed ? SignedSaturate((short)value, bits) : UnsignedSaturate((short)value, bits);
        uint high = signed ? SignedSaturate((short)(value >> 16), bits) : UnsignedSaturate((short)(value >> 16), bits);
        return (low & 0xFFFF) | high << 16;
    }

    int BranchesAndControl(uint address, ushort first, ushort second)
    {
        uint op1 = (uint)(second >> 12) & 7;
        uint op = (uint)(first >> 4) & 0x7F;
        if (0 == (op1 & 5) && 0x38 != (op & 0x38))
        {
            // B<cond> (T3).
            uint condition = (uint)(first >> 6) & 15;
            uint imm = (uint)((first >> 10) & 1) << 20 | (uint)((second >> 11) & 1) << 19 | (uint)((second >> 13) & 1) << 18
                | (uint)(first & 0x3F) << 12 | (uint)(second & 0x7FF) << 1;
            int offset = (int)(imm << 11) >> 11;
            if (!ConditionPassed(condition)) return 1;
            flowChanged = true;
            r[15] = address + 4 + (uint)offset;
            return 2;
        }
        if (0 != (op1 & 1))
        {
            // B (T4) and BL.
            uint sign = (uint)(first >> 10) & 1;
            uint i1 = ~((uint)(second >> 13) ^ sign) & 1, i2 = ~((uint)(second >> 11) ^ sign) & 1;
            uint value = sign << 24 | i1 << 23 | i2 << 22 | (uint)(first & 0x3FF) << 12 | (uint)(second & 0x7FF) << 1;
            int target = (int)(value << 7) >> 7;
            if (0 != (op1 & 4)) r[14] = (address + 4) | 1;
            flowChanged = true;
            r[15] = address + 4 + (uint)target;
            return 2;
        }
        if (0 != op1) return Undefined(address, first);
        switch (op)
        {
            case 0x38: case 0x39:
                WriteSpecial(second & 0xFF, r[first & 15], (uint)(second >> 10) & 3);
                return 1;
            case 0x3A:
                // NOP.W, YIELD.W, WFE.W, WFI.W, SEV.W: the same as the 16-bit hints.
                return Miscellaneous16(address, (ushort)(0xBF00 | (second & 0xF0)));
            case 0x3B:
                // CLREX, DSB, DMB, ISB.
                if (2 != ((second >> 4) & 15)) return 2;
                exclusiveSet = false;
                return 1;
            case 0x3E: case 0x3F:
                r[(second >> 8) & 15] = ReadSpecial(second & 0xFF);
                return 1;
            default:
                return Undefined(address, first);
        }
    }

    uint ReadSpecial(int sysm)
    {
        if (8 > sysm)
        {
            uint value = 0;
            if (0 != (sysm & 1)) value |= (uint)Ipsr;
            if (0 == (sysm & 4)) value |= Apsr;
            return value;
        }
        return sysm switch
        {
            8 => UsingPsp ? msp : r[13],
            9 => UsingPsp ? r[13] : psp,
            10 => mspLimit,
            11 => pspLimit,
            16 => Primask ? 1u : 0,
            17 or 18 => Basepri,
            19 => Faultmask ? 1u : 0,
            20 => Control,
            _ when 0 == (sysm & 0x80) || nonSecure => 0,
            0x88 => nonSecureBank.Msp,
            0x89 => nonSecureBank.Psp,
            0x8A => nonSecureBank.MspLimit,
            0x8B => nonSecureBank.PspLimit,
            0x90 => nonSecureBank.Primask ? 1u : 0,
            0x91 => nonSecureBank.Basepri,
            0x93 => nonSecureBank.Faultmask ? 1u : 0,
            0x94 => ControlOf(nonSecureBank, true),
            0x98 => NonSecureStackPointer,
            _ => 0,
        };
    }

    /// <summary>SP_NS: the stack pointer the Non-secure state would use in the present mode.</summary>
    ref uint NonSecureStackPointer => ref !HandlerMode && 0 != (nonSecureBank.Control & 2) ? ref nonSecureBank.Psp : ref nonSecureBank.Msp;

    /// <summary>MSR: <paramref name="mask"/> selects, for the APSR, the flags (bit 1) and GE bits (bit 0).</summary>
    void WriteSpecial(int sysm, uint value, uint mask)
    {
        if (8 > sysm)
        {
            if (0 == (sysm & 4))
            {
                if (0 != (mask & 2))
                {
                    n = 0 != (value & (1u << 31));
                    z = 0 != (value & (1u << 30));
                    c = 0 != (value & (1u << 29));
                    v = 0 != (value & (1u << 28));
                    q = 0 != (value & (1u << 27));
                }
                if (0 != (mask & 1)) ge = (value >> 16) & 0xF;
            }
            return;
        }
        if (!Privileged) return;
        mayHavePending = true;
        switch (sysm)
        {
            case 8:
                if (UsingPsp) msp = value & ~3u;
                else r[13] = value & ~3u;
                break;
            case 9:
                if (UsingPsp) r[13] = value & ~3u;
                else psp = value & ~3u;
                break;
            case 10: mspLimit = value & ~7u; break;
            case 11: pspLimit = value & ~7u; break;
            case 16: Primask = 0 != (value & 1); break;
            case 17: Basepri = value & (0xFFu << (8 - PriorityBits)) & 0xFF; break;
            case 18:
            {
                uint candidate = value & (0xFFu << (8 - PriorityBits)) & 0xFF;
                if (0 != candidate && (0 == Basepri || candidate < Basepri)) Basepri = candidate;
                break;
            }
            case 19:
                if (-1 < ExecutionPriority || 0 == (value & 1)) Faultmask = 0 != (value & 1);
                break;
            case >= 0x80 when !nonSecure: WriteNonSecureSpecial(sysm, value); break;
            case 20:
                // FPCA (bit 2) is writable in either mode; SPSEL (bit 1) only in thread mode.
                if (HandlerMode) Control = (Control & ~5u) | (value & 5);
                else
                {
                    SaveStackPointer();
                    Control = value & 0xF;
                    LoadStackPointer();
                }
                AccessRulesChanged();
                break;
        }
    }

    /// <summary>MSR of the Secure state to a Non-secure register.</summary>
    void WriteNonSecureSpecial(int sysm, uint value)
    {
        uint priorityValue = value & (0xFFu << (8 - PriorityBits)) & 0xFF;
        switch (sysm)
        {
            case 0x88: nonSecureBank.Msp = value & ~3u; break;
            case 0x89: nonSecureBank.Psp = value & ~3u; break;
            case 0x8A: nonSecureBank.MspLimit = value & ~7u; break;
            case 0x8B: nonSecureBank.PspLimit = value & ~7u; break;
            case 0x90: nonSecureBank.Primask = 0 != (value & 1); break;
            case 0x91: nonSecureBank.Basepri = priorityValue; break;
            case 0x93: nonSecureBank.Faultmask = 0 != (value & 1); break;
            case 0x94: SetControl(nonSecureBank, true, value); break;
            case 0x98: NonSecureStackPointer = value & ~3u; break;
        }
    }

    int LoadStoreMultiple(uint address, ushort first, ushort second)
    {
        uint op = (uint)(first >> 7) & 3;
        bool load = 0 != (first & 0x10), writeBack = 0 != (first & 0x20);
        int rn = first & 15;
        uint list = second;
        int count = BitOperations.PopCount(list);
        if (1 != op && 2 != op) return Undefined(address, first);
        uint start = 1 == op ? r[rn] : r[rn] - 4 * (uint)count;
        uint end = 1 == op ? r[rn] + 4 * (uint)count : r[rn] - 4 * (uint)count;
        if (writeBack) CheckStackLimit(rn, end);
        uint cursor = start;
        uint? newPc = null;
        bool baseLoaded = false;
        for (int i = 0; 16 > i; ++i)
        {
            if (0 == (list & (1u << i))) continue;
            if (load)
            {
                uint value = LoadAligned32(cursor);
                if (15 == i) newPc = value;
                else
                {
                    if (i == rn) baseLoaded = true;
                    SetRegister(i, value);
                    lateResults = Bit(i);
                }
            }
            else StoreAligned32(cursor, Operand(i, address));
            cursor += 4;
        }
        if (writeBack && !baseLoaded) r[rn] = end;
        int cycles = count;
        if (newPc is uint pc) cycles += 3 + BranchWritePc(pc);
        return cycles;
    }

    int LoadStoreDualExclusive(uint address, ushort first, ushort second)
    {
        uint op1 = (uint)(first >> 7) & 3, op2 = (uint)(first >> 4) & 3;
        int rn = first & 15, rt = (second >> 12) & 15, rt2 = (second >> 8) & 15, rd = second & 15;
        if (0 == op1 && 0 == op2)
        {
            if (0xF000 == (second & 0xF000))
            {
                // TT, TTT (unprivileged), and the Secure state's TTA and TTAT (of the Non-secure state).
                if (nonSecure && 0 != (second & 0x80)) return Undefined(address, first);
                r[rt2] = TestTarget(r[rn], 0 != (second & 0x40), 0 != (second & 0x80));
                return 1;
            }
            // STREX.
            uint target = r[rn] + (uint)(second & 0xFF) * 4;
            r[rt2] = StoreExclusive(target, r[rt], 4);
            return 0 == r[rt2] ? 2 : 1;
        }
        if (0 == op1 && 1 == op2)
        {
            uint target = r[rn] + (uint)(second & 0xFF) * 4;
            r[rt] = LoadExclusive(target, 4);
            LateResult(rt);
            return 1;
        }
        if (0 != (op1 & 2) || 2 == (op2 & 2) && 0 == (op1 & 2))
        {
            // LDRD and STRD (immediate), including the literal form.
            bool index = 0 != (first & 0x100), add = 0 != (first & 0x80), writeBack = 0 != (first & 0x20);
            bool load = 0 != (first & 0x10);
            uint offset = (uint)(second & 0xFF) * 4;
            uint baseValue = 15 == rn ? (address + 4) & ~3u : r[rn];
            uint offsetAddress = add ? baseValue + offset : baseValue - offset;
            uint target = index ? offsetAddress : baseValue;
            if (writeBack) CheckStackLimit(rn, offsetAddress);
            if (load)
            {
                uint low = LoadAligned32(target), high = LoadAligned32(target + 4);
                r[rt] = low;
                r[rt2] = high;
                LateResult(rt2);
            }
            else
            {
                StoreAligned32(target, r[rt]);
                StoreAligned32(target + 4, r[rt2]);
            }
            if (writeBack) r[rn] = offsetAddress;
            return 2;
        }
        // op1 01: table branch, byte and halfword exclusives, and the load-acquire and store-release instructions.
        uint op3 = (uint)(second >> 4) & 15;
        bool loadForm = 1 == op2;
        if (loadForm && 0 == op3)
        {
            uint target = Operand(rn, address) + r[rd];
            flowChanged = true;
            r[15] = address + 4 + 2 * Load8(target);
            return 4;
        }
        if (loadForm && 1 == op3)
        {
            uint target = Operand(rn, address) + 2 * r[rd];
            flowChanged = true;
            r[15] = address + 4 + 2 * Load16(target);
            return 4;
        }
        int size = (op3 & 3) switch { 0 => 1, 1 => 2, _ => 4 };
        switch (op3 >> 2)
        {
            case 1: // LDREXB, LDREXH, STREXB, STREXH
            case 3: // LDAEXB, LDAEXH, LDAEX, STLEXB, STLEXH, STLEX
                if (loadForm)
                {
                    r[rt] = LoadExclusive(r[rn], size);
                    LateResult(rt);
                }
                else
                {
                    r[rd] = StoreExclusive(r[rn], r[rt], size);
                    if (0 == r[rd]) return 2;
                }
                return 1;
            case 2: // LDAB, LDAH, LDA, STLB, STLH, STL
                if (loadForm)
                {
                    r[rt] = LoadSized(r[rn], size);
                    LateResult(rt);
                }
                else StoreSized(r[rn], r[rt], size);
                return 1;
            default:
                return Undefined(address, first);
        }
    }

    uint LoadSized(uint target, int size) => size switch
    {
        1 => Load8(target),
        2 => 0 != (target & 1) ? throw new UnalignedAccess() : Load16(target),
        _ => LoadAligned32(target),
    };

    void StoreSized(uint target, uint value, int size)
    {
        switch (size)
        {
            case 1: Store8(target, value); break;
            case 2:
                if (0 != (target & 1)) throw new UnalignedAccess();
                Store16(target, value);
                break;
            default: StoreAligned32(target, value); break;
        }
    }

    uint LoadExclusive(uint target, int size)
    {
        uint value = LoadSized(target, size);
        exclusiveSupported = null == ExclusiveRead || ExclusiveRead(target);
        exclusiveSet = true;
        exclusiveAddress = target;
        return value;
    }

    /// <summary>A store-exclusive: stores and returns 0 if this core's monitor still holds the address, else 1.
    /// </summary>
    uint StoreExclusive(uint target, uint value, int size)
    {
        if (!exclusiveSet || exclusiveAddress != target)
        {
            exclusiveSet = false;
            accessesMemory = true;
            return 1;
        }
        exclusiveSet = false;
        bool held = null == ExclusiveWrite || ExclusiveWrite(target);
        // Memory without exclusive accesses takes the write and still reports failure.
        if (held || !exclusiveSupported) StoreSized(target, value, size);
        return held ? 0u : 1;
    }

    /// <summary>
    /// The chip's global monitor of exclusive accesses, for a core that shares memory: called for the read of an LDREX, it
    /// reserves the address and returns true, or returns false where the memory takes no exclusive accesses. Null for a
    /// memory that nothing else writes: the core's own monitor decides alone.
    /// </summary>
    public Func<uint, bool>? ExclusiveRead { get; set; }

    /// <summary>With <see cref="ExclusiveRead"/>: the write of a STREX that the core's own monitor lets through. True if the
    /// global monitor holds the reservation too; it ends the reservation.</summary>
    public Func<uint, bool>? ExclusiveWrite { get; set; }

    int StoreSingle(uint address, ushort first, ushort second)
    {
        int size = (first >> 5) & 3;
        int rn = first & 15, rt = (second >> 12) & 15;
        if (3 == size || 15 == rn) return Undefined(address, first);
        uint target;
        uint? writeBack = null;
        if (0 != (first & 0x80)) target = r[rn] + (uint)(second & 0xFFF);
        else if (0 != (second & 0x800))
        {
            bool index = 0 != (second & 0x400), add = 0 != (second & 0x200), wback = 0 != (second & 0x100);
            SetUnprivilegedAccess(index && add && !wback);
            uint offset = (uint)(second & 0xFF);
            uint offsetAddress = add ? r[rn] + offset : r[rn] - offset;
            target = index ? offsetAddress : r[rn];
            if (wback)
            {
                CheckStackLimit(rn, offsetAddress);
                writeBack = offsetAddress;
            }
        }
        else if (0 == (second & 0xFC0)) target = r[rn] + (r[second & 15] << ((second >> 4) & 3));
        else return Undefined(address, first);
        uint value = r[rt];
        switch (size)
        {
            case 0: Store8(target, value); break;
            case 1: Store16(target, value); break;
            default: Store32(target, value); break;
        }
        if (writeBack is uint updated) r[rn] = updated;
        return 1;
    }

    int LoadSingle(uint address, ushort first, ushort second)
    {
        int size = (first >> 5) & 3;
        bool signed = 0 != (first & 0x100);
        int rn = first & 15, rt = (second >> 12) & 15;
        uint target;
        uint? writeBack = null;
        if (15 == rn)
        {
            uint offset = (uint)(second & 0xFFF);
            uint basis = (address + 4) & ~3u;
            target = 0 != (first & 0x80) ? basis + offset : basis - offset;
        }
        else if (0 != (first & 0x80)) target = r[rn] + (uint)(second & 0xFFF);
        else if (0 != (second & 0x800))
        {
            bool index = 0 != (second & 0x400), add = 0 != (second & 0x200), wback = 0 != (second & 0x100);
            SetUnprivilegedAccess(index && add && !wback);
            uint offset = (uint)(second & 0xFF);
            uint offsetAddress = add ? r[rn] + offset : r[rn] - offset;
            target = index ? offsetAddress : r[rn];
            if (wback)
            {
                CheckStackLimit(rn, offsetAddress);
                writeBack = offsetAddress;
            }
        }
        else if (0 == (second & 0xFC0)) target = r[rn] + (r[second & 15] << ((second >> 4) & 3));
        else return Undefined(address, first);
        // PLD and PLI: a byte or halfword load to PC is a hint.
        if (15 == rt && 2 != size) return 1;
        uint value = size switch
        {
            0 => signed ? (uint)(sbyte)Load8(target) : Load8(target),
            1 => signed ? (uint)(short)Load16(target) : Load16(target),
            _ => Load32(target),
        };
        if (writeBack is uint updated) r[rn] = updated;
        if (15 == rt) return 4 + BranchWritePc(value);
        SetRegister(rt, value);
        LateResult(rt);
        return 1;
    }

    int DataProcessingRegister(uint address, ushort first, ushort second)
    {
        uint op1 = (uint)(first >> 4) & 15, op2 = (uint)(second >> 4) & 15;
        int rn = first & 15, rd = (second >> 8) & 15, rm = second & 15;
        if (0 == (op1 & 8) && 0 == op2)
        {
            int kind = (int)(op1 >> 1) & 3;
            var (result, carry) = Shift(kind, r[rn], r[rm] & 0xFF, c);
            if (0 != (op1 & 1))
            {
                SetNz(result);
                c = carry;
            }
            r[rd] = result;
            return 1;
        }
        if (0 == (op1 & 8) && 0 != (op2 & 8))
        {
            // The extend instructions, with an add when Rn is not PC.
            uint rotated = BitOperations.RotateRight(r[rm], 8 * ((second >> 4) & 3));
            uint extended;
            switch (op1)
            {
                case 0: extended = (uint)(short)rotated; break;
                case 1: extended = rotated & 0xFFFF; break;
                case 2: extended = (uint)(short)(sbyte)rotated & 0xFFFF | (uint)(short)(sbyte)(rotated >> 16) << 16; break;
                case 3: extended = rotated & 0x00FF_00FF; break;
                case 4: extended = (uint)(sbyte)rotated; break;
                case 5: extended = rotated & 0xFF; break;
                default: return Undefined(address, first);
            }
            if (15 == rn) r[rd] = extended;
            else if (2 == op1 || 3 == op1)
                r[rd] = ((r[rn] + extended) & 0xFFFF) | ((r[rn] >> 16) + (extended >> 16)) << 16;
            else r[rd] = r[rn] + extended;
            return 1;
        }
        if (0 != (op1 & 8) && 0 == (op2 & 8)) return ParallelAddSubtract(op1 & 7, op2, r[rn], r[rm], rd);
        if (8 == (op1 & 0xC) && 8 == (op2 & 0xC))
        {
            uint a = r[rn], b = r[rm];
            switch (op1 & 3)
            {
                case 0:
                    // QADD, QDADD, QSUB, QDSUB Rd, Rm, Rn.
                    r[rd] = 0 == (op2 & 1) ? SaturatingAddSubtract(op2 & 3, b, a) : SaturatingDoubled(op2 & 3, b, a);
                    return 1;
                case 1:
                    r[rd] = (op2 & 3) switch
                    {
                        0 => BinaryPrimitives.ReverseEndianness(a),
                        1 => (a & 0xFF00_FF00) >> 8 | (a & 0x00FF_00FF) << 8,
                        2 => ReverseBits(a),
                        _ => (uint)(short)(ushort)((a & 0xFF) << 8 | (a >> 8) & 0xFF),
                    };
                    return 1;
                case 2:
                    if (0 != (op2 & 3)) return Undefined(address, first);
                    {
                        uint result = 0;
                        for (int lane = 0; 4 > lane; ++lane)
                            result |= (0 != (ge & (1u << lane)) ? a : b) & (0xFFu << (8 * lane));
                        r[rd] = result;
                    }
                    return 1;
                default:
                    if (0 != (op2 & 3)) return Undefined(address, first);
                    r[rd] = (uint)BitOperations.LeadingZeroCount(a);
                    return 1;
            }
        }
        return Undefined(address, first);
    }

    static uint ReverseBits(uint value)
    {
        uint result = 0;
        for (int i = 0; 32 > i; ++i) result |= ((value >> i) & 1) << (31 - i);
        return result;
    }

    /// <summary>QADD (0) and QSUB (2): Rm + Rn and Rm - Rn, saturated.</summary>
    uint SaturatingAddSubtract(uint operation, uint rmValue, uint rnValue) => 0 == operation
        ? SignedSaturate((long)(int)rmValue + (int)rnValue, 32)
        : SignedSaturate((long)(int)rmValue - (int)rnValue, 32);

    /// <summary>QDADD (1) and QDSUB (3): Rm plus or minus twice Rn, the doubling saturated too.</summary>
    uint SaturatingDoubled(uint operation, uint rmValue, uint rnValue)
    {
        long doubled = (int)SignedSaturate(2L * (int)rnValue, 32);
        return 1 == operation ? SignedSaturate((int)rmValue + doubled, 32) : SignedSaturate((int)rmValue - doubled, 32);
    }

    /// <summary>The parallel add and subtract instructions: <paramref name="operation"/> (hw1 bits 4 to 6) is ADD8,
    /// ADD16, ASX, -, SUB8, SUB16, SAX; <paramref name="variant"/> (hw2 bits 4 to 6) is signed with GE, saturating,
    /// halving, -, unsigned with GE, unsigned saturating, unsigned halving.</summary>
    int ParallelAddSubtract(uint operation, uint variant, uint a, uint b, int rd)
    {
        bool unsigned = 0 != (variant & 4);
        uint kind = variant & 3;
        bool bytes = 0 == (operation & 3) && 3 != operation;
        int lanes = bytes ? 4 : 2, laneBits = bytes ? 8 : 16;
        uint laneMask = bytes ? 0xFFu : 0xFFFFu;
        uint result = 0, newGe = 0;
        for (int lane = 0; lanes > lane; ++lane)
        {
            long x = Lane(a, lane, laneBits, unsigned), y;
            bool add;
            switch (operation)
            {
                case 0: case 1: y = Lane(b, lane, laneBits, unsigned); add = true; break;
                case 4: case 5: y = Lane(b, lane, laneBits, unsigned); add = false; break;
                case 2: // ASX: the low lane subtracts b's high half, the high lane adds b's low half.
                    y = Lane(b, 1 - lane, laneBits, unsigned);
                    add = 1 == lane;
                    break;
                case 6: // SAX
                    y = Lane(b, 1 - lane, laneBits, unsigned);
                    add = 0 == lane;
                    break;
                default: return Undefined(r[15] - 4, 0);
            }
            long sum = add ? x + y : x - y;
            long laneResult;
            switch (kind)
            {
                case 0:
                    laneResult = sum;
                    bool geBit = unsigned ? (add ? sum >= (1L << laneBits) : sum >= 0) : sum >= 0;
                    if (geBit) newGe |= bytes ? 1u << lane : 3u << (2 * lane);
                    break;
                case 1:
                    laneResult = unsigned
                        ? Math.Clamp(sum, 0, (1L << laneBits) - 1)
                        : Math.Clamp(sum, -(1L << (laneBits - 1)), (1L << (laneBits - 1)) - 1);
                    break;
                default:
                    laneResult = sum >> 1;
                    break;
            }
            result |= ((uint)laneResult & laneMask) << (lane * laneBits);
        }
        r[rd] = result;
        if (0 == kind) ge = newGe;
        return 1;
    }

    static long Lane(uint value, int lane, int bits, bool unsigned)
    {
        uint raw = (value >> (lane * bits)) & (8 == bits ? 0xFFu : 0xFFFFu);
        if (unsigned) return raw;
        return 8 == bits ? (sbyte)raw : (short)raw;
    }

    int Multiply(uint address, ushort first, ushort second)
    {
        uint op1 = (uint)(first >> 4) & 7, op2 = (uint)(second >> 4) & 3;
        int rn = first & 15, ra = (second >> 12) & 15, rd = (second >> 8) & 15, rm = second & 15;
        uint a = r[rn], b = r[rm];
        long accumulate = 15 == ra ? 0 : (int)r[ra];
        LateResult(rd);
        switch (op1)
        {
            case 0:
                if (0 == op2) r[rd] = a * b + (15 == ra ? 0 : r[ra]);
                else if (1 == op2) r[rd] = r[ra] - a * b;
                else return Undefined(address, first);
                return 1;
            case 1:
            {
                // SMLAxy / SMULxy: N (bit 5) and M (bit 4) pick the halves.
                long product = (long)(short)(0 != (op2 & 2) ? a >> 16 : a) * (short)(0 != (op2 & 1) ? b >> 16 : b);
                long total = product + accumulate;
                r[rd] = (uint)total;
                if (15 != ra && total != (int)total) q = true;
                return 1;
            }
            case 2: case 4:
            {
                // SMLAD / SMUAD (2) and SMLSD / SMUSD (4), with X (bit 4) swapping b's halves.
                if (0 != (op2 & 2)) return Undefined(address, first);
                uint bb = 0 != (op2 & 1) ? BitOperations.RotateRight(b, 16) : b;
                long low = (long)(short)a * (short)bb, high = (long)(short)(a >> 16) * (short)(bb >> 16);
                long total = (2 == op1 ? low + high : low - high) + accumulate;
                r[rd] = (uint)total;
                if (total != (int)total) q = true;
                return 1;
            }
            case 3:
            {
                // SMLAWy / SMULWy.
                if (0 != (op2 & 2)) return Undefined(address, first);
                long product = (long)(int)a * (short)(0 != (op2 & 1) ? b >> 16 : b);
                long total = (product >> 16) + accumulate;
                r[rd] = (uint)total;
                if (15 != ra && total != (int)total) q = true;
                return 1;
            }
            case 5: case 6:
            {
                // SMMLA / SMMUL (5) and SMMLS (6), with R (bit 4) rounding.
                if (0 != (op2 & 2)) return Undefined(address, first);
                long product = (long)(int)a * (int)b;
                long total = 5 == op1 ? ((long)accumulate << 32) + product : ((long)accumulate << 32) - product;
                if (0 != (op2 & 1)) total += 0x8000_0000L;
                r[rd] = (uint)(total >> 32);
                return 1;
            }
            case 7:
            {
                // USAD8 / USADA8.
                if (0 != op2) return Undefined(address, first);
                uint sum = 0;
                for (int lane = 0; 4 > lane; ++lane)
                    sum += (uint)Math.Abs((int)((a >> (8 * lane)) & 0xFF) - (int)((b >> (8 * lane)) & 0xFF));
                r[rd] = sum + (15 == ra ? 0 : r[ra]);
                return 1;
            }
            default:
                return Undefined(address, first);
        }
    }

    int LongMultiplyDivide(uint address, ushort first, ushort second)
    {
        uint op1 = (uint)(first >> 4) & 7, op2 = (uint)(second >> 4) & 15;
        int rn = first & 15, rdLo = (second >> 12) & 15, rdHi = (second >> 8) & 15, rm = second & 15;
        uint a = r[rn], b = r[rm];
        long accumulator = (long)((ulong)r[rdHi] << 32 | r[rdLo]);
        void WriteLong(long value)
        {
            r[rdLo] = (uint)value;
            r[rdHi] = (uint)((ulong)value >> 32);
            LateResult(rdLo);
            LateResult(rdHi);
        }
        switch (op1)
        {
            case 0 when 0 == op2: WriteLong((long)(int)a * (int)b); return 1;
            case 2 when 0 == op2: WriteLong((long)((ulong)a * b)); return 1;
            case 4 when 0 == op2: WriteLong(accumulator + (long)(int)a * (int)b); return 1;
            case 6 when 0 == op2: WriteLong((long)((ulong)accumulator + (ulong)a * b)); return 1;
            case 6 when 6 == op2: WriteLong((long)((ulong)a * b + r[rdLo] + r[rdHi])); return 1;
            case 4 when 8 == (op2 & 0xC):
            {
                long product = (long)(short)(0 != (op2 & 2) ? a >> 16 : a) * (short)(0 != (op2 & 1) ? b >> 16 : b);
                WriteLong(accumulator + product);
                return 1;
            }
            case 4 or 5 when 0xC == (op2 & 0xE):
            {
                uint bb = 0 != (op2 & 1) ? BitOperations.RotateRight(b, 16) : b;
                long low = (long)(short)a * (short)bb, high = (long)(short)(a >> 16) * (short)(bb >> 16);
                WriteLong(accumulator + (4 == op1 ? low + high : low - high));
                return 1;
            }
            case 1 when 15 == op2:
            {
                // SDIV: Rd is hw2 bits 8 to 11.
                int dividend = (int)a, divisor = (int)b;
                if (0 == divisor)
                {
                    if (0 != (ccr & 0x10)) return DivideByZero(address);
                    r[rdHi] = 0;
                }
                else r[rdHi] = int.MinValue == dividend && -1 == divisor ? 0x8000_0000 : (uint)(dividend / divisor);
                LateResult(rdHi);
                return DivideCycles(b, SignificantBits(Magnitude(a)), SignedDivisorBits(b));
            }
            case 3 when 15 == op2:
                if (0 == b)
                {
                    if (0 != (ccr & 0x10)) return DivideByZero(address);
                    r[rdHi] = 0;
                }
                else r[rdHi] = a / b;
                LateResult(rdHi);
                return DivideCycles(b, SignificantBits(a), SignificantBits(b));
            default:
                return Undefined(address, first);
        }
    }

    int DivideByZero(uint address)
    {
        r[15] = address;
        return Fault(ExceptionUsageFault, FaultDivideByZero);
    }

    /// <summary>The coprocessor space: the floating-point unit (coprocessors 10 and 11) and the chip's coprocessors.
    /// </summary>
    int Coprocessor(uint address, ushort first, ushort second)
    {
        int coprocessor = (second >> 8) & 15;
        // CPACR gives each coprocessor two bits (CP10 covers the floating-point unit, CP10 and CP11): 01 for
        // privileged access, 11 for full access; otherwise the instruction faults (NOCP).
        uint access = 8 > coprocessor || 10 == (coprocessor & 14)
            ? (cpacr >> (2 * (10 == (coprocessor & 14) ? 10 : coprocessor))) & 3 : 0;
        if (0 == (access & 1) || (1 == access && !Privileged))
        {
            r[15] = address;
            return Fault(ExceptionUsageFault, FaultNoCoprocessor);
        }
        // NSACR allows the Non-secure state each coprocessor; the fault for one it lacks is the Secure state's.
        if (nonSecure && 0 == (nsacr & (1u << coprocessor)))
        {
            r[15] = address;
            return Fault(ExceptionUsageFault, FaultNoCoprocessor, null, true);
        }
        // VLSTM (0xEC2n 0x0A00) and VLLDM (0xEC3n 0x0A00).
        if (0xEC20 == (first & 0xFFE0) && 0x0A00 == second)
            return SaveOrLoadSecureFloatingPoint(address, first, first & 15, 0 != (first & 0x10));
        if (10 == (coprocessor & 14) && 0 == (first & 0x1000)) return FloatingPoint(address, first, second);
        if (10 == (coprocessor & 14)) return FloatingPointV8(address, first, second);
        if (8 <= coprocessor || Coprocessors[coprocessor] is not IArmCoprocessor unit)
        {
            r[15] = address;
            return Fault(ExceptionUsageFault, FaultNoCoprocessor);
        }
        uint op1 = (uint)(first >> 4) & 0x3F;
        int rt = (second >> 12) & 15;
        int crm = second & 15;
        if (0x04 == (op1 & 0x3E))
        {
            // MCRR (bit 4 clear) and MRRC.
            int rt2 = first & 15;
            int opc1 = (second >> 4) & 15;
            if (0 == (op1 & 1)) unit.Write64(opc1, crm, r[rt], r[rt2]);
            else
            {
                var (low, high) = unit.Read64(opc1, crm, 0 != (first & 0x1000));
                r[rt] = low;
                r[rt2] = high;
            }
            return 1;
        }
        if (0x20 == (op1 & 0x30))
        {
            int opc1 = (first >> 5) & 7, crn = first & 15, opc2 = (second >> 5) & 7;
            if (0 == (second & 0x10))
            {
                unit.Operate((first >> 4) & 15, (second >> 12) & 15, crn, crm, opc2);
                return 1;
            }
            if (0 == (op1 & 1))
            {
                unit.Write(opc1, crn, crm, opc2, r[rt]);
                return 1;
            }
            uint value = unit.Read(opc1, crn, crm, opc2, 0 != (first & 0x1000));
            if (15 == rt) SetApsr(value & 0xF000_0000 | Apsr & 0x0FFF_FFFF, false);
            else r[rt] = value;
            return 1;
        }
        r[15] = address;
        return Fault(ExceptionUsageFault, FaultNoCoprocessor);
    }
}
