// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Xtensa;

/// <summary>
/// The single precision floating point unit. Arithmetic follows IEEE 754 with the rounding mode in FCR bits 1 and 0
/// (0 to nearest even, 1 toward zero, 2 toward +infinity, 3 toward -infinity). A NaN result is the first NaN operand,
/// made quiet, or the default NaN 0x7FC00000 when no operand is a NaN. FSR's exception flags are not set.
///
/// Division and square root are library sequences of DIV0.S, NEXP01.S, MADDN.S, MKDADJ.S, ADDEXP.S, ADDEXPM.S,
/// DIVN.S, and their square root counterparts, whose intermediate values are not documented. They are modeled at the
/// level of the sequence: MKDADJ.S fr, fs sets fr to fs / fr and MKSADJ.S fr, fs sets fr to the square root of fs, both
/// correctly rounded; ADDEXPM.S copies; RECIP0.S and RSQRT0.S give 1 / fs and 1 / sqrt(fs); DIV0.S, SQRT0.S, NEXP01.S,
/// ADDEXP.S, MADDN.S, and DIVN.S do nothing. The quotient or root that the libgcc sequences return is then the correctly
/// rounded result, but the other registers those sequences write do not hold the values the hardware leaves in them.
/// </summary>
public sealed partial class XtensaCpu
{
    const uint DefaultNan = 0x7FC0_0000;

    static bool IsNan(uint bits) => 0x7F80_0000 == (bits & 0x7F80_0000) && 0 != (bits & 0x007F_FFFF);

    static float ToFloat(uint bits) => BitConverter.UInt32BitsToSingle(bits);

    static uint FromFloat(float value) => BitConverter.SingleToUInt32Bits(value);

    int RoundingMode => (int)(userRegisters[FCR] & 3);

    /// <summary>Rounds to single precision in the current rounding mode the exact value <paramref name="value"/> plus a
    /// remainder far smaller than one unit in the last place of a double, whose sign is <paramref name="residual"/>.</summary>
    uint Round(double value, int residual = 0)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) return FromFloat((float)value);
        float nearest = (float)value;
        float below = (double)nearest > value ? MathF.BitDecrement(nearest) : nearest;
        float above = (double)nearest < value ? MathF.BitIncrement(nearest) : nearest;
        if ((double)below == value && 0 > residual) below = MathF.BitDecrement(below);
        if ((double)above == value && 0 < residual) above = MathF.BitIncrement(above);
        float result;
        switch (RoundingMode)
        {
            case 0:
                result = nearest;
                if (below != above && ((double)below + above) / 2 == value && 0 != residual)
                    result = 0 < residual ? above : below;
                break;
            case 1:
                result = 0 < value || (0 == value && 0 < residual) ? below : above;
                if (float.IsInfinity(result)) result = 0 < value ? float.MaxValue : float.MinValue;
                break;
            case 2:
                result = above;
                break;
            default:
                result = below;
                break;
        }
        return FromFloat(result);
    }

    static int SignOf(double value) => 0 < value ? 1 : 0 > value ? -1 : 0;

    static uint Quiet(uint bits) => bits | 0x0040_0000;

    uint Result(double value, uint a, uint b, int residual = 0)
    {
        if (IsNan(a)) return Quiet(a);
        if (IsNan(b)) return Quiet(b);
        if (double.IsNaN(value)) return DefaultNan;
        return Round(value, residual);
    }

    uint Result(double value, uint a, uint b, uint c, int residual)
    {
        if (IsNan(a)) return Quiet(a);
        return Result(value, b, c, residual);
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

    uint ToInteger(uint bits, int scale, int rounding, bool unsigned)
    {
        if (IsNan(bits)) return unsigned ? 0xFFFF_FFFF : 0x7FFF_FFFF;
        double value = Math.ScaleB((double)ToFloat(bits), scale);
        double rounded = rounding switch
        {
            0 => Math.Round(value, MidpointRounding.ToEven),
            1 => Math.Truncate(value),
            2 => Math.Ceiling(value),
            _ => Math.Floor(value),
        };
        if (unsigned && !(0 > ToFloat(bits)))
        {
            if (4294967295.0 < rounded) return 0xFFFF_FFFF;
            return (uint)rounded;
        }
        if (2147483647.0 < rounded) return 0x7FFF_FFFF;
        if (-2147483648.0 > rounded) return 0x8000_0000;
        return (uint)(int)rounded;
    }

    bool Unordered(uint a, uint b) => IsNan(a) || IsNan(b);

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
            case XtensaOp.SSI: bus.Write32(Ar(i.S) + (uint)i.Imm, ft); break;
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
                bus.Write32(address, ft);
                SetAr(i.S, address + (uint)i.Imm);
                break;
            }
            case XtensaOp.LSX: f[i.R] = Load32(Ar(i.S) + Ar(i.T)); break;
            case XtensaOp.SSX: bus.Write32(Ar(i.S) + Ar(i.T), fr); break;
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
                bus.Write32(address, fr);
                SetAr(i.S, address + Ar(i.T));
                break;
            }
            case XtensaOp.ADD_S:
            {
                var (sum, residual) = TwoSum(ToFloat(fs), ToFloat(ft));
                f[i.R] = Result(sum, fs, ft, residual);
                break;
            }
            case XtensaOp.SUB_S:
            {
                var (sum, residual) = TwoSum(ToFloat(fs), -(double)ToFloat(ft));
                f[i.R] = Result(sum, fs, ft, residual);
                break;
            }
            case XtensaOp.MUL_S: f[i.R] = Result((double)ToFloat(fs) * ToFloat(ft), fs, ft); break;
            case XtensaOp.MADD_S:
            case XtensaOp.MSUB_S:
            {
                // The product of two singles is exact in a double.
                double product = (double)ToFloat(fs) * ToFloat(ft);
                var (sum, residual) = TwoSum(ToFloat(fr), XtensaOp.MADD_S == i.Op ? product : -product);
                f[i.R] = Result(sum, fr, fs, ft, residual);
                break;
            }
            case XtensaOp.MADDN_S: case XtensaOp.DIVN_S: case XtensaOp.DIV0_S: case XtensaOp.SQRT0_S:
            case XtensaOp.NEXP01_S: case XtensaOp.ADDEXP_S:
                break;
            case XtensaOp.MKDADJ_S:
            {
                double dividend = ToFloat(fs);
                double divisor = ToFloat(fr);
                double quotient = dividend / divisor;
                int residual = double.IsFinite(quotient) && 0 != divisor
                    ? SignOf(Math.FusedMultiplyAdd(-quotient, divisor, dividend)) * SignOf(divisor) : 0;
                f[i.R] = Result(quotient, fs, fr, residual);
                break;
            }
            case XtensaOp.MKSADJ_S:
            {
                double value = ToFloat(fs);
                double root = Math.Sqrt(value);
                int residual = double.IsFinite(root) ? SignOf(Math.FusedMultiplyAdd(-root, root, value)) : 0;
                f[i.R] = Result(root, fs, fs, residual);
                break;
            }
            case XtensaOp.ADDEXPM_S: f[i.R] = fs; break;
            case XtensaOp.RECIP0_S: f[i.R] = Result(1.0 / ToFloat(fs), fs, fs); break;
            case XtensaOp.RSQRT0_S: f[i.R] = Result(1.0 / Math.Sqrt(ToFloat(fs)), fs, fs); break;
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
            case XtensaOp.OLT_S: SetBit(i.R, !Unordered(fs, ft) && ToFloat(fs) < ToFloat(ft)); break;
            case XtensaOp.ULT_S: SetBit(i.R, Unordered(fs, ft) || ToFloat(fs) < ToFloat(ft)); break;
            case XtensaOp.OLE_S: SetBit(i.R, !Unordered(fs, ft) && ToFloat(fs) <= ToFloat(ft)); break;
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
        if (next == specialRegisters[LEND] && 0 != specialRegisters[LCOUNT] && 0 == (specialRegisters[PS] & PsExcm))
        {
            --specialRegisters[LCOUNT];
            next = specialRegisters[LBEG];
        }
        Pc = next;
    }
}
