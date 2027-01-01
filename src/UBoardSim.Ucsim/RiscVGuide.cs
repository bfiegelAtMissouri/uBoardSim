// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Ucsim;

/// <summary>"Using uCSim" with the ESP32-C3: its own topics, and those of <see cref="AppGuide"/> that hold for every
/// processor.</summary>
public static class RiscVGuide
{
    public static readonly GuideTopic[] Topics =
    [
        new("Getting started",
            "1. Type a program in the Source tab, or open one with Open (Ctrl+L). New (Ctrl+N) starts an empty program.\n" +
            "2. Press Assemble (F7). If the program has an error, the List View shows it under its line and the status bar " +
            "names the first one; fix it in the Source tab and assemble again.\n" +
            "3. Press Step (Space or F11) to run one instruction, or Run (F10) to run until the program ends, a breakpoint, or " +
            "an error. Back (Shift+F11) undoes the last instruction.\n" +
            "4. Watch the registers (RV32IMC CPU), your variables (Variable Watch), memory, and the stack.\n" +
            "5. Reset loads the program and starts it again.\n" +
            "Save (Ctrl+S) keeps the program; Save LST keeps the listing, which any editor can print."),

        new("Writing a program",
            "Programs are written as for the GNU assembler, which ESP-IDF and the Arduino tools use:\n" +
            "        .global main\n" +
            "main:   li   a0, 25         # a comment\n" +
            "        ret                 # the program ends\n" +
            "A label ends with a colon. Operands have commas between them, and the first is the destination, except in a store. " +
            "Everything after # is a comment; ; does not start one.\n" +
            "The program starts at main, or at the first instruction when no main is .global. The chip is then as ESP-IDF's start-up code " +
            "leaves it: the CPU runs at 160 MHz, sp points to the end of SRAM, .bss is 0, the watchdogs are off, and interrupts are " +
            "off. The program ends when main returns (ret), or at a loop that nothing interrupts (done: j done), unless the LED PWM controller " +
            "still drives a pin, a byte is still on its way out of the serial port, or a watchdog will reset the chip.\n" +
            "In ESP-IDF the function is app_main, which uCSim takes too.\n" +
            "The editor colors each part of a line: labels, instructions, directives, operands, and comments, with a word it " +
            "does not know in red. Pointing at an instruction shows its Help entry."),

        new("Registers and subroutines",
            "There are 32 registers of 32 bits, and no flags: a branch compares two registers itself (blt a0, a1, less).\n" +
            "• zero is always 0.\n" +
            "• a0 to a7 pass values to a subroutine, and a0 brings its result back.\n" +
            "• t0 to t6 are for any use. A subroutine may change them, and a0 to a7.\n" +
            "• s0 to s11 keep their values through a subroutine: one that uses them saves them on the stack first.\n" +
            "• ra has the return address, which jal and call put there and ret uses.\n" +
            "There is no push or pop. A subroutine that calls another saves ra like this:\n" +
            "work:   addi sp, sp, -16    # room on the stack\n" +
            "        sw   ra, 12(sp)\n" +
            "        jal  other\n" +
            "        lw   ra, 12(sp)\n" +
            "        addi sp, sp, 16     # and give it back\n" +
            "        ret"),

        new("Variables",
            "Variables go in SRAM, after .data when they start with a value, or after .bss when they start as 0:\n" +
            "        .data\n" +
            "total:  .word 1000          # 32 bits\n" +
            "count:  .byte 5             # 8 bits\n" +
            "        .bss\n" +
            "buffer: .space 16\n" +
            "        .text\n" +
            "The program's code follows .text again. Put .balign 4 before a .word that follows bytes.\n" +
            "la a0, total takes the address, lw a1, 0(a0) reads the word there, and sw a1, 0(a0) writes it. lb and lbu read a byte, " +
            "lh and lhu a halfword; lb and lh extend it with its sign. A value has its lowest byte first in memory.\n" +
            "Constants go after .section .rodata, in flash."),

        new("Macros and included files",
            "A macro is a group of instructions with a name:\n" +
            "        .macro  wait count\n" +
            "        li      t0, \\count\n" +
            "1:      addi    t0, t0, -1\n" +
            "        bnez    t0, 1b\n" +
            "        .endm\n" +
            "        wait    100\n" +
            "Each use puts its instructions in the program again, with the values in place of \\count; the List View shows them with + before " +
            "them, and Step goes through them. A label in a macro ends in \\@, which differs at each use, or is a number, such as 1:. After .altmacro, LOCAL names such labels: LOCAL top.\n" +
            ".rept 4 to .endr repeats lines, and .if to .endif assembles them on a condition. .include \"macros.inc\" brings in a file " +
            "from the folder of your program, which has to be saved first."),

        new("Pins and other I/O registers",
            "I/O registers are memory addresses, and #include gives their names from ESP-IDF: #include \"soc/gpio_reg.h\" for the pins. Load the " +
            "register's address, and read or write a whole word (lw, sw):\n" +
            "        li   a0, GPIO_ENABLE_W1TS_REG\n" +
            "        li   a1, 1 << 10    # GPIO10\n" +
            "        sw   a1, 0(a0)      # make it an output\n" +
            "        li   a0, GPIO_OUT_W1TS_REG\n" +
            "        sw   a1, 0(a0)      # and high\n" +
            "The registers that end in W1TS set the bits that are 1 and leave the others, and those in W1TC clear them. GPIO_IN_REG reads " +
            "the pins. GPIO4 to GPIO7 start as JTAG's pins: before using one, set its function to 1 in its IO_MUX register. GPIO11 to " +
            "GPIO17 belong to the flash chip.\n" +
            "Some peripherals have no clock at the start, such as the LED PWM controller: set its bit in SYSTEM_PERIP_CLK_EN0_REG " +
            "(soc/system_reg.h) first.\n" +
            "The I/O Registers panel has each register's bits. In ESP-IDF, soc/timer_group_reg.h, soc/systimer_reg.h, and " +
            "soc/usb_serial_jtag_reg.h work only in C files; uCSim takes them in assembly too."),

        new("Interrupts",
            "Every interrupt and error goes to a table of jumps, whose address the program puts in mtvec. An interrupt n jumps to the nth " +
            "entry, and an error (an exception) to the first:\n" +
            "        .balign 256\n" +
            "        .option push\n" +
            "        .option norvc       # each entry has 4 bytes\n" +
            "table:  j error\n" +
            "        j tick              # interrupt 1\n" +
            "        .option pop\n" +
            "To use one:\n" +
            "1. la a0, table and csrw mtvec, a0.\n" +
            "2. Send the peripheral's interrupt to a number from 1 to 31, in its MAP register, such as INTERRUPT_CORE0_GPIO_INTERRUPT_PRO_MAP_REG.\n" +
            "3. Give that number a priority (INTERRUPT_CORE0_CPU_INT_PRI_1_REG for 1) and enable it (INTERRUPT_CORE0_CPU_INT_ENABLE_REG).\n" +
            "4. Enable the interrupt in the peripheral.\n" +
            "5. csrsi mstatus, 8 turns interrupts on.\n" +
            "The routine saves every register that it changes, clears the cause in the peripheral, and ends in mret. Step shows the " +
            "interrupt as a step of its own. GPIO9 above the List View holds that pin low until pressed again, as a button to ground does; " +
            "GPIO9 has its pull-up on from the start."),

        new("Serial Port",
            "The Serial Port panel is a terminal on UART0: what the program writes to UART_FIFO_REG(0) shows there as text, or in hex. Under " +
            "its title are the port's pins, the baud rate, and the frame (8N1 is 8 data bits, no parity, 1 stop bit), which start as " +
            "ESP-IDF sets them: 115,200 baud, 8N1. Type a text and press Send, and it arrives on GPIO20 (U0RXD) bit by bit as the program " +
            "runs. UART_STATUS_REG(0) says how many bytes wait to be read (its lowest 8 bits) and to be sent (bits 16 to 23). Each " +
            "direction holds 128 bytes; more are lost.\n" +
            "The panel has the chip's other ports too. UART1 has no pins until the program gives it some, and starts without a clock:\n" +
            "1. Set SYSTEM_UART1_CLK_EN in SYSTEM_PERIP_CLK_EN0_REG.\n" +
            "2. Write the clock to UART_CLK_CONF_REG(1), and its divider to UART_CLKDIV_REG(1): 0x03700000 and 0x0030015B are UART0's, for 115,200 baud.\n" +
            "3. To send on GPIO5, write U1TXD_OUT_IDX to GPIO_FUNC5_OUT_SEL_CFG_REG, set bit 5 in GPIO_ENABLE_W1TS_REG, and choose " +
            "function 1 in IO_MUX_GPIO5_REG.\n" +
            "4. To receive on GPIO4, write GPIO_SIG9_IN_SEL | 4 to GPIO_FUNC9_IN_SEL_CFG_REG, and choose function 1 with FUN_IE in " +
            "IO_MUX_GPIO4_REG.\n" +
            "USB Serial/JTAG is the port that a board's USB connector has. Write bytes to USB_SERIAL_JTAG_EP1_REG, then " +
            "USB_SERIAL_JTAG_WR_DONE to USB_SERIAL_JTAG_EP1_CONF_REG to send them; it has no baud rate."),

        new("Pin Scope",
            "The Pin Scope panel draws up to four pins over time, with their frequency, duty cycle, and period: choose the pins " +
            "and the time span. It shows the LED PWM controller's wave on the pin it is sent to, a serial frame on GPIO21 (U0TXD), or a level " +
            "that a program sets."),

        new("The Last and Next lines",
            "Under the List View, Next says what the next instruction does; Explain opens it in the Help tab.\n" +
            "After each Step, Last says what the instruction did: the registers and memory it changed, and for a branch, whether it was taken.\n" +
            "la, call, and li with a large number are two instructions, so they take two steps. The Last line gives each its own name."),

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
            "uCSim stops at mistakes that a real chip runs through without a sign, or that restart it:\n" +
            "• A register or flag that has no value yet: a real chip starts with anything in it, though the panel shows 0. Load it first (li t0, 0).\n" +
            "• The program ran into its data, or ran on into a subroutine: end main with ret before them.\n" +
            "• ret returns to a place that a call has returned to already: a call puts its return address in ra. A routine that calls another saves " +
            "ra on the stack first.\n" +
            "• Reading from uninitialized memory: the program read a place of SRAM or of the stack that it never wrote, or read past the end of its table.\n" +
            "• The program ran past its end: there is no instruction there. End main with ret, or with a loop.\n" +
            "• Nothing to read or write at an address: usually a register that does not have the address the program meant.\n" +
            "• Writing to flash: a variable is in .text or .section .rodata.\n" +
            "• Stack overflow: the stack has grown down into the variables, usually from a subroutine that calls itself.\n" +
            "• Stack underflow: the program took more from the stack than it put there.\n" +
            "• A peripheral that has no clock, or a byte or halfword written to an I/O register: on the chip nothing happens.\n" +
            "• An instruction that the core does not have. A program that sets mtvec gets these errors in its own routine instead, as on the chip."),

        new("Registers, variables, memory, and the stack",
            "Values can be typed over in the CPU panel, Variable Watch, and Memory (double-click a byte). Base shows them in hex, decimal, or " +
            "binary; 0x in front of a number means hex in any base.\n" +
            "The Memory panel shows one of five memories: Data (SRAM, from 0x3FC80000), Program (flash, from 0x42000000), Constants " +
            "(flash, from 0x3C100000), RTC memory (from 0x50000000), and Code (SRAM at its addresses for code, from 0x40380000). Faded bytes were never written.\n" +
            "The stack starts at the end of SRAM, 0x3FCE0000, and grows down. sp points at the last word put on it."),

        new("Cycles and timing",
            "The status bar counts the instructions and the cycles of 160 MHz since the program started, so 160,000 cycles are 1 ms. Cycles (under the List " +
            "View) shows each instruction's cycles after its bytes, for example 1~; for a branch it is the count when it is not taken, and 2 " +
            "more when it is.\n" +
            "The counts are those measured on an ESP32-C3. The program is in flash, which the chip reads through a cache, 32 bytes at a time: " +
            "the first time an instruction runs it can wait for the flash, about 1 microsecond, and afterward it does not. An instruction that " +
            "uses the value a load has just read waits 1 cycle."),

        new("The cache",
            "Flash is slow, so the CPU reads the program and its constants through a cache of 16 KB. The Cache panel shows it. It has 64 sets of 8 lines, and a line is 32 bytes. " +
            "An address says where to look: its lowest bits are the byte in the line, the next ones the set, and the rest the tag, which " +
            "tells the lines of a set apart.\n" +
            "A miss waits for flash, over a hundred cycles, and brings the whole line. The instructions after it hit, but can wait for their part of the line while it arrives. In a full set, it replaces the line that came first.\n" +
            "A loop misses the first time around and hits after that. When a program uses more lines of one set than the set has, they push " +
            "one another out, and miss again."),

        new("Code in SRAM",
            "A subroutine can be in SRAM, where it does not need the cache:\n" +
            "        .section .iram1, \"ax\"\n" +
            "fast:   addi    a0, a0, 1\n" +
            "        ret\n" +
            "        .text\n" +
            "The start-up code copies it there before main, and the variables come after it. The Cache panel counts no reads while it runs, but its " +
            "constants in .rodata are still in flash. Call it with call: jal and j do not reach from flash to SRAM. ESP-IDF's IRAM_ATTR does the same " +
            "for a C function, such as an interrupt routine that must never wait for flash."),

        new("RTC memory and deep sleep",
            "In deep sleep the chip turns off SRAM, and when it wakes, the program starts again at main. The 8 KB of RTC memory keep their values:\n" +
            "        .section .rtc.data, \"aw\"\n" +
            "starts: .word   0\n" +
            "        .text\n" +
            "A program that adds 1 to starts each time counts how often it woke. .rtc.bss is for variables that start at 0, and .rtc.text, with \"ax\", for code. " +
            "A reset sets them again; variables in .rtc_noinit are never set, so they keep their values in a reset too, and hold nothing to rely on at power-on. " +
            "The memory gives 4 bytes every 2 cycles, so most code runs slower there than in SRAM. " +
            "soc/rtc_cntl_reg.h has the names of the registers that set the alarm and start the sleep; the manual has a whole program. In ESP-IDF, RTC_DATA_ATTR puts a C variable there."),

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
