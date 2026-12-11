// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Xtensa;

/// <summary>
/// Decodes the instructions of the ESP32-S3's Xtensa LX7 configuration: the core instruction set with the code density,
/// windowed register, loop, multiply and divide, MIN/MAX, NSA, SEXT, CLAMPS, boolean, MAC16, S32C1I, and single
/// precision floating point options. The set of legal encodings matches the GNU disassembler for this configuration
/// (tests/XtensaGolden).
/// </summary>
public static class XtensaDecoder
{
    /// <summary>The values of the 4-bit immediate of BEQI, BNEI, BLTI, and BGEI.</summary>
    public static readonly int[] B4Const = [-1, 1, 2, 3, 4, 5, 6, 7, 8, 10, 12, 16, 32, 64, 128, 256];

    /// <summary>The values of the 4-bit immediate of BLTUI and BGEUI.</summary>
    public static readonly int[] B4ConstU = [32768, 65536, 2, 3, 4, 5, 6, 7, 8, 10, 12, 16, 32, 64, 128, 256];

    /// <summary>The number of bytes in the instruction whose first byte is <paramref name="firstByte"/>.</summary>
    public static int LengthOf(byte firstByte)
    {
        int op0 = firstByte & 0xF;
        if (8 > op0) return 3;
        return 0xE > op0 ? 2 : 4;
    }

    /// <summary>The special registers that RSR may read, by number.</summary>
    public static bool IsReadableSpecialRegister(int sr) => sr switch
    {
        0 or 1 or 2 or 3 or 4 or 5 or 12 or 16 or 17 or 32 or 33 or 34 or 35 or 72 or 73 or 95 or 96 or 97 or 99 or 104
            or 128 or 129 or 144 or 145 or 160 or 161 or 176 or 192 or 208 or 224 or 226 or 228 or 230 or 231 or 232
            or 233 or 234 or 235 or 236 or 237 or 238 or 240 or 241 or 242 or 244 or 245 or 246 or 247 => true,
        _ => (177 <= sr && 183 >= sr) || (194 <= sr && 199 >= sr) || (209 <= sr && 215 >= sr),
    };

    /// <summary>The special registers that WSR may write, by number.</summary>
    public static bool IsWritableSpecialRegister(int sr) => sr switch
    {
        0 or 1 or 2 or 3 or 4 or 5 or 12 or 16 or 17 or 32 or 33 or 34 or 35 or 72 or 73 or 89 or 95 or 96 or 97 or 99
            or 104 or 128 or 129 or 144 or 145 or 160 or 161 or 176 or 192 or 224 or 226 or 227 or 228 or 230 or 231
            or 232 or 233 or 234 or 236 or 237 or 238 or 240 or 241 or 242 or 244 or 245 or 246 or 247 => true,
        _ => (177 <= sr && 183 >= sr) || (194 <= sr && 199 >= sr) || (209 <= sr && 215 >= sr),
    };

    /// <summary>The special registers that XSR may exchange, by number.</summary>
    public static bool IsExchangeableSpecialRegister(int sr) =>
        IsReadableSpecialRegister(sr) && IsWritableSpecialRegister(sr) && 176 != sr && 226 != sr;

    /// <summary>The user registers that RUR and WUR name: the vector extension's state (0 to 18), THREADPTR (231), the
    /// floating point control and status registers FCR (232) and FSR (233), and, on the classic ESP32's LX6 cores
    /// (<paramref name="lx6"/>), its double-precision registers F64R_LO, F64R_HI, and F64S (234 to 236).</summary>
    public static bool IsUserRegister(int ur, bool lx6 = false) =>
        18 >= ur || 231 == ur || 232 == ur || 233 == ur || (lx6 && 234 <= ur && 236 >= ur);

    static XtensaInstruction Make(XtensaOp op, int length, int r, int s, int t, int imm, int imm2, int highestAr) =>
        new(op, length, r, s, t, imm, imm2) { HighestAr = highestAr };

    static XtensaInstruction Illegal(int length) => new(XtensaOp.Illegal, length, 0, 0, 0, 0);

    static XtensaInstruction Vector(int length) => new(XtensaOp.Vector, length, 0, 0, 0, 0);

    static XtensaInstruction Pie(PieEncoding encoding, uint word, int length)
    {
        int highest = -1;
        foreach (var operand in encoding.Operands)
            if (PieOperandKind.A == operand.Kind) highest = Max(highest, operand.Value(word));
        return Make(XtensaOp.Pie, length, (int)encoding.Op, 0, 0, (int)word, 0, highest);
    }

    static int Max(int a, int b) => a > b ? a : b;

    static int Max(int a, int b, int c) => Max(Max(a, b), c);

    static int SignExtend(int value, int bits) => (value << (32 - bits)) >> (32 - bits);

    /// <summary>Decodes the instruction in the low bytes of <paramref name="word"/> (the instruction's first byte in bits
    /// 0 to 7, and so on). <paramref name="lx6"/> decodes for the classic ESP32's LX6 cores, which have more user
    /// registers, and <paramref name="pie"/> for the ESP32-S3's cores, which have the vector extension.</summary>
    public static XtensaInstruction Decode(uint word, bool lx6 = false, bool pie = false)
    {
        if (pie)
        {
            int length = LengthOf((byte)word);
            if (2 != length && XtensaPie.Find(word, length) is { } encoding)
                return Pie(encoding, word, length);
        }
        int op0 = (int)(word & 0xF);
        int t = (int)((word >> 4) & 0xF);
        int s = (int)((word >> 8) & 0xF);
        int r = (int)((word >> 12) & 0xF);
        int op1 = (int)((word >> 16) & 0xF);
        int op2 = (int)((word >> 20) & 0xF);
        int imm8 = (int)((word >> 16) & 0xFF);
        return op0 switch
        {
            0 => DecodeQrst(op1, op2, r, s, t, lx6),
            1 => Make(XtensaOp.L32R, 3, 0, 0, t, (int)(0xFFFC0000 | ((word >> 6) & 0x3FFFC)), 0, t),
            2 => DecodeLsai(r, s, t, imm8),
            3 => DecodeLsci(r, s, t, imm8),
            4 => DecodeMac16(op1, op2, r, s, t),
            5 => Make(XtensaOp.CALL0 + (t & 3), 3, 0, 0, 0, SignExtend((int)(word >> 6), 18) * 4 + 4,
                0, 0 == (t & 3) ? 0 : (t & 3) * 4),
            6 => DecodeSi(word, r, s, t, imm8),
            7 => DecodeB(r, s, t, imm8),
            8 => Make(XtensaOp.L32I_N, 2, 0, s, t, r * 4, 0, Max(s, t)),
            9 => Make(XtensaOp.S32I_N, 2, 0, s, t, r * 4, 0, Max(s, t)),
            0xA => Make(XtensaOp.ADD_N, 2, r, s, t, 0, 0, Max(r, s, t)),
            0xB => Make(XtensaOp.ADDI_N, 2, r, s, 0, 0 == t ? -1 : t, 0, Max(r, s)),
            0xC => DecodeSt2(r, s, t),
            0xD => DecodeSt3(r, s, t),
            _ => Vector(4),
        };
    }

    static XtensaInstruction Rrr(XtensaOp op, int r, int s, int t) => Make(op, 3, r, s, t, 0, 0, Max(r, s, t));

    static XtensaInstruction DecodeQrst(int op1, int op2, int r, int s, int t, bool lx6)
    {
        switch (op1)
        {
            case 0:
                return DecodeRst0(op2, r, s, t);
            case 1:
                return DecodeRst1(op2, r, s, t);
            case 2:
                return op2 switch
                {
                    0 => Make(XtensaOp.ANDB, 3, r, s, t, 0, 0, -1),
                    1 => Make(XtensaOp.ANDBC, 3, r, s, t, 0, 0, -1),
                    2 => Make(XtensaOp.ORB, 3, r, s, t, 0, 0, -1),
                    3 => Make(XtensaOp.ORBC, 3, r, s, t, 0, 0, -1),
                    4 => Make(XtensaOp.XORB, 3, r, s, t, 0, 0, -1),
                    6 => Rrr(XtensaOp.SALTU, r, s, t),
                    7 => Rrr(XtensaOp.SALT, r, s, t),
                    8 => Rrr(XtensaOp.MULL, r, s, t),
                    0xA => Rrr(XtensaOp.MULUH, r, s, t),
                    0xB => Rrr(XtensaOp.MULSH, r, s, t),
                    0xC => Rrr(XtensaOp.QUOU, r, s, t),
                    0xD => Rrr(XtensaOp.QUOS, r, s, t),
                    0xE => Rrr(XtensaOp.REMU, r, s, t),
                    0xF => Rrr(XtensaOp.REMS, r, s, t),
                    _ => Illegal(3),
                };
            case 3:
                return DecodeRst3(op2, r, s, t, lx6);
            case 4:
            case 5:
                return Make(XtensaOp.EXTUI, 3, r, ((op1 & 1) << 4) | s, t, op2 + 1, 0, Max(r, t));
            case 6:
            case 7:
                return Vector(3);
            case 8:
                return op2 switch
                {
                    0 => Make(XtensaOp.LSX, 3, r, s, t, 0, 0, Max(s, t)),
                    1 => Make(XtensaOp.LSXP, 3, r, s, t, 0, 0, Max(s, t)),
                    4 => Make(XtensaOp.SSX, 3, r, s, t, 0, 0, Max(s, t)),
                    5 => Make(XtensaOp.SSXP, 3, r, s, t, 0, 0, Max(s, t)),
                    _ => Illegal(3),
                };
            case 9:
                return op2 switch
                {
                    0 => Make(XtensaOp.L32E, 3, 0, s, t, r * 4 - 64, 0, Max(s, t)),
                    4 => Make(XtensaOp.S32E, 3, 0, s, t, r * 4 - 64, 0, Max(s, t)),
                    5 => Make(XtensaOp.S32NB, 3, 0, s, t, r * 4, 0, Max(s, t)),
                    _ => Illegal(3),
                };
            case 0xA:
                return DecodeFp0(op2, r, s, t);
            case 0xB:
                return DecodeFp1(op2, r, s, t);
            default:
                return Illegal(3);
        }
    }

    static XtensaInstruction DecodeRst0(int op2, int r, int s, int t)
    {
        switch (op2)
        {
            case 0:
                return DecodeSt0(r, s, t);
            case 1: return Rrr(XtensaOp.AND, r, s, t);
            case 2: return Rrr(XtensaOp.OR, r, s, t);
            case 3: return Rrr(XtensaOp.XOR, r, s, t);
            case 4:
                return DecodeSt1(r, s, t);
            case 5:
                return r switch
                {
                    3 => Make(XtensaOp.RITLB0, 3, 0, s, t, 0, 0, Max(s, t)),
                    4 => 0 == t ? Make(XtensaOp.IITLB, 3, 0, s, 0, 0, 0, s) : Illegal(3),
                    0xC => 0 == t ? Make(XtensaOp.IDTLB, 3, 0, s, 0, 0, 0, s) : Illegal(3),
                    5 => Make(XtensaOp.PITLB, 3, 0, s, t, 0, 0, Max(s, t)),
                    6 => Make(XtensaOp.WITLB, 3, 0, s, t, 0, 0, Max(s, t)),
                    7 => Make(XtensaOp.RITLB1, 3, 0, s, t, 0, 0, Max(s, t)),
                    0xB => Make(XtensaOp.RDTLB0, 3, 0, s, t, 0, 0, Max(s, t)),
                    0xD => Make(XtensaOp.PDTLB, 3, 0, s, t, 0, 0, Max(s, t)),
                    0xE => Make(XtensaOp.WDTLB, 3, 0, s, t, 0, 0, Max(s, t)),
                    0xF => Make(XtensaOp.RDTLB1, 3, 0, s, t, 0, 0, Max(s, t)),
                    _ => Illegal(3),
                };
            case 6:
                return s switch
                {
                    0 => Make(XtensaOp.NEG, 3, r, 0, t, 0, 0, Max(r, t)),
                    1 => Make(XtensaOp.ABS, 3, r, 0, t, 0, 0, Max(r, t)),
                    _ => Illegal(3),
                };
            case 8: return Rrr(XtensaOp.ADD, r, s, t);
            case 9: return Rrr(XtensaOp.ADDX2, r, s, t);
            case 0xA: return Rrr(XtensaOp.ADDX4, r, s, t);
            case 0xB: return Rrr(XtensaOp.ADDX8, r, s, t);
            case 0xC: return Rrr(XtensaOp.SUB, r, s, t);
            case 0xD: return Rrr(XtensaOp.SUBX2, r, s, t);
            case 0xE: return Rrr(XtensaOp.SUBX4, r, s, t);
            case 0xF: return Rrr(XtensaOp.SUBX8, r, s, t);
            default: return Illegal(3);
        }
    }

    static XtensaInstruction DecodeSt0(int r, int s, int t)
    {
        switch (r)
        {
            case 0:
            {
                int m = t >> 2;
                int n = t & 3;
                if (0 == m && 0 == n && 0 == s) return Make(XtensaOp.ILL, 3, 0, 0, 0, 0, 0, -1);
                if (2 == m)
                {
                    if (0 == n) return Make(XtensaOp.RET, 3, 0, 0, 0, 0, 0, 0);
                    if (1 == n) return Make(XtensaOp.RETW, 3, 0, 0, 0, 0, 0, 0);
                    if (2 == n) return Make(XtensaOp.JX, 3, 0, s, 0, 0, 0, s);
                }
                if (3 == m) return Make(XtensaOp.CALLX0 + n, 3, 0, s, 0, 0, 0, Max(s, n * 4));
                return Illegal(3);
            }
            case 1:
                return Make(XtensaOp.MOVSP, 3, 0, s, t, 0, 0, Max(s, t));
            case 2:
                if (0 != s) return Illegal(3);
                return t switch
                {
                    0 => Make(XtensaOp.ISYNC, 3, 0, 0, 0, 0, 0, -1),
                    1 => Make(XtensaOp.RSYNC, 3, 0, 0, 0, 0, 0, -1),
                    2 => Make(XtensaOp.ESYNC, 3, 0, 0, 0, 0, 0, -1),
                    3 => Make(XtensaOp.DSYNC, 3, 0, 0, 0, 0, 0, -1),
                    8 => Make(XtensaOp.EXCW, 3, 0, 0, 0, 0, 0, -1),
                    0xC => Make(XtensaOp.MEMW, 3, 0, 0, 0, 0, 0, -1),
                    0xD => Make(XtensaOp.EXTW, 3, 0, 0, 0, 0, 0, -1),
                    0xF => Make(XtensaOp.NOP, 3, 0, 0, 0, 0, 0, -1),
                    _ => Illegal(3),
                };
            case 3:
                if (0 == t)
                {
                    return s switch
                    {
                        0 => Make(XtensaOp.RFE, 3, 0, 0, 0, 0, 0, -1),
                        2 => Make(XtensaOp.RFDE, 3, 0, 0, 0, 0, 0, -1),
                        4 => Make(XtensaOp.RFWO, 3, 0, 0, 0, 0, 0, -1),
                        5 => Make(XtensaOp.RFWU, 3, 0, 0, 0, 0, 0, -1),
                        _ => Illegal(3),
                    };
                }
                return 1 == t ? Make(XtensaOp.RFI, 3, 0, s, 0, s, 0, -1) : Illegal(3);
            case 4:
                return Make(XtensaOp.BREAK, 3, 0, s, t, 0, 0, -1);
            case 5:
                if (0 != t) return Illegal(3);
                if (0 == s) return Make(XtensaOp.SYSCALL, 3, 0, 0, 0, 0, 0, -1);
                return 1 == s ? Make(XtensaOp.SIMCALL, 3, 0, 0, 0, 0, 0, -1) : Illegal(3);
            case 6:
                return Make(XtensaOp.RSIL, 3, 0, s, t, s, 0, t);
            case 7:
                return t switch
                {
                    0 => Make(XtensaOp.WAITI, 3, 0, s, 0, s, 0, -1),
                    0xE => Make(XtensaOp.LDDR32_P, 3, 0, s, 0, 0, 0, s),
                    0xF => Make(XtensaOp.SDDR32_P, 3, 0, s, 0, 0, 0, s),
                    _ => Illegal(3),
                };
            case 8: return Make(XtensaOp.ANY4, 3, 0, s, t, 0, 0, -1);
            case 9: return Make(XtensaOp.ALL4, 3, 0, s, t, 0, 0, -1);
            case 0xA: return Make(XtensaOp.ANY8, 3, 0, s, t, 0, 0, -1);
            case 0xB: return Make(XtensaOp.ALL8, 3, 0, s, t, 0, 0, -1);
            default: return Illegal(3);
        }
    }

    static XtensaInstruction DecodeSt1(int r, int s, int t)
    {
        switch (r)
        {
            case 0: return 0 == t ? Make(XtensaOp.SSR, 3, 0, s, 0, 0, 0, s) : Illegal(3);
            case 1: return 0 == t ? Make(XtensaOp.SSL, 3, 0, s, 0, 0, 0, s) : Illegal(3);
            case 2: return 0 == t ? Make(XtensaOp.SSA8L, 3, 0, s, 0, 0, 0, s) : Illegal(3);
            case 3: return 0 == t ? Make(XtensaOp.SSA8B, 3, 0, s, 0, 0, 0, s) : Illegal(3);
            case 4: return 0 == (t & 0xE) ? Make(XtensaOp.SSAI, 3, 0, 0, 0, s | ((t & 1) << 4), 0, -1) : Illegal(3);
            case 6: return Make(XtensaOp.RER, 3, 0, s, t, 0, 0, Max(s, t));
            case 7: return Make(XtensaOp.WER, 3, 0, s, t, 0, 0, Max(s, t));
            case 8: return 0 == s ? Make(XtensaOp.ROTW, 3, 0, 0, 0, SignExtend(t, 4), 0, -1) : Illegal(3);
            case 0xE: return Make(XtensaOp.NSA, 3, 0, s, t, 0, 0, Max(s, t));
            case 0xF: return Make(XtensaOp.NSAU, 3, 0, s, t, 0, 0, Max(s, t));
            default: return Illegal(3);
        }
    }

    static XtensaInstruction DecodeRst1(int op2, int r, int s, int t)
    {
        switch (op2)
        {
            case 0:
            case 1:
                return Make(XtensaOp.SLLI, 3, r, s, 0, 32 - (((op2 & 1) << 4) | t), 0, Max(r, s));
            case 2:
            case 3:
                return Make(XtensaOp.SRAI, 3, r, 0, t, ((op2 & 1) << 4) | s, 0, Max(r, t));
            case 4:
                return Make(XtensaOp.SRLI, 3, r, 0, t, s, 0, Max(r, t));
            case 6:
            {
                int sr = (r << 4) | s;
                return IsExchangeableSpecialRegister(sr) ? Make(XtensaOp.XSR, 3, 0, 0, t, sr, 0, t) : Illegal(3);
            }
            case 8: return Rrr(XtensaOp.SRC, r, s, t);
            case 9: return 0 == s ? Make(XtensaOp.SRL, 3, r, 0, t, 0, 0, Max(r, t)) : Illegal(3);
            case 0xA: return 0 == t ? Make(XtensaOp.SLL, 3, r, s, 0, 0, 0, Max(r, s)) : Illegal(3);
            case 0xB: return 0 == s ? Make(XtensaOp.SRA, 3, r, 0, t, 0, 0, Max(r, t)) : Illegal(3);
            case 0xC: return Rrr(XtensaOp.MUL16U, r, s, t);
            case 0xD: return Rrr(XtensaOp.MUL16S, r, s, t);
            case 0xF:
                if (0xE != r) return Illegal(3);
                if (0 == t) return Make(XtensaOp.RFDO, 3, 0, s, 0, s, 0, -1);
                return 1 == t ? Make(XtensaOp.RFDD, 3, 0, s, 0, 0, 0, -1) : Illegal(3);
            default: return Illegal(3);
        }
    }

    static XtensaInstruction DecodeRst3(int op2, int r, int s, int t, bool lx6)
    {
        switch (op2)
        {
            case 0:
            {
                int sr = (r << 4) | s;
                return IsReadableSpecialRegister(sr) ? Make(XtensaOp.RSR, 3, 0, 0, t, sr, 0, t) : Illegal(3);
            }
            case 1:
            {
                int sr = (r << 4) | s;
                return IsWritableSpecialRegister(sr) ? Make(XtensaOp.WSR, 3, 0, 0, t, sr, 0, t) : Illegal(3);
            }
            case 2: return Make(XtensaOp.SEXT, 3, r, s, 0, t + 7, 0, Max(r, s));
            case 3: return Make(XtensaOp.CLAMPS, 3, r, s, 0, t + 7, 0, Max(r, s));
            case 4: return Rrr(XtensaOp.MIN, r, s, t);
            case 5: return Rrr(XtensaOp.MAX, r, s, t);
            case 6: return Rrr(XtensaOp.MINU, r, s, t);
            case 7: return Rrr(XtensaOp.MAXU, r, s, t);
            case 8: return Rrr(XtensaOp.MOVEQZ, r, s, t);
            case 9: return Rrr(XtensaOp.MOVNEZ, r, s, t);
            case 0xA: return Rrr(XtensaOp.MOVLTZ, r, s, t);
            case 0xB: return Rrr(XtensaOp.MOVGEZ, r, s, t);
            case 0xC: return Make(XtensaOp.MOVF, 3, r, s, t, 0, 0, Max(r, s));
            case 0xD: return Make(XtensaOp.MOVT, 3, r, s, t, 0, 0, Max(r, s));
            case 0xE:
            {
                int ur = (s << 4) | t;
                return IsUserRegister(ur, lx6) ? Make(XtensaOp.RUR, 3, r, 0, 0, ur, 0, r) : Illegal(3);
            }
            default:
            {
                int ur = (r << 4) | s;
                return IsUserRegister(ur, lx6) ? Make(XtensaOp.WUR, 3, 0, 0, t, ur, 0, t) : Illegal(3);
            }
        }
    }

    static XtensaInstruction DecodeFp0(int op2, int r, int s, int t)
    {
        switch (op2)
        {
            case 0: return Make(XtensaOp.ADD_S, 3, r, s, t, 0, 0, -1);
            case 1: return Make(XtensaOp.SUB_S, 3, r, s, t, 0, 0, -1);
            case 2: return Make(XtensaOp.MUL_S, 3, r, s, t, 0, 0, -1);
            case 4: return Make(XtensaOp.MADD_S, 3, r, s, t, 0, 0, -1);
            case 5: return Make(XtensaOp.MSUB_S, 3, r, s, t, 0, 0, -1);
            case 6: return Make(XtensaOp.MADDN_S, 3, r, s, t, 0, 0, -1);
            case 7: return Make(XtensaOp.DIVN_S, 3, r, s, t, 0, 0, -1);
            case 8: return Make(XtensaOp.ROUND_S, 3, r, s, 0, t, 0, r);
            case 9: return Make(XtensaOp.TRUNC_S, 3, r, s, 0, t, 0, r);
            case 0xA: return Make(XtensaOp.FLOOR_S, 3, r, s, 0, t, 0, r);
            case 0xB: return Make(XtensaOp.CEIL_S, 3, r, s, 0, t, 0, r);
            case 0xC: return Make(XtensaOp.FLOAT_S, 3, r, s, 0, t, 0, s);
            case 0xD: return Make(XtensaOp.UFLOAT_S, 3, r, s, 0, t, 0, s);
            case 0xE: return Make(XtensaOp.UTRUNC_S, 3, r, s, 0, t, 0, r);
            case 0xF:
                return t switch
                {
                    0 => Make(XtensaOp.MOV_S, 3, r, s, 0, 0, 0, -1),
                    1 => Make(XtensaOp.ABS_S, 3, r, s, 0, 0, 0, -1),
                    3 => Make(XtensaOp.CONST_S, 3, r, 0, 0, s, 0, -1),
                    4 => Make(XtensaOp.RFR, 3, r, s, 0, 0, 0, r),
                    5 => Make(XtensaOp.WFR, 3, r, s, 0, 0, 0, s),
                    6 => Make(XtensaOp.NEG_S, 3, r, s, 0, 0, 0, -1),
                    7 => Make(XtensaOp.DIV0_S, 3, r, s, 0, 0, 0, -1),
                    8 => Make(XtensaOp.RECIP0_S, 3, r, s, 0, 0, 0, -1),
                    9 => Make(XtensaOp.SQRT0_S, 3, r, s, 0, 0, 0, -1),
                    0xA => Make(XtensaOp.RSQRT0_S, 3, r, s, 0, 0, 0, -1),
                    0xB => Make(XtensaOp.NEXP01_S, 3, r, s, 0, 0, 0, -1),
                    0xC => Make(XtensaOp.MKSADJ_S, 3, r, s, 0, 0, 0, -1),
                    0xD => Make(XtensaOp.MKDADJ_S, 3, r, s, 0, 0, 0, -1),
                    0xE => Make(XtensaOp.ADDEXP_S, 3, r, s, 0, 0, 0, -1),
                    0xF => Make(XtensaOp.ADDEXPM_S, 3, r, s, 0, 0, 0, -1),
                    _ => Illegal(3),
                };
            default:
                return Illegal(3);
        }
    }

    static XtensaInstruction DecodeFp1(int op2, int r, int s, int t) => op2 switch
    {
        1 => Make(XtensaOp.UN_S, 3, r, s, t, 0, 0, -1),
        2 => Make(XtensaOp.OEQ_S, 3, r, s, t, 0, 0, -1),
        3 => Make(XtensaOp.UEQ_S, 3, r, s, t, 0, 0, -1),
        4 => Make(XtensaOp.OLT_S, 3, r, s, t, 0, 0, -1),
        5 => Make(XtensaOp.ULT_S, 3, r, s, t, 0, 0, -1),
        6 => Make(XtensaOp.OLE_S, 3, r, s, t, 0, 0, -1),
        7 => Make(XtensaOp.ULE_S, 3, r, s, t, 0, 0, -1),
        8 => Make(XtensaOp.MOVEQZ_S, 3, r, s, t, 0, 0, t),
        9 => Make(XtensaOp.MOVNEZ_S, 3, r, s, t, 0, 0, t),
        0xA => Make(XtensaOp.MOVLTZ_S, 3, r, s, t, 0, 0, t),
        0xB => Make(XtensaOp.MOVGEZ_S, 3, r, s, t, 0, 0, t),
        0xC => Make(XtensaOp.MOVF_S, 3, r, s, t, 0, 0, -1),
        0xD => Make(XtensaOp.MOVT_S, 3, r, s, t, 0, 0, -1),
        _ => Illegal(3),
    };

    static XtensaInstruction DecodeLsai(int r, int s, int t, int imm8)
    {
        int hi = Max(s, t);
        return r switch
        {
            0 => Make(XtensaOp.L8UI, 3, 0, s, t, imm8, 0, hi),
            1 => Make(XtensaOp.L16UI, 3, 0, s, t, imm8 * 2, 0, hi),
            2 => Make(XtensaOp.L32I, 3, 0, s, t, imm8 * 4, 0, hi),
            4 => Make(XtensaOp.S8I, 3, 0, s, t, imm8, 0, hi),
            5 => Make(XtensaOp.S16I, 3, 0, s, t, imm8 * 2, 0, hi),
            6 => Make(XtensaOp.S32I, 3, 0, s, t, imm8 * 4, 0, hi),
            9 => Make(XtensaOp.L16SI, 3, 0, s, t, imm8 * 2, 0, hi),
            0xA => Make(XtensaOp.MOVI, 3, 0, 0, t, SignExtend((s << 8) | imm8, 12), 0, t),
            0xB => Make(XtensaOp.L32AI, 3, 0, s, t, imm8 * 4, 0, hi),
            0xC => Make(XtensaOp.ADDI, 3, 0, s, t, SignExtend(imm8, 8), 0, hi),
            0xD => Make(XtensaOp.ADDMI, 3, 0, s, t, SignExtend(imm8, 8) * 256, 0, hi),
            0xE => Make(XtensaOp.S32C1I, 3, 0, s, t, imm8 * 4, 0, hi),
            0xF => Make(XtensaOp.S32RI, 3, 0, s, t, imm8 * 4, 0, hi),
            _ => Illegal(3),
        };
    }

    static XtensaInstruction DecodeLsci(int r, int s, int t, int imm8) => r switch
    {
        0 => Make(XtensaOp.LSI, 3, 0, s, t, imm8 * 4, 0, s),
        4 => Make(XtensaOp.SSI, 3, 0, s, t, imm8 * 4, 0, s),
        8 => Make(XtensaOp.LSIP, 3, 0, s, t, imm8 * 4, 0, s),
        0xC => Make(XtensaOp.SSIP, 3, 0, s, t, imm8 * 4, 0, s),
        _ => Illegal(3),
    };

    static XtensaInstruction DecodeMac16(int op1, int op2, int r, int s, int t)
    {
        // Imm: kind * 4 + halves. Imm2: the X operand register number * 16 + the Y operand register number.
        int kind = op1 >> 2;
        int halves = op1 & 3;
        switch (op2)
        {
            case 0:
            case 1:
                if (2 == kind && 0 == (r & 8) && 0 == (t & 0xB))
                {
                    var op = 0 == op2 ? XtensaOp.MULA_DD_LDINC : XtensaOp.MULA_DD_LDDEC;
                    return Make(op, 3, r & 3, s, t, kind * 4 + halves, ((r >> 2) & 1) * 16 + 2 + ((t >> 2) & 1), s);
                }
                break;
            case 2:
                if (0 != kind && 0 == (r & 0xB) && 0 == s && 0 == (t & 0xB))
                    return Make(XtensaOp.MUL_DD, 3, r, s, t, kind * 4 + halves, ((r >> 2) & 1) * 16 + 2 + ((t >> 2) & 1), -1);
                break;
            case 3:
                if (0 != kind && 0 == r && 0 == (t & 0xB))
                    return Make(XtensaOp.MUL_AD, 3, 0, s, t, kind * 4 + halves, s * 16 + 2 + ((t >> 2) & 1), s);
                break;
            case 4:
            case 5:
                if (2 == kind && 0 == (r & 8))
                {
                    var op = 4 == op2 ? XtensaOp.MULA_DA_LDINC : XtensaOp.MULA_DA_LDDEC;
                    return Make(op, 3, r & 3, s, t, kind * 4 + halves, ((r >> 2) & 1) * 16 + t, Max(s, t));
                }
                break;
            case 6:
                if (0 != kind && 0 == (r & 0xB) && 0 == s)
                    return Make(XtensaOp.MUL_DA, 3, r, s, t, kind * 4 + halves, ((r >> 2) & 1) * 16 + t, t);
                break;
            case 7:
                if (0 == r)
                    return Make(XtensaOp.MUL_AA, 3, 0, s, t, kind * 4 + halves, s * 16 + t, Max(s, t));
                break;
            case 8:
            case 9:
                if (0 == op1 && 0 == (r & 0xC) && 0 == t)
                    return Make(8 == op2 ? XtensaOp.LDINC : XtensaOp.LDDEC, 3, r & 3, s, 0, 0, 0, s);
                break;
        }
        return Illegal(3);
    }

    static XtensaInstruction DecodeSi(uint word, int r, int s, int t, int imm8)
    {
        int n = t & 3;
        int m = t >> 2;
        int imm12 = (int)((word >> 12) & 0xFFF);
        switch (n)
        {
            case 0:
                return Make(XtensaOp.J, 3, 0, 0, 0, SignExtend((int)(word >> 6), 18) + 4, 0, -1);
            case 1:
                return Make(XtensaOp.BEQZ + m, 3, 0, s, 0, SignExtend(imm12, 12) + 4, 0, s);
            case 2:
                return Make(XtensaOp.BEQI + m, 3, 0, s, 0, SignExtend(imm8, 8) + 4, B4Const[r], s);
            default:
                switch (m)
                {
                    case 0:
                        return Make(XtensaOp.ENTRY, 3, 0, s, 0, imm12 * 8, 0, s);
                    case 1:
                        return r switch
                        {
                            0 => Make(XtensaOp.BF, 3, 0, s, 0, SignExtend(imm8, 8) + 4, 0, -1),
                            1 => Make(XtensaOp.BT, 3, 0, s, 0, SignExtend(imm8, 8) + 4, 0, -1),
                            8 => Make(XtensaOp.LOOP, 3, 0, s, 0, imm8 + 4, 0, s),
                            9 => Make(XtensaOp.LOOPNEZ, 3, 0, s, 0, imm8 + 4, 0, s),
                            0xA => Make(XtensaOp.LOOPGTZ, 3, 0, s, 0, imm8 + 4, 0, s),
                            _ => Illegal(3),
                        };
                    case 2:
                        return Make(XtensaOp.BLTUI, 3, 0, s, 0, SignExtend(imm8, 8) + 4, B4ConstU[r], s);
                    default:
                        return Make(XtensaOp.BGEUI, 3, 0, s, 0, SignExtend(imm8, 8) + 4, B4ConstU[r], s);
                }
        }
    }

    static XtensaInstruction DecodeB(int r, int s, int t, int imm8)
    {
        int offset = SignExtend(imm8, 8) + 4;
        int hi = Max(s, t);
        return r switch
        {
            0 => Make(XtensaOp.BNONE, 3, 0, s, t, offset, 0, hi),
            1 => Make(XtensaOp.BEQ, 3, 0, s, t, offset, 0, hi),
            2 => Make(XtensaOp.BLT, 3, 0, s, t, offset, 0, hi),
            3 => Make(XtensaOp.BLTU, 3, 0, s, t, offset, 0, hi),
            4 => Make(XtensaOp.BALL, 3, 0, s, t, offset, 0, hi),
            5 => Make(XtensaOp.BBC, 3, 0, s, t, offset, 0, hi),
            6 or 7 => Make(XtensaOp.BBCI, 3, 0, s, 0, offset, ((r & 1) << 4) | t, s),
            8 => Make(XtensaOp.BANY, 3, 0, s, t, offset, 0, hi),
            9 => Make(XtensaOp.BNE, 3, 0, s, t, offset, 0, hi),
            0xA => Make(XtensaOp.BGE, 3, 0, s, t, offset, 0, hi),
            0xB => Make(XtensaOp.BGEU, 3, 0, s, t, offset, 0, hi),
            0xC => Make(XtensaOp.BNALL, 3, 0, s, t, offset, 0, hi),
            0xD => Make(XtensaOp.BBS, 3, 0, s, t, offset, 0, hi),
            _ => Make(XtensaOp.BBSI, 3, 0, s, 0, offset, ((r & 1) << 4) | t, s),
        };
    }

    static XtensaInstruction DecodeSt2(int r, int s, int t)
    {
        if (0 == (t & 8))
        {
            int imm7 = ((t & 7) << 4) | r;
            if (96 <= imm7) imm7 -= 128;
            return Make(XtensaOp.MOVI_N, 2, 0, s, 0, imm7, 0, s);
        }
        int offset = (((t & 3) << 4) | r) + 4;
        return Make(0 == (t & 4) ? XtensaOp.BEQZ_N : XtensaOp.BNEZ_N, 2, 0, s, 0, offset, 0, s);
    }

    static XtensaInstruction DecodeSt3(int r, int s, int t)
    {
        if (0 == r) return Make(XtensaOp.MOV_N, 2, 0, s, t, 0, 0, Max(s, t));
        if (0xF != r) return Illegal(2);
        return t switch
        {
            0 => Make(XtensaOp.RET_N, 2, 0, 0, 0, 0, 0, 0),
            1 => Make(XtensaOp.RETW_N, 2, 0, 0, 0, 0, 0, 0),
            2 => Make(XtensaOp.BREAK_N, 2, 0, s, 0, 0, 0, -1),
            3 when 0 == s => Make(XtensaOp.NOP_N, 2, 0, 0, 0, 0, 0, -1),
            6 when 0 == s => Make(XtensaOp.ILL_N, 2, 0, 0, 0, 0, 0, -1),
            _ => Illegal(2),
        };
    }
}
