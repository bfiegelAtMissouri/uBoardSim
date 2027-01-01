// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Text;
using UBoardSim.Avr;

namespace UBoardSim.Ucsim.Processors;

/// <summary>The part of memory a line's bytes are in: the program and constants in flash (<see cref="Text"/> and
/// <see cref="ReadOnly"/>), variables in SRAM with values (<see cref="Data"/>) and without (<see cref="Bss"/>), code that the
/// start-up code puts in SRAM (<see cref="RamText"/>), and code and both kinds of variables in memory that keeps them in deep
/// sleep, with a third kind there that the start-up code never touches (<see cref="RtcNoInit"/>). <see cref="Fields"/> is in no memory: its labels are
/// the places of a structure's fields, from .struct.</summary>
public enum GnuSection { Text, ReadOnly, Data, Bss, RamText, RtcText, RtcData, RtcBss, RtcNoInit, Fields }

internal static class GnuSections
{
    public static bool IsCode(this GnuSection section) => section is GnuSection.Text or GnuSection.RamText or GnuSection.RtcText;

    /// <summary>Whether a section's variables have no values of their own.</summary>
    public static bool IsWithoutValues(this GnuSection section) => section is GnuSection.Bss or GnuSection.RtcBss or GnuSection.RtcNoInit or GnuSection.Fields;
}

/// <summary>One source line of the listing: its line number, the address of its first byte, its bytes, and its
/// text.</summary>
public sealed record GnuListingLine(int Line, int Address, byte[] Bytes, string Source, GnuSection Section);

/// <summary>A label outside the code: its address and the bytes up to the next one.</summary>
public sealed record GnuVariable(string Name, int Address, int Size, GnuSection Section);

/// <summary>Where the sections start and how large they can be.</summary>
/// <param name="RamTextStart">The address that <paramref name="DataStart"/>'s memory has for instructions, where code in SRAM goes, with the
/// variables after it; 0 for a processor without such sections.</param>
/// <param name="RtcStart">The memory that keeps its values in deep sleep, for code and then variables; 0 for a processor without it.</param>
public sealed record GnuMemoryLayout(int TextStart, int TextEnd, int ReadOnlyStart, int ReadOnlyEnd, int DataStart, int DataEnd, int RamTextStart = 0,
    int RtcStart = 0, int RtcEnd = 0);

/// <summary>A value the assembler put in the program for an instruction that loads it (a literal pool's word), in the source
/// after <paramref name="Line"/>, with the expression it is the value of.</summary>
public sealed record GnuLiteral(int Line, int Address, byte[] Bytes, string Expression);

/// <summary>The result of an assembler in GNU as syntax.</summary>
public sealed class GnuAssemblyResult
{
    /// <summary>The program's bytes with their addresses, by address: .text, .rodata, .data's values, and what goes in SRAM and RTC memory.</summary>
    public required IReadOnlyList<IntelHexBlock> Blocks { get; init; }

    /// <summary>Those of <see cref="Blocks"/> that are code outside flash.</summary>
    public required IReadOnlyList<IntelHexBlock> RamCode { get; init; }

    /// <summary>What the start-up code clears: .bss, and .rtc.bss.</summary>
    public required IReadOnlyList<(int Address, int Size)> Cleared { get; init; }

    /// <summary>The errors and warnings, by line.</summary>
    public required IReadOnlyList<AssemblerMessage> Messages { get; init; }

    /// <summary>One entry for each source line, including blank and comment lines (with no bytes).</summary>
    public required IReadOnlyList<GnuListingLine> Listing { get; init; }

    /// <summary>What macros, repeated blocks, and included files put in the program, in the order of the source.</summary>
    public required IReadOnlyList<ExpandedStatement> Expansions { get; init; }

    /// <summary>The names of the program's macros, in either case.</summary>
    public required IReadOnlySet<string> MacroNames { get; init; }

    /// <summary>The literal pools' values, by address.</summary>
    public required IReadOnlyList<GnuLiteral> Literals { get; init; }

    /// <summary>Labels and .equ/.set symbols with their values.</summary>
    public required IReadOnlyDictionary<string, long> Symbols { get; init; }

    /// <summary>The .global labels of .text, with their addresses as the linker gives them to other files.</summary>
    public required IReadOnlyDictionary<string, long> Functions { get; init; }

    /// <summary>The labels in .rodata, .data, and .bss, by address.</summary>
    public required IReadOnlyList<GnuVariable> Variables { get; init; }

    /// <summary>Whether the program has a global main (or app_main), at <see cref="Start"/>.</summary>
    public required bool HasMain { get; init; }

    /// <summary>The address the program starts at: main, or the first instruction.</summary>
    public required int Start { get; init; }

    /// <summary>The end of .bss (or of .data, without one).</summary>
    public required int VariablesEnd { get; init; }

    public bool Succeeded => Messages.All(message => message.IsWarning);
}

/// <summary>
/// The part of an assembler in GNU as syntax that does not depend on the processor: the preprocessor, statements, labels and
/// numeric local labels, symbols and expressions, sections, and data directives, for one source file. A processor's assembler
/// adds its instructions, its registers' names, and its own directives.
/// <para>
/// Passes over the source go on until every address stays the same; then the last pass reports errors and keeps the bytes.
/// </para>
/// </summary>
public abstract partial class GnuAssembler : IExpandingAssembler
{
    protected sealed class Section(int start, int end)
    {
        public readonly int Start = start;
        public readonly int End = end;
        public readonly List<byte> Bytes = [];
        public long Location = start;
        public long Alignment = 1;
    }

    private const int MostPasses = 60;

    private readonly GnuMemoryLayout layout;
    private readonly GnuLanguage language;
    private readonly GnuPreprocessor preprocessor;
    private readonly AssemblyExpander expander;
    private readonly AssemblyData data;
    private List<AssemblyStatement> statements = [];

    /// <summary>The symbols this pass has come to.</summary>
    private readonly HashSet<string> defined = new(StringComparer.Ordinal);
    private readonly HashSet<string> globals = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (GnuSection Section, int Line)> labels = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> commonSize = new(StringComparer.Ordinal);

    /// <summary>The symbols whose values are addresses: the labels, and what .equ makes of them.</summary>
    private readonly HashSet<string> addresses = new(StringComparer.Ordinal);

    /// <summary>The label that a symbol from .equ is the address of.</summary>
    private readonly Dictionary<string, string> origins = new(StringComparer.Ordinal);

    /// <summary>The addresses of each numeric local label, in source order, from the pass before and from this
    /// one.</summary>
    private Dictionary<int, List<(int Statement, long Address)>> localLabels = [];
    private Dictionary<int, List<(int Statement, long Address)>> localLabelsNow = [];

    private readonly List<AssemblerMessage> messages = [];
    private readonly List<GnuLiteral> literals = [];
    private readonly Dictionary<int, List<byte>> lineBytes = [];
    private readonly Dictionary<int, (int Address, GnuSection Section)> linePlace = [];
    private Section[] sections = [];
    private long dataStart, bssStart, rtcDataStart, rtcBssStart, rtcNoInitStart;
    private bool changed, ended, tooLong;

    /// <param name="readFile">Gives the bytes of a file that the program includes, or null when there is none; null itself when no file
    /// can be had.</param>
    private protected GnuAssembler(GnuMemoryLayout layout, GnuLanguage language, Func<string, byte[]?>? readFile)
    {
        (this.layout, this.language) = (layout, language);
        preprocessor = new GnuPreprocessor(language, readFile, (line, text) => messages.Add(new AssemblerMessage(line, false, text)));
        expander = new AssemblyExpander(this, readFile, countsWithPlus: true);
        data = new AssemblyData(this);
        dataStart = bssStart = layout.DataStart;
        rtcDataStart = rtcBssStart = rtcNoInitStart = layout.RtcStart;
    }

    /// <summary>The symbols as the pass before left them, and with this pass's definitions so far.</summary>
    protected Dictionary<string, long> Symbols { get; } = new(StringComparer.Ordinal);

    /// <summary>Whether this is the pass that reports errors and keeps the bytes, once the addresses are settled.</summary>
    protected bool Last { get; private set; }

    /// <summary>Whether lengths that depend on addresses may only grow from the pass before, which ends lengths that go on
    /// changing one another.</summary>
    protected bool OnlyGrows { get; private set; }

    /// <summary>The number of statements before the one being assembled.</summary>
    protected int StatementIndex => expander.Index;

    /// <summary>The source line being assembled.</summary>
    protected int Line => expander.Line;

    protected Section Here => sections[(int)Current];

    protected long Location => Here.Location;

    // ------------------------------------------------------------------ what the expander uses

    int IExpandingAssembler.Address => (int)Location;

    int IExpandingAssembler.SectionNumber => (int)Current;

    bool IExpandingAssembler.Ended => ended;

    bool IExpandingAssembler.IsLastPass => Last;

    void IExpandingAssembler.StartLine(int line) => linePlace[line] = ((int)Location, Current);

    void IExpandingAssembler.DefineLabel(string name) => DefineLabel(name);

    void IExpandingAssembler.AssembleStatement(string text) => AssembleStatement(text);

    void IExpandingAssembler.Attempt(int line, Action assemble) => Attempt(line, assemble);

    long IExpandingAssembler.Constant(string expression) => Constant(expression);

    long IExpandingAssembler.Value(string expression) => Value(expression);

    void IExpandingAssembler.Emit(long value, int size) => Emit(value, size);

    void IExpandingAssembler.RequireRoom(long count)
    {
        if (Here.End < Location + count - 1)
        {
            throw new AssemblerException($"{count} bytes are more than the memory has left");
        }
    }

    void IExpandingAssembler.StartFields(long place)
    {
        history.SwitchTo(GnuSection.Fields);
        Here.Location = place;
    }

    bool IExpandingAssembler.IsDefined(string symbol) => defined.Contains(symbol);

    void IExpandingAssembler.Warn(string text) => Warn(text);

    List<AssemblyStatement> IExpandingAssembler.Split(IEnumerable<AssemblyLine> lines) => SplitStatements(preprocessor.WithoutBlockComments(lines));

    // ------------------------------------------------------------------ what a processor's assembler gives

    protected abstract void Instruction(string mnemonic, string operands);

    /// <summary>Whether a name is a register's, which no symbol can be.</summary>
    protected abstract bool IsRegisterName(string name);

    /// <summary>Carries out a directive that only this processor's assembler has; false for one it does not know.</summary>
    protected abstract bool ProcessorDirective(string directive, List<string> args, string operands);

    /// <summary>Fills <paramref name="count"/> bytes of code with instructions that do nothing.</summary>
    protected abstract void FillCode(long count);

    protected virtual void BeginPass()
    {
    }

    /// <summary>Called at the end of the source, before the sections' sizes count.</summary>
    protected virtual void EndPass()
    {
    }

    /// <summary>Called for each label defined, with its name.</summary>
    protected virtual void LabelDefined(string name)
    {
    }

    /// <summary>Warns about the line being assembled.</summary>
    protected void Warn(string text)
    {
        if (Last)
        {
            messages.Add(new AssemblerMessage(Line, true, text + expander.Origin));
        }
    }

    /// <summary>A label's address as data holds it, where a processor marks some addresses.</summary>
    protected virtual long Marked(string label, long address) => address;

    /// <summary>The operand of .align without one.</summary>
    protected virtual string DefaultAlignment => "0";

    /// <summary>Whether GNU as has a directive for other processors, and not for this one.</summary>
    protected virtual bool IsOfAnotherProcessor(string directive) => false;

    /// <summary>The program's warnings, once it has assembled.</summary>
    protected virtual IEnumerable<AssemblerMessage> Warnings() => [];

    /// <summary>The line a label is defined on, or null.</summary>
    protected int? LineOfLabel(string name) => labels.TryGetValue(name, out var place) ? place.Line : null;

    protected bool IsGlobal(string name) => globals.Contains(name);

    /// <summary>Whether a name is an instruction's label.</summary>
    protected bool IsCodeLabel(string name) => labels.TryGetValue(name, out var place) && place.Section.IsCode();

    /// <summary>Assembles what follows as if it stood in another section, and comes back.</summary>
    protected void InSection(GnuSection section, Action assemble)
    {
        var current = Current;
        Current = section;
        try
        {
            assemble();
        }
        finally
        {
            Current = current;
        }
    }

    private void Set(string name, long value, bool isAddress)
    {
        changed |= !Symbols.TryGetValue(name, out long before) || before != value;
        Symbols[name] = value;
        defined.Add(name);
        if (isAddress)
        {
            addresses.Add(name);
        }
        else
        {
            addresses.Remove(name);
        }
    }

    protected GnuAssemblyResult Run(string source)
    {
        string[] sourceLines = source.Replace("\r\n", "\n").Split('\n');
        statements = SplitStatements(preprocessor.Process(sourceLines));
        // Each pass knows the addresses of the one before, until they stay the same.
        for (int pass = 0; MostPasses > pass; ++pass)
        {
            OnlyGrows = MostPasses / 2 < pass;
            RunPass();
            if (!changed || tooLong)
            {
                break;
            }
        }
        Last = true;
        RunPass();
        bool succeeded = messages.All(message => message.IsWarning);

        string? main = language.MainNames.FirstOrDefault(labels.ContainsKey);
        bool hasMain = null != main && globals.Contains(main);
        if (null != main && !hasMain)
        {
            messages.Add(new AssemblerMessage(labels[main].Line, true, $"{main} is not .global, so the program starts at its first instruction: add .global {main}"));
        }
        messages.AddRange(Warnings());
        var text = sections[(int)GnuSection.Text];
        var listing = new List<GnuListingLine>();
        for (int i = 0; sourceLines.Length > i; ++i)
        {
            var (address, section) = linePlace.GetValueOrDefault(i + 1);
            byte[] bytes = lineBytes.TryGetValue(i + 1, out var list) && !expander.IsExpanded(i + 1) ? [.. list] : [];
            listing.Add(new GnuListingLine(i + 1, address, bytes, sourceLines[i], section));
        }
        var blocks = !succeeded ? [] : new[] { GnuSection.ReadOnly, GnuSection.Data, GnuSection.RamText, GnuSection.Text, GnuSection.RtcText, GnuSection.RtcData }
            .Where(section => 0 < sections[(int)section].Bytes.Count)
            .Select(section => (Section: section, Block: new IntelHexBlock(sections[(int)section].Start, [.. sections[(int)section].Bytes]))).ToArray();
        return new GnuAssemblyResult
        {
            Blocks = [.. blocks.Select(block => block.Block)],
            RamCode = [.. blocks.Where(block => GnuSection.Text != block.Section && block.Section.IsCode()).Select(block => block.Block)],
            Cleared = [.. new[] { GnuSection.Bss, GnuSection.RtcBss }.Select(section => sections[(int)section])
                .Where(section => section.Start < section.Location).Select(section => (section.Start, (int)section.Location - section.Start))],
            Messages = messages.Distinct().OrderBy(message => message.LineNumber).ToArray(),
            Listing = listing,
            Expansions = expander.Expansions.ToArray(),
            MacroNames = expander.MacroNames,
            Literals = literals,
            Symbols = Symbols,
            Functions = globals.Where(IsCodeLabel).ToDictionary(name => name, name => Marked(name, Symbols[name])),
            Variables = VariablesOf(),
            HasMain = hasMain,
            Start = hasMain ? (int)Symbols[main!] : text.Start,
            VariablesEnd = (int)sections[(int)GnuSection.Bss].Location,
        };
    }

    private List<GnuVariable> VariablesOf()
    {
        var data = labels.Where(label => !label.Value.Section.IsCode() && GnuSection.Fields != label.Value.Section && Symbols.ContainsKey(label.Key))
            .Select(label => (Name: label.Key, Address: Symbols[label.Key], label.Value.Section)).OrderBy(label => label.Address).ToList();
        return data.Select(label =>
        {
            long end = commonSize.TryGetValue(label.Name, out long size) ? label.Address + size
                : data.Where(other => label.Section == other.Section && label.Address < other.Address).Select(other => other.Address)
                    .Append(sections[(int)label.Section].Location).Min();
            return new GnuVariable(label.Name, (int)label.Address, (int)(end - label.Address), label.Section);
        }).ToList();
    }

    private List<AssemblyStatement> SplitStatements(IEnumerable<AssemblyLine> lines) => AssemblyText.SplitStatements(lines, language.CommentStart, ';');

    private void RunPass()
    {
        sections =
        [
            new Section(layout.TextStart, layout.TextEnd) { Alignment = 2 }, new Section(layout.ReadOnlyStart, layout.ReadOnlyEnd),
            new Section((int)dataStart, layout.DataEnd), new Section((int)bssStart, layout.DataEnd),
            new Section(layout.RamTextStart, layout.RamTextStart + layout.DataEnd - layout.DataStart) { Alignment = 2 },
            new Section(layout.RtcStart, layout.RtcEnd) { Alignment = 2 }, new Section((int)rtcDataStart, layout.RtcEnd), new Section((int)rtcBssStart, layout.RtcEnd),
            new Section((int)rtcNoInitStart, layout.RtcEnd), new Section(0, int.MaxValue),
        ];
        history.Restart();
        ended = false;
        changed = false;
        defined.Clear();
        labels.Clear();
        localLabels = localLabelsNow;
        localLabelsNow = [];
        BeginPass();
        try
        {
            expander.Run(statements);
        }
        catch (ProgramTooLongException exception)
        {
            tooLong = true;
            if (Last) messages.Add(new AssemblerMessage(Line, false, exception.Message));
        }
        EndPass();
        foreach (var (number, places) in localLabelsNow)
        {
            changed |= !localLabels.TryGetValue(number, out var before) || !before.SequenceEqual(places);
        }
        // The variables come after the code in SRAM, which GNU as fills up to its alignment.
        var ramText = sections[(int)GnuSection.RamText];
        Place(GnuSection.Data, layout.DataStart + Aligned(ramText.Location, ramText.Alignment) - layout.RamTextStart, ref dataStart);
        Place(GnuSection.Bss, sections[(int)GnuSection.Data].Location, ref bssStart);
        var rtcText = sections[(int)GnuSection.RtcText];
        Place(GnuSection.RtcData, Aligned(rtcText.Location, rtcText.Alignment), ref rtcDataStart);
        Place(GnuSection.RtcBss, sections[(int)GnuSection.RtcData].Location, ref rtcBssStart);
        Place(GnuSection.RtcNoInit, sections[(int)GnuSection.RtcBss].Location, ref rtcNoInitStart);
    }

    /// <summary>Starts a section, in the next pass, at the first address after another one that has its alignment.</summary>
    private void Place(GnuSection section, long after, ref long start)
    {
        long place = Aligned(after, Math.Max(4, sections[(int)section].Alignment));
        changed |= place != start;
        start = place;
    }

    /// <summary>Does something whose mistakes are about a line; only the last pass reports them.</summary>
    protected void Attempt(int line, Action assemble)
    {
        try
        {
            assemble();
        }
        catch (AssemblerException exception)
        {
            if (Last)
            {
                messages.Add(new AssemblerMessage(line, false, exception.Message + expander.Origin));
            }
        }
    }

    protected static long Aligned(long address, long alignment) => (address + alignment - 1) / alignment * alignment;

    private void AssembleStatement(string text)
    {
        foreach (string name in AssemblyText.Labels(text)) DefineLabel(name);
        text = text[AssemblyText.LabelsLength(text)..];
        if (0 == text.Length)
        {
            return;
        }
        if (AssemblyText.Assignment(text) is var (assigned, expression, redefine))
        {
            if ("." == assigned) Directive(".org", expression);
            else DefineSymbol(assigned, expression, redefine);
            return;
        }
        var (word, operands) = AssemblyText.SplitWord(text);
        if (word.StartsWith('.'))
        {
            Directive(word, operands);
        }
        else
        {
            Instruction(word, operands);
        }
    }

    private void DefineLabel(string name)
    {
        if (char.IsAsciiDigit(name[0]))
        {
            int number = int.Parse(name, CultureInfo.InvariantCulture);
            if (!localLabelsNow.TryGetValue(number, out var list))
            {
                localLabelsNow[number] = list = [];
            }
            list.Add((StatementIndex, Location));
            return;
        }
        if (labels.TryGetValue(name, out var place))
        {
            throw new AssemblerException($"symbol \"{name}\" is already defined, on line {place.Line}" +
                (expander.IsInMacro ? ": in a macro, end a label's name with \\@, or use a number, such as 1:" : ""));
        }
        if (defined.Contains(name))
        {
            throw new AssemblerException($"symbol \"{name}\" is already defined");
        }
        labels[name] = (Current, Line);
        expander.NoteLabel();
        Set(name, Location, isAddress: GnuSection.Fields != Current);
        LabelDefined(name);
    }

    private static void RequireSymbolName(string name)
    {
        if (0 == name.Length || !ExpressionEvaluator.IsSymbolStart(name[0]) || name.Any(c => !ExpressionEvaluator.IsSymbolChar(c)))
        {
            throw new AssemblerException($"\"{name}\" is not a valid symbol name");
        }
    }

    protected void DefineSymbol(string name, string expression, bool redefine)
    {
        RequireSymbolName(name);
        if (labels.ContainsKey(name))
        {
            throw new AssemblerException($"symbol \"{name}\" is already defined as a label");
        }
        if (!redefine && defined.Contains(name))
        {
            throw new AssemblerException($"symbol \"{name}\" is already defined");
        }
        var (value, isAddress, _, label) = Evaluate(expression);
        if (null == label)
        {
            origins.Remove(name);
        }
        else
        {
            origins[name] = origins.GetValueOrDefault(label, label);
        }
        Set(name, value, isAddress);
    }

    // ------------------------------------------------------------------ expressions

    /// <summary>An expression's value, whether it is an address (it moves with the program), whether it uses only symbols the
    /// program has already come to, and, for an address, the last label in it, or symbol that
    /// stands for one, as written.</summary>
    protected (long Value, bool IsAddress, bool Known, string? Label) Evaluate(string expression)
    {
        const long Moved = 0x10_0000;
        bool usesAddress = false, known = true;
        string? undefined = null, label = null;
        long Run(long move)
        {
            var evaluator = new ExpressionEvaluator(name =>
            {
                known &= defined.Contains(name);
                if (!Symbols.TryGetValue(name, out long value))
                {
                    undefined ??= name;
                    return null;
                }
                bool address = addresses.Contains(name);
                usesAddress |= address;
                label = address ? name : label;
                return address ? value + move : value;
            }, (number, forward) =>
            {
                usesAddress = true;
                known &= !forward;
                long? address = LocalLabel(number, forward);
                if (null == address)
                {
                    undefined ??= $"{number}{(forward ? 'f' : 'b')}";
                }
                return address + move;
            }, GnuSection.Fields == Current ? Location : Location + move);
            try
            {
                return evaluator.Evaluate(expression);
            }
            catch (AssemblerException) when (null != undefined)
            {
                return 0; // a macro whose header is missing, with its operands in parentheses
            }
        }
        long value = Run(0);
        if (null != undefined)
        {
            throw new AssemblerException(Undefined(undefined));
        }
        usesAddress |= expression.Contains('.');
        bool isAddress = usesAddress && value != Run(Moved);
        return (value, isAddress, known, isAddress ? label : null);
    }

    private string Undefined(string name)
    {
        if (IsRegisterName(name))
        {
            return $"\"{name}\" is a register, where a number or a label goes";
        }
        if (language.Headers.FileThatDefines(name) is { } header)
        {
            return $"{name} is not defined: put #include \"{header}\" at the top of the program";
        }
        return $"\"{name}\" is not defined";
    }

    private long? LocalLabel(int number, bool forward)
    {
        if (forward)
        {
            return localLabels.TryGetValue(number, out var before)
                ? before.Where(label => StatementIndex < label.Statement).Select(label => (long?)label.Address).FirstOrDefault() : null;
        }
        return localLabelsNow.TryGetValue(number, out var now) ? now[^1].Address : null;
    }

    protected long Value(string expression) => Evaluate(expression).Value;

    /// <summary>What a word of data holds for an expression: its value, or a label's address with the processor's mark.</summary>
    protected long DataValue(string expression)
    {
        var (value, _, _, label) = Evaluate(expression);
        return MarkedValue(label, value);
    }

    /// <summary>An address as data holds it, with the mark of the label that <paramref name="symbol"/> is or stands for; a value
    /// without a symbol stays.</summary>
    protected long MarkedValue(string? symbol, long value) => null == symbol ? value : Marked(origins.GetValueOrDefault(symbol, symbol), value);

    /// <summary>A constant that decides a size or an instruction's length, so it cannot use what comes later.</summary>
    protected long Constant(string expression, string hint = "")
    {
        var (value, isAddress, known, _) = Evaluate(expression);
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

    // ------------------------------------------------------------------ bytes

    protected void Emit(long value, int count)
    {
        var section = Here;
        if (section.End < section.Location + count - 1)
        {
            throw new AssemblerException(GnuSection.Text == Current || GnuSection.ReadOnly == Current
                ? "the program is larger than the part of the flash uCSim maps for it"
                : GnuSection.RtcText <= Current ? $"the program's RTC sections are larger than RTC memory, which has {layout.RtcEnd - layout.RtcStart + 1} bytes"
                : GnuSection.RamText == Current ? "the code is larger than SRAM" : "the variables are larger than SRAM");
        }
        if (Current.IsWithoutValues())
        {
            if (0 != value)
            {
                throw new AssemblerException(GnuSection.Fields == Current ? AssemblyData.FieldHasNoValue
                    : GnuSection.Bss == Current ? "a variable in .bss has no value: use .space for its size, or .data for a variable with a value"
                    : GnuSection.RtcNoInit == Current ? "a variable in .rtc_noinit has no value until the program stores one: use .space for its size, or .rtc.data for a variable with a value"
                    : "a variable in .rtc.bss has no value: use .space for its size, or .rtc.data for a variable with a value");
            }
        }
        else if (Last)
        {
            var line = expander.Row?.Bytes;
            if (null == line && !lineBytes.TryGetValue(Line, out line))
            {
                lineBytes[Line] = line = [];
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

    protected void Fill(long count, long value, string directive)
    {
        if (0 > count)
        {
            throw new AssemblerException($"{directive} size cannot be negative");
        }
        if (Here.End < Location + count - 1)
        {
            throw new AssemblerException($"{directive} {count} is larger than the memory left");
        }
        if (Current.IsWithoutValues() && 0 == value)
        {
            Here.Location += count;
            return;
        }
        for (long i = 0; count > i; ++i)
        {
            Emit(value & 0xFF, 1);
        }
    }

    /// <summary>Puts a value for an instruction in the program; the listing shows it after the line, not as the line's own
    /// bytes.</summary>
    protected void EmitLiteral(long value, int count, string expression)
    {
        int address = (int)Location;
        var before = expander.Row;
        var row = expander.Row = new ExpandedStatement(Line, address, (int)Current, "", "");
        Emit(value, count);
        if (Last)
        {
            literals.Add(new GnuLiteral(Line, address, [.. row.Bytes], expression));
        }
        expander.Row = before;
    }

    // ------------------------------------------------------------------ directives

    private void Directive(string directive, string operands)
    {
        var args = AssemblyText.SplitOperands(operands);
        if (IsOfAnotherProcessor(directive))
        {
            throw new AssemblerException($"unknown directive {directive}");
        }
        directive = AssemblyData.NameOf(directive);
        switch (directive)
        {
            case ".byte":
                Numbers(args, 1, "byte");
                break;
            case ".half":
            case ".short":
            case ".hword":
            case ".2byte":
                Numbers(args, 2, "halfword");
                break;
            case ".word":
            case ".long":
            case ".int":
            case ".4byte":
                Numbers(args, 4, "word");
                break;
            case ".dword":
            case ".quad":
            case ".8byte":
                Numbers(args, 8, "doubleword");
                break;
            case ".ascii":
            case ".asciz":
                foreach (string arg in args)
                {
                    foreach (int c in AssemblyText.ParseString(arg))
                    {
                        Emit(c, 1);
                    }
                    if (".ascii" != directive)
                    {
                        Emit(0, 1);
                    }
                }
                break;
            case ".space":
                if (args.Count is < 1 or > 2)
                {
                    throw new AssemblerException($"{directive} takes a size and an optional fill value");
                }
                Fill(Constant(args[0]), 2 == args.Count ? Value(args[1]) : 0, directive);
                break;
            case ".org":
                MoveTo(args);
                break;
            case ".equ":
            case ".set":
            case ".equiv":
                if (2 != args.Count)
                {
                    throw new AssemblerException($"{directive} takes a symbol and a value: {directive} name, value");
                }
                DefineSymbol(args[0], args[1], redefine: ".equiv" != directive);
                break;
            case ".text":
            case ".data":
            case ".bss":
                data.RequireNoSubsection(args);
                history.SwitchTo(".text" == directive ? GnuSection.Text : ".data" == directive ? GnuSection.Data : GnuSection.Bss);
                break;
            case ".comm":
            case ".lcomm":
                Common(directive, args);
                break;
            case ".global":
                foreach (string name in args)
                {
                    globals.Add(name);
                }
                break;
            case ".nop":
                Instruction("nop", "");
                break;
            case ".end":
                ended = true;
                break;
            default:
                if (data.Alignment(directive, args, DefaultAlignment) is { } alignment)
                {
                    Align(alignment);
                    break;
                }
                if (!history.Directive(directive, () => NamedSection(args)) && !expander.Directive(directive, args, operands) && !ProcessorDirective(directive, args, operands) && !data.Directive(directive, args, operands))
                {
                    throw new AssemblerException($"unknown directive {directive}");
                }
                break;
        }
    }

    private static GnuSection? SectionNamed(string name)
    {
        foreach (var (prefix, section) in new[]
        {
            (".text", GnuSection.Text), (".rodata", GnuSection.ReadOnly), (".srodata", GnuSection.ReadOnly), (".data", GnuSection.Data),
            (".sdata", GnuSection.Data), (".bss", GnuSection.Bss), (".sbss", GnuSection.Bss),
        })
        {
            if (prefix == name || name.StartsWith(prefix + ".", StringComparison.Ordinal))
            {
                return section;
            }
        }
        return null;
    }

    private void Numbers(List<string> args, int size, string what)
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
                value = DataValue(arg);
            }
            catch (AssemblerException) when (!Last)
            {
                value = 0; // a label further down, which the next pass knows
            }
            if (8 > size && (-(1L << (8 * size - 1)) > value || (1L << (8 * size)) <= value))
            {
                throw new AssemblerException($"{what} value {value} is out of range ({-(1L << (8 * size - 1))} to {(1L << (8 * size)) - 1})");
            }
            Emit(value, size);
        }
    }

    private void Align(AssemblyAlignment alignment)
    {
        Here.Alignment = Math.Max(Here.Alignment, alignment.Boundary);
        long count = Aligned(Location, alignment.Boundary) - Location;
        if (alignment.Most < count) return;
        if (null != alignment.Fill || !Current.IsCode())
        {
            data.Pad(count, null == alignment.Fill ? 0 : Value(alignment.Fill), alignment.Size);
            return;
        }
        if (0 != (count & 1))
        {
            Emit(0, 1);
        }
        FillCode(count & ~1);
    }

    /// <summary>.org, or an assignment to the dot: goes on at a place from the start of the section, or at an address in it.</summary>
    private void MoveTo(List<string> args)
    {
        if (args.Count is < 1 or > 2)
        {
            throw new AssemblerException(".org takes a place, and a value for the bytes before it");
        }
        var (place, isAddress, known, _) = Evaluate(args[0]);
        if (!known)
        {
            throw new AssemblerException($"\"{args[0]}\" must use only symbols defined above it");
        }
        long address = isAddress ? place : Here.Start + place;
        if (Location > address)
        {
            throw new AssemblerException($".org cannot move backward, to 0x{address:X} from 0x{Location:X}");
        }
        Fill(address - Location, 2 == args.Count ? Value(args[1]) : 0, ".org");
    }

    private void Common(string directive, List<string> args)
    {
        if (args.Count is < 2 or > 3)
        {
            throw new AssemblerException($"{directive} takes a name and a size: {directive} name, size");
        }
        RequireSymbolName(args[0]);
        long size = Constant(args[1]), alignment = 3 == args.Count ? Constant(args[2]) : 4;
        if (0 >= alignment || 0 != (alignment & (alignment - 1)))
        {
            throw new AssemblerException($"{directive} needs a power of 2 for its alignment");
        }
        InSection(GnuSection.Bss, () =>
        {
            Here.Alignment = Math.Max(Here.Alignment, alignment);
            Fill(Aligned(Location, alignment) - Location, 0, directive);
            DefineLabel(args[0]);
            commonSize[args[0]] = size;
            Fill(size, 0, directive);
        });
    }

    /// <summary>The program as Intel HEX, in the layout GNU objcopy writes: extended linear address records and
    /// 16 bytes to a line, and a record with the program's <paramref name="start"/> address.</summary>
    public static string ToIntelHex(IEnumerable<IntelHexBlock> blocks, int start)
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
        Record(0, 5, [(byte)(start >> 24), (byte)(start >> 16), (byte)(start >> 8), (byte)start]);
        Record(0, 1, []);
        return text.ToString();
    }
}
