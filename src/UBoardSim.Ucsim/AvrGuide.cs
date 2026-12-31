// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Ucsim;

/// <summary>"Using uCSim" with the ATmega328P: its own topics, and those of <see cref="AppGuide"/> that hold for every
/// processor.</summary>
public static class AvrGuide
{
    public static readonly GuideTopic[] Topics =
    [
        new("Getting started",
            "1. Type a program in the Source tab, or open one with Open (Ctrl+L). New (Ctrl+N) starts an empty program.\n" +
            "2. Press Assemble (F7). If the program has an error, the List View shows it under its line and the status bar " +
            "names the first one; fix it in the Source tab and assemble again.\n" +
            "3. Press Step (Space or F11) to run one instruction, or Run (F10) to run until the program ends, a breakpoint, or " +
            "an error. Back (Shift+F11) undoes the last instruction.\n" +
            "4. Watch the registers (AVR CPU), your variables (Variable Watch), memory, and the stack.\n" +
            "5. Reset loads the program and starts it again.\n" +
            "Save (Ctrl+S) keeps the program; Save LST keeps the listing, which any editor can print."),

        new("Writing a program",
            "Programs are written as for the GNU assembler, which the Arduino tools use, so a .S file works in both. The first " +
            "line is #include <avr/io.h>, which gives the names of the chip's registers and bits. Then:\n" +
            "        .global main\n" +
            "main:   ldi  r16, 25        ; a comment\n" +
            "        ret                 ; the program ends\n" +
            "A label ends with a colon. Operands have commas between them. Everything after ; is a comment.\n" +
            "With .global main, the program starts at main, after start-up code that sets the stack pointer and that the listing " +
            "does not show. The program ends when main returns (ret), or at a loop that nothing interrupts (done: rjmp done), unless a timer still " +
            "drives a pin, a byte is still on its way out of the serial port, or the watchdog will reset the chip.\n" +
            "The editor colors each part of a line: labels, instructions, directives, operands, and comments, with a word it " +
            "does not know in red. Pointing at an instruction shows its Help entry."),

        new("Variables",
            "Variables go in SRAM, after .data when they start with a value, or after .section .bss when they do not:\n" +
            "        .global __do_copy_data\n" +
            "        .data\n" +
            "count:  .byte 5\n" +
            "total:  .word 1000\n" +
            "        .section .bss\n" +
            "buffer: .space 16\n" +
            "        .text\n" +
            "The program's code follows .text again. .global __do_copy_data makes the start-up code copy the values from flash, " +
            "and .global __do_clear_bss makes it clear .bss. Without the first, the assembler warns: SRAM would not have the values.\n" +
            "lds r24, count reads a byte and sts count, r24 writes it. A word has its low byte first: total and total+1."),

        new("Macros and included files",
            "A macro is a group of instructions with a name:\n" +
            "        .macro  wait count\n" +
            "        ldi     r18, \\count\n" +
            "1:      dec     r18\n" +
            "        brne    1b\n" +
            "        .endm\n" +
            "        wait    100\n" +
            "Each use puts its instructions in the program again, with the values in place of \\count; the List View shows them with + before " +
            "them, and Step goes through them. A label in a macro ends in \\@, which differs at each use, or is a number, such as 1:. After .altmacro, LOCAL names such labels: LOCAL top.\n" +
            ".rept 4 to .endr repeats lines, and .if to .endif assembles them on a condition. .include \"macros.inc\" brings in a file " +
            "from the folder of your program, which has to be saved first. The names of <avr/io.h> are not replaced in it: a file that uses them needs #include \"macros.inc\" instead."),

        new("Ports and other I/O registers",
            "in and out reach the first 64 I/O registers, by their I/O address: out _SFR_IO_ADDR(PORTB), r16. sbi and cbi set " +
            "and clear one bit of the first 32: sbi _SFR_IO_ADDR(DDRB), DDB5. The other registers, such as TCCR1B and TIMSK0, " +
            "need lds and sts, without _SFR_IO_ADDR: sts TIMSK0, r16.\n" +
            "For a port, DDRB chooses which pins are outputs (1), PORTB gives an output's level or an input's pull-up, and PINB " +
            "reads the pins."),

        new("Interrupts",
            "An interrupt routine is a label with the interrupt's name, made .global, that ends in reti:\n" +
            "        .global TIMER0_OVF_vect\n" +
            "TIMER0_OVF_vect:\n" +
            "        push r24            ; save what it uses\n" +
            "        in   r24, _SFR_IO_ADDR(SREG)\n" +
            "        push r24\n" +
            "        ...\n" +
            "        pop  r24\n" +
            "        out  _SFR_IO_ADDR(SREG), r24\n" +
            "        pop  r24\n" +
            "        reti\n" +
            "The program enables the interrupt in the peripheral (TOIE0 in TIMSK0) and interrupts altogether with sei. Without " +
            ".global the interrupt never runs the routine; the assembler warns. INT0 and INT1 above the List View hold those " +
            "pins (PD2 and PD3) low until pressed again, as a button to ground does."),

        new("Serial Port",
            "The Serial Port panel is a terminal on USART0: what the program writes to UDR0 shows there as text, or in hex. Under " +
            "its title are the port's pins, whether the transmitter and receiver are on, the baud rate, and the frame (8N1 is 8 data " +
            "bits, no parity, 1 stop bit). Type a text and press Send, and it arrives on PD0 (RXD) bit by bit, at the baud rate " +
            "the program has set, as the program runs. As on the chip, the receiver must be on (RXEN0 in UCSR0B), and a program " +
            "that does not read UDR0 in time loses bytes."),

        new("Pin Scope",
            "The Pin Scope panel draws up to four pins over time, with their frequency, duty cycle, and period: choose the pins " +
            "and the time span. It shows a timer's wave on its OC pin (OC0A is PD6), a serial frame on PD1 (TXD), or a level that " +
            "a program sets. PB6 and PB7 hold the crystal, and PC6 is RESET, so they are not listed."),

        new("The Last and Next lines",
            "Under the List View, Next says what the next instruction does; Explain opens it in the Help tab.\n" +
            "After each Step, Last says what the instruction did: the registers and memory it changed, the flags that are now " +
            "different, and for a branch, whether it was taken."),

        new("Step, Back, Run, and Reset",
            "Step runs one instruction. An interrupt that is waiting is taken after it, so the next instruction is then the " +
            "routine's first. Run continues until the program ends; Settings has slower speeds that show each instruction.\n" +
            "Back undoes one instruction at a time, back to main or to the last change made by hand. uCSim runs the program again " +
            "from the start to get there, so Back is not offered after more than 20 million instructions."),

        new("Breakpoints",
            "An instruction breakpoint stops Run after that instruction: double-click (or double-tap) the instruction in the " +
            "List View and answer Yes. BKPT replaces its line number. Double-click it again to delete it.\n" +
            "A register or variable breakpoint stops Run when a value meets a condition: at the top of the List View, choose a " +
            "register or a variable, a condition (==, !=, >, <), and a hex value, and check Enabled."),

        new("When the program stops with an error",
            "uCSim stops at mistakes that a real chip runs through without a sign:\n" +
            "• A register or flag that has no value yet: a real chip starts with anything in it, though the panel shows 0. Load it first (ldi r16, 0), or clear the carry with clc.\n" +
            "• The program ran into its data, or ran on into a subroutine: end main with ret before them.\n" +
            "• ret went to an address that is no return address: a push without its pop, or a pop too many, in the subroutine.\n" +
            "• Nothing at an address: X, Y, or Z does not have the address the program meant.\n" +
            "• Reading from uninitialized memory: the program read a variable it never wrote, or read past the end of its table. A real chip's SRAM holds anything " +
            "at power-on. Write the variable first, or have .bss cleared.\n" +
            "• The program ran past its end: there is no instruction there. End main with ret, or with a loop.\n" +
            "• Stack overflow: the stack has grown down into the variables, usually from a push without its pop, or a subroutine " +
            "that calls itself.\n" +
            "• Stack underflow: a pop or ret with nothing on the stack.\n" +
            "• An instruction the ATmega328P does not have."),

        new("Registers, variables, memory, and the stack",
            "Values can be typed over in the CPU panel, Variable Watch, and Memory (double-click a byte). Base shows them in hex, decimal, or " +
            "binary; 0x in front of a number means hex in any base.\n" +
            "X, Y, and Z are r27:r26, r29:r28, and r31:r30 as 16-bit pointers.\n" +
            "The Memory panel shows one of three memories: Data (the registers from 0x0000, the I/O registers from 0x0020, and " +
            "SRAM from 0x0100), Program (flash), and EEPROM. Faded bytes were never written.\n" +
            "The stack starts at the end of SRAM, 0x08FF, and grows down. SP points at the free byte below the last one pushed."),

        new("Cycles and timing",
            "The status bar counts the instructions and clock cycles since main started. At 16 MHz a cycle is 62.5 ns, so 16,000 " +
            "cycles are 1 ms. Cycles (under the List View) shows each instruction's cycles after its bytes, for example 2~; for a " +
            "branch it is the count when it is not taken, and 1 more when it is."),

        new("Number Converter",
            "The Number Converter panel shows a number in every form: hex, unsigned decimal, signed decimal (8-bit and " +
            "16-bit), binary, and the ASCII character. Type it as the assembler writes numbers: 0x7F for hex, 0b01111111 for " +
            "binary, 0177 for octal, 'A' for a character, or 127 or -1 for decimal. A value from -128 to 255 is shown as a " +
            "byte, a larger one as a 16-bit word."),

        new("Files",
            "Open (Ctrl+L), Save (Ctrl+S), Save As (Ctrl+A or Ctrl+Shift+S), and Recent (the files used most recently). Save LST " +
            "(Ctrl+P or Ctrl+T) saves the listing."),

        .. AppGuide.Topics.Where(topic => topic.Title is "Keyboard shortcuts" or "Checking an exercise" or "Licenses"),
    ];
}
