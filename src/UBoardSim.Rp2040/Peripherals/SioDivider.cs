// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, section 2.3.1.5 (hardware divider); tools/measurements/rp_audit2.

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>
/// One core's SIO hardware divider. Each write to an operand register starts a new calculation (squashing one in
/// progress), signed or unsigned by the register written. The calculation takes <see cref="Cycles"/> cycles of the core
/// that owns the divider, counted from the cycle of the write: a read <c>k</c> cycles after the write's cycle, minus
/// one, sees <c>k</c> of the 8 steps done. Each step settles 4 bits of the quotient. Until the last step DIV_CSR.READY
/// reads 0 and QUOTIENT and REMAINDER read the divider's 64-bit shift register, which starts as {0, |dividend|} and has
/// been shifted 4k + 1 places with 4k quotient bits in its low end: QUOTIENT is the low half and REMAINDER the high half less
/// that one place. A signed calculation shows the register for the magnitudes, QUOTIENT negated for operands of unlike signs
/// and REMAINDER for a negative dividend. All as measured on a Raspberry Pi Pico (rp_audit2, rp_core).
/// </summary>
public sealed class SioDivider
{
    /// <summary>The cycles a calculation takes.</summary>
    public const int Cycles = 8;

    /// <summary>The cycle count of the core that owns the divider, at the access being made; null when no core
    /// counts cycles, which makes each result ready at once.</summary>
    readonly Func<ulong?> now;
    uint quotient, remainder, magnitudeQuotient, magnitudeDividend, magnitudeDivisor;
    ulong startCycle;
    bool running, negativeQuotient, negativeRemainder;

    public SioDivider(Func<ulong?> now) => this.now = now;

    public uint Dividend { get; private set; }

    public uint Divisor { get; private set; }

    /// <summary>DIV_CSR.DIRTY: set by a write to any divider register, cleared by reading QUOTIENT.</summary>
    public bool Dirty { get; private set; }

    /// <summary>The steps done (0 to <see cref="Cycles"/>) at this access.</summary>
    int Steps
    {
        get
        {
            if (!running) return Cycles;
            ulong elapsed = (now() ?? ulong.MaxValue) - startCycle;
            if ((ulong)Cycles + 1 <= elapsed)
            {
                running = false;
                return Cycles;
            }
            return 0 == elapsed ? 0 : (int)elapsed - 1;
        }
    }

    public bool Ready => Cycles == Steps;

    public uint Quotient
    {
        get
        {
            int steps = Steps;
            if (Cycles == steps) return quotient;
            uint shown = (uint)((ulong)magnitudeDividend << (4 * steps + 1)) | QuotientBits(steps);
            return negativeQuotient ? 0 - shown : shown;
        }
    }

    public uint Remainder
    {
        get
        {
            int steps = Steps;
            if (Cycles == steps) return remainder;
            // The partial remainder of the first 4k bits.
            int done = 4 * steps;
            uint partial = 0 == done ? 0 : (magnitudeDividend >> (32 - done)) - QuotientBits(steps) * magnitudeDivisor;
            return negativeRemainder ? 0 - partial : partial;
        }
    }

    /// <summary>The 4k quotient bits settled after <paramref name="steps"/> steps.</summary>
    uint QuotientBits(int steps) => 0 == steps ? 0 : magnitudeQuotient >> (32 - 4 * steps);

    /// <summary>Reads QUOTIENT, which clears DIRTY.</summary>
    public uint ReadQuotient()
    {
        Dirty = false;
        return Quotient;
    }

    public void WriteDividend(uint value, bool signed)
    {
        Dividend = value;
        Start(signed);
    }

    public void WriteDivisor(uint value, bool signed)
    {
        Divisor = value;
        Start(signed);
    }

    /// <summary>Writing QUOTIENT or REMAINDER restores a saved result: the calculation ends with it.</summary>
    public void RestoreQuotient(uint value)
    {
        Finish();
        quotient = value;
    }

    /// <inheritdoc cref="RestoreQuotient"/>
    public void RestoreRemainder(uint value)
    {
        Finish();
        remainder = value;
    }

    void Finish()
    {
        if (running && Cycles != Steps)
        {
            quotient = Quotient;
            remainder = Remainder;
        }
        running = false;
        Dirty = true;
    }

    void Start(bool signed)
    {
        Dirty = true;
        ulong? cycle = now();
        running = cycle is not null;
        startCycle = cycle ?? 0;
        Compute(signed);
    }

    void Compute(bool signed)
    {
        int dividend = (int)Dividend, divisor = (int)Divisor;
        magnitudeDividend = signed ? (uint)Math.Abs((long)dividend) : Dividend;
        magnitudeDivisor = signed ? (uint)Math.Abs((long)divisor) : Divisor;
        negativeRemainder = signed && 0 > dividend;
        negativeQuotient = signed && 0 > (dividend ^ divisor);
        magnitudeQuotient = 0 == magnitudeDivisor ? 0xFFFF_FFFF : magnitudeDividend / magnitudeDivisor;
        if (0 == Divisor)
        {
            quotient = signed ? (0 > dividend ? 1u : 0xFFFF_FFFF) : 0xFFFF_FFFF;
            remainder = Dividend;
            return;
        }
        if (!signed)
        {
            quotient = Dividend / Divisor;
            remainder = Dividend % Divisor;
            return;
        }
        if (int.MinValue == dividend && -1 == divisor)
        {
            quotient = 0x8000_0000;
            remainder = 0;
            return;
        }
        quotient = (uint)(dividend / divisor);
        remainder = (uint)(dividend % divisor);
    }
}
