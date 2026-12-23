// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, section 3.1.9 (TMDS encoder) and the TMDS_CTRL register; DVI 1.0, section 3.2.2.

using System.Numerics;

namespace UBoardSim.Rp2350.Peripherals;

/// <summary>The TMDS code of DVI 1.0: 8 bits of color to a 10-bit symbol, with a running balance of ones and zeros.
/// </summary>
public static class Tmds
{
    /// <summary>The symbol for <paramref name="data"/>, and the balance after it.</summary>
    public static (uint Symbol, int Balance) Encode(byte data, int balance)
    {
        int ones = BitOperations.PopCount(data);
        bool inverted = 4 < ones || (4 == ones && 0 == (data & 1));
        uint code = data & 1u;
        for (int bit = 1; 8 > bit; ++bit)
        {
            uint next = (code >> (bit - 1) ^ (uint)data >> bit) & 1;
            code |= (inverted ? next ^ 1 : next) << bit;
        }
        // Bit 8 tells the receiver which of XOR and XNOR made the code.
        uint method = inverted ? 0u : 1u;
        int excess = 2 * BitOperations.PopCount(code) - 8;
        if (0 == balance || 0 == excess)
            return 0 != method ? (0x100 | code, balance + excess) : (0x200 | (~code & 0xFF), balance - excess);
        if (0 < balance == 0 < excess)
            return (0x200 | method << 8 | (~code & 0xFF), balance + 2 * (int)method - excess);
        return (method << 8 | code, balance - 2 * (int)(1 - method) + excess);
    }
}

/// <summary>
/// One core's TMDS encoder in SIO: the color register (TMDS_WDATA), three lanes that each take up to 8 bits of its
/// rotated low half, and the peek and pop registers, whose reads give one pixel's three symbols (SINGLE) or two
/// pixels' symbols of one lane (DOUBLE). A pop shifts the color register and advances the balance of all three lanes by
/// the pixels it read, whichever lane it shows; a peek changes nothing. The data sheet has peeks advance the balance and a
/// DOUBLE register advance its own lane, but a Pico 2 W's symbols fit only this. A DOUBLE pop with PIX_SHIFT 0 shifts the color
/// register by 1 there too, and each shift leaves the bits it empties as they were (tools/measurements/rp2350_sio).
/// </summary>
public sealed class TmdsEncoder
{
    const int Lanes = 3;
    const uint ClearBalance = 1u << 28, SecondPixelNoShift = 1u << 27, Interleave = 1u << 23;
    uint control, color;
    readonly int[] balances = new int[Lanes];

    int ShiftCode => (int)(control >> 24 & 7);

    /// <summary>The shift that PIX_SHIFT's value <paramref name="code"/> selects: none, 1, 2, 4, 8, 16, or 32 bits.</summary>
    static int ShiftBits(int code) => 0 == code ? 0 : 1 << (code - 1);

    /// <summary>The color register shifted right. Its top <paramref name="shift"/> bits keep their values, and a shift by 32
    /// changes nothing.</summary>
    static uint ShiftRight(uint value, int shift) =>
        32 > shift ? value >> shift | value & ~(uint.MaxValue >> shift) : value;

    (uint Symbol, int Balance) Encode(int lane, uint pixel, int balance)
    {
        int rotation = (int)(control >> (4 * lane) & 0xF);
        int bits = 1 + (int)(control >> (12 + 3 * lane) & 7);
        uint half = pixel & 0xFFFF;
        uint rotated = half >> rotation | half << (16 - rotation);
        return Tmds.Encode((byte)(rotated & (0xFFu << (8 - bits))), balance);
    }

    uint Single(bool pop)
    {
        uint word = 0;
        for (int lane = 0; Lanes > lane; ++lane)
        {
            var (symbol, balance) = Encode(lane, color, balances[lane]);
            if (pop) balances[lane] = balance;
            if (0 == (control & Interleave))
            {
                word |= symbol << (10 * lane);
                continue;
            }
            for (int chunk = 0; 5 > chunk; ++chunk) word |= (symbol >> (2 * chunk) & 3) << (6 * chunk + 2 * lane);
        }
        if (pop) color = ShiftRight(color, ShiftBits(ShiftCode));
        return word;
    }

    uint Double(int shownLane, bool pop)
    {
        bool sameData = 0 != (control & SecondPixelNoShift);
        uint second = sameData ? color : ShiftRight(color, ShiftBits(ShiftCode)), word = 0;
        for (int lane = 0; Lanes > lane; ++lane)
        {
            var (firstSymbol, between) = Encode(lane, color, balances[lane]);
            var (secondSymbol, after) = Encode(lane, second, between);
            if (shownLane == lane) word = firstSymbol | secondSymbol << 10;
            if (pop) balances[lane] = after;
        }
        if (pop) color = ShiftRight(color, ShiftBits(ShiftCode + (sameData ? 0 : 1)));
        return word;
    }

    /// <summary>Reads the register at <paramref name="offset"/> from TMDS_CTRL.</summary>
    public uint Read(uint offset) => offset switch
    {
        0x00 => control,
        0x08 or 0x0C => Single(0x0C == offset),
        >= 0x10 and <= 0x24 => Double((int)(offset - 0x10) / 8, 0 != (offset & 4)),
        _ => 0,
    };

    public void Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x00:
                control = value & 0x0F9F_FFFF;
                if (0 != (value & ClearBalance)) Array.Clear(balances);
                break;
            case 0x04: color = value; break;
        }
    }
}
