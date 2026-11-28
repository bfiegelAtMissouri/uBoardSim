// Ported from avr8js, src/utils/assembler.ts (https://github.com/wokwi/avr8js).
//
// Assemble AVR programs into a list of bytes. Based on code from https://github.com/tadpol/Avrian-Jump,
// refactored to TypeScript by Uri Shaked, and ported to C# for the uBoardSim tests.
//
// This was written with http://www.atmel.com/atmel/acrobat/doc0856.pdf. It is a bit short of features often found
// in an assembler, but there is enough here to build simple programs and run them.
//
// Copyright (C) 2020, Uri Shaked
// Copyright (c) 2012 Michael Conrad Tadpol Tilstra
// C# port Copyright (c) 2026 Brian Fiegel
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this software
// and associated documentation files (the "Software"), to deal in the Software without
// restriction, including without limitation the rights to use, copy, modify, merge, publish,
// distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the
// Software is furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING
// BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
// NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM,
// DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

using System.Globalization;
using System.Text.RegularExpressions;

namespace UBoardSim.Tests;

/// <summary>One assembled source line: its 1-based line number, text, byte address, and words as 4-digit hex.</summary>
public sealed record AssembledLine(int Line, string Text, int ByteOffset, IReadOnlyList<string> Words);

/// <summary>The result of <see cref="TestAssembler.Assemble"/>. On any error, Bytes and Lines are empty.</summary>
public sealed record AssemblyResult(
    byte[] Bytes, IReadOnlyList<string> Errors, IReadOnlyList<AssembledLine> Lines, IReadOnlyDictionary<string, int> Labels);

/// <summary>
/// The small two-pass assembler that the avr8js tests use to build test programs. It keeps the avr8js behavior,
/// including its error messages, so the ported tests check the same things. It is not the assembler for students.
/// </summary>
public static class TestAssembler
{
    private sealed class AssemblerError(string message) : Exception(message);

    /// <summary>What pass one produced for a line: words, or a function that makes them once all labels are known.</summary>
    private abstract record Pass1Bytes;

    private sealed record Words(string[] Hex) : Pass1Bytes;

    /// <summary>A one-word instruction with a forward label (avr8js returns a function).</summary>
    private sealed record DeferredWord(Func<Dictionary<string, int>, Pass1Bytes> Resolve) : Pass1Bytes;

    /// <summary>A two-word instruction with a forward label (avr8js returns [function, 'xxxx']).</summary>
    private sealed record DeferredTwoWords(Func<Dictionary<string, int>, Pass1Bytes> Resolve) : Pass1Bytes;

    private sealed class Pass1Line(int line, string text)
    {
        public int Line = line;
        public string Text = text;
        public int ByteOffset;
        public Pass1Bytes Bytes = new Words([]);
    }

    private delegate Pass1Bytes OpcodeHandler(string? a, string? b, int byteLoc, Dictionary<string, int> labels);

    private const RegexOptions Js = RegexOptions.ECMAScript | RegexOptions.CultureInvariant;
    private static readonly Regex RegisterPattern = new(@"[Rr](\d{1,2})", Js);
    private static readonly Regex WordRegisterPattern = new(@"[Rr](24|26|28|30)", Js);
    private static readonly Regex DisplacementPattern = new(@"([YZ])\+(\d+)", Js);
    private static readonly Regex CommentPattern = new(@"[#;].*$", Js);
    private static readonly Regex LabelPattern = new(@"^(\w+):", Js);
    private static readonly Regex CodePattern = new(@"^\s*(\w+)(?:\s+([^,]+)(?:,\s*(\S+))?)?\s*$", Js);

    private static Words Word(int value) => new([ZeroPad(value)]);

    private static Words TwoWords(int first, int second) => new([ZeroPad(first), ZeroPad(second)]);

    /// <summary>JavaScript parseInt(s) with no radix: leading decimal or 0x-prefixed hex digits; null for NaN.</summary>
    internal static int? ParseInt(string? s)
    {
        if (null == s)
        {
            return null;
        }
        int i = 0;
        while (i < s.Length && char.IsWhiteSpace(s[i]))
        {
            ++i;
        }
        int sign = 1;
        if (i < s.Length && ('+' == s[i] || '-' == s[i]))
        {
            sign = '-' == s[i] ? -1 : 1;
            ++i;
        }
        int radix = 10;
        if (i + 1 < s.Length && '0' == s[i] && ('x' == s[i + 1] || 'X' == s[i + 1]))
        {
            radix = 16;
            i += 2;
        }
        long value = 0;
        int digits = 0;
        while (i < s.Length)
        {
            int digit = char.IsAsciiDigit(s[i]) ? s[i] - '0'
                : char.IsAsciiHexDigit(s[i]) ? char.ToLowerInvariant(s[i]) - 'a' + 10
                : -1;
            if (digit < 0 || digit >= radix)
            {
                break;
            }
            value = Math.Min(value * radix + digit, int.MaxValue);
            ++digits;
            ++i;
        }
        return 0 == digits ? null : (int)(sign * value);
    }

    /// <summary>
    /// Gets a destination register index from a string and shifts it to where it is most commonly found. Also makes
    /// sure it is within the valid range.
    /// </summary>
    private static int DestRindex(string? r, int min = 0, int max = 31)
    {
        var match = null == r ? Match.Empty : RegisterPattern.Match(r);
        if (!match.Success)
        {
            throw new AssemblerError("Not a register: " + r);
        }
        int d = ParseInt(match.Groups[1].Value)!.Value;
        if (d < min || d > max)
        {
            throw new AssemblerError("Rd out of range: " + min + "<>" + max);
        }
        return (d & 0x1F) << 4;
    }

    /// <summary>
    /// Gets a source register index from a string and shifts it to where it is most commonly found. Also makes sure
    /// it is within the valid range.
    /// </summary>
    private static int SrcRindex(string? r, int min = 0, int max = 31)
    {
        var match = null == r ? Match.Empty : RegisterPattern.Match(r);
        if (!match.Success)
        {
            throw new AssemblerError("Not a register: " + r);
        }
        int d = ParseInt(match.Groups[1].Value)!.Value;
        if (d < min || d > max)
        {
            throw new AssemblerError("Rd out of range: " + min + "<>" + max);
        }
        int s = d & 0xF;
        s |= ((d >> 4) & 1) << 9;
        return s;
    }

    /// <summary>Gets a constant value and checks that it is in range.</summary>
    private static int ConstValue(string? r, int min = 0, int max = 255) =>
        ConstValue(ParseInt(r) ?? throw new AssemblerError("constant is not a number."), min, max);

    private static int ConstValue(int d, int min = 0, int max = 255)
    {
        if (d < min || d > max)
        {
            throw new AssemblerError("[Ks] out of range: " + min + "<>" + max);
        }
        return d;
    }

    /// <summary>Fits a two's-complement number into the given bit count.</summary>
    private static int FitTwoC(int r, int bits)
    {
        if (bits < 2)
        {
            throw new AssemblerError("Need at least 2 bits to be signed.");
        }
        if (bits > 16)
        {
            throw new AssemblerError("fitTwoC only works on 16bit numbers for now.");
        }
        if (Math.Abs(r) > Math.Pow(2, bits - 1))
        {
            throw new AssemblerError("Not enough bits for number. (" + r + ", " + bits + ")");
        }
        if (r < 0)
        {
            r = 0xFFFF + r + 1;
        }
        int mask = 0xFFFF >> (16 - bits);
        return r & mask;
    }

    /// <summary>
    /// Determines whether the input is an address or a label and looks it up if needed. Returns null for a label
    /// that does not exist (yet). If offset is not 0, converts from an absolute address to a relative one.
    /// </summary>
    private static int? ConstOrLabel(string? c, Dictionary<string, int> labels, int offset = 0)
    {
        int? d = ParseInt(c);
        if (null == d)
        {
            if (null != c && labels.TryGetValue(c, out int address))
            {
                d = address - offset;
            }
            else
            {
                return null;
            }
        }
        return d;
    }

    /// <summary>Converts a number to hex and left-pads it to 4 digits.</summary>
    private static string ZeroPad(int r) => r.ToString("x", CultureInfo.InvariantCulture).PadLeft(4, '0');

    /// <summary>Gets an indirect address register and shifts it to where it is commonly found.</summary>
    private static int StldXYZ(string? xyz) => xyz switch
    {
        "X" => 0x900C,
        "X+" => 0x900D,
        "-X" => 0x900E,
        "Y" => 0x8008,
        "Y+" => 0x9009,
        "-Y" => 0x900A,
        "Z" => 0x8000,
        "Z+" => 0x9001,
        "-Z" => 0x9002,
        _ => throw new AssemblerError(@"Not -?[XYZ]\+?"),
    };

    /// <summary>Gets an indirect address register with displacement and shifts it to where it is commonly found.</summary>
    private static int StldYZq(string? yzq)
    {
        var d = null == yzq ? Match.Empty : DisplacementPattern.Match(yzq);
        int r = 0x8000;
        if (!d.Success)
        {
            throw new AssemblerError("Invalid arguments");
        }
        switch (d.Groups[1].Value)
        {
            case "Y":
                r |= 0x8;
                break;
            case "Z":
                break;
            default:
                throw new AssemblerError("Not Y or Z with q");
        }
        int q = ParseInt(d.Groups[2].Value)!.Value;
        if (q < 0 || q > 64)
        {
            throw new AssemblerError("q is out of range");
        }
        r |= ((q & 0x20) << 8) | ((q & 0x18) << 7) | (q & 0x7);
        return r;
    }

    private static Words SetFlag(int a) => Word(0x9408 | (ConstValue(a, 0, 7) << 4));

    private static Pass1Bytes Branch(int baseOpcode, string bit, string? b, int byteLoc, Dictionary<string, int> labels)
    {
        int? k = ConstOrLabel(b, labels, byteLoc + 2);
        if (null == k)
        {
            return new DeferredWord(l => Branch(baseOpcode, bit, b, byteLoc, l));
        }
        int r = baseOpcode | ConstValue(bit, 0, 7);
        r |= FitTwoC(ConstValue(k.Value >> 1, -64, 63), 7) << 3;
        return Word(r);
    }

    private static Pass1Bytes Brbc(string bit, string? b, int byteLoc, Dictionary<string, int> l) => Branch(0xF400, bit, b, byteLoc, l);

    private static Pass1Bytes Brbs(string bit, string? b, int byteLoc, Dictionary<string, int> l) => Branch(0xF000, bit, b, byteLoc, l);

    private static Pass1Bytes LongJump(int baseOpcode, string? a, Dictionary<string, int> labels)
    {
        int? target = ConstOrLabel(a, labels);
        if (null == target)
        {
            return new DeferredTwoWords(l => LongJump(baseOpcode, a, l));
        }
        int k = ConstValue(target.Value, 0, 0x400000) >> 1;
        int lk = k & 0xFFFF;
        int hk = (k >> 16) & 0x3F;
        int r = baseOpcode | ((hk & 0x3E) << 3) | (hk & 1);
        return TwoWords(r, lk);
    }

    private static Pass1Bytes RelativeJump(int baseOpcode, string? a, int byteLoc, Dictionary<string, int> labels)
    {
        int? k = ConstOrLabel(a, labels, byteLoc + 2);
        if (null == k)
        {
            return new DeferredWord(l => RelativeJump(baseOpcode, a, byteLoc, l));
        }
        return Word(baseOpcode | FitTwoC(ConstValue(k.Value >> 1, -2048, 2047), 12));
    }

    private static Words WordRegisterImmediate(int baseOpcode, string? a, string? b)
    {
        int r = baseOpcode;
        var dm = null == a ? Match.Empty : WordRegisterPattern.Match(a);
        if (!dm.Success)
        {
            throw new AssemblerError("Rd must be 24, 26, 28, or 30");
        }
        int d = ParseInt(dm.Groups[1].Value)!.Value;
        d = (d - 24) / 2;
        r |= (d & 0x3) << 4;
        int k = ConstValue(b, 0, 63);
        r |= ((k & 0x30) << 2) | (k & 0x0F);
        return Word(r);
    }

    private static Words RegisterImmediate(int baseOpcode, string? a, string? b)
    {
        int r = baseOpcode | (DestRindex(a, 16, 31) & 0xF0);
        int k = ConstValue(b);
        r |= ((k & 0xF0) << 4) | (k & 0xF);
        return Word(r);
    }

    private static Words TwoRegisters(int baseOpcode, string? a, string? b) => Word(baseOpcode | DestRindex(a) | SrcRindex(b));

    private static Words ZRegister(int baseOpcode, string? a, string? b, string message)
    {
        if ("Z" != a)
        {
            throw new AssemblerError(message);
        }
        return Word(baseOpcode | DestRindex(b));
    }

    private static Words ProgramMemoryLoad(int noOperandOpcode, int zOffset, int zIncrementOffset, string? a, string? b)
    {
        if (string.IsNullOrEmpty(a))
        {
            return Word(noOperandOpcode);
        }
        int r = 0x9000 | DestRindex(a);
        r |= b switch
        {
            "Z" => zOffset,
            "Z+" => zIncrementOffset,
            _ => throw new AssemblerError("Bad operand"),
        };
        return Word(r);
    }

    /// <summary>Table of instructions that can be assembled.</summary>
    private static readonly Dictionary<string, OpcodeHandler> OpTable = new()
    {
        ["ADD"] = (a, b, _, _) => TwoRegisters(0x0C00, a, b),
        ["ADC"] = (a, b, _, _) => TwoRegisters(0x1C00, a, b),
        ["ADIW"] = (a, b, _, _) => WordRegisterImmediate(0x9600, a, b),
        ["AND"] = (a, b, _, _) => TwoRegisters(0x2000, a, b),
        ["ANDI"] = (a, b, _, _) => RegisterImmediate(0x7000, a, b),
        ["ASR"] = (a, _, _, _) => Word(0x9405 | DestRindex(a)),
        ["BCLR"] = (a, _, _, _) => Word(0x9488 | ((ConstValue(a, 0, 7) & 0x7) << 4)),
        ["BLD"] = (a, b, _, _) => Word(0xF800 | DestRindex(a) | (ConstValue(b, 0, 7) & 0x7)),
        ["BRBC"] = (a, b, loc, l) => Brbc(a ?? "", b, loc, l),
        ["BRBS"] = (a, b, loc, l) => Brbs(a ?? "", b, loc, l),
        ["BRCC"] = (a, _, loc, l) => Brbc("0", a, loc, l),
        ["BRCS"] = (a, _, loc, l) => Brbs("0", a, loc, l),
        ["BREAK"] = (_, _, _, _) => new Words(["9598"]),
        ["BREQ"] = (a, _, loc, l) => Brbs("1", a, loc, l),
        ["BRGE"] = (a, _, loc, l) => Brbc("4", a, loc, l),
        ["BRHC"] = (a, _, loc, l) => Brbc("5", a, loc, l),
        ["BRHS"] = (a, _, loc, l) => Brbs("5", a, loc, l),
        ["BRID"] = (a, _, loc, l) => Brbc("7", a, loc, l),
        ["BRIE"] = (a, _, loc, l) => Brbs("7", a, loc, l),
        ["BRLO"] = (a, _, loc, l) => Brbs("0", a, loc, l),
        ["BRLT"] = (a, _, loc, l) => Brbs("4", a, loc, l),
        ["BRMI"] = (a, _, loc, l) => Brbs("2", a, loc, l),
        ["BRNE"] = (a, _, loc, l) => Brbc("1", a, loc, l),
        ["BRPL"] = (a, _, loc, l) => Brbc("2", a, loc, l),
        ["BRSH"] = (a, _, loc, l) => Brbc("0", a, loc, l),
        ["BRTC"] = (a, _, loc, l) => Brbc("6", a, loc, l),
        ["BRTS"] = (a, _, loc, l) => Brbs("6", a, loc, l),
        ["BRVC"] = (a, _, loc, l) => Brbc("3", a, loc, l),
        ["BRVS"] = (a, _, loc, l) => Brbs("3", a, loc, l),
        ["BSET"] = (a, _, _, _) => Word(0x9408 | ((ConstValue(a, 0, 7) & 0x7) << 4)),
        ["BST"] = (a, b, _, _) => Word(0xFA00 | DestRindex(a) | ConstValue(b, 0, 7)),
        ["CALL"] = (a, _, _, l) => LongJump(0x940E, a, l),
        ["CBI"] = (a, b, _, _) => Word(0x9800 | (ConstValue(a, 0, 31) << 3) | ConstValue(b, 0, 7)),
        // The avr8js table spells CBR as "CRB"; kept so the port matches it.
        ["CRB"] = (a, b, loc, l) => OpTable!["ANDI"](a, (~ConstValue(b) & 0xFF).ToString(CultureInfo.InvariantCulture), loc, l),
        ["CLC"] = (_, _, _, _) => new Words(["9488"]),
        ["CLH"] = (_, _, _, _) => new Words(["94d8"]),
        ["CLI"] = (_, _, _, _) => new Words(["94f8"]),
        ["CLN"] = (_, _, _, _) => new Words(["94a8"]),
        ["CLR"] = (a, _, loc, l) => OpTable!["EOR"](a, a, loc, l),
        ["CLS"] = (_, _, _, _) => new Words(["94c8"]),
        ["CLT"] = (_, _, _, _) => new Words(["94e8"]),
        ["CLV"] = (_, _, _, _) => new Words(["94b8"]),
        ["CLZ"] = (_, _, _, _) => new Words(["9498"]),
        ["COM"] = (a, _, _, _) => Word(0x9400 | DestRindex(a)),
        ["CP"] = (a, b, _, _) => TwoRegisters(0x1400, a, b),
        ["CPC"] = (a, b, _, _) => TwoRegisters(0x0400, a, b),
        ["CPI"] = (a, b, _, _) => RegisterImmediate(0x3000, a, b),
        ["CPSE"] = (a, b, _, _) => TwoRegisters(0x1000, a, b),
        ["DEC"] = (a, _, _, _) => Word(0x940A | DestRindex(a)),
        ["DES"] = (a, _, _, _) => Word(0x940B | (ConstValue(a, 0, 15) << 4)),
        ["EICALL"] = (_, _, _, _) => new Words(["9519"]),
        ["EIJMP"] = (_, _, _, _) => new Words(["9419"]),
        ["ELPM"] = (a, b, _, _) => ProgramMemoryLoad(0x95D8, 6, 7, a, b),
        ["EOR"] = (a, b, _, _) => TwoRegisters(0x2400, a, b),
        ["FMUL"] = (a, b, _, _) => Word(0x0308 | (DestRindex(a, 16, 23) & 0x70) | (SrcRindex(b, 16, 23) & 0x7)),
        ["FMULS"] = (a, b, _, _) => Word(0x0380 | (DestRindex(a, 16, 23) & 0x70) | (SrcRindex(b, 16, 23) & 0x7)),
        ["FMULSU"] = (a, b, _, _) => Word(0x0388 | (DestRindex(a, 16, 23) & 0x70) | (SrcRindex(b, 16, 23) & 0x7)),
        ["ICALL"] = (_, _, _, _) => new Words(["9509"]),
        ["IJMP"] = (_, _, _, _) => new Words(["9409"]),
        ["IN"] = (a, b, _, _) =>
        {
            int r = 0xB000 | DestRindex(a);
            int A = ConstValue(b, 0, 63);
            r |= ((A & 0x30) << 5) | (A & 0x0F);
            return Word(r);
        },
        ["INC"] = (a, _, _, _) => Word(0x9403 | DestRindex(a)),
        ["JMP"] = (a, _, _, l) => LongJump(0x940C, a, l),
        ["LAC"] = (a, b, _, _) => ZRegister(0x9206, a, b, "First Operand is not Z"),
        ["LAS"] = (a, b, _, _) => ZRegister(0x9205, a, b, "First Operand is not Z"),
        ["LAT"] = (a, b, _, _) => ZRegister(0x9207, a, b, "First Operand is not Z"),
        ["LD"] = (a, b, _, _) => Word(0x0000 | DestRindex(a) | StldXYZ(b)),
        ["LDD"] = (a, b, _, _) => Word(0x0000 | DestRindex(a) | StldYZq(b)),
        ["LDI"] = (a, b, _, _) => RegisterImmediate(0xE000, a, b),
        ["LDS"] = (a, b, _, _) =>
        {
            int k = ConstValue(b, 0, 65535);
            int r = 0x9000 | DestRindex(a);
            return TwoWords(r, k);
        },
        ["LPM"] = (a, b, _, _) => ProgramMemoryLoad(0x95C8, 4, 5, a, b),
        ["LSL"] = (a, _, loc, l) => OpTable!["ADD"](a, a, loc, l),
        ["LSR"] = (a, _, _, _) => Word(0x9406 | DestRindex(a)),
        ["MOV"] = (a, b, _, _) => TwoRegisters(0x2C00, a, b),
        // Uses DestRindex on both operands for simpler shifting.
        ["MOVW"] = (a, b, _, _) => Word(0x0100 | ((DestRindex(a) >> 1) & 0xF0) | ((DestRindex(b) >> 5) & 0xF)),
        ["MUL"] = (a, b, _, _) => TwoRegisters(0x9C00, a, b),
        ["MULS"] = (a, b, _, _) => Word(0x0200 | (DestRindex(a, 16, 31) & 0xF0) | (SrcRindex(b, 16, 31) & 0xF)),
        ["MULSU"] = (a, b, _, _) => Word(0x0300 | (DestRindex(a, 16, 23) & 0x70) | (SrcRindex(b, 16, 23) & 0x7)),
        ["NEG"] = (a, _, _, _) => Word(0x9401 | DestRindex(a)),
        ["NOP"] = (_, _, _, _) => new Words(["0000"]),
        ["OR"] = (a, b, _, _) => TwoRegisters(0x2800, a, b),
        ["ORI"] = (a, b, _, _) => RegisterImmediate(0x6000, a, b),
        ["OUT"] = (a, b, _, _) =>
        {
            int r = 0xB800 | DestRindex(b);
            int A = ConstValue(a, 0, 63);
            r |= ((A & 0x30) << 5) | (A & 0x0F);
            return Word(r);
        },
        ["POP"] = (a, _, _, _) => Word(0x900F | DestRindex(a)),
        ["PUSH"] = (a, _, _, _) => Word(0x920F | DestRindex(a)),
        ["RCALL"] = (a, _, loc, l) => RelativeJump(0xD000, a, loc, l),
        ["RET"] = (_, _, _, _) => new Words(["9508"]),
        ["RETI"] = (_, _, _, _) => new Words(["9518"]),
        ["RJMP"] = (a, _, loc, l) => RelativeJump(0xC000, a, loc, l),
        ["ROL"] = (a, _, loc, l) => OpTable!["ADC"](a, a, loc, l),
        ["ROR"] = (a, _, _, _) => Word(0x9407 | DestRindex(a)),
        ["SBC"] = (a, b, _, _) => TwoRegisters(0x0800, a, b),
        ["SBCI"] = (a, b, _, _) => RegisterImmediate(0x4000, a, b),
        ["SBI"] = (a, b, _, _) => Word(0x9A00 | (ConstValue(a, 0, 31) << 3) | ConstValue(b, 0, 7)),
        ["SBIC"] = (a, b, _, _) => Word(0x9900 | (ConstValue(a, 0, 31) << 3) | ConstValue(b, 0, 7)),
        ["SBIS"] = (a, b, _, _) => Word(0x9B00 | (ConstValue(a, 0, 31) << 3) | ConstValue(b, 0, 7)),
        ["SBIW"] = (a, b, _, _) => WordRegisterImmediate(0x9700, a, b),
        ["SBR"] = (a, b, _, _) => RegisterImmediate(0x6000, a, b),
        ["SBRC"] = (a, b, _, _) => Word(0xFC00 | DestRindex(a) | ConstValue(b, 0, 7)),
        ["SBRS"] = (a, b, _, _) => Word(0xFE00 | DestRindex(a) | ConstValue(b, 0, 7)),
        ["SEC"] = (_, _, _, _) => SetFlag(0),
        ["SEH"] = (_, _, _, _) => SetFlag(5),
        ["SEI"] = (_, _, _, _) => SetFlag(7),
        ["SEN"] = (_, _, _, _) => SetFlag(2),
        ["SER"] = (a, _, _, _) => Word(0xEF0F | (DestRindex(a, 16, 31) & 0xF0)),
        ["SES"] = (_, _, _, _) => SetFlag(4),
        ["SET"] = (_, _, _, _) => SetFlag(6),
        ["SEV"] = (_, _, _, _) => SetFlag(3),
        ["SEZ"] = (_, _, _, _) => SetFlag(1),
        ["SLEEP"] = (_, _, _, _) => new Words(["9588"]),
        ["SPM"] = (a, _, _, _) =>
        {
            if (string.IsNullOrEmpty(a))
            {
                return new Words(["95e8"]);
            }
            if ("Z+" != a)
            {
                throw new AssemblerError("Bad param to SPM");
            }
            return new Words(["95f8"]);
        },
        ["ST"] = (a, b, _, _) => Word(0x0200 | DestRindex(b) | StldXYZ(a)),
        ["STD"] = (a, b, _, _) => Word(0x0200 | DestRindex(b) | StldYZq(a)),
        ["STS"] = (a, b, _, _) =>
        {
            int k = ConstValue(a, 0, 65535);
            int r = 0x9200 | DestRindex(b);
            return TwoWords(r, k);
        },
        ["SUB"] = (a, b, _, _) => TwoRegisters(0x1800, a, b),
        ["SUBI"] = (a, b, _, _) => RegisterImmediate(0x5000, a, b),
        ["SWAP"] = (a, _, _, _) => Word(0x9402 | DestRindex(a)),
        ["TST"] = (a, _, loc, l) => OpTable!["AND"](a, a, loc, l),
        ["WDR"] = (_, _, _, _) => new Words(["95a8"]),
        ["XCH"] = (a, b, _, _) =>
        {
            int r = 0x9204 | DestRindex(b);
            if ("Z" != a)
            {
                throw new AssemblerError("Bad param, not Z");
            }
            return Word(r);
        },
    };

    /// <summary>Size in bytes that a pass-one entry takes.</summary>
    private static int ElementSize(Pass1Bytes bytes) => bytes switch
    {
        Words w => w.Hex.Length * 2,
        DeferredWord => 2,
        DeferredTwoWords => 4,
        _ => 0,
    };

    private static (Dictionary<string, int> Labels, List<string> Errors, List<Pass1Line> Lines) PassOne(string input)
    {
        string[] lines = input.Split('\n');
        int byteOffset = 0;
        var labelTable = new Dictionary<string, int>();
        var replacements = new Dictionary<string, string?>();
        var errorTable = new List<string>();
        var lineTable = new List<Pass1Line>();

        for (int idx = 0; idx < lines.Length; ++idx)
        {
            string res = lines[idx].Trim();
            if (0 == res.Length)
            {
                continue;
            }
            var lt = new Pass1Line(idx + 1, res);
            res = CommentPattern.Replace(res, "").Trim(); /* strip off comments. */
            if (0 == res.Length)
            {
                continue;
            }
            /* check for a label */
            var label = LabelPattern.Match(res);
            if (label.Success)
            {
                labelTable[label.Groups[1].Value] = byteOffset;
                res = LabelPattern.Replace(res, "", 1).Trim(); /* strip out label. */
            }
            if (0 == res.Length)
            {
                continue;
            }
            /* Check for a mnemonic line */
            var resMatch = CodePattern.Match(res);
            try
            {
                if (!resMatch.Success)
                {
                    throw new AssemblerError("doesn't match as code!");
                }
                string? operand1 = resMatch.Groups[2].Success ? resMatch.Groups[2].Value : null;
                string? operand2 = resMatch.Groups[3].Success ? resMatch.Groups[3].Value : null;

                /* do opcode */
                string instruction = resMatch.Groups[1].Value.ToUpperInvariant().Trim();
                switch (instruction)
                {
                    case "_REPLACE":
                        if (null != operand1)
                        {
                            replacements[operand1] = operand2;
                        }
                        continue;
                    case "_LOC":
                    {
                        int num = ParseInt(operand1) ?? throw new AssemblerError("Location is not a number.");
                        if (0 != (num & 0x1))
                        {
                            throw new AssemblerError("Location is odd");
                        }
                        byteOffset = num;
                        continue;
                    }
                    case "_IW":
                    {
                        // As in avr8js, _IW reserves a word but the line is not added to the line table, so the
                        // word stays 0.
                        int num = ParseInt(operand1) ?? throw new AssemblerError("Immeadiate Word is not a number.");
                        lt.Bytes = Word(num);
                        lt.ByteOffset = byteOffset;
                        byteOffset += 2;
                        continue;
                    }
                }

                if (!OpTable.TryGetValue(instruction, out var handler))
                {
                    throw new AssemblerError("No such instruction: " + instruction);
                }

                /* do replacements on parameters. */
                if (null != operand1 && replacements.TryGetValue(operand1, out var replacement1))
                {
                    operand1 = replacement1;
                }
                if (null != operand2 && replacements.TryGetValue(operand2, out var replacement2))
                {
                    operand2 = replacement2;
                }

                var bytes = handler(operand1, operand2, byteOffset, labelTable);
                lt.ByteOffset = byteOffset;
                byteOffset += ElementSize(bytes);
                lt.Bytes = bytes;
                lineTable.Add(lt);
            }
            catch (Exception err)
            {
                errorTable.Add("Line " + idx + ": " + err.Message);
            }
        }

        return (labelTable, errorTable, lineTable);
    }

    /// <summary>Handles any forward-referenced labels that were deferred in pass one.</summary>
    private static AssemblyResult PassTwo(List<Pass1Line> lineTable, Dictionary<string, int> labels)
    {
        var errorTable = new List<string>();
        var lastElement = lineTable.LastOrDefault();
        int byteSize = null != lastElement ? lastElement.ByteOffset + ElementSize(lastElement.Bytes) : 0;
        var resultTable = new byte[byteSize];
        var lines = new List<AssembledLine>();
        foreach (var ltEntry in lineTable)
        {
            try
            {
                /* Look for functions left over from pass one. */
                if (ltEntry.Bytes is DeferredWord word)
                {
                    ltEntry.Bytes = word.Resolve(labels);
                    if (ltEntry.Bytes is not Words)
                    {
                        throw new AssemblerError("unknown return type from optable.");
                    }
                }
                else if (ltEntry.Bytes is DeferredTwoWords twoWords)
                {
                    ltEntry.Bytes = twoWords.Resolve(labels);
                    if (ltEntry.Bytes is not Words)
                    {
                        throw new AssemblerError("Not an array of strings.");
                    }
                }

                /* copy bytes out of the line table into the results. */
                var hex = ((Words)ltEntry.Bytes).Hex;
                if (hex.Length < 1)
                {
                    throw new AssemblerError("Empty array in lineTable.");
                }
                for (int j = 0, bi = ltEntry.ByteOffset; j < hex.Length; ++j, bi += 2)
                {
                    resultTable[bi + 1] = byte.Parse(hex[j].AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    resultTable[bi] = byte.Parse(hex[j].AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                }
            }
            catch (Exception err)
            {
                errorTable.Add("Line: " + ltEntry.Line + ": " + err.Message);
            }
            lines.Add(new AssembledLine(ltEntry.Line, ltEntry.Text, ltEntry.ByteOffset,
                ltEntry.Bytes is Words w ? w.Hex : []));
        }

        return new AssemblyResult(resultTable, errorTable, lines, labels);
    }

    /// <summary>Assembles <paramref name="input"/>. On any pass-one error, the result has no bytes or lines.</summary>
    public static AssemblyResult Assemble(string input)
    {
        var (labels, errors, lines) = PassOne(input);
        if (errors.Count > 0)
        {
            return new AssemblyResult([], errors, [], new Dictionary<string, int>());
        }
        return PassTwo(lines, labels);
    }
}
