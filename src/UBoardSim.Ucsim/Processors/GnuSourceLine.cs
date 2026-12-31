// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;

namespace UBoardSim.Ucsim.Processors;

/// <summary>How a processor's GNU assembler reads a line.</summary>
/// <param name="IsInstruction">Whether a word is one of its instructions.</param>
/// <param name="CommentStart">The character that starts a comment anywhere on a line: ';' (AVR), '#' (RISC-V), or '@' (Arm).
/// Except on the AVR, ';' ends a statement.</param>
internal sealed record GnuDialect(Func<string, bool> IsInstruction, char CommentStart)
{
    /// <summary>The names of the program's macros, whose uses are colored as directives.</summary>
    public IReadOnlySet<string> Macros { get; init; } = new HashSet<string>();

    public bool SemicolonSeparates => ';' != CommentStart;
}

/// <summary>
/// A line of GNU assembler source in its parts: a label with its colon, an instruction or directive (with a
/// preprocessor directive such as #include), the operands, and comments, among them those that go over several lines. Of
/// several statements on a line, the first with an instruction or directive gives <see cref="Mnemonic"/> and
/// <see cref="Operand"/>.
/// </summary>
internal sealed class GnuSourceLine
{
    private readonly List<(int Start, int Length, SourceFieldKind Kind)> parts = [];

    public string? Label { get; private set; }

    /// <summary>The instruction or directive as written.</summary>
    public string? Mnemonic { get; private set; }

    public string Operand { get; private set; } = "";

    public string Comment { get; private set; } = "";

    public static IReadOnlyList<GnuSourceLine> Split(IReadOnlyList<string> lines, GnuDialect dialect)
    {
        var split = new List<GnuSourceLine>(lines.Count);
        bool inComment = false;
        foreach (string line in lines)
        {
            split.Add(Read(line, dialect, ref inComment));
        }
        return split;
    }

    /// <summary>The parts for coloring, each with the message about it: an unknown word's on the word, another on the
    /// operand, or on the instruction when it has none.</summary>
    public IReadOnlyList<SourceField> Fields(IReadOnlyList<AssemblerMessage> messages)
    {
        var problem = messages.FirstOrDefault(message => !message.IsWarning) ?? messages.FirstOrDefault();
        var fields = parts.Select(part => new SourceField(part.Start, part.Length, part.Kind)).ToArray();
        if (null != problem)
        {
            int at = Array.FindIndex(fields, field => SourceFieldKind.Unknown == field.Kind);
            at = 0 <= at ? at : Array.FindIndex(fields, field => SourceFieldKind.Operand == field.Kind);
            at = 0 <= at ? at : Array.FindIndex(fields, field => field.Kind is SourceFieldKind.Instruction or SourceFieldKind.Directive or SourceFieldKind.Label);
            if (0 <= at)
            {
                fields[at] = fields[at] with { Problem = problem };
            }
        }
        return fields;
    }

    private static GnuSourceLine Read(string text, GnuDialect dialect, ref bool inComment)
    {
        var line = new GnuSourceLine();
        // Comments first: what is left, with spaces in their place, is the statements.
        var code = text.ToCharArray();
        var ends = new List<int>();
        var comments = new List<(int Start, int Length)>();
        for (int i = 0; text.Length > i;)
        {
            int start = i;
            if (inComment)
            {
                int close = text.IndexOf("*/", i, StringComparison.Ordinal);
                inComment = 0 > close;
                i = inComment ? text.Length : close + 2;
                comments.Add((start, i - start));
                continue;
            }
            char c = text[i];
            if (';' == c && dialect.SemicolonSeparates)
            {
                ends.Add(i++);
                continue;
            }
            // At the start of a line, # can be the preprocessor's.
            if ((dialect.CommentStart == c && (0 == i || '\\' != text[i - 1]) && ('#' != c || !string.IsNullOrWhiteSpace(text[..i]))) || ('/' == c && text.Length > i + 1 && '/' == text[i + 1]))
            {
                comments.Add((i, text.Length - i));
                break;
            }
            if ('/' == c && text.Length > i + 1 && '*' == text[i + 1])
            {
                inComment = true;
                continue;
            }
            if ('"' == c)
            {
                for (++i; text.Length > i && '"' != text[i]; ++i)
                {
                    if ('\\' == text[i]) ++i;
                }
                i = Math.Min(text.Length, i + 1);
                continue;
            }
            i += '\'' == c ? 2 : 1;
        }
        foreach (var (start, length) in comments)
        {
            Array.Fill(code, ' ', start, length);
        }
        ends.Add(text.Length);
        int from = 0;
        foreach (int end in ends)
        {
            if (!line.ReadStatement(new string(code, 0, end), from, dialect))
            {
                line.Comment = text.Trim();
                line.parts.Clear();
                line.parts.Add((0, text.Length, SourceFieldKind.CommentLine));
                return line;
            }
            from = end + 1;
        }
        bool alone = 0 == line.parts.Count;
        foreach (var (start, length) in comments)
        {
            line.parts.Add((start, length, alone ? SourceFieldKind.CommentLine : SourceFieldKind.Comment));
        }
        line.Comment = string.Join(" ", comments.Select(comment => text.Substring(comment.Start, comment.Length).Trim()));
        line.parts.Sort((a, b) => a.Start.CompareTo(b.Start));
        return line;
    }

    /// <summary>Reads the statement from <paramref name="at"/> to the end of <paramref name="statement"/>; false when it is a
    /// comment that starts with '#'.</summary>
    private bool ReadStatement(string statement, int at, GnuDialect dialect)
    {
        void Skip()
        {
            while (statement.Length > at && char.IsWhiteSpace(statement[at])) ++at;
        }
        string? mnemonic = null;
        Skip();
        bool directive = statement.Length > at && '#' == statement[at];
        if (directive)
        {
            int hash = at++;
            Skip();
            int word = at;
            while (statement.Length > at && char.IsAsciiLetter(statement[at])) ++at;
            if (statement[word..at] is not ("include" or "define" or "undef" or "if" or "ifdef" or "ifndef" or "elif" or "else" or "endif" or "error" or "pragma"))
            {
                return false;
            }
            mnemonic = "#" + statement[word..at];
            parts.Add((hash, at - hash, SourceFieldKind.Directive));
        }
        while (!directive && statement.Length > at)
        {
            int end = at;
            while (statement.Length > end && ExpressionEvaluator.IsSymbolChar(statement[end])) ++end;
            int colon = end;
            while (statement.Length > colon && ' ' == statement[colon]) ++colon;
            if (end == at || statement.Length <= colon || ':' != statement[colon])
            {
                break;
            }
            Label ??= statement[at..end];
            parts.Add((at, colon + 1 - at, SourceFieldKind.Label));
            at = colon + 1;
            Skip();
        }
        if (!directive && statement.Length > at)
        {
            int start = at;
            while (statement.Length > at && !char.IsWhiteSpace(statement[at])) ++at;
            mnemonic = statement[start..at];
            string rest = statement[at..].TrimStart();
            parts.Add((start, at - start, dialect.IsInstruction(mnemonic) ? SourceFieldKind.Instruction
                : '.' == mnemonic[0] || dialect.Macros.Contains(mnemonic) || rest.StartsWith('=') || rest.StartsWith(".req", StringComparison.OrdinalIgnoreCase) ? SourceFieldKind.Directive : SourceFieldKind.Unknown));
        }
        Skip();
        string operand = statement[Math.Min(at, statement.Length)..].TrimEnd();
        if (0 < operand.Length)
        {
            parts.Add((at, operand.Length, SourceFieldKind.Operand));
        }
        if (null == Mnemonic && null != mnemonic)
        {
            (Mnemonic, Operand) = (mnemonic, operand);
        }
        return true;
    }
}
