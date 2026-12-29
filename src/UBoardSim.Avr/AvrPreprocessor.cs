// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;

namespace UBoardSim.Avr;

/// <summary>
/// The C preprocessor as far as assembly programs (.S files) use it, before <see cref="AvrAssembler"/> reads the lines:
/// #include &lt;avr/io.h&gt; (the chip's <see cref="AvrDeviceNames"/>, with _SFR_IO_ADDR, _SFR_MEM_ADDR, _BV, and
/// __SFR_OFFSET), #define with and without parameters, #undef, #if, #ifdef, #ifndef, #elif, #else, and #endif, and //
/// comments. Every line stays on its number. Another line that starts with '#' is a comment, as in GNU as. An #if's
/// expression has GNU as's operator precedence (see <see cref="ExpressionEvaluator"/>), not C's.
/// </summary>
internal sealed class AvrPreprocessor
{
    private sealed record Macro(string[]? Parameters, string Body);

    private readonly Dictionary<string, Macro> macros = new(StringComparer.Ordinal);
    private readonly AvrDeviceNames? device;
    private readonly Action<int, string> error;

    /// <summary>Whether the program included &lt;avr/io.h&gt;.</summary>
    public bool DeviceIncluded { get; private set; }

    private AvrPreprocessor(AvrDeviceNames? device, string chipName, Action<int, string> error)
    {
        this.device = device;
        this.error = error;
        macros["__ASSEMBLER__"] = new(null, "1");
        macros["__AVR__"] = new(null, "1");
        macros[$"__AVR_{chipName}__"] = new(null, "1");
    }

    /// <summary>The lines with the directives carried out and the macros replaced; <paramref name="error"/> is called
    /// with a line number and a message.</summary>
    public static (string[] Lines, AvrPreprocessor Preprocessor) Process(string[] lines, AvrDeviceNames? device,
        string chipName, Action<int, string> error)
    {
        var preprocessor = new AvrPreprocessor(device, chipName, error);
        return (preprocessor.Run(lines), preprocessor);
    }

    /// <summary>Whether <paramref name="expression"/> uses a name of the chip's that needs &lt;avr/io.h&gt;, which the
    /// program did not include: that name, or null.</summary>
    public string? NeedsInclude(string expression)
    {
        if (DeviceIncluded || null == device)
        {
            return null;
        }
        for (int i = 0; expression.Length > i;)
        {
            if (!IsStart(expression[i]))
            {
                ++i;
                continue;
            }
            int end = NameEnd(expression, i);
            string name = expression[i..end];
            if (device.Macros.ContainsKey(name) || name is "_SFR_IO_ADDR" or "_SFR_MEM_ADDR" or "_BV")
            {
                return name;
            }
            i = end;
        }
        return null;
    }

    /// <summary>
    /// The first name of a register in a source line that does not turn it into an I/O address, with the I/O address it has; or null. A
    /// program that defines __SFR_OFFSET as 0 gives the names their I/O addresses.
    /// </summary>
    public (string Register, int Address)? RegisterWithoutIoAddress(string line)
    {
        if (!DeviceIncluded || null == device || !macros.TryGetValue("__SFR_OFFSET", out var offset) || "0" == offset.Body.Trim())
        {
            return null;
        }
        bool inBlockComment = false;
        string text = WithoutComments(line, ref inBlockComment);
        return text.Contains("SFR_", StringComparison.Ordinal) ? null : RegisterIn(text, 0);
    }

    private (string Register, int Address)? RegisterIn(string text, int depth)
    {
        for (int i = 0; text.Length > i;)
        {
            if (!IsStart(text[i]))
            {
                ++i;
                continue;
            }
            int end = NameEnd(text, i);
            string name = text[i..end];
            i = end;
            if (device!.Macros.TryGetValue(name, out string? body))
            {
                if (body.StartsWith("_SFR_", StringComparison.Ordinal) && AddressOf(body) is int address) return (name, address);
            }
            else if (8 > depth && macros.TryGetValue(name, out var macro) && !macro.Body.Contains("SFR_", StringComparison.Ordinal)
                && RegisterIn(macro.Body, depth + 1) is { } register)
            {
                return register;
            }
        }
        return null;
    }

    /// <summary>The I/O address in a register's definition, such as _SFR_IO8(0x05) or _SFR_MEM8(0x6E).</summary>
    private int? AddressOf(string body)
    {
        int open = body.IndexOf('('), close = body.IndexOf(')');
        if (0 > open || open > close || !body[(open + 1)..close].Trim().StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            || !int.TryParse(body[(open + 1)..close].Trim()[2..], System.Globalization.NumberStyles.HexNumber, null, out int address))
        {
            return null;
        }
        return body.StartsWith("_SFR_IO", StringComparison.Ordinal) ? address : address - device!.IoOffset;
    }

    /// <summary>The chip's name for an interrupt vector's symbol, such as TIMER0_OVF_vect for __vector_16, or
    /// null.</summary>
    public string? NameOfVector(string symbol) =>
        device?.Macros.FirstOrDefault(macro => $"_VECTOR({symbol["__vector_".Length..]})" == macro.Value).Key;

    private static bool IsStart(char c) => '_' == c || char.IsAsciiLetter(c);

    internal static int NameEnd(string text, int start)
    {
        int end = start;
        while (text.Length > end && ('_' == text[end] || char.IsAsciiLetterOrDigit(text[end])))
        {
            ++end;
        }
        return end;
    }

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
        string file = name.Trim('<', '>', '"');
        if (file is not ("avr/io.h" or "avr/interrupt.h" or "avr/sfr_defs.h"))
        {
            error(line, $"#include {name} is not supported: a program can include <avr/io.h>, and is otherwise in one file");
            return;
        }
        macros.TryAdd("__SFR_OFFSET", new(null, $"0x{device?.IoOffset ?? 0x20:X2}"));
        macros["_SFR_IO8"] = macros["_SFR_IO16"] = new(["a"], "((a) + __SFR_OFFSET)");
        macros["_SFR_MEM8"] = macros["_SFR_MEM16"] = new(["a"], "(a)");
        macros["_SFR_IO_ADDR"] = new(["a"], "((a) - __SFR_OFFSET)");
        macros["_SFR_MEM_ADDR"] = new(["a"], "(a)");
        macros["_BV"] = new(["b"], "(1 << (b))");
        macros["_VECTOR"] = new(["n"], "__vector_ ## n");
        if ("avr/sfr_defs.h" == file)
        {
            return;
        }
        if (null == device)
        {
            error(line, "the names of this chip's registers are not known here");
            return;
        }
        DeviceIncluded = true;
        foreach (var (key, body) in device.Macros)
        {
            macros[key] = new(null, body);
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
        var known = new StringBuilder();
        for (int i = 0; expression.Length > i;)
        {
            if (!IsStart(expression[i]) || (0 < i && char.IsAsciiLetterOrDigit(expression[i - 1])))
            {
                known.Append(expression[i++]);
                continue;
            }
            int end = NameEnd(expression, i);
            string name = expression[i..end];
            i = end;
            if ("defined" != name)
            {
                known.Append(name);
                continue;
            }
            while (expression.Length > i && (' ' == expression[i] || '(' == expression[i]))
            {
                ++i;
            }
            end = NameEnd(expression, i);
            known.Append(macros.ContainsKey(expression[i..end]) ? '1' : '0');
            i = end;
            while (expression.Length > i && ' ' == expression[i])
            {
                ++i;
            }
            if (expression.Length > i && ')' == expression[i])
            {
                ++i;
            }
        }
        try
        {
            return 0 != new ExpressionEvaluator(_ => 0, (_, _) => null, 0).Evaluate(Expand(known.ToString(), []));
        }
        catch (AssemblerException exception)
        {
            error(line, exception.Message);
            return false;
        }
    }

    /// <summary>Replaces the macros in <paramref name="text"/>, outside strings, character constants, and ';' comments;
    /// <paramref name="hidden"/> names the macros being replaced, which are not replaced again.</summary>
    private string Expand(string text, HashSet<string> hidden)
    {
        var result = new StringBuilder();
        for (int i = 0; text.Length > i;)
        {
            char c = text[i];
            if (';' == c)
            {
                return result.Append(text, i, text.Length - i).ToString();
            }
            if ('"' == c || '\'' == c)
            {
                int stop = QuotedEnd(text, i);
                result.Append(text, i, stop - i);
                i = stop;
                continue;
            }
            // A number (0x5F, 1b) or a name with '.' or '$' in it is not a macro's name.
            if (char.IsAsciiDigit(c) || '.' == c)
            {
                int stop = i + 1;
                while (text.Length > stop && ('_' == text[stop] || '.' == text[stop] || char.IsAsciiLetterOrDigit(text[stop])))
                {
                    ++stop;
                }
                result.Append(text, i, stop - i);
                i = stop;
                continue;
            }
            if (!IsStart(c))
            {
                result.Append(c);
                ++i;
                continue;
            }
            int end = NameEnd(text, i);
            string name = text[i..end];
            i = end;
            if (hidden.Contains(name) || !macros.TryGetValue(name, out var macro))
            {
                result.Append(name);
                continue;
            }
            string body = macro.Body;
            if (null != macro.Parameters)
            {
                int open = i;
                while (text.Length > open && ' ' == text[open])
                {
                    ++open;
                }
                if (text.Length <= open || '(' != text[open] || Arguments(text, open, out int after) is not { } arguments)
                {
                    result.Append(name);
                    continue;
                }
                i = after;
                body = Substitute(body, macro.Parameters, arguments.Select(argument => Expand(argument, hidden)).ToArray());
            }
            result.Append(Expand(body, [.. hidden, name]));
        }
        return result.ToString();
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
    private static int QuotedEnd(string text, int start)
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

    /// <summary>The line without /* */ and // comments; a ';' comment stays, for the assembler.</summary>
    private static string WithoutComments(string line, ref bool inBlockComment)
    {
        var result = new StringBuilder();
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
            if (';' == c)
            {
                result.Append(line, i, line.Length - i);
                break;
            }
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
