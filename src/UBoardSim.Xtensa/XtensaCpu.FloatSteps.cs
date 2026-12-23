// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: tools/measurements/s3_float, what a Feather ESP32-S3 TFT gave for each instruction here; the instruction set
// reference names them without their results.

using System.Numerics;

namespace UBoardSim.Xtensa;

/// <summary>
/// The steps of the library's division and square root. DIV0.S and SQRT0.S give a first approximation of the reciprocal and of
/// the reciprocal square root from a table, for the operand that NEXP01.S scales to 1 to 4 by an even power of two and negates.
/// MADDN.S refines them, rounding to nearest and setting no flags. MKDADJ.S and MKSADJ.S work out the power of two that the
/// result lacks and the results that are zero, infinite, or not a number, in a word that ADDEXPM.S and ADDEXP.S add to the
/// exponents of the approximate result and of the reciprocal: the first takes the power's multiple of 32 and the second the rest,
/// each times 8, so that the lower 3 bits of the exponents keep the numbers' own. DIVN.S takes them apart again and rounds once.
/// RECIP0.S and RSQRT0.S are the approximations with their exponents.
/// </summary>
public sealed partial class XtensaCpu
{
    // The highest 7 bits of the approximations' mantissas, by the operand's highest 7, and for the square root by the lowest bit of
    // the exponent and the highest 6.
    static ReadOnlySpan<byte> ReciprocalTable =>
    [
        0x7F, 0x7D, 0x7B, 0x79, 0x77, 0x75, 0x74, 0x72, 0x70, 0x6E, 0x6D, 0x6B, 0x69, 0x68, 0x66, 0x64,
        0x63, 0x61, 0x60, 0x5E, 0x5D, 0x5B, 0x5A, 0x58, 0x57, 0x55, 0x54, 0x53, 0x51, 0x50, 0x4F, 0x4D,
        0x4C, 0x4B, 0x4A, 0x48, 0x47, 0x46, 0x45, 0x44, 0x42, 0x41, 0x40, 0x3F, 0x3E, 0x3D, 0x3C, 0x3B,
        0x3A, 0x39, 0x38, 0x37, 0x36, 0x35, 0x34, 0x33, 0x32, 0x31, 0x30, 0x2F, 0x2E, 0x2D, 0x2C, 0x2B,
        0x2A, 0x29, 0x28, 0x28, 0x27, 0x26, 0x25, 0x24, 0x23, 0x23, 0x22, 0x21, 0x20, 0x1F, 0x1F, 0x1E,
        0x1D, 0x1C, 0x1C, 0x1B, 0x1A, 0x19, 0x19, 0x18, 0x17, 0x17, 0x16, 0x15, 0x15, 0x14, 0x13, 0x13,
        0x12, 0x11, 0x11, 0x10, 0x0F, 0x0F, 0x0E, 0x0E, 0x0D, 0x0C, 0x0C, 0x0B, 0x0B, 0x0A, 0x09, 0x09,
        0x08, 0x08, 0x07, 0x07, 0x06, 0x05, 0x05, 0x04, 0x04, 0x03, 0x03, 0x02, 0x02, 0x01, 0x01, 0x01,
    ];

    static ReadOnlySpan<byte> RootTable =>
    [
        0x7F, 0x7D, 0x7B, 0x79, 0x77, 0x76, 0x74, 0x72, 0x71, 0x6F, 0x6D, 0x6C, 0x6A, 0x69, 0x67, 0x66,
        0x64, 0x63, 0x61, 0x60, 0x5F, 0x5D, 0x5C, 0x5B, 0x5A, 0x58, 0x57, 0x56, 0x55, 0x54, 0x53, 0x52,
        0x50, 0x4F, 0x4E, 0x4D, 0x4C, 0x4B, 0x4A, 0x49, 0x48, 0x47, 0x46, 0x46, 0x45, 0x44, 0x43, 0x42,
        0x41, 0x40, 0x3F, 0x3F, 0x3E, 0x3D, 0x3C, 0x3B, 0x3B, 0x3A, 0x39, 0x38, 0x38, 0x37, 0x36, 0x35,
        0x34, 0x33, 0x32, 0x30, 0x2F, 0x2E, 0x2C, 0x2B, 0x2A, 0x29, 0x28, 0x27, 0x26, 0x25, 0x23, 0x22,
        0x21, 0x20, 0x1F, 0x1E, 0x1E, 0x1D, 0x1C, 0x1B, 0x1A, 0x19, 0x18, 0x17, 0x17, 0x16, 0x15, 0x14,
        0x13, 0x13, 0x12, 0x11, 0x10, 0x10, 0x0F, 0x0E, 0x0E, 0x0D, 0x0C, 0x0C, 0x0B, 0x0A, 0x0A, 0x09,
        0x09, 0x08, 0x07, 0x07, 0x06, 0x06, 0x05, 0x04, 0x04, 0x03, 0x03, 0x02, 0x02, 0x01, 0x01, 0x00,
    ];

    const uint SignBit = 0x8000_0000, Infinity = 0x7F80_0000, MantissaBits = 0x007F_FFFF, HiddenBit = 0x0080_0000;

    // MKDADJ.S's and MKSADJ.S's codes for a result that needs no rounding; the odd one is its negative.
    const int ZeroCode = 0, InfinityCode = 2, NanCode = 4;
    // The multiple of 32 that goes with a code.
    const int CodedScale = 12;

    static int ExponentField(uint bits) => (int)(bits >> 23 & 0xFF);

    static bool IsZero(uint bits) => 0 == bits << 1;

    static bool IsInfinite(uint bits) => Infinity == (bits & ~SignBit);

    /// <summary>The exponent and mantissa of 1.m times 2^exponent; a subnormal is normalized, and zero is taken as 1.</summary>
    static (int Exponent, uint Mantissa) Split(uint bits)
    {
        uint mantissa = bits & MantissaBits;
        int field = ExponentField(bits);
        if (0 != field) return (field - 127, mantissa);
        if (0 == mantissa) return (0, 0);
        int shift = BitOperations.LeadingZeroCount(mantissa) - 8;
        return (-126 - shift, mantissa << shift & MantissaBits);
    }

    static uint ScaleToOne(uint bits)
    {
        if (IsNan(bits)) return bits ^ SignBit;
        var (exponent, mantissa) = Split(bits);
        return ~bits & SignBit | (uint)(127 + (exponent & 1)) << 23 | mantissa;
    }

    static uint ReciprocalMantissa(uint mantissa) => (uint)ReciprocalTable[(int)(mantissa >> 16)] << 16;

    static uint RootMantissa(int exponent, uint mantissa) => (uint)RootTable[(exponent & 1) << 6 | (int)(mantissa >> 17)] << 16;

    static uint FirstReciprocal(uint bits)
    {
        var (exponent, mantissa) = Split(bits);
        return bits & SignBit | (uint)(126 - (exponent & 1)) << 23 | ReciprocalMantissa(mantissa);
    }

    static uint FirstRoot(uint bits)
    {
        var (exponent, mantissa) = Split(bits);
        return bits & SignBit | 126u << 23 | RootMantissa(IsZero(bits) ? 1 : exponent, mantissa);
    }

    /// <summary>A number with a mantissa of few bits, whose exponent may be past the ends.</summary>
    static uint Assemble(uint sign, int field, uint mantissa) =>
        255 <= field ? sign | Infinity : 0 < field ? sign | (uint)field << 23 | mantissa : sign | (HiddenBit | mantissa) >> 1 - field;

    uint ApproximateReciprocal(uint bits)
    {
        uint sign = bits & SignBit;
        if (IsZero(bits))
        {
            Raise(DivideByZero);
            return sign | Infinity;
        }
        if (IsInfinite(bits)) return sign;
        var (exponent, mantissa) = Split(bits);
        uint result = ReciprocalMantissa(mantissa);
        if (!IsNan(bits)) return Assemble(sign, 126 - exponent, result);
        if (IsSignaling(bits)) Raise(Invalid);
        return sign | DefaultNan | result >> 1;
    }

    uint ApproximateRoot(uint bits)
    {
        uint sign = bits & SignBit;
        if (IsZero(bits))
        {
            Raise(DivideByZero);
            return sign | Infinity;
        }
        if (Infinity == bits) return 0;
        var (exponent, mantissa) = Split(bits);
        uint result = RootMantissa(exponent, mantissa);
        if (!IsNan(bits) && 0 == sign) return Assemble(0, 126 - (exponent >> 1), result);
        if (!IsNan(bits) || IsSignaling(bits)) Raise(Invalid);
        return sign | DefaultNan | result;
    }

    static uint ScaleWord(int multiple, int rest) => (uint)(127 + 8 * rest & 0xFF) << 23 | (uint)(127 + 8 * multiple & 0xFF) << 14;

    static uint PowerWord(int power) => ScaleWord(power >> 5, power & 31);

    uint DivisionScale(uint divisor, uint dividend)
    {
        int negative = (int)((divisor ^ dividend) >> 31);
        if (IsNan(divisor) || IsNan(dividend))
        {
            if (IsSignaling(divisor) || IsSignaling(dividend)) Raise(Invalid);
            return ScaleWord(CodedScale, NanCode + negative);
        }
        if ((IsInfinite(divisor) && IsInfinite(dividend)) || (IsZero(divisor) && IsZero(dividend)))
        {
            Raise(Invalid);
            return ScaleWord(CodedScale, NanCode + negative);
        }
        if (IsInfinite(dividend)) return ScaleWord(CodedScale, InfinityCode + negative);
        if (IsZero(divisor))
        {
            Raise(DivideByZero);
            return ScaleWord(CodedScale, InfinityCode + negative);
        }
        if (IsZero(dividend) || IsInfinite(divisor)) return ScaleWord(CodedScale, ZeroCode + negative);
        return PowerWord((Split(dividend).Exponent & ~1) - (Split(divisor).Exponent & ~1));
    }

    uint RootScale(uint bits)
    {
        if (IsNan(bits))
        {
            if (IsSignaling(bits)) Raise(Invalid);
            return ScaleWord(CodedScale, NanCode);
        }
        if (IsZero(bits)) return ScaleWord(CodedScale, ZeroCode + (int)(bits >> 31));
        if (0 != (bits & SignBit))
        {
            Raise(Invalid);
            return ScaleWord(CodedScale, NanCode);
        }
        return Infinity == bits ? ScaleWord(CodedScale, InfinityCode) : PowerWord(Split(bits).Exponent >> 1);
    }

    /// <summary>ADDEXP.S: the sign and the exponent of <paramref name="scale"/> onto those of <paramref name="bits"/>.</summary>
    static uint AddExponent(uint bits, uint scale) =>
        (bits ^ scale) & SignBit | (uint)(ExponentField(bits) + ExponentField(scale) - 127 & 0xFF) << 23 | bits & MantissaBits;

    /// <summary>A number with the lower 3 bits of its exponent, from -3 to 4, without the scale in the upper 5.</summary>
    static double Unscaled(uint bits) => ToFloat(bits & (SignBit | MantissaBits) | (uint)(124 + (ExponentField(bits) - 124 & 7)) << 23);

    /// <summary>DIVN.S: the approximate result plus the remainder times the reciprocal, times the power of two in their
    /// exponents, rounded.</summary>
    uint FinishDivision(uint result, uint remainder, uint reciprocal)
    {
        int multiple = ExponentField(result) - 124 >> 3, rest = ExponentField(reciprocal) - 124 >> 3 & 31, power = 32 * multiple + rest;
        bool coded = CodedScale == multiple && 8 > rest;
        if (CodedScale <= multiple && !coded) power -= 1024;
        if (IsNan(remainder))
        {
            if (-150 > power) Raise(Inexact | Underflow);
            else if (150 < power && !coded) Raise(Inexact | Overflow);
            return Quiet(remainder);
        }
        if (coded)
        {
            uint negative = (uint)(rest & 1) << 31;
            return (rest & ~1) switch { InfinityCode => negative | Infinity, NanCode => DefaultNan, _ => negative };
        }
        double value = IsInfinite(remainder) ? Math.CopySign(Math.ScaleB(1.0, 128), ToFloat(remainder)) : ToFloat(remainder);
        var (sum, residual) = TwoSum(Unscaled(result), value * Unscaled(reciprocal));
        // An exact zero came out as this on the chip.
        if (0 == sum) sum = Math.ScaleB(1.0, -50);
        return Round(Math.ScaleB(sum, Math.Clamp(power, -400, 400)), residual);
    }
}
