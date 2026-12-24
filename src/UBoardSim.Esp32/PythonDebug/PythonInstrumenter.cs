// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using System.Text.RegularExpressions;

namespace UBoardSim.Esp32.PythonDebug;

/// <summary>
/// Puts a check before each statement of a Python program, on the statement's own line, so that line numbers stay what they
/// are: <c>_ubs_b[76]and _ubs_s(12,...);x=1</c>, or in a statement with a block <c>while _ubs_b[76]and _ubs_s(12,...)or x:</c>.
/// The first name is a list of flags, one for each line, that the debugger sets from outside the program; the second a
/// function that reports where the program is and waits (see <see cref="PythonMailbox"/>). Only ordinary Python is used,
/// nothing of a CircuitPython release's own.
/// </summary>
public sealed partial class PythonInstrumenter
{
    private sealed record Statement(int Start, int Line, int Indent, string Text);

    private sealed class Block(int indent, bool isFunction, string name)
    {
        public readonly int Indent = indent;
        public readonly bool IsFunction = isFunction;
        public readonly string Name = name;
        public readonly List<string> Names = [];
        public readonly HashSet<string> Globals = [];
    }

    /// <summary>The program with its checks.</summary>
    public string Program { get; }

    /// <summary>The lines that have a check, where a breakpoint can be.</summary>
    public IReadOnlyList<int> Lines { get; }

    public int LineCount { get; }

    /// <summary>Line 0's flag; the flag of line n is n after it.</summary>
    public const int FlagsAt = 32;

    [GeneratedRegex(@"^[A-Za-z_]\w*")]
    private static partial Regex Word();

    [GeneratedRegex(@"^\(?\s*([A-Za-z_]\w*(?:\s*,\s*[A-Za-z_]\w*)*)\s*,?\s*\)?\s*(?::[^=]+)?=(?!=)")]
    private static partial Regex Assignment();

    [GeneratedRegex(@"\bas\s+([A-Za-z_]\w*)")]
    private static partial Regex AsName();

    [GeneratedRegex(@"^(?:async\s+)?def\s+(\w+)\s*\((.*)\)[^)]*:", RegexOptions.Singleline)]
    private static partial Regex Definition();

    /// <param name="offset">The number of the file's line 0 among the lines of all the program's files (see <see cref="PythonProgram"/>).
    /// </param>
    public PythonInstrumenter(string source, int offset = 0)
    {
        var statements = Split(source, out int lineCount, out var emptyLines);
        LineCount = lineCount;
        var insertions = new List<(int At, string Text)>();
        var lines = new List<int>();
        var blocks = new List<Block> { new(0, false, "") };
        Block? next = null; // the block the last statement opened
        bool imported = false;
        // A name that del or the end of an except clause takes away may have no value later: it is never looked at.
        var removed = new HashSet<string>();
        foreach (var statement in statements)
        {
            if (Word().Match(statement.Text).Value is "del" or "except")
                removed.UnionWith(statement.Text.Split([',', '(', ')', ':', ' '], StringSplitOptions.RemoveEmptyEntries).Skip(1));
        }
        foreach (var statement in statements)
        {
            while (1 < blocks.Count && blocks[^1].Indent > statement.Indent) blocks.RemoveAt(blocks.Count - 1);
            if (statement.Indent > blocks[^1].Indent)
            {
                blocks.Add(new(statement.Indent, next?.IsFunction ?? false, next?.Name ?? ""));
                if (null != next) blocks[^1].Names.AddRange(next.Names);
            }
            next = null;
            var block = blocks[^1];
            int function = blocks.FindLastIndex(candidate => candidate.IsFunction);
            string word = Word().Match(statement.Text).Value;
            int at = statement.Start;
            string check = Check(offset + statement.Line, function, blocks, removed);
            switch (word)
            {
                case "if" or "while" or "elif" when statement.Text.Contains(":="): // "or" cannot stand before an assignment
                    next = new(0, false, "");
                    break;
                case "with" when statement.Text[4..].TrimStart().StartsWith('('): // nor before a list in parentheses
                    next = new(0, false, "");
                    break;
                case "if" or "while" or "elif" or "with":
                    Insert(at + word.Length, " " + check + "or ", statement);
                    next = new(0, false, "");
                    if ("with" == word) next.Names.AddRange(AsName().Matches(statement.Text).Select(match => match.Groups[1].Value));
                    break;
                case "for":
                    int into = TopLevelIn(statement.Text);
                    if (0 > into) break;
                    Insert(at + into + 2, " " + check + "or ", statement);
                    next = new(0, false, "");
                    next.Names.AddRange(statement.Text[3..into].Split([',', '(', ')', ' '], StringSplitOptions.RemoveEmptyEntries).Where(name => Word().Match(name).Length == name.Length));
                    break;
                case "def" or "async" when Definition().Match(statement.Text) is { Success: true } definition:
                    if (0 <= function) block.Names.Add(definition.Groups[1].Value);
                    next = new(0, true, definition.Groups[1].Value);
                    next.Names.AddRange(Parameters(definition.Groups[2].Value));
                    break;
                case "except":
                    next = new(0, false, "");
                    next.Names.AddRange(AsName().Matches(statement.Text).Select(match => match.Groups[1].Value));
                    break;
                case "global" or "nonlocal":
                    if (0 <= function) blocks[function].Globals.UnionWith(statement.Text[word.Length..].Split([',', ' '], StringSplitOptions.RemoveEmptyEntries));
                    break;
                case "else" or "try" or "finally" or "class" or "async" or "def":
                    next = new(0, false, "");
                    break;
                case "" : // a decorator, a docstring, or another expression that does not begin with a name
                    if (statement.Text.StartsWith('@') || statement.Text.StartsWith('"') || statement.Text.StartsWith('\'')) break;
                    Insert(at, check + ";", statement);
                    break;
                default:
                    if (statement.Text.Length > word.Length && (statement.Text[word.Length] is '"' or '\'')) break; // a docstring with a prefix
                    Insert(at, check + ";", statement);
                    if (Assignment().Match(statement.Text) is { Success: true } assigned)
                        block.Names.AddRange(assigned.Groups[1].Value.Split(',').Select(name => name.Trim()));
                    else if (word is "import" or "from")
                        block.Names.AddRange(AsName().Matches(statement.Text).Select(match => match.Groups[1].Value));
                    break;
            }
        }
        var program = new StringBuilder(source);
        foreach (var (position, text) in Enumerable.Reverse(insertions)) program.Insert(position, text);
        Program = program.ToString();
        Lines = lines;

        void Insert(int at, string text, Statement statement)
        {
            if (!imported)
            {
                const string Import = "from " + PythonMailbox.ModuleName + " import _ubs_b,_ubs_s";
                if (at == statement.Start) text = Import + ";" + text;
                else if (0 < emptyLines.Count && emptyLines[0].Line < statement.Line) insertions.Add((emptyLines[0].Start, Import + " "));
                else return; // the first line begins a block, with no line above it for the import: the first check is a later one
                imported = true;
            }
            insertions.Add((at, text));
            lines.Add(statement.Line);
        }
    }

    private static string Check(int line, int function, List<Block> blocks, HashSet<string> removed)
    {
        var text = new StringBuilder($"_ubs_b[{FlagsAt + line}]and _ubs_s({line},\"{(0 > function ? "" : blocks[function].Name)}\",globals()");
        if (0 <= function)
        {
            var names = blocks.Skip(function).SelectMany(block => block.Names).Distinct().Where(name => !blocks[function].Globals.Contains(name) && !removed.Contains(name));
            foreach (string name in names) text.Append($",\"{name}\",{name}");
        }
        return text.Append(')').ToString();
    }

    private static IEnumerable<string> Parameters(string list)
    {
        int depth = 0, start = 0;
        for (int i = 0; list.Length >= i; ++i)
        {
            char c = list.Length > i ? list[i] : ',';
            if (c is '(' or '[' or '{') ++depth;
            else if (c is ')' or ']' or '}') --depth;
            if (',' != c || (0 != depth && list.Length > i)) continue;
            string name = Word().Match(list[start..i].Trim().TrimStart('*')).Value;
            if (0 < name.Length) yield return name;
            start = i + 1;
        }
    }

    /// <summary>Where the "in" of a for statement is.</summary>
    private static int TopLevelIn(string text)
    {
        int depth = 0;
        for (int i = 3; text.Length - 2 > i; ++i)
        {
            if (text[i] is '(' or '[' or '{') ++depth;
            else if (text[i] is ')' or ']' or '}') --depth;
            else if (0 == depth && 'i' == text[i] && 'n' == text[i + 1] && !IsNamePart(text[i - 1]) && !IsNamePart(text[i + 2])) return i;
        }
        return -1;
    }

    private static bool IsNamePart(char c) => char.IsLetterOrDigit(c) || '_' == c;

    /// <summary>The program's statements, one for each logical line, without the comments; and its empty and comment lines.
    /// </summary>
    private static List<Statement> Split(string source, out int lineCount, out List<(int Start, int Line)> emptyLines)
    {
        var statements = new List<Statement>();
        emptyLines = [];
        int i = 0, line = 1;
        while (source.Length > i)
        {
            int lineStart = i, indent = 0;
            while (source.Length > i && (source[i] is ' ' or '\t' or '\f'))
            {
                indent = '\t' == source[i] ? (indent / 8 + 1) * 8 : indent + 1;
                ++i;
            }
            if (source.Length == i) break;
            if (source[i] is '\r' or '\n' or '#')
            {
                emptyLines.Add((lineStart, line));
                while (source.Length > i && '\n' != source[i]) ++i;
                ++i;
                ++line;
                continue;
            }
            int start = i, first = line, depth = 0;
            var text = new StringBuilder();
            while (source.Length > i)
            {
                char c = source[i];
                if (c is '"' or '\'')
                {
                    int from = i;
                    string quote = source.Length > i + 2 && c == source[i + 1] && c == source[i + 2] ? new string(c, 3) : c.ToString();
                    i += quote.Length;
                    while (source.Length > i && string.CompareOrdinal(source, i, quote, 0, quote.Length) is not 0)
                    {
                        if ('\\' == source[i] && source.Length > i + 1)
                        {
                            ++i;
                        }
                        if ('\n' == source[i]) ++line;
                        ++i;
                    }
                    i = Math.Min(source.Length, i + quote.Length);
                    text.Append(c, 1).Append('_', Math.Max(0, i - from - 2)).Append(c, 1); // as long, with nothing in it that looks like code
                    continue;
                }
                if ('#' == c)
                {
                    while (source.Length > i && '\n' != source[i])
                    {
                        text.Append(' ');
                        ++i;
                    }
                    continue;
                }
                if ('\\' == c && source.Length > i + 1 && (source[i + 1] is '\r' or '\n'))
                {
                    int newline = source.IndexOf('\n', i);
                    text.Append(' ', newline + 1 - i);
                    i = newline + 1;
                    ++line;
                    continue;
                }
                if (c is '(' or '[' or '{') ++depth;
                else if (c is ')' or ']' or '}') --depth;
                if ('\n' == c)
                {
                    ++line;
                    if (0 >= depth) break;
                }
                text.Append(c);
                ++i;
            }
            ++i;
            statements.Add(new(start, first, indent, text.ToString().TrimEnd()));
        }
        lineCount = line;
        return statements;
    }
}
