// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel
// Reference: AVR Instruction Set Manual (Atmel document 0856), the opcode of each instruction.

using UBoardSim.Core.Cpu;

namespace UBoardSim.Core.Assembler;

/// <summary>The operands an instruction takes, which decide how it is encoded.</summary>
internal enum OperandForm
{
    /// <summary>No operands.</summary>
    None,

    /// <summary>Rd, Rr (0-31), as in ADD: xxxx xxrd dddd rrrr.</summary>
    RdRr,

    /// <summary>Rd (0-31), as in INC: xxxx xxxd dddd xxxx.</summary>
    Rd,

    /// <summary>Rd (16-31), K (8 bits), as in LDI: xxxx KKKK dddd KKKK.</summary>
    RdHighK,

    /// <summary>Rd (16-31), K, encoded as ANDI with the complement of K (CBR).</summary>
    RdHighComplementK,

    /// <summary>Rd (16-31) only, with K = 0xFF (SER).</summary>
    RdHighAllOnes,

    /// <summary>Rd alone, encoded with Rd as both operands of a two-register instruction (LSL, ROL, TST, CLR).</summary>
    RdTwice,

    /// <summary>Rd, Rr even registers (MOVW): xxxx xxxx dddd rrrr, each the register number / 2.</summary>
    RdRrEven,

    /// <summary>Rd, Rr (16-31), as in MULS: xxxx xxxx dddd rrrr.</summary>
    RdRrHigh,

    /// <summary>Rd, Rr (16-23), as in MULSU and FMUL: xxxx xxxx xddd xrrr.</summary>
    RdRrMiddle,

    /// <summary>Rd (24, 26, 28, 30), K (0-63), as in ADIW: xxxx xxxx KKdd KKKK.</summary>
    WordRegisterK,

    /// <summary>Rd, b (bit 0-7), as in BST and SBRC: xxxx xxxd dddd xbbb.</summary>
    RdBit,

    /// <summary>A (I/O address 0-31), b (bit 0-7), as in SBI: xxxx xxxx AAAA Abbb.</summary>
    IoBit,

    /// <summary>Rd, A (I/O address 0-63), as in IN: xxxx xAAd dddd AAAA.</summary>
    RdIo,

    /// <summary>A (I/O address 0-63), Rr, as in OUT: xxxx xAAr rrrr AAAA.</summary>
    IoRr,

    /// <summary>k (a branch target within -64 to +63 words), as in BRNE: xxxx xxkk kkkk kxxx.</summary>
    Branch,

    /// <summary>s (SREG bit 0-7), k (a branch target), as in BRBS: xxxx xxkk kkkk ksss.</summary>
    BitBranch,

    /// <summary>k (a target within -2048 to +2047 words), as in RJMP: xxxx kkkk kkkk kkkk.</summary>
    RelativeJump,

    /// <summary>k (a 22-bit word address, written as a byte address), as in JMP; two words.</summary>
    LongJump,

    /// <summary>s (SREG bit 0-7), as in BSET: xxxx xxxx xsss xxxx.</summary>
    SregBit,

    /// <summary>Rd, k (16-bit data address), LDS; two words.</summary>
    RdAddress,

    /// <summary>k (16-bit data address), Rr, STS; two words.</summary>
    AddressRr,

    /// <summary>Rd, X/Y/Z with optional + or -, LD.</summary>
    Load,

    /// <summary>X/Y/Z with optional + or -, Rr, ST.</summary>
    Store,

    /// <summary>Rd, Y+q or Z+q (q 0-63), LDD.</summary>
    LoadDisplacement,

    /// <summary>Y+q or Z+q (q 0-63), Rr, STD.</summary>
    StoreDisplacement,

    /// <summary>No operands (R0, Z), Rd, Z, or Rd, Z+, as in LPM and ELPM.</summary>
    LoadProgramMemory,
}

/// <summary>One mnemonic: its operand form and its opcode with all operand bits zero.</summary>
internal sealed record InstructionDefinition(string Mnemonic, OperandForm Form, ushort Opcode)
{
    /// <summary>Size in bytes: 4 for JMP, CALL, LDS, and STS, otherwise 2.</summary>
    public int Size => Form is OperandForm.LongJump or OperandForm.RdAddress or OperandForm.AddressRr ? 4 : 2;
}

/// <summary>The instructions of the simulated AVR chips, with the GNU as mnemonics and aliases.</summary>
internal static class AvrInstructionSet
{
    /// <summary>Instructions of other AVR cores (AVRxm, AVRxt) that no simulated chip has.</summary>
    public static readonly IReadOnlySet<string> NotOnAnySimulatedChip = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "DES", "XCH", "LAC", "LAS", "LAT",
    };

    /// <summary>The instructions that only some chips have, by the group a chip must have.</summary>
    public static readonly IReadOnlyDictionary<string, AvrInstructionGroups> Groups =
        new Dictionary<string, AvrInstructionGroups>(StringComparer.OrdinalIgnoreCase)
        {
            ["MUL"] = AvrInstructionGroups.Multiply,
            ["MULS"] = AvrInstructionGroups.Multiply,
            ["MULSU"] = AvrInstructionGroups.Multiply,
            ["FMUL"] = AvrInstructionGroups.Multiply,
            ["FMULS"] = AvrInstructionGroups.Multiply,
            ["FMULSU"] = AvrInstructionGroups.Multiply,
            ["JMP"] = AvrInstructionGroups.LongJump,
            ["CALL"] = AvrInstructionGroups.LongJump,
            ["ELPM"] = AvrInstructionGroups.ExtendedProgramMemory,
            ["EIJMP"] = AvrInstructionGroups.ExtendedProgramMemory,
            ["EICALL"] = AvrInstructionGroups.ExtendedProgramMemory,
        };

    public static readonly IReadOnlyDictionary<string, InstructionDefinition> ByMnemonic = Build();

    private static Dictionary<string, InstructionDefinition> Build()
    {
        var list = new List<InstructionDefinition>
        {
            // Arithmetic and logic
            new("ADD", OperandForm.RdRr, 0x0C00),
            new("ADC", OperandForm.RdRr, 0x1C00),
            new("ADIW", OperandForm.WordRegisterK, 0x9600),
            new("SUB", OperandForm.RdRr, 0x1800),
            new("SUBI", OperandForm.RdHighK, 0x5000),
            new("SBC", OperandForm.RdRr, 0x0800),
            new("SBCI", OperandForm.RdHighK, 0x4000),
            new("SBIW", OperandForm.WordRegisterK, 0x9700),
            new("AND", OperandForm.RdRr, 0x2000),
            new("ANDI", OperandForm.RdHighK, 0x7000),
            new("OR", OperandForm.RdRr, 0x2800),
            new("ORI", OperandForm.RdHighK, 0x6000),
            new("EOR", OperandForm.RdRr, 0x2400),
            new("COM", OperandForm.Rd, 0x9400),
            new("NEG", OperandForm.Rd, 0x9401),
            new("SBR", OperandForm.RdHighK, 0x6000),
            new("CBR", OperandForm.RdHighComplementK, 0x7000),
            new("INC", OperandForm.Rd, 0x9403),
            new("DEC", OperandForm.Rd, 0x940A),
            new("TST", OperandForm.RdTwice, 0x2000),
            new("CLR", OperandForm.RdTwice, 0x2400),
            new("SER", OperandForm.RdHighAllOnes, 0xEF0F),
            new("MUL", OperandForm.RdRr, 0x9C00),
            new("MULS", OperandForm.RdRrHigh, 0x0200),
            new("MULSU", OperandForm.RdRrMiddle, 0x0300),
            new("FMUL", OperandForm.RdRrMiddle, 0x0308),
            new("FMULS", OperandForm.RdRrMiddle, 0x0380),
            new("FMULSU", OperandForm.RdRrMiddle, 0x0388),

            // Branches
            new("RJMP", OperandForm.RelativeJump, 0xC000),
            new("IJMP", OperandForm.None, 0x9409),
            new("JMP", OperandForm.LongJump, 0x940C),
            new("RCALL", OperandForm.RelativeJump, 0xD000),
            new("ICALL", OperandForm.None, 0x9509),
            new("CALL", OperandForm.LongJump, 0x940E),
            new("RET", OperandForm.None, 0x9508),
            new("RETI", OperandForm.None, 0x9518),
            new("CPSE", OperandForm.RdRr, 0x1000),
            new("CP", OperandForm.RdRr, 0x1400),
            new("CPC", OperandForm.RdRr, 0x0400),
            new("CPI", OperandForm.RdHighK, 0x3000),
            new("SBRC", OperandForm.RdBit, 0xFC00),
            new("SBRS", OperandForm.RdBit, 0xFE00),
            new("SBIC", OperandForm.IoBit, 0x9900),
            new("SBIS", OperandForm.IoBit, 0x9B00),
            new("BRBS", OperandForm.BitBranch, 0xF000),
            new("BRBC", OperandForm.BitBranch, 0xF400),

            // Data transfer
            new("MOV", OperandForm.RdRr, 0x2C00),
            new("MOVW", OperandForm.RdRrEven, 0x0100),
            new("LDI", OperandForm.RdHighK, 0xE000),
            new("LD", OperandForm.Load, 0x0000),
            new("LDD", OperandForm.LoadDisplacement, 0x8000),
            new("LDS", OperandForm.RdAddress, 0x9000),
            new("ST", OperandForm.Store, 0x0200),
            new("STD", OperandForm.StoreDisplacement, 0x8200),
            new("STS", OperandForm.AddressRr, 0x9200),
            new("LPM", OperandForm.LoadProgramMemory, 0x95C8),
            new("ELPM", OperandForm.LoadProgramMemory, 0x95D8),
            new("EIJMP", OperandForm.None, 0x9419),
            new("EICALL", OperandForm.None, 0x9519),
            new("SPM", OperandForm.None, 0x95E8),
            new("IN", OperandForm.RdIo, 0xB000),
            new("OUT", OperandForm.IoRr, 0xB800),
            new("PUSH", OperandForm.Rd, 0x920F),
            new("POP", OperandForm.Rd, 0x900F),

            // Bit and bit-test
            new("LSL", OperandForm.RdTwice, 0x0C00),
            new("LSR", OperandForm.Rd, 0x9406),
            new("ROL", OperandForm.RdTwice, 0x1C00),
            new("ROR", OperandForm.Rd, 0x9407),
            new("ASR", OperandForm.Rd, 0x9405),
            new("SWAP", OperandForm.Rd, 0x9402),
            new("BSET", OperandForm.SregBit, 0x9408),
            new("BCLR", OperandForm.SregBit, 0x9488),
            new("SBI", OperandForm.IoBit, 0x9A00),
            new("CBI", OperandForm.IoBit, 0x9800),
            new("BST", OperandForm.RdBit, 0xFA00),
            new("BLD", OperandForm.RdBit, 0xF800),

            // MCU control
            new("NOP", OperandForm.None, 0x0000),
            new("SLEEP", OperandForm.None, 0x9588),
            new("WDR", OperandForm.None, 0x95A8),
            new("BREAK", OperandForm.None, 0x9598),
        };

        // Conditional branches on one SREG bit: BRBS or BRBC with the bit number in the low 3 bits.
        (string Mnemonic, int Bit, bool Set)[] branches =
        [
            ("BRCS", 0, true), ("BRLO", 0, true), ("BRCC", 0, false), ("BRSH", 0, false),
            ("BREQ", 1, true), ("BRNE", 1, false),
            ("BRMI", 2, true), ("BRPL", 2, false),
            ("BRVS", 3, true), ("BRVC", 3, false),
            ("BRLT", 4, true), ("BRGE", 4, false),
            ("BRHS", 5, true), ("BRHC", 5, false),
            ("BRTS", 6, true), ("BRTC", 6, false),
            ("BRIE", 7, true), ("BRID", 7, false),
        ];
        foreach (var (mnemonic, bit, set) in branches)
        {
            list.Add(new(mnemonic, OperandForm.Branch, (ushort)((set ? 0xF000 : 0xF400) | bit)));
        }

        // Set and clear one SREG bit: BSET or BCLR with the bit number in bits 6-4.
        string flags = "CZNVSHTI";
        for (int bit = 0; bit < 8; ++bit)
        {
            list.Add(new("SE" + flags[bit], OperandForm.None, (ushort)(0x9408 | (bit << 4))));
            list.Add(new("CL" + flags[bit], OperandForm.None, (ushort)(0x9488 | (bit << 4))));
        }

        return list.ToDictionary(d => d.Mnemonic, StringComparer.OrdinalIgnoreCase);
    }
}
