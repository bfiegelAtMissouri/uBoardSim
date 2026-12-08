// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), section "System Clock and
// Clock Options": Table 14-1 (Device Clocking Options Select), the start-up time tables of the low power crystal
// oscillator (Table 14-5), the low frequency crystal oscillator (Tables 14-8 and 14-9), the calibrated internal RC
// oscillator (Tables 14-10 and 14-11), the 128 kHz internal oscillator, and the external clock; the low fuse byte
// (CKDIV8, CKOUT, SUT1:0, CKSEL3:0). The full swing crystal oscillator (CKSEL3:0 = 0111 and 0110) is from the
// ATmega328P datasheet (Atmel document 7810D), section "Full Swing Crystal Oscillator", whose start-up times are those
// of the low power crystal oscillator. ATtiny25/45/85 datasheet (Atmel document 2586Q), section "System Clock and Clock
// Options": Table 6-1 (Device Clocking Options Select), Table 6-3 (external clock), Table 6-5 (the PLL clock),
// Tables 6-7 to 6-9 (the calibrated internal oscillator, the ATtiny15 compatibility mode, and the 128 kHz oscillator),
// the low frequency crystal oscillator, and the crystal oscillator tables, whose CKSEL0 and SUT1:0 select the start-up
// as on the ATmega328P with 14 CK and delays of 4 ms and 64 ms; "Clock Output Buffer" (no clock output from a crystal).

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

    /// <summary>The PLL (64 MHz, from the calibrated internal RC oscillator) divided by 4: a 16 MHz system clock (the
    /// ATtiny25/45/85).</summary>
    PllClock,

    /// <summary>The ATtiny25/45/85's ATtiny15 compatibility mode: the RC oscillator at 6.4 MHz, a 1.6 MHz system clock
    /// with the prescaler disabled, and the PLL always on at 25.6 MHz for Timer/Counter1.</summary>
    Attiny15Compatibility,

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
    /// <summary>A delay of the wake-up from power-down or power-save besides <see cref="PowerDownStartupClocks"/>: the
    /// lock time of the ATtiny25/45/85's PLL clock, which its datasheet gives in milliseconds.</summary>
    public double PowerDownStartupSeconds { get; init; }

    /// <summary>The delays of the reset time-out that SUT1:0 select on the ATtiny chips: none, 4 ms, and 64 ms.</summary>
    private static readonly double[] AttinyResetDelays = [0, 4e-3, 64e-3];

    /// <summary>The oscillator clocks of the ATtiny chips' reset time-out besides its delay.</summary>
    private const int AttinyResetClocks = 14;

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
    public static AvrClockSource AtmegaX8(byte low, bool resetDisabled) =>
        Atmega(low, resetDisabled, AtmegaX8ResetClocks, ResetDelays);

    /// <summary>
    /// The clock source that the low fuse <paramref name="low"/> selects on an ATmega2560 (the ATmega640/1280/1281/2560/
    /// 2561 datasheet, Atmel document 2549Q, section "System Clock and Clock Options"): the ATmega328P's sources and
    /// start-up times, with 14 CK, and the 128 kHz oscillator's delays of 4 ms and 64 ms. XTAL1 and XTAL2 are pins of
    /// their own, not port pins, and CLKO is PE7.
    /// </summary>
    public static AvrClockSource Atmega2560(byte low) => Atmega(low, false, AttinyResetClocks, AttinyResetDelays);

    /// <summary>The ATmega328P family's and the ATmega2560's clock sources: <paramref name="resetClocks"/> CK in the
    /// reset time-out, and <paramref name="rc128kHzDelays"/> the 128 kHz oscillator's delays.</summary>
    private static AvrClockSource Atmega(byte low, bool resetDisabled, int resetClocks, double[] rc128kHzDelays)
    {
        int cksel = low & 0x0F;
        int sut = (low >> 4) & 0x03;
        bool divideBy8 = 0 == (low & 0x80);
        bool clockOutput = 0 == (low & 0x40);
        AvrClockSource Make(AvrClockSourceKind kind, double? hz, long powerDown, double delay, bool xtal1, bool xtal2) =>
            new(kind, hz, powerDown, resetClocks, delay, xtal1, xtal2, divideBy8, clockOutput);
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
                double[] delays = 0b0010 == cksel ? ResetDelays : rc128kHzDelays;
                double delay = 0 == sut && resetDisabled ? delays[1] : delays[sut];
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

    /// <summary>
    /// The clock source that the low fuse <paramref name="low"/> selects on an ATtiny25, ATtiny45, or ATtiny85, with
    /// RSTDISBL (<paramref name="resetDisabled"/>), which lengthens the shortest reset time-out of the internal
    /// oscillators to 14 CK + 4 ms. XTAL1 is PB3 and XTAL2 PB4; CLKO is PB4 too, so a crystal cannot output the clock.
    /// </summary>
    public static AvrClockSource AttinyX5(byte low, bool resetDisabled)
    {
        var tiny = new AttinyFuses(low, resetDisabled);
        var source = tiny.Cksel switch
        {
            0b0001 => tiny.Make(AvrClockSourceKind.PllClock, 16e6, 14 + (0 == (tiny.Sut & 1) ? 1024 : 16 * 1024),
                AttinyResetDelays[1], false, false) with
            {
                // Table 6-5: from power-down, 14 CK, 1K or 16K CK (SUT0), and 4 or 64 ms (SUT1); from reset, 4 ms.
                PowerDownStartupSeconds = 0 == (tiny.Sut & 2) ? AttinyResetDelays[1] : AttinyResetDelays[2],
            },
            0b0010 => tiny.Internal(AvrClockSourceKind.CalibratedRc, 8e6),
            0b0011 => Attiny15Compatibility(tiny),
            0b0100 => tiny.Internal(AvrClockSourceKind.Rc128kHz, 128e3),
            0b0110 => tiny.LowFrequencyCrystal(),
            _ => tiny.Common(),
        };
        // CLKO is XTAL2: a crystal cannot output the clock.
        return source with { ClockOutput = source.ClockOutput && !source.UsesXtal2 };
    }

    /// <summary>
    /// The clock source that the low fuse <paramref name="low"/> selects on an ATtiny24, ATtiny44, or ATtiny84 (the
    /// ATtiny24A/44A/84A datasheet, Atmel document 8183F, section "System Clock and Clock Options"), with RSTDISBL
    /// (<paramref name="resetDisabled"/>). XTAL1 is PB0, XTAL2 PB1, and CLKO PB2.
    /// </summary>
    public static AvrClockSource AttinyX4(byte low, bool resetDisabled)
    {
        var tiny = new AttinyFuses(low, resetDisabled);
        return tiny.Cksel switch
        {
            0b0010 => tiny.Internal(AvrClockSourceKind.CalibratedRc, 8e6),
            0b0100 => tiny.Internal(AvrClockSourceKind.Rc128kHz, 128e3),
            0b0110 => tiny.LowFrequencyCrystal(),
            _ => tiny.Common(),
        };
    }

    /// <summary>
    /// The clock source that the low fuse <paramref name="low"/> selects on an ATtiny2313A or ATtiny4313 (the
    /// ATtiny2313A/4313 datasheet, Atmel document 8246B, section "System Clock and Clock Options"), with RSTDISBL
    /// (<paramref name="resetDisabled"/>): the calibrated RC oscillator runs at 4 MHz (CKSEL3:0 = 0010) or 8 MHz (0100),
    /// and there is no low frequency crystal oscillator. XTAL1 is PA0, XTAL2 PA1, and CLKO PD2.
    /// </summary>
    public static AvrClockSource AttinyX313(byte low, bool resetDisabled)
    {
        var tiny = new AttinyFuses(low, resetDisabled);
        return tiny.Cksel switch
        {
            0b0010 => tiny.Internal(AvrClockSourceKind.CalibratedRc, 4e6),
            0b0100 => tiny.Internal(AvrClockSourceKind.CalibratedRc, 8e6),
            0b0110 => tiny.Internal(AvrClockSourceKind.Rc128kHz, 128e3),
            _ => tiny.Common(),
        };
    }

    /// <summary>The ATtiny25/45/85's ATtiny15 compatibility mode (Table 6-8): the delays from reset are 64, 64, 4, and
    /// 0 ms, and SUT1:0 = 11 wakes from power-down in 1 CK. The prescaler is disabled, so CKDIV8 does not divide.</summary>
    private static AvrClockSource Attiny15Compatibility(AttinyFuses tiny)
    {
        double delay = tiny.Sut switch
        {
            0 or 1 => AttinyResetDelays[2],
            2 => AttinyResetDelays[1],
            _ => tiny.ResetDisabled ? AttinyResetDelays[1] : AttinyResetDelays[0],
        };
        return tiny.Make(AvrClockSourceKind.Attiny15Compatibility, 1.6e6, 3 == tiny.Sut ? 1 : 6, delay, false, false)
            with { DivideBy8 = false };
    }

    /// <summary>The fields of an ATtiny's low fuse, and the start-up tables its clock sources share.</summary>
    private readonly record struct AttinyFuses(byte Low, bool ResetDisabled)
    {
        public int Cksel => Low & 0x0F;

        public int Sut => (Low >> 4) & 0x03;

        public AvrClockSource Make(AvrClockSourceKind kind, double? hz, long powerDown, double delay, bool xtal1,
            bool xtal2) => new(kind, hz, powerDown, AttinyResetClocks, delay, xtal1, xtal2, 0 == (Low & 0x80),
            0 == (Low & 0x40));

        public AvrClockSource Reserved() => Make(AvrClockSourceKind.Reserved, null, 0, 0, true, true);

        /// <summary>An internal oscillator: 6 CK from power-down, and 14 CK and 0, 4, or 64 ms from reset. RSTDISBL
        /// lengthens the shortest delay to 4 ms, so that programming mode can be entered.</summary>
        public AvrClockSource Internal(AvrClockSourceKind kind, double hz) => 3 == Sut
            ? Reserved()
            : Make(kind, hz, 6, 0 == Sut && ResetDisabled ? AttinyResetDelays[1] : AttinyResetDelays[Sut], false, false);

        /// <summary>The low frequency crystal oscillator (CKSEL3:0 = 0110): 1K, 1K, or 32K CK from power-down, and 4,
        /// 64, or 64 ms from reset.</summary>
        public AvrClockSource LowFrequencyCrystal() => 3 == Sut
            ? Reserved()
            : Make(AvrClockSourceKind.LowFrequencyCrystal, null, 2 == Sut ? 32 * 1024 : 1024,
                0 == Sut ? AttinyResetDelays[1] : AttinyResetDelays[2], true, true);

        /// <summary>The sources every ATtiny has at the same CKSEL3:0: an external clock on XTAL1 (CLKI) (0000) and a
        /// crystal or ceramic resonator (1000 to 1111, whose CKSEL0 and SUT1:0 select the start-up as on the
        /// ATmega328P); any other value is reserved.</summary>
        public AvrClockSource Common()
        {
            if (0b0000 == Cksel)
            {
                return 3 == Sut ? Reserved() : Make(AvrClockSourceKind.ExternalClock, null, 6, AttinyResetDelays[Sut], true, false);
            }
            if (0b1000 > Cksel)
            {
                return Reserved();
            }
            int index = ((Cksel & 1) << 2) | Sut;
            long powerDown = index switch
            {
                0 or 1 => 258,
                2 or 3 or 4 => 1024,
                _ => 16 * 1024,
            };
            double delay = index switch
            {
                0 or 3 or 6 => AttinyResetDelays[1],
                1 or 4 or 7 => AttinyResetDelays[2],
                _ => AttinyResetDelays[0],
            };
            return Make(AvrClockSourceKind.Crystal, null, powerDown, delay, true, true);
        }
    }
}
