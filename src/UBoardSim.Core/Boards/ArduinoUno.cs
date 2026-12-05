// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A); Arduino Uno Rev3 pin
// mapping.

using UBoardSim.Core.Peripherals;

namespace UBoardSim.Core.Boards;

/// <summary>
/// An Arduino Uno R3: an ATmega328P at 16 MHz with all of its simulated peripherals connected, the Uno's pin
/// numbering, and a run loop. Parts connect through <see cref="UBoardSim.Components.IBoard"/>: the header pins D0 to
/// D13 and A0 to A5, the SPI bus (D11 MOSI, D12 MISO, D13 SCK), the I2C bus (A4 SDA, A5 SCL; the Uno has no pull-up
/// resistors on them, so a program enables the internal pull-ups, as the Wire library does), and the RESET line. The
/// program starts at address 0, or at the boot loader section with BOOTRST programmed; the Optiboot boot loader is not
/// included, but one loaded into the boot loader section runs and can program the flash with SPM.
/// </summary>
public sealed class ArduinoUno : AvrBoard
{
    public const long FrequencyHz = 16_000_000;
    public const int FlashBytes = 32 * 1024;
    public const int SramBytes = 2 * 1024;
    public const int EepromBytes = 1024;

    // Arduino analog pin numbers used as digital pins (A0 is digital pin 14).
    public const int A0 = 14, A1 = 15, A2 = 16, A3 = 17, A4 = 18, A5 = 19;

    /// <summary>The number of Arduino pins: D0 to D13 and A0 to A5.</summary>
    public const int PinCount = 20;

    /// <summary>
    /// The reset time-out after the supply rises past the power-on or brown-out threshold: 14 CK + 65 ms with the
    /// Uno's fuses (CKSEL3:0 = 1111, SUT1:0 = 11).
    /// </summary>
    public const long ResetTimeoutCycles = 14 + 65 * FrequencyHz / 1000;

    /// <summary>D0 to D7 are PD0 to PD7, D8 to D13 are PB0 to PB5, and A0 to A5 are PC0 to PC5: the pins of the
    /// Arduino core's standard variant, which the Nano and the Fio share.</summary>
    internal static readonly AvrHeaderPin[] HeaderPins = Enumerable.Range(0, PinCount)
        .Select(pin => pin switch
        {
            <= 7 => new AvrHeaderPin(PinName(pin), 'D', pin),
            <= 13 => new AvrHeaderPin(PinName(pin), 'B', pin - 8),
            _ => new AvrHeaderPin(PinName(pin), 'C', pin - A0),
        })
        .ToArray();

    public AvrIoPort PortB { get; }
    public AvrIoPort PortC { get; }
    public AvrIoPort PortD { get; }
    public AvrTimer Timer0 { get; }
    public AvrTimer Timer1 { get; }
    public AvrTimer Timer2 { get; }
    public AvrUsart Usart { get; }

    public override string Name => "Arduino Uno R3";

    /// <param name="eepromBackend">The EEPROM contents; null for a new, erased EEPROM.</param>
    /// <param name="fuses">The fuses and lock bits; null for <see cref="AvrFuses"/>'s defaults (the Uno's fuses).</param>
    /// <summary>
    /// The 100 nF capacitor on the Uno's AREF pin: time constants fitted to an Uno's ADC readings after changing the
    /// reference (tests/Sketches/HardwareProbe), within about 20 counts.
    /// </summary>
    public static readonly ArefCapacitor ArefCapacitor = new(DischargeSeconds: 3.3e-3, ChargeSeconds: 0.25e-3);

    public ArduinoUno(IEepromBackend? eepromBackend = null, AvrFuses? fuses = null)
        : base(AvrChipConfigs.Atmega328P, FrequencyHz, HeaderPins, false, eepromBackend, fuses)
    {
        PortB = Port('B');
        PortC = Port('C');
        PortD = Port('D');
        Adc!.ArefCapacitor = ArefCapacitor;
        Timer0 = Timers[0];
        Timer1 = Timers[1];
        Timer2 = Timers[2];
        Usart = Usarts[0];
    }

    /// <summary>The header name of Arduino pin <paramref name="pin"/>: "D0" to "D13", or "A0" to "A5" for 14 to 19.</summary>
    public static string PinName(int pin) => A0 <= pin ? $"A{pin - A0}" : $"D{pin}";
}
