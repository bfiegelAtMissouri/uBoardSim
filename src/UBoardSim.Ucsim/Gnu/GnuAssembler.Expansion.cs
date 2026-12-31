// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Using as (the GNU assembler's manual), sections "Macro", "Rept", "Irp", "Irpc", "If", "Include", and "PushSection".

using System.Text;
using UBoardSim.Avr;

namespace UBoardSim.Ucsim.Processors;

/// <summary>A statement that is not in the source itself, but comes from a macro, a repeated block, or an included file: the source
/// line that brought it in, its address and bytes, its text, and where it is written.</summary>
public sealed record GnuExpansion(int Line, int Address, byte[] Bytes, string Source, GnuSection Section, string From);

/// <summary>The directives that decide which statements are assembled, and how often: macros, repeated blocks, conditions, and
/// included files. Each pass carries them out again, for a condition can depend on symbols.</summary>
public abstract partial class GnuAssembler
{
    private const int MostNested = 100, MostStatements = 300_000;

    /// <summary>An .if and what follows it: whether its statements are used now, whether some part of it was, and whether the
    /// statements around it are.</summary>
    private sealed class Condition(Statement start, bool active, bool outer)
    {
        public readonly Statement Start = start;
        public readonly bool Outer = outer;
        public bool Active = active;
        public bool Taken = active;
        public bool Else;
    }

    private sealed record MacroParameter(string Name, string Default, bool Required, bool TakesRest);

    private sealed record Macro(string Name, IReadOnlyList<MacroParameter> Parameters, IReadOnlyList<Statement> Body);

    /// <summary>What a statement from elsewhere puts in the program, as the pass goes on.</summary>
    private sealed class Row(int line, int address, GnuSection section, string text, string from)
    {
        public readonly List<byte> Bytes = [];

        public bool HasLabel;

        public GnuExpansion Finished => new(line, address, [.. Bytes], text, section, from);
    }

    /// <summary>Ends the assembly of a program that grows without end.</summary>
    private sealed class TooLongException(string message) : Exception(message);

    private readonly Dictionary<string, Macro> macros = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> macroNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<Statement>> includedFiles = new(StringComparer.Ordinal);
    private readonly Stack<(GnuSection Current, GnuSection Previous)> savedSections = new();
    private readonly List<Row> rows = [];

    /// <summary>The source lines that bring in others, known from the pass before.</summary>
    private readonly HashSet<int> expandedLines = [];

    private GnuSection previousSection;
    private int macrosRun;

    /// <summary>The row of the statement being assembled, or null when its bytes are its source line's.</summary>
    private Row? row;

    /// <summary>Where the statement being assembled is written, when that is not the source.</summary>
    private string? from;

    private void BeginExpansion()
    {
        macros.Clear();
        savedSections.Clear();
        rows.Clear();
        previousSection = GnuSection.Text;
        macrosRun = 0;
        (row, from) = (null, null);
    }

    /// <summary>Assembles statements in order, with those that their macros, blocks, and files bring in.</summary>
    private void AssembleAll(IReadOnlyList<Statement> list, int depth)
    {
        if (MostNested < depth)
        {
            throw new TooLongException("macros, blocks, or files are nested more than 100 deep: does a macro use itself without an .if that ends it?");
        }
        var conditions = new Stack<Condition>();
        for (int i = 0; list.Count > i && !ended; ++i)
        {
            var statement = list[i];
            if (MostStatements < ++StatementIndex)
            {
                throw new TooLongException($"the program has more than {MostStatements:N0} statements after its macros and .rept blocks: does one repeat without end?");
            }
            Begin(statement, 0 == i || list[i - 1].Line != statement.Line);
            string text = statement.Text.Trim();
            bool used = 0 == conditions.Count || conditions.Peek().Active;
            int labelsEnd = LabelsLength(text);
            var (word, operands) = SplitWord(text[labelsEnd..]);
            if (IsConditional(word))
            {
                Attempt(statement.Line, () =>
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
                    Attempt(statement.Line, () => throw new AssemblerException($"this {word} has no {(".macro" == word ? ".endm" : ".endr")}"));
                    return;
                }
                var body = list.Skip(i + 1).Take(end - i - 1).ToArray();
                Attempt(statement.Line, () =>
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
                if (0 == depth) Attempt(statement.Line, () => throw new AssemblerException(".exitm is outside a macro"));
                else return;
                continue;
            }
            Attempt(statement.Line, () =>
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
                    AssembleStatement(text);
                }
            });
        }
        if (0 < conditions.Count && !ended)
        {
            Begin(conditions.Peek().Start, false);
            Attempt(Line, () => throw new AssemblerException("this .if has no .endif"));
        }
    }

    /// <summary>Makes a statement the one being assembled.</summary>
    private void Begin(Statement statement, bool startsLine)
    {
        Line = statement.Line;
        from = statement.From;
        if (null == from && startsLine) linePlace[Line] = ((int)Location, Current);
        if (null != from) expandedLines.Add(Line);
        // What follows a macro on its line has a row of its own too, for the line's bytes are no longer in one piece.
        row = expandedLines.Contains(Line) ? new Row(Line, (int)Location, Current, statement.Text.Trim(), from ?? "") : null;
        if (null != row && Last) rows.Add(row);
    }

    private static (string Word, string Operands) SplitWord(string text)
    {
        int split = 0;
        while (text.Length > split && !char.IsWhiteSpace(text[split])) ++split;
        return (text[..split].ToLowerInvariant(), text[split..].Trim());
    }

    /// <summary>The length of the labels at the start of a statement, with their colons and the spaces after them.</summary>
    private static int LabelsLength(string text)
    {
        int at = 0;
        while (LabelLength(text[at..]) is > 0 and int length)
        {
            at += length + 1;
            while (text.Length > at && char.IsWhiteSpace(text[at])) ++at;
        }
        return at;
    }

    private void DefineLabels(string text)
    {
        while (LabelLength(text) is > 0 and int length)
        {
            DefineLabel(text[..length].Trim());
            text = text[(length + 1)..].Trim();
        }
    }

    // ------------------------------------------------------------------ conditions

    private static bool IsConditional(string word) => word is ".else" or ".elseif" or ".endif" || StartsCondition(word);

    private static bool StartsCondition(string word) => word is ".if" or ".ifdef" or ".ifndef" or ".ifnotdef" or ".ifb" or ".ifnb" or ".ifc" or ".ifnc"
        or ".ifeqs" or ".ifnes" or ".ifeq" or ".ifne" or ".ifgt" or ".ifge" or ".iflt" or ".ifle";

    private void Decide(string word, string operands, Stack<Condition> conditions, Statement statement, bool used)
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
                return defined.Contains(operands);
            case ".ifndef":
            case ".ifnotdef":
                return !defined.Contains(operands);
            case ".ifb":
                return 0 == operands.Length;
            case ".ifnb":
                return 0 < operands.Length;
            case ".ifc":
            case ".ifnc":
            case ".ifeqs":
            case ".ifnes":
            {
                var texts = SplitOperands(operands);
                if (2 != texts.Count)
                {
                    throw new AssemblerException($"{word} compares two texts, with a comma between them");
                }
                return (texts[0].Trim('\'') == texts[1].Trim('\'')) == word is ".ifc" or ".ifeqs";
            }
        }
        long value = Constant(operands);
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
        ".rept" or ".irp" or ".irpc" => [".endr"],
        _ => null,
    };

    private static int BlockEnd(IReadOnlyList<Statement> list, int start, string[] ends)
    {
        int depth = 0;
        for (int i = start; list.Count > i; ++i)
        {
            string text = list[i].Text.Trim();
            string word = SplitWord(text[LabelsLength(text)..]).Word;
            if (EndOf(word) is { } inner && inner[0] == ends[0]) ++depth;
            else if (ends.Contains(word) && 0 == --depth) return i;
        }
        return -1;
    }

    private void Repeat(string word, string operands, IReadOnlyList<Statement> body, int depth)
    {
        if (".rept" == word)
        {
            long count = Constant(operands);
            if (0 > count)
            {
                throw new AssemblerException(".rept needs a count that is not negative");
            }
            var again = body.Select(statement => Written(statement, statement.Text, ".rept")).ToArray();
            var all = new List<Statement>();
            for (long k = 0; count > k && MostStatements >= all.Count; ++k) all.AddRange(again);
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
        AssembleAll(values.SelectMany(value =>
        {
            var given = new Dictionary<string, string>(StringComparer.Ordinal) { [name] = value };
            return body.Select(statement => Written(statement, Substituted(statement.Text, given, null), word));
        }).ToArray(), depth + 1);
    }

    /// <summary>A statement of a macro's or block's body, on the line that uses it.</summary>
    private Statement Written(Statement statement, string text, string what) => new(Line, text, $"{what}, {Place(statement)}");

    /// <summary>Where a statement itself is written.</summary>
    private static string Place(Statement statement) => statement.Place ?? $"line {statement.Line}";

    // ------------------------------------------------------------------ macros

    private void DefineMacro(string operands, IReadOnlyList<Statement> body)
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
        foreach (string text in Arguments(Scrubbed(operands[end..].TrimStart(' ', '\t', ',')), keepsQuotes: true))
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
            parameters.Add(new MacroParameter(text[..nameEnd], 0 > equals ? "" : Unquoted(text[(equals + 1)..]), ":req" == marks, ":vararg" == marks));
        }
        macros[name] = new Macro(name, parameters, body);
        macroNames.Add(name);
    }

    private Statement[] Expanded(Macro macro, string operands)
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
                at = nameEnd + 1;
                value = named.TakesRest ? text[at..] : Argument(text, ref at);
                if (named.TakesRest) at = text.Length;
                given[key] = Unquoted(value);
            }
            else
            {
                if (macro.Parameters.Count <= next)
                {
                    throw new AssemblerException($"macro {macro.Name} takes {(0 == macro.Parameters.Count ? "no" : $"at most {macro.Parameters.Count}")} value{(1 == macro.Parameters.Count ? "" : "s")}{ParametersOf(macro)}");
                }
                var parameter = macro.Parameters[next++];
                value = parameter.TakesRest ? text[at..] : Unquoted(Argument(text, ref at));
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
        return macro.Body.Select(statement => Written(statement, Substituted(statement.Text, given, number), $"macro {macro.Name}")).ToArray();
    }

    private static string ParametersOf(Macro macro) =>
        0 == macro.Parameters.Count ? "" : $": {macro.Name} {string.Join(", ", macro.Parameters.Select(parameter => parameter.Name))}";

    /// <summary>Puts the values in the places of \name, and the count of macros so far in that of \@; \() is nothing, and ends a
    /// name.</summary>
    private static string Substituted(string text, Dictionary<string, string> given, string? number)
    {
        if (!text.Contains('\\')) return text;
        var result = new StringBuilder();
        for (int i = 0; text.Length > i;)
        {
            if ('\\' != text[i] || text.Length == i + 1)
            {
                result.Append(text[i++]);
                continue;
            }
            if ('@' == text[i + 1] && null != number)
            {
                result.Append(number);
                i += 2;
                continue;
            }
            if ('(' == text[i + 1] && text.Length > i + 2 && ')' == text[i + 2])
            {
                i += 3;
                continue;
            }
            int end = NameEnd(text, i + 1);
            if (end > i + 1 && given.TryGetValue(text[(i + 1)..end], out string? value)) result.Append(value);
            else result.Append(text, i, Math.Max(end, i + 2) - i);
            i = Math.Max(end, i + 2);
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
                int end = GnuPreprocessor.QuotedEnd(text, i);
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

    /// <summary>The value at a place of a scrubbed text, up to a comma or space outside parentheses and quotes.</summary>
    private static string Argument(string text, ref int at)
    {
        int start = at, depth = 0;
        while (text.Length > at)
        {
            char c = text[at];
            if ('"' == c)
            {
                at = GnuPreprocessor.QuotedEnd(text, at);
                continue;
            }
            if (0 == depth && c is ',' or ' ') break;
            depth += '(' == c ? 1 : ')' == c ? -1 : 0;
            ++at;
        }
        return text[start..at];
    }

    private static List<string> Arguments(string text, bool keepsQuotes = false)
    {
        var values = new List<string>();
        for (int at = 0; text.Length > at;)
        {
            string value = Argument(text, ref at);
            values.Add(keepsQuotes ? value : Unquoted(value));
            if (text.Length > at) ++at;
        }
        return values;
    }

    private static string Unquoted(string text) => 2 <= text.Length && '"' == text[0] && '"' == text[^1] ? text[1..^1] : text;

    // ------------------------------------------------------------------ files

    private List<Statement> Included(string operands)
    {
        string name = operands.Trim('"');
        if (0 == name.Length || name == operands)
        {
            throw new AssemblerException(".include needs a file's name in quotes: .include \"delay.inc\"");
        }
        if (!includedFiles.TryGetValue(name, out var statements))
        {
            string text = readFile?.Invoke(name) ?? throw new AssemblerException(FileMissing(name, readFile));
            var lines = GnuPreprocessor.WithoutBlockComments(text.Replace("\r\n", "\n").Split('\n'), language);
            includedFiles[name] = statements = SplitStatements(lines.Select((line, index) => new GnuPreprocessor.Output(0, line, $"{name}, line {index + 1}")));
        }
        return statements.Select(statement => statement with { Line = Line }).ToList();
    }

    /// <summary>Why a file of the user's cannot be included.</summary>
    internal static string FileMissing(string name, Func<string, string?>? readFile) => null == readFile
        ? $"{name} cannot be included: uCSim looks for it in the folder of the program, so save the program as a file there first"
        : $"{name} is not in the folder of the program";

    // ------------------------------------------------------------------ directives

    /// <summary>Carries out one of the directives about sections and messages; false for another.</summary>
    private bool SectionOrMessage(string directive, List<string> args, string operands)
    {
        switch (directive)
        {
            case ".section":
                SwitchTo(NamedSection(args));
                return true;
            case ".pushsection":
                savedSections.Push((Current, previousSection));
                SwitchTo(NamedSection(args));
                return true;
            case ".popsection":
                if (0 == savedSections.Count)
                {
                    throw new AssemblerException(".popsection with no .pushsection");
                }
                (Current, previousSection) = savedSections.Pop();
                return true;
            case ".previous":
                (Current, previousSection) = (previousSection, Current);
                return true;
            case ".purgem":
                foreach (string name in args)
                {
                    if (!macros.Remove(name)) throw new AssemblerException($"there is no macro {name}");
                }
                return true;
            case ".error":
            case ".err":
                throw new AssemblerException(0 == operands.Length ? $"{directive} stops the assembly here" : operands.Trim('"'));
            case ".warning":
                Warn(0 == operands.Length ? ".warning" : operands.Trim('"'));
                return true;
            case ".endm":
            case ".endmacro":
                throw new AssemblerException($"{directive} without .macro");
            case ".endr":
                throw new AssemblerException(".endr without .rept");
            case ".altmacro":
                throw new AssemblerException(".altmacro is not supported: write the macro with \\name for its values, and \\@ in the names of its labels");
            default:
                return false;
        }
    }

    private void SwitchTo(GnuSection section) => (Current, previousSection) = (section, Current);

    /// <summary>The part of memory for a section by its name, or, for a name of the program's own, by its flags: "ax" code, "aw"
    /// variables, and "a" constants.</summary>
    private static GnuSection NamedSection(List<string> args)
    {
        string name = 0 < args.Count ? args[0].Trim('"') : "";
        if (0 == name.Length)
        {
            throw new AssemblerException(".section needs a name: .text, .rodata, .data, .bss, or one of your own with flags, such as .section .tables, \"a\"");
        }
        if (SectionNamed(name) is { } known) return known;
        if (name.StartsWith(".iram", StringComparison.Ordinal) || name.StartsWith(".rtc", StringComparison.Ordinal))
        {
            throw new AssemblerException($"section {name} is not supported: uCSim puts code in flash (.text) and variables in SRAM (.data and .bss)");
        }
        if (name.StartsWith(".dram", StringComparison.Ordinal)) return GnuSection.Data;
        if (name.StartsWith(".noinit", StringComparison.Ordinal)) return GnuSection.Bss;
        string flags = 1 < args.Count ? args[1].Trim('"') : "";
        if (!flags.Contains('a'))
        {
            throw new AssemblerException($"section {name} needs flags, or the chip does not get it: .section {name}, \"a\" for constants, \"aw\" for variables, or \"ax\" for code");
        }
        return flags.Contains('x') ? GnuSection.Text : !flags.Contains('w') ? GnuSection.ReadOnly
            : args.Skip(2).Any(arg => arg.EndsWith("nobits", StringComparison.Ordinal)) ? GnuSection.Bss : GnuSection.Data;
    }
}
