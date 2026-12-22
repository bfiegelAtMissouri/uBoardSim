// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Xtensa;

/// <summary>
/// The operations of the ESP32-S3's Xtensa LX7 core. The names follow the assembler mnemonics: an underscore stands for
/// each period (ADD_N is add.n, MULA_DD_LL_LDINC is mula.dd.ll.ldinc).
/// </summary>
public enum XtensaOp
{
    /// <summary>An encoding this core does not have.</summary>
    Illegal,
    /// <summary>An instruction of the ESP32-S3 vector extension (PIE) decoded for a core without it, which takes the
    /// IllegalInstruction exception. The vector extension also uses some encodings that this decoder then returns as
    /// Illegal.</summary>
    Vector,
    /// <summary>An instruction of the ESP32-S3 vector extension (PIE) on a core that has it: R holds the
    /// <see cref="PieOp"/> and Imm the instruction word.</summary>
    Pie,

    // Arithmetic and logic (RRR: ar, as, at).
    AND, OR, XOR, ADD, ADDX2, ADDX4, ADDX8, SUB, SUBX2, SUBX4, SUBX8,
    MULL, MULUH, MULSH, QUOU, QUOS, REMU, REMS, MUL16U, MUL16S,
    MIN, MAX, MINU, MAXU, SALT, SALTU, MOVEQZ, MOVNEZ, MOVLTZ, MOVGEZ, MOVF, MOVT, SRC,
    NEG, ABS, SRL, SLL, SRA, SLLI, SRAI, SRLI, EXTUI, SEXT, CLAMPS, NSA, NSAU,
    SSR, SSL, SSA8L, SSA8B, SSAI,

    // Boolean registers.
    ANDB, ANDBC, ORB, ORBC, XORB, ANY4, ALL4, ANY8, ALL8,

    // Special and user registers, windows, and processor control.
    RSR, WSR, XSR, RUR, WUR, RER, WER, MOVSP, ROTW, RSIL, WAITI, BREAK, SYSCALL, SIMCALL, ILL,
    ISYNC, RSYNC, ESYNC, DSYNC, EXCW, MEMW, EXTW, NOP,
    RFE, RFDE, RFWO, RFWU, RFI, RFDO, RFDD,
    RITLB0, RITLB1, PITLB, WITLB, IITLB, RDTLB0, RDTLB1, PDTLB, WDTLB, IDTLB, LDDR32_P, SDDR32_P,

    // Jumps and calls.
    RET, RETW, JX, CALLX0, CALLX4, CALLX8, CALLX12, CALL0, CALL4, CALL8, CALL12, J, ENTRY,

    // Loads and stores.
    L32R, L8UI, L16UI, L16SI, L32I, S8I, S16I, S32I, L32AI, S32RI, S32C1I, MOVI, ADDI, ADDMI, L32E, S32E, S32NB,

    // Branches.
    BEQZ, BNEZ, BLTZ, BGEZ, BEQI, BNEI, BLTI, BGEI, BLTUI, BGEUI, BF, BT, LOOP, LOOPNEZ, LOOPGTZ,
    BNONE, BEQ, BLT, BLTU, BALL, BBC, BBCI, BANY, BNE, BGE, BGEU, BNALL, BBS, BBSI,

    // Code density (16-bit) instructions.
    L32I_N, S32I_N, ADD_N, ADDI_N, MOVI_N, BEQZ_N, BNEZ_N, MOV_N, RET_N, RETW_N, BREAK_N, NOP_N, ILL_N,

    // Floating point (single precision).
    LSI, SSI, LSIP, SSIP, LSX, SSX, LSXP, SSXP,
    ADD_S, SUB_S, MUL_S, MADD_S, MSUB_S, MADDN_S, DIVN_S,
    ROUND_S, TRUNC_S, FLOOR_S, CEIL_S, UTRUNC_S, FLOAT_S, UFLOAT_S,
    MOV_S, ABS_S, NEG_S, CONST_S, RFR, WFR,
    DIV0_S, RECIP0_S, SQRT0_S, RSQRT0_S, NEXP01_S, MKSADJ_S, MKDADJ_S, ADDEXP_S, ADDEXPM_S,
    UN_S, OEQ_S, UEQ_S, OLT_S, ULT_S, OLE_S, ULE_S,
    MOVEQZ_S, MOVNEZ_S, MOVLTZ_S, MOVGEZ_S, MOVF_S, MOVT_S,

    // MAC16. Imm holds the multiply kind (0 UMUL, 1 MUL, 2 MULA, 3 MULS) times 4 plus the halves (0 LL, 1 HL, 2 LH,
    // 3 HH). R holds the destination MR register of a load, S and T the address and data registers, and the X and Y
    // operand numbers are in Imm2.
    MUL_AA, MUL_AD, MUL_DA, MUL_DD, MULA_DA_LDINC, MULA_DA_LDDEC, MULA_DD_LDINC, MULA_DD_LDDEC, LDINC, LDDEC,
}

/// <summary>
/// One decoded instruction. R, S, and T are the instruction's 4-bit register fields after the decoder has moved them to
/// the operands they name (for example T is the destination of L32I). Imm is the instruction's immediate value in the
/// units the operation uses: a byte offset for loads and stores, a signed offset from the address of the instruction for
/// branches, jumps, and calls (already including the +4 of the Xtensa encoding), and the special or user register number
/// for RSR, WSR, XSR, RUR, and WUR.
/// </summary>
public readonly record struct XtensaInstruction
{
    // 16 bytes, so that the cores' caches of decoded instructions stay small: the fields are narrower than what they are read as.
    private readonly ushort op, r;
    private readonly byte length, s, t;
    private readonly sbyte highestAr;

    public XtensaInstruction(XtensaOp op, int length, int r, int s, int t, int imm, int imm2 = 0)
    {
        this.op = checked((ushort)op);
        this.length = checked((byte)length);
        this.r = checked((ushort)r);
        this.s = checked((byte)s);
        this.t = checked((byte)t);
        Imm = imm;
        Imm2 = imm2;
        highestAr = -1;
    }

    public XtensaOp Op => (XtensaOp)op;

    public int Length => length;

    public int R => r;

    public int S => s;

    public int T => t;

    public int Imm { get; }

    public int Imm2 { get; }

    /// <summary>The highest address register number the instruction names, or -1 if none. Used by the window overflow
    /// check, which runs before an instruction that names a register of a frame still held by a caller.</summary>
    public int HighestAr
    {
        get => highestAr;
        init => highestAr = checked((sbyte)value);
    }
}
