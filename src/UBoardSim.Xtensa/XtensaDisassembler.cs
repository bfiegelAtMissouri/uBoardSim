// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;

namespace UBoardSim.Xtensa;

/// <summary>
/// Writes decoded instructions as text in the format of the GNU disassembler (xtensa-esp32s3-elf-objdump): the mnemonic,
/// a tab, and the operands separated by ", ". Branch, jump, call, and literal targets are written as hexadecimal
/// addresses without a prefix.
/// </summary>
public static class XtensaDisassembler
{
    static readonly string[] Mac16Kinds = ["umul", "mul", "mula", "muls"];
    static readonly string[] Mac16Halves = ["ll", "hl", "lh", "hh"];

    /// <summary>The names of the special registers, by number (as RSR, WSR, and XSR write them).</summary>
    public static string SpecialRegisterName(int sr) => sr switch
    {
        0 => "lbeg", 1 => "lend", 2 => "lcount", 3 => "sar", 4 => "br", 5 => "litbase", 12 => "scompare1",
        16 => "acclo", 17 => "acchi", 32 => "m0", 33 => "m1", 34 => "m2", 35 => "m3",
        72 => "windowbase", 73 => "windowstart", 89 => "mmid", 95 => "eraccess", 96 => "ibreakenable", 97 => "memctl",
        99 => "atomctl", 104 => "ddr", 128 => "ibreaka0", 129 => "ibreaka1", 144 => "dbreaka0", 145 => "dbreaka1",
        160 => "dbreakc0", 161 => "dbreakc1", 176 => "configid0", 192 => "depc", 208 => "configid1",
        224 => "cpenable", 226 => "interrupt", 227 => "intclear", 228 => "intenable", 230 => "ps", 231 => "vecbase",
        232 => "exccause", 233 => "debugcause", 234 => "ccount", 235 => "prid", 236 => "icount", 237 => "icountlevel",
        238 => "excvaddr", 240 => "ccompare0", 241 => "ccompare1", 242 => "ccompare2",
        244 => "misc0", 245 => "misc1", 246 => "misc2", 247 => "misc3",
        _ when 177 <= sr && 183 >= sr => "epc" + (sr - 176),
        _ when 194 <= sr && 199 >= sr => "eps" + (sr - 192),
        _ when 209 <= sr && 215 >= sr => "excsave" + (sr - 208),
        _ => "sr" + sr,
    };

    /// <summary>The names of the user registers, by number (as RUR and WUR write them).</summary>
    public static string UserRegisterName(int ur) => ur switch
    {
        0 => "accx_0", 1 => "accx_1",
        2 => "qacc_h_0", 3 => "qacc_h_1", 4 => "qacc_h_2", 5 => "qacc_h_3", 6 => "qacc_h_4",
        7 => "qacc_l_0", 8 => "qacc_l_1", 9 => "qacc_l_2", 10 => "qacc_l_3", 11 => "qacc_l_4",
        12 => "gpio_out", 13 => "sar_byte", 14 => "fft_bit_width",
        15 => "ua_state_0", 16 => "ua_state_1", 17 => "ua_state_2", 18 => "ua_state_3",
        231 => "threadptr", 232 => "fcr", 233 => "fsr",
        _ => "ur" + ur,
    };

    /// <summary>An immediate value as the GNU disassembler writes it: decimal between -255 and 255, otherwise
    /// hexadecimal with a 0x prefix.</summary>
    public static string Immediate(int value) =>
        -256 < value && 256 > value
            ? value.ToString(CultureInfo.InvariantCulture)
            : "0x" + ((uint)value).ToString("x", CultureInfo.InvariantCulture);

    static string Address(uint value) => value.ToString("x", CultureInfo.InvariantCulture);

    static string A(int n) => "a" + n;
    static string F(int n) => "f" + n;
    static string B(int n) => "b" + n;
    static string M(int n) => "m" + n;

    /// <summary>The mnemonic of an operation, for example "add.n" for ADD_N.</summary>
    public static string Mnemonic(XtensaOp op) => op.ToString().ToLowerInvariant().Replace('_', '.');

    /// <summary>The instruction as text, with PC-relative targets computed from <paramref name="address"/>, or null for
    /// an illegal or vector-extension encoding.</summary>
    public static string? Disassemble(in XtensaInstruction i, uint address)
    {
        string mnemonic = Mnemonic(i.Op);
        uint pcPlus = address + (uint)i.Imm;
        string? operands;
        switch (i.Op)
        {
            case XtensaOp.Illegal:
            case XtensaOp.Vector:
                return null;
            case XtensaOp.Pie:
            {
                var encoding = XtensaPie.Encodings[i.R];
                uint word = (uint)i.Imm;
                var texts = encoding.Operands.Select(operand => operand.Kind switch
                {
                    PieOperandKind.Q => "q" + operand.Value(word),
                    PieOperandKind.A => A(operand.Value(word)),
                    PieOperandKind.F => F(operand.Value(word)),
                    _ => Immediate(operand.Value(word)),
                });
                return 0 == encoding.Operands.Length ? encoding.Mnemonic
                    : encoding.Mnemonic + "\t" + string.Join(", ", texts);
            }
            case XtensaOp.AND: case XtensaOp.OR: case XtensaOp.XOR: case XtensaOp.ADD: case XtensaOp.ADDX2:
            case XtensaOp.ADDX4: case XtensaOp.ADDX8: case XtensaOp.SUB: case XtensaOp.SUBX2: case XtensaOp.SUBX4:
            case XtensaOp.SUBX8: case XtensaOp.MULL: case XtensaOp.MULUH: case XtensaOp.MULSH: case XtensaOp.QUOU:
            case XtensaOp.QUOS: case XtensaOp.REMU: case XtensaOp.REMS: case XtensaOp.MUL16U: case XtensaOp.MUL16S:
            case XtensaOp.MIN: case XtensaOp.MAX: case XtensaOp.MINU: case XtensaOp.MAXU: case XtensaOp.SALT:
            case XtensaOp.SALTU: case XtensaOp.MOVEQZ: case XtensaOp.MOVNEZ: case XtensaOp.MOVLTZ:
            case XtensaOp.MOVGEZ: case XtensaOp.SRC: case XtensaOp.ADD_N:
                operands = $"{A(i.R)}, {A(i.S)}, {A(i.T)}";
                break;
            case XtensaOp.MOVF: case XtensaOp.MOVT:
                operands = $"{A(i.R)}, {A(i.S)}, {B(i.T)}";
                break;
            case XtensaOp.NEG: case XtensaOp.ABS: case XtensaOp.SRL: case XtensaOp.SRA:
                operands = $"{A(i.R)}, {A(i.T)}";
                break;
            case XtensaOp.SLL:
                operands = $"{A(i.R)}, {A(i.S)}";
                break;
            case XtensaOp.SLLI: case XtensaOp.SEXT: case XtensaOp.CLAMPS:
                operands = $"{A(i.R)}, {A(i.S)}, {i.Imm}";
                break;
            case XtensaOp.SRAI: case XtensaOp.SRLI:
                operands = $"{A(i.R)}, {A(i.T)}, {i.Imm}";
                break;
            case XtensaOp.EXTUI:
                operands = $"{A(i.R)}, {A(i.T)}, {i.S}, {i.Imm}";
                break;
            case XtensaOp.NSA: case XtensaOp.NSAU: case XtensaOp.RER: case XtensaOp.WER: case XtensaOp.MOVSP:
            case XtensaOp.MOV_N: case XtensaOp.RITLB0: case XtensaOp.RITLB1: case XtensaOp.PITLB: case XtensaOp.WITLB:
            case XtensaOp.RDTLB0: case XtensaOp.RDTLB1: case XtensaOp.PDTLB: case XtensaOp.WDTLB:
                operands = $"{A(i.T)}, {A(i.S)}";
                break;
            case XtensaOp.SSR: case XtensaOp.SSL: case XtensaOp.SSA8L: case XtensaOp.SSA8B: case XtensaOp.JX:
            case XtensaOp.CALLX0: case XtensaOp.CALLX4: case XtensaOp.CALLX8: case XtensaOp.CALLX12:
            case XtensaOp.IITLB: case XtensaOp.IDTLB: case XtensaOp.LDDR32_P: case XtensaOp.SDDR32_P:
                operands = A(i.S);
                break;
            case XtensaOp.SSAI: case XtensaOp.ROTW: case XtensaOp.RFI: case XtensaOp.WAITI: case XtensaOp.RFDO:
                operands = i.Imm.ToString(CultureInfo.InvariantCulture);
                break;
            case XtensaOp.BREAK_N:
                operands = i.S.ToString(CultureInfo.InvariantCulture);
                break;
            case XtensaOp.ANDB: case XtensaOp.ANDBC: case XtensaOp.ORB: case XtensaOp.ORBC: case XtensaOp.XORB:
                operands = $"{B(i.R)}, {B(i.S)}, {B(i.T)}";
                break;
            case XtensaOp.ANY4: case XtensaOp.ALL4: case XtensaOp.ANY8: case XtensaOp.ALL8:
            {
                int count = XtensaOp.ANY4 == i.Op || XtensaOp.ALL4 == i.Op ? 4 : 8;
                int first = i.S & ~(count - 1);
                operands = B(i.T) + ", " + string.Join(":", Enumerable.Range(first, count).Select(B));
                break;
            }
            case XtensaOp.RSR: case XtensaOp.WSR: case XtensaOp.XSR:
                mnemonic += "." + (XtensaOp.WSR == i.Op && 226 == i.Imm ? "intset" : SpecialRegisterName(i.Imm));
                operands = A(i.T);
                break;
            case XtensaOp.RUR:
                mnemonic += "." + UserRegisterName(i.Imm);
                operands = A(i.R);
                break;
            case XtensaOp.WUR:
                mnemonic += "." + UserRegisterName(i.Imm);
                operands = A(i.T);
                break;
            case XtensaOp.RSIL:
                operands = $"{A(i.T)}, {i.Imm}";
                break;
            case XtensaOp.BREAK:
                operands = $"{i.S}, {i.T}";
                break;
            case XtensaOp.SYSCALL: case XtensaOp.SIMCALL: case XtensaOp.ILL: case XtensaOp.ISYNC: case XtensaOp.RSYNC:
            case XtensaOp.ESYNC: case XtensaOp.DSYNC: case XtensaOp.EXCW: case XtensaOp.MEMW: case XtensaOp.EXTW:
            case XtensaOp.NOP: case XtensaOp.RFE: case XtensaOp.RFDE: case XtensaOp.RFWO: case XtensaOp.RFWU:
            case XtensaOp.RET: case XtensaOp.RETW: case XtensaOp.RET_N: case XtensaOp.RETW_N: case XtensaOp.NOP_N:
            case XtensaOp.ILL_N: case XtensaOp.RFDD:
                operands = null;
                break;
            case XtensaOp.CALL0: case XtensaOp.CALL4: case XtensaOp.CALL8: case XtensaOp.CALL12:
                operands = Address((address & ~3u) + (uint)i.Imm);
                break;
            case XtensaOp.J:
                operands = Address(pcPlus);
                break;
            case XtensaOp.L32R:
                operands = $"{A(i.T)}, {Address(((address + 3) & ~3u) + (uint)i.Imm)}";
                break;
            case XtensaOp.ENTRY:
                operands = $"{A(i.S)}, {Immediate(i.Imm)}";
                break;
            case XtensaOp.L8UI: case XtensaOp.L16UI: case XtensaOp.L16SI: case XtensaOp.L32I: case XtensaOp.S8I:
            case XtensaOp.S16I: case XtensaOp.S32I: case XtensaOp.L32AI: case XtensaOp.S32RI: case XtensaOp.S32C1I:
            case XtensaOp.ADDI: case XtensaOp.ADDMI: case XtensaOp.L32E: case XtensaOp.S32E: case XtensaOp.S32NB:
            case XtensaOp.L32I_N: case XtensaOp.S32I_N:
                operands = $"{A(i.T)}, {A(i.S)}, {Immediate(i.Imm)}";
                break;
            case XtensaOp.ADDI_N:
                operands = $"{A(i.R)}, {A(i.S)}, {Immediate(i.Imm)}";
                break;
            case XtensaOp.MOVI:
                operands = $"{A(i.T)}, {Immediate(i.Imm)}";
                break;
            case XtensaOp.MOVI_N:
                operands = $"{A(i.S)}, {Immediate(i.Imm)}";
                break;
            case XtensaOp.BEQZ: case XtensaOp.BNEZ: case XtensaOp.BLTZ: case XtensaOp.BGEZ: case XtensaOp.LOOP:
            case XtensaOp.LOOPNEZ: case XtensaOp.LOOPGTZ: case XtensaOp.BEQZ_N: case XtensaOp.BNEZ_N:
                operands = $"{A(i.S)}, {Address(pcPlus)}";
                break;
            case XtensaOp.BF: case XtensaOp.BT:
                operands = $"{B(i.S)}, {Address(pcPlus)}";
                break;
            case XtensaOp.BEQI: case XtensaOp.BNEI: case XtensaOp.BLTI: case XtensaOp.BGEI: case XtensaOp.BLTUI:
            case XtensaOp.BGEUI: case XtensaOp.BBCI: case XtensaOp.BBSI:
                operands = $"{A(i.S)}, {Immediate(i.Imm2)}, {Address(pcPlus)}";
                break;
            case XtensaOp.BNONE: case XtensaOp.BEQ: case XtensaOp.BLT: case XtensaOp.BLTU: case XtensaOp.BALL:
            case XtensaOp.BBC: case XtensaOp.BANY: case XtensaOp.BNE: case XtensaOp.BGE: case XtensaOp.BGEU:
            case XtensaOp.BNALL: case XtensaOp.BBS:
                operands = $"{A(i.S)}, {A(i.T)}, {Address(pcPlus)}";
                break;
            case XtensaOp.LSI: case XtensaOp.SSI: case XtensaOp.LSIP: case XtensaOp.SSIP:
                operands = $"{F(i.T)}, {A(i.S)}, {Immediate(i.Imm)}";
                break;
            case XtensaOp.LSX: case XtensaOp.SSX: case XtensaOp.LSXP: case XtensaOp.SSXP:
                operands = $"{F(i.R)}, {A(i.S)}, {A(i.T)}";
                break;
            case XtensaOp.ADD_S: case XtensaOp.SUB_S: case XtensaOp.MUL_S: case XtensaOp.MADD_S: case XtensaOp.MSUB_S:
            case XtensaOp.MADDN_S: case XtensaOp.DIVN_S:
                operands = $"{F(i.R)}, {F(i.S)}, {F(i.T)}";
                break;
            case XtensaOp.ROUND_S: case XtensaOp.TRUNC_S: case XtensaOp.FLOOR_S: case XtensaOp.CEIL_S:
            case XtensaOp.UTRUNC_S:
                operands = $"{A(i.R)}, {F(i.S)}, {i.Imm}";
                break;
            case XtensaOp.FLOAT_S: case XtensaOp.UFLOAT_S:
                operands = $"{F(i.R)}, {A(i.S)}, {i.Imm}";
                break;
            case XtensaOp.MOV_S: case XtensaOp.ABS_S: case XtensaOp.NEG_S: case XtensaOp.DIV0_S: case XtensaOp.RECIP0_S:
            case XtensaOp.SQRT0_S: case XtensaOp.RSQRT0_S: case XtensaOp.NEXP01_S: case XtensaOp.MKSADJ_S:
            case XtensaOp.MKDADJ_S: case XtensaOp.ADDEXP_S: case XtensaOp.ADDEXPM_S:
                operands = $"{F(i.R)}, {F(i.S)}";
                break;
            case XtensaOp.CONST_S:
                operands = $"{F(i.R)}, {i.Imm}";
                break;
            case XtensaOp.RFR:
                operands = $"{A(i.R)}, {F(i.S)}";
                break;
            case XtensaOp.WFR:
                operands = $"{F(i.R)}, {A(i.S)}";
                break;
            case XtensaOp.UN_S: case XtensaOp.OEQ_S: case XtensaOp.UEQ_S: case XtensaOp.OLT_S: case XtensaOp.ULT_S:
            case XtensaOp.OLE_S: case XtensaOp.ULE_S:
                operands = $"{B(i.R)}, {F(i.S)}, {F(i.T)}";
                break;
            case XtensaOp.MOVEQZ_S: case XtensaOp.MOVNEZ_S: case XtensaOp.MOVLTZ_S: case XtensaOp.MOVGEZ_S:
                operands = $"{F(i.R)}, {F(i.S)}, {A(i.T)}";
                break;
            case XtensaOp.MOVF_S: case XtensaOp.MOVT_S:
                operands = $"{F(i.R)}, {F(i.S)}, {B(i.T)}";
                break;
            case XtensaOp.MUL_AA:
                mnemonic = $"{Mac16Kinds[i.Imm >> 2]}.aa.{Mac16Halves[i.Imm & 3]}";
                operands = $"{A(i.S)}, {A(i.T)}";
                break;
            case XtensaOp.MUL_AD:
                mnemonic = $"{Mac16Kinds[i.Imm >> 2]}.ad.{Mac16Halves[i.Imm & 3]}";
                operands = $"{A(i.S)}, {M(i.Imm2 & 15)}";
                break;
            case XtensaOp.MUL_DA:
                mnemonic = $"{Mac16Kinds[i.Imm >> 2]}.da.{Mac16Halves[i.Imm & 3]}";
                operands = $"{M(i.Imm2 >> 4)}, {A(i.T)}";
                break;
            case XtensaOp.MUL_DD:
                mnemonic = $"{Mac16Kinds[i.Imm >> 2]}.dd.{Mac16Halves[i.Imm & 3]}";
                operands = $"{M(i.Imm2 >> 4)}, {M(i.Imm2 & 15)}";
                break;
            case XtensaOp.MULA_DA_LDINC: case XtensaOp.MULA_DA_LDDEC:
                mnemonic = $"mula.da.{Mac16Halves[i.Imm & 3]}.{(XtensaOp.MULA_DA_LDINC == i.Op ? "ldinc" : "lddec")}";
                operands = $"{M(i.R)}, {A(i.S)}, {M(i.Imm2 >> 4)}, {A(i.T)}";
                break;
            case XtensaOp.MULA_DD_LDINC: case XtensaOp.MULA_DD_LDDEC:
                mnemonic = $"mula.dd.{Mac16Halves[i.Imm & 3]}.{(XtensaOp.MULA_DD_LDINC == i.Op ? "ldinc" : "lddec")}";
                operands = $"{M(i.R)}, {A(i.S)}, {M(i.Imm2 >> 4)}, {M(i.Imm2 & 15)}";
                break;
            case XtensaOp.LDINC: case XtensaOp.LDDEC:
                operands = $"{M(i.R)}, {A(i.S)}";
                break;
            default:
                throw new InvalidOperationException("No disassembly for " + i.Op);
        }
        return null == operands ? mnemonic : mnemonic + "\t" + operands;
    }
}
