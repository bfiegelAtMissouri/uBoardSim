// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: AVR Instruction Set Manual (Atmel document 0856), opcodes. The text follows avr-objdump (GNU binutils)
// for the AVR, so a listing matches what avr-objdump -d prints.

using System.Globalization;
using UBoardSim.Core.Cpu;

namespace UBoardSim.Core.Assembler;

/// <summary>One disassembled instruction.</summary>
/// <param name="Address">The flash byte address of the instruction.</param>
/// <param name="Words">The opcode words: one, or two for LDS, STS, JMP, and CALL.</param>
/// <param name="Mnemonic">The mnemonic in lowercase, or ".word" for a word that is not an instruction.</param>
/// <param name="Operands">The operands as avr-objdump writes them, or empty.</param>
/// <param name="Comment">The comment avr-objdump adds (a value in decimal, a target address, "undefined", or "????"),
/// or null.</param>
/// <param name="TargetAddress">The flash byte address a branch, jump, or call goes to, or null.</param>
public sealed record DisassembledInstruction(
    int Address,
    IReadOnlyList<ushort> Words,
    string Mnemonic,
    string Operands,
    string? Comment,
    int? TargetAddress)
{
    /// <summary>The group a chip must have for this instruction, None for one every chip has.</summary>
    public AvrInstructionGroups RequiredGroup => Mnemonic switch
    {
        "spm" when "Z+" == Operands => AvrInstructionGroups.SpmPostIncrement,
        "xch" or "las" or "lac" or "lat" => AvrInstructionGroups.ReadModifyWrite,
        "des" => AvrInstructionGroups.Des,
        _ => AvrInstructionSet.Groups.GetValueOrDefault(Mnemonic, AvrInstructionGroups.None),
    };

    /// <summary>True when a chip with <paramref name="instructions"/> has this instruction; false for a word that is
    /// not an instruction.</summary>
    public bool IsOn(AvrInstructionGroups instructions) =>
        ".word" != Mnemonic && RequiredGroup == (RequiredGroup & instructions);

    /// <summary>True when the ATmega328P has this instruction.</summary>
    public bool OnAtmega328P => IsOn(AvrInstructionGroups.Avr5);

    /// <summary>True when the comment is an address, which avr-objdump writes after two spaces.</summary>
    internal bool AddressComment { get; init; }

    /// <summary>The number of bytes the instruction takes, 2 or 4.</summary>
    public int Length => 2 * Words.Count;

    /// <summary>The instruction as avr-objdump writes it after the address and bytes: the mnemonic, a tab, the
    /// operands, and for some instructions a tab and a comment.</summary>
    public string Text
    {
        get
        {
            string text = 0 == Operands.Length ? Mnemonic : $"{Mnemonic}\t{Operands}";
            if (null != Comment)
            {
                text += AddressComment ? $"\t;  {Comment}" : $"\t; {Comment}";
            }
            return text;
        }
    }
}

/// <summary>
/// Disassembles AVR machine code into GNU as (avr-as) syntax, with the same mnemonics, operand formats, and comments
/// as avr-objdump. Where an opcode has several names (BRCS and BRLO, LSL and ADD), the name is the one avr-objdump
/// uses.
/// </summary>
public static class AvrDisassembler
{
    private static readonly string[] SetFlagNames = ["sec", "sez", "sen", "sev", "ses", "seh", "set", "sei"];
    private static readonly string[] ClearFlagNames = ["clc", "clz", "cln", "clv", "cls", "clh", "clt", "cli"];
    private static readonly string[] BranchIfSetNames = ["brcs", "breq", "brmi", "brvs", "brlt", "brhs", "brts", "brie"];
    // Two-register instructions by bits 11:10, in opcode groups 0x0400-0x0FFF, 0x1000-0x1FFF, and 0x2000-0x2FFF.
    private static readonly string[] Group0Names = ["", "cpc", "sbc", "add"];
    private static readonly string[] Group1Names = ["cpse", "cp", "sub", "adc"];
    private static readonly string[] Group2Names = ["and", "eor", "or", "mov"];
    private static readonly string[] MultiplyFractionalNames = ["mulsu", "fmul", "fmuls", "fmulsu"];
    private static readonly string[] BranchIfClearNames = ["brcc", "brne", "brpl", "brvc", "brge", "brhc", "brtc", "brid"];

    /// <summary>The number of words the instruction with first word <paramref name="opcode"/> takes: 2 for LDS, STS,
    /// JMP, and CALL, otherwise 1.</summary>
    public static int WordCount(ushort opcode) =>
        0x9000 == (opcode & 0xFC0F) || 0x940C == (opcode & 0xFE0C) ? 2 : 1;

    /// <summary>
    /// Disassembles the instruction at the start of <paramref name="words"/>, which is at flash byte address
    /// <paramref name="address"/>. A two-word instruction with only its first word present reads the second as 0.
    /// </summary>
    public static DisassembledInstruction Disassemble(ReadOnlySpan<ushort> words, int address)
    {
        ushort opcode = words[0];
        ushort second = 1 < words.Length ? words[1] : (ushort)0;
        return 2 == WordCount(opcode)
            ? DecodeTwoWord(opcode, second, address)
            : DecodeOneWord(opcode, address);
    }

    /// <summary>Disassembles <paramref name="program"/> from start to end, as avr-objdump -d does: each instruction
    /// starts after the one before, and data in flash is disassembled as if it were instructions.</summary>
    /// <param name="program">Flash, one word per element.</param>
    /// <param name="startAddress">The flash byte address of the first instruction (even).</param>
    /// <param name="endAddress">The flash byte address after the last instruction.</param>
    public static IEnumerable<DisassembledInstruction> DisassembleRange(ushort[] program, int startAddress, int endAddress)
    {
        int wordAddress = startAddress / 2;
        int endWord = Math.Min(endAddress / 2, program.Length);
        while (wordAddress < endWord)
        {
            var instruction = Disassemble(program.AsSpan(wordAddress, Math.Min(2, endWord - wordAddress)), 2 * wordAddress);
            yield return instruction;
            wordAddress += instruction.Words.Count;
        }
    }

    private static string Hex2(int value) => "0x" + value.ToString("x2", CultureInfo.InvariantCulture);

    private static string Hex2Upper(int value) => "0x" + value.ToString("X2", CultureInfo.InvariantCulture);

    private static string Decimal(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static DisassembledInstruction Make(int address, ushort[] words, string mnemonic, string operands = "",
        string? comment = null, int? target = null, bool addressComment = false) =>
        new(address, words, mnemonic, operands, comment, target) { AddressComment = addressComment };

    private static DisassembledInstruction NotAnInstruction(int address, ushort opcode) =>
        Make(address, [opcode], ".word", "0x" + opcode.ToString("x4", CultureInfo.InvariantCulture), "????");

    private static DisassembledInstruction DecodeTwoWord(ushort opcode, ushort second, int address)
    {
        ushort[] words = [opcode, second];
        int d = (opcode >> 4) & 0x1F;
        if (0x9000 == (opcode & 0xFC0F))
        {
            string dataAddress = "0x" + second.ToString("X4", CultureInfo.InvariantCulture);
            string comment = "0x80" + second.ToString("x4", CultureInfo.InvariantCulture);
            return 0 == (opcode & 0x0200)
                ? Make(address, words, "lds", $"r{d}, {dataAddress}", comment, addressComment: true)
                : Make(address, words, "sts", $"{dataAddress}, r{d}", comment, addressComment: true);
        }

        // JMP and CALL: a 22-bit word address.
        int k = (((opcode >> 3) & 0x3E) | (opcode & 1)) << 16 | second;
        int target = 2 * k;
        string targetText = 0 == target ? "0" : "0x" + target.ToString("x", CultureInfo.InvariantCulture);
        return Make(address, words, 0 == (opcode & 0x0002) ? "jmp" : "call", targetText, "0x" + target.ToString("x", CultureInfo.InvariantCulture),
            target, addressComment: true);
    }

    private static DisassembledInstruction DecodeOneWord(ushort opcode, int address)
    {
        ushort[] words = [opcode];
        int d5 = (opcode >> 4) & 0x1F;
        int r5 = (opcode & 0x0F) | ((opcode >> 5) & 0x10);
        int d4 = 16 + ((opcode >> 4) & 0x0F);
        int k8 = (opcode & 0x0F) | ((opcode >> 4) & 0xF0);

        switch (opcode >> 12)
        {
            case 0x0:
                switch ((opcode >> 8) & 0x0F)
                {
                    case 0x0:
                        return 0 == opcode ? Make(address, words, "nop") : NotAnInstruction(address, opcode);
                    case 0x1:
                        return Make(address, words, "movw", $"r{2 * ((opcode >> 4) & 0x0F)}, r{2 * (opcode & 0x0F)}");
                    case 0x2:
                        return Make(address, words, "muls", $"r{d4}, r{16 + (opcode & 0x0F)}");
                    case 0x3:
                    {
                        string name = MultiplyFractionalNames[((opcode >> 6) & 0x2) | ((opcode >> 3) & 0x1)];
                        return Make(address, words, name, $"r{16 + ((opcode >> 4) & 0x07)}, r{16 + (opcode & 0x07)}");
                    }
                }
                return RegisterPair(address, words, Group0Names[(opcode >> 10) & 0x3], d5, r5);
            case 0x1:
                return RegisterPair(address, words, Group1Names[(opcode >> 10) & 0x3], d5, r5);
            case 0x2:
                return RegisterPair(address, words, Group2Names[(opcode >> 10) & 0x3], d5, r5);
            case 0x3:
                return Immediate(address, words, "cpi", d4, k8);
            case 0x4:
                return Immediate(address, words, "sbci", d4, k8);
            case 0x5:
                return Immediate(address, words, "subi", d4, k8);
            case 0x6:
                return Immediate(address, words, "ori", d4, k8);
            case 0x7:
                return Immediate(address, words, "andi", d4, k8);
            case 0x8:
            case 0xA:
                return Displacement(address, words, opcode, d5);
            case 0x9:
                return Decode9(address, words, opcode, d5, r5);
            case 0xB:
            {
                int a = (opcode & 0x0F) | ((opcode >> 5) & 0x30);
                return 0 == (opcode & 0x0800)
                    ? Make(address, words, "in", $"r{d5}, {Hex2(a)}", Decimal(a))
                    : Make(address, words, "out", $"{Hex2(a)}, r{d5}", Decimal(a));
            }
            case 0xC:
            case 0xD:
            {
                int offset = (opcode & 0x07FF) - (0 != (opcode & 0x0800) ? 0x0800 : 0);
                return Relative(address, words, 0xC == opcode >> 12 ? "rjmp" : "rcall", 2 * offset);
            }
            case 0xE:
                return Immediate(address, words, "ldi", d4, k8);
            default:
                return DecodeF(address, words, opcode, d5);
        }
    }

    private static DisassembledInstruction RegisterPair(int address, ushort[] words, string name, int d, int r) =>
        Make(address, words, name, $"r{d}, r{r}");

    private static DisassembledInstruction Immediate(int address, ushort[] words, string name, int d, int k) =>
        Make(address, words, name, $"r{d}, {Hex2Upper(k)}", Decimal(k));

    private static DisassembledInstruction Relative(int address, ushort[] words, string name, int byteOffset)
    {
        string offset = (0 <= byteOffset ? "+" : "") + Decimal(byteOffset);
        int target = address + 2 + byteOffset;
        return Make(address, words, name, "." + offset.PadRight(8), "0x" + target.ToString("x", CultureInfo.InvariantCulture),
            target, addressComment: true);
    }

    /// <summary>LDD and STD with a displacement (Y+q, Z+q), and LD and ST through Y and Z without one.</summary>
    private static DisassembledInstruction Displacement(int address, ushort[] words, ushort opcode, int d)
    {
        int q = (opcode & 0x07) | ((opcode >> 7) & 0x18) | ((opcode >> 8) & 0x20);
        char pointer = 0 != (opcode & 0x0008) ? 'Y' : 'Z';
        bool store = 0 != (opcode & 0x0200);
        if (0 == q)
        {
            return store
                ? Make(address, words, "st", $"{pointer}, r{d}")
                : Make(address, words, "ld", $"r{d}, {pointer}");
        }
        string displaced = $"{pointer}+{Decimal(q)}";
        return store
            ? Make(address, words, "std", $"{displaced}, r{d}", Hex2(q))
            : Make(address, words, "ldd", $"r{d}, {displaced}", Hex2(q));
    }

    private static DisassembledInstruction Decode9(int address, ushort[] words, ushort opcode, int d, int r)
    {
        switch ((opcode >> 9) & 0x07)
        {
            case 0: // 1001 000d dddd xxxx: loads
            case 1: // 1001 001d dddd xxxx: stores
            {
                bool store = 0 != (opcode & 0x0200);
                switch (opcode & 0x0F)
                {
                    case 0x1: return PointerAccess(address, words, store, d, "Z+", 30);
                    case 0x2: return PointerAccess(address, words, store, d, "-Z", 30);
                    case 0x4 when !store: return Make(address, words, "lpm", $"r{d}, Z");
                    case 0x5 when !store: return Make(address, words, "lpm", $"r{d}, Z+", 30 == (d & 0x1E) ? "undefined" : null);
                    case 0x6 when !store: return Make(address, words, "elpm", $"r{d}, Z");
                    case 0x7 when !store:
                        return Make(address, words, "elpm", $"r{d}, Z+", 30 == (d & 0x1E) ? "undefined" : null);
                    case 0x4: return Make(address, words, "xch", $"Z, r{d}");
                    case 0x5: return Make(address, words, "las", $"Z, r{d}");
                    case 0x6: return Make(address, words, "lac", $"Z, r{d}");
                    case 0x7: return Make(address, words, "lat", $"Z, r{d}");
                    case 0x9: return PointerAccess(address, words, store, d, "Y+", 28);
                    case 0xA: return PointerAccess(address, words, store, d, "-Y", 28);
                    case 0xC: return PointerAccess(address, words, store, d, "X", -1);
                    case 0xD: return PointerAccess(address, words, store, d, "X+", 26);
                    case 0xE: return PointerAccess(address, words, store, d, "-X", 26);
                    case 0xF: return Make(address, words, store ? "push" : "pop", $"r{d}");
                }
                return NotAnInstruction(address, opcode);
            }
            case 2: // 1001 010x xxxx xxxx
                return Decode94(address, words, opcode, d);
            case 3: // ADIW, SBIW
            {
                int k = (opcode & 0x0F) | ((opcode >> 2) & 0x30);
                int pair = 24 + 2 * ((opcode >> 4) & 0x03);
                return Make(address, words, 0 == (opcode & 0x0100) ? "adiw" : "sbiw", $"r{pair}, {Hex2(k)}", Decimal(k));
            }
            case 4: // CBI, SBIC, SBI, SBIS
            case 5:
            {
                int a = (opcode >> 3) & 0x1F;
                string name = ((opcode >> 8) & 0x03) switch { 0 => "cbi", 1 => "sbic", 2 => "sbi", _ => "sbis" };
                return Make(address, words, name, $"{Hex2(a)}, {Decimal(opcode & 0x07)}", Decimal(a));
            }
            default: // MUL
                return RegisterPair(address, words, "mul", d, r);
        }
    }

    /// <summary>LD and ST through X, Y, or Z; <paramref name="pointerLow"/> is the low register of a pointer that is
    /// incremented or decremented (the result is undefined when the data register is half of it), or -1.</summary>
    private static DisassembledInstruction PointerAccess(int address, ushort[] words, bool store, int d, string pointer,
        int pointerLow)
    {
        string? comment = pointerLow == (d & 0x1E) ? "undefined" : null;
        return store
            ? Make(address, words, "st", $"{pointer}, r{d}", comment)
            : Make(address, words, "ld", $"r{d}, {pointer}", comment);
    }

    private static DisassembledInstruction Decode94(int address, ushort[] words, ushort opcode, int d)
    {
        switch (opcode & 0x0F)
        {
            case 0x0: return Make(address, words, "com", $"r{d}");
            case 0x1: return Make(address, words, "neg", $"r{d}");
            case 0x2: return Make(address, words, "swap", $"r{d}");
            case 0x3: return Make(address, words, "inc", $"r{d}");
            case 0x5: return Make(address, words, "asr", $"r{d}");
            case 0x6: return Make(address, words, "lsr", $"r{d}");
            case 0x7: return Make(address, words, "ror", $"r{d}");
            case 0xA: return Make(address, words, "dec", $"r{d}");
            case 0x8:
                if (0 == (opcode & 0x0100))
                {
                    int s = (opcode >> 4) & 0x07;
                    return Make(address, words, 0 == (opcode & 0x0080) ? SetFlagNames[s] : ClearFlagNames[s]);
                }
                return opcode switch
                {
                    0x9508 => Make(address, words, "ret"),
                    0x9518 => Make(address, words, "reti"),
                    0x9588 => Make(address, words, "sleep"),
                    0x9598 => Make(address, words, "break"),
                    0x95A8 => Make(address, words, "wdr"),
                    0x95C8 => Make(address, words, "lpm"),
                    0x95D8 => Make(address, words, "elpm"),
                    0x95E8 => Make(address, words, "spm"),
                    0x95F8 => Make(address, words, "spm", "Z+"),
                    _ => NotAnInstruction(address, opcode),
                };
            case 0x9:
                return opcode switch
                {
                    0x9409 => Make(address, words, "ijmp"),
                    0x9419 => Make(address, words, "eijmp"),
                    0x9509 => Make(address, words, "icall"),
                    0x9519 => Make(address, words, "eicall"),
                    _ => NotAnInstruction(address, opcode),
                };
            case 0xB:
                return 0 == (opcode & 0x0100)
                    ? Make(address, words, "des", Decimal((opcode >> 4) & 0x0F))
                    : NotAnInstruction(address, opcode);
        }
        return NotAnInstruction(address, opcode);
    }

    private static DisassembledInstruction DecodeF(int address, ushort[] words, ushort opcode, int d)
    {
        if (0 == (opcode & 0x0800))
        {
            // BRBS and BRBC: 1111 0xkk kkkk ksss
            int offset = ((opcode >> 3) & 0x7F) - (0 != (opcode & 0x0200) ? 0x80 : 0);
            int s = opcode & 0x07;
            string name = 0 == (opcode & 0x0400) ? BranchIfSetNames[s] : BranchIfClearNames[s];
            return Relative(address, words, name, 2 * offset);
        }
        if (0 != (opcode & 0x0008))
        {
            return NotAnInstruction(address, opcode);
        }
        string mnemonic = ((opcode >> 9) & 0x03) switch { 0 => "bld", 1 => "bst", 2 => "sbrc", _ => "sbrs" };
        return Make(address, words, mnemonic, $"r{d}, {Decimal(opcode & 0x07)}");
    }
}
