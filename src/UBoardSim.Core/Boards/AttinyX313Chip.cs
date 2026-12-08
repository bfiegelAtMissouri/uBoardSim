// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATtiny2313A/4313 datasheet (Atmel document 8246B), "Pin Configurations" (20-pin PDIP) and "System Clock
// and Clock Options".

using UBoardSim.Core.Peripherals;

namespace UBoardSim.Core.Boards;

/// <summary>
/// An ATtiny2313A or ATtiny4313 on its own, in the 20-pin DIP. Inside the simulator its GPIO pins are numbered in the
/// order of the DIP's pins 2 to 19, skipping GND (pin 10): D0 and D1 are PD0 (RXD) and PD1 (TXD), D2 and D3 are PA1
/// and PA0, D4 to D8 are PD2 to PD6, and D9 to D16 are PB0 to PB7 (<see cref="PortPinName"/> gives the chip's own
/// names). PA2 (D17) is RESET: with the RSTDISBL fuse unprogrammed (the default), it is not a GPIO pin, and DDA2,
/// PORTA2, and PINA2 read 0; with RSTDISBL programmed, it is a port pin. There is no ADC. The fuses choose
/// the clock source (<see cref="AvrClockSource.AttinyX313"/>); a crystal or an external clock runs at the frequency
/// given. The oscillators themselves are not simulated.
/// </summary>
public sealed class AttinyX313Chip : AvrBoard
{
    /// <summary>The clocks of a design without fuse settings: the internal RC oscillator at 8 MHz and at 4 MHz, and
    /// 1 MHz (8 MHz with CKDIV8 programmed, as the chip comes from the factory).</summary>
    public static readonly IReadOnlyList<long> Clocks = [8_000_000, 4_000_000, 1_000_000];

    /// <summary>D0 to D16, in the order of the DIP's pins, and D17, PA2 (RESET unless RSTDISBL is programmed).</summary>
    public static readonly IReadOnlyList<AvrHeaderPin> HeaderPins = new (char Port, int Bit)[]
        {
            ('D', 0), ('D', 1), ('A', 1), ('A', 0), ('D', 2), ('D', 3), ('D', 4), ('D', 5), ('D', 6),
            ('B', 0), ('B', 1), ('B', 2), ('B', 3), ('B', 4), ('B', 5), ('B', 6), ('B', 7), ('A', 2),
        }
        .Select((pin, index) => new AvrHeaderPin($"D{index}", pin.Port, pin.Bit)).ToArray();

    public override string Name => Chip.Name;

    /// <param name="chip"><see cref="AvrChipConfigs.Attiny2313"/> or <see cref="AvrChipConfigs.Attiny4313"/>; null for
    /// the ATtiny4313.</param>
    /// <param name="frequencyHz">The frequency of a crystal or an external clock. Without <paramref name="fuses"/>, the
    /// clock: one of <see cref="Clocks"/> selects the matching fuses (<see cref="LowFuse"/>).</param>
    /// <param name="fuses">The fuses; null for the chip's default fuses with the low fuse of
    /// <paramref name="frequencyHz"/>.</param>
    public AttinyX313Chip(AvrChipConfig? chip = null, long frequencyHz = 8_000_000, AvrFuses? fuses = null)
        : base(chip ?? AvrChipConfigs.Attiny4313, frequencyHz, HeaderPins, false, null,
            fuses ?? (chip ?? AvrChipConfigs.Attiny4313).DefaultFuses with { Low = LowFuse(frequencyHz) },
            analogChannelPins: [])
    {
    }

    /// <summary>The low fuse that runs the chip at <paramref name="frequencyHz"/>: 0xE4 for the internal 8 MHz RC
    /// oscillator, 0xE2 for the 4 MHz one, 0x64 for 8 MHz divided by 8, and 0xFF (a crystal) for any other
    /// frequency.</summary>
    public static byte LowFuse(long frequencyHz) => frequencyHz switch
    {
        8_000_000 => 0xE4,
        4_000_000 => 0xE2,
        1_000_000 => 0x64,
        _ => 0xFF,
    };

    /// <summary>The chip's name for a pin name of the simulator: PD0 for D0, PB0 for D9, RESET for D17 (PA2); other
    /// names are unchanged.</summary>
    public static string PortPinName(string name) => "D17" == name ? "RESET"
        : HeaderPins.FirstOrDefault(header => name == header.Name) is { Name: not null } pin ? $"P{pin.Port}{pin.Bit}"
        : name;
}
