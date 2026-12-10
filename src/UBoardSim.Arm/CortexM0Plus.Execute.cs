// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ARMv6-M Architecture Reference Manual (DDI 0419E), chapter A6 (Thumb instruction details).

using System.Buffers.Binary;
using System.Numerics;

namespace UBoardSim.Arm;

public sealed partial class CortexM0Plus
{
    (uint Result, bool Carry, bool Overflow) AddWithCarry(uint x, uint y, bool carryIn)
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

    uint AddFlags(uint x, uint y, bool carryIn)
    {
        var (result, carry, overflow) = AddWithCarry(x, y, carryIn);
        SetNz(result);
        c = carry;
        v = overflow;
        return result;
    }

    bool ConditionPassed(int condition)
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
        return 0 != (condition & 1) && 7 != condition >> 1 ? !result : result;
    }

    /// <summary>The value of register <paramref name="index"/> as an operand: PC reads as the instruction's address
    /// plus 4.</summary>
    uint Operand(int index, uint instructionAddress) => 15 == index ? instructionAddress + 4 : r[index];

    /// <summary>A register shift by the bottom byte of a register (LSLS, LSRS, ASRS, RORS with a register), with the
    /// carry out.</summary>
    (uint Result, bool Carry) ShiftByRegister(int kind, uint value, uint amount)
    {
        amount &= 0xFF;
        if (0 == amount) return (value, c);
        switch (kind)
        {
            case 0: // LSL
                if (32 > amount) return (value << (int)amount, 0 != (value & (1u << (int)(32 - amount))));
                return (0, 32 == amount && 0 != (value & 1));
            case 1: // LSR
                if (32 > amount) return (value >> (int)amount, 0 != (value & (1u << (int)(amount - 1))));
                return (0, 32 == amount && 0 != (value & 0x8000_0000));
            case 2: // ASR
                if (32 > amount) return ((uint)((int)value >> (int)amount), 0 != (value & (1u << (int)(amount - 1))));
                return (0 != (value & 0x8000_0000) ? 0xFFFF_FFFF : 0, 0 != (value & 0x8000_0000));
            default: // ROR
            {
                int s = (int)(amount & 31);
                uint result = 0 == s ? value : BitOperations.RotateRight(value, s);
                return (result, 0 != (result & 0x8000_0000));
            }
        }
    }

    int Undefined(uint address, ushort op)
    {
        UndefinedInstruction?.Invoke(address, op);
        r[15] = address;
        return Fault();
    }

    /// <summary>Runs the instruction at PC. Returns the cycles used.</summary>
    int Execute()
    {
        uint address = r[15];
        ushort op = bus.Fetch16(address);
        r[15] = address + 2;
        int rd = op & 7, rn = (op >> 3) & 7;
        switch (op >> 11)
        {
            case 0b00000:
            {
                int imm = (op >> 6) & 31;
                uint value = r[rn];
                if (0 != imm)
                {
                    c = 0 != (value & (1u << (32 - imm)));
                    value <<= imm;
                }
                r[rd] = value;
                SetNz(value);
                return 1;
            }
            case 0b00001:
            {
                int imm = (op >> 6) & 31;
                if (0 == imm) imm = 32;
                uint value = r[rn];
                c = 0 != (value & (1u << (imm - 1)));
                value = 32 == imm ? 0 : value >> imm;
                r[rd] = value;
                SetNz(value);
                return 1;
            }
            case 0b00010:
            {
                int imm = (op >> 6) & 31;
                if (0 == imm) imm = 32;
                uint value = r[rn];
                c = 0 != (value & (1u << (imm - 1)));
                value = (uint)((int)value >> Math.Min(imm, 31));
                r[rd] = value;
                SetNz(value);
                return 1;
            }
            case 0b00011:
            {
                uint operand = 0 != (op & (1 << 10)) ? (uint)((op >> 6) & 7) : r[(op >> 6) & 7];
                r[rd] = 0 != (op & (1 << 9)) ? AddFlags(r[rn], ~operand, true) : AddFlags(r[rn], operand, false);
                return 1;
            }
            case 0b00100:
            {
                uint value = (uint)(op & 0xFF);
                r[(op >> 8) & 7] = value;
                SetNz(value);
                return 1;
            }
            case 0b00101:
                AddFlags(r[(op >> 8) & 7], ~(uint)(op & 0xFF), true);
                return 1;
            case 0b00110:
                r[(op >> 8) & 7] = AddFlags(r[(op >> 8) & 7], (uint)(op & 0xFF), false);
                return 1;
            case 0b00111:
                r[(op >> 8) & 7] = AddFlags(r[(op >> 8) & 7], ~(uint)(op & 0xFF), true);
                return 1;
            case 0b01000:
                return 0 == (op & (1 << 10)) ? DataProcessing(op) : SpecialDataOrBranch(address, op);
            case 0b01001:
                r[(op >> 8) & 7] = Load32(((address + 4) & ~3u) + (uint)(op & 0xFF) * 4);
                return SingleAccessCycles();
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
                return SingleAccessCycles();
            }
            case 0b01100:
                Store32(r[rn] + (uint)((op >> 6) & 31) * 4, r[rd]);
                return SingleAccessCycles();
            case 0b01101:
                r[rd] = Load32(r[rn] + (uint)((op >> 6) & 31) * 4);
                return SingleAccessCycles();
            case 0b01110:
                Store8(r[rn] + (uint)((op >> 6) & 31), r[rd]);
                return SingleAccessCycles();
            case 0b01111:
                r[rd] = Load8(r[rn] + (uint)((op >> 6) & 31));
                return SingleAccessCycles();
            case 0b10000:
                Store16(r[rn] + (uint)((op >> 6) & 31) * 2, r[rd]);
                return SingleAccessCycles();
            case 0b10001:
                r[rd] = Load16(r[rn] + (uint)((op >> 6) & 31) * 2);
                return SingleAccessCycles();
            case 0b10010:
                Store32(r[13] + (uint)(op & 0xFF) * 4, r[(op >> 8) & 7]);
                return SingleAccessCycles();
            case 0b10011:
                r[(op >> 8) & 7] = Load32(r[13] + (uint)(op & 0xFF) * 4);
                return SingleAccessCycles();
            case 0b10100:
                r[(op >> 8) & 7] = ((address + 4) & ~3u) + (uint)(op & 0xFF) * 4;
                return 1;
            case 0b10101:
                r[(op >> 8) & 7] = r[13] + (uint)(op & 0xFF) * 4;
                return 1;
            case 0b10110: case 0b10111:
                return Miscellaneous(address, op);
            case 0b11000:
            {
                uint target = r[(op >> 8) & 7];
                int count = 0;
                for (int i = 0; 8 > i; ++i)
                {
                    if (0 == (op & (1 << i))) continue;
                    Store32(target, r[i]);
                    target += 4;
                    ++count;
                }
                r[(op >> 8) & 7] = target;
                return 1 + count;
            }
            case 0b11001:
            {
                int baseRegister = (op >> 8) & 7;
                uint target = r[baseRegister];
                int count = 0;
                for (int i = 0; 8 > i; ++i)
                {
                    if (0 == (op & (1 << i))) continue;
                    r[i] = Load32(target);
                    target += 4;
                    ++count;
                }
                if (0 == (op & (1 << baseRegister))) r[baseRegister] = target;
                return 1 + count;
            }
            case 0b11010: case 0b11011:
            {
                int condition = (op >> 8) & 15;
                if (0xE == condition) return Undefined(address, op);
                if (0xF == condition) return SupervisorCall(address);
                if (!ConditionPassed(condition)) return 1;
                r[15] = address + 4 + (uint)((sbyte)(op & 0xFF) * 2);
                return 2;
            }
            case 0b11100:
                r[15] = address + 4 + (uint)(((op & 0x7FF) ^ 0x400) - 0x400) * 2;
                return 2;
            case 0b11110: case 0b11111:
                return Execute32(address, op);
            default:
                return Undefined(address, op);
        }
    }

    int DataProcessing(ushort op)
    {
        int rdn = op & 7, rm = (op >> 3) & 7;
        uint a = r[rdn], b = r[rm];
        switch ((op >> 6) & 15)
        {
            case 0: SetNz(r[rdn] = a & b); break;
            case 1: SetNz(r[rdn] = a ^ b); break;
            case 2: case 3: case 4: case 7:
            {
                int kind = ((op >> 6) & 15) switch { 2 => 0, 3 => 1, 4 => 2, _ => 3 };
                var (result, carry) = ShiftByRegister(kind, a, b);
                r[rdn] = result;
                c = carry;
                SetNz(result);
                break;
            }
            case 5: r[rdn] = AddFlags(a, b, c); break;
            case 6: r[rdn] = AddFlags(a, ~b, c); break;
            case 8: SetNz(a & b); break;
            case 9: r[rdn] = AddFlags(~b, 0, true); break;
            case 10: AddFlags(a, ~b, true); break;
            case 11: AddFlags(a, b, false); break;
            case 12: SetNz(r[rdn] = a | b); break;
            case 13: SetNz(r[rdn] = a * b); break;
            case 14: SetNz(r[rdn] = a & ~b); break;
            default: SetNz(r[rdn] = ~b); break;
        }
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
                    r[15] = result & ~1u;
                    return 2;
                }
                SetRegister(rdn, result);
                return 1;
            }
            case 1:
                AddFlags(Operand(rdn, address), ~Operand(rm, address), true);
                return 1;
            case 2:
            {
                uint value = Operand(rm, address);
                if (15 == rdn)
                {
                    r[15] = value & ~1u;
                    return 2;
                }
                SetRegister(rdn, value);
                return 1;
            }
            default:
            {
                if (0 != (op & 7)) return Undefined(address, op);
                uint target = Operand(rm, address);
                if (0 != (op & 0x80)) r[14] = (address + 2) | 1;
                return 2 + BranchTo(target);
            }
        }
    }

    int Miscellaneous(uint address, ushort op)
    {
        int rd = op & 7, rm = (op >> 3) & 7;
        switch ((op >> 8) & 0xFF)
        {
            case 0xB0:
            {
                uint imm = (uint)(op & 0x7F) * 4;
                r[13] = 0 != (op & 0x80) ? r[13] - imm : r[13] + imm;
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
                for (int i = 0; 8 > i; ++i)
                {
                    if (0 == (op & (1 << i))) continue;
                    Store32(cursor, r[i]);
                    cursor += 4;
                }
                if (0 != (op & 0x100)) Store32(cursor, r[14]);
                r[13] = target;
                return 1 + count;
            }
            case 0xB6:
                if (0xB662 == (op & 0xFFEF) || 0xB672 == (op & 0xFFEF))
                {
                    Primask = 0 != (op & 0x10);
                    return 1;
                }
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
                for (int i = 0; 8 > i; ++i)
                {
                    if (0 == (op & (1 << i))) continue;
                    r[i] = Load32(cursor);
                    cursor += 4;
                }
                if (0 != (op & 0x100))
                {
                    uint target = Load32(cursor);
                    r[13] = cursor + 4;
                    return 3 + count + BranchTo(target);
                }
                r[13] = cursor;
                return 1 + count;
            }
            case 0xBE:
                // BKPT with no debugger attached.
                r[15] = address;
                return Fault();
            case 0xBF:
                if (0 != (op & 0xF)) return Undefined(address, op);
                switch ((op >> 4) & 0xF)
                {
                    case 0: case 1: return 1;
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

    /// <summary>Called when the core runs SEV: the chip signals the other core's event input.</summary>
    public Action? SentEvent { get; set; }

    int SupervisorCall(uint address)
    {
        // SVC is taken at once if its priority can preempt; otherwise it escalates to HardFault.
        if (Priority(ExceptionSvCall) < ExecutionPriority) return EnterException(ExceptionSvCall, address + 2);
        r[15] = address;
        return Fault();
    }

    int Execute32(uint address, ushort first)
    {
        ushort second = bus.Fetch16(address + 2);
        r[15] = address + 4;
        // BL.
        if (0xF000 == (first & 0xF800) && 0xD000 == (second & 0xD000))
        {
            uint s = (uint)(first >> 10) & 1;
            uint i1 = ~((uint)(second >> 13) ^ s) & 1, i2 = ~((uint)(second >> 11) ^ s) & 1;
            uint imm = s << 24 | i1 << 23 | i2 << 22 | (uint)(first & 0x3FF) << 12 | (uint)(second & 0x7FF) << 1;
            int offset = (int)(imm << 7) >> 7;
            r[14] = (address + 4) | 1;
            r[15] = address + 4 + (uint)offset;
            return 3;
        }
        // MSR.
        if (0xF380 == (first & 0xFFF0) && 0x8800 == (second & 0xFF00))
        {
            WriteSpecial(second & 0xFF, r[first & 15]);
            return 3;
        }
        // MRS.
        if (0xF3EF == first && 0x8000 == (second & 0xF000))
        {
            r[(second >> 8) & 15] = ReadSpecial(second & 0xFF);
            return 3;
        }
        // DSB, DMB, ISB.
        if (0xF3BF == first && 0x8F40 <= second && 0x8F6F >= second) return 3;
        r[15] = address;
        return Undefined(address, first);
    }

    bool UsingPsp => !HandlerMode && 0 != (Control & 2);

    uint ReadSpecial(int sysm)
    {
        if (8 > sysm)
        {
            uint value = 0;
            if (0 != (sysm & 1)) value |= (uint)Ipsr;
            if (0 == (sysm & 4)) value |= Xpsr & 0xF000_0000;
            return value;
        }
        return sysm switch
        {
            8 => UsingPsp ? msp : r[13],
            9 => UsingPsp ? r[13] : psp,
            16 => Primask ? 1u : 0,
            20 => Control,
            _ => 0,
        };
    }

    void WriteSpecial(int sysm, uint value)
    {
        if (8 > sysm)
        {
            if (0 == (sysm & 4))
            {
                n = 0 != (value & (1u << 31));
                z = 0 != (value & (1u << 30));
                c = 0 != (value & (1u << 29));
                v = 0 != (value & (1u << 28));
            }
            return;
        }
        bool privileged = HandlerMode || 0 == (Control & 1);
        switch (sysm)
        {
            case 8:
                if (!privileged) break;
                if (UsingPsp) msp = value & ~3u;
                else r[13] = value & ~3u;
                break;
            case 9:
                if (!privileged) break;
                if (UsingPsp) r[13] = value & ~3u;
                else psp = value & ~3u;
                break;
            case 16:
                if (privileged) Primask = 0 != (value & 1);
                break;
            case 20:
                // nPRIV (bit 0) is written by privileged code; SPSEL (bit 1) only in thread mode.
                if (!privileged) break;
                if (HandlerMode) Control = (Control & 2) | (value & 1);
                else
                {
                    SwitchStack(0 != (value & 2));
                    Control = value & 3;
                }
                break;
        }
    }
}
