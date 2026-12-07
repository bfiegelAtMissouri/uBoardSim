// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), section "System Clock and
// Clock Options": Table 14-1 (Device Clocking Options Select), the start-up time tables of the low power crystal
// oscillator (Table 14-5), the low frequency crystal oscillator (Tables 14-8 and 14-9), the calibrated internal RC
// oscillator (Tables 14-10 and 14-11), the 128 kHz internal oscillator, and the external clock; the low fuse byte
// (CKDIV8, CKOUT, SUT1:0, CKSEL3:0). The full swing crystal oscillator (CKSEL3:0 = 0111 and 0110) is from the
// ATmega328P datasheet (Atmel document 7810D), section "Full Swing Crystal Oscillator", whose start-up times are those
// of the low power crystal oscillator.

namespace UBoardSim.Core.Peripherals;

/// <summary>The kinds of clock source CKSEL3:0 selects.</summary>
public enum AvrClockSourceKind
{
    /// <summary>A clock driven into XTAL1 (CLKI).</summary>
    ExternalClock,

    /// <summary>The calibrated internal RC oscillator (8 MHz).</summary>
    CalibratedRc,

    /// <summary>The internal 128 kHz oscillator.</summary>
    Rc128kHz,

    /// <summary>A 32.768 kHz watch crystal on XTAL1 and XTAL2.</summary>
    LowFrequencyCrystal,

    /// <summary>A crystal or ceramic resonator on XTAL1 and XTAL2 (the low power or full swing oscillator).</summary>
    Crystal,

    /// <summary>A CKSEL3:0 or SUT1:0 value the datasheet lists as reserved: what the chip does is undefined.</summary>
    Reserved,
}

/// <summary>
/// The clock source and start-up times that a chip's fuses select.
/// </summary>
/// <param name="Kind">The kind of source.</param>
/// <param name="OscillatorHz">The frequency of an internal oscillator; null when a crystal or an external clock sets
/// it.</param>
/// <param name="PowerDownStartupClocks">The oscillator clocks (CK) the chip waits when it wakes from power-down or
/// power-save.</param>
/// <param name="ResetClocks">The oscillator clocks of the reset time-out besides its delay.</param>
/// <param name="ResetDelaySeconds">The delay of the reset time-out, timed by the watchdog oscillator (at VCC = 5 V).</param>
/// <param name="UsesXtal1">True when XTAL1 (PB6 on the ATmega328P) is the oscillator's, not a port pin.</param>
/// <param name="UsesXtal2">True when XTAL2 (PB7) is the oscillator's, not a port pin.</param>
/// <param name="DivideBy8">True when CKDIV8 is programmed: CLKPR starts at a division of 8.</param>
/// <param name="ClockOutput">True when CKOUT is programmed: the system clock is output on CLKO.</param>
public sealed record AvrClockSource(AvrClockSourceKind Kind, double? OscillatorHz, long PowerDownStartupClocks,
    int ResetClocks, double ResetDelaySeconds, bool UsesXtal1, bool UsesXtal2, bool DivideBy8, bool ClockOutput)
{
    /// <summary>The delays of the reset time-out that SUT1:0 select, timed by the watchdog oscillator at 5 V: none,
    /// 4.1 ms, and 65 ms.</summary>
    private static readonly double[] ResetDelays = [0, 4.1e-3, 65e-3];

    /// <summary>The oscillator clocks of the ATmega328P family's reset time-out besides its delay (the datasheet's
    /// clarification of 14 CK to 19 CK).</summary>
    private const int AtmegaX8ResetClocks = 19;

    /// <summary>
    /// The clock source that the low fuse <paramref name="low"/> selects on an ATmega48PA to ATmega328P, with RSTDISBL
    /// (<paramref name="resetDisabled"/>), which lengthens the shortest start-up of the internal oscillators to 4.1 ms
    /// so that programming mode can be entered.
    /// </summary>
    public static AvrClockSource AtmegaX8(byte low, bool resetDisabled)
    {
        int cksel = low & 0x0F;
        int sut = (low >> 4) & 0x03;
        bool divideBy8 = 0 == (low & 0x80);
        bool clockOutput = 0 == (low & 0x40);
        AvrClockSource Make(AvrClockSourceKind kind, double? hz, long powerDown, double delay, bool xtal1, bool xtal2) =>
            new(kind, hz, powerDown, AtmegaX8ResetClocks, delay, xtal1, xtal2, divideBy8, clockOutput);
        AvrClockSource Reserved() => Make(AvrClockSourceKind.Reserved, null, 0, 0, true, true);

        switch (cksel)
        {
            case 0b0000: // external clock on XTAL1; XTAL2 is PB7
                return 3 == sut ? Reserved() : Make(AvrClockSourceKind.ExternalClock, null, 6, ResetDelays[sut], true, false);
            case 0b0010:
            case 0b0011:
            {
                if (3 == sut)
                {
                    return Reserved();
                }
                double delay = 0 == sut && resetDisabled ? ResetDelays[1] : ResetDelays[sut];
                return 0b0010 == cksel
                    ? Make(AvrClockSourceKind.CalibratedRc, 8e6, 6, delay, false, false)
                    : Make(AvrClockSourceKind.Rc128kHz, 128e3, 6, delay, false, false);
            }
            case 0b0100:
            case 0b0101:
                return 3 == sut
                    ? Reserved()
                    : Make(AvrClockSourceKind.LowFrequencyCrystal, null, 0b0100 == cksel ? 1024 : 32 * 1024,
                        ResetDelays[sut], true, true);
            case >= 0b0110:
            {
                // The low power (and full swing) crystal oscillator: CKSEL0 and SUT1:0 select the start-up.
                int index = ((cksel & 1) << 2) | sut;
                long powerDown = index switch
                {
                    0 or 1 => 258,
                    2 or 3 or 4 => 1024,
                    _ => 16 * 1024,
                };
                double delay = index switch
                {
                    0 or 3 or 6 => ResetDelays[1],
                    1 or 4 or 7 => ResetDelays[2],
                    _ => ResetDelays[0],
                };
                return Make(AvrClockSourceKind.Crystal, null, powerDown, delay, true, true);
            }
            default:
                return Reserved();
        }
    }
}
