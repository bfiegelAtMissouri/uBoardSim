// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Text;
using UBoardSim.Avr;
using UBoardSim.RiscV;

namespace UBoardSim.Ucsim.Processors;

/// <summary>The part of memory a line's bytes are in: the program and constants in flash (<see cref="Text"/> and
/// <see cref="ReadOnly"/>), and variables in SRAM with values (<see cref="Data"/>) and without (<see cref="Bss"/>).</summary>
public enum RiscVSection { Text, ReadOnly, Data, Bss }

/// <summary>One source line of the listing: its line number, the address of its first byte, its bytes, and its
/// text.</summary>
public sealed record RiscVListingLine(int Line, int Address, byte[] Bytes, string Source, RiscVSection Section);

/// <summary>A label outside .text: its address and the bytes up to the next one.</summary>
public sealed record RiscVVariable(string Name, int Address, int Size, RiscVSection Section);

/// <summary>Where the sections start and how large they can be.</summary>
public sealed record RiscVMemoryLayout(int TextStart, int TextEnd, int ReadOnlyStart, int ReadOnlyEnd, int DataStart, int DataEnd);

/// <summary>The result of <see cref="RiscVAssembler.Assemble"/>.</summary>
public sealed class RiscVAssemblyResult
{
    /// <summary>The program's bytes with their addresses, by address: .text, .rodata, and .data's values.</summary>
    public required IReadOnlyList<IntelHexBlock> Blocks { get; init; }

    /// <summary>The errors and warnings, by line.</summary>
    public required IReadOnlyList<AssemblerMessage> Messages { get; init; }

    /// <summary>One entry for each source line, including blank and comment lines (with no bytes).</summary>
    public required IReadOnlyList<RiscVListingLine> Listing { get; init; }

    /// <summary>Labels and .equ/.set symbols with their values.</summary>
    public required IReadOnlyDictionary<string, long> Symbols { get; init; }

    /// <summary>The labels in .rodata, .data, and .bss, by address.</summary>
    public required IReadOnlyList<RiscVVariable> Variables { get; init; }

    /// <summary>Whether the program has a global main (or app_main), at <see cref="Start"/>.</summary>
    public required bool HasMain { get; init; }

    /// <summary>The address the program starts at: main, or the first instruction.</summary>
    public required int Start { get; init; }

    /// <summary>The end of .bss (or of .data, without one).</summary>
    public required int VariablesEnd { get; init; }

    public bool Succeeded => Messages.All(message => message.IsWarning);
}

/// <summary>
/// Assembles RISC-V assembly for the ESP32-C3's RV32IMC core in GNU as syntax, the syntax of riscv32-esp-elf-gcc and
/// ESP-IDF, in one source file. The bytes are those riscv32-esp-elf-as and ld give with -mno-relax: 16-bit instructions
/// wherever one fits, a jump around a branch whose target is out of its reach, and AUIPC with a second instruction for
/// an address (LA, CALL, and a load or store of a label).
/// </summary>
public static class RiscVAssembler
{
    /// <summary>One statement: a source line can hold several, separated by ';'.</summary>
    private sealed record Statement(int Line, string Text);

    private sealed class Section(int start, int end)
    {
        public readonly int Start = start;
        public readonly int End = end;
        public readonly List<byte> Bytes = [];
        public long Location = start;
        public long Alignment = 1;
    }

    private sealed class Assembly(RiscVMemoryLayout layout, List<Statement> statements)
    {
        public readonly RiscVMemoryLayout Layout = layout;
        public readonly List<Statement> Statements = statements;

        /// <summary>The symbols as the pass before left them, and with this pass's definitions so far.</summary>
        public readonly Dictionary<string, long> Symbols = new(StringComparer.Ordinal);

        /// <summary>The symbols whose values are addresses: the labels, and what .equ makes of them.</summary>
        public readonly HashSet<string> Addresses = new(StringComparer.Ordinal);

        /// <summary>The symbols this pass has come to.</summary>
        public readonly HashSet<string> Defined = new(StringComparer.Ordinal);
        public readonly HashSet<string> Globals = new(StringComparer.Ordinal);
        public readonly Dictionary<string, (RiscVSection Section, int Line)> Labels = new(StringComparer.Ordinal);
        public readonly Dictionary<string, long> CommonSize = new(StringComparer.Ordinal);

        /// <summary>The addresses of each numeric local label, in source order, from the pass before and from this
        /// one.</summary>
        public Dictionary<int, List<(int Statement, long Address)>> LocalLabels = [];
        public Dictionary<int, List<(int Statement, long Address)>> LocalLabelsNow = [];

        /// <summary>The length each jump and branch to a label had in the pass before, and whether it may only grow from
        /// there, which ends lengths that go on changing one another.</summary>
        public readonly Dictionary<int, int> JumpLength = [];
        public bool OnlyGrows;

        /// <summary>The label each %pcrel_hi stands at, with the address it is for.</summary>
        public Dictionary<long, long> UpperParts = [];
        public Dictionary<long, long> UpperPartsNow = [];

        public readonly List<AssemblerMessage> Messages = [];
        public readonly Dictionary<int, List<byte>> LineBytes = [];
        public readonly Dictionary<int, (int Address, RiscVSection Section)> LinePlace = [];
        public Section[] Sections = [];
        public RiscVSection Current;
        public long BssStart = layout.DataStart;

        /// <summary>Whether this is the pass that reports errors and keeps the bytes, once the addresses are
        /// settled.</summary>
        public bool Last;
        public bool Changed;
        public bool Compresses = true;
        public readonly Stack<bool> SavedOptions = new();
        public int StatementIndex;
        public int Line;
        public bool Ended;

        public Section Here => Sections[(int)Current];
        public long Location => Here.Location;

        public void Set(string name, long value, bool isAddress)
        {
            Changed |= !Symbols.TryGetValue(name, out long before) || before != value;
            Symbols[name] = value;
            Defined.Add(name);
            if (isAddress)
            {
                Addresses.Add(name);
            }
            else
            {
                Addresses.Remove(name);
            }
        }
    }

    private const int MostPasses = 60;

    public static RiscVAssemblyResult Assemble(string source, RiscVMemoryLayout layout)
    {
        string[] sourceLines = source.Replace("\r\n", "\n").Split('\n');
        var messages = new List<AssemblerMessage>();
        string[] lines = RiscVPreprocessor.Process(sourceLines, (line, text) => messages.Add(new AssemblerMessage(line, false, text)));
        var assembly = new Assembly(layout, SplitStatements(lines));
        // Each pass knows the addresses of the one before, until they stay the same.
        for (int pass = 0; MostPasses > pass; ++pass)
        {
            assembly.OnlyGrows = MostPasses / 2 < pass;
            RunPass(assembly);
            if (!assembly.Changed)
            {
                break;
            }
        }
        assembly.Last = true;
        RunPass(assembly);
        messages.AddRange(assembly.Messages);
        bool succeeded = 0 == messages.Count;

        string? main = new[] { "main", "app_main" }.FirstOrDefault(assembly.Labels.ContainsKey);
        bool hasMain = null != main && assembly.Globals.Contains(main);
        if (null != main && !hasMain)
        {
            messages.Add(new AssemblerMessage(assembly.Labels[main].Line, true, $"{main} is not .global, so the program starts at its first instruction: add .global {main}"));
        }
        var text = assembly.Sections[(int)RiscVSection.Text];
        var listing = new List<RiscVListingLine>();
        for (int i = 0; sourceLines.Length > i; ++i)
        {
            var (address, section) = assembly.LinePlace.GetValueOrDefault(i + 1);
            byte[] bytes = assembly.LineBytes.TryGetValue(i + 1, out var list) ? [.. list] : [];
            listing.Add(new RiscVListingLine(i + 1, address, bytes, sourceLines[i], section));
        }
        return new RiscVAssemblyResult
        {
            Blocks = !succeeded ? [] : new[] { RiscVSection.ReadOnly, RiscVSection.Data, RiscVSection.Text }
                .Select(section => assembly.Sections[(int)section]).Where(section => 0 < section.Bytes.Count)
                .Select(section => new IntelHexBlock(section.Start, [.. section.Bytes])).ToArray(),
            Messages = messages.Distinct().OrderBy(message => message.LineNumber).ToArray(),
            Listing = listing,
            Symbols = assembly.Symbols,
            Variables = VariablesOf(assembly),
            HasMain = hasMain,
            Start = hasMain ? (int)assembly.Symbols[main!] : text.Start,
            VariablesEnd = (int)assembly.Sections[(int)RiscVSection.Bss].Location,
        };
    }

    private static List<RiscVVariable> VariablesOf(Assembly assembly)
    {
        var labels = assembly.Labels.Where(label => RiscVSection.Text != label.Value.Section && assembly.Symbols.ContainsKey(label.Key))
            .Select(label => (Name: label.Key, Address: assembly.Symbols[label.Key], label.Value.Section)).OrderBy(label => label.Address).ToList();
        return labels.Select(label =>
        {
            long end = assembly.CommonSize.TryGetValue(label.Name, out long size) ? label.Address + size
                : labels.Where(other => label.Section == other.Section && label.Address < other.Address).Select(other => other.Address)
                    .Append(assembly.Sections[(int)label.Section].Location).Min();
            return new RiscVVariable(label.Name, (int)label.Address, (int)(end - label.Address), label.Section);
        }).ToList();
    }

    /// <summary>Removes '#' comments and splits each line into statements at ';', outside strings and character
    /// constants.</summary>
    private static List<Statement> SplitStatements(string[] lines)
    {
        var statements = new List<Statement>();
        for (int index = 0; lines.Length > index; ++index)
        {
            string line = lines[index];
            int start = 0, i = 0;
            while (line.Length > i && '#' != line[i])
            {
                if ('"' == line[i] || '\'' == line[i])
                {
                    i = RiscVPreprocessor.QuotedEnd(line, i);
                    continue;
                }
                if (';' == line[i])
                {
                    statements.Add(new Statement(index + 1, line[start..i]));
                    start = i + 1;
                }
                ++i;
            }
            statements.Add(new Statement(index + 1, line[start..i]));
        }
        return statements;
    }

    private static void RunPass(Assembly assembly)
    {
        var layout = assembly.Layout;
        assembly.Sections =
        [
            new Section(layout.TextStart, layout.TextEnd) { Alignment = 2 }, new Section(layout.ReadOnlyStart, layout.ReadOnlyEnd),
            new Section(layout.DataStart, layout.DataEnd), new Section((int)assembly.BssStart, layout.DataEnd),
        ];
        assembly.Current = RiscVSection.Text;
        assembly.Ended = false;
        assembly.Changed = false;
        assembly.Compresses = true;
        assembly.SavedOptions.Clear();
        assembly.Defined.Clear();
        assembly.Labels.Clear();
        assembly.LocalLabels = assembly.LocalLabelsNow;
        assembly.LocalLabelsNow = [];
        assembly.UpperParts = assembly.UpperPartsNow;
        assembly.UpperPartsNow = [];
        for (int i = 0; assembly.Statements.Count > i && !assembly.Ended; ++i)
        {
            var statement = assembly.Statements[i];
            assembly.StatementIndex = i;
            assembly.Line = statement.Line;
            assembly.LinePlace.TryAdd(statement.Line, default);
            if (0 == i || assembly.Statements[i - 1].Line != statement.Line)
            {
                assembly.LinePlace[statement.Line] = ((int)assembly.Location, assembly.Current);
            }
            try
            {
                AssembleStatement(assembly, statement.Text.Trim());
            }
            catch (AssemblerException exception) when (!assembly.Last)
            {
                _ = exception; // the last pass reports it
            }
            catch (AssemblerException exception)
            {
                assembly.Messages.Add(new AssemblerMessage(statement.Line, false, exception.Message));
            }
        }
        foreach (var (number, places) in assembly.LocalLabelsNow)
        {
            assembly.Changed |= !assembly.LocalLabels.TryGetValue(number, out var before) || !before.SequenceEqual(places);
        }
        long bss = Aligned(assembly.Sections[(int)RiscVSection.Data].Location, Math.Max(4, assembly.Sections[(int)RiscVSection.Bss].Alignment));
        assembly.Changed |= bss != assembly.BssStart;
        assembly.BssStart = bss;
    }

    private static long Aligned(long address, long alignment) => (address + alignment - 1) / alignment * alignment;

    private static void AssembleStatement(Assembly assembly, string text)
    {
        while (LabelLength(text) is > 0 and int length)
        {
            DefineLabel(assembly, text[..length].Trim());
            text = text[(length + 1)..].Trim();
        }
        if (0 == text.Length)
        {
            return;
        }
        int equals = AssignmentEquals(text);
        if (0 < equals)
        {
            DefineSymbol(assembly, text[..equals].Trim(), text[(equals + 1)..], redefine: true);
            return;
        }
        int split = 0;
        while (text.Length > split && !char.IsWhiteSpace(text[split]))
        {
            ++split;
        }
        string word = text[..split].ToLowerInvariant(), operands = text[split..].Trim();
        if (word.StartsWith('.'))
        {
            Directive(assembly, word, operands);
        }
        else
        {
            Instruction(assembly, word, operands);
        }
    }

    /// <summary>The length of a label name at the start of <paramref name="text"/> followed by ':', or 0.</summary>
    internal static int LabelLength(string text)
    {
        int i = 0;
        if (0 < text.Length && char.IsAsciiDigit(text[0]))
        {
            while (text.Length > i && char.IsAsciiDigit(text[i]))
            {
                ++i;
            }
        }
        else if (0 < text.Length && ExpressionEvaluator.IsSymbolStart(text[0]))
        {
            while (text.Length > i && ExpressionEvaluator.IsSymbolChar(text[i]))
            {
                ++i;
            }
        }
        int nameEnd = i;
        while (text.Length > i && ' ' == text[i])
        {
            ++i;
        }
        return 0 < nameEnd && text.Length > i && ':' == text[i] ? i : 0;
    }

    /// <summary>The position of '=' in "name = expression", or 0 if the statement is not an assignment.</summary>
    internal static int AssignmentEquals(string text)
    {
        int i = 0;
        if (0 == text.Length || !ExpressionEvaluator.IsSymbolStart(text[0]))
        {
            return 0;
        }
        while (text.Length > i && ExpressionEvaluator.IsSymbolChar(text[i]))
        {
            ++i;
        }
        while (text.Length > i && char.IsWhiteSpace(text[i]))
        {
            ++i;
        }
        return text.Length > i && '=' == text[i] && (text.Length <= i + 1 || '=' != text[i + 1]) ? i : 0;
    }

    private static void DefineLabel(Assembly assembly, string name)
    {
        if (char.IsAsciiDigit(name[0]))
        {
            int number = int.Parse(name, CultureInfo.InvariantCulture);
            if (!assembly.LocalLabelsNow.TryGetValue(number, out var list))
            {
                assembly.LocalLabelsNow[number] = list = [];
            }
            list.Add((assembly.StatementIndex, assembly.Location));
            return;
        }
        if (assembly.Labels.TryGetValue(name, out var place))
        {
            throw new AssemblerException($"symbol \"{name}\" is already defined, on line {place.Line}");
        }
        if (assembly.Defined.Contains(name))
        {
            throw new AssemblerException($"symbol \"{name}\" is already defined");
        }
        assembly.Labels[name] = (assembly.Current, assembly.Line);
        assembly.Set(name, assembly.Location, isAddress: true);
    }

    private static void RequireSymbolName(string name)
    {
        if (0 == name.Length || !ExpressionEvaluator.IsSymbolStart(name[0]) || name.Any(c => !ExpressionEvaluator.IsSymbolChar(c)))
        {
            throw new AssemblerException($"\"{name}\" is not a valid symbol name");
        }
    }

    private static void DefineSymbol(Assembly assembly, string name, string expression, bool redefine)
    {
        RequireSymbolName(name);
        if (assembly.Labels.ContainsKey(name))
        {
            throw new AssemblerException($"symbol \"{name}\" is already defined as a label");
        }
        if (!redefine && assembly.Defined.Contains(name))
        {
            throw new AssemblerException($"symbol \"{name}\" is already defined");
        }
        var (value, isAddress, _) = Evaluate(assembly, expression);
        assembly.Set(name, value, isAddress);
    }

    // ------------------------------------------------------------------ expressions

    /// <summary>An expression's value, whether it is an address (it moves with the program), and whether it uses only
    /// symbols the program has already come to.</summary>
    private static (long Value, bool IsAddress, bool Known) Evaluate(Assembly assembly, string expression)
    {
        const long Moved = 0x10_0000;
        bool usesAddress = false, known = true;
        string? undefined = null;
        long Run(long move)
        {
            var evaluator = new ExpressionEvaluator(name =>
            {
                known &= assembly.Defined.Contains(name);
                if (!assembly.Symbols.TryGetValue(name, out long value))
                {
                    undefined ??= name;
                    return null;
                }
                bool address = assembly.Addresses.Contains(name);
                usesAddress |= address;
                return address ? value + move : value;
            }, (number, forward) =>
            {
                usesAddress = true;
                known &= !forward;
                long? address = LocalLabel(assembly, number, forward);
                if (null == address)
                {
                    undefined ??= $"{number}{(forward ? 'f' : 'b')}";
                }
                return address + move;
            }, assembly.Location + move);
            return evaluator.Evaluate(expression);
        }
        long value = Run(0);
        if (null != undefined)
        {
            throw new AssemblerException(Undefined(undefined));
        }
        usesAddress |= expression.Contains('.');
        return (value, usesAddress && value != Run(Moved), known);
    }

    private static string Undefined(string name)
    {
        if (null != RegisterNumber(name))
        {
            return $"\"{name}\" is a register, where a number or a label goes";
        }
        if (Esp32C3Names.Files.FirstOrDefault(file => HeaderDefines(file, name)) is { } header)
        {
            return $"{name} is not defined: put #include \"{header}\" at the top of the program";
        }
        return $"\"{name}\" is not defined";
    }

    private static bool HeaderDefines(string file, string name) => Esp32C3Names.Header(file)!.Any(definition =>
        definition.StartsWith(name, StringComparison.Ordinal) && (definition.Length == name.Length || definition[name.Length] is ' ' or '('));

    private static long? LocalLabel(Assembly assembly, int number, bool forward)
    {
        if (forward)
        {
            return assembly.LocalLabels.TryGetValue(number, out var before)
                ? before.Where(label => assembly.StatementIndex < label.Statement).Select(label => (long?)label.Address).FirstOrDefault() : null;
        }
        return assembly.LocalLabelsNow.TryGetValue(number, out var now) ? now[^1].Address : null;
    }

    private static long Value(Assembly assembly, string expression) => Evaluate(assembly, expression).Value;

    /// <summary>A constant that decides a size or an instruction's length, so it cannot use what comes later.</summary>
    private static long Constant(Assembly assembly, string expression, string hint = "")
    {
        var (value, isAddress, known) = Evaluate(assembly, expression);
        if (isAddress)
        {
            throw new AssemblerException($"\"{expression.Trim()}\" is an address, where a constant goes{hint}");
        }
        if (!known)
        {
            throw new AssemblerException($"\"{expression.Trim()}\" must use only symbols defined above it");
        }
        return value;
    }

    /// <summary>Splits operands at commas that are outside parentheses, strings, and character constants.</summary>
    private static List<string> SplitOperands(string operands)
    {
        var result = new List<string>();
        if (0 == operands.Trim().Length)
        {
            return result;
        }
        int depth = 0, start = 0;
        for (int i = 0; operands.Length > i;)
        {
            char c = operands[i];
            if ('"' == c || '\'' == c)
            {
                i = RiscVPreprocessor.QuotedEnd(operands, i);
                continue;
            }
            depth += '(' == c ? 1 : ')' == c ? -1 : 0;
            if (',' == c && 0 == depth)
            {
                result.Add(operands[start..i].Trim());
                start = i + 1;
            }
            ++i;
        }
        result.Add(operands[start..].Trim());
        return result;
    }

    // ------------------------------------------------------------------ bytes

    private static void Emit(Assembly assembly, long value, int count)
    {
        var section = assembly.Here;
        if (section.End < section.Location + count - 1)
        {
            throw new AssemblerException(RiscVSection.Text == assembly.Current || RiscVSection.ReadOnly == assembly.Current
                ? "the program is larger than the part of the flash uCSim maps for it" : "the variables are larger than SRAM");
        }
        if (RiscVSection.Bss == assembly.Current)
        {
            if (0 != value)
            {
                throw new AssemblerException("a variable in .bss has no value: use .space for its size, or .data for a variable with a value");
            }
        }
        else if (assembly.Last)
        {
            if (!assembly.LineBytes.TryGetValue(assembly.Line, out var line))
            {
                assembly.LineBytes[assembly.Line] = line = [];
            }
            for (int k = 0; count > k; ++k)
            {
                byte part = (byte)(value >> (8 * k));
                section.Bytes.Add(part);
                line.Add(part);
            }
        }
        section.Location += count;
    }

    private static void Fill(Assembly assembly, long count, long value, string directive)
    {
        if (0 > count)
        {
            throw new AssemblerException($"{directive} size cannot be negative");
        }
        if (assembly.Here.End < assembly.Location + count - 1)
        {
            throw new AssemblerException($"{directive} {count} is larger than the memory left");
        }
        if (RiscVSection.Bss == assembly.Current && 0 == value)
        {
            assembly.Here.Location += count;
            return;
        }
        for (long i = 0; count > i; ++i)
        {
            Emit(assembly, value & 0xFF, 1);
        }
    }

    // ------------------------------------------------------------------ directives

    /// <summary>What carries nothing into the program: the linker's and the debugger's information.</summary>
    private static readonly HashSet<string> WithoutEffect =
        [".extern", ".type", ".size", ".file", ".ident", ".loc", ".attribute", ".local", ".weak", ".hidden", ".cfi_startproc",
        ".cfi_endproc", ".cfi_def_cfa_offset", ".cfi_offset", ".cfi_restore", ".cfi_sections"];

    private static void Directive(Assembly assembly, string directive, string operands)
    {
        var args = SplitOperands(operands);
        switch (directive)
        {
            case ".byte":
                Numbers(assembly, args, 1, "byte");
                break;
            case ".half":
            case ".short":
            case ".hword":
            case ".2byte":
                Numbers(assembly, args, 2, "halfword");
                break;
            case ".word":
            case ".long":
            case ".int":
            case ".4byte":
                Numbers(assembly, args, 4, "word");
                break;
            case ".dword":
            case ".quad":
            case ".8byte":
                Numbers(assembly, args, 8, "doubleword");
                break;
            case ".ascii":
            case ".asciz":
            case ".string":
                foreach (string arg in args)
                {
                    foreach (int c in ParseString(arg))
                    {
                        Emit(assembly, c, 1);
                    }
                    if (".ascii" != directive)
                    {
                        Emit(assembly, 0, 1);
                    }
                }
                break;
            case ".space":
            case ".skip":
            case ".zero":
                if (args.Count is < 1 or > 2)
                {
                    throw new AssemblerException($"{directive} takes a size and an optional fill value");
                }
                Fill(assembly, Constant(assembly, args[0]), 2 == args.Count ? Value(assembly, args[1]) : 0, directive);
                break;
            case ".align":
            case ".p2align":
            case ".balign":
                Align(assembly, directive, args);
                break;
            case ".equ":
            case ".set":
            case ".equiv":
                if (2 != args.Count)
                {
                    throw new AssemblerException($"{directive} takes a symbol and a value: {directive} name, value");
                }
                DefineSymbol(assembly, args[0], args[1], redefine: ".equiv" != directive);
                break;
            case ".text":
            case ".data":
            case ".bss":
                assembly.Current = ".text" == directive ? RiscVSection.Text : ".data" == directive ? RiscVSection.Data : RiscVSection.Bss;
                break;
            case ".section":
            {
                string name = 0 < args.Count ? args[0].Trim('"') : "";
                assembly.Current = SectionNamed(name) ?? throw new AssemblerException($"section {name} is not supported: use .text, .rodata, .data, or .bss");
                break;
            }
            case ".comm":
            case ".lcomm":
                Common(assembly, directive, args);
                break;
            case ".global":
            case ".globl":
                foreach (string name in args)
                {
                    assembly.Globals.Add(name);
                }
                break;
            case ".option":
                Option(assembly, operands);
                break;
            case ".end":
                assembly.Ended = true;
                break;
            case ".include":
                throw new AssemblerException(".include is not supported; put everything in one source file");
            case ".macro":
                throw new AssemblerException(".macro is not supported; use #define, or a subroutine");
            default:
                if (!WithoutEffect.Contains(directive))
                {
                    throw new AssemblerException($"unknown directive {directive}");
                }
                break;
        }
    }

    private static RiscVSection? SectionNamed(string name)
    {
        foreach (var (prefix, section) in new[]
        {
            (".text", RiscVSection.Text), (".rodata", RiscVSection.ReadOnly), (".srodata", RiscVSection.ReadOnly), (".data", RiscVSection.Data),
            (".sdata", RiscVSection.Data), (".bss", RiscVSection.Bss), (".sbss", RiscVSection.Bss),
        })
        {
            if (prefix == name || name.StartsWith(prefix + ".", StringComparison.Ordinal))
            {
                return section;
            }
        }
        return null;
    }

    private static void Numbers(Assembly assembly, List<string> args, int size, string what)
    {
        if (0 == args.Count)
        {
            throw new AssemblerException($"a {what} needs a value");
        }
        foreach (string arg in args)
        {
            long value;
            try
            {
                value = Value(assembly, arg);
            }
            catch (AssemblerException) when (!assembly.Last)
            {
                value = 0; // a label further down, which the next pass knows
            }
            if (8 > size && (-(1L << (8 * size - 1)) > value || (1L << (8 * size)) <= value))
            {
                throw new AssemblerException($"{what} value {value} is out of range ({-(1L << (8 * size - 1))} to {(1L << (8 * size)) - 1})");
            }
            Emit(assembly, value, size);
        }
    }

    private static void Align(Assembly assembly, string directive, List<string> args)
    {
        long amount = Constant(assembly, 0 < args.Count ? args[0] : "");
        long boundary = ".balign" == directive ? amount : 0 <= amount && 16 > amount ? 1L << (int)amount : 0;
        if (0 >= boundary || 0 != (boundary & (boundary - 1)))
        {
            throw new AssemblerException($"{directive} needs a power of 2");
        }
        assembly.Here.Alignment = Math.Max(assembly.Here.Alignment, boundary);
        long count = Aligned(assembly.Location, boundary) - assembly.Location;
        if (1 < args.Count && 0 < args[1].Length)
        {
            Fill(assembly, count, Value(assembly, args[1]), directive);
            return;
        }
        if (RiscVSection.Text != assembly.Current)
        {
            Fill(assembly, count, 0, directive);
            return;
        }
        // Instructions that do nothing, as GNU as fills code.
        if (0 != (count & 1))
        {
            Emit(assembly, 0, 1);
        }
        if (0 != (count & 2))
        {
            Emit(assembly, 0x0001, 2);
        }
        for (long left = count >> 2; 0 < left; --left)
        {
            Emit(assembly, 0x0000_0013, 4);
        }
    }

    private static void Common(Assembly assembly, string directive, List<string> args)
    {
        if (args.Count is < 2 or > 3)
        {
            throw new AssemblerException($"{directive} takes a name and a size: {directive} name, size");
        }
        RequireSymbolName(args[0]);
        long size = Constant(assembly, args[1]), alignment = 3 == args.Count ? Constant(assembly, args[2]) : 4;
        if (0 >= alignment || 0 != (alignment & (alignment - 1)))
        {
            throw new AssemblerException($"{directive} needs a power of 2 for its alignment");
        }
        var current = assembly.Current;
        assembly.Current = RiscVSection.Bss;
        try
        {
            assembly.Here.Alignment = Math.Max(assembly.Here.Alignment, alignment);
            Fill(assembly, Aligned(assembly.Location, alignment) - assembly.Location, 0, directive);
            DefineLabel(assembly, args[0]);
            assembly.CommonSize[args[0]] = size;
            Fill(assembly, size, 0, directive);
        }
        finally
        {
            assembly.Current = current;
        }
    }

    private static void Option(Assembly assembly, string option)
    {
        switch (option.Trim().ToLowerInvariant())
        {
            case "rvc":
                assembly.Compresses = true;
                break;
            case "norvc":
                assembly.Compresses = false;
                break;
            case "push":
                assembly.SavedOptions.Push(assembly.Compresses);
                break;
            case "pop":
                if (0 == assembly.SavedOptions.Count)
                {
                    throw new AssemblerException(".option pop with no .option push");
                }
                assembly.Compresses = assembly.SavedOptions.Pop();
                break;
            case "relax":
            case "norelax":
            case "nopic":
                break;
            default:
                throw new AssemblerException($".option {option} is not supported: use rvc, norvc, push, or pop");
        }
    }

    private static List<int> ParseString(string text)
    {
        if (2 > text.Length || '"' != text[0] || '"' != text[^1])
        {
            throw new AssemblerException("expected a string in double quotes");
        }
        // The file's characters are UTF-8, as the GNU tools read it.
        var result = new List<int>();
        for (int i = 1; text.Length - 1 > i;)
        {
            if (0x80 <= text[i])
            {
                int length = char.IsSurrogatePair(text, i) ? 2 : 1;
                result.AddRange(Encoding.UTF8.GetBytes(text.Substring(i, length)).Select(value => (int)value));
                i += length;
                continue;
            }
            result.Add(ExpressionEvaluator.ReadCharacter(ref i, text));
        }
        return result;
    }

    // ------------------------------------------------------------------ operands

    private static readonly Dictionary<string, int> RegisterNumbers = Enumerable.Range(0, 32)
        .SelectMany(n => new[] { (Name: RiscVDisassembler.RegisterName(n), Number: n), (Name: $"x{n}", Number: n) }).Append((Name: "fp", Number: 8))
        .ToDictionary(register => register.Name, register => register.Number, StringComparer.Ordinal);

    private static readonly Dictionary<string, int> CsrNumbers = Enumerable.Range(0, 0x1000)
        .Select(n => (Name: RiscVDisassembler.CsrName(n), Number: n)).Where(csr => !csr.Name.StartsWith("0x", StringComparison.Ordinal))
        .ToDictionary(csr => csr.Name, csr => csr.Number, StringComparer.Ordinal);

    /// <summary>The number of a register by its name (a0, or x10), or null.</summary>
    internal static int? RegisterNumber(string name) => RegisterNumbers.TryGetValue(name, out int number) ? number : null;

    /// <summary>The number of a CSR by its name (mstatus), or null.</summary>
    internal static int? CsrNumber(string name) => CsrNumbers.TryGetValue(name, out int number) ? number : null;

    private static int Register(string operand)
    {
        if (RegisterNumber(operand) is int number)
        {
            return number;
        }
        if (RegisterNumber(operand.ToLowerInvariant()) is not null)
        {
            throw new AssemblerException($"\"{operand}\" is not a register: the registers' names are in lower case, {operand.ToLowerInvariant()}");
        }
        if (0 < operand.Length && (char.IsAsciiDigit(operand[0]) || '-' == operand[0]))
        {
            throw new AssemblerException($"\"{operand}\" is a number, where a register goes: li puts a number in a register");
        }
        throw new AssemblerException(0 == operand.Length ? "a register is missing"
            : $"\"{operand}\" is not a register: the registers are zero, ra, sp, gp, tp, t0 to t6, s0 to s11, and a0 to a7 (x0 to x31)");
    }

    private static int Csr(Assembly assembly, string operand)
    {
        if (CsrNumbers.TryGetValue(operand, out int number))
        {
            return number;
        }
        if (0 < operand.Length && ExpressionEvaluator.IsSymbolStart(operand[0]) && !assembly.Symbols.ContainsKey(operand))
        {
            throw new AssemblerException($"\"{operand}\" is not a control and status register (such as mstatus or mcause)");
        }
        long value = Constant(assembly, operand);
        if (0 > value || 0xFFF < value)
        {
            throw new AssemblerException($"the control and status registers are 0 to 0xFFF, not {value}");
        }
        return (int)value;
    }

    /// <summary>%name(expression), or null if the operand is not written so.</summary>
    private static (string Function, string Expression)? Relocation(string operand)
    {
        if (!operand.StartsWith('%'))
        {
            return null;
        }
        int open = operand.IndexOf('(');
        if (0 > open || !operand.EndsWith(')'))
        {
            throw new AssemblerException($"\"{operand}\" is not complete: write it as %lo(name)");
        }
        return (operand[1..open].Trim(), operand[(open + 1)..^1]);
    }

    /// <summary>The upper 20 bits that, with <see cref="Lower"/> added, make <paramref name="value"/>.</summary>
    private static long Upper(long value) => value + 0x800 >> 12 & 0xFFFFF;

    /// <summary>The lower 12 bits as an immediate has them, -2048 to 2047.</summary>
    private static long Lower(long value) => (int)((uint)value << 20) >> 20;

    /// <summary>A 12-bit immediate: a constant, or %lo or %pcrel_lo of a label. Whether a 16-bit instruction can hold it is
    /// as GNU as decides: not when it stands for a relocation, or is written as a large unsigned number.</summary>
    private static (long Value, bool Compressible) Immediate(Assembly assembly, string operand, string mnemonic)
    {
        if (Relocation(operand) is var (function, expression))
        {
            switch (function)
            {
                case "lo" or "pcrel_lo" when !assembly.Last:
                    return (0, false); // the label can be further down, where only the last pass surely knows it
                case "lo":
                    return (Lower(Value(assembly, expression)), false);
                case "pcrel_lo":
                {
                    long at = Value(assembly, expression);
                    if (!assembly.UpperParts.TryGetValue(at, out long target) && !assembly.UpperPartsNow.TryGetValue(at, out target))
                    {
                        throw new AssemblerException($"%pcrel_lo takes the label of an auipc with %pcrel_hi, which \"{expression}\" is not");
                    }
                    return (Lower(target - at), false);
                }
                default:
                    throw new AssemblerException($"%{function} does not go here: use %lo or %pcrel_lo");
            }
        }
        long value = Constant(assembly, operand, ": use la for an address, or %lo(name)");
        bool compressible = -2048 <= value && 2047 >= value;
        // 0xFFFFF800 to 0xFFFFFFFF are the 32-bit forms of -2048 to -1.
        if (0xFFFF_F800 <= value && 0xFFFF_FFFF >= value)
        {
            value -= 0x1_0000_0000;
        }
        if (-2048 > value || 2047 < value)
        {
            throw new AssemblerException($"{mnemonic}'s immediate {value} is out of range (-2048 to 2047): put it in a register with li");
        }
        return (value, compressible);
    }

    /// <summary>offset(register), (register), or null for another operand.</summary>
    private static (string Offset, int Register)? Indirect(string operand)
    {
        if (!operand.EndsWith(')'))
        {
            return null;
        }
        int depth = 0, open = operand.Length - 1;
        for (; 0 <= open; --open)
        {
            depth += ')' == operand[open] ? 1 : '(' == operand[open] ? -1 : 0;
            if (0 == depth)
            {
                break;
            }
        }
        string inside = 0 <= open ? operand[(open + 1)..^1].Trim() : "";
        if (RegisterNumber(inside) is not int register)
        {
            if (RegisterNumber(inside.ToLowerInvariant()) is not null)
            {
                Register(inside);
            }
            return null;
        }
        string offset = operand[..open].Trim();
        return (0 == offset.Length ? "0" : offset, register);
    }

    // ------------------------------------------------------------------ instructions

    private static void Word(Assembly assembly, uint word, bool compressible = true)
    {
        if (compressible && assembly.Compresses && RiscVEncoder.Compress(word) is ushort parcel)
        {
            Emit(assembly, parcel, 2);
            return;
        }
        Emit(assembly, word, 4);
    }

    private static uint BitsOf(string mnemonic) => RiscVEncoder.Instructions[mnemonic].Bits;

    private static void Require(List<string> operands, string mnemonic, int count, string usage)
    {
        if (count != operands.Count)
        {
            throw new AssemblerException($"{mnemonic} takes {(0 == count ? "no operands" : 1 == count ? "one operand" : $"{count} operands")}, not {operands.Count}: {usage}");
        }
    }

    /// <summary>The instructions that have a second form with a constant, which GNU as takes under the same name.</summary>
    private static readonly Dictionary<string, string> WithImmediate = new()
    {
        ["add"] = "addi", ["and"] = "andi", ["or"] = "ori", ["xor"] = "xori", ["slt"] = "slti", ["sltu"] = "sltiu",
        ["sll"] = "slli", ["srl"] = "srli", ["sra"] = "srai",
    };

    /// <summary>The branches written with their operands the other way around.</summary>
    private static readonly Dictionary<string, string> Swapped = new() { ["bgt"] = "blt", ["ble"] = "bge", ["bgtu"] = "bltu", ["bleu"] = "bgeu" };

    /// <summary>The branches that compare a register with zero: the instruction, and whether zero comes first.</summary>
    private static readonly Dictionary<string, (string Instruction, bool ZeroFirst)> WithZero = new()
    {
        ["beqz"] = ("beq", false), ["bnez"] = ("bne", false), ["blez"] = ("bge", true), ["bgez"] = ("bge", false),
        ["bltz"] = ("blt", false), ["bgtz"] = ("blt", true),
    };

    /// <summary>The instructions of the chip's core that another RISC-V core has and this one does not.</summary>
    private static bool IsOfAnotherCore(string mnemonic) =>
        mnemonic is "fence.tso" or "sret" or "uret" or "sfence.vma" or "ld" or "sd" or "lwu" or "addiw" or "addw" or "subw" or "mulw" or "pause"
        || mnemonic.StartsWith("amo", StringComparison.Ordinal) || mnemonic.StartsWith("lr.", StringComparison.Ordinal)
        || mnemonic.StartsWith("sc.", StringComparison.Ordinal) || (mnemonic.StartsWith('f') && !mnemonic.StartsWith("fence", StringComparison.Ordinal));

    private static void Instruction(Assembly assembly, string mnemonic, string operandText)
    {
        if (RiscVSection.Text != assembly.Current)
        {
            throw new AssemblerException("an instruction belongs in .text: put .text before the program's code");
        }
        if (0 != (assembly.Location & 1))
        {
            throw new AssemblerException($"instruction at odd address 0x{assembly.Location:X}: put .balign 2 before it");
        }
        var operands = SplitOperands(operandText);
        if (mnemonic.StartsWith("c.", StringComparison.Ordinal))
        {
            Compressed(assembly, mnemonic, operands);
            return;
        }
        if (WithImmediate.TryGetValue(mnemonic, out string? immediate) && 3 == operands.Count && null == RegisterNumber(operands[2])
            && null == RegisterNumber(operands[2].ToLowerInvariant()))
        {
            // ADD of 0 to a register itself stays C.ADDI in GNU as, which writes C.MV for that ADDI.
            if ("add" == mnemonic && operands[0] == operands[1] && assembly.Compresses && 0 < Register(operands[0]) && 0 == Constant(assembly, operands[2]))
            {
                Emit(assembly, 1 | Register(operands[0]) << 7, 2);
                return;
            }
            mnemonic = immediate;
        }
        if (RiscVEncoder.Instructions.TryGetValue(mnemonic, out var definition))
        {
            Encoded(assembly, mnemonic, definition, operands);
            return;
        }
        if (Swapped.TryGetValue(mnemonic, out string? branch))
        {
            Require(operands, mnemonic, 3, $"{mnemonic} a0, a1, label");
            Branch(assembly, branch, Register(operands[1]), Register(operands[0]), operands[2]);
            return;
        }
        if (WithZero.TryGetValue(mnemonic, out var comparison))
        {
            Require(operands, mnemonic, 2, $"{mnemonic} a0, label");
            int register = Register(operands[0]);
            Branch(assembly, comparison.Instruction, comparison.ZeroFirst ? 0 : register, comparison.ZeroFirst ? register : 0, operands[1]);
            return;
        }
        Pseudo(assembly, mnemonic, operands);
    }

    private static void Encoded(Assembly assembly, string mnemonic, RiscVEncoder.Definition definition, List<string> operands)
    {
        uint bits = definition.Bits;
        switch (definition.Form)
        {
            case RiscVEncoder.Form.None:
                Require(operands, mnemonic, 0, mnemonic);
                Word(assembly, bits);
                break;
            case RiscVEncoder.Form.Register:
                Require(operands, mnemonic, 3, $"{mnemonic} a0, a1, a2");
                Word(assembly, RiscVEncoder.Register(bits, Register(operands[0]), Register(operands[1]), Register(operands[2])));
                break;
            case RiscVEncoder.Form.Immediate:
            {
                Require(operands, mnemonic, 3, $"{mnemonic} a0, a1, 5");
                int destination = Register(operands[0]), first = Register(operands[1]);
                var (value, compressible) = Immediate(assembly, operands[2], mnemonic);
                Word(assembly, RiscVEncoder.Immediate(bits, destination, first, value), compressible);
                break;
            }
            case RiscVEncoder.Form.Shift:
            {
                Require(operands, mnemonic, 3, $"{mnemonic} a0, a1, 5");
                int destination = Register(operands[0]), first = Register(operands[1]);
                long amount = Constant(assembly, operands[2]);
                if (0 > amount || 31 < amount)
                {
                    throw new AssemblerException($"{mnemonic} shifts by 0 to 31 bits, not {amount}");
                }
                Word(assembly, RiscVEncoder.Immediate(bits, destination, first, amount));
                break;
            }
            case RiscVEncoder.Form.Load:
                Load(assembly, mnemonic, bits, operands);
                break;
            case RiscVEncoder.Form.Store:
                Store(assembly, mnemonic, bits, operands);
                break;
            case RiscVEncoder.Form.Branch:
                Require(operands, mnemonic, 3, $"{mnemonic} a0, a1, label");
                Branch(assembly, mnemonic, Register(operands[0]), Register(operands[1]), operands[2]);
                break;
            case RiscVEncoder.Form.Upper:
                Upper(assembly, mnemonic, bits, operands);
                break;
            case RiscVEncoder.Form.Csr:
                Require(operands, mnemonic, 3, $"{mnemonic} a0, mstatus, a1");
                Word(assembly, RiscVEncoder.Immediate(bits, Register(operands[0]), Register(operands[2]), Csr(assembly, operands[1])));
                break;
            case RiscVEncoder.Form.CsrImmediate:
                Require(operands, mnemonic, 3, $"{mnemonic} a0, mstatus, 8");
                Word(assembly, RiscVEncoder.Immediate(bits, Register(operands[0]), CsrConstant(assembly, operands[2]), Csr(assembly, operands[1])));
                break;
        }
    }

    private static int CsrConstant(Assembly assembly, string operand)
    {
        long value = Constant(assembly, operand);
        if (0 > value || 31 < value)
        {
            throw new AssemblerException($"the constant is 0 to 31, not {value}: put it in a register, and use the instruction without the i");
        }
        return (int)value;
    }

    private static void Upper(Assembly assembly, string mnemonic, uint bits, List<string> operands)
    {
        Require(operands, mnemonic, 2, $"{mnemonic} a0, 0x12345");
        int destination = Register(operands[0]);
        if (Relocation(operands[1]) is var (function, expression))
        {
            long target = 0;
            try
            {
                target = Value(assembly, expression);
            }
            catch (AssemblerException) when (!assembly.Last)
            {
            }
            if (("lui" == mnemonic ? "hi" : "pcrel_hi") != function)
            {
                throw new AssemblerException($"{mnemonic} takes %{("lui" == mnemonic ? "hi" : "pcrel_hi")}, not %{function}");
            }
            if ("pcrel_hi" == function)
            {
                assembly.UpperPartsNow[assembly.Location] = target;
                target -= assembly.Location;
            }
            Word(assembly, bits | (uint)destination << 7 | (uint)Upper(target) << 12, false);
            return;
        }
        long value = Constant(assembly, operands[1], ": use la, or %hi(name)");
        if (0 > value || 0xFFFFF < value)
        {
            throw new AssemblerException($"{mnemonic}'s constant {value} is out of range (0 to 0xFFFFF: the upper 20 bits); li loads any constant");
        }
        Word(assembly, bits | (uint)destination << 7 | (uint)value << 12);
    }

    private static void Load(Assembly assembly, string mnemonic, uint bits, List<string> operands)
    {
        Require(operands, mnemonic, 2, $"{mnemonic} a0, 4(a1), or {mnemonic} a0, name");
        int destination = Register(operands[0]);
        if (Indirect(operands[1]) is var (offset, address))
        {
            var (value, compressible) = Immediate(assembly, offset, mnemonic);
            Word(assembly, RiscVEncoder.Immediate(bits, destination, address, value), compressible);
            return;
        }
        if (0 == destination)
        {
            throw new AssemblerException($"{mnemonic} cannot load a label's value into zero");
        }
        Address(assembly, destination, operands[1], low => RiscVEncoder.Immediate(bits, destination, destination, low));
    }

    private static void Store(Assembly assembly, string mnemonic, uint bits, List<string> operands)
    {
        if (2 == operands.Count && Indirect(operands[1]) is var (offset, address))
        {
            int source = Register(operands[0]);
            var (value, compressible) = Immediate(assembly, offset, mnemonic);
            Word(assembly, RiscVEncoder.Store(bits, source, address, value), compressible);
            return;
        }
        if (2 == operands.Count)
        {
            throw new AssemblerException($"{mnemonic} to a label needs a register for the address: {mnemonic} {operands[0]}, {operands[1]}, t0");
        }
        Require(operands, mnemonic, 3, $"{mnemonic} a0, 4(a1), or {mnemonic} a0, name, t0");
        int stored = Register(operands[0]), scratch = Register(operands[2]);
        Address(assembly, scratch, operands[1], low => RiscVEncoder.Store(bits, stored, scratch, low));
    }

    /// <summary>AUIPC with the upper part of a label's distance, and the instruction that adds the lower part.</summary>
    private static void Address(Assembly assembly, int register, string expression, Func<long, uint> second)
    {
        long target;
        try
        {
            (target, bool isAddress, _) = Evaluate(assembly, expression);
            if (!isAddress)
            {
                throw new AssemblerException($"\"{expression}\" is a number, where a label goes: put an address in a register with li, and use 0(a1)");
            }
        }
        catch (AssemblerException) when (!assembly.Last)
        {
            target = assembly.Location;
        }
        long distance = target - assembly.Location;
        Word(assembly, 0x17 | (uint)register << 7 | (uint)Upper(distance) << 12, false);
        Word(assembly, second(Lower(distance)), false);
    }

    /// <summary>The distance to a jump's or a branch's target, and the length the instruction needs for it.</summary>
    private static (long Distance, int Length) Reach(Assembly assembly, string target, Func<long, int> lengthFor)
    {
        if (null != RegisterNumber(target))
        {
            throw new AssemblerException($"\"{target}\" is a register, where a label goes");
        }
        // GNU as begins with every label further down at the start of the section, and works from there.
        long distance = assembly.Here.Start - assembly.Location;
        try
        {
            distance = Value(assembly, target) - assembly.Location;
            if (0 != (distance & 1))
            {
                throw new AssemblerException($"the target {target} is at an odd address");
            }
        }
        catch (AssemblerException) when (!assembly.Last)
        {
        }
        int length = lengthFor(distance);
        if (assembly.OnlyGrows)
        {
            length = Math.Max(length, assembly.JumpLength.GetValueOrDefault(assembly.StatementIndex));
        }
        assembly.JumpLength[assembly.StatementIndex] = length;
        return (distance, length);
    }

    private static bool Fits(long distance, int bits) => -(1L << (bits - 1)) <= distance && 1L << (bits - 1) > distance;

    private static void Branch(Assembly assembly, string mnemonic, int first, int second, string target)
    {
        uint bits = BitsOf(mnemonic);
        bool isShort = assembly.Compresses && mnemonic is "beq" or "bne" && 0 == second && RiscVEncoder.IsCompressible(first) && assembly.Compresses;
        bool notZero = "bne" == mnemonic;
        var (distance, length) = Reach(assembly, target,
            distance => isShort && Fits(distance, 9) ? 2 : Fits(distance, 13) ? 4 : isShort ? 6 : 8);
        switch (length)
        {
            case 2:
                Emit(assembly, RiscVEncoder.CompressedBranch(notZero, first, distance), 2);
                break;
            case 4:
                Emit(assembly, RiscVEncoder.Branch(bits, first, second, distance), 4);
                break;
            default:
                // The opposite branch goes around a jump, which reaches 1 MB.
                if (6 == length)
                {
                    Emit(assembly, RiscVEncoder.CompressedBranch(!notZero, first, 6), 2);
                }
                else
                {
                    Emit(assembly, RiscVEncoder.Branch(bits ^ 1 << 12, first, second, 8), 4);
                }
                FarJump(assembly, 0, distance - (length - 4), target);
                break;
        }
    }

    private static void FarJump(Assembly assembly, int link, long distance, string target)
    {
        if (!Fits(distance, 21))
        {
            throw new AssemblerException($"{target} is {distance} bytes away, beyond a jump's reach of 1 MB: use call or tail");
        }
        Emit(assembly, RiscVEncoder.Jump(link, distance), 4);
    }

    /// <summary>J, and JAL with only a label, which GNU as writes in 16 bits when the target is near enough.</summary>
    private static void Jump(Assembly assembly, bool links, string target)
    {
        var (distance, length) = Reach(assembly, target, distance => assembly.Compresses && Fits(distance, 12) ? 2 : 4);
        if (2 == length)
        {
            Emit(assembly, RiscVEncoder.CompressedJump(links, distance), 2);
            return;
        }
        FarJump(assembly, links ? 1 : 0, distance, target);
    }

    /// <summary>JALR and JR: the register, or offset(register).</summary>
    private static void JumpToRegister(Assembly assembly, int link, string operand, string? offset, string mnemonic)
    {
        int register;
        if (null == offset && Indirect(operand) is var (written, address))
        {
            offset = written;
            register = address;
        }
        else
        {
            register = Register(operand);
        }
        // As GNU as does, 16 bits only for jr and jalr with nothing but the register.
        long value = null == offset ? 0 : Immediate(assembly, offset, mnemonic).Value;
        Word(assembly, RiscVEncoder.Immediate(0x67, link, register, value), null == offset);
    }

    private static void Pseudo(Assembly assembly, string mnemonic, List<string> operands)
    {
        void TwoRegisters() => Require(operands, mnemonic, 2, $"{mnemonic} a0, a1");
        uint RegisterForm(string instruction, int destination, int first, int second) => RiscVEncoder.Register(BitsOf(instruction), destination, first, second);
        uint ImmediateForm(string instruction, int destination, int first, long value) => RiscVEncoder.Immediate(BitsOf(instruction), destination, first, value);
        switch (mnemonic)
        {
            case "nop":
                Require(operands, mnemonic, 0, mnemonic);
                Word(assembly, 0x13);
                break;
            case "li":
                Require(operands, mnemonic, 2, "li a0, 1000");
                LoadConstant(assembly, Register(operands[0]), Constant(assembly, operands[1], ": use la for a label's address"));
                break;
            case "la":
            case "lla":
            {
                Require(operands, mnemonic, 2, "la a0, name");
                int destination = Register(operands[0]);
                Address(assembly, destination, operands[1], low => ImmediateForm("addi", destination, destination, low));
                break;
            }
            case "mv":
            case "move":
            {
                TwoRegisters();
                int source = Register(operands[1]);
                Word(assembly, ImmediateForm("addi", Register(operands[0]), source, 0), 0 != source);
                break;
            }
            case "not":
                TwoRegisters();
                Word(assembly, ImmediateForm("xori", Register(operands[0]), Register(operands[1]), -1));
                break;
            case "neg":
                TwoRegisters();
                Word(assembly, RegisterForm("sub", Register(operands[0]), 0, Register(operands[1])));
                break;
            case "seqz":
                TwoRegisters();
                Word(assembly, ImmediateForm("sltiu", Register(operands[0]), Register(operands[1]), 1));
                break;
            case "snez":
                TwoRegisters();
                Word(assembly, RegisterForm("sltu", Register(operands[0]), 0, Register(operands[1])));
                break;
            case "sltz":
                TwoRegisters();
                Word(assembly, RegisterForm("slt", Register(operands[0]), Register(operands[1]), 0));
                break;
            case "sgtz":
                TwoRegisters();
                Word(assembly, RegisterForm("slt", Register(operands[0]), 0, Register(operands[1])));
                break;
            case "sgt":
            case "sgtu":
                Require(operands, mnemonic, 3, $"{mnemonic} a0, a1, a2");
                Word(assembly, RegisterForm("sgt" == mnemonic ? "slt" : "sltu", Register(operands[0]), Register(operands[2]), Register(operands[1])));
                break;
            case "zext.b":
                TwoRegisters();
                Word(assembly, ImmediateForm("andi", Register(operands[0]), Register(operands[1]), 0xFF));
                break;
            case "zext.h":
            case "sext.b":
            case "sext.h":
            {
                TwoRegisters();
                int destination = Register(operands[0]), amount = mnemonic.EndsWith('b') ? 24 : 16;
                Word(assembly, ImmediateForm("slli", destination, Register(operands[1]), amount));
                Word(assembly, ImmediateForm("zext.h" == mnemonic ? "srli" : "srai", destination, destination, amount));
                break;
            }
            case "j":
                Require(operands, mnemonic, 1, "j label");
                Jump(assembly, links: false, operands[0]);
                break;
            case "jal":
                if (1 == operands.Count)
                {
                    Jump(assembly, links: true, operands[0]);
                    break;
                }
                Require(operands, mnemonic, 2, "jal label, or jal ra, label");
                {
                    int link = Register(operands[0]);
                    FarJump(assembly, link, Reach(assembly, operands[1], _ => 4).Distance, operands[1]);
                }
                break;
            case "jr":
                Require(operands, mnemonic, 1, "jr a0");
                JumpToRegister(assembly, 0, operands[0], null, mnemonic);
                break;
            case "jalr":
                switch (operands.Count)
                {
                    case 1:
                        JumpToRegister(assembly, 1, operands[0], null, mnemonic);
                        break;
                    case 2:
                        JumpToRegister(assembly, Register(operands[0]), operands[1], null == Indirect(operands[1]) ? "0" : null, mnemonic);
                        break;
                    default:
                        Require(operands, mnemonic, 3, "jalr a0, or jalr ra, 0(a0)");
                        JumpToRegister(assembly, Register(operands[0]), operands[1], operands[2], mnemonic);
                        break;
                }
                break;
            case "ret":
                Require(operands, mnemonic, 0, mnemonic);
                Word(assembly, 0x0000_8067);
                break;
            case "call":
            case "tail":
            {
                bool hasLink = "call" == mnemonic && 2 == operands.Count;
                Require(operands, mnemonic, hasLink ? 2 : 1, $"{mnemonic} label");
                int scratch = "tail" == mnemonic || hasLink ? 6 : 1, link = "tail" == mnemonic ? 0 : hasLink ? Register(operands[0]) : 1;
                Address(assembly, scratch, operands[^1], low => RiscVEncoder.Immediate(0x67, link, scratch, low));
                break;
            }
            case "fence":
                Require(operands, mnemonic, 0 == operands.Count ? 0 : 2, "fence, or fence rw, rw");
                Word(assembly, 0x0F | (uint)(0 == operands.Count ? 0xFF : FenceSet(operands[0]) << 4 | FenceSet(operands[1])) << 20);
                break;
            case "csrr":
                Require(operands, mnemonic, 2, "csrr a0, mcause");
                Word(assembly, ImmediateForm("csrrs", Register(operands[0]), 0, Csr(assembly, operands[1])));
                break;
            case "csrw":
            case "csrs":
            case "csrc":
                Require(operands, mnemonic, 2, $"{mnemonic} mstatus, a0");
                {
                    bool constant = null == RegisterNumber(operands[1]);
                    Word(assembly, ImmediateForm("csrr" + mnemonic[3] + (constant ? "i" : ""), 0,
                        constant ? CsrConstant(assembly, operands[1]) : Register(operands[1]), Csr(assembly, operands[0])));
                }
                break;
            case "csrwi":
            case "csrsi":
            case "csrci":
                Require(operands, mnemonic, 2, $"{mnemonic} mstatus, 8");
                Word(assembly, ImmediateForm("csrr" + mnemonic[3] + "i", 0, CsrConstant(assembly, operands[1]), Csr(assembly, operands[0])));
                break;
            case "unimp":
                Require(operands, mnemonic, 0, mnemonic);
                Emit(assembly, assembly.Compresses ? 0 : 0xC000_1073, assembly.Compresses ? 2 : 4);
                break;
            default:
                throw new AssemblerException(IsOfAnotherCore(mnemonic)
                    ? $"the ESP32-C3's core (RV32IMC) does not have the instruction {mnemonic}" : $"unknown instruction \"{mnemonic}\"");
        }
    }

    private static int FenceSet(string operand)
    {
        int set = 0;
        foreach (char c in operand)
        {
            int bit = "wroi".IndexOf(c);
            set |= 0 <= bit ? 1 << bit : throw new AssemblerException($"fence takes sets of the letters i, o, r, and w, not \"{operand}\"");
        }
        return set;
    }

    /// <summary>LI: ADDI from zero, or LUI and, if the lower bits need it, ADDI.</summary>
    private static void LoadConstant(Assembly assembly, int destination, long value)
    {
        if (int.MinValue > value || uint.MaxValue < value)
        {
            throw new AssemblerException($"{value} does not fit in a 32-bit register");
        }
        bool small = -2048 <= value && 2047 >= value;
        int number = (int)(uint)value;
        if (-2048 <= number && 2047 >= number)
        {
            Word(assembly, RiscVEncoder.Immediate(0x13, destination, 0, number), small);
            return;
        }
        Word(assembly, 0x37 | (uint)destination << 7 | (uint)Upper(number) << 12);
        if (0 != Lower(number))
        {
            Word(assembly, RiscVEncoder.Immediate(0x13, destination, destination, Lower(number)));
        }
    }

    /// <summary>An instruction written by its 16-bit name: the 32-bit instruction it stands for, which must have the
    /// 16-bit form.</summary>
    private static void Compressed(Assembly assembly, string mnemonic, List<string> operands)
    {
        if (!assembly.Compresses)
        {
            throw new AssemblerException($"{mnemonic} is a 16-bit instruction, and .option norvc turned those off");
        }
        long before = assembly.Location;
        string first = 0 < operands.Count ? operands[0] : "";
        string name = mnemonic[2..];
        switch (name)
        {
            case "lwsp" or "swsp":
                Instruction(assembly, name[..2], string.Join(",", operands));
                break;
            case "addi" or "slli" or "srli" or "srai" or "andi" or "add" or "sub" or "and" or "or" or "xor":
                Require(operands, mnemonic, 2, $"{mnemonic} a0, {(name.EndsWith('i') ? "5" : "a1")}");
                Instruction(assembly, name, $"{first},{first},{operands[1]}");
                break;
            case "addi16sp":
                Instruction(assembly, "addi", $"sp,sp,{(0 < operands.Count ? operands[^1] : "")}");
                break;
            case "addi4spn":
                Instruction(assembly, "addi", string.Join(",", operands));
                break;
            case "nop" or "li" or "lui" or "mv" or "lw" or "sw" or "beqz" or "bnez" or "j" or "jal" or "jr" or "jalr" or "ebreak" or "unimp":
                Instruction(assembly, name, string.Join(",", operands));
                break;
            default:
                throw new AssemblerException($"the ESP32-C3's core does not have the 16-bit instruction {mnemonic}");
        }
        if (2 != assembly.Location - before)
        {
            throw new AssemblerException($"{mnemonic} cannot have these operands in 16 bits: write {name} without c.");
        }
    }

    /// <summary>The program as Intel HEX, in the layout riscv32-esp-elf-objcopy writes: extended linear address records and
    /// 16 bytes to a line.</summary>
    public static string ToIntelHex(IEnumerable<IntelHexBlock> blocks)
    {
        var text = new StringBuilder();
        void Record(int address, int type, ReadOnlySpan<byte> data)
        {
            int sum = data.Length + (address >> 8 & 0xFF) + (address & 0xFF) + type;
            text.Append(CultureInfo.InvariantCulture, $":{data.Length:X2}{address & 0xFFFF:X4}{type:X2}");
            foreach (byte value in data)
            {
                text.Append(value.ToString("X2", CultureInfo.InvariantCulture));
                sum += value;
            }
            text.Append((-sum & 0xFF).ToString("X2", CultureInfo.InvariantCulture)).Append('\n');
        }
        int upper = 0;
        foreach (var block in blocks)
        {
            for (int offset = 0; block.Bytes.Length > offset;)
            {
                int address = block.Address + offset;
                if (upper != address >> 16)
                {
                    upper = address >> 16;
                    Record(0, 4, [(byte)(upper >> 8), (byte)upper]);
                }
                int count = Math.Min(16, Math.Min(block.Bytes.Length - offset, 0x10000 - (address & 0xFFFF)));
                Record(address, 0, block.Bytes.AsSpan(offset, count));
                offset += count;
            }
        }
        Record(0, 1, []);
        return text.ToString();
    }
}
