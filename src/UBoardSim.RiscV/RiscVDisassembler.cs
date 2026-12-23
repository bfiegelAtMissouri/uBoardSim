// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;

namespace UBoardSim.RiscV;

/// <summary>
/// Disassembles RV32 instructions into the text that llvm-objdump gives with its no-aliases option: ABI register
/// names, hexadecimal immediates, absolute jump and branch targets, and CSR names, with the 16-bit instructions under
/// their own "c." and "cm." mnemonics.
/// </summary>
public static class RiscVDisassembler
{
    static readonly string[] RegisterNames =
    [
        "zero", "ra", "sp", "gp", "tp", "t0", "t1", "t2", "s0", "s1", "a0", "a1", "a2", "a3", "a4", "a5",
        "a6", "a7", "s2", "s3", "s4", "s5", "s6", "s7", "s8", "s9", "s10", "s11", "t3", "t4", "t5", "t6",
    ];

    /// <summary>The ABI name of register x<paramref name="n"/>.</summary>
    public static string RegisterName(int n) => RegisterNames[n & 31];

    static readonly Dictionary<int, string> CsrNames = BuildCsrNames();

    static Dictionary<int, string> BuildCsrNames()
    {
        var names = new Dictionary<int, string>
        {
            [0x001] = "fflags", [0x002] = "frm", [0x003] = "fcsr", [0x008] = "vstart", [0x009] = "vxsat",
            [0x00A] = "vxrm", [0x00F] = "vcsr", [0x015] = "seed", [0x017] = "jvt",
            [0x100] = "sstatus", [0x104] = "sie", [0x105] = "stvec", [0x106] = "scounteren", [0x10A] = "senvcfg",
            [0x114] = "sieh", [0x140] = "sscratch", [0x141] = "sepc", [0x142] = "scause", [0x143] = "stval",
            [0x144] = "sip", [0x14D] = "stimecmp", [0x150] = "siselect", [0x151] = "sireg", [0x154] = "siph",
            [0x15C] = "stopei", [0x15D] = "stimecmph", [0x180] = "satp",
            [0x200] = "vsstatus", [0x204] = "vsie", [0x205] = "vstvec", [0x214] = "vsieh", [0x240] = "vsscratch",
            [0x241] = "vsepc", [0x242] = "vscause", [0x243] = "vstval", [0x244] = "vsip", [0x24D] = "vstimecmp",
            [0x250] = "vsiselect", [0x251] = "vsireg", [0x254] = "vsiph", [0x25C] = "vstopei",
            [0x25D] = "vstimecmph", [0x280] = "vsatp",
            [0x300] = "mstatus", [0x301] = "misa", [0x302] = "medeleg", [0x303] = "mideleg", [0x304] = "mie",
            [0x305] = "mtvec", [0x306] = "mcounteren", [0x308] = "mvien", [0x309] = "mvip", [0x30A] = "menvcfg",
            [0x310] = "mstatush", [0x313] = "midelegh", [0x314] = "mieh", [0x318] = "mvienh", [0x319] = "mviph",
            [0x31A] = "menvcfgh", [0x320] = "mcountinhibit", [0x340] = "mscratch", [0x341] = "mepc",
            [0x342] = "mcause", [0x343] = "mtval", [0x344] = "mip", [0x34A] = "mtinst", [0x34B] = "mtval2",
            [0x350] = "miselect", [0x351] = "mireg", [0x354] = "miph", [0x35C] = "mtopei",
            [0x5A8] = "scontext",
            [0x600] = "hstatus", [0x602] = "hedeleg", [0x603] = "hideleg", [0x604] = "hie", [0x605] = "htimedelta",
            [0x606] = "hcounteren", [0x607] = "hgeie", [0x608] = "hvien", [0x609] = "hvictl", [0x60A] = "henvcfg",
            [0x613] = "hidelegh", [0x615] = "htimedeltah", [0x618] = "hvienh", [0x61A] = "henvcfgh",
            [0x643] = "htval", [0x644] = "hip", [0x645] = "hvip", [0x646] = "hviprio1", [0x647] = "hviprio2",
            [0x64A] = "htinst", [0x655] = "hviph", [0x656] = "hviprio1h", [0x657] = "hviprio2h", [0x680] = "hgatp",
            [0x6A8] = "hcontext", [0x747] = "mseccfg", [0x757] = "mseccfgh",
            [0x7A0] = "tselect", [0x7A1] = "tdata1", [0x7A2] = "tdata2", [0x7A3] = "tdata3", [0x7A8] = "mcontext",
            [0x7B0] = "dcsr", [0x7B1] = "dpc", [0x7B2] = "dscratch0", [0x7B3] = "dscratch1",
            [0xB00] = "mcycle", [0xB02] = "minstret", [0xB80] = "mcycleh", [0xB82] = "minstreth",
            [0xC00] = "cycle", [0xC01] = "time", [0xC02] = "instret", [0xC20] = "vl", [0xC21] = "vtype",
            [0xC22] = "vlenb", [0xC80] = "cycleh", [0xC81] = "timeh", [0xC82] = "instreth",
            [0xDA0] = "scountovf", [0xDB0] = "stopi", [0xE12] = "hgeip", [0xEB0] = "vstopi",
            [0xF11] = "mvendorid", [0xF12] = "marchid", [0xF13] = "mimpid", [0xF14] = "mhartid",
            [0xF15] = "mconfigptr", [0xFB0] = "mtopi",
        };
        for (int n = 0; 4 > n; ++n)
        {
            names[0x10C + n] = $"sstateen{n}";
            names[0x30C + n] = $"mstateen{n}";
            names[0x31C + n] = $"mstateen{n}h";
            names[0x60C + n] = $"hstateen{n}";
            names[0x61C + n] = $"hstateen{n}h";
        }
        for (int n = 0; 16 > n; ++n) names[0x3A0 + n] = $"pmpcfg{n}";
        for (int n = 0; 64 > n; ++n) names[0x3B0 + n] = $"pmpaddr{n}";
        for (int n = 3; 32 > n; ++n)
        {
            names[0x320 + n] = $"mhpmevent{n}";
            names[0x720 + n] = $"mhpmevent{n}h";
            names[0xB00 + n] = $"mhpmcounter{n}";
            names[0xB80 + n] = $"mhpmcounter{n}h";
            names[0xC00 + n] = $"hpmcounter{n}";
            names[0xC80 + n] = $"hpmcounter{n}h";
        }
        return names;
    }

    /// <summary>The name of CSR <paramref name="number"/>, or its number in hexadecimal.</summary>
    public static string CsrName(int number) => CsrNames.TryGetValue(number, out string? name) ? name : Hex(number);

    static string Hex(long value) => 0 > value
        ? "-0x" + (-value).ToString("x", CultureInfo.InvariantCulture)
        : "0x" + value.ToString("x", CultureInfo.InvariantCulture);

    static string Target(uint address) => "0x" + address.ToString("x", CultureInfo.InvariantCulture);

    /// <summary>The length in bytes (2 or 4) of the instruction whose first parcel is <paramref name="parcel"/>, on a
    /// core with the C extension.</summary>
    public static int InstructionLength(ushort parcel) => 3 == (parcel & 3) ? 4 : 2;

    /// <summary>
    /// The text of the instruction <paramref name="word"/> at <paramref name="address"/> (a 16-bit instruction in the
    /// low half when its low 2 bits are not 11), or null if a core with <paramref name="extensions"/> does not execute
    /// it.
    /// </summary>
    public static string? Disassemble(uint word, uint address, RiscVExtensions extensions = RiscVExtensions.All)
    {
        if (3 != (word & 3))
        {
            if (0 == (extensions & RiscVExtensions.Compressed)) return null;
            return DisassembleCompressed((ushort)word, address, extensions);
        }
        return Disassemble32(word, address, extensions);
    }

    static string? DisassembleCompressed(ushort parcel, uint address, RiscVExtensions extensions)
    {
        ref readonly var instruction = ref RiscVCompressed.Decode(parcel);
        if (null == instruction.Mnemonic || instruction.Requires != (extensions & instruction.Requires)) return null;
        string mnemonic = instruction.Mnemonic;
        uint word = instruction.Expanded;
        int rd = (int)((word >> 7) & 31), rs1 = (int)((word >> 15) & 31), rs2 = (int)((word >> 20) & 31);
        switch (instruction.Operands)
        {
            case RiscVCompressedOperands.None:
                return mnemonic;
            case RiscVCompressedOperands.Destination:
                return $"{mnemonic} {RegisterName(rd)}";
            case RiscVCompressedOperands.DestinationSource:
                return $"{mnemonic} {RegisterName(rd)}, {RegisterName(rs2)}";
            case RiscVCompressedOperands.DestinationImmediate:
                if (0x37 == (word & 0x7F)) return $"{mnemonic} {RegisterName(rd)}, {Hex(word >> 12)}";
                if ("c.nop" == mnemonic) return $"{mnemonic} {Hex(ImmediateI(word))}";
                if ("c.srai" == mnemonic) return $"{mnemonic} {RegisterName(rd)}, {Hex(rs2)}";
                return $"{mnemonic} {RegisterName(rd)}, {Hex(ImmediateI(word))}";
            case RiscVCompressedOperands.DestinationStackImmediate:
                return $"{mnemonic} {RegisterName(rd)}, sp, {Hex(ImmediateI(word))}";
            case RiscVCompressedOperands.Load:
                return $"{mnemonic} {RegisterName(rd)}, {Hex(ImmediateI(word))}({RegisterName(rs1)})";
            case RiscVCompressedOperands.Store:
                return $"{mnemonic} {RegisterName(rs2)}, {Hex(ImmediateS(word))}({RegisterName(rs1)})";
            case RiscVCompressedOperands.Jump:
                return $"{mnemonic} {Target(address + (uint)ImmediateJ(word))}";
            case RiscVCompressedOperands.BranchZero:
                return $"{mnemonic} {RegisterName(rs1)}, {Target(address + (uint)ImmediateB(word))}";
            case RiscVCompressedOperands.JumpRegister:
                return $"{mnemonic} {RegisterName(rs1)}";
            case RiscVCompressedOperands.DoubleMove:
                return $"{mnemonic} {RegisterName(RiscVCompressed.SavedRegister((parcel >> 7) & 7))}, " +
                    RegisterName(RiscVCompressed.SavedRegister((parcel >> 2) & 7));
            default:
            {
                int registerList = (parcel >> 4) & 0xF;
                string list = 4 == registerList ? "{ra}"
                    : 5 == registerList ? "{ra, s0}"
                    : $"{{ra, s0-s{(15 == registerList ? 11 : registerList - 5)}}}";
                int adjustment = RiscVCompressed.PushPopStackAdjustment(parcel);
                if ("cm.push" == mnemonic) adjustment = -adjustment;
                return $"{mnemonic} {list}, {adjustment.ToString(CultureInfo.InvariantCulture)}";
            }
        }
    }

    static int ImmediateI(uint word) => (int)word >> 20;

    static int ImmediateS(uint word) => ((int)word >> 25 << 5) | (int)((word >> 7) & 0x1F);

    static int ImmediateB(uint word) => ((int)word >> 31 << 12) | (int)((word & 0x80) << 4) |
        (int)((word >> 20) & 0x7E0) |
        (int)((word >> 7) & 0x1E);

    static int ImmediateJ(uint word) => ((int)word >> 31 << 20) | (int)(word & 0xF_F000) | (int)((word >> 9) & 0x800) |
        (int)((word >> 20) & 0x7FE);

    static bool Has(RiscVExtensions extensions, RiscVExtensions extension) => 0 != (extensions & extension);

    const RiscVExtensions BasicOrCryptography =
        RiscVExtensions.BasicBitManipulation | RiscVExtensions.CryptographyBitManipulation;

    static string? Disassemble32(uint word, uint address, RiscVExtensions extensions)
    {
        int rd = (int)((word >> 7) & 31), rs1 = (int)((word >> 15) & 31), rs2 = (int)((word >> 20) & 31);
        int funct3 = (int)((word >> 12) & 7);
        uint funct7 = word >> 25;
        string d = RegisterName(rd), s1 = RegisterName(rs1), s2 = RegisterName(rs2);
        switch ((int)(word & 0x7F))
        {
            case 0x37:
                return $"lui {d}, {Hex(word >> 12)}";
            case 0x17:
                return $"auipc {d}, {Hex(word >> 12)}";
            case 0x6F:
                return $"jal {d}, {Target(address + (uint)ImmediateJ(word))}";
            case 0x67:
                return 0 == funct3 ? $"jalr {d}, {Hex(ImmediateI(word))}({s1})" : null;
            case 0x63:
            {
                string? mnemonic = funct3 switch
                {
                    0 => "beq", 1 => "bne", 4 => "blt", 5 => "bge", 6 => "bltu", 7 => "bgeu", _ => null,
                };
                return null == mnemonic ? null : $"{mnemonic} {s1}, {s2}, {Target(address + (uint)ImmediateB(word))}";
            }
            case 0x03:
            {
                string? mnemonic = funct3 switch
                {
                    0 => "lb", 1 => "lh", 2 => "lw", 4 => "lbu", 5 => "lhu", _ => null,
                };
                return null == mnemonic ? null : $"{mnemonic} {d}, {Hex(ImmediateI(word))}({s1})";
            }
            case 0x23:
            {
                string? mnemonic = funct3 switch
                {
                    0 => "sb", 1 => "sh", 2 => "sw", _ => null,
                };
                return null == mnemonic ? null : $"{mnemonic} {s2}, {Hex(ImmediateS(word))}({s1})";
            }
            case 0x13:
                return DisassembleOpImm(word, funct3, funct7, rs2, d, s1, extensions);
            case 0x33:
            {
                string? mnemonic = OpMnemonic(funct3, funct7, rs2, extensions);
                if ("zext.h" == mnemonic) return $"zext.h {d}, {s1}";
                return null == mnemonic ? null : $"{mnemonic} {d}, {s1}, {s2}";
            }
            case 0x0F:
                if (1 == funct3) return Has(extensions, RiscVExtensions.InstructionFence) && 0 == (word & 0xFFFF_8F80)
                    ? "fence.i" : null;
                if (0 != funct3 || 0 != rd || 0 != rs1) return null;
                return DisassembleFence(word);
            case 0x73:
                if (0 == funct3)
                {
                    return word switch
                    {
                        0x0000_0073 => "ecall",
                        0x0010_0073 => "ebreak",
                        0x3020_0073 => "mret",
                        0x1050_0073 => "wfi",
                        _ => null,
                    };
                }
                if (4 == funct3 || !Has(extensions, RiscVExtensions.CsrInstructions)) return null;
                {
                    string mnemonic = (funct3 & 3) switch { 1 => "csrrw", 2 => "csrrs", _ => "csrrc" };
                    string csr = CsrName((int)(word >> 20));
                    return 0 != (funct3 & 4)
                        ? $"{mnemonic}i {d}, {csr}, {Hex(rs1)}"
                        : $"{mnemonic} {d}, {csr}, {s1}";
                }
            case 0x2F:
                return DisassembleAtomic(word, funct3, rs2, d, s1, s2, extensions);
            case 0x0B:
                if (!Has(extensions, RiscVExtensions.Hazard3BitExtract) || 0 != (word & 0xE200_0000)) return null;
                return funct3 switch
                {
                    0 => $"h3.bextm {d}, {s1}, {s2}, {Hex((int)((word >> 26) & 7) + 1)}",
                    4 => $"h3.bextmi {d}, {s1}, {Hex(rs2)}, {Hex((int)((word >> 26) & 7) + 1)}",
                    _ => null,
                };
        }
        return null;
    }

    static string? DisassembleOpImm(uint word, int funct3, uint funct7, int shamt, string d, string s1,
        RiscVExtensions extensions)
    {
        int immediate = ImmediateI(word);
        switch (funct3)
        {
            case 0: return $"addi {d}, {s1}, {Hex(immediate)}";
            case 2: return $"slti {d}, {s1}, {Hex(immediate)}";
            case 3: return $"sltiu {d}, {s1}, {Hex(immediate)}";
            case 4: return $"xori {d}, {s1}, {Hex(immediate)}";
            case 6: return $"ori {d}, {s1}, {Hex(immediate)}";
            case 7: return $"andi {d}, {s1}, {Hex(immediate)}";
            case 1:
                switch (funct7)
                {
                    case 0x00: return $"slli {d}, {s1}, {Hex(shamt)}";
                    case 0x14: return Has(extensions, RiscVExtensions.SingleBitManipulation)
                        ? $"bseti {d}, {s1}, {Hex(shamt)}" : null;
                    case 0x24: return Has(extensions, RiscVExtensions.SingleBitManipulation)
                        ? $"bclri {d}, {s1}, {Hex(shamt)}" : null;
                    case 0x34: return Has(extensions, RiscVExtensions.SingleBitManipulation)
                        ? $"binvi {d}, {s1}, {Hex(shamt)}" : null;
                    case 0x30:
                    {
                        if (!Has(extensions, RiscVExtensions.BasicBitManipulation)) return null;
                        string? mnemonic = shamt switch
                        {
                            0 => "clz", 1 => "ctz", 2 => "cpop", 4 => "sext.b", 5 => "sext.h", _ => null,
                        };
                        return null == mnemonic ? null : $"{mnemonic} {d}, {s1}";
                    }
                    case 0x04:
                        return 15 == shamt && Has(extensions, RiscVExtensions.CryptographyBitManipulation)
                            ? $"zip {d}, {s1}" : null;
                }
                return null;
            default:
                switch (funct7)
                {
                    case 0x00: return $"srli {d}, {s1}, {Hex(shamt)}";
                    case 0x20: return $"srai {d}, {s1}, {Hex(shamt)}";
                    case 0x30: return 0 != (extensions & BasicOrCryptography) ? $"rori {d}, {s1}, {Hex(shamt)}" : null;
                    case 0x24: return Has(extensions, RiscVExtensions.SingleBitManipulation)
                        ? $"bexti {d}, {s1}, {Hex(shamt)}" : null;
                    case 0x14:
                        return 7 == shamt && Has(extensions, RiscVExtensions.BasicBitManipulation) ? $"orc.b {d}, {s1}"
                            : null;
                    case 0x34:
                        if (24 == shamt && 0 != (extensions & BasicOrCryptography)) return $"rev8 {d}, {s1}";
                        if (7 == shamt && Has(extensions, RiscVExtensions.CryptographyBitManipulation))
                            return $"brev8 {d}, {s1}";
                        return null;
                    case 0x04:
                        return 15 == shamt && Has(extensions, RiscVExtensions.CryptographyBitManipulation)
                            ? $"unzip {d}, {s1}" : null;
                }
                return null;
        }
    }

    static string? OpMnemonic(int funct3, uint funct7, int rs2, RiscVExtensions extensions)
    {
        switch (funct7)
        {
            case 0x00:
                return funct3 switch
                {
                    0 => "add", 1 => "sll", 2 => "slt", 3 => "sltu", 4 => "xor", 5 => "srl", 6 => "or", _ => "and",
                };
            case 0x20:
                switch (funct3)
                {
                    case 0: return "sub";
                    case 5: return "sra";
                }
                if (0 == (extensions & BasicOrCryptography)) return null;
                return funct3 switch { 4 => "xnor", 6 => "orn", 7 => "andn", _ => null };
            case 0x01:
                if (!Has(extensions, RiscVExtensions.Multiply)) return null;
                return funct3 switch
                {
                    0 => "mul", 1 => "mulh", 2 => "mulhsu", 3 => "mulhu", 4 => "div", 5 => "divu", 6 => "rem",
                        _ => "remu",
                };
            case 0x10:
                if (!Has(extensions, RiscVExtensions.AddressGeneration)) return null;
                return funct3 switch { 2 => "sh1add", 4 => "sh2add", 6 => "sh3add", _ => null };
            case 0x05:
                if (!Has(extensions, RiscVExtensions.BasicBitManipulation)) return null;
                return funct3 switch { 4 => "min", 5 => "minu", 6 => "max", 7 => "maxu", _ => null };
            case 0x30:
                if (0 == (extensions & BasicOrCryptography)) return null;
                return funct3 switch { 1 => "rol", 5 => "ror", _ => null };
            case 0x24:
                if (!Has(extensions, RiscVExtensions.SingleBitManipulation)) return null;
                return funct3 switch { 1 => "bclr", 5 => "bext", _ => null };
            case 0x14:
                return 1 == funct3 && Has(extensions, RiscVExtensions.SingleBitManipulation) ? "bset" : null;
            case 0x34:
                return 1 == funct3 && Has(extensions, RiscVExtensions.SingleBitManipulation) ? "binv" : null;
            case 0x04:
                if (4 == funct3)
                {
                    if (0 == rs2 && Has(extensions, RiscVExtensions.BasicBitManipulation)) return "zext.h";
                    return Has(extensions, RiscVExtensions.CryptographyBitManipulation) ? "pack" : null;
                }
                return 7 == funct3 && Has(extensions, RiscVExtensions.CryptographyBitManipulation) ? "packh" : null;
        }
        return null;
    }

    static string DisassembleFence(uint word)
    {
        if (0x8330_000F == word) return "fence.tso";
        return $"fence {FenceSet((int)(word >> 24) & 0xF)}, {FenceSet((int)(word >> 20) & 0xF)}";
    }

    static string FenceSet(int bits)
    {
        if (0 == bits) return "0";
        string set = "";
        if (0 != (bits & 8)) set += "i";
        if (0 != (bits & 4)) set += "o";
        if (0 != (bits & 2)) set += "r";
        if (0 != (bits & 1)) set += "w";
        return set;
    }

    static string? DisassembleAtomic(uint word, int funct3, int rs2, string d, string s1, string s2,
        RiscVExtensions extensions)
    {
        if (2 != funct3 || !Has(extensions, RiscVExtensions.Atomic)) return null;
        string ordering = ((word >> 25) & 3) switch { 0 => "", 1 => ".rl", 2 => ".aq", _ => ".aqrl" };
        int funct5 = (int)(word >> 27);
        if (2 == funct5) return 0 == rs2 ? $"lr.w{ordering} {d}, ({s1})" : null;
        string? mnemonic = funct5 switch
        {
            0x03 => "sc.w", 0x01 => "amoswap.w", 0x00 => "amoadd.w", 0x04 => "amoxor.w", 0x0C => "amoand.w",
            0x08 => "amoor.w", 0x10 => "amomin.w", 0x14 => "amomax.w", 0x18 => "amominu.w", 0x1C => "amomaxu.w",
            _ => null,
        };
        return null == mnemonic ? null : $"{mnemonic}{ordering} {d}, {s2}, ({s1})";
    }
}
