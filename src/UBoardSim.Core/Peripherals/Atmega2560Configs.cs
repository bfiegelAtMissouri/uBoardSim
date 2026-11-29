// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega640/1280/1281/2560/2561 datasheet (Atmel document 2549Q), sections "Pin Configurations",
// "Register Summary", "Interrupts" (Table 14-1, Reset and Interrupt Vectors), "External Interrupts", "Power Management
// and Sleep Modes", "Analog Comparator", "ADC", and "Boot Loader Support"; avr-libc iom2560.h.

using UBoardSim.Core.Cpu;

namespace UBoardSim.Core.Peripherals;

/// <summary>
/// The ATmega2560's peripherals: ports A to L, Timer/Counter0 to Timer/Counter5, USART0 to USART3, SPI, TWI, the ADC
/// with 16 inputs, the analog comparator, the EEPROM (4 KB), the watchdog, power management, MCUCR, and
/// self-programming. Most register addresses are those of the ATmega328P; the interrupt vectors are not. Each vector
/// is two words, so vector number n is at word address 2n.
/// </summary>
public static class Atmega2560Configs
{
    // External interrupt registers
    private const int EICRA = 0x69, EICRB = 0x6A, EIMSK = 0x3D, EIFR = 0x3C;

    // Pin change interrupt registers
    private const int PCICR = 0x68, PCIFR = 0x3B;

    /// <summary>INT0 to INT3 (PD0 to PD3, EICRA): their edges and low levels are detected asynchronously.</summary>
    public static readonly AvrExternalInterrupt INT0 = new()
    {
        EICR = EICRA, EIMSK = EIMSK, EIFR = EIFR, Index = 0, IscOffset = 0, Interrupt = 0x02, AsynchronousEdges = true,
    };

    public static readonly AvrExternalInterrupt INT1 = new()
    {
        EICR = EICRA, EIMSK = EIMSK, EIFR = EIFR, Index = 1, IscOffset = 2, Interrupt = 0x04, AsynchronousEdges = true,
    };

    public static readonly AvrExternalInterrupt INT2 = new()
    {
        EICR = EICRA, EIMSK = EIMSK, EIFR = EIFR, Index = 2, IscOffset = 4, Interrupt = 0x06, AsynchronousEdges = true,
    };

    public static readonly AvrExternalInterrupt INT3 = new()
    {
        EICR = EICRA, EIMSK = EIMSK, EIFR = EIFR, Index = 3, IscOffset = 6, Interrupt = 0x08, AsynchronousEdges = true,
    };

    /// <summary>INT4 to INT7 (PE4 to PE7, EICRB): the pins are sampled with the I/O clock to detect edges.</summary>
    public static readonly AvrExternalInterrupt INT4 = new()
    {
        EICR = EICRB, EIMSK = EIMSK, EIFR = EIFR, Index = 4, IscOffset = 0, Interrupt = 0x0A,
    };

    public static readonly AvrExternalInterrupt INT5 = new()
    {
        EICR = EICRB, EIMSK = EIMSK, EIFR = EIFR, Index = 5, IscOffset = 2, Interrupt = 0x0C,
    };

    public static readonly AvrExternalInterrupt INT6 = new()
    {
        EICR = EICRB, EIMSK = EIMSK, EIFR = EIFR, Index = 6, IscOffset = 4, Interrupt = 0x0E,
    };

    public static readonly AvrExternalInterrupt INT7 = new()
    {
        EICR = EICRB, EIMSK = EIMSK, EIFR = EIFR, Index = 7, IscOffset = 6, Interrupt = 0x10,
    };

    /// <summary>PCINT7:0 are PB7:0 (PCMSK0).</summary>
    public static readonly AvrPinChangeInterrupt PCINT0 = new()
    {
        PCIE = 0, PCICR = PCICR, PCIFR = PCIFR, PCMSK = 0x6B, PinChangeInterrupt = 0x12, Mask = 0xFF, Offset = 0,
    };

    /// <summary>PCINT8 is PE0 (PCMSK1 bit 0).</summary>
    public static readonly AvrPinChangeInterrupt PCINT1PortE = new()
    {
        PCIE = 1, PCICR = PCICR, PCIFR = PCIFR, PCMSK = 0x6C, PinChangeInterrupt = 0x14, Mask = 0x01, Offset = 0,
    };

    /// <summary>PCINT15:9 are PJ6:0 (PCMSK1 bits 7 to 1).</summary>
    public static readonly AvrPinChangeInterrupt PCINT1PortJ = new()
    {
        PCIE = 1, PCICR = PCICR, PCIFR = PCIFR, PCMSK = 0x6C, PinChangeInterrupt = 0x14, Mask = 0x7F, Offset = 1,
    };

    /// <summary>PCINT23:16 are PK7:0 (PCMSK2).</summary>
    public static readonly AvrPinChangeInterrupt PCINT2 = new()
    {
        PCIE = 2, PCICR = PCICR, PCIFR = PCIFR, PCMSK = 0x6D, PinChangeInterrupt = 0x16, Mask = 0xFF, Offset = 0,
    };

    public static readonly AvrPortConfig PortA = new() { PIN = 0x20, DDR = 0x21, PORT = 0x22, ExternalInterrupts = [] };

    public static readonly AvrPortConfig PortB = new()
    {
        PIN = 0x23, DDR = 0x24, PORT = 0x25, PinChange = PCINT0, ExternalInterrupts = [],
    };

    public static readonly AvrPortConfig PortC = new() { PIN = 0x26, DDR = 0x27, PORT = 0x28, ExternalInterrupts = [] };

    /// <summary>Port D: INT0 to INT3 are PD0 to PD3.</summary>
    public static readonly AvrPortConfig PortD = new()
    {
        PIN = 0x29, DDR = 0x2A, PORT = 0x2B, ExternalInterrupts = [INT0, INT1, INT2, INT3],
    };

    /// <summary>Port E: PCINT8 is PE0, and INT4 to INT7 are PE4 to PE7.</summary>
    public static readonly AvrPortConfig PortE = new()
    {
        PIN = 0x2C, DDR = 0x2D, PORT = 0x2E, PinChange = PCINT1PortE,
        ExternalInterrupts = [null, null, null, null, INT4, INT5, INT6, INT7],
    };

    public static readonly AvrPortConfig PortF = new() { PIN = 0x2F, DDR = 0x30, PORT = 0x31, ExternalInterrupts = [] };

    /// <summary>Port G has 6 pins, PG0 to PG5.</summary>
    public static readonly AvrPortConfig PortG = new()
    {
        PIN = 0x32, DDR = 0x33, PORT = 0x34, ExternalInterrupts = [], ImplementedPins = 0x3F,
    };

    public static readonly AvrPortConfig PortH = new() { PIN = 0x100, DDR = 0x101, PORT = 0x102, ExternalInterrupts = [] };

    /// <summary>Port J: PCINT9 to PCINT15 are PJ0 to PJ6.</summary>
    public static readonly AvrPortConfig PortJ = new()
    {
        PIN = 0x103, DDR = 0x104, PORT = 0x105, PinChange = PCINT1PortJ, ExternalInterrupts = [],
    };

    /// <summary>Port K: PCINT16 to PCINT23 are PK0 to PK7.</summary>
    public static readonly AvrPortConfig PortK = new()
    {
        PIN = 0x106, DDR = 0x107, PORT = 0x108, PinChange = PCINT2, ExternalInterrupts = [],
    };

    public static readonly AvrPortConfig PortL = new() { PIN = 0x109, DDR = 0x10A, PORT = 0x10B, ExternalInterrupts = [] };

    /// <summary>Ports A to L, in order (there is no port I).</summary>
    public static readonly IReadOnlyList<AvrPortConfig> Ports =
        [PortA, PortB, PortC, PortD, PortE, PortF, PortG, PortH, PortJ, PortK, PortL];

    /// <summary>Prescaler dividers of Timer/Counter0, 1, 3, 4, and 5. CS = 6 and 7 select the external clock.</summary>
    private static readonly int[] ExternalClockTimerDividers = [0, 1, 8, 64, 256, 1024, 0, 0];

    /// <summary>Timer/Counter0 (8-bit). OC0A is PB7, OC0B is PG5, and the external clock T0 is PD7.</summary>
    public static readonly AvrTimerConfig Timer0 = new()
    {
        Domain = ClockDomain.Timer0,
        Bits = 8,
        CaptureInterrupt = 0,
        CompAInterrupt = 0x2A,
        CompBInterrupt = 0x2C,
        OvfInterrupt = 0x2E,
        TIFR = 0x35,
        OCRA = 0x47,
        OCRB = 0x48,
        TCNT = 0x46,
        TCCRA = 0x44,
        TCCRB = 0x45,
        TIMSK = 0x6E,
        Dividers = ExternalClockTimerDividers,
        CompPortA = PortB.PORT,
        CompPinA = 7,
        CompPortB = PortG.PORT,
        CompPinB = 5,
        ExternalClockPort = PortD.PORT,
        ExternalClockPin = 7,
    };

    /// <summary>
    /// A 16-bit timer/counter with three output compare units and an input capture unit, whose registers start at
    /// <paramref name="tccra"/> (TCCRnA, TCCRnB, TCCRnC, TCNTn at +4, ICRn at +6, OCRnA at +8, OCRnB at +10, OCRnC at +12).
    /// </summary>
    /// <param name="vector">The vector number of the capture interrupt; compare A, B, C, and overflow follow it.</param>
    private static AvrTimerConfig SixteenBitTimer(ClockDomain domain, int tccra, int tifr, int timsk, int vector,
        AvrPortConfig compPort, int compPinA, int compPinB, int compPinC, AvrPortConfig clockPort, int clockPin,
        AvrPortConfig capturePort, int capturePin) => new()
    {
        Domain = domain,
        Bits = 16,
        CaptureInterrupt = (byte)(2 * vector),
        CompAInterrupt = (byte)(2 * (vector + 1)),
        CompBInterrupt = (byte)(2 * (vector + 2)),
        CompCInterrupt = (byte)(2 * (vector + 3)),
        OvfInterrupt = (byte)(2 * (vector + 4)),
        TIFR = tifr,
        TCCRA = tccra,
        TCCRB = tccra + 1,
        TCCRC = tccra + 2,
        TCNT = tccra + 4,
        ICR = tccra + 6,
        OCRA = tccra + 8,
        OCRB = tccra + 10,
        OCRC = tccra + 12,
        TIMSK = timsk,
        Dividers = ExternalClockTimerDividers,
        ICF = 0x20,
        ICIE = 0x20,
        OCFC = 0x08,
        OCIEC = 0x08,
        CompPortA = compPort.PORT,
        CompPinA = compPinA,
        CompPortB = compPort.PORT,
        CompPinB = compPinB,
        CompPortC = compPort.PORT,
        CompPinC = compPinC,
        ExternalClockPort = clockPort.PORT,
        ExternalClockPin = clockPin,
        CapturePort = capturePort.PORT,
        CapturePin = capturePin,
    };

    /// <summary>Timer/Counter1 (16-bit). OC1A, OC1B, and OC1C are PB5, PB6, and PB7; T1 is PD6; ICP1 is PD4. Vectors
    /// 16 to 20.</summary>
    public static readonly AvrTimerConfig Timer1 = SixteenBitTimer(ClockDomain.Timer1, 0x80, 0x36, 0x6F, 16,
        PortB, 5, 6, 7, PortD, 6, PortD, 4);

    /// <summary>Timer/Counter2 (8-bit, with its own prescaler, and asynchronous operation from TOSC1, PG4, with TOSC2
    /// PG3). OC2A is PB4 and OC2B is PH6.</summary>
    public static readonly AvrTimerConfig Timer2 = new()
    {
        Domain = ClockDomain.Timer2,
        Bits = 8,
        CaptureInterrupt = 0,
        CompAInterrupt = 0x1A,
        CompBInterrupt = 0x1C,
        OvfInterrupt = 0x1E,
        TIFR = 0x37,
        OCRA = 0xB3,
        OCRB = 0xB4,
        TCNT = 0xB2,
        TCCRA = 0xB0,
        TCCRB = 0xB1,
        TIMSK = 0x70,
        Dividers = [0, 1, 8, 32, 64, 128, 256, 1024],
        ASSR = 0xB6,
        Tosc1Port = PortG.PORT,
        Tosc1Pin = 4,
        Tosc2Port = PortG.PORT,
        Tosc2Pin = 3,
        CompPortA = PortB.PORT,
        CompPinA = 4,
        CompPortB = PortH.PORT,
        CompPinB = 6,
    };

    /// <summary>Timer/Counter3 (16-bit). OC3A, OC3B, and OC3C are PE3, PE4, and PE5; T3 is PE6; ICP3 is PE7. Vectors
    /// 31 to 35.</summary>
    public static readonly AvrTimerConfig Timer3 = SixteenBitTimer(ClockDomain.Timer3, 0x90, 0x38, 0x71, 31,
        PortE, 3, 4, 5, PortE, 6, PortE, 7);

    /// <summary>Timer/Counter4 (16-bit). OC4A, OC4B, and OC4C are PH3, PH4, and PH5; T4 is PH7; ICP4 is PL0. Vectors
    /// 41 to 45.</summary>
    public static readonly AvrTimerConfig Timer4 = SixteenBitTimer(ClockDomain.Timer4, 0xA0, 0x39, 0x72, 41,
        PortH, 3, 4, 5, PortH, 7, PortL, 0);

    /// <summary>Timer/Counter5 (16-bit). OC5A, OC5B, and OC5C are PL3, PL4, and PL5; T5 is PL2; ICP5 is PL1. Vectors
    /// 46 to 50.</summary>
    public static readonly AvrTimerConfig Timer5 = SixteenBitTimer(ClockDomain.Timer5, 0x120, 0x3A, 0x73, 46,
        PortL, 3, 4, 5, PortL, 2, PortL, 1);

    /// <summary>Timer/Counter0 to Timer/Counter5, in order.</summary>
    public static readonly IReadOnlyList<AvrTimerConfig> Timers = [Timer0, Timer1, Timer2, Timer3, Timer4, Timer5];

    /// <summary>
    /// A USART whose registers start at <paramref name="ucsra"/> (UCSRnA, UCSRnB, UCSRnC, UBRRnL at +4, UBRRnH at +5,
    /// UDRn at +6) and whose receive complete interrupt is vector <paramref name="vector"/>.
    /// </summary>
    private static AvrUsartConfig Usart(ClockDomain domain, int ucsra, int vector, AvrPortConfig port, int rxPin,
        int txPin, int xckPin) => new()
    {
        Domain = domain,
        RxCompleteInterrupt = (byte)(2 * vector),
        DataRegisterEmptyInterrupt = (byte)(2 * (vector + 1)),
        TxCompleteInterrupt = (byte)(2 * (vector + 2)),
        UCSRA = ucsra,
        UCSRB = ucsra + 1,
        UCSRC = ucsra + 2,
        UBRRL = ucsra + 4,
        UBRRH = ucsra + 5,
        UDR = ucsra + 6,
        RxPort = port.PORT,
        RxPin = rxPin,
        TxPort = port.PORT,
        TxPin = txPin,
        XckPort = port.PORT,
        XckPin = xckPin,
    };

    /// <summary>USART0: RXD0 PE0, TXD0 PE1, XCK0 PE2. Vectors 25 to 27.</summary>
    public static readonly AvrUsartConfig Usart0 = Usart(ClockDomain.Usart, 0xC0, 25, PortE, 0, 1, 2);

    /// <summary>USART1: RXD1 PD2, TXD1 PD3, XCK1 PD5. Vectors 36 to 38.</summary>
    public static readonly AvrUsartConfig Usart1 = Usart(ClockDomain.Usart1, 0xC8, 36, PortD, 2, 3, 5);

    /// <summary>USART2: RXD2 PH0, TXD2 PH1, XCK2 PH2. Vectors 51 to 53.</summary>
    public static readonly AvrUsartConfig Usart2 = Usart(ClockDomain.Usart2, 0xD0, 51, PortH, 0, 1, 2);

    /// <summary>USART3: RXD3 PJ0, TXD3 PJ1, XCK3 PJ2. Vectors 54 to 56.</summary>
    public static readonly AvrUsartConfig Usart3 = Usart(ClockDomain.Usart3, 0x130, 54, PortJ, 0, 1, 2);

    /// <summary>USART0 to USART3, in order.</summary>
    public static readonly IReadOnlyList<AvrUsartConfig> Usarts = [Usart0, Usart1, Usart2, Usart3];

    /// <summary>SPI. SS is PB0, SCK PB1, MOSI PB2, and MISO PB3. Vector 24.</summary>
    public static readonly AvrSpiConfig Spi = new()
    {
        SpiInterrupt = 0x30,
        SPCR = 0x4C,
        SPSR = 0x4D,
        SPDR = 0x4E,
        SsPort = PortB.PORT,
        SsPin = 0,
        SckPort = PortB.PORT,
        SckPin = 1,
        MosiPort = PortB.PORT,
        MosiPin = 2,
        MisoPort = PortB.PORT,
        MisoPin = 3,
    };

    /// <summary>TWI. SCL is PD0 and SDA is PD1. Vector 39.</summary>
    public static readonly AvrTwiConfig Twi = new()
    {
        TwiInterrupt = 0x4E,
        TWBR = 0xB8,
        TWSR = 0xB9,
        TWAR = 0xBA,
        TWDR = 0xBB,
        TWCR = 0xBC,
        TWAMR = 0xBD,
        SclPort = PortD.PORT,
        SclPin = 0,
        SdaPort = PortD.PORT,
        SdaPin = 1,
    };

    /// <summary>
    /// MUX5:0 inputs (datasheet Table 26-4, "Input Channel Selections"): ADC0 to ADC15, the differential pairs with
    /// gains of 1, 10, and 200, the 1.1 V bandgap (011110), and GND (011111). 111110 and 111111 are reserved.
    /// </summary>
    public static readonly IReadOnlyDictionary<int, AdcMuxInput> AdcChannels = BuildAdcChannels();

    private static Dictionary<int, AdcMuxInput> BuildAdcChannels()
    {
        var channels = new Dictionary<int, AdcMuxInput>();
        for (int mux5 = 0; 2 > mux5; ++mux5)
        {
            int baseMux = mux5 << 5; // 0 for ADC0 to ADC7, 0x20 for ADC8 to ADC15
            int baseChannel = mux5 << 3;
            for (int channel = 0; 8 > channel; ++channel)
            {
                channels[baseMux + channel] = new AdcSingleEndedInput(baseChannel + channel);
            }
            // 001000 to 001111: ADC0 and ADC1 against ADC0, and ADC2 and ADC3 against ADC2, at 10x and 200x.
            (int Positive, int Negative, double Gain)[] gainPairs =
            [
                (0, 0, 10), (1, 0, 10), (0, 0, 200), (1, 0, 200), (2, 2, 10), (3, 2, 10), (2, 2, 200), (3, 2, 200),
            ];
            for (int index = 0; gainPairs.Length > index; ++index)
            {
                var (positive, negative, gain) = gainPairs[index];
                channels[baseMux + 0x08 + index] =
                    new AdcDifferentialInput(baseChannel + positive, baseChannel + negative, gain);
            }
            // 010000 to 010111: ADC0 to ADC7 against ADC1; 011000 to 011101: ADC0 to ADC5 against ADC2; gain 1x.
            for (int positive = 0; 8 > positive; ++positive)
            {
                channels[baseMux + 0x10 + positive] =
                    new AdcDifferentialInput(baseChannel + positive, baseChannel + 1, 1);
            }
            for (int positive = 0; 6 > positive; ++positive)
            {
                channels[baseMux + 0x18 + positive] =
                    new AdcDifferentialInput(baseChannel + positive, baseChannel + 2, 1);
            }
        }
        channels[0x1E] = new AdcConstantInput(1.1);
        channels[0x1F] = new AdcConstantInput(0);
        return channels;
    }

    /// <summary>The ADC: ADC0 to ADC7 are PF0 to PF7 (DIDR0), and ADC8 to ADC15 are PK0 to PK7 (DIDR2). Vector 29.</summary>
    public static readonly AvrAdcConfig Adc = new()
    {
        ADMUX = 0x7C,
        ADCSRA = 0x7A,
        ADCSRB = 0x7B,
        ADCL = 0x78,
        ADCH = 0x79,
        DIDR0 = 0x7E,
        DigitalInputPort = PortF.PORT,
        DigitalInputPins = 8,
        DIDR2 = 0x7D,
        DigitalInputPort2 = PortK.PORT,
        AdcInterrupt = 0x3A,
        NumChannels = 16,
        MuxInputMask = 0x3F,
        MuxChannels = AdcChannels,
        // REFS1:0 (datasheet Table 26-3, "Voltage Reference Selections for ADC")
        AdcReferences = [AdcReference.Aref, AdcReference.Avcc, AdcReference.Internal1V1, AdcReference.Internal2V56],
        DifferentialSettlingSeconds = 125e-6, // the gain stage "may take as much as 125µs to stabilize"
        // ADTS2:0 (datasheet Table 26-6, "ADC Auto Trigger Source Selections")
        AutoTriggerSources =
        [
            (0, 0), // free running mode
            (0x50, 0x10), // analog comparator: ACSR.ACI
            (0x3C, 0x01), // external interrupt request 0: EIFR.INTF0
            (0x35, 0x02), // Timer/Counter0 compare match A: TIFR0.OCF0A
            (0x35, 0x01), // Timer/Counter0 overflow: TIFR0.TOV0
            (0x36, 0x04), // Timer/Counter1 compare match B: TIFR1.OCF1B
            (0x36, 0x01), // Timer/Counter1 overflow: TIFR1.TOV1
            (0x36, 0x20), // Timer/Counter1 capture event: TIFR1.ICF1
        ],
    };

    /// <summary>The analog comparator: AIN0 is PE2 and AIN1 is PE3. With ACME, MUX5 and MUX2:0 select ADC0 to ADC15 as
    /// the negative input. Vector 28.</summary>
    public static readonly AvrAnalogComparatorConfig Comparator = new()
    {
        ACSR = 0x50,
        ADCSRA = 0x7A,
        ADCSRB = 0x7B,
        ADMUX = 0x7C,
        DIDR1 = 0x7F,
        ComparatorInterrupt = 0x38,
        Ain0Port = PortE.PORT,
        Ain0Pin = 2,
        Ain1Port = PortE.PORT,
        Ain1Pin = 3,
        HasMux5 = true,
    };

    /// <summary>The EEPROM: 4 KB (EEAR11:0). Vector 30.</summary>
    public static readonly AvrEepromConfig Eeprom = AvrEepromConfigs.Eeprom with
    {
        EepromReadyInterrupt = 0x3C,
        Size = 4096,
    };

    /// <summary>The watchdog. Vector 12.</summary>
    public static readonly AvrWatchdogConfig Watchdog = AvrWatchdogConfigs.Watchdog with { WatchdogInterrupt = 0x18 };

    private const int PRR0 = 0x64, PRR1 = 0x65;

    /// <summary>The sleep modes and PRR0 and PRR1 (datasheet sections 11.10.2 and 11.10.3).</summary>
    public static readonly AvrPowerManagementConfig PowerManagement = new()
    {
        SMCR = 0x53,
        PowerReductionRegisters = [PRR0, PRR1],
        PowerReductionBits =
        [
            (PRR0, 7, ClockDomain.Twi), (PRR0, 6, ClockDomain.Timer2), (PRR0, 5, ClockDomain.Timer0),
            (PRR0, 3, ClockDomain.Timer1), (PRR0, 2, ClockDomain.Spi), (PRR0, 1, ClockDomain.Usart),
            (PRR0, 0, ClockDomain.Adc),
            (PRR1, 5, ClockDomain.Timer5), (PRR1, 4, ClockDomain.Timer4), (PRR1, 3, ClockDomain.Timer3),
            (PRR1, 2, ClockDomain.Usart3), (PRR1, 1, ClockDomain.Usart2), (PRR1, 0, ClockDomain.Usart1),
        ],
    };

    /// <summary>
    /// Self-programming: 128-word pages selected by RAMPZ0:Z15:Z8; the no-read-while-write section is the upper 4096
    /// words, 0x1F000 to 0x1FFFF; a page erase or write takes 3.7 to 4.5 ms. Vector 40.
    /// </summary>
    public static readonly AvrSelfProgrammingConfig SelfProgramming = new()
    {
        SPMCSR = 0x57,
        SpmReadyInterrupt = 0x50,
        PageWords = 128,
        NrwwStartWord = 0x1F000,
        ProgrammingSeconds = 4.5e-3,
        UsesRampz = true,
    };

    /// <summary>The external memory interface: AD7:0 on port A, A15:8 on port C, and WR (PG0), RD (PG1), and ALE
    /// (PG2).</summary>
    public static readonly AvrExternalMemoryConfig ExternalMemory = new()
    {
        XMCRA = 0x74,
        XMCRB = 0x75,
        AddressDataPort = PortA.PORT,
        HighAddressPort = PortC.PORT,
        StrobePort = PortG.PORT,
        WrPin = 0,
        RdPin = 1,
        AlePin = 2,
    };
}
