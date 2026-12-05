// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega640/1280/1281/2560/2561 datasheet (Atmel document 2549Q); Arduino Mega 2560 Rev3 pin mapping
// (ArduinoCore-avr variants/mega/pins_arduino.h).

using UBoardSim.Core.Peripherals;

namespace UBoardSim.Core.Boards;

/// <summary>
/// An Arduino Mega 2560 R3: an ATmega2560 at 16 MHz with all of its simulated peripherals connected, the Mega's pin
/// numbering, and a run loop. Parts connect through <see cref="UBoardSim.Components.IBoard"/>: the header pins D0 to
/// D53 and A0 to A15, the SPI bus (D50 MISO, D51 MOSI, D52 SCK, D53 SS), the I2C bus (D20 SDA, D21 SCL, with the
/// board's 10 kΩ pull-up resistors), and the RESET line. Serial is USART0 on D0 and D1; Serial1, Serial2, and
/// Serial3 are USART1 to USART3 on D19 and D18, D17 and D16, and D15 and D14. The program starts at address 0, or at
/// the boot loader section with BOOTRST programmed (the Mega's high fuse, 0xD8): the STK500v2 boot loader is not
/// included, but it runs when it is loaded there. The USB interface chip (an ATmega16U2) is not simulated: USART0 is
/// the serial connection to the computer.
/// </summary>
public sealed class ArduinoMega2560 : AvrBoard
{
    public const long FrequencyHz = 16_000_000;
    public const int FlashBytes = 256 * 1024;
    public const int SramBytes = 8 * 1024;
    public const int EepromBytes = 4096;

    /// <summary>The Arduino pin number of A0 (54); A1 to A15 follow it.</summary>
    public const int A0 = 54;

    /// <summary>The number of Arduino pins: D0 to D53 and A0 to A15.</summary>
    public const int PinCount = 70;

    /// <summary>
    /// The reset time-out after the supply rises past the power-on or brown-out threshold: 14 CK + 65 ms with the
    /// Mega's fuses (CKSEL3:0 = 1111, SUT1:0 = 11).
    /// </summary>
    public const long ResetTimeoutCycles = 14 + 65 * FrequencyHz / 1000;

    /// <summary>The port and bit of each Arduino pin, D0 to D53, then A0 to A15 (pins_arduino.h for the mega variant).</summary>
    private static readonly (char Port, int Bit)[] PinMap =
    [
        ('E', 0), ('E', 1), ('E', 4), ('E', 5), ('G', 5), ('E', 3), ('H', 3), ('H', 4), // D0 to D7
        ('H', 5), ('H', 6), ('B', 4), ('B', 5), ('B', 6), ('B', 7), ('J', 1), ('J', 0), // D8 to D15
        ('H', 1), ('H', 0), ('D', 3), ('D', 2), ('D', 1), ('D', 0), ('A', 0), ('A', 1), // D16 to D23
        ('A', 2), ('A', 3), ('A', 4), ('A', 5), ('A', 6), ('A', 7), ('C', 7), ('C', 6), // D24 to D31
        ('C', 5), ('C', 4), ('C', 3), ('C', 2), ('C', 1), ('C', 0), ('D', 7), ('G', 2), // D32 to D39
        ('G', 1), ('G', 0), ('L', 7), ('L', 6), ('L', 5), ('L', 4), ('L', 3), ('L', 2), // D40 to D47
        ('L', 1), ('L', 0), ('B', 3), ('B', 2), ('B', 1), ('B', 0), // D48 to D53
        ('F', 0), ('F', 1), ('F', 2), ('F', 3), ('F', 4), ('F', 5), ('F', 6), ('F', 7), // A0 to A7
        ('K', 0), ('K', 1), ('K', 2), ('K', 3), ('K', 4), ('K', 5), ('K', 6), ('K', 7), // A8 to A15
    ];

    private static readonly AvrHeaderPin[] HeaderPins = PinMap
        .Select((pin, number) => new AvrHeaderPin(PinName(number), pin.Port, pin.Bit))
        .ToArray();

    public AvrIoPort PortA { get; }
    public AvrIoPort PortB { get; }
    public AvrIoPort PortC { get; }
    public AvrIoPort PortD { get; }
    public AvrIoPort PortE { get; }
    public AvrIoPort PortF { get; }
    public AvrIoPort PortG { get; }
    public AvrIoPort PortH { get; }
    public AvrIoPort PortJ { get; }
    public AvrIoPort PortK { get; }
    public AvrIoPort PortL { get; }
    public AvrTimer Timer0 { get; }
    public AvrTimer Timer1 { get; }
    public AvrTimer Timer2 { get; }
    public AvrTimer Timer3 { get; }
    public AvrTimer Timer4 { get; }
    public AvrTimer Timer5 { get; }

    /// <summary>USART0, the Arduino core's Serial (D0 RX, D1 TX).</summary>
    public AvrUsart Usart0 { get; }

    /// <summary>USART1, Serial1 (D19 RX, D18 TX).</summary>
    public AvrUsart Usart1 { get; }

    /// <summary>USART2, Serial2 (D17 RX, D16 TX).</summary>
    public AvrUsart Usart2 { get; }

    /// <summary>USART3, Serial3 (D15 RX, D14 TX).</summary>
    public AvrUsart Usart3 { get; }

    public override string Name => "Arduino Mega 2560 R3";

    /// <param name="eepromBackend">The EEPROM contents; null for a new, erased EEPROM.</param>
    /// <param name="fuses">The fuses and lock bits; null for <see cref="AvrFuses.Atmega2560"/> (the Mega's fuses).</param>
    /// <summary>
    /// The 100 nF capacitor on the Mega's AREF pin: time constants fitted to a Mega's ADC readings after changing the
    /// reference (tests/Sketches/HardwareProbe), within about 20 counts.
    /// </summary>
    public static readonly ArefCapacitor ArefCapacitor = new(DischargeSeconds: 2.8e-3, ChargeSeconds: 0.24e-3);

    public ArduinoMega2560(IEepromBackend? eepromBackend = null, AvrFuses? fuses = null)
        : base(AvrChipConfigs.Atmega2560, FrequencyHz, HeaderPins, true, eepromBackend, fuses)
    {
        Adc!.ArefCapacitor = ArefCapacitor;
        PortA = Port('A');
        PortB = Port('B');
        PortC = Port('C');
        PortD = Port('D');
        PortE = Port('E');
        PortF = Port('F');
        PortG = Port('G');
        PortH = Port('H');
        PortJ = Port('J');
        PortK = Port('K');
        PortL = Port('L');
        Timer0 = Timers[0];
        Timer1 = Timers[1];
        Timer2 = Timers[2];
        Timer3 = Timers[3];
        Timer4 = Timers[4];
        Timer5 = Timers[5];
        Usart0 = Usarts[0];
        Usart1 = Usarts[1];
        Usart2 = Usarts[2];
        Usart3 = Usarts[3];
    }

    /// <summary>The header name of Arduino pin <paramref name="pin"/>: "D0" to "D53", or "A0" to "A15" for 54 to 69.</summary>
    public static string PinName(int pin) => A0 <= pin ? $"A{pin - A0}" : $"D{pin}";
}
