// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, section 3.6.2 (double-precision coprocessor); pico-sdk
// src/rp2_common/hardware_dcp/include/hardware/dcp_instr.inc.S (the instruction encodings) and dcp_canned.inc.S (the
// canned sequences), and pico_double/double_aeabi_dcp.S and double_fma_dcp.S (how the SDK uses them).

using System.Numerics;
using UBoardSim.Arm;

namespace UBoardSim.Rp2350;

/// <summary>
/// The double-precision coprocessor (DCP; coprocessor 4 for secure code, 5 for non-secure, each its own instance).
/// It holds two operands, X and Y, each a sign, a class (normal, zero, infinity, or NaN), an exponent, and a 64-bit
/// mantissa with the leading 1 at bit 62 (Q62), as the canned sequences in pico-sdk read them (RXMS and RYMS with a
/// shift s return the mantissa as Q(62-s)). Operands written as doubles (WXUP, WYUP, WXDC), singles (WXYU, WXFC), or
/// integers (WXIC, WXUC) have subnormal inputs flushed to zero.
/// <para>
/// The results are what the canned sequences compute, correctly rounded to nearest even with subnormal results
/// flushed to zero and NaN results the default NaN: RDDA and RDDS give X + Y and X - Y; RDDM gives X * Y, or, after
/// software wrote a 128-bit product with WXMS and WXMO (as dmul, fxprod, and pico-sdk's fma do), that Q124 product
/// times 2^(Xe + Ye), with the low 64 bits as a sticky bit; RDDD gives X / Y and RDDQ the square root of X; RDDG gives
/// X as a double; the RDF reads give the same in single precision; RDIC and RDUC give X as a saturated signed or
/// unsigned 32-bit integer, truncated after NTDC or rounded to nearest after NRDC; RCMP gives the comparison of X and
/// Y in the flags (Z and C for equal, C for greater, neither for less, V alone for unordered); RXVD gives X's class.
/// The datasheet does not give these registers' bit layouts, so they are this model's own: in RCMP and PCMP bit 31
/// is the engaged flag; in RXVD and in each word of REFD, bit 31 is the sign and bits 30, 29, and 28 mean zero,
/// infinity, and NaN, which is how pico-sdk tests them.
/// </para>
/// <para>
/// The reciprocal and square-root approximations that division and square root read (RYMR, RXMQ) are estimates the
/// software refines; the model ignores the refined quotient and root it writes back (WXDD, WXDQ, WXFD, WXFQ, WXFM)
/// and gives the correctly rounded result, so it can differ in the last bit from the hardware's fast variants
/// (ddiv_fast, sqrt_fast). The engaged flag is set by every write and operation and cleared by the reads that end a
/// sequence (an R read, not a P peek); WEFD and REFD carry the rest of the state through a save and restore.
/// </para>
/// </summary>
public sealed class DoubleCoprocessor : IArmCoprocessor
{
    const int Normal = 0, Zero = 1, Infinity = 2, NaN = 3;
    const ulong DefaultNaN = 0x7FF8_0000_0000_0000;
    const uint DefaultNaNSingle = 0x7FC0_0000;
    const uint Version = 1;

    struct Operand
    {
        public bool Sign;
        public int Class;
        public int Exponent;
        public ulong Mantissa;

        public readonly double Value => Class switch
        {
            Zero => Sign ? -0.0 : 0.0,
            Infinity => Sign ? double.NegativeInfinity : double.PositiveInfinity,
            NaN => double.NaN,
            _ => (Sign ? -1.0 : 1.0) * Math.ScaleB(Mantissa, Exponent - 62),
        };

        public readonly uint ClassBits => (Sign ? 1u << 31 : 0) | Class switch
        {
            Zero => 1u << 30,
            Infinity => 1u << 29,
            NaN => 1u << 28,
            _ => 0u,
        };
    }

    Operand x, y;
    /// <summary>X's mantissa as written with the operand, before a product written with WXMO replaced it.</summary>
    ulong operandMantissa;
    ulong sticky;
    bool productWritten, roundToNearest;

    /// <summary>A canned sequence has started and not yet read its result.</summary>
    public bool Engaged { get; private set; }

    static Operand FromDouble(ulong bits)
    {
        var operand = new Operand { Sign = 0 != (bits >> 63) };
        int biased = (int)((bits >> 52) & 0x7FF);
        ulong fraction = bits & 0xF_FFFF_FFFF_FFFF;
        if (0 == biased) operand.Class = Zero;
        else if (0x7FF == biased) operand.Class = 0 == fraction ? Infinity : NaN;
        else
        {
            operand.Exponent = biased - 1023;
            operand.Mantissa = (fraction | 1UL << 52) << 10;
        }
        return operand;
    }

    static Operand FromSingle(uint bits)
    {
        var operand = new Operand { Sign = 0 != (bits >> 31) };
        int biased = (int)((bits >> 23) & 0xFF);
        uint fraction = bits & 0x7F_FFFF;
        if (0 == biased) operand.Class = Zero;
        else if (0xFF == biased) operand.Class = 0 == fraction ? Infinity : NaN;
        else
        {
            operand.Exponent = biased - 127;
            operand.Mantissa = (ulong)(fraction | 1u << 23) << 39;
        }
        return operand;
    }

    static Operand FromInteger(long value)
    {
        var operand = new Operand { Sign = 0 > value };
        ulong magnitude = (ulong)Math.Abs(value);
        if (0 == magnitude)
        {
            operand.Class = Zero;
            return operand;
        }
        int top = 63 - BitOperations.LeadingZeroCount(magnitude);
        operand.Exponent = top;
        operand.Mantissa = magnitude << (62 - top);
        return operand;
    }

    static ulong DoubleBits(double value)
    {
        if (double.IsNaN(value)) return DefaultNaN;
        ulong bits = BitConverter.DoubleToUInt64Bits(value);
        // Subnormal results are flushed to zero.
        if (0 == (bits & 0x7FF0_0000_0000_0000)) bits &= 1UL << 63;
        return bits;
    }

    static uint SingleBits(float value)
    {
        if (float.IsNaN(value)) return DefaultNaNSingle;
        uint bits = BitConverter.SingleToUInt32Bits(value);
        if (0 == (bits & 0x7F80_0000)) bits &= 1u << 31;
        return bits;
    }

    static (uint Low, uint High) Split(ulong value) => ((uint)value, (uint)(value >> 32));

    /// <summary>The Q124 product software wrote (X's mantissa above the sticky bits), times 2^(Xe + Ye), rounded.
    /// </summary>
    ulong RoundWrittenProduct()
    {
        bool sign = x.Sign ^ y.Sign;
        ulong signBit = sign ? 1UL << 63 : 0;
        UInt128 mantissa = (UInt128)x.Mantissa << 64 | sticky;
        if (UInt128.Zero == mantissa) return signBit;
        int top = 127 - (int)UInt128.LeadingZeroCount(mantissa);
        int exponent = x.Exponent + y.Exponent - 124 + top;
        if (-1022 > exponent) return signBit;
        int shift = top - 52;
        ulong significand;
        if (0 < shift)
        {
            UInt128 kept = mantissa >> shift, remainder = mantissa - (kept << shift), half = UInt128.One << (shift - 1);
            significand = (ulong)kept;
            if (remainder > half || (remainder == half && 0 != (significand & 1))) ++significand;
            if (0 != (significand >> 53))
            {
                significand >>= 1;
                ++exponent;
            }
        }
        else significand = (ulong)(mantissa << -shift);
        if (1023 < exponent) return signBit | 0x7FF0_0000_0000_0000;
        return signBit | (ulong)(exponent + 1023) << 52 | (significand & 0xF_FFFF_FFFF_FFFF);
    }

    ulong Product()
    {
        if (!productWritten) return DoubleBits(x.Value * y.Value);
        if (Normal == x.Class && Normal == y.Class) return RoundWrittenProduct();
        // A zero, infinity, or NaN operand: the product of the operands as written.
        var original = x;
        original.Mantissa = operandMantissa;
        return DoubleBits(original.Value * y.Value);
    }

    /// <summary>The comparison of X and Y as flags in bits 30 to 28 (Z, C, V), with the engaged flag in bit 31.
    /// </summary>
    uint Compare()
    {
        double a = x.Value, b = y.Value;
        uint flags = double.IsNaN(a) || double.IsNaN(b) ? 1u << 28 : a == b ? 3u << 29 : a > b ? 1u << 29 : 0u;
        return (Engaged ? 1u << 31 : 0) | flags;
    }

    uint Integer(bool signed)
    {
        double value = x.Value;
        if (double.IsNaN(value)) return 0;
        value = roundToNearest ? Math.Round(value, MidpointRounding.ToEven) : Math.Truncate(value);
        if (signed) return (uint)(int)Math.Clamp(value, int.MinValue, int.MaxValue);
        return (uint)Math.Clamp(value, 0, uint.MaxValue);
    }

    /// <summary>REFD: X's and Y's sign, class, and exponent, with the rest of the state (the written product and its
    /// sticky bit, the integer rounding) in bits 27 to 25 of the first word.</summary>
    (uint Low, uint High) Status() =>
    (
        x.ClassBits | (productWritten ? 1u << 27 : 0) | (0 != sticky ? 1u << 26 : 0) | (roundToNearest ? 1u << 25 : 0)
            | ((uint)x.Exponent & 0x3FFF),
        y.ClassBits | ((uint)y.Exponent & 0x3FFF)
    );

    static Operand Restore(uint word, ulong mantissa)
    {
        var operand = new Operand
        {
            Sign = 0 != (word >> 31),
            Exponent = (int)(word << 18) >> 18,
            Mantissa = mantissa,
        };
        operand.Class = 0 != (word & (1u << 30)) ? Zero : 0 != (word & (1u << 29)) ? Infinity
            : 0 != (word & (1u << 28)) ? NaN : Normal;
        return operand;
    }

    public void Write(int opc1, int crn, int crm, int opc2, uint value) =>
        throw new ArmCoprocessorException($"DCP MCR opc1 {opc1}");

    public void Write64(int opc1, int crm, uint low, uint high)
    {
        Engaged = true;
        ulong both = (ulong)high << 32 | low;
        switch (opc1, crm)
        {
            case (0, 0): x.Mantissa = both; break;                                  // WXMD
            case (0, 1): y.Mantissa = both; break;                                  // WYMD
            case (0, 2):                                                            // WEFD
                x = Restore(low, x.Mantissa);
                y = Restore(high, y.Mantissa);
                productWritten = 0 != (low & (1u << 27));
                sticky = 0 != (low & (1u << 26)) ? 1u : 0;
                roundToNearest = 0 != (low & (1u << 25));
                break;
            case (1, 0):                                                            // WXUP
                x = FromDouble(both);
                sticky = 0;
                productWritten = false;
                break;
            case (1, 1): y = FromDouble(both); break;                               // WYUP
            case (1, 2):                                                            // WXYU
                x = FromSingle(low);
                y = FromSingle(high);
                sticky = 0;
                productWritten = false;
                break;
            case (2, _): sticky = both; break;                                      // WXMS
            case (3, _):                                                            // WXMO
                if (!productWritten) operandMantissa = x.Mantissa;
                x.Mantissa = both;
                productWritten = true;
                break;
            case (6, _):                                                            // WXUC
                x = FromInteger(low);
                y = FromInteger(0);
                productWritten = false;
                break;
            case (7, _):                                                            // WXIC
                x = FromInteger((int)low);
                y = FromInteger(0);
                productWritten = false;
                break;
            case (8, _):                                                            // WXDC
                x = FromDouble(both);
                y = FromInteger(0);
                productWritten = false;
                break;
            case (9, _):                                                            // WXFC
                x = FromSingle(low);
                y = FromInteger(0);
                productWritten = false;
                break;
            // WXDD, WXDQ, WXFM, WXFD, WXFQ: the refined quotient, root, or product, which the model does not use.
            case (4, _) or (5, _) or (10, _) or (11, _) or (12, _): break;
            default: throw new ArmCoprocessorException($"DCP MCRR opc1 {opc1} c{crm}");
        }
    }

    public void Operate(int opc1, int crd, int crn, int crm, int opc2)
    {
        Engaged = true;
        // NTDC truncates and NRDC rounds the integer conversions; the other operations (INIT, ADD0, ADD1, SUB1, SQR0,
        // NORM, NRDF, NRDD) prepare what the result reads compute.
        if (8 == opc1 && 0 == crm && 2 == opc2) roundToNearest = false;
        else if (8 == opc1 && 0 == crm && 3 == opc2) roundToNearest = true;
        else if (8 < opc1 || 2 < crm) throw new ArmCoprocessorException($"DCP CDP opc1 {opc1}");
    }

    public uint Read(int opc1, int crn, int crm, int opc2, bool alternate)
    {
        if (0 != opc1) throw new ArmCoprocessorException($"DCP MRC opc1 {opc1}");
        float a = (float)x.Value, b = (float)y.Value;
        uint result = (crm, opc2) switch
        {
            (0, 0) => x.ClassBits | Version,                                        // RXVD
            (0, 1) => Compare(),                                                    // RCMP
            (2, 0) => SingleBits(a + b),                                            // RDFA
            (2, 1) => SingleBits(a - b),                                            // RDFS
            (2, 2) => SingleBits(a * b),                                            // RDFM
            (2, 3) => SingleBits(a / b),                                            // RDFD
            (2, 4) => SingleBits(MathF.Sqrt(a)),                                    // RDFQ
            (2, 5) => SingleBits((float)x.Value),                                   // RDFG
            (3, 0) => Integer(true),                                                // RDIC
            (3, 1) => Integer(false),                                               // RDUC
            _ => throw new ArmCoprocessorException($"DCP MRC c{crm} #{opc2}"),
        };
        if (!alternate) Engaged = false;
        return result;
    }

    public (uint Low, uint High) Read64(int opc1, int crm, bool alternate)
    {
        bool ends = true;
        (uint Low, uint High) result;
        switch (crm)
        {
            case 0:
                result = Split(opc1 switch
                {
                    1 => DoubleBits(x.Value + y.Value),                             // RDDA
                    3 => DoubleBits(x.Value - y.Value),                             // RDDS
                    5 => Product(),                                                 // RDDM
                    7 => DoubleBits(x.Value / y.Value),                             // RDDD
                    9 => DoubleBits(Math.Sqrt(x.Value)),                            // RDDQ
                    11 => DoubleBits(x.Value),                                      // RDDG
                    _ => throw new ArmCoprocessorException($"DCP MRRC opc1 {opc1} c0"),
                });
                break;
            case 1:
                ends = false;
                uint xHigh = (uint)(x.Mantissa >> 32), yHigh = (uint)(y.Mantissa >> 32);
                result = opc1 switch
                {
                    1 => (yHigh, xHigh),                                            // RXYH
                    2 => (Reciprocal(yHigh), yHigh),                                // RYMR
                    4 => (ReciprocalRoot(xHigh), xHigh),                            // RXMQ
                    _ => throw new ArmCoprocessorException($"DCP MRRC opc1 {opc1} c1"),
                };
                break;
            case 4:
                ends = false;
                result = Split(x.Mantissa >> opc1);                                 // RXMS
                break;
            case 5:
                ends = false;
                result = Split(y.Mantissa >> opc1);                                 // RYMS
                break;
            case 8:
                ends = false;
                result = Split(x.Mantissa);                                         // RXMD
                break;
            case 9: result = Split(y.Mantissa); break;                              // RYMD
            case 10: result = Status(); break;                                      // REFD
            default: throw new ArmCoprocessorException($"DCP MRRC opc1 {opc1} c{crm}");
        }
        if (ends && !alternate) Engaged = false;
        return result;
    }

    /// <summary>An estimate of 1/m as Q32 for a mantissa m in [1, 2) given as Q30.</summary>
    static uint Reciprocal(uint mantissa) =>
        0 == mantissa ? uint.MaxValue : (uint)Math.Min(uint.MaxValue, (1UL << 62) / mantissa);

    /// <summary>An estimate of 1/sqrt(m) as Q31 for a mantissa m in [1, 2) given as Q30.</summary>
    static uint ReciprocalRoot(uint mantissa) =>
        0 == mantissa ? uint.MaxValue : (uint)Math.Min(uint.MaxValue, Math.Pow(2, 31) / Math.Sqrt(mantissa / Math.Pow(2, 30)));
}
