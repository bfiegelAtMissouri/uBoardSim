// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Armv8-M Architecture Reference Manual (DDI 0553), chapters C2.4 (floating-point encodings) and the
// FPCR/FPSCR pseudocode (FPProcessNaNs, FPToFixed, FPRoundInt).

namespace UBoardSim.Arm;

/// <summary>
/// The single-precision floating-point unit: S0 to S31 (D0 to D15 for moves, loads, and stores), FPSCR, the
/// arithmetic, fused multiply-add, square root, comparisons, conversions (integer, fixed point, and half precision),
/// and the Armv8 additions (VSEL, VMAXNM, VMINNM, VRINT, VCVTA/N/P/M). NaNs propagate as the architecture says
/// (the first signaling NaN made quiet, else the first quiet NaN; the default NaN with FPSCR.DN), and FPSCR.FZ
/// flushes subnormal inputs and results to zero. Arithmetic rounds by FPSCR.RMode; conversions and VRINT follow
/// the rounding they name or RMode. Results are computed in double precision with the remainder kept, so they are
/// rounded once, and the cumulative exception flags (invalid operation, division by zero, overflow, underflow,
/// inexact) are exact.
/// </summary>
public sealed partial class CortexM33
{
    const uint DefaultNaN = 0x7FC0_0000;
    const double SmallestNormal = 1.1754943508222875e-38;
    const uint FlagInvalid = 1, FlagDivideByZero = 2, FlagOverflow = 4, FlagUnderflow = 8, FlagInexact = 0x10,
        FlagInputDenormal = 0x80;

    bool FlushToZero => 0 != (fpscr & (1u << 24));

    bool DefaultNaNMode => 0 != (fpscr & (1u << 25));

    uint RoundingMode => (fpscr >> 22) & 3;

    /// <summary>Marks the floating-point context active (CONTROL.FPCA, and SFPA in the Secure state), so exceptions stack it. A
    /// new context starts with the state's FPDSCR.</summary>
    void UseFloatingPoint()
    {
        const uint automatic = 0x8000_0000;
        uint active = nonSecure ? FloatingPointActive : FloatingPointActive | SecureFloatingPointActive;
        if (0 == (fpccr & automatic) || active == (floatingPointControl & active)) return;
        floatingPointControl |= active;
        fpscr = fpdscr;
    }

    static bool IsNaN(uint bits) => 0x7F80_0000 == (bits & 0x7F80_0000) && 0 != (bits & 0x7F_FFFF);

    static bool IsSignalingNaN(uint bits) => IsNaN(bits) && 0 == (bits & 0x40_0000);

    uint Input(uint bits)
    {
        if (FlushToZero && 0 == (bits & 0x7F80_0000) && 0 != (bits & 0x7F_FFFF))
        {
            fpscr |= FlagInputDenormal;
            return bits & 0x8000_0000;
        }
        return bits;
    }

    /// <summary>FPProcessNaNs: the NaN result of an operation with a NaN operand, or null.</summary>
    uint? ProcessNaNs(params uint[] operands)
    {
        foreach (uint operand in operands)
            if (IsSignalingNaN(operand))
            {
                fpscr |= FlagInvalid;
                return DefaultNaNMode ? DefaultNaN : operand | 0x40_0000;
            }
        foreach (uint operand in operands)
            if (IsNaN(operand)) return DefaultNaNMode ? DefaultNaN : operand;
        return null;
    }

    /// <summary>Rounds a result to single precision by FPSCR.RMode, with the flags. The true result is
    /// <paramref name="value"/> plus a remainder smaller than its last bit, with the sign of
    /// <paramref name="remainderSign"/> (0 when <paramref name="value"/> is exact).</summary>
    uint Output(double value, bool invalidIfNaN = true, int remainderSign = 0)
    {
        if (double.IsNaN(value))
        {
            if (invalidIfNaN) fpscr |= FlagInvalid;
            return DefaultNaN;
        }
        // Rounding to odd: a remainder becomes a sticky last bit, so rounding the 53-bit value to 24 bits is the same
        // as rounding the true result.
        if (0 != remainderSign && 0 == (BitConverter.DoubleToUInt64Bits(value) & 1))
            value = 0 < remainderSign ? Math.BitIncrement(value) : Math.BitDecrement(value);
        // Tininess is judged before rounding, as Arm does.
        bool tiny = 0 != value && SmallestNormal > Math.Abs(value);
        if (tiny && FlushToZero)
        {
            fpscr |= FlagUnderflow;
            return double.IsNegative(value) ? 0x8000_0000 : 0;
        }
        float rounded = (float)value;
        uint mode = RoundingMode;
        bool towardZero = 3 == mode || (1 == mode) == double.IsNegative(value);
        if (0 != mode && rounded != value)
        {
            bool beyond = Math.Abs(rounded) > Math.Abs(value);
            if (towardZero && beyond) rounded = MathF.BitDecrement(Math.Abs(rounded)) * Math.Sign(value);
            else if (!towardZero && !beyond) rounded = MathF.BitIncrement(Math.Abs(rounded)) * Math.Sign(value);
        }
        if (!double.IsInfinity(value) && Overflows(mode, towardZero, float.IsInfinity(rounded), Math.Abs(value), float.MaxValue, Math.Pow(2, 128)))
            fpscr |= FlagOverflow | FlagInexact;
        else if (rounded != value)
        {
            fpscr |= FlagInexact;
            if (tiny) fpscr |= FlagUnderflow;
        }
        return BitConverter.SingleToUInt32Bits(rounded);
    }

    /// <summary>Whether a result of <paramref name="magnitude"/> overflows: its rounding with an unbounded exponent
    /// is above the largest finite value. Rounding to nearest overflows when the result is infinite; rounding toward
    /// zero only at 2^(emax + 1) (<paramref name="limit"/>); rounding away from zero above the largest finite value.
    /// </summary>
    static bool Overflows(uint mode, bool towardZero, bool infinite, double magnitude, double largest, double limit) =>
        0 == mode ? infinite : towardZero ? limit <= magnitude : largest < magnitude;

    static double Value(uint bits) => BitConverter.UInt32BitsToSingle(bits);

    uint Binary(uint a, uint b, Func<double, double, double> operation)
    {
        a = Input(a);
        b = Input(b);
        if (ProcessNaNs(a, b) is uint nan) return nan;
        return Output(operation(Value(a), Value(b)));
    }

    uint Add(uint a, uint b)
    {
        a = Input(a);
        b = Input(b);
        if (ProcessNaNs(a, b) is uint nan) return nan;
        return Sum(Value(a), Value(b));
    }

    uint Subtract(uint a, uint b)
    {
        a = Input(a);
        b = Input(b);
        if (ProcessNaNs(a, b) is uint nan) return nan;
        return Sum(Value(a), -Value(b));
    }

    /// <summary>Rounds x + y, both exact doubles, to single precision once. The double sum can itself be rounded, so
    /// the error (Knuth's TwoSum) goes into the sum's last bit as a sticky bit: rounding to odd at 53 bits and then to
    /// 24 bits gives the correctly rounded result.</summary>
    uint Sum(double x, double y)
    {
        double sum = x + y;
        if (double.IsInfinity(sum) || double.IsNaN(sum)) return Output(sum);
        // An exact zero sum is +0, except -0 when rounding toward minus infinity with a negative operand.
        if (0 == sum && 2 == RoundingMode && (double.IsNegative(x) || double.IsNegative(y))) return 0x8000_0000;
        double yPart = sum - x;
        double error = (x - (sum - yPart)) + (y - yPart);
        return Output(sum, true, Math.Sign(error));
    }

    uint Multiply(uint a, uint b) => Binary(a, b, (x, y) => x * y);

    uint Divide(uint a, uint b)
    {
        a = Input(a);
        b = Input(b);
        if (ProcessNaNs(a, b) is uint nan) return nan;
        double x = Value(a), y = Value(b);
        if (0 == y && !double.IsNaN(x) && 0 != x && !double.IsInfinity(x)) fpscr |= FlagDivideByZero;
        double quotient = x / y;
        if (double.IsNaN(quotient) || double.IsInfinity(quotient) || double.IsInfinity(y)) return Output(quotient);
        // x - quotient * y, exact, has the sign of the true quotient's difference from the rounded one (y > 0).
        return Output(quotient, true, Math.Sign(Math.FusedMultiplyAdd(-quotient, y, x)) * Math.Sign(y));
    }

    static uint Negate(uint bits) => bits ^ 0x8000_0000;

    /// <summary>A fused multiply-add: addend + a * b with one rounding.</summary>
    uint FusedMultiplyAdd(uint addend, uint a, uint b)
    {
        addend = Input(addend);
        a = Input(a);
        b = Input(b);
        if (ProcessNaNs(addend, a, b) is uint nan) return nan;
        double product = Value(a) * Value(b);
        if (double.IsNaN(product + Value(addend))) return Output(double.NaN);
        // The product of two singles is exact in double precision.
        return Sum(product, Value(addend));
    }

    uint SquareRoot(uint a)
    {
        a = Input(a);
        if (ProcessNaNs(a) is uint nan) return nan;
        double x = Value(a), root = Math.Sqrt(x);
        if (double.IsNaN(root) || double.IsInfinity(root) || 0 == root) return Output(root);
        return Output(root, true, Math.Sign(Math.FusedMultiplyAdd(-root, root, x)));
    }

    /// <summary>VCMP: the FPSCR flags N, Z, C, V for less, equal, greater, unordered.</summary>
    void Compare(uint a, uint b, bool signalAllNaNs)
    {
        a = Input(a);
        b = Input(b);
        uint flags;
        if (IsNaN(a) || IsNaN(b))
        {
            flags = 0x3;
            if (signalAllNaNs || IsSignalingNaN(a) || IsSignalingNaN(b)) fpscr |= FlagInvalid;
        }
        else
        {
            double x = Value(a), y = Value(b);
            flags = x == y ? 0x6u : x < y ? 0x8u : 0x2u;
        }
        fpscr = (fpscr & 0x0FFF_FFFF) | flags << 28;
    }

    /// <summary>Rounds to an integral value by <paramref name="mode"/> (0 nearest even, 1 toward +infinity, 2 toward
    /// -infinity, 3 toward zero, 4 nearest with ties away from zero).</summary>
    static double RoundIntegral(double value, uint mode) => mode switch
    {
        0 => Math.Round(value, MidpointRounding.ToEven),
        1 => Math.Ceiling(value),
        2 => Math.Floor(value),
        3 => Math.Truncate(value),
        _ => Math.Round(value, MidpointRounding.AwayFromZero),
    };

    uint RoundToIntegral(uint a, uint mode, bool signalInexact)
    {
        a = Input(a);
        if (ProcessNaNs(a) is uint nan) return nan;
        double x = Value(a);
        if (double.IsInfinity(x) || 0 == x) return a;
        double rounded = RoundIntegral(x, mode);
        if (signalInexact && rounded != x) fpscr |= FlagInexact;
        uint bits = BitConverter.SingleToUInt32Bits((float)rounded);
        // A result of zero keeps the operand's sign.
        return 0 == rounded ? a & 0x8000_0000 : bits;
    }

    /// <summary>FPToFixed: a conversion to a 32-bit integer with <paramref name="fractionBits"/> fraction bits,
    /// saturating.</summary>
    uint ToFixed(uint a, int fractionBits, bool unsigned, uint mode, int size = 32)
    {
        a = Input(a);
        if (IsNaN(a))
        {
            fpscr |= FlagInvalid;
            return 0;
        }
        double scaled = Value(a) * Math.Pow(2, fractionBits);
        double rounded = RoundIntegral(scaled, mode);
        double min = unsigned ? 0 : -Math.Pow(2, size - 1), max = unsigned ? Math.Pow(2, size) - 1 : Math.Pow(2, size - 1) - 1;
        if (rounded < min || rounded > max)
        {
            fpscr |= FlagInvalid;
            rounded = Math.Clamp(rounded, min, max);
        }
        else if (rounded != scaled) fpscr |= FlagInexact;
        return unsigned ? (uint)(ulong)rounded : (uint)(int)(long)rounded;
    }

    uint FromFixed(uint value, int fractionBits, bool unsigned, int size = 32)
    {
        double whole;
        if (16 == size) whole = unsigned ? value & 0xFFFF : (short)value;
        else whole = unsigned ? value : (int)value;
        return Output(whole / Math.Pow(2, fractionBits), false);
    }

    /// <summary>IEEE half precision to single (the alternative half-precision format, FPSCR.AHP, is not modeled).
    /// </summary>
    /// A half-precision input is never flushed: the core has no FPSCR.FZ16, and FZ covers single precision only.
    uint HalfToSingle(uint half)
    {
        half &= 0xFFFF;
        if (0x7C00 == (half & 0x7C00) && 0 != (half & 0x3FF))
        {
            if (0 == (half & 0x200)) fpscr |= FlagInvalid;
            return DefaultNaNMode ? DefaultNaN : (half & 0x8000) << 16 | 0x7FC0_0000 | (half & 0x3FF) << 13;
        }
        return BitConverter.SingleToUInt32Bits((float)BitConverter.UInt16BitsToHalf((ushort)half));
    }

    uint SingleToHalf(uint single)
    {
        single = Input(single);
        if (IsNaN(single))
        {
            if (IsSignalingNaN(single)) fpscr |= FlagInvalid;
            return DefaultNaNMode ? 0x7E00 : (single >> 16 & 0x8000) | 0x7E00 | (single >> 13 & 0x3FF);
        }
        double exact = Value(single);
        Half half = (Half)exact;
        uint mode = RoundingMode;
        bool towardZero = 3 == mode || (1 == mode) == double.IsNegative(exact);
        if (0 != mode && (double)half != exact)
        {
            Half magnitude = Half.Abs(half);
            bool beyond = (double)magnitude > Math.Abs(exact);
            if (towardZero && beyond) magnitude = Half.BitDecrement(magnitude);
            else if (!towardZero && !beyond) magnitude = Half.BitIncrement(magnitude);
            half = double.IsNegative(exact) ? -magnitude : magnitude;
        }
        if (!double.IsInfinity(exact) && Overflows(mode, towardZero, Half.IsInfinity(half), Math.Abs(exact), (double)Half.MaxValue, 65536))
            fpscr |= FlagOverflow | FlagInexact;
        else if ((double)half != exact)
        {
            fpscr |= FlagInexact;
            // Tininess before rounding: below the smallest normal half, 2^-14.
            if (0.00006103515625 > Math.Abs(exact)) fpscr |= FlagUnderflow;
        }
        return BitConverter.HalfToUInt16Bits(half);
    }

    /// <summary>VMAXNM and VMINNM: a quiet NaN operand loses to a number.</summary>
    uint MaxMinNumber(uint a, uint b, bool maximum)
    {
        a = Input(a);
        b = Input(b);
        if (IsNaN(a) && !IsSignalingNaN(a) && !IsNaN(b)) return b;
        if (IsNaN(b) && !IsSignalingNaN(b) && !IsNaN(a)) return a;
        if (ProcessNaNs(a, b) is uint nan) return nan;
        double x = Value(a), y = Value(b);
        if (x == y && 0 == x)
        {
            // +0 is greater than -0.
            bool aNegative = 0 != (a & 0x8000_0000);
            return maximum ? (aNegative ? b : a) : (aNegative ? a : b);
        }
        return maximum ? (x > y ? a : b) : (x < y ? a : b);
    }

    int FloatingPoint(uint address, ushort first, ushort second)
    {
        UseFloatingPoint();
        bool doublePrecision = 0 != (second & 0x100);
        int d = (second >> 12) & 15, nReg = first & 15, m = second & 15;
        int singleD = d << 1 | ((first >> 6) & 1), singleN = nReg << 1 | ((second >> 7) & 1), singleM = m << 1 | ((second >> 5) & 1);
        int doubleD = ((first >> 6) & 1) << 4 | d, doubleM = ((second >> 5) & 1) << 4 | m;
        if (0xEC00 == (first & 0xFE00))
        {
            if (0xEC40 == (first & 0xFFE0))
            {
                // VMOV between two core registers and two singles or one double.
                int rt = (second >> 12) & 15, rt2 = first & 15;
                int index = doublePrecision ? 2 * doubleM : singleM;
                if (0 != (first & 0x10))
                {
                    r[rt] = s[index];
                    r[rt2] = s[index + 1];
                }
                else
                {
                    s[index] = r[rt];
                    s[index + 1] = r[rt2];
                }
                return 0 != (first & 0x10) ? 2 : 1;
            }
            return LoadStoreExtension(address, first, second, doublePrecision ? 2 * doubleD : singleD, doublePrecision);
        }
        if (0xED00 == (first & 0xFF00)) return LoadStoreExtension(address, first, second, doublePrecision ? 2 * doubleD : singleD, doublePrecision);
        if (0xEE00 != (first & 0xFF00)) return Undefined(address, first);
        if (0 != (second & 0x10)) return FloatingPointTransfer(address, first, second);
        if (doublePrecision) return Undefined(address, first);
        uint opc1 = (uint)((first >> 4) & 3) | (uint)((first >> 7) & 1) << 2;
        uint opc2 = (uint)first & 15, opc3 = (uint)(second >> 6) & 3;
        bool op = 0 != (opc3 & 1);
        uint sd = s[singleD], sn = s[singleN], sm = s[singleM];
        singleResult = singleD;
        singleResultLatency = 0 == opc1 || 1 == opc1 || 5 == opc1 || 6 == opc1 ? MultiplyAddLatency : 1;
        switch (opc1)
        {
            case 0:
            {
                uint product = Multiply(sn, sm);
                s[singleD] = Add(sd, op ? Negate(product) : product);
                return 1;
            }
            case 1:
            {
                uint product = Multiply(sn, sm);
                s[singleD] = Add(Negate(sd), op ? Negate(product) : product);
                return 1;
            }
            case 2:
            {
                uint product = Multiply(sn, sm);
                s[singleD] = op ? Negate(product) : product;
                return 1;
            }
            case 3:
                s[singleD] = op ? Subtract(sn, sm) : Add(sn, sm);
                return 1;
            case 4:
                if (op) return Undefined(address, first);
                s[singleD] = Divide(sn, sm);
                floatingDivideDestination = singleD;
                return 1;
            case 5:
                s[singleD] = FusedMultiplyAdd(Negate(sd), op ? Negate(sn) : sn, sm);
                return 1;
            case 6:
                s[singleD] = FusedMultiplyAdd(sd, op ? Negate(sn) : sn, sm);
                return 1;
            default:
                return FloatingPointOther(address, first, second, singleD, singleM, opc2, opc3);
        }
    }

    int FloatingPointOther(uint address, ushort first, ushort second, int singleD, int singleM, uint opc2, uint opc3)
    {
        uint sm = s[singleM];
        if (0 == (opc3 & 1))
        {
            // VMOV (immediate): VFPExpandImm.
            uint imm8 = (uint)(first & 15) << 4 | (uint)(second & 15);
            uint b6 = (imm8 >> 6) & 1;
            s[singleD] = (imm8 >> 7) << 31 | (b6 ^ 1) << 30 | (0 != b6 ? 0x1Fu : 0) << 25 | ((imm8 >> 4) & 3) << 23 | (imm8 & 15) << 19;
            return 1;
        }
        bool opBit = 0 != (opc3 & 2);
        switch (opc2)
        {
            case 0:
                s[singleD] = opBit ? sm & 0x7FFF_FFFF : sm;
                return 1;
            case 1:
                if (opBit)
                {
                    s[singleD] = SquareRoot(sm);
                    floatingDivideDestination = singleD;
                    return 1;
                }
                s[singleD] = Negate(sm);
                return 1;
            case 2:
                // VCVTB, VCVTT: half (bottom or top of Sm) to single.
                s[singleD] = HalfToSingle(opBit ? sm >> 16 : sm & 0xFFFF);
                return 1;
            case 3:
            {
                uint half = SingleToHalf(sm);
                s[singleD] = opBit ? (s[singleD] & 0xFFFF) | half << 16 : (s[singleD] & 0xFFFF_0000) | half;
                return 1;
            }
            case 4:
                comparesSingles = true;
                Compare(s[singleD], sm, opBit);
                return 1;
            case 5:
                comparesSingles = true;
                Compare(s[singleD], 0, opBit);
                return 1;
            case 6:
                s[singleD] = RoundToIntegral(sm, opBit ? 3 : RoundingMode, false);
                return 1;
            case 7:
                if (opBit) return Undefined(address, first);
                s[singleD] = RoundToIntegral(sm, RoundingMode, true);
                return 1;
            case 8:
                s[singleD] = FromFixed(sm, 0, !opBit);
                return 1;
            case 10: case 11: case 14: case 15:
            {
                // VCVT between floating point and fixed point: U is opc2 bit 0, sx (32 bits) is opc3 bit 1.
                bool unsigned = 0 != (opc2 & 1);
                int size = opBit ? 32 : 16;
                uint imm5 = (uint)(second & 15) << 1 | (uint)((second >> 5) & 1);
                int fractionBits = size - (int)imm5;
                if (0 > fractionBits) return Undefined(address, first);
                if (opc2 < 12) s[singleD] = FromFixed(s[singleD], fractionBits, unsigned, size);
                else
                {
                    uint fixedValue = ToFixed(s[singleD], fractionBits, unsigned, 3, size);
                    s[singleD] = 16 == size ? (unsigned ? fixedValue & 0xFFFF : (uint)(short)fixedValue) : fixedValue;
                }
                return 1;
            }
            case 12: case 13:
                // VCVT (round toward zero, opc3 bit 1) and VCVTR (RMode) to an unsigned (12) or signed (13) integer.
                s[singleD] = ToFixed(sm, 0, 12 == opc2, opBit ? 3 : RoundingMode);
                return 1;
            default:
                return Undefined(address, first);
        }
    }

    int FloatingPointTransfer(uint address, ushort first, ushort second)
    {
        int rt = (second >> 12) & 15;
        bool load = 0 != (first & 0x10);
        int coprocessor = (second >> 8) & 15;
        if (10 == coprocessor && 0xEE00 == (first & 0xFFE0))
        {
            // VMOV between a core register and a single.
            int index = (first & 15) << 1 | ((second >> 7) & 1);
            if (load) r[rt] = s[index];
            else s[index] = r[rt];
            return 1;
        }
        if (10 == coprocessor && 0xEEE1 == (first & 0xFFEF) && 0x0A10 == (second & 0x0FFF))
        {
            if (load)
            {
                if (15 == rt) SetApsr((fpscr & 0xF000_0000) | (Apsr & 0x0FFF_FFFF), false);
                else r[rt] = fpscr;
            }
            else fpscr = r[rt] & 0xF7C0_009F;
            return 1;
        }
        if (11 == coprocessor && 0xEE00 == (first & 0xFF90) && 0 == (second & 0x6F))
        {
            // VMOV between a core register and half of a double (a 32-bit scalar).
            int doubleIndex = ((second >> 7) & 1) << 4 | (first & 15);
            int index = 2 * doubleIndex + ((first >> 5) & 1);
            if (load) r[rt] = s[index];
            else s[index] = r[rt];
            return 1;
        }
        // VMRS of MVFR0, MVFR1, and MVFR2.
        if (10 == coprocessor && 0xEEF5 <= first && 0xEEF7 >= first && 0x0A10 == (second & 0x0FFF) && 15 != rt)
        {
            r[rt] = (first & 15) switch { 7 => 0x1011_0021, 6 => 0x1100_0011, 5 => 0x0000_0040, _ => 0 };
            return 1;
        }
        return Undefined(address, first);
    }

    int LoadStoreExtension(uint address, ushort first, ushort second, int firstRegister, bool doubles)
    {
        bool index = 0 != (first & 0x100), add = 0 != (first & 0x80), writeBack = 0 != (first & 0x20);
        bool load = 0 != (first & 0x10);
        int rn = first & 15;
        uint imm = (uint)(second & 0xFF) * 4;
        if (index && !writeBack)
        {
            // VLDR, VSTR.
            uint basis = 15 == rn ? (address + 4) & ~3u : r[rn];
            uint target = add ? basis + imm : basis - imm;
            int words = doubles ? 2 : 1;
            for (int i = 0; words > i; ++i)
            {
                if (load) s[firstRegister + i] = LoadAligned32(target + 4 * (uint)i);
                else StoreAligned32(target + 4 * (uint)i, s[firstRegister + i]);
            }
            return words;
        }
        if (index == add) return Undefined(address, first);
        // VLDM, VSTM, VPUSH, VPOP: imm8 words.
        int count = second & 0xFF;
        if (0 == count || 32 < firstRegister + count) return Undefined(address, first);
        uint start = add ? r[rn] : r[rn] - imm;
        for (int i = 0; count > i; ++i)
        {
            uint target = start + 4 * (uint)i;
            if (load) s[firstRegister + i] = LoadAligned32(target);
            else StoreAligned32(target, s[firstRegister + i]);
        }
        if (writeBack) r[rn] = add ? r[rn] + imm : r[rn] - imm;
        return count;
    }

    /// <summary>The Armv8 floating-point instructions with the unconditional encodings (hw1 0xFE00 to 0xFEFF).</summary>
    int FloatingPointV8(uint address, ushort first, ushort second)
    {
        UseFloatingPoint();
        if (0xFE00 != (first & 0xFF00) || 0 != (second & 0x100) || 0 != (second & 0x10)) return Undefined(address, first);
        int singleD = ((second >> 12) & 15) << 1 | ((first >> 6) & 1);
        int singleN = (first & 15) << 1 | ((second >> 7) & 1);
        int singleM = (second & 15) << 1 | ((second >> 5) & 1);
        if (0 == (first & 0x80))
        {
            // VSEL: EQ, VS, GE, GT.
            if (0 != (second & 0x40)) return Undefined(address, first);
            bool condition = ((first >> 4) & 3) switch { 0 => z, 1 => v, 2 => n == v, _ => !z && n == v };
            s[singleD] = condition ? s[singleN] : s[singleM];
            return 1;
        }
        if (0xFE80 == (first & 0xFFB0))
        {
            s[singleD] = MaxMinNumber(s[singleN], s[singleM], 0 == (second & 0x40));
            return 1;
        }
        if (0xFEB8 == (first & 0xFFBC) && 0x40 == (second & 0xC0))
        {
            // VRINTA, VRINTN, VRINTP, VRINTM.
            uint mode = (first & 3) switch { 0 => 4u, 1 => 0u, 2 => 1u, _ => 2u };
            s[singleD] = RoundToIntegral(s[singleM], mode, false);
            return 1;
        }
        if (0xFEBC == (first & 0xFFBC) && 0x40 == (second & 0x40))
        {
            // VCVTA, VCVTN, VCVTP, VCVTM to a signed (op, bit 7) or unsigned integer.
            uint mode = (first & 3) switch { 0 => 4u, 1 => 0u, 2 => 1u, _ => 2u };
            s[singleD] = ToFixed(s[singleM], 0, 0 == (second & 0x80), mode);
            return 1;
        }
        return Undefined(address, first);
    }
}
