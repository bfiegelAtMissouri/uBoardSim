// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;

namespace UBoardSim.Ucsim.Processors;

/// <summary>
/// A line of GNU assembler source in its parts: a label with its colon, an instruction or directive (with a
/// preprocessor directive such as #include), the operands, and comments, among them those that go over several lines.
/// </summary>
internal sealed class AvrSourceLine
{
    private readonly List<(int Start, int Length, SourceFieldKind Kind)> parts = [];

    public string? Label { get; private set; }

    /// <summary>The instruction or directive as written.</summary>
    public string? Mnemonic { get; private set; }

    public string Operand { get; private set; } = "";

    public string Comment { get; private set; } = "";

    public static IReadOnlyList<AvrSourceLine> Split(IReadOnlyList<string> lines)
    {
        var split = new List<AvrSourceLine>(lines.Count);
        bool inComment = false;
        foreach (string line in lines)
        {
            split.Add(Read(line, ref inComment));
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

    private static AvrSourceLine Read(string text, ref bool inComment)
    {
        var line = new AvrSourceLine();
        // Comments first: what is left, with spaces in their place, is the statement.
        var code = text.ToCharArray();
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
            if (';' == c || ('/' == c && text.Length > i + 1 && '/' == text[i + 1]))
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
        string statement = new(code);
        int at = 0;
        void Skip()
        {
            while (statement.Length > at && char.IsWhiteSpace(statement[at])) ++at;
        }
        Skip();
        bool directive = statement.Length > at && '#' == statement[at];
        if (directive)
        {
            int hash = at++;
            Skip();
            int word = at;
            while (statement.Length > at && char.IsAsciiLetter(statement[at])) ++at;
            if (statement[word..at] is not ("include" or "define" or "undef" or "if" or "ifdef" or "ifndef" or "elif" or "else" or "endif" or "error"))
            {
                line.Comment = text.Trim();
                line.parts.Add((0, text.Length, SourceFieldKind.CommentLine));
                return line;
            }
            line.Mnemonic = "#" + statement[word..at];
            line.parts.Add((hash, at - hash, SourceFieldKind.Directive));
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
            line.Label ??= statement[at..end];
            line.parts.Add((at, colon + 1 - at, SourceFieldKind.Label));
            at = colon + 1;
            Skip();
        }
        if (!directive && statement.Length > at)
        {
            int start = at;
            while (statement.Length > at && !char.IsWhiteSpace(statement[at])) ++at;
            line.Mnemonic = statement[start..at];
            line.parts.Add((start, at - start, AvrInstructionHelp.Docs.ContainsKey(line.Mnemonic) ? SourceFieldKind.Instruction
                : '.' == line.Mnemonic[0] || statement[at..].TrimStart().StartsWith('=') ? SourceFieldKind.Directive : SourceFieldKind.Unknown));
        }
        Skip();
        string operand = statement[Math.Min(at, statement.Length)..].TrimEnd();
        if (0 < operand.Length)
        {
            line.Operand = operand;
            line.parts.Add((at, operand.Length, SourceFieldKind.Operand));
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
}
