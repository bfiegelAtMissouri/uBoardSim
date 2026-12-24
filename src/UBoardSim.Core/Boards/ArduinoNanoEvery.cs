// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Arduino's schematic of the Nano Every (NANOEveryV3.0) and its pinout; the board's entry in ArduinoCore-megaavr's
// boards.txt (nona4809) for the fuses.

using UBoardSim.Components;
using UBoardSim.Core.Peripherals;
using UBoardSim.Core.Peripherals.Xt;

namespace UBoardSim.Core.Boards;

/// <summary>
/// An Arduino Nano Every (ABX00028): an ATmega4809 at 5 V, whose oscillator runs at 16 MHz, with the Nano's two rows of 15 header
/// pins. A4 and A5 are each on two of the chip's pins, one for the ADC and one for the TWI. An LED behind 330 Ω is on D13
/// (LED_BUILTIN), lit while it is high. The board's USB chip (an ATSAMD11 running Arduino's program, not simulated) connects
/// the computer to USART3, on two pins of the chip that are not on the header; Serial1 is on D0 and D1.
/// </summary>
public sealed class ArduinoNanoEvery
{
    public const string BoardName = "Arduino Nano Every";

    /// <summary>The resistor in series with LED_BUILTIN.</summary>
    public const double LedOhms = 330;

    /// <summary>The header's pins that are on the chip, with the chip's pins on each.</summary>
    private static readonly (string Name, string[] ChipPins)[] HeaderPins =
    [
        ("D0", ["PC5"]), ("D1", ["PC4"]), ("D2", ["PA0"]), ("D3", ["PF5"]), ("D4", ["PC6"]), ("D5", ["PB2"]), ("D6", ["PF4"]),
        ("D7", ["PA1"]), ("D8", ["PE3"]), ("D9", ["PB0"]), ("D10", ["PB1"]), ("D11", ["PE0"]), ("D12", ["PE1"]), ("D13", ["PE2"]),
        ("A0", ["PD3"]), ("A1", ["PD2"]), ("A2", ["PD1"]), ("A3", ["PD0"]), ("A4", ["PF2", "PA2"]), ("A5", ["PF3", "PA3"]),
        ("A6", ["PD4"]), ("A7", ["PD5"]), ("AREF", ["PD7"]),
    ];

    /// <summary>The names of <see cref="Pins"/>.</summary>
    public static IReadOnlyList<string> PinNames { get; } = [.. HeaderPins.Select(pin => pin.Name)];

    /// <summary>The fuses Arduino's core programs with the boot loader: the 16 MHz oscillator, the RESET pin, an EEPROM that a chip
    /// erase keeps, and all of the flash for the program.</summary>
    public static XtFuses DefaultFuses { get; } = new() { Osccfg = 0x01, Syscfg0 = 0xC9, Bootend = 0x00 };

    private readonly Dictionary<string, XtBoardPin> pins;
    private bool resetHeldLow;

    /// <param name="eeprom">The EEPROM's contents; null for an erased one.</param>
    /// <param name="fuses">The fuses; null for <see cref="DefaultFuses"/>.</param>
    public ArduinoNanoEvery(IEepromBackend? eeprom = null, XtFuses? fuses = null)
    {
        Chip = new Atmega4809(fuses ?? DefaultFuses, eeprom);
        pins = HeaderPins.ToDictionary(pin => pin.Name, pin => new XtBoardPin(pin.Name, [.. pin.ChipPins.Select(Chip.Pin)]));
        UsbTx = new XtBoardPin("USB TX", Chip.Pin("PB4"));
        UsbRx = new XtBoardPin("USB RX", Chip.Pin("PB5"));
        UsbRx.Apply(true); // the line's pull-up resistor
    }

    public Atmega4809 Chip { get; }

    /// <summary>The header's pins by name: D0 to D13, A0 to A7, and AREF.</summary>
    public IReadOnlyDictionary<string, XtBoardPin> Pins => pins;

    /// <summary>The lines between the chip and the board's USB chip: the chip sends on the first and receives on the second.</summary>
    public XtBoardPin UsbTx { get; }

    /// <inheritdoc cref="UsbTx"/>
    public XtBoardPin UsbRx { get; }

    /// <summary>The line of the RESET button: low while the button is pressed.</summary>
    public DigitalSignal ResetLine { get; } = new(true);

    /// <summary>Presses the RESET button and lets it go.</summary>
    public void PressReset()
    {
        ResetLine.Drive(false);
        UpdateResetPin();
        ResetLine.Drive(true);
        UpdateResetPin();
    }

    /// <summary>Holds the RESET button down (true), or lets it go.</summary>
    public void HoldResetButton(bool down)
    {
        ResetLine.Drive(!down);
        UpdateResetPin();
    }

    /// <summary>Holds the RESET header pin low (true) from outside, or lets it go.</summary>
    public void HoldReset(bool low)
    {
        resetHeldLow = low;
        UpdateResetPin();
    }

    private void UpdateResetPin() => Chip.HoldResetPin(resetHeldLow || !ResetLine.Level);
}
