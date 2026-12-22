// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel
// Reference: AVR Instruction Set Manual (Atmel document 0856), the opcode of each instruction.


namespace UBoardSim.Avr;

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

    /// <summary>Z, Rd, as in XCH: xxxx xxxd dddd xxxx.</summary>
    ExchangeRd,

    /// <summary>K (0-15), DES: xxxx xxxx KKKK xxxx.</summary>
    Round,
}

/// <summary>What an instruction does with its opcode's operands.</summary>
internal delegate void AvrExecute(AvrCpu cpu, int opcode);

/// <summary>One encoding of an instruction: a row of the instruction set.</summary>
/// <param name="Mnemonic">The mnemonic. BRBS, BRBC, BSET, and BCLR stand for the names of each SREG bit (BREQ, SEI).</param>
/// <param name="Form">Its operands, which also say which bits of the opcode hold them.</param>
/// <param name="Opcode">The opcode with all operand bits zero.</param>
/// <param name="Execute">What it does, or null for one the simulator does not run.</param>
/// <param name="Pointer">The pointer register and what happens to it, such as "X+", for an instruction that has several
/// encodings by it; for LDD and STD, Y or Z.</param>
/// <param name="Group">The group a chip must have, or None for an instruction of every chip.</param>
internal sealed record AvrEncoding(string Mnemonic, OperandForm Form, ushort Opcode, AvrExecute? Execute, string Pointer = "",
    AvrInstructionGroups Group = AvrInstructionGroups.None)
{
    /// <summary>The bits of the opcode that hold operands.</summary>
    public ushort OperandBits => Form switch
    {
        OperandForm.None => 0,
        OperandForm.RdRr => 0x03FF,
        OperandForm.Rd or OperandForm.RdAddress or OperandForm.AddressRr or OperandForm.Load or OperandForm.Store
            or OperandForm.LoadProgramMemory or OperandForm.ExchangeRd => 0x01F0,
        OperandForm.RdHighK => 0x0FFF,
        OperandForm.RdRrEven or OperandForm.RdRrHigh or OperandForm.WordRegisterK or OperandForm.IoBit => 0x00FF,
        OperandForm.RdRrMiddle => 0x0077,
        OperandForm.RdBit => 0x01F7,
        OperandForm.RdIo or OperandForm.IoRr => 0x07FF,
        OperandForm.BitBranch => 0x03FF,
        OperandForm.RelativeJump => 0x0FFF,
        OperandForm.LongJump => 0x01F1,
        OperandForm.SregBit => 0x0070,
        OperandForm.LoadDisplacement or OperandForm.StoreDisplacement => 0x2DF7,
        OperandForm.Round => 0x00F0,
        _ => throw new InvalidOperationException($"{Form} is the form of an alias, not of an encoding."),
    };

    /// <summary>The words it takes: 2 for LDS, STS, JMP, and CALL, otherwise 1.</summary>
    public int Words => Form is OperandForm.LongJump or OperandForm.RdAddress or OperandForm.AddressRr ? 2 : 1;

    /// <summary>The name for messages.</summary>
    public string Name => OperandForm.None == Form && 0 < Pointer.Length ? $"{Mnemonic} {Pointer}" : Mnemonic;
}

/// <summary>One mnemonic: its operand form and its opcode with all operand bits zero.</summary>
internal sealed record InstructionDefinition(string Mnemonic, OperandForm Form, ushort Opcode)
{
    /// <summary>Size in bytes: 4 for JMP, CALL, LDS, and STS, otherwise 2.</summary>
    public int Size => Form is OperandForm.LongJump or OperandForm.RdAddress or OperandForm.AddressRr ? 4 : 2;
}

/// <summary>
/// The AVR instruction set, once: the core decodes with it, the assembler encodes with it, and the disassembler names with
/// it. Each opcode has at most one encoding, which building the set checks, so the order of the rows does not matter.
/// </summary>
internal static class AvrInstructionSet
{
    public static readonly IReadOnlyList<AvrEncoding> Encodings =
    [
        // Arithmetic and logic
        new("ADD", OperandForm.RdRr, 0x0C00, AvrInstruction.Add),
        new("ADC", OperandForm.RdRr, 0x1C00, AvrInstruction.Adc),
        new("ADIW", OperandForm.WordRegisterK, 0x9600, AvrInstruction.Adiw),
        new("SUB", OperandForm.RdRr, 0x1800, AvrInstruction.Sub),
        new("SUBI", OperandForm.RdHighK, 0x5000, AvrInstruction.Subi),
        new("SBC", OperandForm.RdRr, 0x0800, AvrInstruction.Sbc),
        new("SBCI", OperandForm.RdHighK, 0x4000, AvrInstruction.Sbci),
        new("SBIW", OperandForm.WordRegisterK, 0x9700, AvrInstruction.Sbiw),
        new("AND", OperandForm.RdRr, 0x2000, AvrInstruction.And),
        new("ANDI", OperandForm.RdHighK, 0x7000, AvrInstruction.Andi),
        new("OR", OperandForm.RdRr, 0x2800, AvrInstruction.Or),
        new("ORI", OperandForm.RdHighK, 0x6000, AvrInstruction.Ori),
        new("EOR", OperandForm.RdRr, 0x2400, AvrInstruction.Eor),
        new("COM", OperandForm.Rd, 0x9400, AvrInstruction.Com),
        new("NEG", OperandForm.Rd, 0x9401, AvrInstruction.Neg),
        new("INC", OperandForm.Rd, 0x9403, AvrInstruction.Inc),
        new("DEC", OperandForm.Rd, 0x940A, AvrInstruction.Dec),
        new("MUL", OperandForm.RdRr, 0x9C00, AvrInstruction.Mul, Group: AvrInstructionGroups.Multiply),
        new("MULS", OperandForm.RdRrHigh, 0x0200, AvrInstruction.Muls, Group: AvrInstructionGroups.Multiply),
        new("MULSU", OperandForm.RdRrMiddle, 0x0300, AvrInstruction.Mulsu, Group: AvrInstructionGroups.Multiply),
        new("FMUL", OperandForm.RdRrMiddle, 0x0308, AvrInstruction.Fmul, Group: AvrInstructionGroups.Multiply),
        new("FMULS", OperandForm.RdRrMiddle, 0x0380, AvrInstruction.Fmuls, Group: AvrInstructionGroups.Multiply),
        new("FMULSU", OperandForm.RdRrMiddle, 0x0388, AvrInstruction.Fmulsu, Group: AvrInstructionGroups.Multiply),
        new("DES", OperandForm.Round, 0x940B, null, Group: AvrInstructionGroups.Des),

        // Branches
        new("RJMP", OperandForm.RelativeJump, 0xC000, AvrInstruction.Rjmp),
        new("IJMP", OperandForm.None, 0x9409, AvrInstruction.Ijmp),
        new("EIJMP", OperandForm.None, 0x9419, AvrInstruction.Eijmp, Group: AvrInstructionGroups.ExtendedProgramMemory),
        new("JMP", OperandForm.LongJump, 0x940C, AvrInstruction.Jmp, Group: AvrInstructionGroups.LongJump),
        new("RCALL", OperandForm.RelativeJump, 0xD000, AvrInstruction.Rcall),
        new("ICALL", OperandForm.None, 0x9509, AvrInstruction.Icall),
        new("EICALL", OperandForm.None, 0x9519, AvrInstruction.Eicall, Group: AvrInstructionGroups.ExtendedProgramMemory),
        new("CALL", OperandForm.LongJump, 0x940E, AvrInstruction.Call, Group: AvrInstructionGroups.LongJump),
        new("RET", OperandForm.None, 0x9508, AvrInstruction.Ret),
        new("RETI", OperandForm.None, 0x9518, AvrInstruction.Reti),
        new("CPSE", OperandForm.RdRr, 0x1000, AvrInstruction.Cpse),
        new("CP", OperandForm.RdRr, 0x1400, AvrInstruction.Cp),
        new("CPC", OperandForm.RdRr, 0x0400, AvrInstruction.Cpc),
        new("CPI", OperandForm.RdHighK, 0x3000, AvrInstruction.Cpi),
        new("SBRC", OperandForm.RdBit, 0xFC00, AvrInstruction.Sbrc),
        new("SBRS", OperandForm.RdBit, 0xFE00, AvrInstruction.Sbrs),
        new("SBIC", OperandForm.IoBit, 0x9900, AvrInstruction.Sbic),
        new("SBIS", OperandForm.IoBit, 0x9B00, AvrInstruction.Sbis),
        new("BRBS", OperandForm.BitBranch, 0xF000, AvrInstruction.Brbs),
        new("BRBC", OperandForm.BitBranch, 0xF400, AvrInstruction.Brbc),

        // Data transfer
        new("MOV", OperandForm.RdRr, 0x2C00, AvrInstruction.Mov),
        new("MOVW", OperandForm.RdRrEven, 0x0100, AvrInstruction.Movw),
        new("LDI", OperandForm.RdHighK, 0xE000, AvrInstruction.Ldi),
        new("LDS", OperandForm.RdAddress, 0x9000, AvrInstruction.Lds),
        new("LD", OperandForm.Load, 0x900C, AvrInstruction.LdX, "X"),
        new("LD", OperandForm.Load, 0x900D, AvrInstruction.LdXIncrement, "X+"),
        new("LD", OperandForm.Load, 0x900E, AvrInstruction.LdXDecrement, "-X"),
        new("LD", OperandForm.Load, 0x9009, AvrInstruction.LdYIncrement, "Y+"),
        new("LD", OperandForm.Load, 0x900A, AvrInstruction.LdYDecrement, "-Y"),
        new("LD", OperandForm.Load, 0x9001, AvrInstruction.LdZIncrement, "Z+"),
        new("LD", OperandForm.Load, 0x9002, AvrInstruction.LdZDecrement, "-Z"),
        new("LDD", OperandForm.LoadDisplacement, 0x8008, AvrInstruction.LddY, "Y"),
        new("LDD", OperandForm.LoadDisplacement, 0x8000, AvrInstruction.LddZ, "Z"),
        new("STS", OperandForm.AddressRr, 0x9200, AvrInstruction.Sts),
        new("ST", OperandForm.Store, 0x920C, AvrInstruction.StX, "X"),
        new("ST", OperandForm.Store, 0x920D, AvrInstruction.StXIncrement, "X+"),
        new("ST", OperandForm.Store, 0x920E, AvrInstruction.StXDecrement, "-X"),
        new("ST", OperandForm.Store, 0x9209, AvrInstruction.StYIncrement, "Y+"),
        new("ST", OperandForm.Store, 0x920A, AvrInstruction.StYDecrement, "-Y"),
        new("ST", OperandForm.Store, 0x9201, AvrInstruction.StZIncrement, "Z+"),
        new("ST", OperandForm.Store, 0x9202, AvrInstruction.StZDecrement, "-Z"),
        new("STD", OperandForm.StoreDisplacement, 0x8208, AvrInstruction.StdY, "Y"),
        new("STD", OperandForm.StoreDisplacement, 0x8200, AvrInstruction.StdZ, "Z"),
        new("LPM", OperandForm.None, 0x95C8, AvrInstruction.Lpm),
        new("LPM", OperandForm.LoadProgramMemory, 0x9004, AvrInstruction.LpmRegister, "Z"),
        new("LPM", OperandForm.LoadProgramMemory, 0x9005, AvrInstruction.LpmIncrement, "Z+"),
        new("ELPM", OperandForm.None, 0x95D8, AvrInstruction.Elpm, Group: AvrInstructionGroups.ExtendedProgramMemory),
        new("ELPM", OperandForm.LoadProgramMemory, 0x9006, AvrInstruction.ElpmRegister, "Z", Group: AvrInstructionGroups.ExtendedProgramMemory),
        new("ELPM", OperandForm.LoadProgramMemory, 0x9007, AvrInstruction.ElpmIncrement, "Z+", Group: AvrInstructionGroups.ExtendedProgramMemory),
        new("SPM", OperandForm.None, 0x95E8, AvrInstruction.Spm),
        new("SPM", OperandForm.None, 0x95F8, AvrInstruction.SpmIncrement, "Z+", Group: AvrInstructionGroups.SpmPostIncrement),
        new("IN", OperandForm.RdIo, 0xB000, AvrInstruction.In),
        new("OUT", OperandForm.IoRr, 0xB800, AvrInstruction.Out),
        new("PUSH", OperandForm.Rd, 0x920F, AvrInstruction.Push),
        new("POP", OperandForm.Rd, 0x900F, AvrInstruction.Pop),
        new("XCH", OperandForm.ExchangeRd, 0x9204, AvrInstruction.Xch, Group: AvrInstructionGroups.ReadModifyWrite),
        new("LAS", OperandForm.ExchangeRd, 0x9205, AvrInstruction.Las, Group: AvrInstructionGroups.ReadModifyWrite),
        new("LAC", OperandForm.ExchangeRd, 0x9206, AvrInstruction.Lac, Group: AvrInstructionGroups.ReadModifyWrite),
        new("LAT", OperandForm.ExchangeRd, 0x9207, AvrInstruction.Lat, Group: AvrInstructionGroups.ReadModifyWrite),

        // Bit and bit-test
        new("LSR", OperandForm.Rd, 0x9406, AvrInstruction.Lsr),
        new("ROR", OperandForm.Rd, 0x9407, AvrInstruction.Ror),
        new("ASR", OperandForm.Rd, 0x9405, AvrInstruction.Asr),
        new("SWAP", OperandForm.Rd, 0x9402, AvrInstruction.Swap),
        new("BSET", OperandForm.SregBit, 0x9408, AvrInstruction.Bset),
        new("BCLR", OperandForm.SregBit, 0x9488, AvrInstruction.Bclr),
        new("SBI", OperandForm.IoBit, 0x9A00, AvrInstruction.Sbi),
        new("CBI", OperandForm.IoBit, 0x9800, AvrInstruction.Cbi),
        new("BST", OperandForm.RdBit, 0xFA00, AvrInstruction.Bst),
        new("BLD", OperandForm.RdBit, 0xF800, AvrInstruction.Bld),

        // MCU control
        new("NOP", OperandForm.None, 0x0000, AvrInstruction.Nop),
        new("SLEEP", OperandForm.None, 0x9588, AvrInstruction.Sleep),
        new("WDR", OperandForm.None, 0x95A8, AvrInstruction.Wdr),
        new("BREAK", OperandForm.None, 0x9598, AvrInstruction.Break),
    ];

    /// <summary>The encoding of each opcode, or null for a reserved one.</summary>
    private static readonly AvrEncoding?[] Decoded = BuildDecoder(Encodings);

    /// <summary>The encoding of an instruction's first word, or null for a reserved opcode.</summary>
    public static AvrEncoding? Decode(int opcode) => Decoded[opcode];

    /// <summary>The words an instruction takes by its first: 2 for LDS, STS, JMP, and CALL, otherwise 1.</summary>
    public static int WordCount(int opcode) => Decoded[opcode]?.Words ?? 1;

    /// <summary>The encoding of a mnemonic with a pointer register, such as LD with "X+".</summary>
    public static AvrEncoding? Find(string mnemonic, string pointer) =>
        Encodings.FirstOrDefault(encoding => mnemonic == encoding.Mnemonic && pointer == encoding.Pointer);

    /// <summary>Gives each opcode its encoding: an encoding's opcode with every value of its operand bits.</summary>
    internal static AvrEncoding?[] BuildDecoder(IEnumerable<AvrEncoding> encodings)
    {
        var decoded = new AvrEncoding?[0x10000];
        foreach (var encoding in encodings)
        {
            int bits = encoding.OperandBits;
            int operands = 0;
            do
            {
                int opcode = encoding.Opcode | operands;
                if (decoded[opcode] is { } other)
                {
                    throw new InvalidOperationException($"0x{opcode:X4} is both {other.Name} and {encoding.Name}.");
                }
                decoded[opcode] = encoding;
                operands = (operands - bits) & bits; // the next value of the operand bits
            }
            while (0 != operands);
        }
        return decoded;
    }

    /// <summary>Instructions of other AVR cores (AVRxm, AVRxt) that no simulated chip has.</summary>
    public static readonly IReadOnlySet<string> NotOnAnySimulatedChip = Encodings
        .Where(encoding => encoding.Group is AvrInstructionGroups.ReadModifyWrite or AvrInstructionGroups.Des)
        .Select(encoding => encoding.Mnemonic).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The instructions that only some chips have, by the group a chip must have.</summary>
    public static readonly IReadOnlyDictionary<string, AvrInstructionGroups> Groups = Encodings
        .Where(encoding => encoding.Group is AvrInstructionGroups.Multiply or AvrInstructionGroups.LongJump or AvrInstructionGroups.ExtendedProgramMemory)
        .DistinctBy(encoding => encoding.Mnemonic)
        .ToDictionary(encoding => encoding.Mnemonic, encoding => encoding.Group, StringComparer.OrdinalIgnoreCase);

    /// <summary>What the assembler takes, by mnemonic: the encodings, and the names that stand for one with some of its
    /// operands given.</summary>
    public static readonly IReadOnlyDictionary<string, InstructionDefinition> ByMnemonic = Build();

    private static Dictionary<string, InstructionDefinition> Build()
    {
        var list = Encodings.Where(encoding => 0 == encoding.Pointer.Length && !NotOnAnySimulatedChip.Contains(encoding.Mnemonic)
                && encoding.Mnemonic is not ("LPM" or "ELPM"))
            .Select(encoding => new InstructionDefinition(encoding.Mnemonic, encoding.Form, encoding.Opcode)).ToList();

        // The pointer operand picks the encoding of these.
        list.AddRange(
        [
            new("LD", OperandForm.Load, 0), new("ST", OperandForm.Store, 0),
            new("LDD", OperandForm.LoadDisplacement, 0), new("STD", OperandForm.StoreDisplacement, 0),
            new("LPM", OperandForm.LoadProgramMemory, Find("LPM", "")!.Opcode), new("ELPM", OperandForm.LoadProgramMemory, Find("ELPM", "")!.Opcode),
        ]);

        void Alias(string mnemonic, OperandForm form, string of, int operands = 0) =>
            list.Add(new(mnemonic, form, (ushort)(Find(of, "")!.Opcode | operands)));
        Alias("SBR", OperandForm.RdHighK, "ORI");
        Alias("CBR", OperandForm.RdHighComplementK, "ANDI");
        Alias("TST", OperandForm.RdTwice, "AND");
        Alias("CLR", OperandForm.RdTwice, "EOR");
        Alias("SER", OperandForm.RdHighAllOnes, "LDI", 0x0F0F);
        Alias("LSL", OperandForm.RdTwice, "ADD");
        Alias("ROL", OperandForm.RdTwice, "ADC");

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
            Alias(mnemonic, OperandForm.Branch, set ? "BRBS" : "BRBC", bit);
        }

        // Set and clear one SREG bit: BSET or BCLR with the bit number in bits 6-4.
        string flags = "CZNVSHTI";
        for (int bit = 0; bit < 8; ++bit)
        {
            Alias("SE" + flags[bit], OperandForm.None, "BSET", bit << 4);
            Alias("CL" + flags[bit], OperandForm.None, "BCLR", bit << 4);
        }

        return list.ToDictionary(d => d.Mnemonic, StringComparer.OrdinalIgnoreCase);
    }
}
