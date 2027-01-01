// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;

namespace UBoardSim.Ucsim.Processors;

/// <summary>Plain-language description of one mnemonic for the instruction reference.</summary>
/// <param name="Name">What the instruction is called.</param>
/// <param name="Operation">What it does, in register-transfer notation (← means "is loaded with").</param>
/// <param name="Cycles">Its clock cycles, such as "1" or "1 or 3".</param>
/// <param name="Example">One use of it.</param>
/// <param name="Notes">Extra guidance; may be empty.</param>
/// <param name="Flags">For each of the processor's flags, '*' for one that the result sets or clears, '0', '1', or '-' for one that
/// stays; empty for a processor without flags.</param>
internal sealed record GnuInstructionDoc(string Name, string Operation, string Cycles, string Example, string Notes, string Flags = "")
{
    /// <summary>The fewest cycles it takes.</summary>
    public int LeastCycles => int.Parse(Cycles.Split(' ')[0], CultureInfo.InvariantCulture);
}

/// <summary>What the Help says about the GNU assembler that holds for every processor whose assembler is a
/// <see cref="GnuAssembler"/>.</summary>
internal static class GnuHelp
{
    private static readonly Dictionary<string, DirectiveEntry> CommonDirectives = new DirectiveEntry[]
    {
        new("#define", "A name for a text", "#define LED (1 << 10)", "Every later LED is replaced by (1 << 10). It is not an instruction: nothing runs."),
        new(".equ", "A name for a number", ".equ limit, 100", "Also written limit = 100. .set can change the value later."),
        new(".global", "Makes a label known outside", ".global main", "With .global main the program starts at main; without it, at the first instruction. .globl is the same."),
        new(".text", "Instructions follow", ".text", "The program's code, in flash. A program starts in .text."),
        new(".data", "Variables with values follow", ".data", "Variables in SRAM that start with a value."),
        new(".bss", "Variables without values follow", ".bss", "Variables in SRAM that start as 0. Also written .section .bss."),
        new(".section", "Another section follows", ".section .rodata", ".section .rodata holds constants, in flash, where a program can only read them. A name of your own needs flags: \"a\" constants, \"aw\" variables, \"ax\" code."),
        new(".macro", "A group of instructions with a name", ".macro name first, second=5", "To .endm. \\first is the value given, and \\@ a number that differs at each use, for labels. name 3, 7 then puts the instructions there."),
        new(".rept", "Repeats lines", ".rept 4", "The lines to .endr are assembled that many times. .irp r, a, b, c repeats them with \\r as each value."),
        new(".if", "Assembles lines on a condition", ".if limit > 10", "To .endif, with .elseif and .else. .ifdef name asks whether a symbol has a value so far. The assembler decides, not the running program."),
        new(".altmacro", "Macros in the other style", ".altmacro", "From here on a macro's values take the places of their names without \\, LOCAL top gives each use a label of its own, %2+3 is the value 5, and <a, b> is one value. .noaltmacro ends it."),
        new(".include", "Another file's lines", ".include \"macros.inc\"", "A file in the folder of the program. Save the program first."),
        new(".incbin", "Another file's bytes", ".incbin \"table.bin\"", "A picture or a table as it is in the file, in the folder of the program. .incbin \"table.bin\", 16, 64 skips 16 bytes and takes 64."),
        new(".insn", "An instruction by its parts", ".insn r 0x33, 0, 1, a0, a1, a2", "For an instruction without a name: its format (r, i, s, b, u, or j), opcode, funct3 and funct7, and operands. This one is mul. .insn 0x13 gives the whole number."),
        new(".byte", "Bytes", "count: .byte 5", "One byte for each value: table: .byte 1, 2, 3."),
        new(".word", "32-bit words", "total: .word 100000", "Four bytes for each value, the lowest first. .long and .4byte are the same."),
        new(".ascii", "Text", ".ascii \"hello\"", "The characters, one byte each."),
        new(".asciz", "Text that ends with 0", ".asciz \"hello\"", ".string is the same."),
        new(".space", "Room", "buffer: .space 16", "Sets bytes aside, in .bss for a variable. .skip and .zero are the same."),
        new(".float", "Numbers with a fraction", "ratio: .float 1.5", "Four bytes for each value, in the bits of IEEE 754. .double takes eight."),
        new(".fill", "One value many times", ".fill 10, 1, 0xFF", "How many, the bytes of each, and the value: here 10 bytes of 0xFF."),
        new(".struct", "Names for a structure's fields", ".struct 0", "Each label after it is a number: how far its field is from the structure's start. .space gives a field's size. Nothing goes in memory until .data, .text, or another section. .offset is the same."),
        new(".org", "Goes on at a place", ".org 0x100", "The place is from the start of the section, and only ahead. Zeros fill the bytes before it."),
        new(".comm", "Room by name", ".comm buffer, 16", "A label and its bytes in .bss."),
        new(".balign", "Align", ".balign 4", "Moves to a multiple of the number. Put .balign 4 before a .word that follows bytes."),
        new(".align", "Align to a power of 2", ".align 2", "The number is the power: .align 2 moves to a multiple of 4. .p2align is the same."),
        new(".end", "The program's end", ".end", "The assembler reads nothing after it. It is not needed."),
    }.ToDictionary(directive => directive.Name);

    /// <summary>The entries of these directives, which the processors have in common.</summary>
    public static IEnumerable<DirectiveEntry> Directives(params string[] names) => names.Select(name => CommonDirectives[name]);

    public static readonly ReferenceTopic Numbers = new("Numbers",
        "Decimal 100, hexadecimal 0x64, binary 0b01100100, and a character 'A'. A number that starts with 0 is octal: 010 is 8.");

    public static readonly ReferenceTopic Expressions = new("Expressions",
        "+ - * / % << >> & | ^ ~ and parentheses, worked out by the assembler. Use parentheses: + and - bind less tightly than & and |, unlike in C.");

    public static readonly ReferenceTopic LocalLabels = new("Local labels",
        "A label can be a number, such as 1:, and be used again. 1b is the nearest 1: before the line, and 1f the nearest after.");

    /// <summary>The other spellings of the directives.</summary>
    public static string OfficialDirective(string name) => name.TrimStart('.', '#').ToLowerInvariant() switch
    {
        "globl" => "global", "short" or "2byte" => "hword", "half" => "hword", "long" or "int" or "4byte" => "word", "quad" or "8byte" => "dword",
        "string" or "string8" => "asciz", "single" or "double" => "float", "rep" => "rept", "skip" or "zero" => "space", "p2align" => "align", "set" or "equiv" => "equ", "lcomm" => "comm", "offset" => "struct", "irp" or "irpc" or "endr" => "rept", "endm" or "exitm" => "macro", "ifdef" or "ifndef" or "elseif" or "else" or "endif" => "if", "pool" => "ltorg", var other => other,
    };
}

/// <summary>The instruction reference of a processor whose assembler is a <see cref="GnuAssembler"/>, for the Help tab, the Source
/// editor's tips, and the line under the List View.</summary>
public abstract class GnuReference : IInstructionReference
{
    private readonly IReadOnlyDictionary<string, GnuInstructionDoc> docs;
    private readonly IReadOnlyList<DirectiveEntry> directives;

    private protected GnuReference(IReadOnlyDictionary<string, GnuInstructionDoc> docs, IReadOnlyList<DirectiveEntry> directives)
    {
        (this.docs, this.directives) = (docs, directives);
        Instructions = docs.OrderBy(doc => doc.Key, StringComparer.Ordinal).Select(doc => new ReferenceItem(doc.Key, doc.Value.Name)).ToArray();
        Directives = directives.Select(directive => new ReferenceItem(directive.Name, directive.Title)).ToArray();
    }

    public abstract IReadOnlyList<GuideTopic> Guide { get; }

    public IReadOnlyList<ReferenceItem> Directives { get; }

    public IReadOnlyList<ReferenceItem> Instructions { get; }

    public abstract IReadOnlyList<ReferenceTopic> Syntax { get; }

    public abstract IReadOnlyList<ReferenceTopic> AddressingModes { get; }

    public virtual string FlagsTitle => "";

    public abstract string SearchHint { get; }

    /// <summary>The entry for a mnemonic as written, in either case; null for none.</summary>
    protected abstract string? KeyOf(string mnemonic);

    /// <summary>The other ways to write an instruction, or "".</summary>
    protected abstract string AliasesOf(string name);

    /// <summary>The bytes the assembler makes of an entry's example, or none.</summary>
    protected abstract byte[] Code(string example);

    protected abstract string OpcodeText(byte[] code);

    /// <summary>The flags, a letter each, in the order of <see cref="GnuInstructionDoc.Flags"/>.</summary>
    protected virtual string FlagNames => "";

    public InstructionEntry? Instruction(string mnemonic)
    {
        if (KeyOf(mnemonic) is not { } name)
        {
            return null;
        }
        var doc = docs[name];
        byte[] code = Code(doc.Example);
        var flags = doc.Flags.Select((change, i) => FlagEffect(FlagNames[i].ToString(), change)).ToArray();
        return new InstructionEntry(name, doc.Name, doc.Operation, doc.Notes, AliasesOf(name),
            [new InstructionForm("", doc.Example, OpcodeText(code), code.Length.ToString(CultureInfo.InvariantCulture), doc.Cycles)], flags);
    }

    internal static FlagEffect FlagEffect(string flag, char change)
    {
        (string symbol, string meaning) = change switch
        {
            '*' => ("↕", "set or cleared by the result"),
            '0' => ("0", "always cleared"),
            '1' => ("1", "always set"),
            _ => ("–", "not changed"),
        };
        return new FlagEffect(flag, symbol, meaning);
    }

    public DirectiveEntry? Directive(string name)
    {
        string wanted = GnuHelp.OfficialDirective(name);
        return directives.FirstOrDefault(directive => wanted == GnuHelp.OfficialDirective(directive.Name));
    }

    public string? Closest(string word) => KeyOf(word) ?? Spelling.Nearest(word.ToUpperInvariant(), docs.Keys);

    public string Describe(string mnemonic) =>
        KeyOf(mnemonic) is { } name && docs[name] is var doc ? $"{name}: {doc.Name}.  {doc.Operation}" : mnemonic.ToUpperInvariant();

    public string? Tip(string mnemonic)
    {
        if (KeyOf(mnemonic) is not { } name)
        {
            return Directive(mnemonic) is { } directive ? $"{directive.Name}: {directive.Title}\n{directive.Syntax}\n{directive.Notes}" : null;
        }
        var doc = docs[name];
        string more = 0 < doc.Flags.Length ? "The Help tab has its flags and cycles." : "The Help tab has its cycles.";
        return string.Join("\n", new[] { $"{name}: {doc.Name}", doc.Operation, doc.Notes, doc.Example, more }.Where(line => 0 < line.Length));
    }

    /// <summary>The label an example goes to or names, for which <see cref="Code"/> needs a definition; null for none.</summary>
    private protected static string? LabelOf(string example)
    {
        string label = example.Split(' ', ',')[^1].TrimStart('=');
        return 1 < label.Length && example != label && label.All(char.IsAsciiLetterLower) ? label : null;
    }
}
