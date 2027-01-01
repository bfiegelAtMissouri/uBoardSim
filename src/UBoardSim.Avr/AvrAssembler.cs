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
/// (<see cref="NoInit"/>), and tables in flash before the program (<see cref="ProgMem"/>). <see cref="Fields"/> is in no memory: its
/// labels are the places of a structure's fields, from .struct.</summary>
public enum AvrSection { Text, Data, Bss, NoInit, ProgMem, Fields }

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

    /// <summary>What macros, repeated blocks, and included files put in the program, with an <see cref="AvrSection"/> as each one's
    /// section.</summary>
    public IReadOnlyList<ExpandedStatement> Expansions { get; internal init; } = [];

    /// <summary>The names of the program's macros, in either case.</summary>
    public IReadOnlySet<string> MacroNames { get; internal init; } = new HashSet<string>();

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
/// and avr-objdump. One program, with the files it includes, flat: labels are flash byte addresses starting at 0, as avr-ld places .text.
/// </summary>
public static class AvrAssembler
{
    /// <summary>ATmega328P flash size in bytes.</summary>
    public const int FlashBytes = 32 * 1024;

    internal const char CommentStart = ';';

    private static readonly int Sections = Enum.GetValues<AvrSection>().Length;

    private sealed class State : IExpandingAssembler
    {
        public State(int flashBytes, AvrInstructionGroups instructions, string chipName, AvrPreprocessor preprocessor, Func<string, byte[]?>? readFile)
        {
            (FlashBytes, Instructions, ChipName, Preprocessor) = (flashBytes, instructions, chipName, preprocessor);
            Expander = new AssemblyExpander(this, readFile, countsWithPlus: false);
            Data = new AssemblyData(this);
            Array.Fill(Alignment, 1);
            Alignment[(int)AvrSection.Text] = 2;
        }

        public readonly int FlashBytes;

        /// <summary>The instructions the chip has beyond the core set, and its name for messages.</summary>
        public readonly AvrInstructionGroups Instructions;
        public readonly string ChipName;
        public readonly AvrPreprocessor Preprocessor;
        public readonly AssemblyExpander Expander;
        public readonly AssemblyData Data;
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

        /// <summary>The start of each section and the current address in it; SRAM's are 0x800000 up, as avr-ld's.</summary>
        public readonly long[] Base = new long[Sections];
        public readonly long[] Locations = new long[Sections];
        public readonly long[] Alignment = new long[Sections];
        public readonly SectionHistory<AvrSection> History = new(AvrSection.Text);

        public AvrSection Section
        {
            get => History.Current;
            set => History.Current = value;
        }

        /// <summary>The symbols this pass has come to, and those whose values are addresses.</summary>
        public readonly HashSet<string> Defined = new(StringComparer.Ordinal);
        public readonly HashSet<string> Addresses = new(StringComparer.Ordinal);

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
        public int StatementIndex => Expander.Index;
        public bool Ended { get; set; }

        int IExpandingAssembler.Address => (int)(Location & AddressMask);

        int IExpandingAssembler.SectionNumber => (int)Section;

        bool IExpandingAssembler.IsLastPass => SecondPass;

        void IExpandingAssembler.StartLine(int line)
        {
            LineAddress[line] = (int)(Location & AddressMask);
            LineSection[line] = Section;
        }

        void IExpandingAssembler.DefineLabel(string name) => DefineLabel(this, Expander.Line, name);

        void IExpandingAssembler.AssembleStatement(string text) => AvrAssembler.AssembleStatement(this, Expander.Line, text);

        void IExpandingAssembler.Attempt(int line, Action assemble)
        {
            try
            {
                assemble();
            }
            catch (AssemblerException exception)
            {
                Error(line, exception.Message);
            }
        }

        long IExpandingAssembler.Constant(string expression)
        {
            long value = KnownValue(this, expression);
            return !IsAddress(this, expression, value) ? value : throw new AssemblerException($"\"{expression.Trim()}\" is an address, where a constant goes");
        }

        long IExpandingAssembler.Value(string expression) => Value(this, expression);

        void IExpandingAssembler.Emit(long value, int size)
        {
            for (int i = 0; size > i; ++i) AvrAssembler.Emit(this, Expander.Line, (int)(value >> (8 * i) & 0xFF));
        }

        void IExpandingAssembler.RequireRoom(long count)
        {
            if (FlashBytes < count) throw new AssemblerException($"{count} bytes are more than the chip's memory has");
        }

        void IExpandingAssembler.StartFields(long place)
        {
            History.SwitchTo(AvrSection.Fields);
            Location = place;
        }

        bool IExpandingAssembler.IsDefined(string symbol) => Defined.Contains(symbol);

        List<AssemblyStatement> IExpandingAssembler.Split(IEnumerable<AssemblyLine> lines) => SplitStatements(Preprocessor.WithoutBlockComments(lines));

        /// <summary>Warns about the line being assembled.</summary>
        public void Warn(string text)
        {
            var warning = new AssemblerMessage(Expander.Line, text + Expander.Origin);
            if (!Warnings.Contains(warning)) Warnings.Add(warning);
        }

        public void Error(int line, string text)
        {
            text += Expander.Origin;
            // In the first pass, report only errors that do not depend on symbols; the second pass reports the rest.
            if (!Errors.Any(e => e.Line == line && e.Text == text))
            {
                Errors.Add(new AssemblerMessage(line, text));
            }
        }
    }

    /// <summary>Assembles <paramref name="source"/> for a flash of <paramref name="flashBytes"/> bytes: the
    /// ATmega328P's 32 KB by default, or the ATmega2560's 256 KB, whose instructions it then allows.</summary>
    public static AssemblyResult Assemble(string source, int flashBytes = FlashBytes, Func<string, byte[]?>? readFile = null) =>
        Atmega2560FlashBytes == flashBytes
            ? Assemble(source, flashBytes, AvrInstructionGroups.Avr6, "ATmega2560", readFile: readFile)
            : Assemble(source, flashBytes, AvrInstructionGroups.Avr5, "ATmega328P", readFile: readFile);

    private const int Atmega2560FlashBytes = 256 * 1024;

    /// <summary>Assembles <paramref name="source"/> for a chip by its flash size and its instructions, so an instruction
    /// the chip does not have is an error, as in avr-as; <paramref name="chipName"/> names it in the messages, and
    /// <paramref name="device"/> gives the names a program gets from #include &lt;avr/io.h&gt; (null for none).
    /// <paramref name="readFile"/> gives the bytes of a file that the program includes, or null when there is none; it is null itself
    /// when no file can be had (see <see cref="IncludedFiles"/>).</summary>
    public static AssemblyResult Assemble(string source, int flashBytes, AvrInstructionGroups instructions, string chipName,
        AvrDeviceNames? device = null, Func<string, byte[]?>? readFile = null)
    {
        string[] sourceLines = source.Replace("\r\n", "\n").Split('\n');
        var preprocessorErrors = new List<AssemblerMessage>();
        var preprocessor = new AvrPreprocessor(device, chipName, readFile, (line, text) => preprocessorErrors.Add(new AssemblerMessage(line, text)));
        var statements = SplitStatements(preprocessor.Process(sourceLines));
        long dataStart = SramOffset + (null == device ? 0x100 : AvrStartup.Number(device, "RAMSTART"));

        // Pass 1: addresses of labels. Pass 2: values and bytes. Where the program and .bss start depends on what the
        // program has, so pass 1 runs again once that is known.
        var state = FirstPass(0, 0, dataStart, dataStart);
        bool hasMain = null != device && state.Globals.Contains("main") && state.LabelPlace.ContainsKey("main");
        bool copyData = state.Globals.Contains(CopyDataSymbol) && !state.LabelPlace.ContainsKey(CopyDataSymbol);
        bool clearBss = state.Globals.Contains(ClearBssSymbol) && !state.LabelPlace.ContainsKey(ClearBssSymbol);
        var startup = hasMain ? new AvrStartup(device!, flashBytes, instructions, chipName, copyData, clearBss) : null;
        // The tables of .progmem go between the vectors and the start-up code.
        long vectorsEnd = startup?.VectorsEnd ?? 0, tablesStart = Aligned(vectorsEnd, state.Alignment[(int)AvrSection.ProgMem]);
        long tablesEnd = 0 == state.Locations[(int)AvrSection.ProgMem] ? vectorsEnd : Aligned(tablesStart + state.Locations[(int)AvrSection.ProgMem], Math.Max(2, state.Alignment[(int)AvrSection.ProgMem]));
        long textStart = Aligned((startup?.Length ?? 0) + tablesEnd - vectorsEnd, state.Alignment[(int)AvrSection.Text]);
        long dataEnd = Aligned(state.Locations[(int)AvrSection.Data], 2);
        bool usesSram = dataStart != dataEnd || state.Locations[(int)AvrSection.Bss] != state.Base[(int)AvrSection.Bss]
            || state.Locations[(int)AvrSection.NoInit] != state.Base[(int)AvrSection.NoInit];
        if (0 != textStart || usesSram)
        {
            var known = state;
            state = FirstPass(textStart, tablesStart, dataStart, dataEnd, known);
        }

        State FirstPass(long text, long tables, long data, long bss, State? known = null)
        {
            var pass = new State(flashBytes, instructions, chipName, preprocessor, readFile);
            pass.Base[(int)AvrSection.Text] = text;
            pass.Base[(int)AvrSection.ProgMem] = tables;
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
            Link(state, startup, (int)(tablesEnd - vectorsEnd), dataStart, dataEnd, copyData);
        }
        state.Errors.Sort((a, b) => a.Line.CompareTo(b.Line));

        var listing = new List<ListingLine>();
        for (int i = 0; i < sourceLines.Length; ++i)
        {
            int line = i + 1;
            state.LineAddress.TryGetValue(line, out int address);
            byte[] bytes = state.LineBytes.TryGetValue(line, out var list) && !state.Expander.IsExpanded(line) ? [.. list] : [];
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
            Expansions = state.Expander.Expansions.ToArray(),
            MacroNames = state.Expander.MacroNames,
        };
    }

    /// <summary>What avr-ld adds to a data address.</summary>
    private const long SramOffset = 0x80_0000;

    private const int AddressMask = 0x7F_FFFF;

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
    private static void Link(State state, AvrStartup? startup, int tablesLength, long dataStart, long dataEnd, bool copyData)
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
            byte[] code = [];
            if (null != startup)
            {
                foreach (byte value in new byte[] { 0xF8, 0x94, 0xFF, 0xCF })
                {
                    Place(end++, value);
                }
                int? Vector(int number) => state.Globals.Contains($"__vector_{number}") && state.LabelPlace.ContainsKey($"__vector_{number}")
                    ? (int)state.Symbols[$"__vector_{number}"] : null;
                code = startup.Code((int)state.Symbols["main"], exit, Vector, (int)(dataStart - SramOffset),
                    (int)(dataEnd - SramOffset), end, (int)(dataEnd - SramOffset),
                    (int)((0 == state.BssEnd ? dataEnd : state.BssEnd) - SramOffset), tablesLength);
                foreach (var (name, place) in state.LabelPlace)
                {
                    if (name.StartsWith("__vector_", StringComparison.Ordinal) && !state.Globals.Contains(name))
                    {
                        string written = state.Preprocessor.NameOfVector(name) ?? name;
                        state.Warnings.Add(new AssemblerMessage(place.Line, $"{written} is not .global, so the interrupt does not run it: add .global {written}"));
                    }
                }
            }
            for (int address = 0; state.Base[(int)AvrSection.Text] > address; ++address)
            {
                if (!state.Bytes.ContainsKey(address)) Place(address, code.Length > address ? code[address] : (byte)0);
            }
            if (hasData)
            {
                for (long address = dataStart; dataEnd > address; ++address)
                {
                    Place(end++, state.DataBytes.GetValueOrDefault((int)address));
                }
                if (null == startup || !copyData)
                {
                    int line = state.LineSection.Where(entry => AvrSection.Data == entry.Value).Select(entry => entry.Key)
                        .Concat(state.Expander.Expansions.Where(row => (int)AvrSection.Data == row.Section).Select(row => row.Line)).DefaultIfEmpty(1).Min();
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
        var labels = state.LabelPlace.Where(label => !IsInFlash(label.Value.Section) && AvrSection.Fields != label.Value.Section)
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

    private static List<AssemblyStatement> SplitStatements(IEnumerable<AssemblyLine> lines) => AssemblyText.SplitStatements(lines, CommentStart, '$');

    private static void RunPass(State state, IReadOnlyList<AssemblyStatement> statements)
    {
        state.Base.CopyTo(state.Locations, 0);
        state.Ended = false;
        state.History.Restart();
        state.Defined.Clear();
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
        try
        {
            state.Expander.Run(statements);
        }
        catch (ProgramTooLongException exception)
        {
            state.Error(state.Expander.Line, exception.Message);
        }
    }

    private static void AssembleStatement(State state, int line, string text)
    {
        foreach (string name in AssemblyText.Labels(text)) DefineLabel(state, line, name);
        text = text[AssemblyText.LabelsLength(text)..];
        if (0 == text.Length)
        {
            return;
        }
        if (AssemblyText.Assignment(text) is var (assigned, expression, redefine))
        {
            if ("." == assigned) AssembleDirective(state, line, ".org", expression);
            else DefineSymbol(state, line, assigned, expression, redefine);
            return;
        }
        var (word, operands) = AssemblyText.SplitWord(text);
        if (word.StartsWith('.'))
        {
            AssembleDirective(state, line, word, operands);
        }
        else
        {
            AssembleInstruction(state, line, word, operands);
        }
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
                state.Error(line, $"symbol \"{name}\" is already defined"
                    + (state.Expander.IsInMacro ? ": in a macro, end a label's name with \\@, or use a number, such as 1:" : ""));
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
        state.Defined.Add(name);
        if (AvrSection.Fields != state.Section) state.Addresses.Add(name);
        state.Expander.NoteLabel();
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
        state.Defined.Add(name);
        if (IsAddress(state, expression, value)) state.Addresses.Add(name);
        else state.Addresses.Remove(name);
        state.Symbols[name] = value;
    }

    /// <summary>Whether an expression's value depends on where the linker puts the program: that of a label does, and the distance
    /// between two does not.</summary>
    private static bool IsAddress(State state, string expression, long value)
    {
        const long Moved = 0x1_0000;
        return value != new ExpressionEvaluator(name => state.Symbols.TryGetValue(name, out long known) ? known + (state.Addresses.Contains(name) ? Moved : 0) : null,
            (number, forward) => FindLocalLabel(state, number, forward) + Moved, state.Location + (AvrSection.Fields == state.Section ? 0 : Moved)).Evaluate(expression);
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
            if (state.Preprocessor.NeedsInclude(expression) is { } name)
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

    private static void Emit(State state, int line, int value)
    {
        int address = (int)state.Location;
        if (state.SecondPass && !IsInFlash(state.Section))
        {
            if (AvrSection.Data == state.Section)
            {
                state.DataBytes[address] = (byte)value;
                LineBytes(state, line).Add((byte)value);
            }
            else if (0 != value)
            {
                throw new AssemblerException(AvrSection.Fields == state.Section ? AssemblyData.FieldHasNoValue
                    : "a variable in .bss or .noinit has no value: use .space for its size, or .data for a variable with a value");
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

    private static bool IsInFlash(AvrSection section) => section is AvrSection.Text or AvrSection.ProgMem;

    /// <summary>The bytes of the statement being assembled.</summary>
    private static List<byte> LineBytes(State state, int line)
    {
        if (state.Expander.Row is { } row)
        {
            return row.Bytes;
        }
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

    private static AvrSection NamedSection(List<string> args)
    {
        AssemblyData.CheckSection(args);
        string name = 0 < args.Count ? args[0].Trim('"') : "";
        foreach (var (prefix, section) in new[] { (".text", AvrSection.Text), (".data", AvrSection.Data), (".bss", AvrSection.Bss), (".noinit", AvrSection.NoInit), (".progmem", AvrSection.ProgMem) })
        {
            if (prefix == name || name.StartsWith(prefix + ".", StringComparison.Ordinal))
            {
                return section;
            }
        }
        throw new AssemblerException(name.StartsWith(".rodata", StringComparison.Ordinal)
            ? $"section {name} is in SRAM on the AVR: use .data for a table there, or .section .progmem.data for one in flash, which lpm reads"
            : 0 == name.Length ? ".section needs a name: .text, .data, .bss, .noinit, or .progmem.data"
            : $"section {name} is not supported: use .text, .data, .bss, .noinit, or .progmem.data, with more after it for a name of your own, such as .text.{name.TrimStart('.')}");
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
        var args = AssemblyText.SplitOperands(operands);
        directive = AssemblyData.NameOf(directive);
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
            case ".hword":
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
            case ".quad":
            case ".8byte":
                foreach (string arg in args)
                {
                    ((IExpandingAssembler)state).Emit(Value(state, arg), directive is ".quad" or ".8byte" ? 8 : 4);
                }
                break;
            case ".ascii":
            case ".asciz":
                // Arduino's avr-as ends each string with its 0, those without a comma between them too.
                foreach (var text in args.SelectMany(AssemblyText.ParseStrings))
                {
                    foreach (int c in text.Concat(".ascii" == directive ? [] : [0])) Emit(state, line, c);
                }
                break;
            case ".space":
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
                state.Data.RequireNoSubsection(args);
                state.History.SwitchTo(AvrSection.Text);
                break;
            case ".data":
                state.Data.RequireNoSubsection(args);
                state.History.SwitchTo(AvrSection.Data);
                break;
            case ".base64":
            case ".float16":
                throw new AssemblerException($"unknown directive {directive}");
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
                foreach (string name in args)
                {
                    state.Globals.Add(name);
                }
                break;
            case ".end":
                state.Ended = true;
                break;
            default:
                if (state.Data.Alignment(directive, args, "0") is { } padding)
                {
                    Align(state, padding);
                    break;
                }
                if (state.History.Directive(directive, () => NamedSection(args))
                    || state.Expander.Directive(directive, args, operands) || state.Data.Directive(directive, args, operands))
                {
                    break;
                }
                throw new AssemblerException($"unknown directive {directive}");
        }
    }

    private static void Align(State state, AssemblyAlignment alignment)
    {
        ref long most = ref state.Alignment[(int)state.Section];
        most = Math.Max(most, alignment.Boundary);
        long count = Aligned(state.Location, alignment.Boundary) - state.Location;
        if (alignment.Most >= count) state.Data.Pad(count, null == alignment.Fill ? 0 : Value(state, alignment.Fill), alignment.Size);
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
        var operands = AssemblyText.SplitOperands(operandText);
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
        var encoder = new InstructionEncoder(state, definition, operands, instructionAddress);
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
    private sealed class InstructionEncoder(State state, InstructionDefinition definition, List<string> operands, long address)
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
                state.Warn($"{Name} with r{r} and {pointerOperand.Trim()}: r{r} is part of {pair}, and the AVR Instruction Set "
                    + $"Manual says the result is undefined when {pair} is incremented or decremented");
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
                string hint = state.Preprocessor.NeedsInclude(text) is { } name ? $": {name} is a name from avr/io.h, so start the program with #include <avr/io.h>" : "";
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
            if (state.Preprocessor.RegisterWithoutIoAddress(state.Expander.Written) is not var (register, address))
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
            state.Warn($"{Name} takes an I/O address, and {register} is a data address, so this reaches another register: {hint}");
            return (int)value;
        }

        /// <summary>The label that an operand starts with, when it is in flash; otherwise null.</summary>
        private string? LabelInFlash(int index)
        {
            string text = operands[index].Trim();
            string name = text[..AvrPreprocessor.NameEnd(text, 0)];
            return state.LabelPlace.TryGetValue(name, out var place) && IsInFlash(place.Section) ? name : null;
        }

        /// <summary>A data address, as a number or as a variable's label.</summary>
        private int DataAddress(int index)
        {
            if (LabelInFlash(index) is { } label)
            {
                state.Warn($"{label} is in {(AvrSection.Text == state.LabelPlace[label].Section ? ".text" : ".progmem.data")}, which is in flash, and {Name} reaches SRAM: put {label} in .data or .bss, or read it with lpm");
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
