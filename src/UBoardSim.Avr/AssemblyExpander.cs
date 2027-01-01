// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Using as (the GNU assembler's manual), sections "Macro", "Altmacro", "Rept", "Irp", "Irpc", "If", and "Include".

using System.Text;
using System.Text.RegularExpressions;

namespace UBoardSim.Avr;

/// <summary>A line for the assembler, with its number in the source. A line of an included file has the number of the line that
/// includes it, and in <paramref name="From"/> its own place. <paramref name="Written"/> is the line before a preprocessor changed
/// it.</summary>
public readonly record struct AssemblyLine(int Line, string Text, string? From, string Written);

/// <summary>One statement: a source line can hold several. One that is not written on its line has where it is in
/// <paramref name="From"/>, such as "macro wait, line 12". <paramref name="Written"/> is its whole line before a preprocessor changed
/// it, and for one with a macro's values, the line that gives them too.</summary>
public sealed record AssemblyStatement(int Line, string Text, string? From, string Written)
{
    /// <summary>The place alone, such as "line 12" or "delay.inc, line 3".</summary>
    public string? Place => From?[(From.StartsWith("macro ", StringComparison.Ordinal) || '.' == From[0] ? From.IndexOf(", ", StringComparison.Ordinal) + 2 : 0)..];
}

/// <summary>What a statement that is not in the source itself, but comes from a macro, a repeated block, or an included file, puts in
/// the program: the source line that brought it in, its address and bytes, its text, and where it is written.</summary>
/// <param name="Section">The section's number in its assembler.</param>
public sealed class ExpandedStatement(int line, int address, int section, string text, string from)
{
    public int Line => line;

    public int Address => address;

    public int Section => section;

    public string Text => text;

    public string From => from;

    public List<byte> Bytes { get; } = [];

    public bool HasLabel { get; set; }
}

/// <summary>The assembler whose statements an <see cref="AssemblyExpander"/> brings in.</summary>
public interface IExpandingAssembler
{
    /// <summary>The address and section of the next byte.</summary>
    int Address { get; }

    int SectionNumber { get; }

    /// <summary>Whether .end has come.</summary>
    bool Ended { get; }

    /// <summary>Whether this pass gives the bytes.</summary>
    bool IsLastPass { get; }

    /// <summary>The first statement of a source line starts.</summary>
    void StartLine(int line);

    void DefineLabel(string name);

    void AssembleStatement(string text);

    /// <summary>Does something whose mistakes are about a line.</summary>
    void Attempt(int line, Action assemble);

    /// <summary>The value of an expression of symbols defined above it.</summary>
    long Constant(string expression);

    /// <summary>The value of an expression, whose symbols can also come later.</summary>
    long Value(string expression);

    /// <summary>Puts the low <paramref name="size"/> bytes of a value in the program, the lowest first.</summary>
    void Emit(long value, int size);

    /// <summary>Refuses more bytes than the memory has left.</summary>
    void RequireRoom(long count);

    /// <summary>Goes on in no memory at all, at <paramref name="place"/>, where labels are the places of a structure's fields.</summary>
    void StartFields(long place);

    /// <summary>Whether a symbol is defined so far in this pass.</summary>
    bool IsDefined(string symbol);

    void Warn(string text);

    /// <summary>Removes the comments, and splits the lines into statements.</summary>
    List<AssemblyStatement> Split(IEnumerable<AssemblyLine> lines);
}

/// <summary>Ends the assembly of a program that grows without end.</summary>
public sealed class ProgramTooLongException(string message) : Exception(message);

/// <summary>The directives of GNU as that decide which statements are assembled, and how often: macros, repeated blocks, conditions,
/// and included files. Each pass carries them out again, for a condition can depend on symbols.</summary>
/// <param name="readFile">Gives the bytes of a file that the program includes, or null when there is none; null itself when no file
/// can be had.</param>
/// <param name="countsWithPlus">Whether \+ in a macro or a repeated block is how often it has been used so far, as it is from GNU as 2.43 on.</param>
public sealed partial class AssemblyExpander(IExpandingAssembler assembler, Func<string, byte[]?>? readFile, bool countsWithPlus)
{
    private const int MostNested = 100, MostStatements = 300_000;

    /// <summary>An .if and what follows it: whether its statements are used now, whether some part of it was, and whether the
    /// statements around it are.</summary>
    private sealed class Condition(AssemblyStatement start, bool active, bool outer)
    {
        public readonly AssemblyStatement Start = start;
        public readonly bool Outer = outer;
        public bool Active = active;
        public bool Taken = active;
        public bool Else;
    }

    private sealed record MacroParameter(string Name, string Default, bool Required, bool TakesRest);

    private sealed record Macro(string Name, IReadOnlyList<MacroParameter> Parameters, IReadOnlyList<AssemblyStatement> Body);

    private readonly Dictionary<string, Macro> macros = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> macroNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<AssemblyStatement>> includedFiles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]> includedBytes = new(StringComparer.Ordinal);

    /// <summary>How often this pass has used each macro.</summary>
    private readonly Dictionary<string, int> uses = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ExpandedStatement> rows = [];

    /// <summary>The source lines that bring in others, known from the pass before.</summary>
    private readonly HashSet<int> expandedLines = [];
    private int macrosRun, localsMade;

    /// <summary>Whether .altmacro is in effect.</summary>
    private bool alternate;
    private AssemblyStatement? current;

    /// <summary>The names of the program's macros, in either case.</summary>
    public IReadOnlySet<string> MacroNames => macroNames;

    /// <summary>What the statements put in the program, in the order of the source.</summary>
    public IEnumerable<ExpandedStatement> Expansions => rows.Where(row => 0 < row.Bytes.Count || row.HasLabel);

    /// <summary>The source line being assembled.</summary>
    public int Line => current?.Line ?? 0;

    /// <summary>The line of the statement being assembled, as written.</summary>
    public string Written => current?.Written ?? "";

    /// <summary>The number of statements before the one being assembled.</summary>
    public int Index { get; private set; }

    /// <summary>The row of the statement being assembled, or null when its bytes are its source line's.</summary>
    public ExpandedStatement? Row { get; set; }

    /// <summary>Where the statement is written, for a message, when that is not on its line.</summary>
    public string Origin => null == current?.From ? "" : $" ({current.From})";

    public bool IsInMacro => true == current?.From?.StartsWith("macro ", StringComparison.Ordinal);

    /// <summary>Whether a source line's bytes are in <see cref="Expansions"/>.</summary>
    public bool IsExpanded(int line) => expandedLines.Contains(line);

    /// <summary>Assembles a program's statements once.</summary>
    public void Run(IReadOnlyList<AssemblyStatement> statements)
    {
        macros.Clear();
        uses.Clear();
        rows.Clear();
        macrosRun = localsMade = 0;
        alternate = false;
        Index = -1;
        (Row, current) = (null, null);
        AssembleAll(statements, 0);
        ++Index;
        Row = null;
    }

    /// <summary>Assembles statements in order, with those that their macros, blocks, and files bring in.</summary>
    private void AssembleAll(IReadOnlyList<AssemblyStatement> list, int depth)
    {
        if (MostNested < depth)
        {
            throw new ProgramTooLongException("macros, blocks, or files are nested more than 100 deep: does a macro use itself without an .if that ends it?");
        }
        var conditions = new Stack<Condition>();
        for (int i = 0; list.Count > i && !assembler.Ended; ++i)
        {
            var statement = list[i];
            if (MostStatements < ++Index)
            {
                throw TooManyStatements();
            }
            Begin(statement, 0 == i || list[i - 1].Line != statement.Line);
            string text = statement.Text.Trim();
            bool used = 0 == conditions.Count || conditions.Peek().Active;
            int labelsEnd = AssemblyText.LabelsLength(text);
            var (word, operands) = AssemblyText.SplitWord(text[labelsEnd..]);
            if (IsConditional(word))
            {
                assembler.Attempt(statement.Line, () =>
                {
                    if (used) DefineLabels(text[..labelsEnd]);
                    Decide(word, operands, conditions, statement, used);
                });
                continue;
            }
            if (!used) continue;
            if (EndOf(word) is { } ends)
            {
                int end = BlockEnd(list, i, ends);
                if (0 > end)
                {
                    assembler.Attempt(statement.Line, () => throw new AssemblerException($"this {word} has no {(".macro" == word ? ".endm" : ".endr")}"));
                    return;
                }
                var body = list.Skip(i + 1).Take(end - i - 1).ToArray();
                assembler.Attempt(statement.Line, () =>
                {
                    DefineLabels(text[..labelsEnd]);
                    if (".macro" == word) DefineMacro(operands, body);
                    else Repeat(word, operands, body, depth);
                });
                i = end;
                continue;
            }
            if (".exitm" == word)
            {
                if (0 == depth) assembler.Attempt(statement.Line, () => throw new AssemblerException(".exitm is outside a macro"));
                else return;
                continue;
            }
            assembler.Attempt(statement.Line, () =>
            {
                if (macros.TryGetValue(word, out var macro))
                {
                    DefineLabels(text[..labelsEnd]);
                    AssembleAll(Expanded(macro, operands), depth + 1);
                }
                else if (".include" == word)
                {
                    DefineLabels(text[..labelsEnd]);
                    AssembleAll(Included(operands), depth + 1);
                }
                else
                {
                    assembler.AssembleStatement(text);
                }
            });
        }
        if (0 < conditions.Count && !assembler.Ended)
        {
            Begin(conditions.Peek().Start, false);
            assembler.Attempt(Line, () => throw new AssemblerException("this .if has no .endif"));
        }
    }

    private static ProgramTooLongException TooManyStatements() =>
        new($"the program has more than {MostStatements:N0} statements after its macros and .rept blocks: does one repeat without end?");

    /// <summary>Makes a statement the one being assembled.</summary>
    private void Begin(AssemblyStatement statement, bool startsLine)
    {
        current = statement;
        if (null != statement.From) expandedLines.Add(Line);
        else if (startsLine) assembler.StartLine(Line);
        // What follows a macro on its line has a row of its own too, for the line's bytes are no longer in one piece.
        Row = expandedLines.Contains(Line) ? new ExpandedStatement(Line, assembler.Address, assembler.SectionNumber, statement.Text.Trim(), statement.From ?? "") : null;
        if (null != Row && assembler.IsLastPass) rows.Add(Row);
    }

    /// <summary>A label is defined in the statement being assembled.</summary>
    public void NoteLabel()
    {
        if (null != Row && null != current?.From) Row.HasLabel = true;
    }

    private void DefineLabels(string text)
    {
        foreach (string name in AssemblyText.Labels(text)) assembler.DefineLabel(name);
    }

    // ------------------------------------------------------------------ conditions

    private static bool IsConditional(string word) => word is ".else" or ".elseif" or ".endif" || StartsCondition(word);

    private static bool StartsCondition(string word) => word is ".if" or ".ifdef" or ".ifndef" or ".ifnotdef" or ".ifb" or ".ifnb" or ".ifc" or ".ifnc"
        or ".ifeqs" or ".ifnes" or ".ifeq" or ".ifne" or ".ifgt" or ".ifge" or ".iflt" or ".ifle";

    private void Decide(string word, string operands, Stack<Condition> conditions, AssemblyStatement statement, bool used)
    {
        if (StartsCondition(word))
        {
            var started = new Condition(statement, false, used);
            conditions.Push(started);
            if (used) started.Active = started.Taken = Holds(word, operands);
            return;
        }
        if (0 == conditions.Count)
        {
            throw new AssemblerException($"{word} without .if");
        }
        if (".endif" == word)
        {
            conditions.Pop();
            return;
        }
        var condition = conditions.Peek();
        if (condition.Else)
        {
            throw new AssemblerException($"{word} after .else");
        }
        condition.Else = ".else" == word;
        bool open = condition.Outer && !condition.Taken;
        condition.Active = false;
        condition.Active = open && (condition.Else || Holds(".if", operands));
        condition.Taken |= condition.Active;
    }

    private bool Holds(string word, string operands)
    {
        switch (word)
        {
            case ".ifdef":
                return assembler.IsDefined(operands);
            case ".ifndef":
            case ".ifnotdef":
                return !assembler.IsDefined(operands);
            case ".ifb":
                return 0 == operands.Length;
            case ".ifnb":
                return 0 < operands.Length;
            case ".ifc":
            case ".ifnc":
            case ".ifeqs":
            case ".ifnes":
            {
                var texts = AssemblyText.SplitOperands(operands);
                if (2 != texts.Count)
                {
                    throw new AssemblerException($"{word} compares two texts, with a comma between them");
                }
                return (texts[0].Trim('\'') == texts[1].Trim('\'')) == word is ".ifc" or ".ifeqs";
            }
        }
        long value = assembler.Constant(operands);
        return word switch
        {
            ".ifeq" => 0 == value, ".ifgt" => 0 < value, ".ifge" => 0 <= value, ".iflt" => 0 > value, ".ifle" => 0 >= value, _ => 0 != value,
        };
    }

    // ------------------------------------------------------------------ blocks

    /// <summary>The directives that end the block a directive starts, or null for one that starts none.</summary>
    private static string[]? EndOf(string word) => word switch
    {
        ".macro" => [".endm", ".endmacro"],
        ".rept" or ".rep" or ".irp" or ".irpc" => [".endr"],
        _ => null,
    };

    private static int BlockEnd(IReadOnlyList<AssemblyStatement> list, int start, string[] ends)
    {
        int depth = 0;
        for (int i = start; list.Count > i; ++i)
        {
            string text = list[i].Text.Trim();
            string word = AssemblyText.SplitWord(text[AssemblyText.LabelsLength(text)..]).Word;
            if (EndOf(word) is { } inner && inner[0] == ends[0]) ++depth;
            else if (ends.Contains(word) && 0 == --depth) return i;
        }
        return -1;
    }

    private void Repeat(string word, string operands, IReadOnlyList<AssemblyStatement> body, int depth)
    {
        if (word is ".rept" or ".rep")
        {
            long count = assembler.Constant(operands);
            if (0 > count)
            {
                throw new AssemblerException(".rept needs a count that is not negative");
            }
            var again = body.Select(statement => InBody(statement, statement.Text, ".rept")).ToArray();
            var all = new List<AssemblyStatement>();
            if (0 < again.Length && MostStatements / again.Length < count) throw TooManyStatements();
            var nothing = new Dictionary<string, string>();
            bool counts = countsWithPlus && again.Any(statement => statement.Text.Contains("\\+", StringComparison.Ordinal));
            for (long k = 0; count > k && 0 < again.Length; ++k)
            {
                all.AddRange(counts ? body.Select(statement => InBody(statement, Substituted(statement.Text, nothing, null, k), ".rept")) : again);
            }
            AssembleAll(all, depth + 1);
            return;
        }
        string scrubbed = Scrubbed(operands);
        int nameEnd = NameEnd(scrubbed, 0);
        if (0 == nameEnd)
        {
            throw new AssemblerException($"{word} needs a name, and the values it takes one after another");
        }
        string name = scrubbed[..nameEnd], rest = scrubbed[nameEnd..].TrimStart(' ', ',');
        var values = ".irpc" == word ? rest.Trim('"').Select(c => c.ToString()).ToList() : Arguments(rest);
        if (0 == values.Count) values.Add("");
        AssembleAll(values.SelectMany((value, k) =>
        {
            var given = new Dictionary<string, string>(StringComparer.Ordinal) { [name] = value };
            return body.Select(statement => InBody(statement, Substituted(statement.Text, given, null, k), word));
        }).ToArray(), depth + 1);
    }

    /// <summary>A statement of a macro's or block's body, on the line that uses it.</summary>
    private AssemblyStatement InBody(AssemblyStatement statement, string text, string what) =>
        new(Line, text, $"{what}, {Place(statement)}", text == statement.Text ? statement.Written : $"{statement.Written} {Written}");

    /// <summary>Where a statement itself is written.</summary>
    private static string Place(AssemblyStatement statement) => statement.Place ?? $"line {statement.Line}";

    // ------------------------------------------------------------------ macros

    private void DefineMacro(string operands, IReadOnlyList<AssemblyStatement> body)
    {
        int end = 0;
        while (operands.Length > end && ExpressionEvaluator.IsSymbolChar(operands[end])) ++end;
        if (0 == end)
        {
            throw new AssemblerException(".macro needs a name");
        }
        string name = operands[..end];
        if (macros.ContainsKey(name))
        {
            throw new AssemblerException($"macro {name} is already defined");
        }
        var parameters = new List<MacroParameter>();
        foreach (string text in Arguments(Scrubbed(operands[end..].TrimStart(' ', '\t', ',')), asWritten: true))
        {
            int nameEnd = NameEnd(text, 0), equals = text.IndexOf('=');
            string marks = (0 > equals ? text : text[..equals])[nameEnd..];
            if (0 == nameEnd || marks is not ("" or ":req" or ":vararg"))
            {
                throw new AssemblerException($"\"{text}\" is not a parameter: write its name, with =value for a default, :req, or :vararg");
            }
            if (parameters.Any(parameter => text[..nameEnd] == parameter.Name))
            {
                throw new AssemblerException($"macro {name} has two parameters named {text[..nameEnd]}");
            }
            parameters.Add(new MacroParameter(text[..nameEnd], 0 > equals ? "" : Given(text[(equals + 1)..]), ":req" == marks, ":vararg" == marks));
        }
        macros[name] = new Macro(name, parameters, body);
        macroNames.Add(name);
    }

    private AssemblyStatement[] Expanded(Macro macro, string operands)
    {
        string number = (macrosRun++).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var given = new Dictionary<string, string>(StringComparer.Ordinal);
        string text = Scrubbed(operands);
        int next = 0;
        for (int at = 0; text.Length > at;)
        {
            int nameEnd = NameEnd(text, at);
            string value;
            if (nameEnd > at && text.Length > nameEnd && '=' == text[nameEnd] && (text.Length <= nameEnd + 1 || '=' != text[nameEnd + 1]))
            {
                string key = text[at..nameEnd];
                if (macro.Parameters.FirstOrDefault(parameter => key == parameter.Name) is not { } named)
                {
                    throw new AssemblerException($"macro {macro.Name} has no parameter {key}{ParametersOf(macro)}");
                }
                if (alternate)
                {
                    throw new AssemblerException($"after .altmacro, a macro takes its values by their order alone, without {key}={ParametersOf(macro)}");
                }
                at = nameEnd + 1;
                value = named.TakesRest ? text[at..] : Argument(text, ref at);
                if (named.TakesRest) at = text.Length;
                given[key] = named.TakesRest ? Unquoted(value) : Given(value);
            }
            else
            {
                if (macro.Parameters.Count <= next)
                {
                    throw new AssemblerException($"macro {macro.Name} takes {(0 == macro.Parameters.Count ? "no" : $"at most {macro.Parameters.Count}")} value{(1 == macro.Parameters.Count ? "" : "s")}{ParametersOf(macro)}");
                }
                var parameter = macro.Parameters[next++];
                value = parameter.TakesRest ? text[at..] : Given(Argument(text, ref at));
                if (parameter.TakesRest) at = text.Length;
                if (0 < value.Length) given[parameter.Name] = value;
            }
            if (text.Length > at && text[at] is ',' or ' ') ++at;
        }
        foreach (var parameter in macro.Parameters.Where(parameter => !given.TryGetValue(parameter.Name, out string? value) || 0 == value.Length))
        {
            if (parameter.Required)
            {
                throw new AssemblerException($"macro {macro.Name} needs a value for {parameter.Name}{ParametersOf(macro)}");
            }
            given[parameter.Name] = parameter.Default;
        }
        int count = uses.GetValueOrDefault(macro.Name);
        uses[macro.Name] = count + 1;
        var body = new List<AssemblyStatement>();
        foreach (var statement in macro.Body)
        {
            string line = statement.Text;
            if (alternate) line = WithoutLocals(line, given);
            body.Add(InBody(statement, Substituted(line, given, number, count), $"macro {macro.Name}"));
        }
        return [.. body];
    }

    /// <summary>A statement of a macro's body without its LOCAL, whose names each get a label of this use of the macro
    /// alone.</summary>
    private string WithoutLocals(string text, Dictionary<string, string> given)
    {
        // The labels before it can have \@ and the like in them still.
        var local = LocalNames().Match(text);
        if (!local.Success) return text;
        foreach (string name in local.Groups[2].Value.Split([',', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (name.Length != NameEnd(name, 0))
            {
                throw new AssemblerException($"\"{name}\" is not a name: LOCAL takes names of labels, with commas between them");
            }
            if (!given.TryAdd(name, $".LL{++localsMade:x4}"))
            {
                throw new AssemblerException($"LOCAL {name}: the macro has a parameter or another LOCAL of this name");
            }
        }
        return local.Groups[1].Value;
    }

    [GeneratedRegex(@"^((?:\s*[^\s"":]+\s*:)*)\s*LOCAL\s+(.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LocalNames();

    private static string ParametersOf(Macro macro) =>
        0 == macro.Parameters.Count ? "" : $": {macro.Name} {string.Join(", ", macro.Parameters.Select(parameter => parameter.Name))}";

    /// <summary>Puts the values in the places of \name, the count of macros so far in that of \@, and how often this one was used in that of \+; \() is nothing, and ends a
    /// name. After .altmacro a name needs no \, in a text in quotes either, and an &amp; beside a name joins it to what is there; it
    /// goes away.</summary>
    private string Substituted(string text, Dictionary<string, string> given, string? number, long count)
    {
        if (!alternate && !text.Contains('\\')) return text;
        if (alternate && text.Contains('&')) text = Scrubbed(text);
        var result = new StringBuilder();
        for (int i = 0; text.Length > i;)
        {
            char mark = text[i];
            bool marked = '\\' == mark || (alternate && '&' == mark);
            if (!marked && !(alternate && ExpressionEvaluator.IsSymbolStart(mark)))
            {
                result.Append(text[i++]);
                continue;
            }
            char next = text.Length > i + 1 ? text[i + 1] : '\0';
            if ('\\' == mark && '@' == next && null != number)
            {
                result.Append(number);
                i += 2;
                continue;
            }
            if (countsWithPlus && '\\' == mark && '+' == next)
            {
                result.Append(count);
                i += 2;
                continue;
            }
            if ('\\' == mark && '(' == next && text.Length > i + 2 && ')' == text[i + 2])
            {
                i += 3;
                continue;
            }
            int start = marked ? i + 1 : i, end = NameEnd(text, start);
            bool joins = alternate && end > start && text.Length > end && '&' == text[end];
            if (end > start && given.TryGetValue(text[start..end], out string? value))
            {
                result.Append(value);
            }
            else if ('&' == mark)
            {
                result.Append(text, i, end - i + (joins ? 1 : 0));
            }
            else
            {
                if ('\\' == mark && end == start) end = Math.Min(text.Length, start + 1);
                result.Append(text, i, end - i);
            }
            i = joins ? end + 1 : end;
        }
        return result.ToString();
    }

    private static int NameEnd(string text, int start)
    {
        int end = start;
        if (text.Length > end && ExpressionEvaluator.IsSymbolStart(text[end]))
        {
            while (text.Length > end && ExpressionEvaluator.IsSymbolChar(text[end])) ++end;
        }
        return end;
    }

    /// <summary>A text without the spaces that mean nothing to GNU as, which are all but those between two names or numbers: a space
    /// that is left separates values.</summary>
    private static string Scrubbed(string text)
    {
        var result = new StringBuilder();
        for (int i = 0; text.Length > i;)
        {
            if ('"' == text[i] || '\'' == text[i])
            {
                int end = AssemblyText.QuotedEnd(text, i);
                result.Append(text, i, end - i);
                i = end;
                continue;
            }
            if (!char.IsWhiteSpace(text[i]))
            {
                result.Append(text[i++]);
                continue;
            }
            while (text.Length > i && char.IsWhiteSpace(text[i])) ++i;
            if (0 < result.Length && text.Length > i && JoinsWords(result[^1]) && JoinsWords(text[i])) result.Append(' ');
        }
        return result.ToString();
    }

    private static bool JoinsWords(char c) => ExpressionEvaluator.IsSymbolChar(c) || c is '\\' or '"' or '%';

    /// <summary>The value at a place of a scrubbed text, up to a comma or space outside parentheses and quotes, and after .altmacro
    /// outside &lt;...&gt; too.</summary>
    private string Argument(string text, ref int at)
    {
        int start = at, depth = 0;
        while (text.Length > at)
        {
            char c = text[at];
            if ('"' == c)
            {
                at = AssemblyText.QuotedEnd(text, at);
                continue;
            }
            if (alternate && '<' == c && (start == at || '=' == text[at - 1]))
            {
                at = BracketsEnd(text, at);
                continue;
            }
            if (0 == depth && c is ',' or ' ') break;
            depth += '(' == c ? 1 : ')' == c ? -1 : 0;
            ++at;
        }
        return text[start..at];
    }

    /// <summary>The place after the &gt; that ends the &lt; at <paramref name="start"/>. A ! takes the next character as it is.</summary>
    private static int BracketsEnd(string text, int start)
    {
        int depth = 0;
        for (int at = start; text.Length > at; ++at)
        {
            if ('!' == text[at]) ++at;
            else if ('<' == text[at]) ++depth;
            else if ('>' == text[at] && 0 == --depth) return at + 1;
        }
        throw new AssemblerException("this < has no > that ends the value: write !< for the character itself");
    }

    /// <summary>What a value given to a macro stands for. After .altmacro, %expression is its number in decimal, &lt;text&gt; the text,
    /// with !x for the character x, and a text in quotes keeps them.</summary>
    private string Given(string value)
    {
        if (!alternate) return Unquoted(value);
        if (value.StartsWith('%'))
        {
            return assembler.Constant(value[1..]).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        bool quoted = value.StartsWith('"');
        if (!quoted && !value.StartsWith('<')) return value;
        var result = new StringBuilder();
        for (int i = quoted ? 0 : 1; value.Length - (quoted ? 0 : 1) > i; ++i)
        {
            if ('!' == value[i] && value.Length > i + 1) ++i;
            result.Append(value[i]);
        }
        return result.ToString();
    }

    private List<string> Arguments(string text, bool asWritten = false)
    {
        var values = new List<string>();
        for (int at = 0; text.Length > at;)
        {
            string value = Argument(text, ref at);
            values.Add(asWritten ? value : Given(value));
            if (text.Length > at) ++at;
        }
        return values;
    }

    private static string Unquoted(string text) => 2 <= text.Length && '"' == text[0] && '"' == text[^1] ? text[1..^1] : text;

    private List<AssemblyStatement> Included(string operands)
    {
        string name = FileName(operands, ".include \"delay.inc\"");
        if (!includedFiles.TryGetValue(name, out var statements))
        {
            string text = IncludedFiles.Text(readFile?.Invoke(name) ?? throw new AssemblerException(IncludedFiles.Missing(name, readFile)));
            includedFiles[name] = statements = assembler.Split(text.Replace("\r\n", "\n").Split('\n')
                .Select((line, index) => new AssemblyLine(0, line, $"{name}, line {index + 1}", line)));
        }
        return statements.Select(statement => statement with { Line = Line }).ToList();
    }

    private static string FileName(string operand, string example)
    {
        string name = operand.Trim('"');
        return 0 < name.Length && name != operand ? name : throw new AssemblerException($"{example.Split(' ')[0]} needs a file's name in quotes: {example}");
    }

    /// <summary>.incbin: a file's bytes, from a place in it, and as many as it says.</summary>
    private void IncludeBytes(List<string> args)
    {
        if (args.Count is < 1 or > 3)
        {
            throw new AssemblerException(".incbin takes a file's name, and then how many of its bytes to skip and how many to take");
        }
        string name = FileName(args[0], ".incbin \"table.bin\"");
        if (!includedBytes.TryGetValue(name, out byte[]? file))
        {
            includedBytes[name] = file = readFile?.Invoke(name) ?? throw new AssemblerException(IncludedFiles.Missing(name, readFile));
        }
        long skipped = 1 < args.Count && 0 < args[1].Length ? assembler.Constant(args[1]) : 0;
        long count = 2 < args.Count ? assembler.Constant(args[2]) : file.Length - skipped;
        if (2 < args.Count && 0 == count)
        {
            throw new AssemblerException(".incbin cannot take 0 bytes: the GNU assembler takes the whole rest of the file for that");
        }
        if (0 > skipped || 0 > count || file.Length - skipped < count)
        {
            throw new AssemblerException($"{name} has {file.Length} bytes, so .incbin cannot skip {skipped} and take {count}");
        }
        assembler.RequireRoom(count);
        foreach (byte value in file.AsSpan((int)skipped, (int)count)) assembler.Emit(value, 1);
    }

    // ------------------------------------------------------------------ other directives

    /// <summary>Carries out a directive about macros or messages; false for another.</summary>
    public bool Directive(string directive, List<string> args, string operands)
    {
        switch (directive)
        {
            case ".purgem":
                foreach (string name in args)
                {
                    if (!macros.Remove(name)) throw new AssemblerException($"there is no macro {name}");
                }
                return true;
            case ".incbin":
                IncludeBytes(args);
                return true;
            case ".weakref":
                if (2 != args.Count) throw new AssemblerException(".weakref takes a new name and a symbol: .weakref name, symbol");
                assembler.AssembleStatement($".set {args[0]}, {args[1]}");
                return true;
            case ".fail":
                // GNU as warns from 500 on, and stops for less.
                if (500 > assembler.Constant(operands)) throw new AssemblerException($".fail {operands}");
                assembler.Warn($".fail {operands}");
                return true;
            case ".error":
            case ".err":
                throw new AssemblerException(0 == operands.Length ? $"{directive} stops the assembly here" : operands.Trim('"'));
            case ".warning":
                assembler.Warn(0 == operands.Length ? ".warning" : operands.Trim('"'));
                return true;
            case ".endm":
            case ".endmacro":
                throw new AssemblerException($"{directive} without .macro");
            case ".endr":
                throw new AssemblerException(".endr without .rept");
            case ".altmacro":
            case ".noaltmacro":
                alternate = ".altmacro" == directive;
                return true;
            default:
                return false;
        }
    }
}
