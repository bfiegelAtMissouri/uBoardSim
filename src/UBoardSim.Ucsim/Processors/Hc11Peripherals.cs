// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: M68HC11 Reference Manual (M68HC11RM Rev. 6.1), and the register map in the M68HC11E Series Programming
// Reference Guide (M68HC11ERG).

using UBoardSim.Mc68hc11;

namespace UBoardSim.Ucsim.Processors;

/// <summary>The 68HC11's control registers ($1000-$103F) by peripheral, with their names and bits in the manual.</summary>
internal static class Hc11Peripherals
{
    public const string AnalogName = "A/D converter";

    private const string StoredOnly = "These registers only hold what is written.";

    /// <summary>A register: its bits from bit 7 to bit 0, separated by "|", are "-" where there is none, and what a bit does
    /// follows its name and "=".</summary>
    private readonly record struct Entry(int Offset, string Meaning, string Bits = "", int Flags = 0, int Width = 8);

    private static readonly (string Name, bool Open, string Note, Entry[] Registers)[] Groups =
    [
        ("Port A", true, "", [new(IoPorts.PORTA, "PA2-PA0 are inputs, PA6-PA3 outputs, and PA7 either (DDRA7 in PACTL)", Numbered("PA"))]),
        ("Port B", true, "", [new(IoPorts.PORTB, "Outputs only", Numbered("PB"))]),
        ("Port C", true, "", [
            new(IoPorts.PORTC, "The pins; a write sets the outputs", Numbered("PC")),
            new(IoPorts.DDRC, "Data direction: 1 makes the pin an output, 0 an input", Numbered("DDRC")),
            new(IoPorts.PORTCL, "Port C as an edge on STRA latched it", Numbered("PCL")),
            new(IoPorts.PIOC, "Parallel I/O control: STRA, STRB, and the handshakes",
                "STAF=An edge came on STRA. Read PIOC, then PORTCL, to clear it|STAI=Interrupt enable for STAF|CWOM=Port C open drain|HNDS=Handshake|OIN=Output handshake|PLS=STRB pulses|EGA=The edge of STRA that counts: 1 rising, 0 falling|INVB=STRB active high")]),
        ("Port D", true, "", [
            new(IoPorts.PORTD, "The pins; a write sets the outputs", Numbered("PD", 5)),
            new(IoPorts.DDRD, "Data direction: 1 makes the pin an output, 0 an input", Numbered("DDRD", 5))]),
        ("Port E", true, "", [new(IoPorts.PORTE, "Inputs only", Numbered("PE"))]),
        ("Main timer", false, "An output compare sets its flag, and changes its pin as TCTL1, or OC1M and OC1D, say: OC2 is PA6, OC3 PA5, OC4 PA4, and OC5 PA3.", [
            new(IoPorts.TCNTH, "The count, which only the timer changes", Width: 16),
            new(0x16, "Output compare 1", Width: 16), new(0x18, "Output compare 2", Width: 16), new(0x1A, "Output compare 3", Width: 16),
            new(0x1C, "Output compare 4", Width: 16), new(0x1E, "Output compare 5, or input capture 4 (I4/O5 in PACTL)", Width: 16),
            new(0x10, "The count at input capture 1 (PA2)", Width: 16), new(0x12, "The count at input capture 2 (PA1)", Width: 16), new(0x14, "The count at input capture 3 (PA0)", Width: 16),
            new(0x20, "What the output compares do to their pins: 01 toggle, 10 clear, 11 set, 00 nothing", "OM2|OL2|OM3|OL3|OM4|OL4|OM5|OL5"),
            new(IoPorts.TCTL2, "The input captures' edges: 01 rising, 10 falling, 11 both", "EDG4B|EDG4A|EDG1B|EDG1A|EDG2B|EDG2A|EDG3B|EDG3A"),
            new(IoPorts.TMSK1, "Interrupts enabled", "OC1I|OC2I|OC3I|OC4I|I4/O5I|IC1I|IC2I|IC3I"),
            new(IoPorts.TFLG1, "Flags: a 1 written clears one", "OC1F|OC2F|OC3F|OC4F|I4/O5F|IC1F|IC2F|IC3F", 0xFF),
            new(IoPorts.TMSK2, "Interrupts enabled, and the timer's prescaler",
                "TOI=Timer overflow interrupt enable|RTII=Real-time interrupt enable|PAOVI=Pulse accumulator overflow interrupt enable|PAII=Pulse accumulator input interrupt enable|-|-|PR1=Prescaler: 00 divides by 1, 01 by 4, 10 by 8, 11 by 16|PR0=Prescaler: 00 divides by 1, 01 by 4, 10 by 8, 11 by 16"),
            new(IoPorts.TFLG2, "Flags: a 1 written clears one", "TOF=TCNT went from $FFFF to 0|RTIF=The real-time interrupt's period passed|PAOVF=PACNT went from $FF to 0|PAIF=An edge on PA7|-|-|-|-", 0xF0),
            new(0x0B, "A 1 written makes an output compare act on its pin now, without its flag. It reads 0", "FOC1|FOC2|FOC3|FOC4|FOC5|-|-|-"),
            new(0x0C, "The pins output compare 1 changes", "OC1M7|OC1M6|OC1M5|OC1M4|OC1M3|-|-|-"),
            new(0x0D, "What output compare 1 puts on them", "OC1D7|OC1D6|OC1D5|OC1D4|OC1D3|-|-|-")]),
        ("Pulse accumulator and real-time interrupt", false, "", [
            new(IoPorts.PACTL, "Control",
                "DDRA7=PA7's direction: 1 output|PAEN=Pulse accumulator on|PAMOD=0 counts edges, 1 counts time while PA7 is at its gate level|PEDGE=0 falling edges or a high gate, 1 rising edges or a low gate|DDRA3=PA3's direction; not simulated, PA3 is an output|I4/O5=1 makes TI4/O5 input capture 4|RTR1=Real-time interrupt period: 2^13 E cycles times 1, 2, 4, or 8|RTR0=Real-time interrupt period: 2^13 E cycles times 1, 2, 4, or 8"),
            new(IoPorts.PACNT, "The count")]),
        ("Serial communications interface (SCI)", false, "TxD is PD1, and RxD is PD0; the Serial Port panel is the terminal on them. To send, read SCSR until TDRE is 1, then write SCDR. To clear RDRF, read SCSR, then SCDR.", [
            new(0x2B, "Baud rate: 2 MHz / 16 / 1, 3, 4, or 13 (SCP) / 2 to the power SCR. $30 is 9615 baud", "TCLR|-|SCP1|SCP0|RCKB|SCR2|SCR1|SCR0"),
            new(0x2C, "Control 1", "R8=Ninth bit received|T8=Ninth bit to send|-|M=1 makes 9 data bits|WAKE|-|-|-"),
            new(0x2D, "Control 2", "TIE=TDRE interrupt enable|TCIE=TC interrupt enable|RIE=RDRF interrupt enable|ILIE=IDLE interrupt enable|TE=Transmitter on|RE=Receiver on|RWU=Receiver asleep|SBK=Send a break"),
            new(0x2E, "Status", "TDRE=Ready for the next byte to send|TC=The last byte has gone|RDRF=A byte has arrived|IDLE=The line is idle|OR=A received byte was lost|NF=Noise|FE=Frame error|-"),
            new(0x2F, "Data")]),
        ("Serial peripheral interface (SPI)", false, "The master: MISO is PD2, MOSI PD3, SCK PD4, and SS PD5. DDRD makes MOSI, SCK, and SS outputs; SS as an input held low is a mode fault. Nothing drives the chip as a slave.", [
            new(0x28, "Control", "SPIE=Interrupt enable|SPE=SPI on|DWOM=Port D open drain|MSTR=Master|CPOL=Clock high when idle|CPHA=Sample on the second edge|SPR1=Clock divider|SPR0=Clock divider"),
            new(0x29, "Status", "SPIF=Transfer done|WCOL=Written during a transfer|-|MODF=Another master|-|-|-|-"),
            new(0x2A, "Data")]),
        (AnalogName, false, "Set ADPU in OPTION first. A write to ADCTL starts four conversions of 32 E cycles each; 0 to 5 V is $00 to $FF.", [
            new(0x30, "Control and status", "CCF=Conversions done|-|SCAN=Convert again and again|MULT=Four channels in turn|CD=Channel|CC=Channel|CB=Channel|CA=Channel"),
            new(0x31, "Result 1"), new(0x32, "Result 2"), new(0x33, "Result 3"), new(0x34, "Result 4")]),
        ("System", false, StoredOnly + " ADPU turns the A/D converter on. CONFIG has the COP timer off (NOCOP is 1), as the chip's owner programs it.", [
            new(0x39, "Options", "ADPU=A/D converter on|CSEL=A/D and EEPROM clock|IRQE=IRQ on a falling edge|DLY=Wait after STOP|CME=Clock monitor on|-|CR1=COP period|CR0=COP period"),
            new(0x3A, "A write of $55, then $AA, resets the COP timer"),
            new(0x3C, "The mode, and the interrupt that comes first", "RBOOT|SMOD|MDA|IRV|PSEL3|PSEL2|PSEL1|PSEL0"),
            new(0x3D, "Where RAM and the registers are", "RAM3|RAM2|RAM1|RAM0|REG3|REG2|REG1|REG0"),
            new(0x3F, "Configuration", "-|-|-|-|NOSEC|NOCOP=COP timer off|ROMON=ROM on|EEON=EEPROM on"),
            new(0x3B, "EEPROM programming", "ODD|EVEN|-|BYTE|ROW|ERASE|EELAT|EEPGM"),
            new(0x35, "Block protect", "-|-|-|PTCON|BPRT3|BPRT2|BPRT1|BPRT0"),
            new(0x36, "EPROM programming")]),
    ];

    public static IReadOnlyList<Peripheral> List { get; } = Groups.Select(group =>
        new Peripheral(group.Name, group.Open, group.Registers.Select(Register).ToArray(), group.Note)).ToArray();

    private static string Numbered(string name, int highest = 7) =>
        string.Join('|', Enumerable.Range(0, 8).Reverse().Select(bit => highest < bit ? "-" : name + bit));

    private static PeripheralRegister Register(Entry entry)
    {
        string name = IoPorts.Names[entry.Offset];
        if (16 == entry.Width) name = name[..name.IndexOf(' ')]; // "TCNT high"
        var bits = 0 == entry.Bits.Length ? [] : entry.Bits.Split('|').Select((text, index) => (Fields: text.Split('=', 2), Position: 7 - index))
            .Where(bit => "-" != bit.Fields[0]).Select(bit => new PeripheralBit(bit.Fields[0], bit.Position, bit.Fields.ElementAtOrDefault(1) ?? "")).ToArray();
        return new PeripheralRegister(name, IoPorts.Base + entry.Offset, entry.Width, entry.Meaning, bits, entry.Flags);
    }
}
