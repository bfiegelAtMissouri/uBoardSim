// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Hc11;

/// <summary>
/// Evaluates operand expressions as Wookie does (observed by running Wookie 2.3.6): the operators
/// + - / % &amp; | ^ are applied strictly left to right with no precedence; a leading '-' negates the first term.
/// Terms: decimal, $hex, %binary, @octal, 'c (character), and symbols. Wookie stops reading at any other
/// character and keeps the value read so far: "3*4" is 3, "1FH" is 1, "(2+3)*4" and "*" are 0. This evaluator
/// returns the same values and reports the ignored text in <see cref="Ignored"/>, so the assembler can warn.
/// </summary>
internal sealed class Hc11ExpressionEvaluator
{
    private readonly Func<string, int?> lookup;
    private string text = "";
    private int pos;

    public bool Undefined { get; private set; }
    public List<string> UndefinedSymbols { get; } = new();
    public string? Error { get; private set; }

    /// <summary>Text that Wookie would ignore (from the first character it does not read), or null.</summary>
    public string? Ignored { get; private set; }

    /// <summary>True when the expression was empty (Wookie reads it as 0).</summary>
    public bool Empty { get; private set; }

    /// <summary>True when the expression divides by zero (/ or %); that step gives 0.</summary>
    public bool DivideByZero { get; private set; }

    /// <summary>The value before it is cut to 16 bits; outside -65,535 to 65,535 it does not fit in 16 bits.</summary>
    public long Unmasked { get; private set; }

    public Hc11ExpressionEvaluator(Func<string, int?> lookup, int locationCounter)
    {
        this.lookup = lookup;
    }

    /// <summary>Evaluates the string the way Wookie does.</summary>
    public int Evaluate(string expression)
    {
        text = expression;
        pos = 0;
        Undefined = false;
        Error = null;
        Ignored = null;
        Empty = 0 == text.Length;
        DivideByZero = false;
        Unmasked = 0;
        UndefinedSymbols.Clear();
        if (Empty) return 0;

        int sign = 1;
        if ('-' == text[0]) { sign = -1; ++pos; }
        if (!Term(out int value)) return Stop(0);
        value *= sign;
        while (pos < text.Length)
        {
            char op = text[pos];
            if (0 > "+-/%&|^".IndexOf(op)) return Stop(value);
            int at = pos;
            ++pos;
            if (!Term(out int right)) { pos = at; return Stop(value); }
            if (0 == right && op is '/' or '%') DivideByZero = true;
            value = op switch
            {
                '+' => value + right,
                '-' => value - right,
                '/' => 0 == right ? 0 : value / right,
                '%' => 0 == right ? 0 : value % right,
                '&' => value & right,
                '|' => value | right,
                '^' => value ^ right,
                _ => value,
            };
        }
        Unmasked = value;
        return value & 0xFFFF;
    }

    private int Stop(int value)
    {
        Ignored = text[pos..];
        Unmasked = value;
        return value & 0xFFFF;
    }

    /// <summary>Reads one term; false (with pos unchanged) when there is none Wookie can read.</summary>
    private bool Term(out int value)
    {
        value = 0;
        if (pos >= text.Length) return false;
        char c = text[pos];
        int start = pos;

        if ('\'' == c)
        {
            if (pos + 1 >= text.Length) return false;
            value = text[pos + 1];
            pos += 2;
            if (pos < text.Length && '\'' == text[pos]) ++pos; // a closing quote is allowed
            return true;
        }
        int radix = c switch { '$' => 16, '%' => 2, '@' => 8, _ => 0 };
        if (0 != radix)
        {
            ++pos;
            if (!Number(radix, out value)) { pos = start; return false; }
            return true;
        }
        if (char.IsDigit(c)) return Number(10, out value);
        if (IsSymbolStart(c))
        {
            while (pos < text.Length && IsSymbolChar(text[pos])) ++pos;
            string name = text[start..pos];
            int? v = lookup(name);
            if (null == v)
            {
                Undefined = true;
                UndefinedSymbols.Add(name);
                return true;
            }
            value = v.Value;
            return true;
        }
        return false;
    }

    private bool Number(int radix, out int value)
    {
        int start = pos;
        value = 0;
        while (pos < text.Length)
        {
            int d = DigitValue(text[pos]);
            if (0 > d || d >= radix) break;
            value = value * radix + d;
            ++pos;
        }
        return pos > start;
    }

    private static int DigitValue(char c) =>
        c >= '0' && c <= '9' ? c - '0' :
        c >= 'a' && c <= 'f' ? c - 'a' + 10 :
        c >= 'A' && c <= 'F' ? c - 'A' + 10 : -1;

    public static bool IsSymbolStart(char c) => char.IsAsciiLetter(c) || '.' == c || '_' == c;
    public static bool IsSymbolChar(char c) => char.IsAsciiLetterOrDigit(c) || '.' == c || '_' == c;
}
