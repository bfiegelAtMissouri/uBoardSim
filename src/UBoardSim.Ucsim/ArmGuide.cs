// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Ucsim;

/// <summary>"Using uCSim" with the RP2040: its own topics, and those of <see cref="AppGuide"/> that hold for every
/// processor.</summary>
public static class ArmGuide
{
    public static readonly GuideTopic[] Topics =
    [
        new("Getting started",
            "1. Type a program in the Source tab, or open one with Open (Ctrl+L). New (Ctrl+N) starts an empty program.\n" +
            "2. Press Assemble (F7). If the program has an error, the List View shows it under its line and the status bar " +
            "names the first one; fix it in the Source tab and assemble again.\n" +
            "3. Press Step (Space or F11) to run one instruction, or Run (F10) to run until the program ends, a breakpoint, or " +
            "an error. Back (Shift+F11) undoes the last instruction.\n" +
            "4. Watch the registers (Cortex-M0+ CPU), your variables (Variable Watch), memory, and the stack.\n" +
            "5. Reset loads the program and starts it again.\n" +
            "Save (Ctrl+S) keeps the program; Save LST keeps the listing, which any editor can print."),

        new("Writing a program",
            "Programs are written as for the GNU assembler, which the pico-sdk and the Arduino tools use:\n" +
            "        .syntax unified\n" +
            "        .global main\n" +
            "        .thumb_func\n" +
            "main:   movs r0, #25        @ a comment\n" +
            "        bx   lr             @ the program ends\n" +
            "A label ends with a colon. Operands have commas between them, and the first is the destination, except in a store. A " +
            "constant in an instruction has # before it. Everything after @ or // is a comment; ; does not start one.\n" +
            ".syntax unified goes at the top of the file. .thumb_func goes before main, before each interrupt's routine, and before a " +
            "subroutine whose address the program uses: it marks the label as a function of this core's instruction set, and the chip " +
            "faults at a call to an address without the mark.\n" +
            "The program starts at main, or at the first instruction when no main is .global. The chip is then as the pico-sdk's " +
            "start-up code leaves it: the CPU runs at 125 MHz, sp points to the end of SRAM, .bss is 0, every peripheral is out of " +
            "reset, and the timer counts microseconds. The program ends when main returns (bx lr), or at a loop that nothing " +
            "interrupts (done: b done), unless PWM or PIO still drives a pin, a byte is still on its way out of the serial port, or " +
            "the watchdog will reset the chip.\n" +
            "The editor colors each part of a line: labels, instructions, directives, operands, and comments, with a word it does not " +
            "know in red. Pointing at an instruction shows its Help entry."),

        new("Registers and subroutines",
            "There are 16 registers of 32 bits. Most instructions take only r0 to r7.\n" +
            "• r0 to r3 pass values to a subroutine, and r0 brings its result back. A subroutine may change them, and r12.\n" +
            "• r4 to r11 keep their values through a subroutine: one that uses them saves them on the stack first.\n" +
            "• sp (r13) is the stack pointer, and lr (r14) has the return address, which bl puts there. pc (r15) is the program " +
            "counter.\n" +
            "xPSR has the flags: N for a negative result, Z for zero, C for a carry (or no borrow), and V for a signed overflow. " +
            "Instructions whose names end with s set them, and cmp does nothing else; bne, blt, and the other branches decide by them.\n" +
            "A subroutine that calls another saves lr like this:\n" +
            "work:   push {r4, lr}\n" +
            "        bl   other\n" +
            "        pop  {r4, pc}       @ back to the caller\n" +
            "main is a subroutine too: if it calls another, it starts with push {lr} and ends with pop {pc}."),

        new("Variables",
            "Variables go in SRAM, after .data when they start with a value, or after .bss when they start as 0:\n" +
            "        .data\n" +
            "total:  .word 1000          @ 32 bits\n" +
            "count:  .byte 5             @ 8 bits\n" +
            "        .bss\n" +
            "buffer: .space 16\n" +
            "        .text\n" +
            "The program's code follows .text again. Put .balign 4 before a .word that follows bytes: a word must be at a multiple of " +
            "4, and a halfword at a multiple of 2, or the core faults.\n" +
            "ldr r0, =total takes the address, ldr r1, [r0] reads the word there, and str r1, [r0] writes it. ldrb and ldrh read a " +
            "byte and a halfword, and fill the rest with zeros. A value has its lowest byte first in memory.\n" +
            "ldr r0, =total puts the address into the program, after its last instruction, and loads it from there (a literal pool). " +
            "The List View shows those values. In a program of more than 1 KB, put .ltorg after a bx lr or a b, so that one is near " +
            "enough.\n" +
            "Constants go after .section .rodata, in flash."),

        new("Macros and included files",
            "A macro is a group of instructions with a name:\n" +
            "        .macro  wait count\n" +
            "        ldr     r0, =\\count\n" +
            "1:      subs    r0, #1\n" +
            "        bne     1b\n" +
            "        .endm\n" +
            "        wait    100\n" +
            "Each use puts its instructions in the program again, with the values in place of \\count; the List View shows them with + before " +
            "them, and Step goes through them. A label in a macro ends in \\@, which differs at each use, or is a number, such as 1:. After .altmacro, LOCAL names such labels: LOCAL top.\n" +
            ".rept 4 to .endr repeats lines, and .if to .endif assembles them on a condition. .include \"macros.inc\" brings in a file " +
            "from the folder of your program, which has to be saved first."),

        new("Pins and other I/O registers",
            "I/O registers are memory addresses. #include gives their names from the pico-sdk: hardware/regs/addressmap.h has each " +
            "peripheral's address, such as SIO_BASE, and a header of each peripheral, such as hardware/regs/sio.h, the offsets of its " +
            "registers. Give the pin its function, load the peripheral's address, and read or write a whole word (ldr, str):\n" +
            "        ldr  r0, =IO_BANK0_BASE + IO_BANK0_GPIO15_CTRL_OFFSET\n" +
            "        movs r1, #5         @ function 5 is SIO\n" +
            "        str  r1, [r0]\n" +
            "        ldr  r0, =SIO_BASE\n" +
            "        ldr  r1, =1 << 15   @ GPIO15\n" +
            "        str  r1, [r0, #SIO_GPIO_OE_SET_OFFSET]    @ make it an output\n" +
            "        str  r1, [r0, #SIO_GPIO_OUT_SET_OFFSET]   @ and high\n" +
            "SIO's registers that end in _SET set the bits that are 1 and leave the others, those in _CLR clear them, and those in " +
            "_XOR invert them. SIO_GPIO_IN reads the pins. The other peripherals have the same at other addresses: a write to a " +
            "register's address + 0x1000 inverts bits, + 0x2000 sets them, and + 0x3000 clears them.\n" +
            "A pin does nothing until IO_BANK0 gives it a function: 2 for the serial port, 4 for PWM, 5 for the program's own (SIO). A " +
            "pin starts with its pull-down on; PADS_BANK0 has its pull-up.\n" +
            "The I/O Registers panel has each register's bits."),

        new("Resets",
            "The chip starts with almost every peripheral held in reset, where its registers do not answer. The pico-sdk's start-up " +
            "code releases them all before main, and uCSim does the same, so a program can use a peripheral at once.\n" +
            "A program without that code releases each peripheral that it uses, IO_BANK0 and PADS_BANK0 for the pins among them. " +
            "RESETS_RESET has a bit for each one: clear it, and wait until RESETS_RESET_DONE has it:\n" +
            "        ldr  r0, =RESETS_BASE + 0x3000    @ a write here clears bits\n" +
            "        ldr  r1, =RESETS_RESET_TIMER_BITS\n" +
            "        str  r1, [r0]\n" +
            "        ldr  r0, =RESETS_BASE\n" +
            "wait:   ldr  r2, [r0, #RESETS_RESET_DONE_OFFSET]\n" +
            "        tst  r2, r1\n" +
            "        beq  wait\n" +
            "To write such a program, turn on Peripherals start in reset in Settings. uCSim stops with a message when a program uses a " +
            "peripheral that is in reset. Setting a bit in RESETS_RESET puts the peripheral back to how it started."),

        new("Interrupts",
            "An interrupt runs the routine whose address is in the vector table. The start-up code puts the program's routines there, " +
            "by their names: isr_irq0 to isr_irq31 for the peripherals' interrupts, isr_systick for SysTick, and isr_hardfault for the " +
            "program's errors. Each needs .global and .thumb_func:\n" +
            "        .global isr_irq13\n" +
            "        .thumb_func\n" +
            "isr_irq13:\n" +
            "        push {r4, lr}\n" +
            "Interrupts 0 to 3 are the timer's alarms, 4 is PWM, 13 the pins, 20 UART0, and 22 the ADC. hardware/regs/intctrl.h gives " +
            "the routines longer names, such as isr_io_bank0.\n" +
            "To use one:\n" +
            "1. Enable the interrupt in the peripheral.\n" +
            "2. Enable its number in the interrupt controller: write 1 << 13 to PPB_BASE + M0PLUS_NVIC_ISER_OFFSET " +
            "(hardware/regs/m0plus.h) for 13.\n" +
            "Interrupts are on from the start; cpsid i turns them off, and cpsie i on again.\n" +
            "The core saves r0 to r3, r12, lr, and the flags itself, so the routine is written as a subroutine: it saves r4 to r11 if " +
            "it changes them, and ends with bx lr or pop {pc}. It has to clear the cause in the peripheral, or it runs again at once. " +
            "Step shows the interrupt as a step of its own. GPIO15 above the List View holds that pin low until pressed again, as a " +
            "button to ground does; turn on the pin's pull-up, for else it is low all the time."),

        new("Serial Port",
            "The Serial Port panel is a terminal on UART0: what the program writes to UARTDR shows there as text, or in hex. Under its " +
            "title are the port's pins, the baud rate, and the frame (8N1 is 8 data bits, no parity, 1 stop bit). The program sets it " +
            "up:\n" +
            "1. Give a pin function 2 for TX (GPIO0, GPIO12, GPIO16, or GPIO28), and one for RX (GPIO1, GPIO13, GPIO17, or GPIO29).\n" +
            "2. The divider is 125,000,000 / (16 × baud), 67.817 for 115,200 baud: write the 67 to UARTIBRD, and the rest in 64ths, " +
            "52, to UARTFBRD.\n" +
            "3. Write 0x70 to UARTLCR_H for 8 data bits and the FIFOs, after the divider.\n" +
            "4. Write 0x301 to UARTCR to turn the port on.\n" +
            "Type a text and press Send, and it arrives on the RX pin bit by bit as the program runs. UARTFR has the flags: TXFF (bit " +
            "5) is 1 while there is no room for a byte to send, and RXFE (bit 4) while no byte has arrived. Each direction holds 32 " +
            "bytes; more are lost."),

        new("Pin Scope",
            "The Pin Scope panel draws up to four pins over time, with their frequency, duty cycle, and period: choose the pins and " +
            "the time span. It shows PWM's wave on its pins, a serial frame, or a level that a program sets."),

        new("The Last and Next lines",
            "Under the List View, Next says what the next instruction does; Explain opens it in the Help tab.\n" +
            "After each Step, Last says what the instruction did: the registers, memory, and flags it changed, and for a branch, " +
            "whether it was taken."),

        new("Step, Back, Run, and Reset",
            "Step runs one instruction, or takes one interrupt. Run continues until the program ends; Settings has slower speeds that show " +
            "each instruction.\n" +
            "Back undoes one instruction at a time, back to main or to the last change made by hand. uCSim runs the program again " +
            "from the start to get there, so Back is not offered after more than 10 million instructions."),

        new("Breakpoints",
            "An instruction breakpoint stops Run after that instruction: double-click (or double-tap) the instruction in the " +
            "List View and answer Yes. BKPT replaces its line number. Double-click it again to delete it.\n" +
            "A register or variable breakpoint stops Run when a value meets a condition: at the top of the List View, choose a " +
            "register or a variable, a condition (==, !=, >, <), and a hex value, and check Enabled. The values are compared as unsigned."),

        new("When the program stops with an error",
            "uCSim stops at mistakes that a real chip runs through without a sign, or answers with a HardFault:\n" +
            "• A register or flag that has no value yet: a real chip starts with anything in it, though the panel shows 0. Load it first (movs r0, #0).\n" +
            "• The program ran into its data, or ran on into a subroutine: end main with bx lr before them.\n" +
            "• bx returns to a place that a call has returned to already: bl puts its return address in lr. A routine that calls another starts " +
            "with push {lr} and ends with pop {pc}.\n" +
            "• Reading from uninitialized memory: the program read a place of SRAM or of the stack that it never wrote, or read past the end of its table.\n" +
            "• The program ran past its end: there is no instruction there. End main with bx lr, or with a loop.\n" +
            "• Nothing at an address: usually a register that does not have the address the program meant. An address near 0 is often " +
            "a register that was never given one.\n" +
            "• An address that is not a multiple of 4 for ldr and str, or of 2 for ldrh and strh.\n" +
            "• Writing to flash: a variable is in .text or .section .rodata.\n" +
            "• A branch to an address with bit 0 clear: .thumb_func is missing before the label, or the return address has changed.\n" +
            "• An interrupt without a routine: its label is missing, is misspelled, or is not .global.\n" +
            "• A peripheral that is in reset, or a byte or halfword written to an I/O register, which the chip copies to the rest of " +
            "the register.\n" +
            "• Stack overflow: the stack has grown down into the variables, usually from a subroutine that calls itself.\n" +
            "• Stack underflow: the program took more from the stack than it put there.\n" +
            "A program with an isr_hardfault gets the HardFaults in its own routine instead, as on the chip."),

        new("Registers, variables, memory, and the stack",
            "Values can be typed over in the CPU panel, Variable Watch, and Memory (double-click a byte). Base shows them in hex, decimal, or binary; " +
            "0x in front of a number means hex in any base. PRIMASK is 1 while interrupts are off, and once main has returned.\n" +
            "The Memory panel shows one of three memories: Data (SRAM, from 0x20000000), Program (flash, from 0x10000000), and " +
            "Constants (flash, from 0x10100000). The vector table is at the start of SRAM, and the variables follow it from " +
            "0x200000C0. Faded bytes were never written.\n" +
            "The stack starts at the end of SRAM, 0x20042000, and grows down. sp points at the last word put on it."),

        new("Cycles and timing",
            "The status bar counts the instructions and the cycles of 125 MHz since the program started, so 125,000 cycles are 1 ms. " +
            "Cycles (under the List View) shows each instruction's cycles after its bytes, for example 1~; for a conditional branch it " +
            "is the count when it is not taken, and 1 more when it is. A load or store takes 2 cycles, and 1 when it reaches the pins " +
            "in SIO. push, pop, ldm, and stm take 1 more for each register.\n" +
            "The program is in flash, which the chip reads through a cache, 8 bytes at a time: the first time an instruction runs it " +
            "can wait for the flash, and afterward it does not."),

        new("The cache",
            "Flash is slow, so the CPU reads the program and its constants through a cache of 16 KB. The Cache panel shows it. It has 1024 sets of 2 lines, and a line is 8 bytes. " +
            "An address says where to look: its lowest bits are the byte in the line, the next ones the set, and the rest the tag, which " +
            "tells the lines of a set apart.\n" +
            "A miss waits for flash, about 50 cycles, and brings one word of the line; the other word misses in its turn. The new line replaces one of its set at random.\n" +
            "A loop misses the first time around and hits after that. When a program uses more lines of one set than the set has, they push " +
            "one another out, and miss again."),

        new("Number Converter",
            "The Number Converter panel shows a number in every form: hex, unsigned decimal, signed decimal, binary, and the ASCII " +
            "character. Type it as the assembler writes numbers: 0x7F for hex, 0b01111111 for " +
            "binary, 0177 for octal, 'A' for a character, or 127 or -1 for decimal."),

        new("Files",
            "Open (Ctrl+L), Save (Ctrl+S), Save As (Ctrl+A or Ctrl+Shift+S), and Recent (the files used most recently). Save LST " +
            "(Ctrl+P or Ctrl+T) saves the listing."),

        .. AppGuide.Topics.Where(topic => topic.Title is "Keyboard shortcuts" or "Checking an exercise" or "Licenses"),
    ];
}
