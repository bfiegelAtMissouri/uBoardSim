// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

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

    static bool IsUserRegister(XtensaOp op) => XtensaOp.RUR == op || XtensaOp.WUR == op;

    /// <summary>The instruction is one that <see cref="CanExecute"/> can refuse.</summary>
    bool NeedsCheck(in XtensaInstruction i) => IsCoprocessor0(i.Op) || IsUserRegister(i.Op) || IsMissing(in i);

    /// <summary>False if the instruction took an exception instead: the core lacks its option, or its coprocessor is off.
    /// </summary>
    bool CanExecute(in XtensaInstruction i)
    {
        int cause;
        bool isUserRegister = IsUserRegister(i.Op);
        bool isFloat = isUserRegister ? FCR == i.Imm || FSR == i.Imm : IsCoprocessor0(i.Op);
        if (IsMissing(in i)) cause = IllegalInstructionCause;
        else if (isFloat && 0 == (specialRegisters[CPENABLE] & 1)) cause = Coprocessor0DisabledCause;
        else if (isUserRegister && HasPie && IsPieUserRegister(i.Imm) && 0 == (specialRegisters[CPENABLE] & 8)) cause = Coprocessor3DisabledCause;
        else return true;
        GeneralException(cause);
        return false;
    }

    /// <summary>Executes a decoded instruction at <paramref name="pc"/>. Sets Pc to the next instruction (or to an
    /// exception vector).</summary>
    void Execute(in XtensaInstruction i, uint pc)
    {
        uint next = pc + (uint)i.Length;
        uint target = pc + (uint)i.Imm;
        bool jumped = false;
        // Every case shares these reads and the writes at WriteR, WriteS, and WriteT: with a register's own access in each case, the
        // method is too large for the .NET compiler to optimize.
        ref uint registers = ref MemoryMarshal.GetArrayDataReference(physical);
        uint s = Unsafe.Add(ref registers, (window + i.S) & 63), t = Unsafe.Add(ref registers, (window + i.T) & 63);
        uint value;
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
            case XtensaOp.AND: value = s & t; goto WriteR;
            case XtensaOp.OR: value = s | t; goto WriteR;
            case XtensaOp.XOR: value = s ^ t; goto WriteR;
            case XtensaOp.ADD: case XtensaOp.ADD_N: value = s + t; goto WriteR;
            case XtensaOp.ADDX2: value = (s << 1) + t; goto WriteR;
            case XtensaOp.ADDX4: value = (s << 2) + t; goto WriteR;
            case XtensaOp.ADDX8: value = (s << 3) + t; goto WriteR;
            case XtensaOp.SUB: value = s - t; goto WriteR;
            case XtensaOp.SUBX2: value = (s << 1) - t; goto WriteR;
            case XtensaOp.SUBX4: value = (s << 2) - t; goto WriteR;
            case XtensaOp.SUBX8: value = (s << 3) - t; goto WriteR;
            case XtensaOp.MULL: value = s * t; goto WriteR;
            case XtensaOp.MULUH: value = (uint)(((ulong)s * t) >> 32); goto WriteR;
            case XtensaOp.MULSH: value = (uint)(((long)(int)s * (int)t) >> 32); goto WriteR;
            case XtensaOp.MUL16U: value = (s & 0xFFFF) * (t & 0xFFFF); goto WriteR;
            case XtensaOp.MUL16S: value = (uint)((short)s * (short)t); goto WriteR;
            case XtensaOp.QUOU:
            case XtensaOp.QUOS:
            case XtensaOp.REMU:
            case XtensaOp.REMS:
            {
                uint divisor = t;
                if (0 == divisor)
                {
                    GeneralException(IntegerDivideByZeroCause);
                    return;
                }
                uint dividend = s;
                Divided(dividend, divisor, XtensaOp.QUOS == i.Op || XtensaOp.REMS == i.Op, XtensaOp.REMU == i.Op || XtensaOp.REMS == i.Op);
                uint result;
                if (XtensaOp.QUOU == i.Op) result = dividend / divisor;
                else if (XtensaOp.REMU == i.Op) result = dividend % divisor;
                else if (0x8000_0000 == dividend && 0xFFFF_FFFF == divisor) result = XtensaOp.QUOS == i.Op ? dividend : 0;
                else if (XtensaOp.QUOS == i.Op) result = (uint)((int)dividend / (int)divisor);
                else result = (uint)((int)dividend % (int)divisor);
                value = result;
                goto WriteR;
            }
            case XtensaOp.MIN: value = (uint)Math.Min((int)s, (int)t); goto WriteR;
            case XtensaOp.MAX: value = (uint)Math.Max((int)s, (int)t); goto WriteR;
            case XtensaOp.MINU: value = Math.Min(s, t); goto WriteR;
            case XtensaOp.MAXU: value = Math.Max(s, t); goto WriteR;
            case XtensaOp.SALT: value = (int)s < (int)t ? 1u : 0u; goto WriteR;
            case XtensaOp.SALTU: value = s < t ? 1u : 0u; goto WriteR;
            case XtensaOp.MOVEQZ: value = s; if (0 == t) goto WriteR; break;
            case XtensaOp.MOVNEZ: value = s; if (0 != t) goto WriteR; break;
            case XtensaOp.MOVLTZ: value = s; if (0 > (int)t) goto WriteR; break;
            case XtensaOp.MOVGEZ: value = s; if (0 <= (int)t) goto WriteR; break;
            case XtensaOp.MOVF: value = s; if (!Bit(i.T)) goto WriteR; break;
            case XtensaOp.MOVT: value = s; if (Bit(i.T)) goto WriteR; break;
            case XtensaOp.NEG: value = 0u - t; goto WriteR;
            case XtensaOp.ABS: value = 0 > (int)t ? 0u - t : t; goto WriteR;
            case XtensaOp.SRC:
            {
                ulong pair = ((ulong)s << 32) | t;
                value = (uint)(pair >> (int)specialRegisters[SAR]);
                goto WriteR;
            }
            case XtensaOp.SRL: value = (uint)((ulong)t >> (int)specialRegisters[SAR]); goto WriteR;
            case XtensaOp.SLL: value = (uint)(((ulong)s << 32) >> (int)specialRegisters[SAR]); goto WriteR;
            case XtensaOp.SRA: value = (uint)((long)(int)t >> (int)specialRegisters[SAR]); goto WriteR;
            case XtensaOp.SLLI: value = (uint)((ulong)s << i.Imm); goto WriteR;
            case XtensaOp.SRAI: value = (uint)((int)t >> i.Imm); goto WriteR;
            case XtensaOp.SRLI: value = t >> i.Imm; goto WriteR;
            case XtensaOp.EXTUI:
                value = (t >> i.S) & (uint)((1ul << i.Imm) - 1);
                goto WriteR;
            case XtensaOp.SEXT:
            {
                int shift = 31 - i.Imm;
                value = (uint)(((int)s << shift) >> shift);
                goto WriteR;
            }
            case XtensaOp.CLAMPS:
            {
                int number = (int)s;
                int high = (1 << i.Imm) - 1;
                int low = -(1 << i.Imm);
                value = (uint)(number > high ? high : number < low ? low : number);
                goto WriteR;
            }
            case XtensaOp.NSA:
            {
                uint normalized = 0 != (s & 0x8000_0000) ? ~s : s;
                value = 0 == normalized ? 31u : (uint)BitOperations.LeadingZeroCount(normalized) - 1;
                goto WriteT;
            }
            case XtensaOp.NSAU: value = (uint)BitOperations.LeadingZeroCount(s); goto WriteT;
            case XtensaOp.SSR: specialRegisters[SAR] = s & 0x1F; break;
            case XtensaOp.SSL: specialRegisters[SAR] = 32 - (s & 0x1F); break;
            case XtensaOp.SSA8L: specialRegisters[SAR] = (s & 3) * 8; break;
            case XtensaOp.SSA8B: specialRegisters[SAR] = 32 - (s & 3) * 8; break;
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
            case XtensaOp.RSR: value = ReadSpecial(i.Imm); goto WriteT;
            case XtensaOp.WSR: WriteSpecial(i.Imm, t); break;
            case XtensaOp.XSR:
            {
                uint old = ReadSpecial(i.Imm);
                WriteSpecial(i.Imm, t);
                value = old;
                goto WriteT;
            }
            case XtensaOp.RUR: value = ReadUser(i.Imm); goto WriteR;
            case XtensaOp.WUR: WriteUser(i.Imm, t); break;
            case XtensaOp.RER: value = 0; goto WriteT;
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
                if (XtensaOp.RFWO == i.Op) WindowStart &= ~bit;
                else WindowStart |= bit;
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
                value = ReadTlb(s, XtensaOp.RITLB0 == i.Op || XtensaOp.RITLB1 == i.Op,
                    XtensaOp.RITLB1 == i.Op || XtensaOp.RDTLB1 == i.Op);
                goto WriteT;
            case XtensaOp.PITLB: case XtensaOp.PDTLB:
                value = (s & 0xE000_0000) | 1;
                goto WriteT;
            case XtensaOp.WITLB: case XtensaOp.WDTLB:
                WriteTlb(s, t, XtensaOp.WITLB == i.Op);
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
                value = s;
                goto WriteT;
            }
            case XtensaOp.ROTW:
                WindowBase = (WindowBase + i.Imm) & 15;
                break;
            case XtensaOp.ENTRY:
            {
                uint ps = specialRegisters[PS];
                int callInc = (int)((ps & PsCallInc) >> PsCallIncShift);
                uint stack = s - (uint)i.Imm;
                SetAr((callInc << 2) | (i.S & 3), stack);
                int windowBase = (WindowBase + callInc) & 15;
                WindowBase = windowBase;
                WindowStart |= 1u << windowBase;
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
                    WindowStart &= ~(1u << oldBase);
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
                Pc = s;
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
                uint destination = s;
                SetAr(0, next);
                Pc = destination;
                return;
            }
            case XtensaOp.CALLX4: case XtensaOp.CALLX8: case XtensaOp.CALLX12:
                Call(i.Op - XtensaOp.CALLX0, pc, s);
                return;

            // Loads and stores.
            case XtensaOp.L32R:
            {
                uint address = 0 != (specialRegisters[LITBASE] & 1)
                    ? (specialRegisters[LITBASE] & 0xFFFF_F000) + (uint)i.Imm
                    : ((pc + 3) & ~3u) + (uint)i.Imm;
                value = LoadLiteral(address);
                goto WriteT;
            }
            case XtensaOp.L8UI: value = Load8(s + (uint)i.Imm); goto WriteT;
            case XtensaOp.L16UI: value = Load16(s + (uint)i.Imm); goto WriteT;
            case XtensaOp.L16SI: value = (uint)(short)Load16(s + (uint)i.Imm); goto WriteT;
            case XtensaOp.L32I: case XtensaOp.L32I_N: case XtensaOp.L32AI:
                value = Load32(s + (uint)i.Imm);
                goto WriteT;
            case XtensaOp.S8I: Store8(s + (uint)i.Imm, (byte)t); break;
            case XtensaOp.S16I: Store16(s + (uint)i.Imm, (ushort)t); break;
            case XtensaOp.S32I: case XtensaOp.S32I_N: case XtensaOp.S32RI: case XtensaOp.S32NB:
                Store32(s + (uint)i.Imm, t);
                break;
            case XtensaOp.S32C1I:
            {
                uint address = s + (uint)i.Imm;
                uint old = Load32(address);
                if (old == specialRegisters[SCOMPARE1]) Store32(address, t);
                value = old;
                goto WriteT;
            }
            case XtensaOp.L32E: value = Load32(s + (uint)i.Imm); goto WriteT;
            case XtensaOp.S32E: Store32(s + (uint)i.Imm, t); break;
            case XtensaOp.MOVI: value = (uint)i.Imm; goto WriteT;
            case XtensaOp.MOVI_N: value = (uint)i.Imm; goto WriteS;
            case XtensaOp.MOV_N: value = s; goto WriteT;
            case XtensaOp.ADDI: case XtensaOp.ADDMI: value = s + (uint)i.Imm; goto WriteT;
            case XtensaOp.ADDI_N: value = s + (uint)i.Imm; goto WriteR;

            // Branches.
            case XtensaOp.BEQZ: case XtensaOp.BEQZ_N: jumped = 0 == s; break;
            case XtensaOp.BNEZ: case XtensaOp.BNEZ_N: jumped = 0 != s; break;
            case XtensaOp.BLTZ: jumped = 0 > (int)s; break;
            case XtensaOp.BGEZ: jumped = 0 <= (int)s; break;
            case XtensaOp.BEQI: jumped = i.Imm2 == (int)s; break;
            case XtensaOp.BNEI: jumped = i.Imm2 != (int)s; break;
            case XtensaOp.BLTI: jumped = (int)s < i.Imm2; break;
            case XtensaOp.BGEI: jumped = (int)s >= i.Imm2; break;
            case XtensaOp.BLTUI: jumped = s < (uint)i.Imm2; break;
            case XtensaOp.BGEUI: jumped = s >= (uint)i.Imm2; break;
            case XtensaOp.BF: jumped = !Bit(i.S); break;
            case XtensaOp.BT: jumped = Bit(i.S); break;
            case XtensaOp.BNONE: jumped = 0 == (s & t); break;
            case XtensaOp.BANY: jumped = 0 != (s & t); break;
            case XtensaOp.BALL: jumped = 0 == (~s & t); break;
            case XtensaOp.BNALL: jumped = 0 != (~s & t); break;
            case XtensaOp.BEQ: jumped = s == t; break;
            case XtensaOp.BNE: jumped = s != t; break;
            case XtensaOp.BLT: jumped = (int)s < (int)t; break;
            case XtensaOp.BGE: jumped = (int)s >= (int)t; break;
            case XtensaOp.BLTU: jumped = s < t; break;
            case XtensaOp.BGEU: jumped = s >= t; break;
            case XtensaOp.BBC: jumped = 0 == (s & (1u << (int)(t & 31))); break;
            case XtensaOp.BBS: jumped = 0 != (s & (1u << (int)(t & 31))); break;
            case XtensaOp.BBCI: jumped = 0 == (s & (1u << i.Imm2)); break;
            case XtensaOp.BBSI: jumped = 0 != (s & (1u << i.Imm2)); break;
            case XtensaOp.LOOP:
            case XtensaOp.LOOPNEZ:
            case XtensaOp.LOOPGTZ:
            {
                uint count = s;
                specialRegisters[LCOUNT] = count - 1;
                specialRegisters[LBEG] = next;
                LoopEnd = target;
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
                uint address = s + (increment ? 4u : unchecked((uint)-4));
                uint loaded = Load32(address);
                MultiplyAccumulate(in i, x, y);
                specialRegisters[M0 + i.R] = loaded;
                SetAr(i.S, address);
                break;
            }
            case XtensaOp.LDINC: case XtensaOp.LDDEC:
            {
                uint address = s + (XtensaOp.LDINC == i.Op ? 4u : unchecked((uint)-4));
                specialRegisters[M0 + i.R] = Load32(address);
                SetAr(i.S, address);
                break;
            }

            case >= XtensaOp.LSI and <= XtensaOp.MOVT_S:
                ExecuteFloat(in i, pc);
                return;

            default:
                throw new InvalidOperationException("Not executed: " + i.Op);

            WriteR:
                Address(i.R) = value;
                break;
            WriteS:
                Address(i.S) = value;
                break;
            WriteT:
                Address(i.T) = value;
                break;
        }
        if (jumped)
        {
            jumpTaken = true;
            Pc = target;
            return;
        }
        if (next == loopEnd && 0 != specialRegisters[LCOUNT] && 0 == (specialRegisters[PS] & PsExcm))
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
