// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Using as (the GNU assembler's manual), chapter "Assembler Directives".

using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace UBoardSim.Avr;

/// <summary>What an alignment directive asks for: a multiple of <paramref name="Boundary"/>, unless it is more than <paramref name="Most"/>
/// bytes away, with <paramref name="Fill"/> (null for none given), <paramref name="Size"/> bytes long, in between.</summary>
public readonly record struct AssemblyAlignment(long Boundary, long Most, string? Fill, int Size);

/// <summary>The directives of GNU as for data that are the same for every processor, and those that leave the program as it is.</summary>
public sealed class AssemblyData(IExpandingAssembler assembler)
{
    public const string FieldHasNoValue = "a field after .struct or .offset has no value: use .space for its size, and .data or .text before what goes in memory";

    private static readonly Dictionary<string, string> OtherNames = new()
    {
        [".dc.b"] = ".byte", [".dc.w"] = ".2byte", [".dc"] = ".2byte", [".dc.l"] = ".4byte", [".dc.a"] = ".4byte", [".dc.s"] = ".single", [".dc.d"] = ".double",
        [".float"] = ".single", [".string8"] = ".asciz", [".string"] = ".asciz", [".eqv"] = ".equiv", [".skip"] = ".space", [".zero"] = ".space",
        [".globl"] = ".global", [".sect"] = ".section",
    };

    /// <summary>The linker's, the debugger's, and the printed listing's information.</summary>
    private static readonly HashSet<string> WithoutEffect =
    [
        ".extern", ".type", ".size", ".file", ".ident", ".loc", ".local", ".weak", ".hidden", ".internal", ".protected", ".func", ".endfunc",
        ".line", ".version", ".gnu_attribute", ".stabs", ".stabn", ".stabd", ".list", ".nolist", ".title", ".sbttl", ".psize", ".eject",
    ];

    /// <summary>The name that <see cref="Directive"/> and the assemblers know a directive by.</summary>
    public static string NameOf(string directive) => OtherNames.GetValueOrDefault(directive, directive);

    /// <summary>Carries out a directive; false for one that is not among these.</summary>
    public bool Directive(string directive, List<string> args, string operands)
    {
        switch (directive)
        {
            case ".fill":
                Fill(args);
                return true;
            case ".single":
            case ".double":
            case ".float16":
                int size = directive switch { ".double" => 8, ".single" => 4, _ => 2 };
                foreach (string arg in Needed(directive, args)) assembler.Emit(Real(arg, size), size);
                return true;
            case ".octa":
                foreach (string arg in Needed(directive, args)) Octa(arg);
                return true;
            case ".uleb128":
            case ".sleb128":
                foreach (string arg in Needed(directive, args)) Leb128(arg, ".sleb128" == directive);
                return true;
            case ".string16":
            case ".string32":
                foreach (string arg in Needed(directive, args))
                {
                    foreach (int value in AssemblyText.ParseString(arg).Append(0)) assembler.Emit(value, ".string16" == directive ? 2 : 4);
                }
                return true;
            case ".base64":
                foreach (string arg in Needed(directive, args)) Base64(arg);
                return true;
            case ".print":
                assembler.Warn($".print: {operands.Trim('"')}");
                return true;
            case ".struct":
            case ".offset":
                if (1 < args.Count)
                {
                    throw new AssemblerException($"{directive} takes one value, the place of the first field: {directive} 0");
                }
                assembler.StartFields(0 < args.Count ? assembler.Constant(args[0]) : 0);
                return true;
            case ".subsection":
                throw new AssemblerException("subsections are not supported: put the lines in the order they have in memory");
            default:
                return Repeated(directive, args) || WithoutEffect.Contains(directive) || directive.StartsWith(".cfi_", StringComparison.Ordinal);
        }
    }

    /// <summary>Refuses a section's flags without quotes, and a type that a comment has hidden.</summary>
    public static void CheckSection(List<string> args)
    {
        if (1 < args.Count && !args[1].StartsWith('"'))
        {
            throw new AssemblerException($"a section's flags go in quotes: .section {args[0]}, \"aw\"");
        }
        if (1 < args.Count && 0 == args[^1].Length)
        {
            throw new AssemblerException(".section ends with a comma: where @ starts a comment, write % in its place, such as %progbits");
        }
    }

    /// <summary>Refuses a number after .text, .data, or .bss, which would put what follows elsewhere in the section.</summary>
    public void RequireNoSubsection(List<string> args)
    {
        if (0 < args.Count && 0 != assembler.Constant(args[0])) Directive(".subsection", args, "");
    }

    /// <summary>Reads an alignment directive, or gives null for another one.</summary>
    /// <param name="none">The operand of .align without one.</param>
    public AssemblyAlignment? Alignment(string directive, List<string> args, string none)
    {
        bool isPower = directive.StartsWith(".p2align", StringComparison.Ordinal) || ".align" == directive;
        string root = directive.TrimEnd('w', 'l');
        if (root is not (".align" or ".p2align" or ".balign") || (".align" == root && root != directive)) return null;
        string Operand(int index) => args.Count > index ? args[index] : "";
        long amount = assembler.Constant(0 < Operand(0).Length ? Operand(0) : none);
        long boundary = !isPower ? Math.Max(1, amount) : amount is >= 0 and < 31 ? 1L << (int)amount : 0;
        if (0 > amount || 0 == boundary || 0 != (boundary & (boundary - 1)))
        {
            throw new AssemblerException($"{directive} needs a power of 2");
        }
        long most = 0 < Operand(2).Length ? assembler.Constant(Operand(2)) : 0;
        return new AssemblyAlignment(boundary, 0 == most ? long.MaxValue : most, 0 < Operand(1).Length ? Operand(1) : null,
            root == directive ? 1 : directive.EndsWith('w') ? 2 : 4);
    }

    /// <summary>Fills up to an alignment with a value.</summary>
    public void Pad(long count, long value, int size)
    {
        if (0 != count % size)
        {
            throw new AssemblerException($"the alignment is {count} bytes away, which a value of {size} bytes cannot fill");
        }
        for (; 0 < count; count -= size) assembler.Emit(Low(value, size), size);
    }

    private static List<string> Needed(string directive, List<string> args) =>
        0 < args.Count ? args : throw new AssemblerException($"{directive} needs a value");

    private static long Low(long value, int size) => 8 > size ? value & ((1L << (8 * size)) - 1) : value;

    private void Fill(List<string> args)
    {
        if (args.Count is < 1 or > 3)
        {
            throw new AssemblerException(".fill takes a count, and then a size and a value: .fill 10, 1, 0xFF");
        }
        long count = assembler.Constant(args[0]), size = 1 < args.Count ? assembler.Constant(args[1]) : 1;
        if (0 > count || size is < 0 or > 8)
        {
            throw new AssemblerException(".fill needs a count that is not negative, and a size of 0 to 8");
        }
        // GNU as takes a value's low 32 bits, whatever the size.
        long value = 2 < args.Count ? assembler.Value(args[2]) & 0xFFFF_FFFF : 0;
        if (0 < size) Repeat(count, value, (int)size);
    }

    /// <summary>.dcb, some of one value, and .ds, room for some.</summary>
    private bool Repeated(string directive, List<string> args)
    {
        bool isRoom = directive.StartsWith(".ds", StringComparison.Ordinal);
        int size = directive[(isRoom ? 3 : Math.Min(4, directive.Length))..] switch { ".b" => 1, "" or ".w" => 2, ".l" or ".s" => 4, ".d" => 8, _ => 0 };
        if (0 == size || !(isRoom || directive.StartsWith(".dcb", StringComparison.Ordinal))) return false;
        if (args.Count is < 1 or > 2)
        {
            throw new AssemblerException($"{directive} takes a count{(isRoom ? "" : " and a value")}");
        }
        long count = assembler.Constant(args[0]);
        if (0 > count)
        {
            throw new AssemblerException($"{directive} needs a count that is not negative");
        }
        bool isReal = !isRoom && directive[^1] is 's' or 'd' && 1 < args.Count;
        long value = 2 > args.Count ? 0 : isReal ? Real(args[1], size) : assembler.Value(args[1]);
        Repeat(count, value, size);
        return true;
    }

    private void Repeat(long count, long value, int size)
    {
        assembler.RequireRoom(count * size);
        for (long k = 0; count > k; ++k) assembler.Emit(Low(value, size), size);
    }

    /// <summary>A number with a fraction, in <paramref name="size"/> bytes as IEEE 754 has them. GNU as lets 0f or 0d stand in front.</summary>
    private static long Real(string text, int size)
    {
        string number = 2 < text.Length && '0' == text[0] && char.ToLowerInvariant(text[1]) is 'f' or 'd' or 'r' or 'e' ? text[2..] : text;
        string plain = number.TrimStart('+', '-').ToLowerInvariant();
        bool isNegative = number.StartsWith('-');
        if (plain is "nan") return Low(isNegative ? -1 : long.MaxValue >> (64 - 8 * size), size);
        number = plain is "inf" or "infinity" ? $"{(isNegative ? "-" : "")}Infinity" : number;
        const NumberStyles Style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
        if (!double.TryParse(number, Style, CultureInfo.InvariantCulture, out double value) || !float.TryParse(number, Style, CultureInfo.InvariantCulture, out float single))
        {
            throw new AssemblerException($"\"{text}\" is not a number, such as 1.5 or -2e3");
        }
        if (8 == size) return BitConverter.DoubleToInt64Bits(value);
        // GNU as rounds a number halfway between two toward 0 in 2 bytes, and away from 0 in 4.
        if (2 == size)
        {
            var half = (Half)value;
            var smaller = 0 < value ? Half.BitDecrement(half) : Half.BitIncrement(half);
            if (Half.IsInfinity(half) && !double.IsInfinity(value))
            {
                throw new AssemblerException($"{text} is more than .float16 can hold, which is 65504");
            }
            return BitConverter.HalfToUInt16Bits(Math.Abs((double)half) > Math.Abs(value) && (double)half - value == value - (double)smaller ? smaller : half);
        }
        float further = 0 < value ? MathF.BitIncrement(single) : MathF.BitDecrement(single);
        return BitConverter.SingleToUInt32Bits(Math.Abs(single) < Math.Abs(value) && value - single == further - value ? further : single);
    }

    private void Octa(string text)
    {
        bool isHex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        if (!isHex || !BigInteger.TryParse("0" + text[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value))
        {
            value = assembler.Value(text);
        }
        if (128 < value.GetBitLength())
        {
            throw new AssemblerException($"{text} has more than 128 bits");
        }
        Span<byte> bytes = stackalloc byte[16];
        BinaryPrimitives.WriteUInt128LittleEndian(bytes, (UInt128)(value & UInt128.MaxValue));
        foreach (byte part in bytes) assembler.Emit(part, 1);
    }

    /// <summary>Seven bits of a number in each byte, the lowest first, with bit 7 set in all but the last.</summary>
    private void Leb128(string text, bool isSigned)
    {
        long value = assembler.Value(text);
        for (bool more = true; more;)
        {
            int part = (int)(value & 0x7F);
            value = isSigned ? value >> 7 : value >>> 7;
            more = isSigned ? !((0 == value && 0 == (part & 0x40)) || (-1 == value && 0 != (part & 0x40))) : 0 != value;
            assembler.Emit(part | (more ? 0x80 : 0), 1);
        }
    }

    private void Base64(string text)
    {
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(Encoding.Latin1.GetString([.. AssemblyText.ParseString(text).Select(c => (byte)c)]));
        }
        catch (FormatException)
        {
            throw new AssemblerException($"{text} is not base64 text");
        }
        foreach (byte value in bytes) assembler.Emit(value, 1);
    }
}
