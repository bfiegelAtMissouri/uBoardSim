// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATtiny25/45/85 datasheet (Atmel document 2586Q), "Pin Configurations" (8-pin PDIP) and "System Clock and
// Clock Options".

using UBoardSim.Core.Peripherals;

namespace UBoardSim.Core.Boards;

/// <summary>
/// An ATtiny25, ATtiny45, or ATtiny85 on its own, in the 8-pin DIP. Inside the simulator its GPIO pins are named as the
/// Arduino cores for these chips number them: D0 to D4 are PB0 to PB4 (<see cref="PortPinName"/> gives the chip's own
/// names). The analog inputs A1, A2, and A3 are ADC1 (PB2, D2), ADC2 (PB4, D4), and ADC3 (PB3, D3); A0 is ADC0 on
/// pin 1, which is RESET: with the RSTDISBL fuse unprogrammed (the default), PB5 (D5) is not a GPIO pin, and DDB5,
/// PORTB5, and PINB5 read 0, but the ADC reads its voltage; with RSTDISBL programmed, PB5 is a port pin.
/// The fuses choose the clock source (<see cref="Peripherals.AvrClockSource.AttinyX5"/>); a crystal or an external clock
/// runs at the frequency given. The oscillators themselves are not simulated.
/// </summary>
public sealed class AttinyX5Chip : AvrBoard
{
    /// <summary>The clocks of a design without fuse settings: the internal 8 MHz RC oscillator, the same divided by 8
    /// (CKDIV8 programmed, as the chip comes from the factory), and 16 MHz from the PLL (CKSEL3:0 = 0001).</summary>
    public static readonly IReadOnlyList<long> Clocks = [8_000_000, 1_000_000, 16_000_000];

    /// <summary>D0 to D5: PB0 to PB5. D5 is RESET unless RSTDISBL is programmed.</summary>
    public static readonly IReadOnlyList<AvrHeaderPin> HeaderPins =
        Enumerable.Range(0, 6).Select(bit => new AvrHeaderPin($"D{bit}", 'B', bit)).ToArray();

    /// <summary>The header pin of each ADC input: ADC0 is on RESET, not a header pin.</summary>
    private static readonly IReadOnlyList<string?> AnalogChannelPins = [null, "D2", "D4", "D3"];

    public override string Name => Chip.Name;

    /// <param name="chip"><see cref="AvrChipConfigs.Attiny85"/>, <see cref="AvrChipConfigs.Attiny45"/>, or
    /// <see cref="AvrChipConfigs.Attiny25"/>; null for the ATtiny85.</param>
    /// <param name="frequencyHz">The frequency of a crystal or an external clock. Without <paramref name="fuses"/>, the
    /// clock: one of <see cref="Clocks"/> selects the matching fuses (<see cref="LowFuse"/>).</param>
    /// <param name="fuses">The fuses; null for the chip's default fuses with the low fuse of
    /// <paramref name="frequencyHz"/>.</param>
    public AttinyX5Chip(AvrChipConfig? chip = null, long frequencyHz = 8_000_000, AvrFuses? fuses = null)
        : base(chip ?? AvrChipConfigs.Attiny85, frequencyHz, HeaderPins, false, null,
            fuses ?? (chip ?? AvrChipConfigs.Attiny85).DefaultFuses with { Low = LowFuse(frequencyHz) },
            analogChannelPins: AnalogChannelPins)
    {
    }

    /// <summary>The low fuse that runs the chip at <paramref name="frequencyHz"/>: 0xE2 for the internal 8 MHz RC
    /// oscillator, 0x62 for the same divided by 8, 0xF1 for the 16 MHz PLL clock, and 0xFF (a crystal) for any
    /// other frequency.</summary>
    public static byte LowFuse(long frequencyHz) => frequencyHz switch
    {
        8_000_000 => 0xE2,
        1_000_000 => 0x62,
        16_000_000 => 0xF1,
        _ => 0xFF,
    };

    /// <summary>The chip's name for a pin name of the simulator: PB0 for D0, RESET for D5 (PB5) and A0 (ADC0).</summary>
    public static string PortPinName(string name) => "A0" == name || "D5" == name ? "RESET"
        : HeaderPins.FirstOrDefault(header => name == header.Name) is { Name: not null } pin ? $"P{pin.Port}{pin.Bit}"
        : name;
}
