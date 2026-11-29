// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Components;

/// <summary>
/// A single-digit, common-cathode 7-segment LED display: a segment lights when its anode is high (driven through
/// its series resistor) and the common cathode is at GND. Current and brightness are not modeled.
/// </summary>
public sealed class SevenSegmentDisplay
{
    /// <summary>Segment patterns (a in bit 0 to g in bit 6) and the digit each shows, including the 6 and 9 with and
    /// without tails.</summary>
    private static readonly Dictionary<int, char> Digits = new()
    {
        [0b0111111] = '0', [0b0000110] = '1', [0b1011011] = '2', [0b1001111] = '3', [0b1100110] = '4',
        [0b1101101] = '5', [0b1111100] = '6', [0b1111101] = '6', [0b0000111] = '7', [0b1111111] = '8',
        [0b1100111] = '9', [0b1101111] = '9', [0] = ' ',
    };

    private readonly IReadOnlyList<DigitalSignal> segments;
    private readonly DigitalSignal? decimalPoint;

    /// <summary>Raised when any segment turns on or off.</summary>
    public event Action<SevenSegmentDisplay>? Changed;

    /// <param name="segments">The anodes of segments a to g, in that order.</param>
    /// <param name="decimalPoint">The anode of the decimal point, or null when it is not connected.</param>
    public SevenSegmentDisplay(IReadOnlyList<DigitalSignal> segments, DigitalSignal? decimalPoint = null)
    {
        if (7 != segments.Count)
        {
            throw new ArgumentException("A 7-segment display needs the signals for segments a to g.", nameof(segments));
        }
        this.segments = segments;
        this.decimalPoint = decimalPoint;
        foreach (var segment in segments)
        {
            segment.Changed += _ => Changed?.Invoke(this);
        }
        if (null != decimalPoint)
        {
            decimalPoint.Changed += _ => Changed?.Invoke(this);
        }
    }

    /// <summary>The lit segments: a in bit 0 to g in bit 6, and the decimal point in bit 7.</summary>
    public int LitSegments
    {
        get
        {
            int lit = 0;
            for (int segment = 0; 7 > segment; ++segment)
            {
                if (segments[segment].Level)
                {
                    lit |= 1 << segment;
                }
            }
            if (true == decimalPoint?.Level)
            {
                lit |= 0x80;
            }
            return lit;
        }
    }

    /// <summary>The digit the lit segments show ('0' to '9', or ' ' when none is lit), or null for another pattern.</summary>
    public char? Digit => DigitOf(LitSegments);

    /// <summary>The digit that lit segments a to g (bits 0 to 6) show, or null; bit 7 is ignored.</summary>
    public static char? DigitOf(int litSegments) =>
        Digits.TryGetValue(litSegments & 0x7F, out char digit) ? digit : null;
}
