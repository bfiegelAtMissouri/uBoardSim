// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATtiny24A/44A/84A datasheet (Atmel document 8183F), sections "Register Summary", "Interrupts" (the reset
// and interrupt vectors), "External Interrupts", "Power Management and Sleep Modes", "8-bit Timer/Counter0 with PWM",
// "16-bit Timer/Counter1", "Analog Comparator", "Analog to Digital Converter", and "EEPROM Data Memory".

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals;

/// <summary>
/// The peripherals of the ATtiny24, ATtiny44, and ATtiny84 (and their A versions), which differ only in their memory
/// sizes: port A (PA0 to PA7) and port B (PB0 to PB3), Timer/Counter0 (8-bit) and Timer/Counter1 (16-bit, with input
/// capture), the ADC with eight inputs, the analog comparator, the EEPROM, the watchdog, power management, and MCUCR.
/// Each interrupt vector is one word, so vector number n is at word address n - 1. The universal serial interface is
/// <see cref="AvrUsi"/>.
/// </summary>
public static class AttinyX4Configs
{
    private const int GIMSK = 0x5B, GIFR = 0x5A, MCUCR = 0x55, PRR = 0x20;
    private const int ACSR = 0x28, ADMUX = 0x27, ADCSRA = 0x26, ADCSRB = 0x23;
    private const int TIFR0 = 0x58, TIFR1 = 0x2B;

    /// <summary>INT0 on PB2: GIMSK and GIFR bit 6, sense control ISC01:00 in MCUCR.</summary>
    public static readonly AvrExternalInterrupt INT0 = new()
    {
        EICR = MCUCR, EIMSK = GIMSK, EIFR = GIFR, Index = 6, IscOffset = 0, Interrupt = 1,
    };

    /// <summary>PCINT0 to PCINT7 on PA0 to PA7: GIMSK and GIFR bit 4 (PCIE0 and PCIF0), and PCMSK0.</summary>
    public static readonly AvrPinChangeInterrupt PCINT0 = new()
    {
        PCIE = 4, PCICR = GIMSK, PCIFR = GIFR, PCMSK = 0x32, PinChangeInterrupt = 2, Mask = 0xFF, Offset = 0,
    };

    /// <summary>PCINT8 to PCINT11 on PB0 to PB3: GIMSK and GIFR bit 5 (PCIE1 and PCIF1), and PCMSK1.</summary>
    public static readonly AvrPinChangeInterrupt PCINT1 = new()
    {
        PCIE = 5, PCICR = GIMSK, PCIFR = GIFR, PCMSK = 0x40, PinChangeInterrupt = 3, Mask = 0x0F, Offset = 0,
    };

    public static readonly AvrPortConfig PortA = new()
    {
        PIN = 0x39, DDR = 0x3A, PORT = 0x3B, PinChange = PCINT0, ExternalInterrupts = [],
    };

    public static readonly AvrPortConfig PortB = new()
    {
        PIN = 0x36, DDR = 0x37, PORT = 0x38, PinChange = PCINT1, ExternalInterrupts = [null, null, INT0],
        ImplementedPins = 0x0F,
    };

    private static readonly int[] Timer01Dividers = [0, 1, 8, 64, 256, 1024, 0, 0];

    /// <summary>Timer/Counter0 (8-bit), with the ATmega328P's bits. OC0A is PB2, OC0B is PA7, and T0 is PA3.</summary>
    public static readonly AvrTimerConfig Timer0 = new()
    {
        Domain = ClockDomain.Timer0,
        Bits = 8,
        CaptureInterrupt = 0,
        CompAInterrupt = 9,
        CompBInterrupt = 10,
        OvfInterrupt = 11,
        TIFR = TIFR0,
        OCRA = 0x56,
        OCRB = 0x5C,
        TCNT = 0x52,
        TCCRA = 0x50,
        TCCRB = 0x53,
        TIMSK = 0x59,
        Dividers = Timer01Dividers,
        CompPortA = PortB.PORT,
        CompPinA = 2,
        CompPortB = PortA.PORT,
        CompPinB = 7,
        ExternalClockPort = PortA.PORT,
        ExternalClockPin = 3,
    };

    /// <summary>Timer/Counter1 (16-bit), with the ATmega328P's bits and modes. OC1A is PA6, OC1B is PA5, T1 is PA4,
    /// and the input capture pin ICP1 is PA7.</summary>
    public static readonly AvrTimerConfig Timer1 = new()
    {
        Domain = ClockDomain.Timer1,
        Bits = 16,
        CaptureInterrupt = 5,
        CompAInterrupt = 6,
        CompBInterrupt = 7,
        OvfInterrupt = 8,
        TIFR = TIFR1,
        OCRA = 0x4A,
        OCRB = 0x48,
        ICR = 0x44,
        TCNT = 0x4C,
        TCCRA = 0x4F,
        TCCRB = 0x4E,
        TCCRC = 0x42,
        TIMSK = 0x2C,
        Dividers = Timer01Dividers,
        CompPortA = PortA.PORT,
        CompPinA = 6,
        CompPortB = PortA.PORT,
        CompPinB = 5,
        ExternalClockPort = PortA.PORT,
        ExternalClockPin = 4,
        ICF = 0x20,
        ICIE = 0x20,
        CapturePort = PortA.PORT,
        CapturePin = 7,
    };

    /// <summary>
    /// The ADC: ADC0 to ADC7 are PA0 to PA7, and DIDR0 bit n disables PAn's digital input. MUX5:0 selects the
    /// single-ended inputs, the differential pairs with gains of 1 and 20 (MUX5 set reverses a pair), 0 V, the 1.1 V
    /// bandgap, and the temperature sensor (ADC8). REFS1:0 selects VCC, AREF (PA0), or 1.1 V. ADLAR is in ADCSRB.
    /// </summary>
    public static readonly AvrAdcConfig Adc = new()
    {
        ADMUX = ADMUX,
        ADCSRA = ADCSRA,
        ADCSRB = ADCSRB,
        ADCL = 0x24,
        ADCH = 0x25,
        DIDR0 = 0x21,
        DigitalInputPort = PortA.PORT,
        DigitalInputPins = 8,
        AdcInterrupt = 13,
        NumChannels = 8,
        MuxInputMask = 0x3F,
        AdmuxMuxMask = 0x3F,
        AdlarRegister = ADCSRB,
        AdlarMask = 0x10,
        MuxChannels = MuxChannels(),
        // REFS1:0 (datasheet "Voltage Reference Selections for ADC")
        AdcReferences = [AdcReference.Avcc, AdcReference.Aref, AdcReference.Internal1V1, AdcReference.Reserved],
        HasBipolarSelect = true,
        // Typically 300 LSB at +25 °C with the 1.1 V reference (datasheet "Temperature Measurement").
        TemperatureSensorVolts = 300 * 1.1 / 1024,
        // ADTS2:0 (datasheet "ADC Auto Trigger Source Selections")
        AutoTriggerSources =
        [
            (0, 0), // free running mode
            (ACSR, 0x10), // analog comparator: ACSR.ACI
            (GIFR, 0x40), // external interrupt request 0: GIFR.INTF0
            (TIFR0, 0x02), // Timer/Counter0 compare match A: TIFR0.OCF0A
            (TIFR0, 0x01), // Timer/Counter0 overflow: TIFR0.TOV0
            (TIFR1, 0x04), // Timer/Counter1 compare match B: TIFR1.OCF1B
            (TIFR1, 0x01), // Timer/Counter1 overflow: TIFR1.TOV1
            (TIFR1, 0x20), // Timer/Counter1 capture event: TIFR1.ICF1
        ],
    };

    /// <summary>
    /// The MUX5:0 inputs (datasheet "Single-Ended Input channel Selections" and "Differential Input channel
    /// Selections"). Each differential pair is at an even value with gain 1 and the next value with gain 20; with MUX5
    /// set, the pair at the same position reversed.
    /// </summary>
    private static Dictionary<int, AdcMuxInput> MuxChannels()
    {
        var channels = new Dictionary<int, AdcMuxInput>();
        for (int channel = 0; 8 > channel; ++channel)
        {
            channels[channel] = new AdcSingleEndedInput(channel);
        }
        (int Positive, int Negative)[] pairs =
            [(0, 1), (0, 3), (1, 2), (1, 3), (2, 3), (3, 4), (3, 5), (3, 6), (3, 7), (4, 5), (5, 6), (6, 7)];
        for (int index = 0; pairs.Length > index; ++index)
        {
            var (positive, negative) = pairs[index];
            int code = 0x08 + 2 * index;
            channels[code] = new AdcDifferentialInput(positive, negative, 1);
            channels[code + 1] = new AdcDifferentialInput(positive, negative, 20);
            channels[0x20 | code] = new AdcDifferentialInput(negative, positive, 1);
            channels[0x20 | (code + 1)] = new AdcDifferentialInput(negative, positive, 20);
        }
        channels[0x20] = new AdcConstantInput(0);
        channels[0x21] = new AdcConstantInput(1.1);
        channels[0x22] = new AdcTemperatureInput();
        // The offset calibration inputs: a pin against itself.
        channels[0x23] = new AdcDifferentialInput(0, 0, 20);
        channels[0x24] = new AdcDifferentialInput(3, 3, 1);
        channels[0x25] = new AdcDifferentialInput(3, 3, 20);
        channels[0x26] = new AdcDifferentialInput(7, 7, 1);
        channels[0x27] = new AdcDifferentialInput(7, 7, 20);
        return channels;
    }

    /// <summary>The analog comparator: AIN0 is PA1 and AIN1 is PA2; with ACME, MUX2:0 selects ADC0 to ADC7 as the
    /// negative input. ACIC connects the output to Timer/Counter1's input capture.</summary>
    public static readonly AvrAnalogComparatorConfig Comparator = new()
    {
        ACSR = ACSR,
        ADCSRA = ADCSRA,
        ADCSRB = ADCSRB,
        ADMUX = ADMUX,
        DIDR1 = 0,
        ComparatorInterrupt = 12,
        Ain0Port = PortA.PORT,
        Ain0Pin = 1,
        Ain1Port = PortA.PORT,
        Ain1Pin = 2,
    };

    /// <summary>The EEPROM of <paramref name="size"/> bytes (128, 256, or 512), at the ATtiny25/45/85's addresses.</summary>
    public static AvrEepromConfig Eeprom(int size) => AttinyX5Configs.Eeprom(size) with { EepromReadyInterrupt = 14 };

    /// <summary>The watchdog: WDTCSR at the ATtiny25/45/85's WDTCR address.</summary>
    public static readonly AvrWatchdogConfig Watchdog = new() { WatchdogInterrupt = 4, MCUSR = 0x54, WDTCSR = 0x41, HasSafetyLevel1 = true };

    /// <summary>
    /// The sleep modes, in MCUCR (SE, SM1:0: idle, ADC noise reduction, power-down, standby), and PRR. The wake-up from
    /// power-down takes 6 CK with the internal RC oscillator's default start-up time (SUT1:0 = 10).
    /// </summary>
    public static readonly AvrPowerManagementConfig PowerManagement = AttinyX5Configs.PowerManagement with
    {
        SleepModes =
        [
            AvrPowerManagement.Idle, AvrPowerManagement.AdcNoiseReduction, AvrPowerManagement.PowerDown,
            AvrPowerManagement.Standby,
        ],
        PowerReductionRegisters = [PRR],
        PowerReductionBits =
        [
            (PRR, 3, ClockDomain.Timer1), (PRR, 2, ClockDomain.Timer0), (PRR, 1, ClockDomain.Usi),
            (PRR, 0, ClockDomain.Adc),
        ],
    };

    /// <summary>The USI: DI/SDA is PA6, DO PA5, and USCK/SCL PA4.</summary>
    public static readonly AvrUsiConfig Usi = new()
    {
        USICR = 0x2D, USISR = 0x2E, USIDR = 0x2F, USIBR = 0x30, StartInterrupt = 15, OverflowInterrupt = 16,
        Port = PortA.PORT, DiPin = 6, DoPin = 5, UsckPin = 4,
    };
}
