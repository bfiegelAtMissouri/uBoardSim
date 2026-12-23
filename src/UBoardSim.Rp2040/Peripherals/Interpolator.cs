// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, sections 2.3.1.6 to 2.3.1.9 (interpolators); RP2350 Datasheet, section 3.1.10 and
// erratum RP2350-E1.

using System.Numerics;

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>
/// One of SIO's interpolators: two lanes that shift, mask, and sign-extend an accumulator, whose results add to three
/// base registers. Lane n takes its accumulator, or the other lane's with CROSS_INPUT, and gives PEEKn (its value plus
/// BASEn, the value before the shift and mask with ADD_RAW); PEEK2 is BASE2 plus both lanes' masked values. A read of a
/// POP register also writes each lane's result back to its accumulator (the other lane's with CROSS_RESULT).
/// INTERP0's lane 0 has the blend mode, in which PEEK1 interpolates between BASE0 and BASE1 by lane 1's low byte, and
/// INTERP1's the clamp mode, in which PEEK0 is lane 0's value held between BASE0 and BASE1. The RP2040 shifts right;
/// the RP2350 rotates right, so the bits rotated to the top also set OVERF (its erratum E1). A Pico 2 W gives the same
/// words for 2000 random settings of each interpolator (tools/measurements/rp2350_sio).
/// </summary>
public sealed class Interpolator(int index, bool rotates)
{
    /// <summary>The size of the interpolator's registers: ACCUM0 (0x00) to BASE_1AND0 (0x3C).</summary>
    public const uint Size = 0x40;
    const uint Lane0Bits = 0x1F_FFFF, Lane1Bits = 0x1F_FFFF, Blend = 1u << 21, Clamp = 1u << 22;
    const uint Signed = 1u << 15, CrossInput = 1u << 16, CrossResult = 1u << 17, AddRaw = 1u << 18;

    readonly uint[] accumulators = new uint[2], bases = new uint[3], controls = new uint[2];

    bool Blends => 0 != (controls[0] & Blend);

    bool Clamps => 0 != (controls[0] & Clamp);

    uint Input(int lane) => accumulators[0 != (controls[lane] & CrossInput) ? 1 - lane : lane];

    uint Shifted(int lane)
    {
        int shift = (int)(controls[lane] & 0x1F);
        return rotates ? BitOperations.RotateRight(Input(lane), shift) : Input(lane) >> shift;
    }

    static int MaskTop(uint control) => (int)((control >> 10) & 0x1F);

    /// <summary>The lane's shifted, masked, and sign-extended value.</summary>
    uint Masked(int lane)
    {
        uint control = controls[lane];
        int top = MaskTop(control);
        uint value = Shifted(lane) & (uint.MaxValue >> (31 - top)) & (uint.MaxValue << (int)((control >> 5) & 0x1F));
        if (0 != (control & Signed) && 0 != (value >> top & 1)) value |= uint.MaxValue << top;
        return value;
    }

    bool Overflows(int lane)
    {
        int top = MaskTop(controls[lane]);
        return 31 != top && 0 != Shifted(lane) >> (top + 1);
    }

    /// <summary>The lane's result, as PEEK0 and PEEK1 read it and as a POP writes it to an accumulator. FORCE_MSB's bits
    /// are in both (the data sheet says they do not reach the interpolator's own data path, but a Pico 2 W's accumulators
    /// hold them after a POP), except in blend mode's lane 0 result.</summary>
    uint LaneResult(int lane)
    {
        uint forced = (controls[lane] >> 19 & 3) << 28;
        uint value = 0 != (controls[lane] & AddRaw) ? Input(lane) : Masked(lane);
        if (Blends)
        {
            uint alpha = Masked(1) & 0xFF;
            if (0 == lane) return alpha;
            bool signed = 0 != (controls[1] & Signed);
            long from = signed ? (int)bases[0] : bases[0], to = signed ? (int)bases[1] : bases[1];
            return (uint)(from + ((to - from) * alpha >> 8)) | forced;
        }
        if (Clamps && 0 == lane)
        {
            value = Masked(0);
            bool signed = 0 != (controls[0] & Signed);
            bool below = signed ? (int)value < (int)bases[0] : value < bases[0];
            bool above = signed ? (int)value > (int)bases[1] : value > bases[1];
            return (below ? bases[0] : above ? bases[1] : value) | forced;
        }
        return value + bases[lane] | forced;
    }

    /// <summary>PEEK0, PEEK1, or PEEK2 as the core reads it.</summary>
    uint Result(int result) => 2 == result
        ? bases[2] + Masked(0) + (Blends ? 0 : Masked(1))
        : LaneResult(result);

    uint Pop(int result)
    {
        uint value = Result(result), lane0 = LaneResult(0), lane1 = LaneResult(1);
        accumulators[0] = 0 != (controls[0] & CrossResult) ? lane1 : lane0;
        accumulators[1] = 0 != (controls[1] & CrossResult) ? lane0 : lane1;
        return value;
    }

    public uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x00 or 0x04: return accumulators[offset / 4];
            case 0x08 or 0x0C or 0x10: return bases[offset / 4 - 2];
            case 0x14 or 0x18 or 0x1C: return Pop((int)offset / 4 - 5);
            case 0x20 or 0x24 or 0x28: return Result((int)offset / 4 - 8);
            case 0x2C:
            {
                uint overflow = (Overflows(0) ? 1u << 23 : 0) | (Overflows(1) ? 1u << 24 : 0);
                return controls[0] | overflow | (0 != overflow ? 1u << 25 : 0);
            }
            case 0x30: return controls[1];
            case 0x34 or 0x38: return Masked((int)offset / 4 - 13);
            default: return 0;
        }
    }

    public void Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x00 or 0x04: accumulators[offset / 4] = value; break;
            case 0x08 or 0x0C or 0x10: bases[offset / 4 - 2] = value; break;
            case 0x2C: controls[0] = value & (Lane0Bits | (0 == index ? Blend : Clamp)); break;
            case 0x30: controls[1] = value & Lane1Bits; break;
            case 0x34 or 0x38: accumulators[offset / 4 - 13] += value; break;
            case 0x3C:
            {
                // In blend mode lane 1's SIGNED extends both halves.
                bool signed1 = 0 != (controls[1] & Signed), signed0 = Blends ? signed1 : 0 != (controls[0] & Signed);
                bases[0] = signed0 ? (uint)(short)value : value & 0xFFFF;
                bases[1] = signed1 ? (uint)((int)value >> 16) : value >> 16;
                break;
            }
        }
    }
}
