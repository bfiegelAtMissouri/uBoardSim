// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATtiny25/45/85 datasheet (Atmel document 2586Q), sections "Register Summary", "Interrupts" (Table 9-1,
// Reset and Interrupt Vectors), "External Interrupts", "Power Management and Sleep Modes", "8-bit Timer/Counter0 with
// PWM", "Analog Comparator", "Analog to Digital Converter", and "EEPROM Data Memory".

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals;

/// <summary>
/// The peripherals of the ATtiny25, ATtiny45, and ATtiny85, which differ only in their memory sizes: port B (PB0 to
/// PB5), Timer/Counter0, the ADC with four inputs, the analog comparator, the EEPROM, the watchdog, power management,
/// and MCUCR. Each interrupt vector is one word, so vector number n is at word address n - 1. Timer/Counter1 is
/// <see cref="AvrTinyTimer1"/>; the universal serial interface is <see cref="AvrUsi"/>.
/// </summary>
public static class AttinyX5Configs
{
    private const int GIMSK = 0x5B, GIFR = 0x5A, MCUCR = 0x55, TIMSK = 0x59, TIFR = 0x58, PRR = 0x40;
    private const int ACSR = 0x28, ADMUX = 0x27, ADCSRA = 0x26, ADCSRB = 0x23;

    /// <summary>INT0 on PB2: GIMSK and GIFR bit 6, sense control ISC01:00 in MCUCR.</summary>
    public static readonly AvrExternalInterrupt INT0 = new()
    {
        EICR = MCUCR, EIMSK = GIMSK, EIFR = GIFR, Index = 6, IscOffset = 0, Interrupt = 1,
    };

    /// <summary>PCINT0 to PCINT5 on PB0 to PB5: GIMSK and GIFR bit 5 (PCIE and PCIF), and PCMSK.</summary>
    public static readonly AvrPinChangeInterrupt PCINT = new()
    {
        PCIE = 5, PCICR = GIMSK, PCIFR = GIFR, PCMSK = 0x35, PinChangeInterrupt = 2, Mask = 0x3F, Offset = 0,
    };

    public static readonly AvrPortConfig PortB = new()
    {
        PIN = 0x36, DDR = 0x37, PORT = 0x38, PinChange = PCINT, ExternalInterrupts = [null, null, INT0],
        ImplementedPins = 0x3F,
    };

    /// <summary>
    /// Timer/Counter0 (8-bit), the same as the ATmega328P's but for its addresses, its vectors, and its TIMSK and TIFR
    /// bits, which it shares with Timer/Counter1. OC0A is PB0, OC0B is PB1, and the external clock T0 is PB2.
    /// </summary>
    public static readonly AvrTimerConfig Timer0 = new()
    {
        Domain = ClockDomain.Timer0,
        Bits = 8,
        CaptureInterrupt = 0,
        CompAInterrupt = 10,
        CompBInterrupt = 11,
        OvfInterrupt = 5,
        TIFR = TIFR,
        OCRA = 0x49,
        OCRB = 0x48,
        TCNT = 0x52,
        TCCRA = 0x4A,
        TCCRB = 0x53,
        TIMSK = TIMSK,
        TOV = 0x02,
        OCFA = 0x10,
        OCFB = 0x08,
        TOIE = 0x02,
        OCIEA = 0x10,
        OCIEB = 0x08,
        SharedInterruptRegisters = true,
        Dividers = [0, 1, 8, 64, 256, 1024, 0, 0],
        CompPortA = PortB.PORT,
        CompPinA = 0,
        CompPortB = PortB.PORT,
        CompPinB = 1,
        ExternalClockPort = PortB.PORT,
        ExternalClockPin = 2,
    };

    /// <summary>
    /// The ADC: ADC0 to ADC3 are PB5, PB2, PB4, and PB3, so each DIDR0 bit is that of the port pin with the same number
    /// (bits 1 and 0 are AIN1D and AIN0D). MUX3:0 selects the single-ended inputs, the differential pairs with gains of 1
    /// and 20, the 1.1 V bandgap, GND, and the temperature sensor; REFS2:0 selects VCC, AREF (PB0), 1.1 V, or 2.56 V.
    /// </summary>
    public static readonly AvrAdcConfig Adc = new()
    {
        ADMUX = ADMUX,
        ADCSRA = ADCSRA,
        ADCSRB = ADCSRB,
        ADCL = 0x24,
        ADCH = 0x25,
        DIDR0 = 0x34,
        DigitalInputPort = PortB.PORT,
        DigitalInputPins = 6,
        AdcInterrupt = 8,
        NumChannels = 4,
        MuxInputMask = 0x0F,
        MuxChannels = new Dictionary<int, AdcMuxInput>
        {
            [0] = new AdcSingleEndedInput(0),
            [1] = new AdcSingleEndedInput(1),
            [2] = new AdcSingleEndedInput(2),
            [3] = new AdcSingleEndedInput(3),
            [4] = new AdcDifferentialInput(2, 2, 1),
            [5] = new AdcDifferentialInput(2, 2, 20),
            [6] = new AdcDifferentialInput(2, 3, 1),
            [7] = new AdcDifferentialInput(2, 3, 20),
            [8] = new AdcDifferentialInput(0, 0, 1),
            [9] = new AdcDifferentialInput(0, 0, 20),
            [10] = new AdcDifferentialInput(0, 1, 1),
            [11] = new AdcDifferentialInput(0, 1, 20),
            [12] = new AdcConstantInput(1.1),
            [13] = new AdcConstantInput(0),
            [15] = new AdcTemperatureInput(),
        },
        Refs2Mask = 0x10,
        // REFS2:0 (datasheet "Voltage Reference Selections for ADC"); 100 is VCC like 000.
        AdcReferences =
        [
            AdcReference.Avcc, AdcReference.Aref, AdcReference.Internal1V1, AdcReference.Reserved,
            AdcReference.Avcc, AdcReference.Reserved, AdcReference.Internal2V56, AdcReference.Internal2V56,
        ],
        HasBipolarSelect = true,
        IprMask = 0x20,
        // Typically 300 LSB at +25 °C with the 1.1 V reference (datasheet "Temperature Measurement").
        TemperatureSensorVolts = 300 * 1.1 / 1024,
        // ADTS2:0 (datasheet "ADC Auto Trigger Source Selections"); 111 is reserved.
        AutoTriggerSources =
        [
            (0, 0), // free running mode
            (ACSR, 0x10), // analog comparator: ACSR.ACI
            (GIFR, 0x40), // external interrupt request 0: GIFR.INTF0
            (TIFR, 0x10), // Timer/Counter0 compare match A: TIFR.OCF0A
            (TIFR, 0x02), // Timer/Counter0 overflow: TIFR.TOV0
            (TIFR, 0x08), // Timer/Counter0 compare match B: TIFR.OCF0B
            (GIFR, 0x20), // pin change interrupt request: GIFR.PCIF
        ],
    };

    /// <summary>The analog comparator: AIN0 is PB0 and AIN1 is PB1; with ACME, MUX1:0 selects ADC0 to ADC3 as the
    /// negative input. ACSR bit 2 is reserved (no input capture unit).</summary>
    public static readonly AvrAnalogComparatorConfig Comparator = new()
    {
        ACSR = ACSR,
        ADCSRA = ADCSRA,
        ADCSRB = ADCSRB,
        ADMUX = ADMUX,
        DIDR1 = 0,
        ComparatorInterrupt = 7,
        Ain0Port = PortB.PORT,
        Ain0Pin = 0,
        Ain1Port = PortB.PORT,
        Ain1Pin = 1,
        NegativeMuxMask = 0x03,
    };

    /// <summary>The EEPROM of <paramref name="size"/> bytes (128, 256, or 512).</summary>
    public static AvrEepromConfig Eeprom(int size) => new()
    {
        EepromReadyInterrupt = 6,
        EECR = 0x3C,
        EEDR = 0x3D,
        EEARL = 0x3E,
        EEARH = 0x3F,
        Size = size,
        AtomicSeconds = 3.4e-3,
        EraseOnlySeconds = 1.8e-3,
        WriteOnlySeconds = 1.8e-3,
    };

    /// <summary>The watchdog: WDTCR has the bits of the ATmega328P's WDTCSR.</summary>
    public static readonly AvrWatchdogConfig Watchdog = new() { WatchdogInterrupt = 12, MCUSR = 0x54, WDTCSR = 0x41, HasSafetyLevel1 = true };

    /// <summary>
    /// The sleep modes, in MCUCR (SE, SM1:0: idle, ADC noise reduction, power-down; 11 is reserved), and PRR. The wake-up
    /// from power-down takes 6 CK with the internal RC oscillator's default start-up time (SUT1:0 = 10).
    /// </summary>
    public static readonly AvrPowerManagementConfig PowerManagement = new()
    {
        SMCR = MCUCR,
        SleepEnableMask = 0x20,
        SleepModeBits = 0x18,
        SleepModes = [AvrPowerManagement.Idle, AvrPowerManagement.AdcNoiseReduction, AvrPowerManagement.PowerDown, -1],
        PowerReductionRegisters = [PRR],
        PowerReductionBits =
        [
            (PRR, 3, ClockDomain.Timer1), (PRR, 2, ClockDomain.Timer0), (PRR, 1, ClockDomain.Usi),
            (PRR, 0, ClockDomain.Adc),
        ],
        PowerDownStartupCycles = 6,
    };

    /// <summary>The USI: DI/SDA is PB0, DO PB1, and USCK/SCL PB2.</summary>
    public static readonly AvrUsiConfig Usi = new()
    {
        USICR = 0x2D, USISR = 0x2E, USIDR = 0x2F, USIBR = 0x30, StartInterrupt = 13, OverflowInterrupt = 14,
        Port = PortB.PORT, DiPin = 0, DoPin = 1, UsckPin = 2,
    };

    public static readonly AvrClockConfig Clock = new() { CLKPR = 0x46 };
}
