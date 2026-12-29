// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel

namespace UBoardSim.Avr;

/// <summary>An error in a source line, reported with its line number.</summary>
public sealed class AssemblerException(string message) : Exception(message);

/// <summary>
/// Evaluates GNU as expressions. Operator precedence follows the GNU as manual ("Infix Operators"), which differs from
/// C: from highest to lowest, the prefix operators (- ~ !); * / % &lt;&lt; &gt;&gt;; | &amp; ^ and binary ! (or-not);
/// + - and the comparisons (== != &lt;&gt; &lt; &gt; &lt;= &gt;=); &amp;&amp;; ||. Operators of one level are left
/// associative. A comparison gives -1 for true and 0 for false; &amp;&amp; and || give 1 or 0. Division truncates
/// toward zero. The AVR byte-select functions lo8, hi8, hh8 (hlo8), hhi8, pm, gs, pm_lo8, pm_hi8, and pm_hh8 are built in.
/// </summary>
public sealed class ExpressionEvaluator
{
    /// <summary>Looks up a symbol; returns null when it is not defined (yet).</summary>
    private readonly Func<string, long?> lookupSymbol;

    /// <summary>Looks up a numeric local label reference such as 1b or 1f; returns null when there is none.</summary>
    private readonly Func<int, bool, long?> lookupLocalLabel;

    private readonly long locationCounter;
    private string text = "";
    private int position;

    /// <summary>True after evaluation if the expression used a symbol that is not defined yet.</summary>
    public bool HasUndefinedSymbol { get; private set; }

    public ExpressionEvaluator(Func<string, long?> lookupSymbol, Func<int, bool, long?> lookupLocalLabel, long locationCounter)
    {
        this.lookupSymbol = lookupSymbol;
        this.lookupLocalLabel = lookupLocalLabel;
        this.locationCounter = locationCounter;
    }

    /// <summary>
    /// Evaluates <paramref name="expression"/>. An undefined symbol counts as 0 and sets
    /// <see cref="HasUndefinedSymbol"/>, so the first pass can size instructions before all labels are known.
    /// </summary>
    /// <exception cref="AssemblerException">The expression is malformed or divides by zero.</exception>
    public long Evaluate(string expression)
    {
        text = expression;
        position = 0;
        HasUndefinedSymbol = false;
        SkipSpaces();
        if (AtEnd)
        {
            throw new AssemblerException("missing expression");
        }
        long value = ParseLogicalOr();
        SkipSpaces();
        if (!AtEnd)
        {
            throw new AssemblerException($"unexpected \"{text[position..]}\" in expression \"{expression.Trim()}\"");
        }
        return value;
    }

    private bool AtEnd => position >= text.Length;

    private char Current => AtEnd ? '\0' : text[position];

    private char Next => position + 1 < text.Length ? text[position + 1] : '\0';

    private void SkipSpaces()
    {
        while (!AtEnd && char.IsWhiteSpace(text[position]))
        {
            ++position;
        }
    }

    /// <summary>Consumes <paramref name="op"/> if it is next (after spaces).</summary>
    private bool Accept(string op)
    {
        SkipSpaces();
        if (0 == string.CompareOrdinal(text, position, op, 0, op.Length))
        {
            position += op.Length;
            return true;
        }
        return false;
    }

    private long ParseLogicalOr()
    {
        long left = ParseLogicalAnd();
        while (Accept("||"))
        {
            long right = ParseLogicalAnd();
            left = 0 != left || 0 != right ? 1 : 0;
        }
        return left;
    }

    private long ParseLogicalAnd()
    {
        long left = ParseLow();
        while (Accept("&&"))
        {
            long right = ParseLow();
            left = 0 != left && 0 != right ? 1 : 0;
        }
        return left;
    }

    /// <summary>The "low" level: + - and the comparisons.</summary>
    private long ParseLow()
    {
        long left = ParseIntermediate();
        while (true)
        {
            SkipSpaces();
            if (Accept("=="))
            {
                left = left == ParseIntermediate() ? -1 : 0;
            }
            else if (Accept("!="))
            {
                left = left != ParseIntermediate() ? -1 : 0;
            }
            else if (Accept("<>"))
            {
                left = left != ParseIntermediate() ? -1 : 0;
            }
            else if (Accept("<="))
            {
                left = left <= ParseIntermediate() ? -1 : 0;
            }
            else if (Accept(">="))
            {
                left = left >= ParseIntermediate() ? -1 : 0;
            }
            else if ('<' == Current && '<' != Next)
            {
                ++position;
                left = left < ParseIntermediate() ? -1 : 0;
            }
            else if ('>' == Current && '>' != Next)
            {
                ++position;
                left = left > ParseIntermediate() ? -1 : 0;
            }
            else if ('+' == Current)
            {
                ++position;
                left += ParseIntermediate();
            }
            else if ('-' == Current)
            {
                ++position;
                left -= ParseIntermediate();
            }
            else
            {
                return left;
            }
        }
    }

    /// <summary>The "intermediate" level: | &amp; ^ and binary ! (or-not).</summary>
    private long ParseIntermediate()
    {
        long left = ParseHigh();
        while (true)
        {
            SkipSpaces();
            if ('|' == Current && '|' != Next)
            {
                ++position;
                left |= ParseHigh();
            }
            else if ('&' == Current && '&' != Next)
            {
                ++position;
                left &= ParseHigh();
            }
            else if ('^' == Current)
            {
                ++position;
                left ^= ParseHigh();
            }
            else if ('!' == Current && '=' != Next)
            {
                ++position;
                left |= ~ParseHigh();
            }
            else
            {
                return left;
            }
        }
    }

    /// <summary>The "highest" binary level: * / % &lt;&lt; &gt;&gt;.</summary>
    private long ParseHigh()
    {
        long left = ParsePrefix();
        while (true)
        {
            SkipSpaces();
            if ('*' == Current)
            {
                ++position;
                left *= ParsePrefix();
            }
            else if ('/' == Current)
            {
                ++position;
                long right = ParsePrefix();
                if (0 == right)
                {
                    throw new AssemblerException("division by zero");
                }
                left /= right;
            }
            else if ('%' == Current)
            {
                ++position;
                long right = ParsePrefix();
                if (0 == right)
                {
                    throw new AssemblerException("division by zero");
                }
                left %= right;
            }
            else if (Accept("<<"))
            {
                left <<= (int)(ParsePrefix() & 63);
            }
            else if (Accept(">>"))
            {
                left >>= (int)(ParsePrefix() & 63);
            }
            else
            {
                return left;
            }
        }
    }

    private long ParsePrefix()
    {
        SkipSpaces();
        switch (Current)
        {
            case '-':
                ++position;
                return -ParsePrefix();
            case '+':
                ++position;
                return ParsePrefix();
            case '~':
                ++position;
                return ~ParsePrefix();
            case '!':
                ++position;
                return 0 == ParsePrefix() ? 1 : 0;
            default:
                return ParsePrimary();
        }
    }

    private long ParsePrimary()
    {
        SkipSpaces();
        if (AtEnd)
        {
            throw new AssemblerException("missing operand in expression");
        }
        char c = Current;
        if ('(' == c)
        {
            ++position;
            long value = ParseLogicalOr();
            if (!Accept(")"))
            {
                throw new AssemblerException("missing ')' in expression");
            }
            return value;
        }
        if ('\'' == c)
        {
            ++position;
            long value = ReadCharacter(ref position, text);
            if ('\'' == Current)
            {
                ++position;
            }
            return value;
        }
        if (char.IsAsciiDigit(c))
        {
            return ParseNumber();
        }
        if ('.' == c && !IsSymbolChar(Next))
        {
            ++position;
            return locationCounter;
        }
        if (IsSymbolStart(c))
        {
            int start = position;
            while (!AtEnd && IsSymbolChar(Current))
            {
                ++position;
            }
            string name = text[start..position];
            if (TryByteSelectFunction(name, out var function))
            {
                SkipSpaces();
                if ('(' == Current)
                {
                    ++position;
                    long argument = ParseLogicalOr();
                    if (!Accept(")"))
                    {
                        throw new AssemblerException($"missing ')' after {name}(");
                    }
                    return function(argument);
                }
            }
            long? symbolValue = lookupSymbol(name);
            if (null == symbolValue)
            {
                HasUndefinedSymbol = true;
                return 0;
            }
            return symbolValue.Value;
        }
        throw new AssemblerException($"unexpected '{c}' in expression");
    }

    private static bool TryByteSelectFunction(string name, out Func<long, long> function)
    {
        Func<long, long>? found = name.ToLowerInvariant() switch
        {
            "lo8" => v => v & 0xFF,
            "hi8" => v => (v >> 8) & 0xFF,
            "hh8" or "hlo8" => v => (v >> 16) & 0xFF,
            "hhi8" => v => (v >> 24) & 0xFF,
            "pm" or "gs" => v => v >> 1, // gs adds a stub only for code past 128 KB
            "pm_lo8" => v => (v >> 1) & 0xFF,
            "pm_hi8" => v => (v >> 9) & 0xFF,
            "pm_hh8" => v => (v >> 17) & 0xFF,
            _ => null,
        };
        function = found ?? (v => v);
        return null != found;
    }

    /// <summary>Decimal, 0x hexadecimal, 0b binary, 0 octal, or a local label reference such as 1b or 1f.</summary>
    private long ParseNumber()
    {
        int start = position;
        while (!AtEnd && (char.IsAsciiLetterOrDigit(Current) || '_' == Current))
        {
            ++position;
        }
        string token = text[start..position];
        string lower = token.ToLowerInvariant();

        // A local label reference: digits followed by b (backward) or f (forward).
        if (lower.Length >= 2 && ('b' == lower[^1] || 'f' == lower[^1]) && lower[..^1].All(char.IsAsciiDigit)
            && !(lower.StartsWith("0b", StringComparison.Ordinal) && lower.Length > 2))
        {
            int labelNumber = int.Parse(lower[..^1], System.Globalization.CultureInfo.InvariantCulture);
            long? address = lookupLocalLabel(labelNumber, 'f' == lower[^1]);
            if (null == address)
            {
                HasUndefinedSymbol = true;
                return 0;
            }
            return address.Value;
        }

        int numberBase = 10;
        string digits = lower;
        if (lower.StartsWith("0x", StringComparison.Ordinal))
        {
            numberBase = 16;
            digits = lower[2..];
        }
        else if (lower.StartsWith("0b", StringComparison.Ordinal))
        {
            numberBase = 2;
            digits = lower[2..];
        }
        else if (lower.Length > 1 && '0' == lower[0])
        {
            numberBase = 8;
            digits = lower[1..];
        }
        if (0 == digits.Length)
        {
            throw new AssemblerException($"bad number \"{token}\"");
        }
        ulong value = 0;
        foreach (char d in digits)
        {
            int digit = char.IsAsciiDigit(d) ? d - '0' : char.IsAsciiLetterLower(d) ? d - 'a' + 10 : 99;
            if (digit >= numberBase)
            {
                throw new AssemblerException($"bad number \"{token}\"");
            }
            value = unchecked(value * (ulong)numberBase + (ulong)digit);
        }
        return unchecked((long)value);
    }

    public static bool IsSymbolStart(char c) => char.IsAsciiLetter(c) || '_' == c || '.' == c;

    public static bool IsSymbolChar(char c) => char.IsAsciiLetterOrDigit(c) || '_' == c || '.' == c;

    /// <summary>
    /// Reads one character of a character constant or string at <paramref name="index"/>, with the GNU as escapes
    /// \b \f \n \r \t \\ \" \' , octal \nnn, and hexadecimal \xhh. Advances <paramref name="index"/> past it.
    /// </summary>
    public static int ReadCharacter(ref int index, string source)
    {
        if (index >= source.Length)
        {
            throw new AssemblerException("missing character");
        }
        char c = source[index];
        if ('\\' != c)
        {
            ++index;
            return c;
        }
        ++index;
        if (index >= source.Length)
        {
            throw new AssemblerException("missing character after '\\'");
        }
        char e = source[index];
        ++index;
        switch (e)
        {
            case 'b': return '\b';
            case 'f': return '\f';
            case 'n': return '\n';
            case 'r': return '\r';
            case 't': return '\t';
            case 'x':
            case 'X':
            {
                int value = 0;
                int count = 0;
                while (index < source.Length && char.IsAsciiHexDigit(source[index]))
                {
                    value = (value << 4) | Convert.ToInt32(source[index].ToString(), 16);
                    ++index;
                    ++count;
                }
                if (0 == count)
                {
                    throw new AssemblerException("missing hexadecimal digits after \\x");
                }
                return value & 0xFF;
            }
            default:
                if ('0' <= e && e <= '7')
                {
                    int value = e - '0';
                    for (int i = 0; i < 2 && index < source.Length && '0' <= source[index] && source[index] <= '7'; ++i)
                    {
                        value = (value << 3) | (source[index] - '0');
                        ++index;
                    }
                    return value & 0xFF;
                }
                return e;
        }
    }
}
