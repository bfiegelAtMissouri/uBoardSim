// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A); Arduino Fio pin
// mapping (ArduinoCore-avr variants/eightanaloginputs, which includes the standard variant) and boards.txt; the
// Arduino Fio product page (3.3 V, 8 MHz, an on-board resonator).

using UBoardSim.Core.Peripherals;

namespace UBoardSim.Core.Boards;

/// <summary>
/// An Arduino Fio: an ATmega328P at 8 MHz and 3.3 V, with the Uno's pins (D0 to D13 and A0 to A5) and two more analog
/// inputs, A6 and A7 (ADC6 and ADC7), which are analog inputs only. The I2C bus is A4 (SDA) and A5 (SCL); the
/// simulator gives it no pull-up resistors (set <see cref="AvrBoard.I2cBus"/>'s PullUpResistors for a module with
/// them). The fuses are the Fio's (low 0xFF, high 0xDA, extended 0xFD: BOD at 2.7 V and a 1024-word boot loader
/// section) except that BOOTRST is unprogrammed (high 0xDB), so the program starts at address 0; the boot loader is
/// not included. The XBee socket, the battery charger, and the FTDI header are not simulated: USART0 on D0 and D1 is
/// the serial connection.
/// </summary>
public sealed class ArduinoFio : AvrBoard
{
    public const long FrequencyHz = 8_000_000;

    // Arduino analog pin numbers (A0 is digital pin 14; A6 and A7 are analog inputs only).
    public const int A0 = 14, A1 = 15, A2 = 16, A3 = 17, A4 = 18, A5 = 19, A6 = 20, A7 = 21;

    /// <summary>The number of Arduino digital pins: D0 to D13 and A0 to A5.</summary>
    public const int PinCount = 20;

    /// <summary>The reset time-out: 14 CK + 65 ms with the Fio's fuses (CKSEL3:0 = 1111, SUT1:0 = 11).</summary>
    public const long ResetTimeoutCycles = 14 + 65 * FrequencyHz / 1000;

    /// <summary>The Nano's fuses, with BOOTRST unprogrammed.</summary>
    public static AvrFuses DefaultFuses => new() { Low = 0xFF, High = 0xDB, Extended = 0xFD };

    public AvrIoPort PortB { get; }
    public AvrIoPort PortC { get; }
    public AvrIoPort PortD { get; }
    public AvrTimer Timer0 { get; }
    public AvrTimer Timer1 { get; }
    public AvrTimer Timer2 { get; }
    public AvrUsart Usart { get; }

    public override string Name => "Arduino Fio";

    /// <param name="eepromBackend">The EEPROM contents; null for a new, erased EEPROM.</param>
    /// <param name="fuses">The fuses and lock bits; null for <see cref="DefaultFuses"/>.</param>
    public ArduinoFio(IEepromBackend? eepromBackend = null, AvrFuses? fuses = null)
        : base(AvrChipConfigs.Atmega328P, FrequencyHz, ArduinoUno.HeaderPins, false, eepromBackend,
            fuses ?? DefaultFuses, 3.3, 2)
    {
        PortB = Port('B');
        PortC = Port('C');
        PortD = Port('D');
        Timer0 = Timers[0];
        Timer1 = Timers[1];
        Timer2 = Timers[2];
        Usart = Usarts[0];
    }
}
