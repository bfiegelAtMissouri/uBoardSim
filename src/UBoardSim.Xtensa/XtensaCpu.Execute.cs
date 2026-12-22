// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Numerics;

namespace UBoardSim.Xtensa;

public sealed partial class XtensaCpu
{
    uint Ar(int n) => Address(n);

    void SetAr(int n, uint value) => Address(n) = value;

    bool Bit(int b) => 0 != (specialRegisters[BR] & (1u << b));

    void SetBit(int b, bool value)
    {
        if (value) specialRegisters[BR] |= 1u << b;
        else specialRegisters[BR] &= ~(1u << b);
    }

    static bool IsCoprocessor0(XtensaOp op) =>
        (XtensaOp.LSI <= op && XtensaOp.MOVT_S >= op);

    /// <summary>Executes a decoded instruction at <paramref name="pc"/>. Sets Pc to the next instruction (or to an
    /// exception vector).</summary>
    /// <summary>The instruction belongs to an option this core lacks, or reads or writes a register only such an
    /// option has.</summary>
    bool IsMissing(in XtensaInstruction i)
    {
        var missing = Missing;
        if (XtensaMissingOptions.None == missing) return false;
        bool Lacks(XtensaMissingOptions option) => 0 != (missing & option);
        switch (i.Op)
        {
            case XtensaOp.LOOP or XtensaOp.LOOPNEZ or XtensaOp.LOOPGTZ: return Lacks(XtensaMissingOptions.Loops);
            case >= XtensaOp.MUL_AA and <= XtensaOp.LDDEC: return Lacks(XtensaMissingOptions.Mac16);
            case >= XtensaOp.ANDB and <= XtensaOp.ALL8:
            case XtensaOp.BF or XtensaOp.BT or XtensaOp.MOVF or XtensaOp.MOVT:
                return Lacks(XtensaMissingOptions.Booleans);
            case XtensaOp.S32C1I: return Lacks(XtensaMissingOptions.S32C1I);
            case XtensaOp.RSR or XtensaOp.WSR or XtensaOp.XSR:
                return i.Imm switch
                {
                    LBEG or LEND or LCOUNT => Lacks(XtensaMissingOptions.Loops),
                    ACCLO or ACCHI or >= M0 and <= M0 + 3 => Lacks(XtensaMissingOptions.Mac16),
                    BR => Lacks(XtensaMissingOptions.Booleans),
                    SCOMPARE1 => Lacks(XtensaMissingOptions.S32C1I),
                    _ => false,
                };
            case XtensaOp.RUR or XtensaOp.WUR:
                return (FCR == i.Imm || FSR == i.Imm) && Lacks(XtensaMissingOptions.FloatingPoint);
            default: return IsCoprocessor0(i.Op) && Lacks(XtensaMissingOptions.FloatingPoint);
        }
    }

    void Execute(in XtensaInstruction i, uint pc)
    {
        uint next = pc + (uint)i.Length;
        if (XtensaMissingOptions.None != Missing && IsMissing(in i))
        {
            GeneralException(IllegalInstructionCause);
            return;
        }
        uint target = pc + (uint)i.Imm;
        bool jumped = false;
        bool isUserRegister = XtensaOp.RUR == i.Op || XtensaOp.WUR == i.Op;
        if (IsCoprocessor0(i.Op) || (isUserRegister && (FCR == i.Imm || FSR == i.Imm)))
        {
            if (0 == (specialRegisters[CPENABLE] & 1))
            {
                GeneralException(Coprocessor0DisabledCause);
                return;
            }
            if (!isUserRegister)
            {
                ExecuteFloat(in i, pc);
                return;
            }
        }
        if (isUserRegister && HasPie && IsPieUserRegister(i.Imm) &&
            0 == (specialRegisters[CPENABLE] & 8))
        {
            GeneralException(Coprocessor3DisabledCause);
            return;
        }
        switch (i.Op)
        {
            case XtensaOp.Pie:
                if (!ExecutePie(in i)) return;
                break;
            case XtensaOp.Illegal:
            case XtensaOp.Vector:
            case XtensaOp.ILL:
            case XtensaOp.ILL_N:
            case XtensaOp.LDDR32_P:
            case XtensaOp.SDDR32_P:
            case XtensaOp.RFDO:
            case XtensaOp.RFDD:
                GeneralException(IllegalInstructionCause);
                return;

            // Arithmetic and logic.
            case XtensaOp.AND: SetAr(i.R, Ar(i.S) & Ar(i.T)); break;
            case XtensaOp.OR: SetAr(i.R, Ar(i.S) | Ar(i.T)); break;
            case XtensaOp.XOR: SetAr(i.R, Ar(i.S) ^ Ar(i.T)); break;
            case XtensaOp.ADD: case XtensaOp.ADD_N: SetAr(i.R, Ar(i.S) + Ar(i.T)); break;
            case XtensaOp.ADDX2: SetAr(i.R, (Ar(i.S) << 1) + Ar(i.T)); break;
            case XtensaOp.ADDX4: SetAr(i.R, (Ar(i.S) << 2) + Ar(i.T)); break;
            case XtensaOp.ADDX8: SetAr(i.R, (Ar(i.S) << 3) + Ar(i.T)); break;
            case XtensaOp.SUB: SetAr(i.R, Ar(i.S) - Ar(i.T)); break;
            case XtensaOp.SUBX2: SetAr(i.R, (Ar(i.S) << 1) - Ar(i.T)); break;
            case XtensaOp.SUBX4: SetAr(i.R, (Ar(i.S) << 2) - Ar(i.T)); break;
            case XtensaOp.SUBX8: SetAr(i.R, (Ar(i.S) << 3) - Ar(i.T)); break;
            case XtensaOp.MULL: SetAr(i.R, Ar(i.S) * Ar(i.T)); break;
            case XtensaOp.MULUH: SetAr(i.R, (uint)(((ulong)Ar(i.S) * Ar(i.T)) >> 32)); break;
            case XtensaOp.MULSH: SetAr(i.R, (uint)(((long)(int)Ar(i.S) * (int)Ar(i.T)) >> 32)); break;
            case XtensaOp.MUL16U: SetAr(i.R, (Ar(i.S) & 0xFFFF) * (Ar(i.T) & 0xFFFF)); break;
            case XtensaOp.MUL16S: SetAr(i.R, (uint)((short)Ar(i.S) * (short)Ar(i.T))); break;
            case XtensaOp.QUOU:
            case XtensaOp.QUOS:
            case XtensaOp.REMU:
            case XtensaOp.REMS:
            {
                uint divisor = Ar(i.T);
                if (0 == divisor)
                {
                    GeneralException(IntegerDivideByZeroCause);
                    return;
                }
                uint dividend = Ar(i.S);
                Divided(dividend, divisor, XtensaOp.QUOS == i.Op || XtensaOp.REMS == i.Op, XtensaOp.REMU == i.Op || XtensaOp.REMS == i.Op);
                uint result;
                if (XtensaOp.QUOU == i.Op) result = dividend / divisor;
                else if (XtensaOp.REMU == i.Op) result = dividend % divisor;
                else if (0x8000_0000 == dividend && 0xFFFF_FFFF == divisor) result = XtensaOp.QUOS == i.Op ? dividend : 0;
                else if (XtensaOp.QUOS == i.Op) result = (uint)((int)dividend / (int)divisor);
                else result = (uint)((int)dividend % (int)divisor);
                SetAr(i.R, result);
                break;
            }
            case XtensaOp.MIN: SetAr(i.R, (uint)Math.Min((int)Ar(i.S), (int)Ar(i.T))); break;
            case XtensaOp.MAX: SetAr(i.R, (uint)Math.Max((int)Ar(i.S), (int)Ar(i.T))); break;
            case XtensaOp.MINU: SetAr(i.R, Math.Min(Ar(i.S), Ar(i.T))); break;
            case XtensaOp.MAXU: SetAr(i.R, Math.Max(Ar(i.S), Ar(i.T))); break;
            case XtensaOp.SALT: SetAr(i.R, (int)Ar(i.S) < (int)Ar(i.T) ? 1u : 0u); break;
            case XtensaOp.SALTU: SetAr(i.R, Ar(i.S) < Ar(i.T) ? 1u : 0u); break;
            case XtensaOp.MOVEQZ: if (0 == Ar(i.T)) SetAr(i.R, Ar(i.S)); break;
            case XtensaOp.MOVNEZ: if (0 != Ar(i.T)) SetAr(i.R, Ar(i.S)); break;
            case XtensaOp.MOVLTZ: if (0 > (int)Ar(i.T)) SetAr(i.R, Ar(i.S)); break;
            case XtensaOp.MOVGEZ: if (0 <= (int)Ar(i.T)) SetAr(i.R, Ar(i.S)); break;
            case XtensaOp.MOVF: if (!Bit(i.T)) SetAr(i.R, Ar(i.S)); break;
            case XtensaOp.MOVT: if (Bit(i.T)) SetAr(i.R, Ar(i.S)); break;
            case XtensaOp.NEG: SetAr(i.R, 0u - Ar(i.T)); break;
            case XtensaOp.ABS: SetAr(i.R, 0 > (int)Ar(i.T) ? 0u - Ar(i.T) : Ar(i.T)); break;
            case XtensaOp.SRC:
            {
                ulong pair = ((ulong)Ar(i.S) << 32) | Ar(i.T);
                SetAr(i.R, (uint)(pair >> (int)specialRegisters[SAR]));
                break;
            }
            case XtensaOp.SRL: SetAr(i.R, (uint)((ulong)Ar(i.T) >> (int)specialRegisters[SAR])); break;
            case XtensaOp.SLL: SetAr(i.R, (uint)(((ulong)Ar(i.S) << 32) >> (int)specialRegisters[SAR])); break;
            case XtensaOp.SRA: SetAr(i.R, (uint)((long)(int)Ar(i.T) >> (int)specialRegisters[SAR])); break;
            case XtensaOp.SLLI: SetAr(i.R, (uint)((ulong)Ar(i.S) << i.Imm)); break;
            case XtensaOp.SRAI: SetAr(i.R, (uint)((int)Ar(i.T) >> i.Imm)); break;
            case XtensaOp.SRLI: SetAr(i.R, Ar(i.T) >> i.Imm); break;
            case XtensaOp.EXTUI:
                SetAr(i.R, (Ar(i.T) >> i.S) & (uint)((1ul << i.Imm) - 1));
                break;
            case XtensaOp.SEXT:
            {
                int shift = 31 - i.Imm;
                SetAr(i.R, (uint)(((int)Ar(i.S) << shift) >> shift));
                break;
            }
            case XtensaOp.CLAMPS:
            {
                int value = (int)Ar(i.S);
                int high = (1 << i.Imm) - 1;
                int low = -(1 << i.Imm);
                SetAr(i.R, (uint)(value > high ? high : value < low ? low : value));
                break;
            }
            case XtensaOp.NSA:
            {
                uint value = Ar(i.S);
                uint normalized = 0 != (value & 0x8000_0000) ? ~value : value;
                SetAr(i.T, 0 == normalized ? 31u : (uint)BitOperations.LeadingZeroCount(normalized) - 1);
                break;
            }
            case XtensaOp.NSAU: SetAr(i.T, (uint)BitOperations.LeadingZeroCount(Ar(i.S))); break;
            case XtensaOp.SSR: specialRegisters[SAR] = Ar(i.S) & 0x1F; break;
            case XtensaOp.SSL: specialRegisters[SAR] = 32 - (Ar(i.S) & 0x1F); break;
            case XtensaOp.SSA8L: specialRegisters[SAR] = (Ar(i.S) & 3) * 8; break;
            case XtensaOp.SSA8B: specialRegisters[SAR] = 32 - (Ar(i.S) & 3) * 8; break;
            case XtensaOp.SSAI: specialRegisters[SAR] = (uint)i.Imm; break;

            // Booleans.
            case XtensaOp.ANDB: SetBit(i.R, Bit(i.S) && Bit(i.T)); break;
            case XtensaOp.ANDBC: SetBit(i.R, Bit(i.S) && !Bit(i.T)); break;
            case XtensaOp.ORB: SetBit(i.R, Bit(i.S) || Bit(i.T)); break;
            case XtensaOp.ORBC: SetBit(i.R, Bit(i.S) || !Bit(i.T)); break;
            case XtensaOp.XORB: SetBit(i.R, Bit(i.S) ^ Bit(i.T)); break;
            case XtensaOp.ANY4: case XtensaOp.ALL4: case XtensaOp.ANY8: case XtensaOp.ALL8:
            {
                int count = XtensaOp.ANY4 == i.Op || XtensaOp.ALL4 == i.Op ? 4 : 8;
                uint group = (specialRegisters[BR] >> (i.S & ~(count - 1))) & ((1u << count) - 1);
                bool all = XtensaOp.ALL4 == i.Op || XtensaOp.ALL8 == i.Op;
                SetBit(i.T, all ? (1u << count) - 1 == group : 0 != group);
                break;
            }

            // Special registers and processor control.
            case XtensaOp.RSR: SetAr(i.T, ReadSpecial(i.Imm)); break;
            case XtensaOp.WSR: WriteSpecial(i.Imm, Ar(i.T)); break;
            case XtensaOp.XSR:
            {
                uint old = ReadSpecial(i.Imm);
                WriteSpecial(i.Imm, Ar(i.T));
                SetAr(i.T, old);
                break;
            }
            case XtensaOp.RUR: SetAr(i.R, ReadUser(i.Imm)); break;
            case XtensaOp.WUR: WriteUser(i.Imm, Ar(i.T)); break;
            case XtensaOp.RER: SetAr(i.T, 0); break;
            case XtensaOp.WER: break;
            case XtensaOp.RSIL:
            {
                uint ps = specialRegisters[PS];
                SetAr(i.T, ps);
                specialRegisters[PS] = (ps & ~PsIntLevel) | (uint)i.Imm;
                break;
            }
            case XtensaOp.WAITI:
                specialRegisters[PS] = (specialRegisters[PS] & ~PsIntLevel) | (uint)i.Imm;
                Waiting = true;
                break;
            case XtensaOp.BREAK:
            case XtensaOp.BREAK_N:
            {
                int first = i.S;
                int second = XtensaOp.BREAK == i.Op ? i.T : 0;
                if (null != Break && Break(this, first, second))
                {
                    Pc = next;
                    return;
                }
                Pc = pc;
                DebugException(XtensaOp.BREAK == i.Op ? 1u << 3 : 1u << 4);
                if (pc == Pc) Pc = next;
                return;
            }
            case XtensaOp.SYSCALL:
                Pc = pc;
                GeneralException(SyscallCause);
                return;
            case XtensaOp.SIMCALL:
                SimCall?.Invoke(this);
                break;
            case XtensaOp.ISYNC: case XtensaOp.RSYNC: case XtensaOp.ESYNC: case XtensaOp.DSYNC: case XtensaOp.EXCW:
            case XtensaOp.MEMW: case XtensaOp.EXTW: case XtensaOp.NOP: case XtensaOp.NOP_N:
                break;
            case XtensaOp.RFE:
                specialRegisters[PS] &= ~PsExcm;
                Pc = specialRegisters[EPC1];
                return;
            case XtensaOp.RFDE:
                specialRegisters[PS] &= ~PsExcm;
                Pc = specialRegisters[DEPC];
                return;
            case XtensaOp.RFWO:
            case XtensaOp.RFWU:
            {
                uint ps = specialRegisters[PS];
                uint bit = 1u << WindowBase;
                if (XtensaOp.RFWO == i.Op) specialRegisters[WINDOWSTART] &= ~bit;
                else specialRegisters[WINDOWSTART] |= bit;
                WindowBase = (int)((ps & PsOwb) >> PsOwbShift);
                specialRegisters[PS] = ps & ~PsExcm;
                Pc = specialRegisters[EPC1];
                return;
            }
            case XtensaOp.RFI:
                if (2 > i.Imm || 7 < i.Imm)
                {
                    Pc = pc;
                    GeneralException(IllegalInstructionCause);
                    return;
                }
                Pc = specialRegisters[EPC1 + i.Imm - 1];
                specialRegisters[PS] = specialRegisters[EPS2 + i.Imm - 2] & PsMask;
                return;
            case XtensaOp.RITLB0: case XtensaOp.RITLB1: case XtensaOp.RDTLB0: case XtensaOp.RDTLB1:
                SetAr(i.T, ReadTlb(Ar(i.S), XtensaOp.RITLB0 == i.Op || XtensaOp.RITLB1 == i.Op,
                    XtensaOp.RITLB1 == i.Op || XtensaOp.RDTLB1 == i.Op));
                break;
            case XtensaOp.PITLB: case XtensaOp.PDTLB:
                SetAr(i.T, (Ar(i.S) & 0xE000_0000) | 1);
                break;
            case XtensaOp.WITLB: case XtensaOp.WDTLB:
                WriteTlb(Ar(i.S), Ar(i.T), XtensaOp.WITLB == i.Op);
                break;
            case XtensaOp.IITLB: case XtensaOp.IDTLB:
                break;

            // Windows.
            case XtensaOp.MOVSP:
            {
                int windowBase = WindowBase;
                if (!WindowStartBit(windowBase - 1) && !WindowStartBit(windowBase - 2) && !WindowStartBit(windowBase - 3))
                {
                    Pc = pc;
                    GeneralException(AllocaCause);
                    return;
                }
                SetAr(i.T, Ar(i.S));
                break;
            }
            case XtensaOp.ROTW:
                WindowBase = (WindowBase + i.Imm) & 15;
                break;
            case XtensaOp.ENTRY:
            {
                uint ps = specialRegisters[PS];
                int callInc = (int)((ps & PsCallInc) >> PsCallIncShift);
                uint stack = Ar(i.S) - (uint)i.Imm;
                SetAr((callInc << 2) | (i.S & 3), stack);
                int windowBase = (WindowBase + callInc) & 15;
                WindowBase = windowBase;
                specialRegisters[WINDOWSTART] |= 1u << windowBase;
                break;
            }
            case XtensaOp.RETW:
            case XtensaOp.RETW_N:
            {
                uint returnAddress = Ar(0);
                int n = (int)(returnAddress >> 30);
                int oldBase = WindowBase;
                if (0 == n)
                {
                    Pc = pc;
                    GeneralException(IllegalInstructionCause);
                    return;
                }
                int newBase = (oldBase - n) & 15;
                WindowBase = newBase;
                if (WindowStartBit(newBase))
                {
                    specialRegisters[WINDOWSTART] &= ~(1u << oldBase);
                    Pc = (pc & 0xC000_0000) | (returnAddress & 0x3FFF_FFFF);
                    return;
                }
                uint ps = specialRegisters[PS];
                specialRegisters[PS] = (ps & ~PsOwb) | ((uint)oldBase << PsOwbShift) | PsExcm;
                specialRegisters[EPC1] = pc;
                Pc = specialRegisters[VECBASE] + UnderflowVectorOffsets[n];
                return;
            }

            // Jumps and calls.
            case XtensaOp.RET:
            case XtensaOp.RET_N:
                Pc = Ar(0);
                return;
            case XtensaOp.JX:
                Pc = Ar(i.S);
                return;
            case XtensaOp.J:
                jumpTaken = true;
                Pc = target;
                return;
            case XtensaOp.CALL0:
                SetAr(0, next);
                Pc = (pc & ~3u) + (uint)i.Imm;
                return;
            case XtensaOp.CALL4: case XtensaOp.CALL8: case XtensaOp.CALL12:
                Call(i.Op - XtensaOp.CALL0, pc, (pc & ~3u) + (uint)i.Imm);
                return;
            case XtensaOp.CALLX0:
            {
                uint destination = Ar(i.S);
                SetAr(0, next);
                Pc = destination;
                return;
            }
            case XtensaOp.CALLX4: case XtensaOp.CALLX8: case XtensaOp.CALLX12:
                Call(i.Op - XtensaOp.CALLX0, pc, Ar(i.S));
                return;

            // Loads and stores.
            case XtensaOp.L32R:
            {
                uint address = 0 != (specialRegisters[LITBASE] & 1)
                    ? (specialRegisters[LITBASE] & 0xFFFF_F000) + (uint)i.Imm
                    : ((pc + 3) & ~3u) + (uint)i.Imm;
                SetAr(i.T, LoadLiteral(address));
                break;
            }
            case XtensaOp.L8UI: SetAr(i.T, Load8(Ar(i.S) + (uint)i.Imm)); break;
            case XtensaOp.L16UI: SetAr(i.T, Load16(Ar(i.S) + (uint)i.Imm)); break;
            case XtensaOp.L16SI: SetAr(i.T, (uint)(short)Load16(Ar(i.S) + (uint)i.Imm)); break;
            case XtensaOp.L32I: case XtensaOp.L32I_N: case XtensaOp.L32AI:
                SetAr(i.T, Load32(Ar(i.S) + (uint)i.Imm));
                break;
            case XtensaOp.S8I: Store8(Ar(i.S) + (uint)i.Imm, (byte)Ar(i.T)); break;
            case XtensaOp.S16I: Store16(Ar(i.S) + (uint)i.Imm, (ushort)Ar(i.T)); break;
            case XtensaOp.S32I: case XtensaOp.S32I_N: case XtensaOp.S32RI: case XtensaOp.S32NB:
                Store32(Ar(i.S) + (uint)i.Imm, Ar(i.T));
                break;
            case XtensaOp.S32C1I:
            {
                uint address = Ar(i.S) + (uint)i.Imm;
                uint old = Load32(address);
                if (old == specialRegisters[SCOMPARE1]) Store32(address, Ar(i.T));
                SetAr(i.T, old);
                break;
            }
            case XtensaOp.L32E: SetAr(i.T, Load32(Ar(i.S) + (uint)i.Imm)); break;
            case XtensaOp.S32E: Store32(Ar(i.S) + (uint)i.Imm, Ar(i.T)); break;
            case XtensaOp.MOVI: SetAr(i.T, (uint)i.Imm); break;
            case XtensaOp.MOVI_N: SetAr(i.S, (uint)i.Imm); break;
            case XtensaOp.MOV_N: SetAr(i.T, Ar(i.S)); break;
            case XtensaOp.ADDI: case XtensaOp.ADDMI: SetAr(i.T, Ar(i.S) + (uint)i.Imm); break;
            case XtensaOp.ADDI_N: SetAr(i.R, Ar(i.S) + (uint)i.Imm); break;

            // Branches.
            case XtensaOp.BEQZ: case XtensaOp.BEQZ_N: jumped = 0 == Ar(i.S); break;
            case XtensaOp.BNEZ: case XtensaOp.BNEZ_N: jumped = 0 != Ar(i.S); break;
            case XtensaOp.BLTZ: jumped = 0 > (int)Ar(i.S); break;
            case XtensaOp.BGEZ: jumped = 0 <= (int)Ar(i.S); break;
            case XtensaOp.BEQI: jumped = i.Imm2 == (int)Ar(i.S); break;
            case XtensaOp.BNEI: jumped = i.Imm2 != (int)Ar(i.S); break;
            case XtensaOp.BLTI: jumped = (int)Ar(i.S) < i.Imm2; break;
            case XtensaOp.BGEI: jumped = (int)Ar(i.S) >= i.Imm2; break;
            case XtensaOp.BLTUI: jumped = Ar(i.S) < (uint)i.Imm2; break;
            case XtensaOp.BGEUI: jumped = Ar(i.S) >= (uint)i.Imm2; break;
            case XtensaOp.BF: jumped = !Bit(i.S); break;
            case XtensaOp.BT: jumped = Bit(i.S); break;
            case XtensaOp.BNONE: jumped = 0 == (Ar(i.S) & Ar(i.T)); break;
            case XtensaOp.BANY: jumped = 0 != (Ar(i.S) & Ar(i.T)); break;
            case XtensaOp.BALL: jumped = 0 == (~Ar(i.S) & Ar(i.T)); break;
            case XtensaOp.BNALL: jumped = 0 != (~Ar(i.S) & Ar(i.T)); break;
            case XtensaOp.BEQ: jumped = Ar(i.S) == Ar(i.T); break;
            case XtensaOp.BNE: jumped = Ar(i.S) != Ar(i.T); break;
            case XtensaOp.BLT: jumped = (int)Ar(i.S) < (int)Ar(i.T); break;
            case XtensaOp.BGE: jumped = (int)Ar(i.S) >= (int)Ar(i.T); break;
            case XtensaOp.BLTU: jumped = Ar(i.S) < Ar(i.T); break;
            case XtensaOp.BGEU: jumped = Ar(i.S) >= Ar(i.T); break;
            case XtensaOp.BBC: jumped = 0 == (Ar(i.S) & (1u << (int)(Ar(i.T) & 31))); break;
            case XtensaOp.BBS: jumped = 0 != (Ar(i.S) & (1u << (int)(Ar(i.T) & 31))); break;
            case XtensaOp.BBCI: jumped = 0 == (Ar(i.S) & (1u << i.Imm2)); break;
            case XtensaOp.BBSI: jumped = 0 != (Ar(i.S) & (1u << i.Imm2)); break;
            case XtensaOp.LOOP:
            case XtensaOp.LOOPNEZ:
            case XtensaOp.LOOPGTZ:
            {
                uint count = Ar(i.S);
                specialRegisters[LCOUNT] = count - 1;
                specialRegisters[LBEG] = next;
                specialRegisters[LEND] = target;
                if (XtensaOp.LOOPNEZ == i.Op) jumped = 0 == count;
                else if (XtensaOp.LOOPGTZ == i.Op) jumped = 0 >= (int)count;
                break;
            }

            // MAC16.
            case XtensaOp.MUL_AA: case XtensaOp.MUL_AD: case XtensaOp.MUL_DA: case XtensaOp.MUL_DD:
                MultiplyAccumulate(in i, Mac16Operand(i.Op, true, i.Imm2 >> 4), Mac16Operand(i.Op, false, i.Imm2 & 15));
                break;
            case XtensaOp.MULA_DA_LDINC: case XtensaOp.MULA_DA_LDDEC:
            case XtensaOp.MULA_DD_LDINC: case XtensaOp.MULA_DD_LDDEC:
            {
                bool dd = XtensaOp.MULA_DD_LDINC == i.Op || XtensaOp.MULA_DD_LDDEC == i.Op;
                uint x = specialRegisters[M0 + (i.Imm2 >> 4)];
                uint y = dd ? specialRegisters[M0 + (i.Imm2 & 15)] : Ar(i.Imm2 & 15);
                bool increment = XtensaOp.MULA_DA_LDINC == i.Op || XtensaOp.MULA_DD_LDINC == i.Op;
                uint address = Ar(i.S) + (increment ? 4u : unchecked((uint)-4));
                uint loaded = Load32(address);
                MultiplyAccumulate(in i, x, y);
                specialRegisters[M0 + i.R] = loaded;
                SetAr(i.S, address);
                break;
            }
            case XtensaOp.LDINC: case XtensaOp.LDDEC:
            {
                uint address = Ar(i.S) + (XtensaOp.LDINC == i.Op ? 4u : unchecked((uint)-4));
                specialRegisters[M0 + i.R] = Load32(address);
                SetAr(i.S, address);
                break;
            }

            default:
                throw new InvalidOperationException("Not executed: " + i.Op);
        }
        if (jumped)
        {
            jumpTaken = true;
            Pc = target;
            return;
        }
        if (next == specialRegisters[LEND] && 0 != specialRegisters[LCOUNT] && 0 == (specialRegisters[PS] & PsExcm))
        {
            --specialRegisters[LCOUNT];
            next = specialRegisters[LBEG];
        }
        Pc = next;
    }

    void Call(int n, uint pc, uint destination)
    {
        SetAr(n * 4, ((uint)n << 30) | ((pc + 3) & 0x3FFF_FFFF));
        specialRegisters[PS] = (specialRegisters[PS] & ~PsCallInc) | ((uint)n << PsCallIncShift);
        Pc = destination;
    }

    // MAC16: the X operand is an address register for AA and AD, an MR register for DA and DD; the Y operand is an
    // address register for AA and DA, an MR register for AD and DD.
    uint Mac16Operand(XtensaOp op, bool x, int number)
    {
        bool fromAr = x ? XtensaOp.MUL_AA == op || XtensaOp.MUL_AD == op : XtensaOp.MUL_AA == op || XtensaOp.MUL_DA == op;
        return fromAr ? Ar(number) : specialRegisters[M0 + number];
    }

    long Accumulator
    {
        get => ((long)(sbyte)specialRegisters[ACCHI] << 32) | specialRegisters[ACCLO];
        set
        {
            specialRegisters[ACCLO] = (uint)value;
            specialRegisters[ACCHI] = (uint)(value >> 32) & 0xFF;
        }
    }

    void MultiplyAccumulate(in XtensaInstruction i, uint x, uint y)
    {
        int kind = i.Imm >> 2;
        int halves = i.Imm & 3;
        uint xHalf = 0 != (halves & 1) ? x >> 16 : x & 0xFFFF;
        uint yHalf = 0 != (halves & 2) ? y >> 16 : y & 0xFFFF;
        long product = 0 == kind ? (long)xHalf * yHalf : (long)(short)xHalf * (short)yHalf;
        Accumulator = kind switch
        {
            0 or 1 => product,
            2 => Accumulator + product,
            _ => Accumulator - product,
        };
    }

    // The ESP32-S3 core has the region protection option: 8 regions of 512 MB, each with a 4-bit access mode, for
    // instruction and data accesses. The modes are kept and read back; accesses are not checked against them.
    readonly uint[] instructionRegionModes = Enumerable.Repeat(2u, 8).ToArray();
    readonly uint[] dataRegionModes = Enumerable.Repeat(2u, 8).ToArray();

    uint ReadTlb(uint address, bool instruction, bool attributes)
    {
        int region = (int)(address >> 29);
        if (!attributes) return address & 0xE000_0000;
        return (address & 0xE000_0000) | (instruction ? instructionRegionModes : dataRegionModes)[region];
    }

    void WriteTlb(uint address, uint value, bool instruction)
    {
        (instruction ? instructionRegionModes : dataRegionModes)[(int)(address >> 29)] = value & 0xF;
    }
}
