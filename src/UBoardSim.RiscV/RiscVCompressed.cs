// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: The RISC-V Instruction Set Manual, Volume I, the C extension chapter (RVC instruction listings and
// expansions) and the Zcb and Zcmp chapters of the Zc extensions.

namespace UBoardSim.RiscV;

/// <summary>How the disassembler writes a 16-bit instruction's operands, taken from the 32-bit instruction it expands
/// to.</summary>
public enum RiscVCompressedOperands
{
    /// <summary>No operands (C.NOP, C.EBREAK).</summary>
    None,

    /// <summary>rd (C.ZEXT.B, C.NOT, and the other Zcb unary instructions).</summary>
    Destination,

    /// <summary>rd and rs2 (C.MV, C.ADD, C.SUB, C.MUL).</summary>
    DestinationSource,

    /// <summary>rd and the immediate (C.LI, C.ADDI, C.SLLI, C.ANDI, C.ADDI16SP, and C.LUI's upper immediate).</summary>
    DestinationImmediate,

    /// <summary>rd, sp, and the immediate (C.ADDI4SPN).</summary>
    DestinationStackImmediate,

    /// <summary>A load: rd, offset(rs1).</summary>
    Load,

    /// <summary>A store: rs2, offset(rs1).</summary>
    Store,

    /// <summary>The jump target (C.J, C.JAL).</summary>
    Jump,

    /// <summary>rs1 and the branch target (C.BEQZ, C.BNEZ).</summary>
    BranchZero,

    /// <summary>rs1 (C.JR, C.JALR).</summary>
    JumpRegister,

    /// <summary>The register list and stack adjustment of CM.PUSH, CM.POP, CM.POPRET, and CM.POPRETZ.</summary>
    PushPop,

    /// <summary>The two saved registers of CM.MVSA01 and CM.MVA01S.</summary>
    DoubleMove,
}

/// <summary>A decoded 16-bit instruction.</summary>
/// <param name="Expanded">The 32-bit instruction it expands to, or 0 when it has none (illegal, or Zcmp).</param>
/// <param name="Mnemonic">The mnemonic, or null for an illegal or reserved encoding.</param>
/// <param name="Operands">How its operands are written.</param>
/// <param name="Requires">The extensions it needs besides <see cref="RiscVExtensions.Compressed"/>.</param>
public readonly record struct RiscVCompressedInstruction(uint Expanded, string? Mnemonic,
    RiscVCompressedOperands Operands,
    RiscVExtensions Requires);

/// <summary>Decodes the 16-bit instructions (C, Zcb, and Zcmp) into the 32-bit instructions they stand for.</summary>
public static class RiscVCompressed
{
    static readonly RiscVCompressedInstruction[] Table = BuildTable();

    static RiscVCompressedInstruction[] BuildTable()
    {
        var table = new RiscVCompressedInstruction[0x10000];
        for (int parcel = 0; 0x10000 > parcel; ++parcel)
        {
            if (3 != (parcel & 3)) table[parcel] = DecodeUncached((ushort)parcel);
        }
        return table;
    }

    /// <summary>The decoded form of <paramref name="parcel"/>, whose low 2 bits are not 11.</summary>
    public static ref readonly RiscVCompressedInstruction Decode(ushort parcel) => ref Table[parcel];

    // Registers x8 to x15, as the 3-bit register fields name them.
    static int Prime(int field) => 8 + (field & 7);

    static RiscVCompressedInstruction Illegal => default;

    static RiscVCompressedInstruction Make(uint expanded, string mnemonic, RiscVCompressedOperands operands,
        RiscVExtensions requires = RiscVExtensions.None) => new(expanded, mnemonic, operands, requires);

    // 32-bit encoders.
    static uint IType(int opcode, int funct3, int rd, int rs1, int immediate) =>
        ((uint)(immediate & 0xFFF) << 20) | ((uint)rs1 << 15) | ((uint)funct3 << 12) | ((uint)rd << 7) | (uint)opcode;

    static uint RType(int opcode, int funct3, int funct7, int rd, int rs1, int rs2) =>
        ((uint)funct7 << 25) | ((uint)rs2 << 20) | ((uint)rs1 << 15) | ((uint)funct3 << 12) | ((uint)rd << 7) |
        (uint)opcode;

    static uint SType(int funct3, int rs1, int rs2, int immediate) =>
        ((uint)((immediate >> 5) & 0x7F) << 25) | ((uint)rs2 << 20) | ((uint)rs1 << 15) | ((uint)funct3 << 12) |
        ((uint)(immediate & 0x1F) << 7) | 0x23;

    static uint BType(int funct3, int rs1, int rs2, int offset) =>
        ((uint)((offset >> 12) & 1) << 31) | ((uint)((offset >> 5) & 0x3F) << 25) | ((uint)rs2 << 20) |
        ((uint)rs1 << 15) | ((uint)funct3 << 12) | ((uint)((offset >> 1) & 0xF) << 8) |
        ((uint)((offset >> 11) & 1) << 7) | 0x63;

    static uint JType(int rd, int offset) =>
        ((uint)((offset >> 20) & 1) << 31) | ((uint)((offset >> 1) & 0x3FF) << 21) |
        ((uint)((offset >> 11) & 1) << 20) | ((uint)((offset >> 12) & 0xFF) << 12) | ((uint)rd << 7) | 0x6F;

    const int OpImm = 0x13, Op = 0x33, LoadOpcode = 0x03, Jalr = 0x67, Lui = 0x37;

    static int Bit(int value, int bit) => (value >> bit) & 1;

    static int Bits(int value, int high, int low) => (value >> low) & ((1 << (high - low + 1)) - 1);

    static int SignExtend(int value, int bits) => (value << (32 - bits)) >> (32 - bits);

    static RiscVCompressedInstruction DecodeUncached(ushort parcel)
    {
        int p = parcel;
        int funct3 = Bits(p, 15, 13);
        int rdFull = Bits(p, 11, 7);
        int rs2Full = Bits(p, 6, 2);
        int rdPrime = Prime(Bits(p, 4, 2));
        int rs1Prime = Prime(Bits(p, 9, 7));
        int immediate6 = SignExtend((Bit(p, 12) << 5) | Bits(p, 6, 2), 6);
        switch (p & 3)
        {
            case 0:
                switch (funct3)
                {
                    case 0:
                    {
                        int offset = (Bits(p, 12, 11) << 4) | (Bits(p, 10, 7) << 6) | (Bit(p, 6) << 2) |
                            (Bit(p, 5) << 3);
                        if (0 == offset) return Illegal;
                        return Make(IType(OpImm, 0, rdPrime, 2, offset), "c.addi4spn",
                            RiscVCompressedOperands.DestinationStackImmediate);
                    }
                    case 2:
                    case 6:
                    {
                        int offset = (Bits(p, 12, 10) << 3) | (Bit(p, 6) << 2) | (Bit(p, 5) << 6);
                        return 2 == funct3
                            ? Make(IType(LoadOpcode, 2, rdPrime, rs1Prime, offset), "c.lw",
                                RiscVCompressedOperands.Load)
                            : Make(SType(2, rs1Prime, rdPrime, offset), "c.sw", RiscVCompressedOperands.Store);
                    }
                    case 4:
                    {
                        int byteOffset = (Bit(p, 5) << 1) | Bit(p, 6);
                        int halfOffset = Bit(p, 5) << 1;
                        switch (Bits(p, 12, 10))
                        {
                            case 0:
                                return Make(IType(LoadOpcode, 4, rdPrime, rs1Prime, byteOffset), "c.lbu",
                                    RiscVCompressedOperands.Load, RiscVExtensions.CompressedBasic);
                            case 1:
                                return 0 == Bit(p, 6)
                                    ? Make(IType(LoadOpcode, 5, rdPrime, rs1Prime, halfOffset), "c.lhu",
                                        RiscVCompressedOperands.Load, RiscVExtensions.CompressedBasic)
                                    : Make(IType(LoadOpcode, 1, rdPrime, rs1Prime, halfOffset), "c.lh",
                                        RiscVCompressedOperands.Load, RiscVExtensions.CompressedBasic);
                            case 2:
                                return Make(SType(0, rs1Prime, rdPrime, byteOffset), "c.sb",
                                    RiscVCompressedOperands.Store,
                                    RiscVExtensions.CompressedBasic);
                            case 3:
                                if (0 != Bit(p, 6)) return Illegal;
                                return Make(SType(1, rs1Prime, rdPrime, halfOffset), "c.sh",
                                    RiscVCompressedOperands.Store,
                                    RiscVExtensions.CompressedBasic);
                        }
                        return Illegal;
                    }
                }
                return Illegal;

            case 1:
                switch (funct3)
                {
                    case 0:
                        if (0 == rdFull)
                        {
                            return 0 == immediate6
                                ? Make(IType(OpImm, 0, 0, 0, 0), "c.nop", RiscVCompressedOperands.None)
                                : Make(IType(OpImm, 0, 0, 0, immediate6), "c.nop",
                                    RiscVCompressedOperands.DestinationImmediate);
                        }
                        return Make(IType(OpImm, 0, rdFull, rdFull, immediate6), "c.addi",
                            RiscVCompressedOperands.DestinationImmediate);
                    case 1:
                    case 5:
                    {
                        int offset = (Bit(p, 12) << 11) | (Bit(p, 11) << 4) | (Bits(p, 10, 9) << 8) |
                            (Bit(p, 8) << 10) | (Bit(p, 7) << 6) | (Bit(p, 6) << 7) | (Bits(p, 5, 3) << 1) |
                            (Bit(p, 2) << 5);
                        offset = SignExtend(offset, 12);
                        return 1 == funct3
                            ? Make(JType(1, offset), "c.jal", RiscVCompressedOperands.Jump)
                            : Make(JType(0, offset), "c.j", RiscVCompressedOperands.Jump);
                    }
                    case 2:
                        return Make(IType(OpImm, 0, rdFull, 0, immediate6), "c.li",
                            RiscVCompressedOperands.DestinationImmediate);
                    case 3:
                        if (2 == rdFull)
                        {
                            int offset = (Bit(p, 12) << 9) | (Bit(p, 6) << 4) | (Bit(p, 5) << 6) |
                                (Bits(p, 4, 3) << 7) | (Bit(p, 2) << 5);
                            offset = SignExtend(offset, 10);
                            if (0 == offset) return Illegal;
                            return Make(IType(OpImm, 0, 2, 2, offset), "c.addi16sp",
                                RiscVCompressedOperands.DestinationImmediate);
                        }
                        if (0 == immediate6) return Illegal;
                        return Make(((uint)immediate6 << 12) | ((uint)rdFull << 7) | Lui, "c.lui",
                            RiscVCompressedOperands.DestinationImmediate);
                    case 4:
                    {
                        int rd = rs1Prime;
                        switch (Bits(p, 11, 10))
                        {
                            case 0:
                                if (0 != Bit(p, 12)) return Illegal;
                                return Make(IType(OpImm, 5, rd, rd, Bits(p, 6, 2)), "c.srli",
                                    RiscVCompressedOperands.DestinationImmediate);
                            case 1:
                                if (0 != Bit(p, 12)) return Illegal;
                                return Make(IType(OpImm, 5, rd, rd, 0x400 | Bits(p, 6, 2)), "c.srai",
                                    RiscVCompressedOperands.DestinationImmediate);
                            case 2:
                                return Make(IType(OpImm, 7, rd, rd, immediate6), "c.andi",
                                    RiscVCompressedOperands.DestinationImmediate);
                        }
                        int rs2 = rdPrime;
                        if (0 == Bit(p, 12))
                        {
                            return Bits(p, 6, 5) switch
                            {
                                0 => Make(RType(Op, 0, 0x20, rd, rd, rs2), "c.sub",
                                    RiscVCompressedOperands.DestinationSource),
                                1 => Make(RType(Op, 4, 0, rd, rd, rs2), "c.xor",
                                    RiscVCompressedOperands.DestinationSource),
                                2 => Make(RType(Op, 6, 0, rd, rd, rs2), "c.or",
                                    RiscVCompressedOperands.DestinationSource),
                                _ => Make(RType(Op, 7, 0, rd, rd, rs2), "c.and",
                                    RiscVCompressedOperands.DestinationSource),
                            };
                        }
                        switch (Bits(p, 6, 5))
                        {
                            case 2:
                                return Make(RType(Op, 0, 1, rd, rd, rs2), "c.mul",
                                    RiscVCompressedOperands.DestinationSource,
                                    RiscVExtensions.CompressedBasic | RiscVExtensions.Multiply);
                            case 3:
                                return Bits(p, 4, 2) switch
                                {
                                    0 => Make(IType(OpImm, 7, rd, rd, 0xFF), "c.zext.b",
                                        RiscVCompressedOperands.Destination,
                                        RiscVExtensions.CompressedBasic),
                                    1 => Make(IType(OpImm, 1, rd, rd, 0x604), "c.sext.b",
                                        RiscVCompressedOperands.Destination,
                                        RiscVExtensions.CompressedBasic | RiscVExtensions.BasicBitManipulation),
                                    2 => Make(RType(Op, 4, 4, rd, rd, 0), "c.zext.h",
                                        RiscVCompressedOperands.Destination,
                                        RiscVExtensions.CompressedBasic | RiscVExtensions.BasicBitManipulation),
                                    3 => Make(IType(OpImm, 1, rd, rd, 0x605), "c.sext.h",
                                        RiscVCompressedOperands.Destination,
                                        RiscVExtensions.CompressedBasic | RiscVExtensions.BasicBitManipulation),
                                    5 => Make(IType(OpImm, 4, rd, rd, -1), "c.not", RiscVCompressedOperands.Destination,
                                        RiscVExtensions.CompressedBasic),
                                    _ => Illegal,
                                };
                        }
                        return Illegal;
                    }
                    case 6:
                    case 7:
                    {
                        int offset = (Bit(p, 12) << 8) | (Bits(p, 11, 10) << 3) | (Bits(p, 6, 5) << 6) |
                            (Bits(p, 4, 3) << 1) | (Bit(p, 2) << 5);
                        offset = SignExtend(offset, 9);
                        return 6 == funct3
                            ? Make(BType(0, rs1Prime, 0, offset), "c.beqz", RiscVCompressedOperands.BranchZero)
                            : Make(BType(1, rs1Prime, 0, offset), "c.bnez", RiscVCompressedOperands.BranchZero);
                    }
                }
                return Illegal;

            default:
                switch (funct3)
                {
                    case 0:
                        if (0 != Bit(p, 12)) return Illegal;
                        return Make(IType(OpImm, 1, rdFull, rdFull, rs2Full), "c.slli",
                            RiscVCompressedOperands.DestinationImmediate);
                    case 2:
                    {
                        if (0 == rdFull) return Illegal;
                        int offset = (Bit(p, 12) << 5) | (Bits(p, 6, 4) << 2) | (Bits(p, 3, 2) << 6);
                        return Make(IType(LoadOpcode, 2, rdFull, 2, offset), "c.lwsp", RiscVCompressedOperands.Load);
                    }
                    case 4:
                        if (0 == Bit(p, 12))
                        {
                            if (0 == rs2Full)
                            {
                                if (0 == rdFull) return Illegal;
                                return Make(IType(Jalr, 0, 0, rdFull, 0), "c.jr", RiscVCompressedOperands.JumpRegister);
                            }
                            return Make(RType(Op, 0, 0, rdFull, 0, rs2Full), "c.mv",
                                RiscVCompressedOperands.DestinationSource);
                        }
                        if (0 == rs2Full)
                        {
                            if (0 == rdFull) return Make(0x0010_0073, "c.ebreak", RiscVCompressedOperands.None);
                            return Make(IType(Jalr, 0, 1, rdFull, 0), "c.jalr", RiscVCompressedOperands.JumpRegister);
                        }
                        return Make(RType(Op, 0, 0, rdFull, rdFull, rs2Full), "c.add",
                            RiscVCompressedOperands.DestinationSource);
                    case 5:
                        return DecodePushPop(p);
                    case 6:
                    {
                        int offset = (Bits(p, 12, 9) << 2) | (Bits(p, 8, 7) << 6);
                        return Make(SType(2, 2, rs2Full, offset), "c.swsp", RiscVCompressedOperands.Store);
                    }
                }
                return Illegal;
        }
    }

    static RiscVCompressedInstruction DecodePushPop(int p)
    {
        if (3 == Bits(p, 12, 10))
        {
            if (1 == Bits(p, 6, 5))
            {
                // CM.MVSA01 requires two different registers.
                if (Bits(p, 9, 7) == Bits(p, 4, 2)) return Illegal;
                return Make(0, "cm.mvsa01", RiscVCompressedOperands.DoubleMove, RiscVExtensions.CompressedPushPop);
            }
            if (3 == Bits(p, 6, 5)) return Make(0, "cm.mva01s", RiscVCompressedOperands.DoubleMove,
                RiscVExtensions.CompressedPushPop);
            return Illegal;
        }
        if (4 > Bits(p, 7, 4)) return Illegal;
        string? mnemonic = Bits(p, 12, 8) switch
        {
            0x18 => "cm.push",
            0x1A => "cm.pop",
            0x1C => "cm.popretz",
            0x1E => "cm.popret",
            _ => null,
        };
        if (null == mnemonic) return Illegal;
        return Make(0, mnemonic, RiscVCompressedOperands.PushPop, RiscVExtensions.CompressedPushPop);
    }

    static readonly int[][] RegisterLists = Enumerable.Range(0, 16).Select(BuildRegisterList).ToArray();

    static int[] BuildRegisterList(int registerList)
    {
        if (4 > registerList) return [];
        int saved = 15 == registerList ? 12 : registerList - 4;
        var registers = new int[saved + 1];
        for (int s = saved - 1; 0 <= s; --s) registers[saved - 1 - s] = SavedRegister(s);
        registers[saved] = 1;
        return registers;
    }

    /// <summary>The registers of a Zcmp register list (rlist 4 to 15), in the order CM.PUSH stores them from the top
    /// of the frame down: s11 to s0, then ra. Empty for the reserved values 0 to 3.</summary>
    public static IReadOnlyList<int> PushPopRegisters(int registerList) => RegisterLists[registerList & 15];

    /// <summary>The register number of saved register s<paramref name="n"/> (s0 and s1 are x8 and x9, s2 to s11 are x18
    /// to x27).</summary>
    public static int SavedRegister(int n) => 2 > n ? 8 + n : 16 + n;

    /// <summary>The stack adjustment in bytes of a CM.PUSH or CM.POP parcel: the space the register list needs, rounded
    /// up to 16 bytes, plus 16 for each step of spimm.</summary>
    public static int PushPopStackAdjustment(ushort parcel)
    {
        int registerList = (parcel >> 4) & 0xF;
        int count = 15 == registerList ? 13 : registerList - 3;
        int baseAdjustment = (count * 4 + 15) & ~15;
        return baseAdjustment + ((parcel >> 2) & 3) * 16;
    }
}
