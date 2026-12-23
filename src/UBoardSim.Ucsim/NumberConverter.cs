// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;

namespace UBoardSim.Ucsim;

/// <summary>One way of writing a value, for the number converter: "Hex" and "$7F", for example.</summary>
public sealed record NumberForm(string Name, string Text);

/// <summary>
/// Converts a number written as the assembler writes numbers ($7F, %01111111, @177, 'A, 127, -1, or for a GNU assembler
/// 0x7F, 0b01111111, 0177, 'A', 127, -1) to the forms a
/// program uses: hex, unsigned decimal, signed decimal (8-bit, 16-bit, and, for a 32-bit processor, 32-bit), binary, and the ASCII character.
/// A value from -128 to 255 is treated as a byte; up to 65,535 (or down to -32,768) as 16 bits; and a larger one, which only a
/// 32-bit processor takes, as 32.
/// </summary>
public static class NumberConverter
{
    /// <summary>The forms of the value, or an error message in <paramref name="error"/>.</summary>
    /// <param name="hexPrefix">What the chosen processor's assembler writes before a hex number: "$", or "0x" for a GNU
    /// assembler, which also writes 0b before a binary one. Either form is read.</param>
    /// <param name="wordBits">The width of the processor's largest registers: 16 or 32.</param>
    public static List<NumberForm> Convert(string? input, out string? error, string hexPrefix = "$", int wordBits = 16)
    {
        var forms = new List<NumberForm>();
        error = null;
        string s = (input ?? "").Trim().Replace("_", "");
        if (0 == s.Length) return forms;
        bool gnu = "$" != hexPrefix;
        if (!TryParse(s, gnu, wordBits, out long value, out error)) return forms;
        if (-(1L << (wordBits - 1)) > value || 1L << wordBits <= value)
        {
            error = TooLarge(hexPrefix, wordBits);
            return forms;
        }
        bool isByte = value is >= -128 and <= 255, fits16 = value is >= -32768 and <= 0xFFFF;
        int bits = isByte ? 8 : fits16 ? 16 : 32;
        long raw = value & ((1L << bits) - 1);
        string hex = hexPrefix + raw.ToString("X" + bits / 4);
        forms.Add(new NumberForm("Hex", hex));
        forms.Add(new NumberForm("Decimal (unsigned)", raw.ToString("N0", CultureInfo.InvariantCulture)));
        if (isByte) forms.Add(new NumberForm("Signed, 8 bits", Signed((sbyte)(byte)raw)));
        if (fits16) forms.Add(new NumberForm("Signed, 16 bits", Signed((short)(ushort)(value & 0xFFFF))));
        if (32 == wordBits) forms.Add(new NumberForm("Signed, 32 bits", Signed((int)(uint)(value & 0xFFFF_FFFF))));
        string binary = System.Convert.ToString(raw, 2).PadLeft(bits, '0');
        forms.Add(new NumberForm("Binary", (gnu ? "0b" : "%") + string.Join(" ", Enumerable.Range(0, bits / 4).Select(k => binary.Substring(4 * k, 4)))));
        if (isByte)
            forms.Add(new NumberForm("ASCII", raw is >= 0x20 and < 0x7F ? gnu ? $"'{(char)raw}'" : $"'{(char)raw}" : "(not a printable character)"));
        return forms;
    }

    private static string TooLarge(string hexPrefix, int wordBits) => 32 == wordBits
        ? $"The value must fit in 32 bits: -2,147,483,648 to 4,294,967,295 ({hexPrefix}00000000-{hexPrefix}FFFFFFFF)."
        : $"The value must fit in 16 bits: -32,768 to 65,535 ({hexPrefix}0000-{hexPrefix}FFFF).";

    private static string Signed(long v) => 0 > v ? "−" + (-v).ToString("N0", CultureInfo.InvariantCulture) : v.ToString("N0", CultureInfo.InvariantCulture);

    private static bool TryParse(string s, bool gnu, int wordBits, out long value, out string? error)
    {
        value = 0;
        error = null;
        string hexPrefix = gnu ? "0x" : "$";
        bool negative = false;
        if (s[0] is '-' or '−') { negative = true; s = s[1..].TrimStart(); }
        if (0 == s.Length) { error = gnu ? "Type a number, for example 0x7F, 0b01111111, 'A', or -1." : "Type a number, for example $7F, %01111111, 'A, or -1."; return false; }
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
            if (!gnu)
            {
                error = "The 68HC11 assembler writes hex with $, for example $7F (not 0x7F).";
                return false;
            }
            radix = 16;
            digits = digits[2..];
        }
        else if (gnu && 10 == radix && digits.StartsWith("0b", StringComparison.OrdinalIgnoreCase))
        {
            radix = 2;
            digits = digits[2..];
        }
        else if (gnu && 10 == radix && 1 < digits.Length && '0' == digits[0])
        {
            radix = 8; // as the assembler reads it: 010 is 8
        }
        if (0 == digits.Length)
        {
            error = "Digits must follow " + (char.IsAsciiDigit(s[0]) ? s[..Math.Min(2, s.Length)] : s[..1]) + ".";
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
                    8 => $"'{c}' is not an octal digit (0-7){(gnu ? "; a number that starts with 0 is octal" : "")}.",
                    _ => $"'{c}' is not a decimal digit; start hex with {(gnu ? "0x" : "$")} and binary with {(gnu ? "0b" : "%")}.",
                };
                return false;
            }
            v = v * radix + d;
            if (1L << wordBits <= v) { error = TooLarge(hexPrefix, wordBits); return false; }
        }
        value = negative ? -v : v;
        return true;
    }
}
