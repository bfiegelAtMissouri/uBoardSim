// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), "Pin Configurations"
// (28-pin PDIP) and "System Clock and Clock Options".

namespace UBoardSim.Core.Boards;

/// <summary>
/// An ATmega328P on its own, in the 28-pin DIP, for a circuit built around it: the same chip as the Uno's, with every
/// simulated peripheral, at the clock frequency its oscillator gives (<see cref="Clocks"/>). Its GPIO pins keep the
/// Arduino core's names inside the simulator (D0 to D7 are PD0 to PD7, D8 to D13 are PB0 to PB5, and A0 to A5 are PC0
/// to PC5; <see cref="PortPinName"/> gives the chip's own names). XTAL1 and XTAL2 (PB6 and PB7) are the oscillator's,
/// not GPIO: the crystal or the internal RC oscillator is not simulated, only the frequency. The chip has no pull-up
/// resistors on SDA and SCL, and no USB serial chip. The ATmega168PA, ATmega88PA, and ATmega48PA, the same chip with
/// less memory, are this class with their configurations.
/// </summary>
public sealed class Atmega328pChip : AvrBoard
{
    /// <summary>The clocks offered: a 16 MHz crystal (the fuses Arduino's boot loader sets), the internal 8 MHz RC
    /// oscillator, and the same divided by 8, as the chip comes from the factory (CKDIV8 programmed).</summary>
    public static readonly IReadOnlyList<long> Clocks = [16_000_000, 8_000_000, 1_000_000];

    public override string Name => Chip.Name;

    /// <param name="frequencyHz">The clock frequency: one of <see cref="Clocks"/>, or another.</param>
    /// <param name="chip"><see cref="AvrChipConfigs.Atmega328P"/> (null), <see cref="AvrChipConfigs.Atmega168"/>,
    /// <see cref="AvrChipConfigs.Atmega88"/>, or <see cref="AvrChipConfigs.Atmega48"/>.</param>
    public Atmega328pChip(long frequencyHz = 16_000_000, AvrChipConfig? chip = null)
        : base(chip ?? AvrChipConfigs.Atmega328P, frequencyHz, ArduinoUno.HeaderPins, false, null, null)
    {
    }

    /// <summary>The chip's name for an Arduino pin name: PD0 for D0, PB0 for D8, PC0 for A0.</summary>
    public static string PortPinName(string arduinoName)
    {
        var pin = ArduinoUno.HeaderPins.First(header => arduinoName == header.Name);
        return $"P{pin.Port}{pin.Bit}";
    }
}
