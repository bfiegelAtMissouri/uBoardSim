// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Xtensa;

/// <summary>
/// The single precision floating point unit. Arithmetic follows IEEE 754 with the rounding mode in FCR bits 1 and 0 (0 to nearest
/// even, 1 toward zero, 2 toward +infinity, 3 toward -infinity), keeps subnormal numbers, and sets FSR's exception flags, which
/// stay set until the program clears them; FCR's enable bits are kept but do nothing. A NaN result is a NaN operand made quiet (the
/// addend of a multiply-add first, then ft, then fs), or the default NaN 0x7FC00000 when no operand is one. All as a Feather
/// ESP32-S3 TFT gave it (tools/measurements/s3_float).
/// </summary>
public sealed partial class XtensaCpu
{
    const uint DefaultNan = 0x7FC0_0000;

    static bool IsNan(uint bits) => 0x7F80_0000 == (bits & 0x7F80_0000) && 0 != (bits & 0x007F_FFFF);

    static float ToFloat(uint bits) => BitConverter.UInt32BitsToSingle(bits);

    static uint FromFloat(float value) => BitConverter.SingleToUInt32Bits(value);

    int RoundingMode => (int)(userRegisters[FCR] & 3);

    // FSR's exception flags.
    const uint Inexact = 1u << 7, Underflow = 1u << 8, Overflow = 1u << 9, DivideByZero = 1u << 10, Invalid = 1u << 11;

    const double SmallestNormal = 1.1754943508222875e-38;

    void Raise(uint flags) => userRegisters[FSR] |= flags;

    static bool IsSignaling(uint bits) => IsNan(bits) && 0 == (bits & 0x0040_0000);

    uint Round(double value, int residual = 0)
    {
        uint result = Round(value, residual, RoundingMode, out uint flags);
        if (0 != flags) Raise(flags);
        return result;
    }

    /// <summary>Rounds to single precision the exact value <paramref name="value"/> plus a remainder far smaller than one unit in
    /// the last place of a double, whose sign is <paramref name="residual"/>.</summary>
    static uint Round(double value, int residual, int mode, out uint flags)
    {
        float nearest = (float)value;
        flags = 0;
        if ((0 == residual && (double)nearest == value) || !double.IsFinite(value)) return FromFloat(nearest);
        flags = SmallestNormal > Math.Abs(value) ? Inexact | Underflow : Inexact;
        float result = nearest;
        if (0 != mode || 0 != residual)
        {
            float below = (double)nearest > value ? MathF.BitDecrement(nearest) : nearest;
            float above = (double)nearest < value ? MathF.BitIncrement(nearest) : nearest;
            if ((double)below == value && 0 > residual) below = MathF.BitDecrement(below);
            if ((double)above == value && 0 < residual) above = MathF.BitIncrement(above);
            switch (mode)
            {
                case 0:
                    if (below != above && ((double)below + above) / 2 == value && 0 != residual) result = 0 < residual ? above : below;
                    break;
                case 1:
                    result = 0 < value || (0 == value && 0 < residual) ? below : above;
                    break;
                case 2:
                    result = above;
                    break;
                default:
                    result = below;
                    break;
            }
        }
        if (float.IsInfinity(nearest) || float.IsInfinity(result)) flags |= Overflow;
        return FromFloat(result);
    }

    static int SignOf(double value) => 0 < value ? 1 : 0 > value ? -1 : 0;

    static uint Quiet(uint bits) => bits | 0x0040_0000;

    /// <summary>The first operand that is a NaN, made quiet; a signaling one among them is an invalid operation.</summary>
    uint NanOf(uint first, uint second)
    {
        if (IsSignaling(first) || IsSignaling(second)) Raise(Invalid);
        return Quiet(IsNan(first) ? first : second);
    }

    uint Add(uint a, uint b, uint sign)
    {
        if (IsNan(a) || IsNan(b)) return NanOf(b, a);
        b ^= sign;
        var (sum, residual) = TwoSum(ToFloat(a), ToFloat(b));
        return Sum(sum, residual, 0 == (a | b));
    }

    /// <summary>Rounds a sum of numbers, none a NaN: opposite infinities are an invalid operation, and an exact zero is negative
    /// only when both are, or when rounding toward -infinity and not both are +0.</summary>
    uint Sum(double sum, int residual, bool ofPositiveZeros)
    {
        if (double.IsNaN(sum))
        {
            Raise(Invalid);
            return DefaultNan;
        }
        return 0 == sum && 3 == RoundingMode && !ofPositiveZeros ? SignBit : Round(sum, residual);
    }

    uint Multiply(uint a, uint b)
    {
        if (IsNan(a) || IsNan(b)) return NanOf(b, a);
        // The product of two singles is exact in a double.
        double product = (double)ToFloat(a) * ToFloat(b);
        if (!double.IsNaN(product)) return Round(product);
        Raise(Invalid);
        return DefaultNan;
    }

    uint MultiplyAdd(uint addend, uint a, uint b, uint sign)
    {
        double product = (double)ToFloat(a) * ToFloat(b);
        if (IsNan(addend) || IsNan(a) || IsNan(b))
        {
            // Zero times infinity is invalid whatever the addend.
            if (double.IsNaN(product) && !IsNan(a) && !IsNan(b)) Raise(Invalid);
            if (IsSignaling(addend) || IsSignaling(a) || IsSignaling(b)) Raise(Invalid);
            return Quiet(IsNan(addend) ? addend : IsNan(b) ? b : a);
        }
        if (0 != sign) product = -product;
        var (sum, residual) = TwoSum(ToFloat(addend), product);
        return Sum(sum, residual, 0 == addend && 0 == product && !double.IsNegative(product));
    }

    /// <summary>MADDN.S: a multiply-add that rounds to nearest whatever FCR says, and sets no flags.</summary>
    uint MultiplyAddNearest(uint addend, uint a, uint b)
    {
        if (IsNan(addend) || IsNan(a) || IsNan(b)) return Quiet(IsNan(addend) ? addend : IsNan(b) ? b : a);
        var (sum, residual) = TwoSum(ToFloat(addend), (double)ToFloat(a) * ToFloat(b));
        return double.IsNaN(sum) ? DefaultNan : Round(sum, residual, 0, out _);
    }

    /// <summary>x + y as a double and the sign of the part of the exact sum that the double leaves out (Knuth's
    /// two-sum, exact for doubles).</summary>
    static (double Sum, int Residual) TwoSum(double x, double y)
    {
        double sum = x + y;
        if (double.IsInfinity(sum) || double.IsNaN(sum)) return (sum, 0);
        double yPart = sum - x;
        double error = (x - (sum - yPart)) + (y - yPart);
        return (sum, SignOf(error));
    }

    /// <summary>A number too large for the integer, or a NaN, is an invalid operation, as is one that rounds below 0 for an
    /// unsigned integer, which gets the signed integer's bits.</summary>
    uint ToInteger(uint bits, int scale, int rounding, bool unsigned)
    {
        if (IsNan(bits))
        {
            Raise(Invalid);
            return unsigned ? 0xFFFF_FFFF : 0x7FFF_FFFF;
        }
        double value = Math.ScaleB((double)ToFloat(bits), scale);
        double rounded = rounding switch
        {
            0 => Math.Round(value, MidpointRounding.ToEven),
            1 => Math.Truncate(value),
            2 => Math.Ceiling(value),
            _ => Math.Floor(value),
        };
        bool isUnsigned = unsigned && 0 <= rounded;
        if ((isUnsigned ? 4294967295.0 : 2147483647.0) < rounded)
        {
            Raise(Invalid);
            return isUnsigned ? 0xFFFF_FFFF : 0x7FFF_FFFF;
        }
        if (-2147483648.0 > rounded)
        {
            Raise(Invalid);
            return 0x8000_0000;
        }
        if (unsigned && !isUnsigned) Raise(Invalid);
        else if (rounded != value) Raise(Inexact);
        return isUnsigned ? (uint)rounded : (uint)(int)rounded;
    }

    /// <summary>Whether an operand is a NaN. A signaling one is an invalid operation, and with <paramref name="ordered"/> (OLT.S
    /// and OLE.S) a quiet one too.</summary>
    bool Unordered(uint a, uint b, bool ordered = false)
    {
        if (!IsNan(a) && !IsNan(b)) return false;
        if (ordered || IsSignaling(a) || IsSignaling(b)) Raise(Invalid);
        return true;
    }

    void ExecuteFloat(in XtensaInstruction i, uint pc)
    {
        uint next = pc + (uint)i.Length;
        uint[] f = floatRegisters;
        uint fs = f[i.S];
        uint ft = f[i.T];
        uint fr = f[i.R];
        switch (i.Op)
        {
            case XtensaOp.LSI: f[i.T] = Load32(Ar(i.S) + (uint)i.Imm); break;
            case XtensaOp.SSI: Store32(Ar(i.S) + (uint)i.Imm, ft); break;
            case XtensaOp.LSIP:
            {
                uint address = Ar(i.S);
                f[i.T] = Load32(address);
                SetAr(i.S, address + (uint)i.Imm);
                break;
            }
            case XtensaOp.SSIP:
            {
                uint address = Ar(i.S);
                Store32(address, ft);
                SetAr(i.S, address + (uint)i.Imm);
                break;
            }
            case XtensaOp.LSX: f[i.R] = Load32(Ar(i.S) + Ar(i.T)); break;
            case XtensaOp.SSX: Store32(Ar(i.S) + Ar(i.T), fr); break;
            case XtensaOp.LSXP:
            {
                uint address = Ar(i.S);
                f[i.R] = Load32(address);
                SetAr(i.S, address + Ar(i.T));
                break;
            }
            case XtensaOp.SSXP:
            {
                uint address = Ar(i.S);
                Store32(address, fr);
                SetAr(i.S, address + Ar(i.T));
                break;
            }
            case XtensaOp.ADD_S: f[i.R] = Add(fs, ft, 0); break;
            case XtensaOp.SUB_S: f[i.R] = Add(fs, ft, SignBit); break;
            case XtensaOp.MUL_S: f[i.R] = Multiply(fs, ft); break;
            case XtensaOp.MADD_S: f[i.R] = MultiplyAdd(fr, fs, ft, 0); break;
            case XtensaOp.MSUB_S: f[i.R] = MultiplyAdd(fr, fs, ft, SignBit); break;
            case XtensaOp.MADDN_S: f[i.R] = MultiplyAddNearest(fr, fs, ft); break;
            case XtensaOp.DIV0_S: f[i.R] = FirstReciprocal(fs); break;
            case XtensaOp.SQRT0_S: f[i.R] = FirstRoot(fs); break;
            case XtensaOp.RECIP0_S: f[i.R] = ApproximateReciprocal(fs); break;
            case XtensaOp.RSQRT0_S: f[i.R] = ApproximateRoot(fs); break;
            case XtensaOp.NEXP01_S: f[i.R] = ScaleToOne(fs); break;
            case XtensaOp.MKDADJ_S: f[i.R] = DivisionScale(fr, fs); break;
            case XtensaOp.MKSADJ_S: f[i.R] = RootScale(fs); break;
            case XtensaOp.ADDEXP_S: f[i.R] = AddExponent(fr, fs); break;
            case XtensaOp.ADDEXPM_S: f[i.R] = AddExponent(fr, fs << 9); break;
            case XtensaOp.DIVN_S: f[i.R] = FinishDivision(fr, fs, ft); break;
            case XtensaOp.ROUND_S: SetAr(i.R, ToInteger(fs, i.Imm, 0, false)); break;
            case XtensaOp.TRUNC_S: SetAr(i.R, ToInteger(fs, i.Imm, 1, false)); break;
            case XtensaOp.CEIL_S: SetAr(i.R, ToInteger(fs, i.Imm, 2, false)); break;
            case XtensaOp.FLOOR_S: SetAr(i.R, ToInteger(fs, i.Imm, 3, false)); break;
            case XtensaOp.UTRUNC_S: SetAr(i.R, ToInteger(fs, i.Imm, 1, true)); break;
            case XtensaOp.FLOAT_S: f[i.R] = Round(Math.ScaleB((double)(int)Ar(i.S), -i.Imm)); break;
            case XtensaOp.UFLOAT_S: f[i.R] = Round(Math.ScaleB((double)Ar(i.S), -i.Imm)); break;
            case XtensaOp.MOV_S: f[i.R] = fs; break;
            case XtensaOp.ABS_S: f[i.R] = fs & 0x7FFF_FFFF; break;
            case XtensaOp.NEG_S: f[i.R] = fs ^ 0x8000_0000; break;
            case XtensaOp.CONST_S:
                f[i.R] = i.Imm switch { 0 => 0u, 1 => 0x3F80_0000u, 2 => 0x4000_0000u, 3 => 0x3F00_0000u, _ => 0u };
                break;
            case XtensaOp.RFR: SetAr(i.R, fs); break;
            case XtensaOp.WFR: f[i.R] = Ar(i.S); break;
            case XtensaOp.UN_S: SetBit(i.R, Unordered(fs, ft)); break;
            case XtensaOp.OEQ_S: SetBit(i.R, !Unordered(fs, ft) && ToFloat(fs) == ToFloat(ft)); break;
            case XtensaOp.UEQ_S: SetBit(i.R, Unordered(fs, ft) || ToFloat(fs) == ToFloat(ft)); break;
            case XtensaOp.OLT_S: SetBit(i.R, !Unordered(fs, ft, true) && ToFloat(fs) < ToFloat(ft)); break;
            case XtensaOp.ULT_S: SetBit(i.R, Unordered(fs, ft) || ToFloat(fs) < ToFloat(ft)); break;
            case XtensaOp.OLE_S: SetBit(i.R, !Unordered(fs, ft, true) && ToFloat(fs) <= ToFloat(ft)); break;
            case XtensaOp.ULE_S: SetBit(i.R, Unordered(fs, ft) || ToFloat(fs) <= ToFloat(ft)); break;
            case XtensaOp.MOVEQZ_S: if (0 == Ar(i.T)) f[i.R] = fs; break;
            case XtensaOp.MOVNEZ_S: if (0 != Ar(i.T)) f[i.R] = fs; break;
            case XtensaOp.MOVLTZ_S: if (0 > (int)Ar(i.T)) f[i.R] = fs; break;
            case XtensaOp.MOVGEZ_S: if (0 <= (int)Ar(i.T)) f[i.R] = fs; break;
            case XtensaOp.MOVF_S: if (!Bit(i.T)) f[i.R] = fs; break;
            case XtensaOp.MOVT_S: if (Bit(i.T)) f[i.R] = fs; break;
            default:
                throw new InvalidOperationException("Not executed: " + i.Op);
        }
        if (next == loopEnd && 0 != specialRegisters[LCOUNT] && 0 == (specialRegisters[PS] & PsExcm))
        {
            --specialRegisters[LCOUNT];
            next = specialRegisters[LBEG];
        }
        Pc = next;
    }
}
