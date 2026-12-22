// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATtiny2313A/4313 datasheet (Atmel document 8246B), sections "Register Summary", "Interrupts" (the reset
// and interrupt vectors), "External Interrupts", "Power Management and Sleep Modes", "8-bit Timer/Counter0 with PWM",
// "16-bit Timer/Counter1", "USART", "Analog Comparator", and "EEPROM Data Memory".

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals;

/// <summary>
/// The peripherals of the ATtiny2313A and ATtiny4313, which differ only in their memory sizes: port A (PA0 to PA2),
/// port B (PB0 to PB7), and port D (PD0 to PD6), Timer/Counter0 (8-bit) and Timer/Counter1 (16-bit, with input
/// capture), which share TIMSK and TIFR, the USART, the analog comparator, the EEPROM, the watchdog, power management,
/// and MCUCR. There is no ADC. Each interrupt vector is one word, so vector number n is at word address n - 1. The
/// universal serial interface is <see cref="AvrUsi"/>.
/// </summary>
public static class AttinyX313Configs
{
    private const int GIMSK = 0x5B, GIFR = 0x5A, MCUCR = 0x55, TIMSK = 0x59, TIFR = 0x58, PRR = 0x26;

    /// <summary>INT0 on PD2 and INT1 on PD3: GIMSK and GIFR bits 6 and 7, sense control in MCUCR.</summary>
    public static readonly AvrExternalInterrupt INT0 = new()
    {
        EICR = MCUCR, EIMSK = GIMSK, EIFR = GIFR, Index = 6, IscOffset = 0, Interrupt = 1,
    };

    public static readonly AvrExternalInterrupt INT1 = new()
    {
        EICR = MCUCR, EIMSK = GIMSK, EIFR = GIFR, Index = 7, IscOffset = 2, Interrupt = 2,
    };

    /// <summary>PCINT0 to PCINT7 on PB0 to PB7: GIMSK and GIFR bit 5 (PCIE0 and PCIF0), and PCMSK.</summary>
    public static readonly AvrPinChangeInterrupt PCINTB = new()
    {
        PCIE = 5, PCICR = GIMSK, PCIFR = GIFR, PCMSK = 0x40, PinChangeInterrupt = 11, Mask = 0xFF, Offset = 0,
    };

    /// <summary>PCINT8 to PCINT10 on PA0 to PA2: GIMSK and GIFR bit 3 (PCIE1 and PCIF1), and PCMSK1.</summary>
    public static readonly AvrPinChangeInterrupt PCINTA = new()
    {
        PCIE = 3, PCICR = GIMSK, PCIFR = GIFR, PCMSK = 0x24, PinChangeInterrupt = 19, Mask = 0x07, Offset = 0,
    };

    /// <summary>PCINT11 to PCINT17 on PD0 to PD6: GIMSK and GIFR bit 4 (PCIE2 and PCIF2), and PCMSK2.</summary>
    public static readonly AvrPinChangeInterrupt PCINTD = new()
    {
        PCIE = 4, PCICR = GIMSK, PCIFR = GIFR, PCMSK = 0x25, PinChangeInterrupt = 20, Mask = 0x7F, Offset = 0,
    };

    public static readonly AvrPortConfig PortA = new()
    {
        PIN = 0x39, DDR = 0x3A, PORT = 0x3B, PinChange = PCINTA, ExternalInterrupts = [], ImplementedPins = 0x07,
    };

    public static readonly AvrPortConfig PortB = new()
    {
        PIN = 0x36, DDR = 0x37, PORT = 0x38, PinChange = PCINTB, ExternalInterrupts = [],
    };

    public static readonly AvrPortConfig PortD = new()
    {
        PIN = 0x30, DDR = 0x31, PORT = 0x32, PinChange = PCINTD, ExternalInterrupts = [null, null, INT0, INT1],
        ImplementedPins = 0x7F,
    };

    private static readonly int[] Timer01Dividers = [0, 1, 8, 64, 256, 1024, 0, 0];

    /// <summary>
    /// Timer/Counter0 (8-bit), with the ATmega328P's modes; its TIMSK and TIFR bits are OCIE0A/OCF0A (bit 0),
    /// TOIE0/TOV0 (bit 1), and OCIE0B/OCF0B (bit 2). OC0A is PB2, OC0B is PD5, and T0 is PD4.
    /// </summary>
    public static readonly AvrTimerConfig Timer0 = new()
    {
        Domain = ClockDomain.Timer0,
        Bits = 8,
        CaptureInterrupt = 0,
        CompAInterrupt = 13,
        CompBInterrupt = 14,
        OvfInterrupt = 6,
        TIFR = TIFR,
        OCRA = 0x56,
        OCRB = 0x5C,
        TCNT = 0x52,
        TCCRA = 0x50,
        TCCRB = 0x53,
        TIMSK = TIMSK,
        TOV = 0x02,
        OCFA = 0x01,
        OCFB = 0x04,
        TOIE = 0x02,
        OCIEA = 0x01,
        OCIEB = 0x04,
        SharedInterruptRegisters = true,
        Dividers = Timer01Dividers,
        CompPortA = PortB.PORT,
        CompPinA = 2,
        CompPortB = PortD.PORT,
        CompPinB = 5,
        ExternalClockPort = PortD.PORT,
        ExternalClockPin = 4,
    };

    /// <summary>
    /// Timer/Counter1 (16-bit), with the ATmega328P's modes; its TIMSK and TIFR bits are ICIE1/ICF1 (bit 3),
    /// OCIE1B/OCF1B (bit 5), OCIE1A/OCF1A (bit 6), and TOIE1/TOV1 (bit 7). OC1A is PB3, OC1B is PB4, T1 is PD5, and
    /// the input capture pin ICP1 is PD6.
    /// </summary>
    public static readonly AvrTimerConfig Timer1 = new()
    {
        Domain = ClockDomain.Timer1,
        Bits = 16,
        CaptureInterrupt = 3,
        CompAInterrupt = 4,
        CompBInterrupt = 12,
        OvfInterrupt = 5,
        TIFR = TIFR,
        OCRA = 0x4A,
        OCRB = 0x48,
        ICR = 0x44,
        TCNT = 0x4C,
        TCCRA = 0x4F,
        TCCRB = 0x4E,
        TCCRC = 0x42,
        TIMSK = TIMSK,
        TOV = 0x80,
        OCFA = 0x40,
        OCFB = 0x20,
        ICF = 0x08,
        TOIE = 0x80,
        OCIEA = 0x40,
        OCIEB = 0x20,
        ICIE = 0x08,
        SharedInterruptRegisters = true,
        Dividers = Timer01Dividers,
        CompPortA = PortB.PORT,
        CompPinA = 3,
        CompPortB = PortB.PORT,
        CompPinB = 4,
        ExternalClockPort = PortD.PORT,
        ExternalClockPin = 5,
        CapturePort = PortD.PORT,
        CapturePin = 6,
    };

    /// <summary>The USART: RXD is PD0, TXD is PD1, and XCK is PD2.</summary>
    public static readonly AvrUsartConfig Usart = new()
    {
        RxCompleteInterrupt = 7,
        DataRegisterEmptyInterrupt = 8,
        TxCompleteInterrupt = 9,
        UCSRA = 0x2B,
        UCSRB = 0x2A,
        UCSRC = 0x23,
        UBRRL = 0x29,
        UBRRH = 0x22,
        UDR = 0x2C,
        TxPort = PortD.PORT,
        TxPin = 1,
        RxPort = PortD.PORT,
        RxPin = 0,
        XckPort = PortD.PORT,
        XckPin = 2,
    };

    /// <summary>The analog comparator: AIN0 is PB0 and AIN1 is PB1, always the negative input (there is no ADC to
    /// multiplex). DIDR holds AIN1D and AIN0D; ACIC connects the output to Timer/Counter1's input capture.</summary>
    public static readonly AvrAnalogComparatorConfig Comparator = new()
    {
        ACSR = 0x28,
        ADCSRA = 0,
        ADCSRB = 0,
        ADMUX = 0,
        DIDR1 = 0x21,
        ComparatorInterrupt = 10,
        Ain0Port = PortB.PORT,
        Ain0Pin = 0,
        Ain1Port = PortB.PORT,
        Ain1Pin = 1,
    };

    /// <summary>The EEPROM of <paramref name="size"/> bytes (128 or 256), addressed by EEAR alone. An erase or a write
    /// alone takes 1.772 ms and both 3.406 ms (14176 and 27248 cycles of the 8 MHz oscillator), as an ATtiny2313A
    /// measured (tools/measurements/t2313_audit).</summary>
    public static AvrEepromConfig Eeprom(int size) => AttinyX5Configs.Eeprom(size) with
    {
        EepromReadyInterrupt = 17, EEARH = 0,
        AtomicSeconds = 3.406e-3, EraseOnlySeconds = 1.772e-3, WriteOnlySeconds = 1.772e-3,
    };

    /// <summary>The watchdog: WDTCSR at the other ATtiny chips' address.</summary>
    public static readonly AvrWatchdogConfig Watchdog = new() { WatchdogInterrupt = 18, MCUSR = 0x54, WDTCSR = 0x41, HasSafetyLevel1 = true };

    /// <summary>
    /// The sleep modes, in MCUCR: SE (bit 5), SM1 (bit 6), and SM0 (bit 4) select idle (00), power-down (01 and 11),
    /// or standby (10). PRR stops Timer/Counter1, Timer/Counter0, the USI, and the USART. BODCR (BODS and BODSE) is
    /// stored but does not turn the brown-out detector off.
    /// </summary>
    public static readonly AvrPowerManagementConfig PowerManagement = new()
    {
        SMCR = MCUCR,
        SleepEnableMask = 0x20,
        SleepModeBits = 0x50,
        SleepModes =
        [
            AvrPowerManagement.Idle, AvrPowerManagement.PowerDown, AvrPowerManagement.Standby,
            AvrPowerManagement.PowerDown,
        ],
        PowerReductionRegisters = [PRR],
        PowerReductionBits =
        [
            (PRR, 3, ClockDomain.Timer1), (PRR, 2, ClockDomain.Timer0), (PRR, 1, ClockDomain.Usi),
            (PRR, 0, ClockDomain.Usart),
        ],
        PowerDownStartupCycles = 6,
    };

    /// <summary>The USI: DI/SDA is PB5, DO PB6, and USCK/SCL PB7. USIBR is at I/O address 0x00.</summary>
    public static readonly AvrUsiConfig Usi = new()
    {
        USICR = 0x2D, USISR = 0x2E, USIDR = 0x2F, USIBR = 0x20, StartInterrupt = 15, OverflowInterrupt = 16,
        Port = PortB.PORT, DiPin = 5, DoPin = 6, UsckPin = 7,
    };

    /// <summary>MCUCR: PUD (bit 7), SM1, SE, SM0, ISC11:10, and ISC01:00. The brown-out detector sleep disable is in
    /// BODCR (I/O address 0x07): BPDS (bit 1) and BPDSE (bit 0).</summary>
    public static readonly AvrMcuControlConfig McuControl = new()
    {
        MCUCR = MCUCR, PudMask = 0x80, HasIvsel = false, SharedBits = 0x7F, HasBods = true, BodsRegister = 0x27,
        BodsMask = 0x02, BodseMask = 0x01,
    };
}
