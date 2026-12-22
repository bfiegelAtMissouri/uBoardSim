// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), the register descriptions.

using UBoardSim.Avr;
using UBoardSim.Core.Boards;

namespace UBoardSim.Ucsim.Processors;

/// <summary>The ATmega328P's I/O registers by peripheral, with the names and bits of <see cref="AvrChipConfig.DeviceNames"/>.
/// </summary>
internal static class AvrPeripherals
{
    /// <summary>Each peripheral with its registers and what they are for. The ports are open at first.</summary>
    private static readonly (string Name, bool Open, (string Register, string Meaning)[] Registers)[] Groups =
    [
        ("Port B", true, [
            ("DDRB", "Data direction: 1 makes the pin an output, 0 an input"), ("PORTB", "Output: the pin's level. Input: 1 turns the pull-up on"),
            ("PINB", "The pins' levels. Click a bit here to drive an input pin from outside")]),
        ("Port C", true, [
            ("DDRC", "Data direction: 1 makes the pin an output, 0 an input"), ("PORTC", "Output: the pin's level. Input: 1 turns the pull-up on"),
            ("PINC", "The pins' levels. Click a bit here to drive an input pin from outside")]),
        ("Port D", true, [
            ("DDRD", "Data direction: 1 makes the pin an output, 0 an input"), ("PORTD", "Output: the pin's level. Input: 1 turns the pull-up on"),
            ("PIND", "The pins' levels. Click a bit here to drive an input pin from outside")]),
        ("Timer 0 (8-bit)", false, [
            ("TCCR0A", "Control A: the compare outputs and the mode"), ("TCCR0B", "Control B: the clock and the mode"), ("TCNT0", "The count"),
            ("OCR0A", "Compare value A"), ("OCR0B", "Compare value B"), ("TIMSK0", "Interrupts enabled"), ("TIFR0", "Flags: a 1 written clears one")]),
        ("Timer 1 (16-bit)", false, [
            ("TCCR1A", "Control A: the compare outputs and the mode"), ("TCCR1B", "Control B: the clock, the mode, and input capture"),
            ("TCCR1C", "Control C: force a compare"), ("TCNT1", "The count"), ("OCR1A", "Compare value A"), ("OCR1B", "Compare value B"),
            ("ICR1", "The count at the last input capture"), ("TIMSK1", "Interrupts enabled"), ("TIFR1", "Flags: a 1 written clears one")]),
        ("Timer 2 (8-bit)", false, [
            ("TCCR2A", "Control A: the compare outputs and the mode"), ("TCCR2B", "Control B: the clock and the mode"), ("TCNT2", "The count"),
            ("OCR2A", "Compare value A"), ("OCR2B", "Compare value B"), ("TIMSK2", "Interrupts enabled"), ("TIFR2", "Flags: a 1 written clears one"),
            ("ASSR", "Clock from a crystal of its own"), ("GTCCR", "Prescaler reset, for all the timers")]),
        ("External interrupts", false, [
            ("EICRA", "What INT0 and INT1 respond to"), ("EIMSK", "INT0 and INT1 enabled"), ("EIFR", "Flags: a 1 written clears one"),
            ("PCICR", "Pin change interrupts enabled, a port each"), ("PCIFR", "Flags: a 1 written clears one"), ("PCMSK0", "Port B's pins that count"),
            ("PCMSK1", "Port C's pins that count"), ("PCMSK2", "Port D's pins that count")]),
        ("A/D converter", false, [
            ("ADMUX", "The input and the reference"), ("ADCSRA", "Control and flags"), ("ADCSRB", "What starts a conversion"),
            ("ADCW", "The result (ADC)"), ("DIDR0", "Digital inputs turned off")]),
        ("Serial port (USART0)", false, [
            ("UCSR0A", "Flags"), ("UCSR0B", "Transmitter, receiver, and interrupts enabled"), ("UCSR0C", "The frame"), ("UBRR0", "Baud rate"),
            ("UDR0", "Data: a write sends a byte; the byte last received or written shows")]),
        ("SPI", false, [("SPCR", "Control"), ("SPSR", "Flags"), ("SPDR", "Data")]),
        ("Two-wire interface (I2C)", false, [
            ("TWCR", "Control"), ("TWSR", "Status and prescaler"), ("TWBR", "Bit rate"), ("TWDR", "Data"), ("TWAR", "The chip's own address"),
            ("TWAMR", "Address bits that do not matter")]),
        ("Analog comparator", false, [("ACSR", "Control and flags"), ("DIDR1", "Digital inputs turned off")]),
        ("EEPROM", false, [("EECR", "Control"), ("EEAR", "Address"), ("EEDR", "Data")]),
        ("Watchdog, sleep, and system", false, [
            ("WDTCSR", "Watchdog timer"), ("SMCR", "Sleep"), ("MCUCR", "Pull-ups and vectors"), ("MCUSR", "Why the chip was reset"), ("PRR", "Peripherals turned off"),
            ("CLKPR", "The clock's divider"), ("OSCCAL", "The internal oscillator's calibration"), ("SPMCSR", "Writing flash"),
            ("GPIOR0", "For the program's use"), ("GPIOR1", "For the program's use"), ("GPIOR2", "For the program's use")]),
    ];

    /// <summary>What the bits do, by the name without its digits and letters for the timer or channel where several share
    /// it: "TOIE" for TOIE0 to TOIE2.</summary>
    private static readonly Dictionary<string, string> BitMeanings = new()
    {
        ["CS"] = "Clock select: 000 stopped, 001 the system clock, 010 to 101 divided", ["WGM"] = "Mode: normal, CTC, or a PWM mode, with the other WGM bits",
        ["COMA"] = "What a match with compare A does to its pin", ["COMB"] = "What a match with compare B does to its pin", ["FOCA"] = "Force compare A", ["FOCB"] = "Force compare B",
        ["TOIE"] = "Overflow interrupt enable", ["OCIEA"] = "Compare A interrupt enable", ["OCIEB"] = "Compare B interrupt enable", ["ICIE"] = "Input capture interrupt enable",
        ["TOV"] = "Overflow: the count went back to 0", ["OCFA"] = "The count matched compare A", ["OCFB"] = "The count matched compare B", ["ICF"] = "Input captured",
        ["ICES"] = "Capture on a rising edge", ["ICNC"] = "Capture noise canceler", ["TSM"] = "Hold the prescaler reset", ["PSRSYNC"] = "Reset the prescaler of timers 0 and 1", ["PSRASY"] = "Reset the prescaler of timer 2",
        ["INT0"] = "INT0 (PD2) enable", ["INT1"] = "INT1 (PD3) enable", ["INTF"] = "The interrupt is waiting", ["PCIE"] = "Pin change interrupt enable", ["PCIF"] = "A pin changed",
        ["ISC"] = "00 low level, 01 any change, 10 falling edge, 11 rising edge",
        ["ADEN"] = "Converter on", ["ADSC"] = "Start a conversion; 1 until it is done", ["ADATE"] = "Start by itself (see ADTS)", ["ADIF"] = "Conversion done: a 1 written clears it", ["ADIE"] = "Interrupt enable",
        ["ADPS"] = "Clock divider: 111 divides by 128", ["ADTS"] = "What starts a conversion: 000 the end of the last", ["MUX"] = "The input: 0000 is ADC0", ["REFS"] = "Reference: 00 AREF, 01 AVCC, 11 1.1 V", ["ADLAR"] = "Result to the left, for 8 bits in ADCH",
        ["ACME"] = "The comparator uses the converter's input",
        ["RXC"] = "A byte has arrived", ["TXC"] = "The last byte has gone", ["UDRE"] = "Ready for the next byte to send", ["FE"] = "Frame error", ["DOR"] = "A received byte was lost", ["UPE"] = "Parity error", ["UX"] = "Double speed", ["MPCM"] = "Several processors on the line",
        ["RXCIE"] = "Receive interrupt enable", ["TXCIE"] = "Transmit complete interrupt enable", ["UDRIE"] = "Ready to send interrupt enable", ["RXEN"] = "Receiver on", ["TXEN"] = "Transmitter on", ["UCSZ"] = "Data bits: 011 is 8", ["RXB"] = "Ninth bit received", ["TXB"] = "Ninth bit to send",
        ["UMSEL"] = "00 asynchronous", ["UPM"] = "Parity: 00 none, 10 even, 11 odd", ["USBS"] = "Two stop bits", ["UCPOL"] = "Clock polarity",
        ["SPIE"] = "Interrupt enable", ["SPE"] = "SPI on", ["DORD"] = "Low bit first", ["MSTR"] = "Master", ["CPOL"] = "Clock high when idle", ["CPHA"] = "Sample on the second edge", ["SPR"] = "Clock divider", ["SPIF"] = "Transfer done", ["WCOL"] = "Written during a transfer", ["SPIX"] = "Double speed",
        ["TWINT"] = "Done, waiting for the program: a 1 written goes on", ["TWEA"] = "Acknowledge", ["TWSTA"] = "Send a start", ["TWSTO"] = "Send a stop", ["TWWC"] = "Written too early", ["TWEN"] = "Interface on", ["TWIE"] = "Interrupt enable", ["TWS"] = "Status", ["TWPS"] = "Prescaler", ["TWGCE"] = "Answer general calls",
        ["ACD"] = "Comparator off", ["ACBG"] = "Compare with the 1.1 V reference", ["ACO"] = "The comparator's output", ["ACI"] = "Interrupt flag", ["ACIE"] = "Interrupt enable", ["ACIC"] = "The output captures timer 1", ["ACIS"] = "What sets ACI: 00 a change, 10 a fall, 11 a rise",
        ["EERE"] = "Read", ["EEPE"] = "Write, after EEMPE", ["EEMPE"] = "Allow a write in the next 4 cycles", ["EERIE"] = "Interrupt enable", ["EEPM"] = "Erase and write, or one of them",
        ["WDIF"] = "The watchdog's interrupt is waiting", ["WDIE"] = "Watchdog interrupt enable", ["WDCE"] = "Allow a change in the next 4 cycles", ["WDE"] = "Watchdog reset enable", ["WDP"] = "Time-out",
        ["SE"] = "SLEEP works", ["SM"] = "Sleep mode: 000 idle, 010 power-down", ["PUD"] = "All pull-ups off", ["IVSEL"] = "Interrupt vectors in the boot section", ["IVCE"] = "Allow IVSEL to change",
        ["PORF"] = "Power-on", ["EXTRF"] = "The RESET pin", ["BORF"] = "Low supply voltage", ["WDRF"] = "The watchdog",
    };

    /// <summary>The bits that a 1 written clears.</summary>
    private static readonly Dictionary<string, int> FlagBits = new()
    {
        ["TIFR0"] = 0x07, ["TIFR1"] = 0x27, ["TIFR2"] = 0x07, ["EIFR"] = 0x03, ["PCIFR"] = 0x07, ["ADCSRA"] = 0x10, ["UCSR0A"] = 0x40,
        ["TWCR"] = 0x80, ["ACSR"] = 0x10, ["WDTCSR"] = 0x80,
    };

    public static IReadOnlyList<Peripheral> Build(AvrDeviceNames names) =>
        Groups.Select(group => new Peripheral(group.Name, group.Open, group.Registers.Select(entry => Register(names, entry.Register, entry.Meaning)).ToArray())).ToArray();

    private static PeripheralRegister Register(AvrDeviceNames names, string name, string meaning)
    {
        var register = names.Registers.First(register => name == register.Name);
        bool port = name.StartsWith("PIN", StringComparison.Ordinal) || name.StartsWith("DDR", StringComparison.Ordinal) || name.StartsWith("PORT", StringComparison.Ordinal);
        // A register of numbered bits (TCNT0_0 to TCNT0_7, SPDR0 to SPDR7) holds a number; a port's bits are its pins.
        bool number = 2 == register.Size || 0 == register.Bits.Count || (!port && !name.StartsWith("PCMSK", StringComparison.Ordinal) && 1 == register.Bits.Select(bit => Stem(bit.Name)).Distinct().Count()
            && 4 <= register.Bits.Count);
        return new PeripheralRegister(name, register.Address, 8 * register.Size, meaning, number ? []
            : register.Bits.GroupBy(bit => bit.Bit).Select(same => same.First()).OrderByDescending(bit => bit.Bit)
                .Select(bit => new PeripheralBit(bit.Name, bit.Bit, Meaning(bit.Name))).ToArray(), FlagBits.GetValueOrDefault(name));
    }

    private static string Meaning(string bit) => BitMeanings.TryGetValue(bit, out string? own) ? own : BitMeanings.GetValueOrDefault(Stem(bit), "");

    private static string Stem(string name) => string.Concat(name.Where(c => !char.IsAsciiDigit(c) && '_' != c));
}
