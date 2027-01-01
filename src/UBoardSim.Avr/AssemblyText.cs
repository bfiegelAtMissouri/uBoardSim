// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;

namespace UBoardSim.Avr;

/// <summary>The parts of a line in GNU as syntax.</summary>
public static class AssemblyText
{
    /// <summary>The length of a label name at the start of <paramref name="text"/> followed by ':', or 0.</summary>
    public static int LabelLength(string text)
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

    /// <summary>The name, the expression, and whether the name can have a value already, of "name = expression" and "name == expression"; null
    /// for another statement.</summary>
    public static (string Name, string Expression, bool Redefine)? Assignment(string text)
    {
        int equals = AssignmentEquals(text);
        if (0 == equals) return null;
        bool redefine = text.Length <= equals + 1 || '=' != text[equals + 1];
        return (text[..equals].Trim(), text[(equals + (redefine ? 1 : 2))..].Trim(), redefine);
    }

    private static int AssignmentEquals(string text)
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
        return text.Length > i && '=' == text[i] ? i : 0;
    }

    /// <summary>Splits operands at commas that are outside parentheses, brackets, braces, strings, and character constants.</summary>
    public static List<string> SplitOperands(string operands)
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
                i = QuotedEnd(operands, i);
                continue;
            }
            depth += c is '(' or '[' or '{' ? 1 : c is ')' or ']' or '}' ? -1 : 0;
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

    /// <summary>The end of the string or character constant that starts at <paramref name="start"/>. A character
    /// constant is a quote and a character, with or without a closing quote, as in GNU as.</summary>
    public static int QuotedEnd(string text, int start)
    {
        int i = start + 1;
        if ('\'' == text[start])
        {
            i += text.Length > i && '\\' == text[i] ? 2 : 1;
            return Math.Min(text.Length, text.Length > i && '\'' == text[i] ? i + 1 : i);
        }
        for (; text.Length > i; ++i)
        {
            if ('\\' == text[i])
            {
                ++i;
            }
            else if ('"' == text[i])
            {
                return i + 1;
            }
        }
        return text.Length;
    }

    /// <summary>The bytes of a string in double quotes, or of several with nothing but spaces between them.</summary>
    public static List<int> ParseString(string text) => [.. ParseStrings(text).SelectMany(part => part)];

    /// <summary>The bytes of each of the strings in double quotes that follow one another with nothing but spaces between them. The file's
    /// characters are UTF-8, as the GNU tools read it.</summary>
    public static List<List<int>> ParseStrings(string text)
    {
        var strings = new List<List<int>>();
        for (int i = 0; 0 == strings.Count || text.Length > i;)
        {
            int end = text.Length > i && '"' == text[i] ? QuotedEnd(text, i) : 0;
            if (i + 2 > end || '"' != text[end - 1])
            {
                throw new AssemblerException("expected a string in double quotes");
            }
            var bytes = new List<int>();
            for (++i; end - 1 > i;)
            {
                if (0x80 > text[i])
                {
                    bytes.Add(ExpressionEvaluator.ReadCharacter(ref i, text));
                    continue;
                }
                int length = char.IsSurrogatePair(text, i) ? 2 : 1;
                bytes.AddRange(Encoding.UTF8.GetBytes(text.Substring(i, length)).Select(value => (int)value));
                i += length;
            }
            strings.Add(bytes);
            i = end;
            while (text.Length > i && char.IsWhiteSpace(text[i])) ++i;
        }
        return strings;
    }

    /// <summary>A statement's first word in lower case, and what follows it.</summary>
    public static (string Word, string Operands) SplitWord(string text)
    {
        int split = 0;
        while (text.Length > split && !char.IsWhiteSpace(text[split])) ++split;
        return (text[..split].ToLowerInvariant(), text[split..].Trim());
    }

    /// <summary>The length of the labels at the start of a statement, with their colons and the spaces after them.</summary>
    public static int LabelsLength(string text)
    {
        int at = 0;
        while (LabelLength(text[at..]) is > 0 and int length)
        {
            at += length + 1;
            while (text.Length > at && char.IsWhiteSpace(text[at])) ++at;
        }
        return at;
    }

    /// <summary>The names of the labels at the start of a statement.</summary>
    public static IEnumerable<string> Labels(string text)
    {
        while (LabelLength(text) is > 0 and int length)
        {
            yield return text[..length].Trim();
            text = text[(length + 1)..].Trim();
        }
    }

    /// <summary>Removes the assembler's own comments and splits each line into statements, outside strings and character
    /// constants.</summary>
    public static List<AssemblyStatement> SplitStatements(IEnumerable<AssemblyLine> lines, char commentStart, char separator)
    {
        var split = new List<AssemblyStatement>();
        foreach (var (number, line, from, written) in lines)
        {
            int start = 0, i = 0;
            // A macro's \@ is no comment, where @ starts one.
            while (line.Length > i && (commentStart != line[i] || (0 < i && '\\' == line[i - 1])))
            {
                if ('"' == line[i] || '\'' == line[i])
                {
                    i = QuotedEnd(line, i);
                    continue;
                }
                if (separator == line[i])
                {
                    split.Add(new AssemblyStatement(number, line[start..i], from, written));
                    start = i + 1;
                }
                ++i;
            }
            split.Add(new AssemblyStatement(number, line[start..i], from, written));
        }
        return split;
    }
}
