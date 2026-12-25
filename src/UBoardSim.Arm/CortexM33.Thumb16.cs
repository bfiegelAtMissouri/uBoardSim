// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Armv8-M Architecture Reference Manual (DDI 0553), chapter C2 (instruction encodings) and C2.4 (16-bit
// encodings).

using System.Buffers.Binary;
using System.Numerics;

namespace UBoardSim.Arm;

public sealed partial class CortexM33
{
    bool InItBlock => 0 != (itState & 0xF);

    void ItAdvance()
    {
        if (0 == (itState & 7)) itState = 0;
        else itState = (itState & 0xE0) | ((itState << 1) & 0x1F);
    }

    bool ConditionPassed(uint condition)
    {
        bool result = (condition >> 1) switch
        {
            0 => z,
            1 => c,
            2 => n,
            3 => v,
            4 => c && !z,
            5 => n == v,
            6 => n == v && !z,
            _ => true,
        };
        return 0 != (condition & 1) && 0xF != condition ? !result : result;
    }

    static (uint Result, bool Carry, bool Overflow) AddWithCarry(uint x, uint y, bool carryIn)
    {
        ulong unsigned = (ulong)x + y + (carryIn ? 1u : 0u);
        long signed = (long)(int)x + (int)y + (carryIn ? 1 : 0);
        uint result = (uint)unsigned;
        return (result, result != unsigned, (int)result != signed);
    }

    void SetNz(uint result)
    {
        n = 0 != (result & 0x8000_0000);
        z = 0 == result;
    }

    uint AddFlags(uint x, uint y, bool carryIn, bool setFlags)
    {
        var (result, carry, overflow) = AddWithCarry(x, y, carryIn);
        if (setFlags)
        {
            SetNz(result);
            c = carry;
            v = overflow;
        }
        return result;
    }

    /// <summary>Shift_C: a shift of <paramref name="kind"/> (0 LSL, 1 LSR, 2 ASR, 3 ROR, 4 RRX) by
    /// <paramref name="amount"/>, with the carry out.</summary>
    (uint Result, bool Carry) Shift(int kind, uint value, uint amount, bool carryIn)
    {
        if (4 == kind) return ((carryIn ? 0x8000_0000u : 0) | value >> 1, 0 != (value & 1));
        if (0 == amount) return (value, carryIn);
        switch (kind)
        {
            case 0:
                if (32 > amount) return (value << (int)amount, 0 != (value & (1u << (int)(32 - amount))));
                return (0, 32 == amount && 0 != (value & 1));
            case 1:
                if (32 > amount) return (value >> (int)amount, 0 != (value & (1u << (int)(amount - 1))));
                return (0, 32 == amount && 0 != (value & 0x8000_0000));
            case 2:
                if (32 > amount) return ((uint)((int)value >> (int)amount), 0 != (value & (1u << (int)(amount - 1))));
                return (0 != (value & 0x8000_0000) ? 0xFFFF_FFFF : 0, 0 != (value & 0x8000_0000));
            default:
            {
                int rotation = (int)(amount & 31);
                uint result = 0 == rotation ? value : BitOperations.RotateRight(value, rotation);
                return (result, 0 != (result & 0x8000_0000));
            }
        }
    }

    /// <summary>DecodeImmShift: the shift kind and amount of an immediate shift (type, imm5).</summary>
    static (int Kind, uint Amount) DecodeImmShift(uint type, uint imm5) => type switch
    {
        0 => (0, imm5),
        1 => (1, 0 == imm5 ? 32 : imm5),
        2 => (2, 0 == imm5 ? 32 : imm5),
        _ => 0 == imm5 ? (4, 1) : (3, imm5),
    };

    uint Operand(int index, uint instructionAddress) => 15 == index ? instructionAddress + 4 : r[index];

    int Undefined(uint address, ushort op)
    {
        UndefinedInstruction?.Invoke(address, op);
        r[15] = address;
        return Fault(ExceptionUsageFault, FaultUndefined);
    }

    /// <summary>The instruction set ITSTATE itself (IT, or an exception return), so it must not advance.</summary>
    bool keepItState;

    /// <summary>Runs the instruction at PC. Returns the cycles used.</summary>
    int Execute()
    {
        uint address = r[15];
        if (address >> BlockBits != checkedBlock) CheckFetch(address);
        ushort op = bus.Fetch16(address);
        bool wide = 0b11101 <= op >> 11;
        // A 32-bit instruction can end in the next block. An SG's block is never a checked one.
        if (wide && (address + 2) >> BlockBits != address >> BlockBits && SecureGateway != op) CheckFetch(address + 2);
        ushort second = wide ? bus.Fetch16(address + 2) : (ushort)0;
        // The fetch's wait passes before the instruction runs, so a counter it reads has counted the wait.
        fetchCycles = bus.TakeWaitCycles();
        if (0 != fetchCycles) Tick(fetchCycles);
        if (InItBlock && !ConditionPassed(itState >> 4))
        {
            r[15] = address + (wide ? 4u : 2u);
            ItAdvance();
            ForgetPairing();
            return 1;
        }
        int stall = IssueStall(wide, op, second);
        bool setsFlags = !wide && SetsFlags16(op);
        keepItState = false;
        lateResults = 0;
        floatingDivideDestination = singleResult = -1;
        comparesSingles = false;
        accessWaitCycles = extraTransfers = 0;
        loadsPrivately = storesPrivately = accessesMemory = storesMemory = false;
        if (unprivilegedAccess) SetUnprivilegedAccess(false);
        flowChanged = false;
        int cycles;
        try
        {
            cycles = wide ? Execute32(address, op, second) : Execute16(address, op);
        }
        catch (UnalignedAccess)
        {
            r[15] = address;
            ForgetPairing();
            return Fault(ExceptionUsageFault, FaultUnaligned);
        }
        if (!keepItState && InItBlock) ItAdvance();
        stall += PrivateBusStall(op, second, stall);
        ulong issue = Cycles + (ulong)stall;
        cycles += extraTransfers;
        if (0 != accessWaitCycles) slowAccessEnd = issue + (ulong)(cycles + accessWaitCycles);
        cycles += accessWaitCycles;
        bool paired = !wide && mayPairNext && 0 == stall + fetchCycles && IssuesAsSecond(op, flowChanged, previousSetFlags);
        // A taken branch: one that did not load its target or enter or leave an exception.
        bool overlaps = flowChanged && 2 == cycles && 0 == accessWaitCycles && 0 != slowAccessEnd
            && slowAccessEnd + BranchOverlapCycles >= issue;
        if (paired || overlaps) --cycles;
        RecordResults(issue, cycles);
        cycles += stall;
        RecordAccesses(Cycles + (ulong)cycles);
        mayPairNext = !wide && !paired && !flowChanged;
        previousSetFlags = setsFlags;
        return cycles;
    }

    int Execute16(uint address, ushort op)
    {
        r[15] = address + 2;
        bool setFlags = !InItBlock;
        int rd = op & 7, rn = (op >> 3) & 7;
        switch (op >> 11)
        {
            case 0b00000: case 0b00001: case 0b00010:
            {
                var (kind, amount) = DecodeImmShift((uint)(op >> 11), (uint)(op >> 6) & 31);
                var (result, carry) = Shift(kind, r[rn], amount, c);
                r[rd] = result;
                if (setFlags)
                {
                    SetNz(result);
                    c = carry;
                }
                return 1;
            }
            case 0b00011:
            {
                uint operand = 0 != (op & (1 << 10)) ? (uint)((op >> 6) & 7) : r[(op >> 6) & 7];
                r[rd] = 0 != (op & (1 << 9)) ? AddFlags(r[rn], ~operand, true, setFlags) : AddFlags(r[rn], operand, false, setFlags);
                return 1;
            }
            case 0b00100:
            {
                uint value = (uint)(op & 0xFF);
                r[(op >> 8) & 7] = value;
                if (setFlags) SetNz(value);
                return 1;
            }
            case 0b00101:
                AddFlags(r[(op >> 8) & 7], ~(uint)(op & 0xFF), true, true);
                return 1;
            case 0b00110:
                r[(op >> 8) & 7] = AddFlags(r[(op >> 8) & 7], (uint)(op & 0xFF), false, setFlags);
                return 1;
            case 0b00111:
                r[(op >> 8) & 7] = AddFlags(r[(op >> 8) & 7], ~(uint)(op & 0xFF), true, setFlags);
                return 1;
            case 0b01000:
                return 0 == (op & (1 << 10)) ? DataProcessing16(op, setFlags) : SpecialDataOrBranch(address, op);
            case 0b01001:
                r[(op >> 8) & 7] = Load32(((address + 4) & ~3u) + (uint)(op & 0xFF) * 4);
                LateResult((op >> 8) & 7);
                return 1;
            case 0b01010: case 0b01011:
            {
                uint target = r[rn] + r[(op >> 6) & 7];
                switch ((op >> 9) & 7)
                {
                    case 0: Store32(target, r[rd]); break;
                    case 1: Store16(target, r[rd]); break;
                    case 2: Store8(target, r[rd]); break;
                    case 3: r[rd] = (uint)(sbyte)Load8(target); break;
                    case 4: r[rd] = Load32(target); break;
                    case 5: r[rd] = Load16(target); break;
                    case 6: r[rd] = Load8(target); break;
                    default: r[rd] = (uint)(short)Load16(target); break;
                }
                if (3 <= ((op >> 9) & 7)) LateResult(rd);
                return 1;
            }
            case 0b01100: Store32(r[rn] + (uint)((op >> 6) & 31) * 4, r[rd]); return 1;
            case 0b01101: r[rd] = Load32(r[rn] + (uint)((op >> 6) & 31) * 4); LateResult(rd); return 1;
            case 0b01110: Store8(r[rn] + (uint)((op >> 6) & 31), r[rd]); return 1;
            case 0b01111: r[rd] = Load8(r[rn] + (uint)((op >> 6) & 31)); LateResult(rd); return 1;
            case 0b10000: Store16(r[rn] + (uint)((op >> 6) & 31) * 2, r[rd]); return 1;
            case 0b10001: r[rd] = Load16(r[rn] + (uint)((op >> 6) & 31) * 2); LateResult(rd); return 1;
            case 0b10010: Store32(r[13] + (uint)(op & 0xFF) * 4, r[(op >> 8) & 7]); return 1;
            case 0b10011: r[(op >> 8) & 7] = Load32(r[13] + (uint)(op & 0xFF) * 4); LateResult((op >> 8) & 7); return 1;
            case 0b10100: r[(op >> 8) & 7] = ((address + 4) & ~3u) + (uint)(op & 0xFF) * 4; return 1;
            case 0b10101: r[(op >> 8) & 7] = r[13] + (uint)(op & 0xFF) * 4; return 1;
            case 0b10110: case 0b10111:
                return Miscellaneous16(address, op);
            case 0b11000:
            {
                uint target = r[(op >> 8) & 7];
                int count = 0;
                for (int i = 0; 8 > i; ++i)
                {
                    if (0 == (op & (1 << i))) continue;
                    StoreAligned32(target, r[i]);
                    target += 4;
                    ++count;
                }
                r[(op >> 8) & 7] = target;
                return count;
            }
            case 0b11001:
            {
                int baseRegister = (op >> 8) & 7;
                uint target = r[baseRegister];
                int count = 0;
                for (int i = 0; 8 > i; ++i)
                {
                    if (0 == (op & (1 << i))) continue;
                    r[i] = LoadAligned32(target);
                    lateResults = Bit(i);
                    target += 4;
                    ++count;
                }
                if (0 == (op & (1 << baseRegister))) r[baseRegister] = target;
                return count;
            }
            case 0b11010: case 0b11011:
            {
                uint condition = (uint)(op >> 8) & 15;
                if (0xE == condition) return Undefined(address, op);
                if (0xF == condition) return SupervisorCall(address);
                if (!ConditionPassed(condition)) return 1;
                flowChanged = true;
                r[15] = address + 4 + (uint)((sbyte)(op & 0xFF) * 2);
                return 2;
            }
            case 0b11100:
                flowChanged = true;
                r[15] = address + 4 + (uint)(((op & 0x7FF) ^ 0x400) - 0x400) * 2;
                return 2;
            default:
                return Undefined(address, op);
        }
    }

    int DataProcessing16(ushort op, bool setFlags)
    {
        int rdn = op & 7, rm = (op >> 3) & 7;
        uint a = r[rdn], b = r[rm];
        uint result;
        switch ((op >> 6) & 15)
        {
            case 0: result = r[rdn] = a & b; break;
            case 1: result = r[rdn] = a ^ b; break;
            case 2: case 3: case 4: case 7:
            {
                int kind = ((op >> 6) & 15) switch { 2 => 0, 3 => 1, 4 => 2, _ => 3 };
                var (shifted, carry) = Shift(kind, a, b & 0xFF, c);
                r[rdn] = shifted;
                if (setFlags)
                {
                    c = carry;
                    SetNz(shifted);
                }
                return 1;
            }
            case 5: r[rdn] = AddFlags(a, b, c, setFlags); return 1;
            case 6: r[rdn] = AddFlags(a, ~b, c, setFlags); return 1;
            case 8: SetNz(a & b); return 1;
            case 9: r[rdn] = AddFlags(~b, 0, true, setFlags); return 1;
            case 10: AddFlags(a, ~b, true, true); return 1;
            case 11: AddFlags(a, b, false, true); return 1;
            case 12: result = r[rdn] = a | b; break;
            case 13:
                // MULS takes 2 cycles; MUL in an IT block, which sets no flags, is given 1.
                r[rdn] = a * b;
                if (!setFlags) return 1;
                SetNz(r[rdn]);
                return 2;
            case 14: result = r[rdn] = a & ~b; break;
            default: result = r[rdn] = ~b; break;
        }
        if (setFlags) SetNz(result);
        return 1;
    }

    int SpecialDataOrBranch(uint address, ushort op)
    {
        int rm = (op >> 3) & 15;
        int rdn = (op & 7) | ((op >> 4) & 8);
        switch ((op >> 8) & 3)
        {
            case 0:
            {
                uint result = Operand(rdn, address) + Operand(rm, address);
                if (15 == rdn)
                {
                    flowChanged = true;
                    r[15] = result & ~1u;
                    return 2;
                }
                WriteRegister(rdn, result);
                return 1;
            }
            case 1:
                AddFlags(Operand(rdn, address), ~Operand(rm, address), true, true);
                return 1;
            case 2:
            {
                uint value = Operand(rm, address);
                if (15 == rdn)
                {
                    flowChanged = true;
                    r[15] = value & ~1u;
                    return 2;
                }
                WriteRegister(rdn, value);
                return 1;
            }
            default:
            {
                uint target = Operand(rm, address);
                if (0 != (op & 4)) return BranchNonSecure(address, op, target);
                if (0 != (op & 0x80)) r[14] = (address + 2) | 1;
                return 2 + BranchWritePc(target);
            }
        }
    }

    int Miscellaneous16(uint address, ushort op)
    {
        int rd = op & 7, rm = (op >> 3) & 7;
        // CBZ, CBNZ.
        if (0xB100 == (op & 0xF500))
        {
            uint offset = (uint)((op >> 3) & 0x1F) << 1 | (uint)((op >> 9) & 1) << 6;
            bool nonZero = 0 != (op & 0x800);
            if (nonZero == (0 != r[rd]))
            {
                flowChanged = true;
                r[15] = address + 4 + offset;
                return 2;
            }
            return 1;
        }
        switch ((op >> 8) & 0xFF)
        {
            case 0xB0:
            {
                uint imm = (uint)(op & 0x7F) * 4;
                WriteRegister(13, 0 != (op & 0x80) ? r[13] - imm : r[13] + imm);
                return 1;
            }
            case 0xB2:
                r[rd] = ((op >> 6) & 3) switch
                {
                    0 => (uint)(short)r[rm],
                    1 => (uint)(sbyte)r[rm],
                    2 => r[rm] & 0xFFFF,
                    _ => r[rm] & 0xFF,
                };
                return 1;
            case 0xB4: case 0xB5:
            {
                int count = BitOperations.PopCount((uint)(op & 0x1FF));
                uint target = r[13] - 4 * (uint)count;
                uint cursor = target;
                CheckStackLimit(13, target);
                for (int i = 0; 8 > i; ++i)
                {
                    if (0 == (op & (1 << i))) continue;
                    StoreAligned32(cursor, r[i]);
                    cursor += 4;
                }
                if (0 != (op & 0x100)) StoreAligned32(cursor, r[14]);
                r[13] = target;
                return count;
            }
            case 0xB6:
                // CPSIE and CPSID: I (bit 1) is PRIMASK, F (bit 0) is FAULTMASK.
                if (0xB660 == (op & 0xFFE8) && Privileged)
                {
                    bool disable = 0 != (op & 0x10);
                    if (0 != (op & 2)) Primask = disable;
                    if (0 != (op & 1) && (!disable || -1 < ExecutionPriority)) Faultmask = disable;
                    mayHavePending = true;
                    return 1;
                }
                if (0xB660 == (op & 0xFFE8)) return 1;
                return Undefined(address, op);
            case 0xBA:
            {
                uint value = r[rm];
                switch ((op >> 6) & 3)
                {
                    case 0: r[rd] = BinaryPrimitives.ReverseEndianness(value); break;
                    case 1: r[rd] = (value & 0xFF00_FF00) >> 8 | (value & 0x00FF_00FF) << 8; break;
                    case 3: r[rd] = (uint)(short)(ushort)((value & 0xFF) << 8 | (value >> 8) & 0xFF); break;
                    default: return Undefined(address, op);
                }
                return 1;
            }
            case 0xBC: case 0xBD:
            {
                uint cursor = r[13];
                int count = BitOperations.PopCount((uint)(op & 0x1FF));
                CheckStackLimit(13, cursor + 4 * (uint)count);
                for (int i = 0; 8 > i; ++i)
                {
                    if (0 == (op & (1 << i))) continue;
                    r[i] = LoadAligned32(cursor);
                    lateResults = Bit(i);
                    cursor += 4;
                }
                if (0 != (op & 0x100))
                {
                    uint target = LoadAligned32(cursor);
                    r[13] = cursor + 4;
                    return 3 + count + BranchWritePc(target);
                }
                r[13] = cursor;
                return count;
            }
            case 0xBE:
                r[15] = address;
                // BKPT with no debugger attached: a HardFault (HFSR.DEBUGEVT).
                hfsr |= HardFaultDebugEvent;
                return Fault(ExceptionHardFault, 0);
            case 0xBF:
                if (0 != (op & 0xF))
                {
                    // IT: the first condition and the mask.
                    itState = (uint)(op & 0xFF);
                    keepItState = true;
                    return 1;
                }
                switch ((op >> 4) & 0xF)
                {
                    case 2:
                        if (eventRegister) eventRegister = false;
                        else
                        {
                            Sleeping = true;
                            sleepingForEvent = true;
                        }
                        return 2;
                    case 3:
                        Sleeping = true;
                        sleepingForEvent = false;
                        return 2;
                    case 4:
                        eventRegister = true;
                        SentEvent?.Invoke();
                        return 1;
                    default: return 1;
                }
            default:
                return Undefined(address, op);
        }
    }

    int SupervisorCall(uint address)
    {
        int index = ExceptionIndex(ExceptionSvCall, nonSecure);
        if (GroupPriorityOf(index) < ExecutionPriority)
        {
            int cycles = EnterException(index, address + 2);
            return LockedUp ? cycles : cycles + SupervisorCallCycles;
        }
        r[15] = address;
        hfsr |= HardFaultForced;
        return Fault(ExceptionHardFault, 0);
    }
}
