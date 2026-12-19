// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;

namespace UBoardSim.Ucsim;

/// <summary>One way of writing a value, for the number converter: "Hex" and "$7F", for example.</summary>
public sealed record NumberForm(string Name, string Text);

/// <summary>
/// Converts a number written as the assembler writes numbers ($7F, %01111111, @177, 'A, 127, -1) to the forms a
/// program uses: hex, unsigned decimal, signed decimal (8-bit and 16-bit), binary, and the ASCII character.
/// A value from -128 to 255 is treated as a byte; up to 65,535 (or down to -32,768) as a 16-bit word.
/// </summary>
public static class NumberConverter
{
    /// <summary>The forms of the value, or an error message in <paramref name="error"/>.</summary>
    public static List<NumberForm> Convert(string? input, out string? error)
    {
        var forms = new List<NumberForm>();
        error = null;
        string s = (input ?? "").Trim().Replace("_", "");
        if (0 == s.Length) return forms;
        if (!TryParse(s, out long value, out error)) return forms;
        if (-32768 > value || 0xFFFF < value)
        {
            error = "The value must fit in 16 bits: -32,768 to 65,535 ($0000-$FFFF).";
            return forms;
        }
        bool isByte = value is >= -128 and <= 255;
        int bits = isByte ? 8 : 16;
        int raw = (int)(value & (isByte ? 0xFF : 0xFFFF));
        string hex = isByte ? $"${raw:X2}" : $"${raw:X4}";
        forms.Add(new NumberForm("Hex", hex));
        forms.Add(new NumberForm("Decimal (unsigned)", raw.ToString("N0", CultureInfo.InvariantCulture)));
        if (isByte) forms.Add(new NumberForm("Signed, 8 bits", Signed((sbyte)(byte)raw)));
        forms.Add(new NumberForm("Signed, 16 bits", Signed((short)(ushort)(value & 0xFFFF))));
        string binary = System.Convert.ToString(raw, 2).PadLeft(bits, '0');
        forms.Add(new NumberForm("Binary", "%" + string.Join(" ", Enumerable.Range(0, bits / 4).Select(k => binary.Substring(4 * k, 4)))));
        if (isByte)
            forms.Add(new NumberForm("ASCII", raw is >= 0x20 and < 0x7F ? $"'{(char)raw}" : "(not a printable character)"));
        return forms;
    }

    private static string Signed(int v) => 0 > v ? "−" + (-v).ToString("N0", CultureInfo.InvariantCulture) : v.ToString("N0", CultureInfo.InvariantCulture);

    private static bool TryParse(string s, out long value, out string? error)
    {
        value = 0;
        error = null;
        bool negative = false;
        if (s[0] is '-' or '−') { negative = true; s = s[1..].TrimStart(); }
        if (0 == s.Length) { error = "Type a number, for example $7F, %01111111, 'A, or -1."; return false; }
        int radix = 10;
        string digits = s;
        switch (s[0])
        {
            case '$': radix = 16; digits = s[1..]; break;
            case '%': radix = 2; digits = s[1..]; break;
            case '@': radix = 8; digits = s[1..]; break;
            case '\'':
                if (2 == s.Length || (3 == s.Length && '\'' == s[2]))
                {
                    value = negative ? -s[1] : s[1];
                    return true;
                }
                error = "A character is written 'A (one character after the quote).";
                return false;
        }
        if (digits.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && 10 == radix)
        {
            error = "The 68HC11 assembler writes hex with $, for example $7F (not 0x7F).";
            return false;
        }
        if (0 == digits.Length)
        {
            error = "Digits must follow " + s[0] + ".";
            return false;
        }
        long v = 0;
        foreach (char c in digits.Replace(" ", ""))
        {
            int d = c is >= '0' and <= '9' ? c - '0' : c is >= 'a' and <= 'f' ? c - 'a' + 10 : c is >= 'A' and <= 'F' ? c - 'A' + 10 : 99;
            if (d >= radix)
            {
                error = radix switch
                {
                    16 => $"'{c}' is not a hex digit (0-9, A-F).",
                    2 => $"'{c}' is not a binary digit (0 or 1).",
                    8 => $"'{c}' is not an octal digit (0-7).",
                    _ => $"'{c}' is not a decimal digit; start hex with $ and binary with %.",
                };
                return false;
            }
            v = v * radix + d;
            if (1_000_000 < v) { error = "The value must fit in 16 bits: -32,768 to 65,535 ($0000-$FFFF)."; return false; }
        }
        value = negative ? -v : v;
        return true;
    }
}
