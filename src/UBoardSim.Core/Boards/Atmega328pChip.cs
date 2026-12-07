// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), "Pin Configurations"
// (28-pin PDIP) and "System Clock and Clock Options".

using UBoardSim.Core.Peripherals;

namespace UBoardSim.Core.Boards;

/// <summary>
/// An ATmega328P on its own, in the 28-pin DIP, for a circuit built around it: the same chip as the Uno's, with every
/// simulated peripheral. Its fuses choose its clock (<see cref="AvrClockSource"/>): a crystal or an external clock at
/// the frequency given, or the internal 8 MHz or 128 kHz oscillator. Its GPIO pins keep the Arduino core's names inside
/// the simulator (D0 to D7 are PD0 to PD7, D8 to D13 are PB0 to PB5, A0 to A5 are PC0 to PC5, and, as MiniCore numbers
/// them, D20 and D21 are PB6 and PB7; PC6 keeps its own name). <see cref="PortPinName"/> gives the chip's own names.
/// PB6 and PB7 are XTAL1 and XTAL2 when a crystal is selected (XTAL1 alone for an external clock), and PC6 is RESET
/// unless RSTDISBL is programmed. The crystal itself is not simulated, only its frequency. The chip has no pull-up
/// resistors on SDA and SCL, and no USB serial chip. The ATmega168PA, ATmega88PA, ATmega48PA, and the original
/// ATmega48, the same chip with less memory, are this class with their configurations.
/// </summary>
public sealed class Atmega328pChip : AvrBoard
{
    /// <summary>The clocks offered in a design without fuse settings: a 16 MHz crystal (the fuses Arduino's boot loader
    /// sets), the internal 8 MHz RC oscillator, and the same divided by 8, as the chip comes from the factory (CKDIV8
    /// programmed).</summary>
    public static readonly IReadOnlyList<long> Clocks = [16_000_000, 8_000_000, 1_000_000];

    /// <summary>The Uno's pins, and PB6 (D20), PB7 (D21), and PC6.</summary>
    public static readonly IReadOnlyList<AvrHeaderPin> HeaderPins =
    [
        .. ArduinoUno.HeaderPins, new AvrHeaderPin("D20", 'B', 6), new AvrHeaderPin("D21", 'B', 7),
        new AvrHeaderPin("PC6", 'C', 6),
    ];

    public override string Name => Chip.Name;

    /// <summary>ADC0 to ADC5 are A0 to A5 (PC0 to PC5).</summary>
    private static readonly IReadOnlyList<string?> AnalogChannelPins = ["A0", "A1", "A2", "A3", "A4", "A5"];

    /// <param name="frequencyHz">The frequency of the crystal or external clock, when the fuses select one.</param>
    /// <param name="chip"><see cref="AvrChipConfigs.Atmega328P"/> (null), <see cref="AvrChipConfigs.Atmega168"/>,
    /// <see cref="AvrChipConfigs.Atmega88"/>, <see cref="AvrChipConfigs.Atmega48"/>, or
    /// <see cref="AvrChipConfigs.Atmega48Original"/>.</param>
    /// <param name="fuses">The fuses; null for the chip's defaults (a crystal, as on the Uno).</param>
    public Atmega328pChip(long frequencyHz = 16_000_000, AvrChipConfig? chip = null, AvrFuses? fuses = null)
        : base(chip ?? AvrChipConfigs.Atmega328P, frequencyHz, HeaderPins, false, null, fuses,
            analogChannelPins: AnalogChannelPins)
    {
    }

    /// <summary>The DIP's pin name for a pin of the simulator: PD0 for D0, PB0 for D8, PC0 for A0, XTAL1 and XTAL2 for
    /// D20 and D21 (PB6 and PB7), and RESET for PC6.</summary>
    public static string PortPinName(string arduinoName)
    {
        var pin = HeaderPins.First(header => arduinoName == header.Name);
        return (pin.Port, pin.Bit) switch
        {
            ('B', 6) => "XTAL1",
            ('B', 7) => "XTAL2",
            ('C', 6) => "RESET",
            _ => $"P{pin.Port}{pin.Bit}",
        };
    }
}
