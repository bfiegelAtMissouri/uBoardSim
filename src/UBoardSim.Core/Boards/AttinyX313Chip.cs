// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATtiny2313A/4313 datasheet (Atmel document 8246B), "Pin Configurations" (20-pin PDIP) and "System Clock
// and Clock Options".

namespace UBoardSim.Core.Boards;

/// <summary>
/// An ATtiny2313A or ATtiny4313 on its own, in the 20-pin DIP. Inside the simulator its GPIO pins are numbered in the
/// order of the DIP's pins 2 to 19, skipping GND (pin 10): D0 and D1 are PD0 (RXD) and PD1 (TXD), D2 and D3 are PA1
/// and PA0, D4 to D8 are PD2 to PD6, and D9 to D16 are PB0 to PB7 (<see cref="PortPinName"/> gives the chip's own
/// names). PA2 is RESET: the RSTDISBL fuse is unprogrammed, so it is not a GPIO pin. There is no ADC. The chip runs at
/// the frequency of its clock (<see cref="Clocks"/>); the oscillator itself is not simulated.
/// </summary>
public sealed class AttinyX313Chip : AvrBoard
{
    /// <summary>The clocks offered: the internal RC oscillator at 8 MHz and at 4 MHz, and 1 MHz (8 MHz with CKDIV8
    /// programmed, as the chip comes from the factory). A crystal would take PA0 and PA1, so none is offered.</summary>
    public static readonly IReadOnlyList<long> Clocks = [8_000_000, 4_000_000, 1_000_000];

    /// <summary>D0 to D16, in the order of the DIP's pins.</summary>
    public static readonly IReadOnlyList<AvrHeaderPin> HeaderPins = new (char Port, int Bit)[]
        {
            ('D', 0), ('D', 1), ('A', 1), ('A', 0), ('D', 2), ('D', 3), ('D', 4), ('D', 5), ('D', 6),
            ('B', 0), ('B', 1), ('B', 2), ('B', 3), ('B', 4), ('B', 5), ('B', 6), ('B', 7),
        }
        .Select((pin, index) => new AvrHeaderPin($"D{index}", pin.Port, pin.Bit)).ToArray();

    public override string Name => Chip.Name;

    /// <param name="chip"><see cref="AvrChipConfigs.Attiny2313"/> or <see cref="AvrChipConfigs.Attiny4313"/>; null for
    /// the ATtiny4313.</param>
    /// <param name="frequencyHz">The clock frequency: one of <see cref="Clocks"/>, or another.</param>
    public AttinyX313Chip(AvrChipConfig? chip = null, long frequencyHz = 8_000_000)
        : base(chip ?? AvrChipConfigs.Attiny4313, frequencyHz, HeaderPins, false, null, null, analogChannelPins: [])
    {
    }

    /// <summary>The chip's name for a pin name of the simulator: PD0 for D0, PB0 for D9; other names are unchanged.</summary>
    public static string PortPinName(string name) =>
        HeaderPins.FirstOrDefault(header => name == header.Name) is { Name: not null } pin ? $"P{pin.Port}{pin.Bit}"
        : name;
}
