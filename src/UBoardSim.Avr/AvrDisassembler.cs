// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: AVR Instruction Set Manual (Atmel document 0856), opcodes. The text follows avr-objdump (GNU binutils)
// for the AVR, so a listing matches what avr-objdump -d prints.

using System.Globalization;

namespace UBoardSim.Avr;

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
    public AvrInstructionGroups RequiredGroup { get; init; }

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
    // The names of BRBS, BRBC, BSET, and BCLR for each SREG bit.
    private static readonly string[] BranchIfSetNames = ["brcs", "breq", "brmi", "brvs", "brlt", "brhs", "brts", "brie"];
    private static readonly string[] BranchIfClearNames = ["brcc", "brne", "brpl", "brvc", "brge", "brhc", "brtc", "brid"];
    private static readonly string[] SetFlagNames = ["sec", "sez", "sen", "sev", "ses", "seh", "set", "sei"];
    private static readonly string[] ClearFlagNames = ["clc", "clz", "cln", "clv", "cls", "clh", "clt", "cli"];

    /// <summary>The number of words the instruction with first word <paramref name="opcode"/> takes: 2 for LDS, STS,
    /// JMP, and CALL, otherwise 1.</summary>
    public static int WordCount(ushort opcode) => AvrInstructionSet.WordCount(opcode);

    /// <summary>
    /// Disassembles the instruction at the start of <paramref name="words"/>, which is at flash byte address
    /// <paramref name="address"/>. A two-word instruction with only its first word present reads the second as 0.
    /// </summary>
    public static DisassembledInstruction Disassemble(ReadOnlySpan<ushort> words, int address)
    {
        ushort opcode = words[0];
        ushort second = 1 < words.Length ? words[1] : (ushort)0;
        if (AvrInstructionSet.Decode(opcode) is not { } encoding)
        {
            return new(address, [opcode], ".word", "0x" + opcode.ToString("x4", CultureInfo.InvariantCulture), "????", null);
        }
        var (mnemonic, operands, comment, target) = Describe(encoding, opcode, second, address);
        return new(address, 2 == encoding.Words ? [opcode, second] : [opcode], mnemonic, operands, comment, target)
        {
            RequiredGroup = encoding.Group,
            AddressComment = null != target || encoding.Form is OperandForm.RdAddress or OperandForm.AddressRr,
        };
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

    /// <summary>The mnemonic, operands, comment, and target of an instruction, as avr-objdump writes them.</summary>
    private static (string Mnemonic, string Operands, string? Comment, int? Target) Describe(AvrEncoding encoding, ushort opcode,
        ushort second, int address)
    {
        string name = encoding.Mnemonic.ToLowerInvariant(), pointer = encoding.Pointer;
        int d = (opcode >> 4) & 0x1F, r = (opcode & 0x0F) | ((opcode >> 5) & 0x10);
        int high = 16 + ((opcode >> 4) & 0x0F), bit = opcode & 0x07;
        switch (encoding.Form)
        {
            case OperandForm.None:
                return (name, pointer, null, null);
            case OperandForm.RdRr:
                return (name, $"r{d}, r{r}", null, null);
            case OperandForm.Rd:
                return (name, $"r{d}", null, null);
            case OperandForm.RdHighK:
            {
                int k = (opcode & 0x0F) | ((opcode >> 4) & 0xF0);
                return (name, $"r{high}, {Hex2Upper(k)}", Decimal(k), null);
            }
            case OperandForm.RdRrEven:
                return (name, $"r{2 * ((opcode >> 4) & 0x0F)}, r{2 * (opcode & 0x0F)}", null, null);
            case OperandForm.RdRrHigh:
                return (name, $"r{high}, r{16 + (opcode & 0x0F)}", null, null);
            case OperandForm.RdRrMiddle:
                return (name, $"r{16 + ((opcode >> 4) & 0x07)}, r{16 + bit}", null, null);
            case OperandForm.WordRegisterK:
            {
                int k = (opcode & 0x0F) | ((opcode >> 2) & 0x30);
                return (name, $"r{24 + 2 * ((opcode >> 4) & 0x03)}, {Hex2(k)}", Decimal(k), null);
            }
            case OperandForm.RdBit:
                return (name, $"r{d}, {Decimal(bit)}", null, null);
            case OperandForm.IoBit:
            {
                int a = (opcode >> 3) & 0x1F;
                return (name, $"{Hex2(a)}, {Decimal(bit)}", Decimal(a), null);
            }
            case OperandForm.RdIo:
            case OperandForm.IoRr:
            {
                int a = (opcode & 0x0F) | ((opcode >> 5) & 0x30);
                return (name, OperandForm.RdIo == encoding.Form ? $"r{d}, {Hex2(a)}" : $"{Hex2(a)}, r{d}", Decimal(a), null);
            }
            case OperandForm.BitBranch:
            {
                int offset = ((opcode >> 3) & 0x7F) - (0 != (opcode & 0x0200) ? 0x80 : 0);
                return Relative("BRBS" == encoding.Mnemonic ? BranchIfSetNames[bit] : BranchIfClearNames[bit], 2 * offset, address);
            }
            case OperandForm.RelativeJump:
                return Relative(name, 2 * ((opcode & 0x07FF) - (opcode & 0x0800)), address);
            case OperandForm.LongJump:
            {
                int target = 2 * ((((opcode >> 3) & 0x3E) | (opcode & 1)) << 16 | second);
                string text = "0x" + target.ToString("x", CultureInfo.InvariantCulture);
                return (name, 0 == target ? "0" : text, text, target);
            }
            case OperandForm.SregBit:
            {
                int s = (opcode >> 4) & 0x07;
                return ("BSET" == encoding.Mnemonic ? SetFlagNames[s] : ClearFlagNames[s], "", null, null);
            }
            case OperandForm.RdAddress:
            case OperandForm.AddressRr:
            {
                string data = "0x" + second.ToString("X4", CultureInfo.InvariantCulture);
                return (name, OperandForm.RdAddress == encoding.Form ? $"r{d}, {data}" : $"{data}, r{d}",
                    "0x80" + second.ToString("x4", CultureInfo.InvariantCulture), null);
            }
            case OperandForm.Load:
            case OperandForm.LoadProgramMemory:
                return (name, $"r{d}, {pointer}", Undefined(d, pointer), null);
            case OperandForm.Store:
                return (name, $"{pointer}, r{d}", Undefined(d, pointer), null);
            case OperandForm.LoadDisplacement:
            case OperandForm.StoreDisplacement:
            {
                // avr-objdump writes a displacement of 0 as LD or ST.
                int q = (opcode & 0x07) | ((opcode >> 7) & 0x18) | ((opcode >> 8) & 0x20);
                bool store = OperandForm.StoreDisplacement == encoding.Form;
                string place = 0 == q ? pointer : $"{pointer}+{Decimal(q)}";
                return (0 == q ? name[..2] : name, store ? $"{place}, r{d}" : $"r{d}, {place}", 0 == q ? null : Hex2(q), null);
            }
            case OperandForm.ExchangeRd:
                return (name, $"Z, r{d}", null, null);
            case OperandForm.Round:
                return (name, Decimal((opcode >> 4) & 0x0F), null, null);
            default:
                throw new InvalidOperationException($"{encoding.Name} has no text.");
        }
    }

    /// <summary>"undefined" when an instruction changes a pointer that its data register is half of, or null.</summary>
    private static string? Undefined(int register, string pointer)
    {
        if (1 == pointer.Length)
        {
            return null;
        }
        int low = pointer.Contains('X') ? 26 : pointer.Contains('Y') ? 28 : 30;
        return low == (register & 0x1E) ? "undefined" : null;
    }

    private static (string, string, string?, int?) Relative(string name, int byteOffset, int address)
    {
        string offset = (0 <= byteOffset ? "+" : "") + Decimal(byteOffset);
        int target = address + 2 + byteOffset;
        return (name, "." + offset.PadRight(8), "0x" + target.ToString("x", CultureInfo.InvariantCulture), target);
    }
}
