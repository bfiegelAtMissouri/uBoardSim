// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using UBoardSim.Avr;

namespace UBoardSim.Ucsim.Processors;

/// <summary>
/// The C preprocessor as far as assembly programs (.S files) use it, before <see cref="GnuAssembler"/> reads the lines:
/// #include of the headers with the chip's register names (<see cref="GnuLanguage.Headers"/>), #define with and without parameters, #undef, #if, #ifdef, #ifndef, #elif, #else, and #endif, and // and /* */
/// comments. Every line stays on its number. Another line that starts with '#' is a comment, as in GNU as. An #if's
/// expression has GNU as's operator precedence (see <see cref="ExpressionEvaluator"/>), not C's.
/// </summary>
internal sealed class GnuPreprocessor
{
    private sealed record Macro(string[]? Parameters, string Body);

    /// <summary>An #if and what follows it: whether its lines are used now, whether some part of it was, and whether
    /// the lines around it are.</summary>
    private sealed class Condition(int line, bool active, bool outer)
    {
        public readonly int Line = line;
        public readonly bool Outer = outer;
        public bool Active = active;
        public bool Taken = active;
        public bool Else;
    }

    private readonly Dictionary<string, Macro> macros = new(StringComparer.Ordinal);
    private readonly GnuLanguage language;
    private readonly Action<int, string> error;

    private GnuPreprocessor(GnuLanguage language, Action<int, string> error)
    {
        (this.language, this.error) = (language, error);
        foreach (var (name, body) in language.Macros)
        {
            macros[name] = new(null, body);
        }
    }

    /// <summary>The lines with the directives carried out and the macros replaced; <paramref name="error"/> is called
    /// with a line number and a message.</summary>
    public static string[] Process(string[] lines, GnuLanguage language, Action<int, string> error) =>
        new GnuPreprocessor(language, error).Run(lines);

    private string[] Run(string[] lines)
    {
        var output = new string[lines.Length];
        var conditions = new Stack<Condition>();
        bool inBlockComment = false;
        for (int index = 0; lines.Length > index; ++index)
        {
            string line = lines[index];
            bool used = 0 == conditions.Count || conditions.Peek().Active;
            if (!inBlockComment && line.TrimStart().StartsWith('#'))
            {
                int number = index + 1;
                output[index] = "";
                while (line.EndsWith('\\') && lines.Length > index + 1)
                {
                    line = line[..^1] + " " + lines[++index];
                    output[index] = "";
                }
                Directive(number, WithoutComments(line, ref inBlockComment).Trim()[1..].Trim(), conditions, used);
                continue;
            }
            string text = WithoutComments(line, ref inBlockComment);
            output[index] = used ? Expand(text, []) : "";
        }
        if (0 < conditions.Count)
        {
            error(conditions.Peek().Line, "this #if has no #endif");
        }
        return output;
    }

    private void Directive(int line, string text, Stack<Condition> conditions, bool used)
    {
        int end = NameEnd(text, 0);
        string word = text[..end], rest = text[end..].Trim();
        switch (word)
        {
            case "ifdef":
            case "ifndef":
                conditions.Push(new Condition(line, used && macros.ContainsKey(rest) == ("ifdef" == word), used));
                return;
            case "if":
                conditions.Push(new Condition(line, used && True(line, rest), used));
                return;
            case "elif":
            case "else":
            {
                if (0 == conditions.Count || conditions.Peek().Else)
                {
                    error(line, $"#{word} without #if");
                    return;
                }
                var condition = conditions.Peek();
                condition.Else = "else" == word;
                condition.Active = condition.Outer && !condition.Taken && ("else" == word || True(line, rest));
                condition.Taken |= condition.Active;
                return;
            }
            case "endif":
                if (0 == conditions.Count)
                {
                    error(line, "#endif without #if");
                    return;
                }
                conditions.Pop();
                return;
        }
        if (!used)
        {
            return;
        }
        switch (word)
        {
            case "include":
                Include(line, rest);
                break;
            case "define":
                Define(line, rest);
                break;
            case "undef":
                macros.Remove(rest);
                break;
            case "error":
                error(line, "#error " + rest);
                break;
        }
    }

    private void Include(int line, string name)
    {
        if (language.Headers.Header(name.Trim('<', '>', '"')) is not { } definitions)
        {
            error(line, $"#include {name} is not available: a program can include {language.HeadersOf} {string.Join(", ", language.Headers.Files)}, and is otherwise in one file");
            return;
        }
        foreach (string definition in definitions)
        {
            Define(line, definition);
        }
    }

    private void Define(int line, string text)
    {
        if (0 == text.Length || !IsStart(text[0]))
        {
            error(line, "#define needs a name");
            return;
        }
        int end = NameEnd(text, 0);
        string name = text[..end];
        if (text.Length > end && '(' == text[end])
        {
            int close = text.IndexOf(')', end);
            if (0 > close)
            {
                error(line, $"the parameters of {name} have no closing parenthesis");
                return;
            }
            string inside = text[(end + 1)..close].Trim();
            macros[name] = new(0 == inside.Length ? [] : inside.Split(',').Select(parameter => parameter.Trim()).ToArray(),
                text[(close + 1)..].Trim());
            return;
        }
        macros[name] = new(null, text[end..].Trim());
    }

    /// <summary>An #if's expression: defined(NAME) and defined NAME, macros, and a name that is not one as 0.</summary>
    private bool True(int line, string expression)
    {
        string known = System.Text.RegularExpressions.Regex.Replace(expression, @"\bdefined\s*(?:\(\s*(\w+)\s*\)|(\w+))",
            match => macros.ContainsKey(match.Groups[1].Value + match.Groups[2].Value) ? "1" : "0");
        try
        {
            return 0 != new ExpressionEvaluator(_ => 0, (_, _) => null, 0).Evaluate(Expand(known, []));
        }
        catch (AssemblerException exception)
        {
            error(line, exception.Message);
            return false;
        }
    }

    private static bool IsStart(char c) => '_' == c || char.IsAsciiLetter(c);

    private static int NameEnd(string text, int start)
    {
        int end = start;
        while (text.Length > end && ('_' == text[end] || char.IsAsciiLetterOrDigit(text[end])))
        {
            ++end;
        }
        return end;
    }

    /// <summary>Replaces the macros in <paramref name="text"/>, outside strings, character constants, and the assembler's own comments;
    /// <paramref name="hidden"/> names the macros being replaced, which are not replaced again.</summary>
    private string Expand(string text, HashSet<string> hidden)
    {
        var result = new StringBuilder();
        for (int i = 0; text.Length > i;)
        {
            char c = text[i];
            if (language.CommentStart == c)
            {
                return result.Append(text, i, text.Length - i).ToString();
            }
            int end = i + 1;
            if ('"' == c || '\'' == c)
            {
                end = QuotedEnd(text, i);
            }
            else if (char.IsAsciiDigit(c) || '.' == c)
            {
                // A number (0x5F, 1b) or a name with '.' in it is not a macro's name.
                while (text.Length > end && ('_' == text[end] || '.' == text[end] || char.IsAsciiLetterOrDigit(text[end])))
                {
                    ++end;
                }
            }
            else if (IsStart(c))
            {
                end = NameEnd(text, i);
                if (!hidden.Contains(text[i..end]) && macros.TryGetValue(text[i..end], out var macro)
                    && Replacement(text, macro, hidden, ref end) is { } body)
                {
                    result.Append(Expand(body, [.. hidden, text[i..NameEnd(text, i)]]));
                    i = end;
                    continue;
                }
            }
            result.Append(text, i, end - i);
            i = end;
        }
        return result.ToString();
    }

    /// <summary>What the macro whose name ends at <paramref name="end"/> is replaced with, with <paramref name="end"/>
    /// moved past its arguments; null for a macro with parameters whose name has no parenthesis after it.</summary>
    private string? Replacement(string text, Macro macro, HashSet<string> hidden, ref int end)
    {
        if (null == macro.Parameters)
        {
            return macro.Body;
        }
        int open = end;
        while (text.Length > open && ' ' == text[open])
        {
            ++open;
        }
        if (text.Length <= open || '(' != text[open] || Arguments(text, open, out int after) is not { } arguments)
        {
            return null;
        }
        end = after;
        return Substitute(macro.Body, macro.Parameters, arguments.Select(argument => Expand(argument, hidden)).ToArray());
    }

    /// <summary>The arguments in the parentheses that open at <paramref name="open"/>, or null if they do not
    /// close.</summary>
    private static List<string>? Arguments(string text, int open, out int after)
    {
        var arguments = new List<string>();
        int depth = 0, start = open + 1;
        for (int i = open; text.Length > i; ++i)
        {
            char c = text[i];
            if ('"' == c || '\'' == c)
            {
                i = QuotedEnd(text, i) - 1;
            }
            else if ('(' == c)
            {
                ++depth;
            }
            else if ((',' == c && 1 == depth) || (')' == c && 0 == --depth))
            {
                arguments.Add(text[start..i].Trim());
                start = i + 1;
                if (')' == c)
                {
                    after = i + 1;
                    return arguments;
                }
            }
        }
        after = open;
        return null;
    }

    private static string Substitute(string body, string[] parameters, string[] arguments)
    {
        var result = new StringBuilder();
        for (int i = 0; body.Length > i;)
        {
            if (!IsStart(body[i]))
            {
                result.Append(body[i++]);
                continue;
            }
            int end = NameEnd(body, i);
            int parameter = Array.IndexOf(parameters, body[i..end]);
            result.Append(0 <= parameter && arguments.Length > parameter ? arguments[parameter] : body[i..end]);
            i = end;
        }
        // The ## operator joins what is on its sides.
        return System.Text.RegularExpressions.Regex.Replace(result.ToString(), @"\s*##\s*", "");
    }

    /// <summary>The end of the string or character constant that starts at <paramref name="start"/>. A character
    /// constant is a quote and a character, with or without a closing quote, as in GNU as.</summary>
    internal static int QuotedEnd(string text, int start)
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

    /// <summary>The line without /* */ and // comments; a comment in the assembler's own form stays, for the assembler.</summary>
    private string WithoutComments(string line, ref bool inBlockComment)
    {
        var result = new StringBuilder();
        bool started = false;
        for (int i = 0; line.Length > i;)
        {
            if (inBlockComment)
            {
                int close = line.IndexOf("*/", i, StringComparison.Ordinal);
                if (0 > close)
                {
                    break;
                }
                inBlockComment = false;
                result.Append(' ');
                i = close + 2;
                continue;
            }
            char c = line[i];
            if (language.CommentStart == c && started && (line.Length <= i + 1 || c != line[i + 1]) && c != line[i - 1])
            {
                result.Append(line, i, line.Length - i);
                break;
            }
            started |= !char.IsWhiteSpace(c);
            if ('"' == c || '\'' == c)
            {
                int stop = QuotedEnd(line, i);
                result.Append(line, i, stop - i);
                i = stop;
                continue;
            }
            if ('/' == c && line.Length > i + 1 && '/' == line[i + 1])
            {
                break;
            }
            if ('/' == c && line.Length > i + 1 && '*' == line[i + 1])
            {
                inBlockComment = true;
                i += 2;
                continue;
            }
            result.Append(c);
            ++i;
        }
        return result.ToString();
    }
}
