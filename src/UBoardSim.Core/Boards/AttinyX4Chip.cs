// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATtiny24A/44A/84A datasheet (Atmel document 8183F), "Pin Configurations" (14-pin PDIP) and "System Clock
// and Clock Options"; ATTinyCore's ATtiny x4 documentation (the clockwise pin mapping).

namespace UBoardSim.Core.Boards;

/// <summary>
/// An ATtiny24, ATtiny44, or ATtiny84 on its own, in the 14-pin DIP. Inside the simulator its GPIO pins are named as
/// ATTinyCore's default (clockwise) pin mapping numbers them: D0 to D7 are PA0 to PA7, D8 is PB2, D9 is PB1, and D10 is
/// PB0 (<see cref="PortPinName"/> gives the chip's own names). The analog inputs A0 to A7 are ADC0 to ADC7, the pins
/// D0 to D7. PB3 is RESET: the RSTDISBL fuse is unprogrammed, so it is not a GPIO pin. The chip runs at the frequency of
/// its clock (<see cref="Clocks"/>); the oscillator itself is not simulated.
/// </summary>
public sealed class AttinyX4Chip : AvrBoard
{
    /// <summary>The clocks offered: the internal 8 MHz RC oscillator, and the same divided by 8 (CKDIV8 programmed, as
    /// the chip comes from the factory). A crystal would take PB0 and PB1, so none is offered.</summary>
    public static readonly IReadOnlyList<long> Clocks = [8_000_000, 1_000_000];

    /// <summary>D0 to D7: PA0 to PA7; D8, D9, and D10: PB2, PB1, and PB0.</summary>
    public static readonly IReadOnlyList<AvrHeaderPin> HeaderPins = Enumerable.Range(0, 8)
        .Select(bit => new AvrHeaderPin($"D{bit}", 'A', bit))
        .Concat([new AvrHeaderPin("D8", 'B', 2), new AvrHeaderPin("D9", 'B', 1), new AvrHeaderPin("D10", 'B', 0)])
        .ToArray();

    /// <summary>The header pin of each ADC input: ADCn is PAn, Dn.</summary>
    private static readonly IReadOnlyList<string?> AnalogChannelPins =
        Enumerable.Range(0, 8).Select(channel => (string?)$"D{channel}").ToArray();

    public override string Name => Chip.Name;

    /// <param name="chip"><see cref="AvrChipConfigs.Attiny84"/>, <see cref="AvrChipConfigs.Attiny44"/>, or
    /// <see cref="AvrChipConfigs.Attiny24"/>; null for the ATtiny84.</param>
    /// <param name="frequencyHz">The clock frequency: one of <see cref="Clocks"/>, or another.</param>
    public AttinyX4Chip(AvrChipConfig? chip = null, long frequencyHz = 8_000_000)
        : base(chip ?? AvrChipConfigs.Attiny84, frequencyHz, HeaderPins, false, null, null,
            analogChannelPins: AnalogChannelPins)
    {
    }

    /// <summary>The chip's name for a pin name of the simulator: PA0 for D0, PB2 for D8; other names are unchanged.</summary>
    public static string PortPinName(string name) =>
        HeaderPins.FirstOrDefault(header => name == header.Name) is { Name: not null } pin ? $"P{pin.Port}{pin.Bit}"
        : name;
}
