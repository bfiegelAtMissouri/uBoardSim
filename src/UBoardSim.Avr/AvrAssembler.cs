// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel

using System.Text;

namespace UBoardSim.Avr;

/// <summary>An error or warning, with the 1-based source line it belongs to.</summary>
public sealed record AssemblerMessage(int Line, string Text)
{
    public override string ToString() => $"Line {Line}: {Text}";
}

/// <summary>The part of memory a line's bytes are in: the program in flash, variables in SRAM with values
/// (<see cref="Data"/>), without (<see cref="Bss"/>), and those the start-up code never clears
/// (<see cref="NoInit"/>).</summary>
public enum AvrSection { Text, Data, Bss, NoInit }

/// <summary>One source line of the listing: its line number, the address of its first byte (a data address in the
/// sections in SRAM), its bytes, and its text.</summary>
public sealed record ListingLine(int Line, int Address, byte[] Bytes, string Source)
{
    public AvrSection Section { get; init; }
}

/// <summary>A label in SRAM: its data address and the bytes up to the next one.</summary>
public sealed record AvrVariable(string Name, int Address, int Size, AvrSection Section);

/// <summary>The result of <see cref="AvrAssembler.Assemble"/>.</summary>
public sealed class AssemblyResult
{
    internal AssemblyResult(IReadOnlyList<IntelHexBlock> blocks, IReadOnlyList<AssemblerMessage> errors,
        IReadOnlyList<AssemblerMessage> warnings, IReadOnlyList<ListingLine> listing,
        IReadOnlyDictionary<string, long> symbols)
    {
        Blocks = blocks;
        Errors = errors;
        Warnings = warnings;
        Listing = listing;
        Symbols = symbols;
    }

    /// <summary>The program bytes, as runs of consecutive flash addresses in address order.</summary>
    public IReadOnlyList<IntelHexBlock> Blocks { get; }

    public IReadOnlyList<AssemblerMessage> Errors { get; }

    public IReadOnlyList<AssemblerMessage> Warnings { get; }

    /// <summary>One entry for each source line, including blank and comment lines (with no bytes).</summary>
    public IReadOnlyList<ListingLine> Listing { get; }

    /// <summary>Labels and .equ/.set symbols with their values (a label in flash is a byte address; one in SRAM is
    /// 0x800000 above its data address, as avr-ld has it).</summary>
    public IReadOnlyDictionary<string, long> Symbols { get; }

    /// <summary>The variables in SRAM, by address.</summary>
    public IReadOnlyList<AvrVariable> Variables { get; internal init; } = [];

    /// <summary>Whether the start-up code and the interrupt vectors are around the program, which has a global main
    /// (see <see cref="AvrStartup"/>).</summary>
    public bool HasStartup { get; internal init; }

    /// <summary>The flash address of the program's own first byte, after any start-up code.</summary>
    public int TextStart { get; internal init; }

    public bool Succeeded => 0 == Errors.Count;

    /// <summary>The program as Intel HEX, in the layout avr-objcopy writes.</summary>
    public string ToIntelHex() => IntelHex.Write(Blocks);

    /// <summary>The flash image from address 0 to the last byte, with 0 in the gaps (as avr-objcopy -O binary).</summary>
    public byte[] ToBinary()
    {
        int length = Blocks.Count > 0 ? Blocks.Max(b => b.Address + b.Bytes.Length) : 0;
        var image = new byte[length];
        foreach (var block in Blocks)
        {
            block.Bytes.CopyTo(image, block.Address);
        }
        return image;
    }
}

/// <summary>
/// Assembles AVR assembly for a simulated chip (the ATmega328P by default) in GNU as (avr-as) syntax, the syntax of avr-gcc, the Arduino toolchain,
/// and avr-objdump. One source file, flat: labels are flash byte addresses starting at 0, as avr-ld places .text.
/// </summary>
public static class AvrAssembler
{
    /// <summary>ATmega328P flash size in bytes.</summary>
    public const int FlashBytes = 32 * 1024;

    /// <summary>One statement: a source line can hold several, separated by '$'.</summary>
    private sealed record Statement(int Line, string Text);

    private sealed class State(int flashBytes, AvrInstructionGroups instructions, string chipName)
    {
        public readonly int FlashBytes = flashBytes;

        /// <summary>The instructions the chip has beyond the core set, and its name for messages.</summary>
        public readonly AvrInstructionGroups Instructions = instructions;
        public readonly string ChipName = chipName;
        public readonly Dictionary<string, long> Symbols = new(StringComparer.Ordinal);
        public readonly HashSet<string> Labels = new(StringComparer.Ordinal);

        /// <summary>The statement that defines each label, so a duplicate definition is skipped in the second pass.</summary>
        public readonly Dictionary<string, int> LabelStatement = new(StringComparer.Ordinal);

        /// <summary>The addresses of each numeric local label, in source order.</summary>
        public readonly Dictionary<int, List<(int StatementIndex, long Address)>> LocalLabels = [];

        public readonly List<AssemblerMessage> Errors = [];
        public readonly List<AssemblerMessage> Warnings = [];
        public readonly SortedDictionary<int, byte> Bytes = [];
        public readonly Dictionary<int, List<byte>> LineBytes = [];
        public readonly Dictionary<int, int> LineAddress = [];
        public bool SecondPass;
        public AvrPreprocessor? Preprocessor;
        /// <summary>The program as written, for messages: a statement has its macros replaced.</summary>
        public string[] SourceLines = [];
        /// <summary>The start of each section and the current address in it; SRAM's are 0x800000 up, as avr-ld's.</summary>
        public readonly long[] Base = new long[4];
        public readonly long[] Locations = new long[4];
        public readonly long[] Alignment = [2, 1, 1, 1];
        public AvrSection Section;

        public long Location
        {
            get => Locations[(int)Section];
            set => Locations[(int)Section] = value;
        }

        /// <summary>The symbols named by .global and .globl.</summary>
        public readonly HashSet<string> Globals = new(StringComparer.Ordinal);

        /// <summary>The section and line of each label in the program.</summary>
        public readonly Dictionary<string, (AvrSection Section, int Line)> LabelPlace = new(StringComparer.Ordinal);

        /// <summary>The .comm symbols, which go after .bss (see <see cref="LinkerHash"/>).</summary>
        public readonly List<(string Name, long Size, long Alignment)> Common = [];
        public readonly Dictionary<string, long> CommonSize = new(StringComparer.Ordinal);
        public readonly SortedDictionary<int, byte> DataBytes = [];

        /// <summary>The end of .bss with the .comm symbols, once it is known.</summary>
        public long BssEnd;
        public readonly Dictionary<int, AvrSection> LineSection = [];
        public int StatementIndex;
        public bool Ended;

        public void Error(int line, string text)
        {
            // In the first pass, report only errors that do not depend on symbols; the second pass reports the rest.
            if (!Errors.Any(e => e.Line == line && e.Text == text))
            {
                Errors.Add(new AssemblerMessage(line, text));
            }
        }
    }

    /// <summary>Assembles <paramref name="source"/> for a flash of <paramref name="flashBytes"/> bytes: the
    /// ATmega328P's 32 KB by default, or the ATmega2560's 256 KB, whose instructions it then allows.</summary>
    public static AssemblyResult Assemble(string source, int flashBytes = FlashBytes) =>
        Atmega2560FlashBytes == flashBytes
            ? Assemble(source, flashBytes, AvrInstructionGroups.Avr6, "ATmega2560")
            : Assemble(source, flashBytes, AvrInstructionGroups.Avr5, "ATmega328P");

    private const int Atmega2560FlashBytes = 256 * 1024;

    /// <summary>Assembles <paramref name="source"/> for a chip by its flash size and its instructions, so an instruction
    /// the chip does not have is an error, as in avr-as; <paramref name="chipName"/> names it in the messages, and
    /// <paramref name="device"/> gives the names a program gets from #include &lt;avr/io.h&gt; (null for none).</summary>
    public static AssemblyResult Assemble(string source, int flashBytes, AvrInstructionGroups instructions, string chipName,
        AvrDeviceNames? device = null)
    {
        string[] sourceLines = source.Replace("\r\n", "\n").Split('\n');
        var preprocessorErrors = new List<AssemblerMessage>();
        var (lines, preprocessor) = AvrPreprocessor.Process(sourceLines, device, chipName,
            (line, text) => preprocessorErrors.Add(new AssemblerMessage(line, text)));
        var statements = SplitStatements(lines);
        long dataStart = SramOffset + (null == device ? 0x100 : AvrStartup.Number(device, "RAMSTART"));

        // Pass 1: addresses of labels. Pass 2: values and bytes. Where the program and .bss start depends on what the
        // program has, so pass 1 runs again once that is known.
        var state = FirstPass(0, dataStart, dataStart);
        bool hasMain = null != device && state.Globals.Contains("main") && state.LabelPlace.ContainsKey("main");
        bool copyData = state.Globals.Contains(CopyDataSymbol) && !state.LabelPlace.ContainsKey(CopyDataSymbol);
        bool clearBss = state.Globals.Contains(ClearBssSymbol) && !state.LabelPlace.ContainsKey(ClearBssSymbol);
        var startup = hasMain ? new AvrStartup(device!, flashBytes, instructions, chipName, copyData, clearBss) : null;
        long textStart = null == startup ? 0 : Aligned(startup.Length, state.Alignment[(int)AvrSection.Text]);
        long dataEnd = Aligned(state.Locations[(int)AvrSection.Data], 2);
        bool usesSram = dataStart != dataEnd || state.Locations[(int)AvrSection.Bss] != state.Base[(int)AvrSection.Bss]
            || state.Locations[(int)AvrSection.NoInit] != state.Base[(int)AvrSection.NoInit];
        if (0 != textStart || usesSram)
        {
            var known = state;
            state = FirstPass(textStart, dataStart, dataEnd, known);
        }

        State FirstPass(long text, long data, long bss, State? known = null)
        {
            var pass = new State(flashBytes, instructions, chipName) { Preprocessor = preprocessor, SourceLines = sourceLines };
            pass.Base[(int)AvrSection.Text] = text;
            pass.Base[(int)AvrSection.Data] = Aligned(data, known?.Alignment[(int)AvrSection.Data] ?? 1);
            pass.Base[(int)AvrSection.Bss] = Aligned(bss, known?.Alignment[(int)AvrSection.Bss] ?? 1);
            pass.Base[(int)AvrSection.NoInit] = pass.Base[(int)AvrSection.Bss];
            if (null != known)
            {
                // .bss's size, with the .comm symbols after it, is the same in every pass.
                long end = pass.Base[(int)AvrSection.Bss] + known.Locations[(int)AvrSection.Bss] - known.Base[(int)AvrSection.Bss];
                foreach (var (name, size, alignment) in known.Common.OrderBy(common => LinkerHash(common.Name)))
                {
                    end = Aligned(end, alignment);
                    pass.Symbols[name] = end;
                    end += size;
                }
                pass.Base[(int)AvrSection.NoInit] = Aligned(end, known.Alignment[(int)AvrSection.NoInit]);
                pass.BssEnd = end;
            }
            RunPass(pass, statements);
            return pass;
        }

        if (null != startup)
        {
            long exit = Aligned(state.Locations[(int)AvrSection.Text], state.Alignment[(int)AvrSection.Text]);
            state.Symbols.TryAdd("exit", exit);
            state.Symbols.TryAdd("_exit", exit);
        }
        var firstPassErrors = state.Errors.ToList();
        state.Errors.Clear();
        state.Warnings.Clear();
        state.SecondPass = true;
        RunPass(state, statements);
        foreach (var error in firstPassErrors)
        {
            if (!state.Errors.Contains(error))
            {
                state.Errors.Add(error);
            }
        }
        state.Errors.AddRange(preprocessorErrors);
        if (0 == state.Errors.Count)
        {
            Link(state, startup, dataStart, dataEnd, copyData);
        }
        state.Errors.Sort((a, b) => a.Line.CompareTo(b.Line));

        var listing = new List<ListingLine>();
        for (int i = 0; i < sourceLines.Length; ++i)
        {
            int line = i + 1;
            state.LineAddress.TryGetValue(line, out int address);
            byte[] bytes = state.LineBytes.TryGetValue(line, out var list) ? [.. list] : [];
            listing.Add(new ListingLine(line, address, bytes, sourceLines[i]) { Section = state.LineSection.GetValueOrDefault(line) });
        }

        var blocks = new List<IntelHexBlock>();
        if (0 == state.Errors.Count)
        {
            int? start = null;
            var run = new List<byte>();
            int expected = -1;
            foreach (var (address, value) in state.Bytes)
            {
                if (address != expected && run.Count > 0)
                {
                    blocks.Add(new IntelHexBlock(start!.Value, [.. run]));
                    run.Clear();
                    start = null;
                }
                start ??= address;
                run.Add(value);
                expected = address + 1;
            }
            if (run.Count > 0)
            {
                blocks.Add(new IntelHexBlock(start!.Value, [.. run]));
            }
        }
        return new AssemblyResult(blocks, state.Errors, state.Warnings, listing, state.Symbols)
        {
            Variables = VariablesOf(state),
            HasStartup = hasMain,
            TextStart = (int)textStart,
        };
    }

    /// <summary>What avr-ld adds to a data address.</summary>
    private const long SramOffset = 0x80_0000;

    /// <summary>A symbol's place in avr-ld's hash table (bfd_hash_hash, over the table's 4051 entries), in whose order it
    /// gives the .comm symbols their addresses.</summary>
    private static uint LinkerHash(string name)
    {
        uint hash = 0;
        foreach (byte value in Encoding.UTF8.GetBytes(name))
        {
            hash += value + ((uint)value << 17);
            hash ^= hash >> 2;
        }
        uint length = (uint)Encoding.UTF8.GetByteCount(name);
        hash += length + (length << 17);
        hash ^= hash >> 2;
        return hash % 4051;
    }

    private const string CopyDataSymbol = "__do_copy_data", ClearBssSymbol = "__do_clear_bss";

    private static long Aligned(long address, long alignment) => (address + alignment - 1) / alignment * alignment;

    /// <summary>Puts the start-up code before the program, its exit after it, and .data's values after that, where the
    /// start-up code copies them from, and warns about what avr-gcc's linker would leave out without a word.</summary>
    private static void Link(State state, AvrStartup? startup, long dataStart, long dataEnd, bool copyData)
    {
        int end = (int)state.Locations[(int)AvrSection.Text];
        void Place(int address, byte value)
        {
            if (state.FlashBytes <= address)
            {
                throw new AssemblerException($"the program is larger than the {state.FlashBytes / 1024} KB flash");
            }
            state.Bytes[address] = value;
        }
        try
        {
            bool hasData = 0 < state.DataBytes.Count;
            // GNU as fills a section up to its alignment.
            while ((null != startup || hasData) && 0 != end % state.Alignment[(int)AvrSection.Text])
            {
                Place(end++, 0);
            }
            int exit = end;
            if (null != startup)
            {
                foreach (byte value in new byte[] { 0xF8, 0x94, 0xFF, 0xCF })
                {
                    Place(end++, value);
                }
                int? Vector(int number) => state.Globals.Contains($"__vector_{number}") && state.LabelPlace.ContainsKey($"__vector_{number}")
                    ? (int)state.Symbols[$"__vector_{number}"] : null;
                byte[] code = startup.Code((int)state.Symbols["main"], exit, Vector, (int)(dataStart - SramOffset),
                    (int)(dataEnd - SramOffset), end, (int)(dataEnd - SramOffset),
                    (int)((0 == state.BssEnd ? dataEnd : state.BssEnd) - SramOffset));
                for (int address = 0; state.Base[(int)AvrSection.Text] > address; ++address)
                {
                    Place(address, code.Length > address ? code[address] : (byte)0);
                }
                foreach (var (name, place) in state.LabelPlace)
                {
                    if (name.StartsWith("__vector_", StringComparison.Ordinal) && !state.Globals.Contains(name))
                    {
                        string written = state.Preprocessor?.NameOfVector(name) ?? name;
                        state.Warnings.Add(new AssemblerMessage(place.Line, $"{written} is not .global, so the interrupt does not run it: add .global {written}"));
                    }
                }
            }
            if (hasData)
            {
                for (long address = dataStart; dataEnd > address; ++address)
                {
                    Place(end++, state.DataBytes.GetValueOrDefault((int)address));
                }
                if (null == startup || !copyData)
                {
                    int line = state.LineSection.Where(entry => AvrSection.Data == entry.Value).Min(entry => entry.Key);
                    state.Warnings.Add(new AssemblerMessage(line, null == startup
                        ? "nothing puts the values of .data into SRAM: that is done by the start-up code of a program with .global main and .global __do_copy_data"
                        : "nothing puts the values of .data into SRAM: add .global __do_copy_data"));
                }
                state.Warnings.Sort((a, b) => a.Line.CompareTo(b.Line));
            }
        }
        catch (AssemblerException exception)
        {
            state.Errors.Add(new AssemblerMessage(1, exception.Message));
        }
    }

    private static List<AvrVariable> VariablesOf(State state)
    {
        var labels = state.LabelPlace.Where(label => AvrSection.Text != label.Value.Section)
            .Select(label => (Name: label.Key, Address: state.Symbols[label.Key], label.Value.Section))
            .Concat(state.CommonSize.Keys.Where(state.Symbols.ContainsKey).Select(name => (Name: name, Address: state.Symbols[name], Section: AvrSection.Bss)))
            .OrderBy(label => label.Address).ToList();
        var variables = new List<AvrVariable>();
        foreach (var (name, address, section) in labels)
        {
            long end = state.CommonSize.TryGetValue(name, out long size) ? address + size
                : labels.Where(label => section == label.Section && address < label.Address).Select(label => label.Address)
                    .Append(state.Locations[(int)section]).Min();
            variables.Add(new AvrVariable(name, (int)(address - SramOffset), (int)(end - address), section));
        }
        return variables;
    }

    /// <summary>
    /// Removes comments (';' to the end of the line, '#' at the start of a line, and /* ... */) and splits each line
    /// into statements at '$', outside strings and character constants.
    /// </summary>
    private static List<Statement> SplitStatements(string[] lines)
    {
        var statements = new List<Statement>();
        bool inBlockComment = false;
        for (int index = 0; index < lines.Length; ++index)
        {
            string line = lines[index];
            int lineNumber = index + 1;
            if (!inBlockComment && line.TrimStart().StartsWith('#'))
            {
                continue;
            }
            var current = new StringBuilder();
            bool inString = false;
            for (int i = 0; i < line.Length; ++i)
            {
                char c = line[i];
                if (inBlockComment)
                {
                    if ('*' == c && i + 1 < line.Length && '/' == line[i + 1])
                    {
                        inBlockComment = false;
                        ++i;
                        current.Append(' ');
                    }
                    continue;
                }
                if (inString)
                {
                    current.Append(c);
                    if ('\\' == c && i + 1 < line.Length)
                    {
                        current.Append(line[++i]);
                    }
                    else if ('"' == c)
                    {
                        inString = false;
                    }
                    continue;
                }
                if ('"' == c)
                {
                    inString = true;
                    current.Append(c);
                }
                else if ('\'' == c)
                {
                    // A character constant: copy the quote and the (possibly escaped) character.
                    current.Append(c);
                    if (i + 1 < line.Length)
                    {
                        current.Append(line[++i]);
                        if ('\\' == line[i] && i + 1 < line.Length)
                        {
                            current.Append(line[++i]);
                        }
                        if (i + 1 < line.Length && '\'' == line[i + 1])
                        {
                            current.Append(line[++i]);
                        }
                    }
                }
                else if (';' == c)
                {
                    break;
                }
                else if ('/' == c && i + 1 < line.Length && '*' == line[i + 1])
                {
                    inBlockComment = true;
                    ++i;
                }
                else if ('$' == c)
                {
                    statements.Add(new Statement(lineNumber, current.ToString()));
                    current.Clear();
                }
                else
                {
                    current.Append(c);
                }
            }
            statements.Add(new Statement(lineNumber, current.ToString()));
        }
        return statements;
    }

    private static void RunPass(State state, List<Statement> statements)
    {
        state.Base.CopyTo(state.Locations, 0);
        state.Ended = false;
        state.Section = AvrSection.Text;
        state.Bytes.Clear();
        state.DataBytes.Clear();
        state.LineSection.Clear();
        state.Common.Clear();
        state.LineBytes.Clear();
        state.LineAddress.Clear();
        if (!state.SecondPass)
        {
            state.LocalLabels.Clear();
        }
        for (int i = 0; i < statements.Count && !state.Ended; ++i)
        {
            state.StatementIndex = i;
            var statement = statements[i];
            if (state.LineAddress.TryAdd(statement.Line, (int)(state.Location & 0x7F_FFFF)))
            {
                state.LineSection[statement.Line] = state.Section;
            }
            try
            {
                AssembleStatement(state, statement);
            }
            catch (AssemblerException e)
            {
                state.Error(statement.Line, e.Message);
            }
        }
    }

    private static void AssembleStatement(State state, Statement statement)
    {
        string text = statement.Text.Trim();
        int line = statement.Line;

        // Labels: name: or a number (local label), possibly several.
        while (true)
        {
            int length = LabelLength(text);
            if (0 == length)
            {
                break;
            }
            string name = text[..length].Trim();
            DefineLabel(state, line, name);
            text = text[(length + 1)..].Trim();
        }
        if (0 == text.Length)
        {
            return;
        }

        // Assignment: name = expression.
        int equals = AssignmentEquals(text);
        if (0 < equals)
        {
            DefineSymbol(state, line, text[..equals].Trim(), text[(equals + 1)..], redefine: true);
            return;
        }

        int split = 0;
        while (split < text.Length && !char.IsWhiteSpace(text[split]))
        {
            ++split;
        }
        string word = text[..split];
        string operands = text[split..].Trim();
        if (word.StartsWith('.'))
        {
            AssembleDirective(state, line, word.ToLowerInvariant(), operands);
        }
        else
        {
            AssembleInstruction(state, line, word, operands);
        }
    }

    /// <summary>The length of a label name at the start of <paramref name="text"/> followed by ':', or 0.</summary>
    private static int LabelLength(string text)
    {
        int i = 0;
        if (0 < text.Length && char.IsAsciiDigit(text[0]))
        {
            while (i < text.Length && char.IsAsciiDigit(text[i]))
            {
                ++i;
            }
        }
        else if (0 < text.Length && ExpressionEvaluator.IsSymbolStart(text[0]))
        {
            while (i < text.Length && ExpressionEvaluator.IsSymbolChar(text[i]))
            {
                ++i;
            }
        }
        int nameEnd = i;
        while (i < text.Length && ' ' == text[i])
        {
            ++i;
        }
        return 0 < nameEnd && i < text.Length && ':' == text[i] ? i : 0;
    }

    /// <summary>The position of '=' in "name = expression", or 0 if the statement is not an assignment.</summary>
    private static int AssignmentEquals(string text)
    {
        int i = 0;
        if (0 == text.Length || !ExpressionEvaluator.IsSymbolStart(text[0]))
        {
            return 0;
        }
        while (i < text.Length && ExpressionEvaluator.IsSymbolChar(text[i]))
        {
            ++i;
        }
        while (i < text.Length && char.IsWhiteSpace(text[i]))
        {
            ++i;
        }
        return i < text.Length && '=' == text[i] && (i + 1 >= text.Length || '=' != text[i + 1]) ? i : 0;
    }

    private static void DefineLabel(State state, int line, string name)
    {
        if (char.IsAsciiDigit(name[0]))
        {
            int number = int.Parse(name, System.Globalization.CultureInfo.InvariantCulture);
            if (!state.SecondPass)
            {
                if (!state.LocalLabels.TryGetValue(number, out var list))
                {
                    state.LocalLabels[number] = list = [];
                }
                list.Add((state.StatementIndex, state.Location));
            }
            return;
        }
        if (!state.SecondPass)
        {
            if (state.Symbols.ContainsKey(name))
            {
                state.Error(line, $"symbol \"{name}\" is already defined");
                return;
            }
            state.Labels.Add(name);
            state.LabelStatement[name] = state.StatementIndex;
            state.LabelPlace[name] = (state.Section, line);
        }
        else if (!state.LabelStatement.TryGetValue(name, out int definingStatement)
            || definingStatement != state.StatementIndex)
        {
            return;
        }
        state.Symbols[name] = state.Location;
    }

    private static void DefineSymbol(State state, int line, string name, string expression, bool redefine)
    {
        if (!ExpressionEvaluator.IsSymbolStart(name[0]) || name.Any(c => !ExpressionEvaluator.IsSymbolChar(c)))
        {
            throw new AssemblerException($"\"{name}\" is not a valid symbol name");
        }
        if (state.Labels.Contains(name))
        {
            throw new AssemblerException($"symbol \"{name}\" is already defined as a label");
        }
        if (!redefine && !state.SecondPass && state.Symbols.ContainsKey(name))
        {
            throw new AssemblerException($"symbol \"{name}\" is already defined");
        }
        var evaluator = NewEvaluator(state);
        long value = evaluator.Evaluate(expression);
        if (evaluator.HasUndefinedSymbol)
        {
            if (state.SecondPass)
            {
                throw new AssemblerException($"\"{expression.Trim()}\" uses a symbol that is not defined");
            }
            return;
        }
        state.Symbols[name] = value;
    }

    private static ExpressionEvaluator NewEvaluator(State state) =>
        new(name => state.Symbols.TryGetValue(name, out long v) ? v : null,
            (number, forward) => FindLocalLabel(state, number, forward),
            state.Location);

    private static long? FindLocalLabel(State state, int number, bool forward)
    {
        if (!state.LocalLabels.TryGetValue(number, out var list))
        {
            return null;
        }
        if (forward)
        {
            foreach (var (index, address) in list)
            {
                if (index > state.StatementIndex)
                {
                    return address;
                }
            }
            return null;
        }
        for (int i = list.Count - 1; i >= 0; --i)
        {
            if (list[i].StatementIndex <= state.StatementIndex)
            {
                return list[i].Address;
            }
        }
        return null;
    }

    /// <summary>Evaluates an expression; in the second pass, an undefined symbol is an error.</summary>
    private static long Value(State state, string expression)
    {
        var evaluator = NewEvaluator(state);
        long value = evaluator.Evaluate(expression);
        if (evaluator.HasUndefinedSymbol && state.SecondPass)
        {
            if (state.Preprocessor?.NeedsInclude(expression) is { } name)
            {
                throw new AssemblerException($"{name} is not defined: put #include <avr/io.h> at the top of the program");
            }
            throw new AssemblerException($"\"{expression.Trim()}\" uses a symbol that is not defined");
        }
        return value;
    }

    /// <summary>Evaluates an expression that decides sizes or addresses, so it must be known in the first pass.</summary>
    private static long KnownValue(State state, string expression)
    {
        var evaluator = NewEvaluator(state);
        long value = evaluator.Evaluate(expression);
        if (evaluator.HasUndefinedSymbol)
        {
            throw new AssemblerException(
                $"\"{expression.Trim()}\" must use only symbols defined above it (it decides where code goes)");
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
        int depth = 0;
        bool inString = false;
        int start = 0;
        for (int i = 0; i < operands.Length; ++i)
        {
            char c = operands[i];
            if (inString)
            {
                if ('\\' == c)
                {
                    ++i;
                }
                else if ('"' == c)
                {
                    inString = false;
                }
            }
            else if ('"' == c)
            {
                inString = true;
            }
            else if ('\'' == c)
            {
                // A character constant: skip the character (with its escape) and the closing quote, if any.
                i += i + 1 < operands.Length && '\\' == operands[i + 1] ? 2 : 1;
                if (i + 1 < operands.Length && '\'' == operands[i + 1])
                {
                    ++i;
                }
            }
            else if ('(' == c)
            {
                ++depth;
            }
            else if (')' == c)
            {
                --depth;
            }
            else if (',' == c && 0 == depth)
            {
                result.Add(operands[start..i].Trim());
                start = i + 1;
            }
        }
        result.Add(operands[start..].Trim());
        return result;
    }

    private static void Emit(State state, int line, int value)
    {
        int address = (int)state.Location;
        if (state.SecondPass && AvrSection.Text != state.Section)
        {
            if (AvrSection.Data == state.Section)
            {
                state.DataBytes[address] = (byte)value;
                LineBytes(state, line).Add((byte)value);
            }
            else if (0 != value)
            {
                throw new AssemblerException("a variable in .bss or .noinit has no value: use .space for its size, or .data for a variable with a value");
            }
        }
        else if (state.SecondPass)
        {
            if (address < 0 || address >= state.FlashBytes)
            {
                throw new AssemblerException($"address 0x{address:X} is outside the {state.FlashBytes / 1024} KB flash");
            }
            if (state.Bytes.ContainsKey(address))
            {
                throw new AssemblerException($"address 0x{address:X4} is already used by an earlier line");
            }
            state.Bytes[address] = (byte)value;
            LineBytes(state, line).Add((byte)value);
        }
        ++state.Location;
    }

    private static List<byte> LineBytes(State state, int line)
    {
        if (!state.LineBytes.TryGetValue(line, out var list))
        {
            state.LineBytes[line] = list = [];
        }
        return list;
    }

    /// <summary>A data address without what avr-ld adds to it; another value as it is.</summary>
    private static long WithoutSramOffset(long value) => SramOffset <= value && SramOffset + 0xFFFF >= value ? value - SramOffset : value;

    private static void EmitWord(State state, int line, int word)
    {
        Emit(state, line, word & 0xFF);
        Emit(state, line, (word >> 8) & 0xFF);
    }

    private static void RequireText(State state)
    {
        if (AvrSection.Text != state.Section)
        {
            throw new AssemblerException("an instruction belongs in .text: put .text before the program's code");
        }
    }

    private static AvrSection SectionNamed(string name)
    {
        foreach (var (prefix, section) in new[] { (".text", AvrSection.Text), (".data", AvrSection.Data), (".bss", AvrSection.Bss), (".noinit", AvrSection.NoInit) })
        {
            if (prefix == name || name.StartsWith(prefix + ".", StringComparison.Ordinal))
            {
                return section;
            }
        }
        throw new AssemblerException($"section {name} is not supported: use .text, .data, .bss, or .noinit");
    }

    private static void RequireSymbolName(string name)
    {
        if (0 == name.Length || !ExpressionEvaluator.IsSymbolStart(name[0]) || name.Any(c => !ExpressionEvaluator.IsSymbolChar(c)))
        {
            throw new AssemblerException($"\"{name}\" is not a valid symbol name");
        }
    }

    private static void AssembleDirective(State state, int line, string directive, string operands)
    {
        var args = SplitOperands(operands);
        switch (directive)
        {
            case ".byte":
                foreach (string arg in args)
                {
                    long value = Value(state, arg);
                    CheckRange(state, line, value, -128, 255, "byte value");
                    Emit(state, line, (int)(value & 0xFF));
                }
                break;
            case ".word":
            case ".short":
            case ".2byte":
                foreach (string arg in args)
                {
                    long value = WithoutSramOffset(Value(state, arg));
                    CheckRange(state, line, value, -32768, 65535, "word value");
                    EmitWord(state, line, (int)(value & 0xFFFF));
                }
                break;
            case ".long":
            case ".int":
            case ".4byte":
                foreach (string arg in args)
                {
                    long value = Value(state, arg);
                    for (int i = 0; i < 4; ++i)
                    {
                        Emit(state, line, (int)((value >> (8 * i)) & 0xFF));
                    }
                }
                break;
            case ".ascii":
            case ".asciz":
            case ".string":
                foreach (string arg in args)
                {
                    foreach (int c in ParseString(arg))
                    {
                        Emit(state, line, c);
                    }
                    if (".ascii" != directive)
                    {
                        Emit(state, line, 0);
                    }
                }
                break;
            case ".space":
            case ".skip":
            {
                if (args.Count is < 1 or > 2)
                {
                    throw new AssemblerException($"{directive} takes a size and an optional fill value");
                }
                long count = KnownValue(state, args[0]);
                if (count < 0)
                {
                    throw new AssemblerException($"{directive} size cannot be negative");
                }
                int fill = 2 == args.Count ? (int)(Value(state, args[1]) & 0xFF) : 0;
                for (long i = 0; i < count; ++i)
                {
                    Emit(state, line, fill);
                }
                break;
            }
            case ".org":
            {
                // An .org is from the start of the section.
                long start = state.Base[(int)state.Section], address = start + KnownValue(state, args.Count > 0 ? args[0] : "");
                if (address - start >= SramOffset)
                {
                    address -= start;
                }
                if (address < state.Location)
                {
                    throw new AssemblerException(
                        $".org 0x{address - start:X} would move backward from 0x{state.Location - start:X}; .org can only move forward");
                }
                // As in GNU as, .org pads the section up to the new address with the fill value (0 by default).
                int fill = 2 == args.Count ? (int)(Value(state, args[1]) & 0xFF) : 0;
                while (state.Location < address)
                {
                    Emit(state, line, fill);
                }
                break;
            }
            case ".align":
            case ".p2align":
            case ".balign":
            {
                long amount = KnownValue(state, args.Count > 0 ? args[0] : "");
                long boundary = ".balign" == directive ? amount : 1L << (int)Math.Clamp(amount, 0, 30);
                if (boundary <= 0 || 0 != (boundary & (boundary - 1)))
                {
                    throw new AssemblerException($"{directive} needs a power of 2");
                }
                int fill = args.Count > 1 && 0 < args[1].Length ? (int)(Value(state, args[1]) & 0xFF) : 0;
                state.Alignment[(int)state.Section] = Math.Max(state.Alignment[(int)state.Section], boundary);
                while (0 != state.Location % boundary)
                {
                    Emit(state, line, fill);
                }
                break;
            }
            case ".equ":
            case ".set":
            case ".equiv":
                if (2 != args.Count)
                {
                    throw new AssemblerException($"{directive} takes a symbol and a value: {directive} name, value");
                }
                DefineSymbol(state, line, args[0], args[1], redefine: ".equiv" != directive);
                break;
            case ".text":
                state.Section = AvrSection.Text;
                break;
            case ".section":
                state.Section = SectionNamed(0 < args.Count ? args[0] : "");
                break;
            case ".data":
                state.Section = AvrSection.Data;
                break;
            case ".bss":
                throw new AssemblerException("GNU as has no .bss for the AVR: write .section .bss");
            case ".comm":
            case ".lcomm":
            {
                if (args.Count is < 2 or > 3)
                {
                    throw new AssemblerException($"{directive} takes a name and a size: {directive} name, size");
                }
                RequireSymbolName(args[0]);
                long size = KnownValue(state, args[1]);
                if (0 > size)
                {
                    throw new AssemblerException($"{directive} size cannot be negative");
                }
                if (".comm" == directive)
                {
                    // Aligned, unless it says how, to the largest power of 2 in its size, up to 16.
                    long alignment = 3 == args.Count ? KnownValue(state, args[2]) : 1;
                    while (2 == args.Count && 16 > alignment && 2 * alignment <= size)
                    {
                        alignment *= 2;
                    }
                    state.Common.Add((args[0], size, Math.Max(1, alignment)));
                    state.CommonSize[args[0]] = size;
                    break;
                }
                var section = state.Section;
                state.Section = AvrSection.Bss;
                DefineLabel(state, line, args[0]);
                state.Location += size;
                state.Section = section;
                break;
            }
            case ".global":
            case ".globl":
                foreach (string name in args)
                {
                    state.Globals.Add(name);
                }
                break;
            case ".extern":
            case ".type":
            case ".size":
            case ".func":
            case ".endfunc":
            case ".file":
            case ".ident":
                // Linker and debugger information; a flat single-file program does not need it.
                break;
            case ".end":
                state.Ended = true;
                break;
            case ".include":
                throw new AssemblerException(".include is not supported; put everything in one source file");
            default:
                throw new AssemblerException($"unknown directive {directive}");
        }
    }

    private static List<int> ParseString(string arg)
    {
        string text = arg.Trim();
        if (text.Length < 2 || '"' != text[0] || '"' != text[^1])
        {
            throw new AssemblerException("expected a string in double quotes");
        }
        var result = new List<int>();
        int i = 1;
        while (i < text.Length - 1)
        {
            result.Add(ExpressionEvaluator.ReadCharacter(ref i, text));
        }
        return result;
    }

    private static void CheckRange(State state, int line, long value, long min, long max, string what)
    {
        if (state.SecondPass && (value < min || value > max))
        {
            throw new AssemblerException($"{what} {value} is out of range ({min} to {max})");
        }
    }

    private static void AssembleInstruction(State state, int line, string mnemonic, string operandText)
    {
        RequireText(state);
        if (AvrInstructionSet.NotOnAnySimulatedChip.Contains(mnemonic)
            || (AvrInstructionSet.Groups.TryGetValue(mnemonic, out var group) && 0 == (state.Instructions & group)))
        {
            throw new AssemblerException($"the {state.ChipName} does not have the {mnemonic.ToUpperInvariant()} instruction");
        }
        if (!AvrInstructionSet.ByMnemonic.TryGetValue(mnemonic, out var definition))
        {
            throw new AssemblerException($"unknown instruction \"{mnemonic}\"");
        }
        var operands = SplitOperands(operandText);
        long instructionAddress = state.Location;
        if (0 != (instructionAddress & 1))
        {
            throw new AssemblerException($"instruction at odd address 0x{instructionAddress:X}; instructions must be at even addresses (use .balign 2)");
        }
        if (!state.SecondPass)
        {
            // Pass 1 only advances the location by the instruction's size; pass 2 checks and encodes it.
            CheckOperandCount(definition, operands);
            state.Location += definition.Size;
            return;
        }
        // As in avr-as, '.' in an instruction's operands is the address of the next instruction, so "rjmp .-2" is
        // a jump to itself and "rjmp ." goes on to the next instruction.
        var encoder = new InstructionEncoder(state, line, definition, operands, instructionAddress);
        state.Location = instructionAddress + definition.Size;
        ushort[] words;
        try
        {
            words = encoder.Encode();
        }
        finally
        {
            state.Location = instructionAddress;
        }
        foreach (ushort word in words)
        {
            EmitWord(state, line, word);
        }
    }

    private static void CheckOperandCount(InstructionDefinition definition, List<string> operands)
    {
        int expected = definition.Form switch
        {
            OperandForm.None => 0,
            OperandForm.Rd or OperandForm.RdTwice or OperandForm.RdHighAllOnes or OperandForm.Branch
                or OperandForm.RelativeJump or OperandForm.LongJump or OperandForm.SregBit => 1,
            OperandForm.LoadProgramMemory => operands.Count is 0 or 2 ? operands.Count : 2,
            _ => 2,
        };
        if (expected != operands.Count)
        {
            string name = definition.Mnemonic.ToLowerInvariant();
            throw new AssemblerException(0 == expected
                ? $"{name} takes no operands"
                : $"{name} takes {expected} operand{(1 == expected ? "" : "s")}, not {operands.Count}");
        }
    }

    /// <summary>Encodes one instruction in the second pass, checking each operand's range.</summary>
    private sealed class InstructionEncoder(State state, int line, InstructionDefinition definition, List<string> operands, long address)
    {
        private string Name => definition.Mnemonic.ToLowerInvariant();

        public ushort[] Encode()
        {
            CheckOperandCount(definition, operands);
            int op = definition.Opcode;
            switch (definition.Form)
            {
                case OperandForm.None:
                    return [(ushort)op];
                case OperandForm.RdRr:
                    return [(ushort)(op | DestinationBits(Register(0)) | SourceBits(Register(1)))];
                case OperandForm.Rd:
                    return [(ushort)(op | DestinationBits(Register(0)))];
                case OperandForm.RdTwice:
                {
                    int r = Register(0);
                    return [(ushort)(op | DestinationBits(r) | SourceBits(r))];
                }
                case OperandForm.RdHighK:
                {
                    int r = Register(0, 16, 31);
                    int k = Immediate8(1);
                    return [(ushort)(op | ((r - 16) << 4) | ((k & 0xF0) << 4) | (k & 0x0F))];
                }
                case OperandForm.RdHighComplementK:
                {
                    int r = Register(0, 16, 31);
                    int k = ~Range(1, 0, 255, "constant") & 0xFF; // avr-as takes only 0 to 255 for cbr
                    return [(ushort)(op | ((r - 16) << 4) | ((k & 0xF0) << 4) | (k & 0x0F))];
                }
                case OperandForm.RdHighAllOnes:
                    return [(ushort)(op | ((Register(0, 16, 31) - 16) << 4))];
                case OperandForm.RdRrEven:
                {
                    int d = EvenRegister(0);
                    int r = EvenRegister(1);
                    return [(ushort)(op | ((d / 2) << 4) | (r / 2))];
                }
                case OperandForm.RdRrHigh:
                    return [(ushort)(op | ((Register(0, 16, 31) - 16) << 4) | (Register(1, 16, 31) - 16))];
                case OperandForm.RdRrMiddle:
                    return [(ushort)(op | ((Register(0, 16, 23) - 16) << 4) | (Register(1, 16, 23) - 16))];
                case OperandForm.WordRegisterK:
                {
                    int r = Register(0);
                    if (r is not (24 or 26 or 28 or 30))
                    {
                        throw new AssemblerException($"{Name} needs r24, r26, r28, or r30, not r{r}");
                    }
                    int k = Range(1, 0, 63, "constant");
                    return [(ushort)(op | (((r - 24) / 2) << 4) | ((k & 0x30) << 2) | (k & 0x0F))];
                }
                case OperandForm.RdBit:
                    return [(ushort)(op | DestinationBits(Register(0)) | Range(1, 0, 7, "bit number"))];
                case OperandForm.IoBit:
                    return [(ushort)(op | (IoAddress(0, 31) << 3) | Range(1, 0, 7, "bit number"))];
                case OperandForm.RdIo:
                {
                    int r = Register(0);
                    int a = IoAddress(1, 63);
                    return [(ushort)(op | DestinationBits(r) | ((a & 0x30) << 5) | (a & 0x0F))];
                }
                case OperandForm.IoRr:
                {
                    int a = IoAddress(0, 63);
                    int r = Register(1);
                    return [(ushort)(op | DestinationBits(r) | ((a & 0x30) << 5) | (a & 0x0F))];
                }
                case OperandForm.Branch:
                    return [(ushort)(op | (BranchOffset(0, 64) << 3))];
                case OperandForm.BitBranch:
                    return [(ushort)(op | Range(0, 0, 7, "SREG bit") | (BranchOffset(1, 64) << 3))];
                case OperandForm.RelativeJump:
                    return [(ushort)(op | BranchOffset(0, 2048))];
                case OperandForm.LongJump:
                {
                    long target = Expression(0);
                    if (target < 0 || target >= state.FlashBytes)
                    {
                        throw new AssemblerException($"{Name} target 0x{target:X} is outside the {state.FlashBytes / 1024} KB flash");
                    }
                    if (0 != (target & 1))
                    {
                        throw new AssemblerException($"{Name} target 0x{target:X} is an odd address; instructions are at even addresses");
                    }
                    long k = target >> 1;
                    return [(ushort)(op | (int)((k >> 16) & 1) | (int)(((k >> 17) & 0x1F) << 4)), (ushort)(k & 0xFFFF)];
                }
                case OperandForm.SregBit:
                    return [(ushort)(op | (Range(0, 0, 7, "SREG bit") << 4))];
                case OperandForm.RdAddress:
                    return [(ushort)(op | DestinationBits(Register(0))), (ushort)DataAddress(1)];
                case OperandForm.AddressRr:
                    return [(ushort)(op | DestinationBits(Register(1))), (ushort)DataAddress(0)];
                case OperandForm.Load:
                {
                    int r = Register(0);
                    WarnIfPointerRegister(r, operands[1]);
                    return [(ushort)(PointerOpcode(1, store: false) | DestinationBits(r))];
                }
                case OperandForm.Store:
                {
                    int r = Register(1);
                    WarnIfPointerRegister(r, operands[0]);
                    return [(ushort)(PointerOpcode(0, store: true) | DestinationBits(r))];
                }
                case OperandForm.LoadDisplacement:
                    return [(ushort)(DisplacementOpcode(1, store: false) | DestinationBits(Register(0)))];
                case OperandForm.StoreDisplacement:
                    return [(ushort)(DisplacementOpcode(0, store: true) | DestinationBits(Register(1)))];
                case OperandForm.LoadProgramMemory:
                {
                    if (0 == operands.Count)
                    {
                        return [(ushort)op];
                    }
                    int r = Register(0);
                    string pointer = Compact(operands[1]).ToUpperInvariant();
                    if ("Z+" == pointer)
                    {
                        WarnIfPointerRegister(r, operands[1]);
                    }
                    var encoding = AvrInstructionSet.Find(definition.Mnemonic, pointer)
                        ?? throw new AssemblerException($"{Name} reads through Z or Z+, not \"{operands[1]}\"");
                    return [(ushort)(encoding.Opcode | DestinationBits(r))];
                }
                default:
                    throw new AssemblerException($"internal error: no encoding for {Name}");
            }
        }

        private static int DestinationBits(int r) => r << 4;

        /// <summary>
        /// Warns when the data register is half of the pointer register pair and the pointer is incremented or
        /// decremented: the AVR Instruction Set Manual says the result is undefined (avr-as warns too).
        /// </summary>
        private void WarnIfPointerRegister(int r, string pointerOperand)
        {
            string pointer = Compact(pointerOperand).ToUpperInvariant();
            if (!pointer.Contains('+') && !pointer.Contains('-'))
            {
                return;
            }
            int low = pointer.Contains('X') ? 26 : pointer.Contains('Y') ? 28 : 30;
            if (r == low || r == low + 1)
            {
                string pair = pointer.Trim('+', '-');
                state.Warnings.Add(new AssemblerMessage(line,
                    $"{Name} with r{r} and {pointerOperand.Trim()}: r{r} is part of {pair}, and the AVR Instruction Set "
                    + $"Manual says the result is undefined when {pair} is incremented or decremented"));
            }
        }

        private static ushort SourceBits(int r) => (ushort)((r & 0x0F) | ((r & 0x10) << 5));

        private static string Compact(string operand) => string.Concat(operand.Where(c => !char.IsWhiteSpace(c)));

        /// <summary>A register operand r0-r31 (any case), checked against the instruction's register range.</summary>
        private int Register(int index, int min = 0, int max = 31)
        {
            string text = Compact(operands[index]);
            if (text.Length < 2 || 'r' != char.ToLowerInvariant(text[0]) || !text[1..].All(char.IsAsciiDigit)
                || !int.TryParse(text[1..], out int r) || r > 31)
            {
                string hint = state.Preprocessor?.NeedsInclude(text) is { } name ? $": {name} is a name from avr/io.h, so start the program with #include <avr/io.h>" : "";
                throw new AssemblerException($"{Name} needs a register (r0-r31) as operand {index + 1}, not \"{operands[index]}\"{hint}");
            }
            if (r < min || r > max)
            {
                throw new AssemblerException($"{Name} needs a register in r{min}-r{max} as operand {index + 1}, not r{r}");
            }
            return r;
        }

        private int EvenRegister(int index)
        {
            int r = Register(index);
            if (0 != (r & 1))
            {
                throw new AssemblerException($"{Name} needs an even register (the low register of a pair), not r{r}");
            }
            return r;
        }

        private long Expression(int index) => Value(state, operands[index]);

        private int Range(int index, int min, int max, string what)
        {
            long value = Expression(index);
            if (value < min || value > max)
            {
                throw new AssemblerException($"{Name} {what} {value} is out of range ({min} to {max})");
            }
            return (int)value;
        }

        /// <summary>
        /// An I/O address. The registers' names stand for data addresses, 0x20 higher, which avr-gcc takes here without a word when they
        /// are in range, and so reaches another register.
        /// </summary>
        private int IoAddress(int index, int max)
        {
            string source = state.SourceLines.Length >= line ? state.SourceLines[line - 1] : "";
            if (state.Preprocessor?.RegisterWithoutIoAddress(source) is not var (register, address))
            {
                long given = Expression(index);
                if (max < given && 0xE0 > given)
                {
                    throw new AssemblerException($"{Name} I/O address {given} is out of range (0 to {max}): "
                        + (63 >= given ? $"{Name} does not reach this register, so use in and out" : "this register is above the I/O addresses, so use lds and sts, without _SFR_IO_ADDR"));
                }
                return Range(index, 0, max, "I/O address");
            }
            string hint = max >= address ? $"write _SFR_IO_ADDR({register})"
                : 63 >= address ? $"{Name} does not reach {register}: use in, out, lds, or sts"
                : $"{register} is above the I/O addresses: use lds or sts";
            long value = Expression(index);
            if (0 > value || max < value)
            {
                throw new AssemblerException($"{Name} I/O address {value} is out of range (0 to {max}): {hint}");
            }
            state.Warnings.Add(new AssemblerMessage(line, $"{Name} takes an I/O address, and {register} is a data address, so this reaches another register: {hint}"));
            return (int)value;
        }

        /// <summary>The label that an operand starts with, when it is in flash; otherwise null.</summary>
        private string? LabelInFlash(int index)
        {
            string text = operands[index].Trim();
            string name = text[..AvrPreprocessor.NameEnd(text, 0)];
            return state.LabelPlace.TryGetValue(name, out var place) && AvrSection.Text == place.Section ? name : null;
        }

        /// <summary>A data address, as a number or as a variable's label.</summary>
        private int DataAddress(int index)
        {
            if (LabelInFlash(index) is { } label)
            {
                state.Warnings.Add(new AssemblerMessage(line,
                    $"{label} is in .text, which is in flash, and {Name} reaches SRAM: put {label} in .data or .bss, or read it with lpm"));
            }
            long value = WithoutSramOffset(Expression(index));
            if (0 > value || 0xFFFF < value)
            {
                throw new AssemblerException($"{Name} data address {value} is out of range (0 to 65535)");
            }
            return (int)value;
        }

        /// <summary>An 8-bit constant: -128 to 255, so a negative value gives its two's complement.</summary>
        private int Immediate8(int index)
        {
            long value = Expression(index);
            if (SramOffset <= value || (value is < -128 or > 255 && null != LabelInFlash(index)))
            {
                string text = operands[index].Trim();
                throw new AssemblerException($"{Name} takes 8 bits, and {text} is an address, which has 16: lo8({text}) is its low byte, and hi8({text}) its high byte"
                    + (SramOffset <= value ? $". For the value stored there, use lds" : ""));
            }
            if (value < -128 || value > 255)
            {
                throw new AssemblerException($"{Name} constant {value} is out of range (-128 to 255)");
            }
            return (int)(value & 0xFF);
        }

        /// <summary>
        /// The word offset from the next instruction to a byte-address target, checked against -range to range - 1
        /// and encoded in two's complement in log2(range) + 1 bits.
        /// </summary>
        private int BranchOffset(int index, int range)
        {
            long target = Expression(index);
            if (0 != (target & 1))
            {
                throw new AssemblerException($"{Name} target 0x{target:X} is an odd address; instructions are at even addresses");
            }
            long offset = (target - (address + 2)) / 2;
            if (offset < -range || offset > range - 1)
            {
                throw new AssemblerException(
                    $"{Name} target is {offset} words away; {Name} reaches {-range} to +{range - 1} words");
            }
            return (int)(offset & (2 * range - 1));
        }

        private int PointerOpcode(int index, bool store)
        {
            string pointer = Compact(operands[index]).ToUpperInvariant();
            // LD and ST through Y and Z are LDD and STD with a displacement of 0.
            var encoding = AvrInstructionSet.Find(store ? "ST" : "LD", pointer) ?? ("Y" == pointer || "Z" == pointer ? AvrInstructionSet.Find(store ? "STD" : "LDD", pointer) : null);
            return encoding?.Opcode
                ?? throw new AssemblerException(pointer.StartsWith('Y') || pointer.StartsWith('Z')
                    ? $"{Name} takes X, Y, or Z with optional + or -; use {(store ? "std" : "ldd")} for a displacement, as in \"{operands[index]}\""
                    : $"{Name} needs a pointer register (X, X+, -X, Y, Y+, -Y, Z, Z+, or -Z), not \"{operands[index]}\"");
        }

        private int DisplacementOpcode(int index, bool store)
        {
            string text = Compact(operands[index]);
            if (text.Length < 3 || '+' != text[1] || ('Y' != char.ToUpperInvariant(text[0]) && 'Z' != char.ToUpperInvariant(text[0])))
            {
                throw new AssemblerException($"{Name} needs Y+q or Z+q, not \"{operands[index]}\"");
            }
            long q = Value(state, text[2..]);
            if (q < 0 || q > 63)
            {
                throw new AssemblerException($"{Name} displacement {q} is out of range (0 to 63)");
            }
            return AvrInstructionSet.Find(definition.Mnemonic, char.ToUpperInvariant(text[0]).ToString())!.Opcode
                | (int)(((q & 0x20) << 8) | ((q & 0x18) << 7) | (q & 0x7));
        }
    }
}
