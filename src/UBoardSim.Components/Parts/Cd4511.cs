// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: CD4511B BCD-to-7-segment latch decoder driver; truth table as given in the Fairchild CD4511BC and
// onsemi MC14511B datasheets (Texas Instruments describes the CD4511B as similar to the MC14511).

namespace UBoardSim.Components;

/// <summary>
/// A CD4511B BCD to 7-segment latch, decoder, and driver with active-high outputs, for a common-cathode display.
/// LT low lights every segment; otherwise BL low blanks the display. With LE low the latch passes the BCD code
/// through; on the low-to-high transition of LE it stores the code, and holds it while LE is high. Codes 10 to 15
/// are blank. As on the chip, 6 is shown without segment a and 9 without segment d. Propagation delays and output
/// current are not modeled.
/// </summary>
public sealed class Cd4511
{
    /// <summary>Segments a (bit 0) to g (bit 6) for BCD 0 to 9.</summary>
    private static readonly byte[] DigitSegments =
    [
        0b0111111, // 0: a b c d e f
        0b0000110, // 1: b c
        0b1011011, // 2: a b d e g
        0b1001111, // 3: a b c d g
        0b1100110, // 4: b c f g
        0b1101101, // 5: a c d f g
        0b1111100, // 6: c d e f g
        0b0000111, // 7: a b c
        0b1111111, // 8: all
        0b1100111, // 9: a b c f g
    ];

    private readonly DigitalSignal[] bcd;
    private readonly DigitalSignal latchEnable;
    private readonly DigitalSignal blanking;
    private readonly DigitalSignal lampTest;

    /// <summary>Outputs a to g, at index 0 to 6.</summary>
    public IReadOnlyList<DigitalSignal> Segments { get; } = [new(), new(), new(), new(), new(), new(), new()];

    /// <summary>The BCD code in the latch, 0 to 15.</summary>
    public int LatchedCode { get; private set; }

    /// <param name="a">BCD input A (the least significant bit).</param>
    /// <param name="d">BCD input D (the most significant bit).</param>
    /// <param name="latchEnable">LE: low passes the code through; the code is stored on the rising edge.</param>
    /// <param name="blanking">BL (active low): low blanks the display.</param>
    /// <param name="lampTest">LT (active low): low lights every segment.</param>
    public Cd4511(DigitalSignal a, DigitalSignal b, DigitalSignal c, DigitalSignal d, DigitalSignal latchEnable,
        DigitalSignal blanking, DigitalSignal lampTest)
    {
        bcd = [a, b, c, d];
        this.latchEnable = latchEnable;
        this.blanking = blanking;
        this.lampTest = lampTest;
        foreach (var input in new[] { a, b, c, d, latchEnable, blanking, lampTest })
        {
            input.Changed += _ => Update();
        }
        Update();
    }

    private int InputCode =>
        (bcd[0].Level ? 1 : 0) | (bcd[1].Level ? 2 : 0) | (bcd[2].Level ? 4 : 0) | (bcd[3].Level ? 8 : 0);

    private void Update()
    {
        if (!latchEnable.Level)
        {
            LatchedCode = InputCode;
        }
        int segments;
        if (!lampTest.Level)
        {
            segments = 0b1111111;
        }
        else if (!blanking.Level || 9 < LatchedCode)
        {
            segments = 0;
        }
        else
        {
            segments = DigitSegments[LatchedCode];
        }
        for (int segment = 0; 7 > segment; ++segment)
        {
            Segments[segment].Drive(0 != (segments & (1 << segment)));
        }
    }
}
