// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATtiny24A/44A/84A datasheet (Atmel document 8183F), "Pin Configurations" (14-pin PDIP) and "System Clock
// and Clock Options"; ATTinyCore's ATtiny x4 documentation (the clockwise pin mapping).

using UBoardSim.Core.Peripherals;

namespace UBoardSim.Core.Boards;

/// <summary>
/// An ATtiny24, ATtiny44, or ATtiny84 on its own, in the 14-pin DIP. Inside the simulator its GPIO pins are named as
/// ATTinyCore's default (clockwise) pin mapping numbers them: D0 to D7 are PA0 to PA7, D8 is PB2, D9 is PB1, and D10 is
/// PB0 (<see cref="PortPinName"/> gives the chip's own names). The analog inputs A0 to A7 are ADC0 to ADC7, the pins
/// D0 to D7. PB3 (D11) is RESET: with the RSTDISBL fuse unprogrammed (the default), it is not a GPIO pin, and DDB3,
/// PORTB3, and PINB3 read 0; with RSTDISBL programmed, it is a port pin. The fuses choose the clock
/// source (<see cref="AvrClockSource.AttinyX4"/>); a crystal or an external clock runs at the frequency given. The
/// oscillators themselves are not simulated.
/// </summary>
public sealed class AttinyX4Chip : AvrBoard
{
    /// <summary>The clocks of a design without fuse settings: the internal 8 MHz RC oscillator, and the same divided by
    /// 8 (CKDIV8 programmed, as the chip comes from the factory).</summary>
    public static readonly IReadOnlyList<long> Clocks = [8_000_000, 1_000_000];

    /// <summary>D0 to D7: PA0 to PA7; D8, D9, and D10: PB2, PB1, and PB0; D11: PB3, RESET unless RSTDISBL is
    /// programmed.</summary>
    public static readonly IReadOnlyList<AvrHeaderPin> HeaderPins = Enumerable.Range(0, 8)
        .Select(bit => new AvrHeaderPin($"D{bit}", 'A', bit))
        .Concat([new AvrHeaderPin("D8", 'B', 2), new AvrHeaderPin("D9", 'B', 1), new AvrHeaderPin("D10", 'B', 0),
            new AvrHeaderPin("D11", 'B', 3)])
        .ToArray();

    /// <summary>The header pin of each ADC input: ADCn is PAn, Dn.</summary>
    private static readonly IReadOnlyList<string?> AnalogChannelPins =
        Enumerable.Range(0, 8).Select(channel => (string?)$"D{channel}").ToArray();

    public override string Name => Chip.Name;

    /// <param name="chip"><see cref="AvrChipConfigs.Attiny84"/>, <see cref="AvrChipConfigs.Attiny44"/>, or
    /// <see cref="AvrChipConfigs.Attiny24"/>; null for the ATtiny84.</param>
    /// <param name="frequencyHz">The frequency of a crystal or an external clock. Without <paramref name="fuses"/>, the
    /// clock: one of <see cref="Clocks"/> selects the matching fuses (<see cref="LowFuse"/>).</param>
    /// <param name="fuses">The fuses; null for the chip's default fuses with the low fuse of
    /// <paramref name="frequencyHz"/>.</param>
    public AttinyX4Chip(AvrChipConfig? chip = null, long frequencyHz = 8_000_000, AvrFuses? fuses = null)
        : base(chip ?? AvrChipConfigs.Attiny84, frequencyHz, HeaderPins, false, null,
            fuses ?? (chip ?? AvrChipConfigs.Attiny84).DefaultFuses with { Low = LowFuse(frequencyHz) },
            analogChannelPins: AnalogChannelPins)
    {
    }

    /// <summary>The low fuse that runs the chip at <paramref name="frequencyHz"/>: 0xE2 for the internal 8 MHz RC
    /// oscillator, 0x62 for the same divided by 8, and 0xFF (a crystal) for any other frequency.</summary>
    public static byte LowFuse(long frequencyHz) => frequencyHz switch
    {
        8_000_000 => 0xE2,
        1_000_000 => 0x62,
        _ => 0xFF,
    };

    /// <summary>The chip's name for a pin name of the simulator: PA0 for D0, PB2 for D8, RESET for D11 (PB3); other
    /// names are unchanged.</summary>
    public static string PortPinName(string name) => "D11" == name ? "RESET"
        : HeaderPins.FirstOrDefault(header => name == header.Name) is { Name: not null } pin ? $"P{pin.Port}{pin.Bit}"
        : name;
}
