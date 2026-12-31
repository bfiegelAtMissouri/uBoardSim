// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Ucsim;

/// <summary>One topic of "Using uCSim" on the Help tab.</summary>
public sealed record GuideTopic(string Title, string Text);

/// <summary>
/// "Using uCSim": how to use the app, listed first on the Help tab (before the directives and
/// the instructions). Each topic describes what the screen shows and what each control does.
/// </summary>
public static class AppGuide
{
    public static readonly GuideTopic[] Topics =
    {
        new("Getting started",
            "1. Type a program in the Source tab, or open one with Open (Ctrl+L). New (Ctrl+N) starts an empty program.\n" +
            "2. Choose the processor mode in Settings (the Settings button in the toolbar): Rug Warrior Expanded (the default) for the " +
            "Rug Warrior board, Full Memory for programs that do not use the I/O ports, Briefcase for programs that use the ports and the display.\n" +
            "3. Press Assemble (F7). If the program has an error, the List View shows it under its line and the status bar " +
            "names the first one; fix it in the Source tab and assemble again.\n" +
            "4. Press Step (Space or F11) to run one instruction, or Run (F10) to run until STOP, a breakpoint, or an error. " +
            "Back (Shift+F11) undoes the last instruction.\n" +
            "5. Watch the registers (M68HC11 CPU), your variables (Variable Watch), memory, and the stack on the right.\n" +
            "6. Reset reloads the program and starts it again.\n" +
            "Save (Ctrl+S) keeps the program; Save LST keeps the listing, which any editor can print."),

        new("Writing a program",
            "Each line has up to four fields: LABEL, MNEMONIC, OPERAND, and a comment. A label starts in column 1; " +
            "everything else starts after a tab or a space, so a line without a label starts with a tab. The operand ends at " +
            "the first space: write LDAA COUNT+1, not LDAA COUNT + 1. A * or ; in column 1 makes the line a comment, and a * or ; where the mnemonic would start (after a tab or a label) begins a comment.\n" +
            "The Source editor colors each field as the assembler reads it, a moment after you type: labels blue, " +
            "instructions purple, directives teal, operands brown, comments green, and an unknown mnemonic red. If a line's " +
            "colors are not what you meant, the assembler is not reading it the way you meant: an instruction typed in " +
            "column 1 turns blue like a label, and text after a stray space turns comment-green.\n" +
            "Tabs line up at every 8 columns; the Tab width in Settings changes this. Show tabs (Settings) draws each tab as → and each space as ·, to find a space " +
            "where a tab belongs. Pointing at an instruction or directive shows its Help entry."),

        new("Addressing modes",
            "The addressing mode says where an instruction finds its operand. The assembler chooses it from how the operand " +
            "is written; each instruction's Help entry lists the modes it has, with the opcode, bytes, and cycles of each.\n" +
            "• Inherent (INCA, TAB, RTS): no operand; the instruction names its register. Anything written after it is a " +
            "comment.\n" +
            "• Immediate (LDAA #5, LDX #TABLE): # means the operand is the value itself, stored in the instruction. Without " +
            "#, LDAA 5 reads memory at address 5. A store has no immediate mode (STAA #5 is an error).\n" +
            "• Direct (LDAA $10, LDAA V when V is at $00-$FF): the operand is a 1-byte address, $0000-$00FF. The instruction " +
            "is a byte shorter and a cycle faster than extended.\n" +
            "• Extended (LDAA $B000): a 2-byte address, anywhere in memory. A label defined later in the program is always " +
            "assembled as extended, because the assembler does not know its address yet. < before the operand forces direct " +
            "and > forces extended (LDAA <LATER, LDAA >V).\n" +
            "• Indexed (LDAA 3,X or LDAA 3,Y): the address is X (or Y) plus an unsigned offset of 0 to 255, so a pointer in X " +
            "walks through a table with INX. Y-indexed instructions start with an extra prebyte ($18), so they are a byte " +
            "longer and a cycle slower than X-indexed ones.\n" +
            "• Relative (BRA, BNE, BSR, ...): the branch target is stored as a signed offset from the next instruction, " +
            "-128 to +127 bytes. For a farther target, branch the other way around a JMP.\n" +
            "• Bit instructions (BSET, BCLR, BRSET, BRCLR): direct or indexed, followed by a mask, separated by spaces: " +
            "BSET $10 $80 sets bit 7 of $0010; BSET 2,X $01 sets bit 0 of X+2; BRSET $10 $80 HERE branches to HERE if bit 7 " +
            "is 1. A comma before the mask (BSET $10,$80) is an error.\n" +
            "With Cycles checked, the List View shows each instruction's cycles, and the Last line shows the address an " +
            "instruction read from."),

        new("Assembler messages",
            "Errors stop the program from assembling; warnings mark lines that assemble but probably do not do what was " +
            "meant.\n" +
            "In the Source editor, a line with an error has a red background and a line with a warning an amber one; the " +
            "word the message is about is underlined, and pointing at the line shows the message. After Assemble, the List " +
            "View shows each message under its line; double-click a message to select its line in the Source tab.\n" +
            "Many messages say what to do: \"Did you mean LDAA?\" for a misspelled mnemonic, \"Did you mean ONES? Labels are " +
            "case-sensitive\" for a label written in the wrong case, \"start the line with a tab\" for an instruction in " +
            "column 1, and \"remove the spaces inside the operand\" for LDAA # 5.\n" +
            "Strict Motorola syntax (Settings) changes only how the program is read: it accepts only Motorola's mnemonics " +
            "(CMPD, LDA, and STA are errors) and no spaces inside an operand field (FCB 0, 1 is an error)."),

        new("Step, Back, Run, and Reset",
            "Step (Space or F11) runs one instruction. Back (Shift+F11) undoes the last instruction: the registers, memory, " +
            "the stack, the ports, and the timer return to what they were, up to 10,000 instructions back (also after Run " +
            "stops). Editing a register, memory, or a variable starts the history again.\n" +
            "Run (F10 or F5) runs until STOP, a breakpoint, or an error; press it again (Stop) to stop. The speed list next " +
            "to Run sets how fast: Full speed, or 1,000, 100, 10, or 2 instructions per second. At 100 per second or slower " +
            "the List View follows the program, so you can watch a loop; at 10 per second or slower the Last line explains " +
            "each instruction as it runs.\n" +
            "Reset reloads the program into memory (restoring data the program changed) and sets PC from the reset vector " +
            "($FFFE-$FFFF), as the 68HC11 does. Assemble puts the first instruction's address in $FFFE unless the program " +
            "sets it (ORG $FFFE / FDB START). After Assemble, the program also starts at the reset vector. After " +
            "STOP, Reset is the way to run the program again.\n" +
            "STOP ends the program (Settings, on by default). On a real 68HC11, reset sets the S bit and STOP does nothing " +
            "while S is set; turn the setting off to run that way, and clear S (TPA, ANDA #$7F, TAP) before STOP."),

        new("The Last and Next lines",
            "Under the List View, Next says what the next instruction does; Explain opens it in the Help tab.\n" +
            "After each Step, Last says what the instruction just did and why the condition codes came out as they did, " +
            "for example: \"CMPA: A − M = $7F − $80 = $FF ... signed 127 − (−128) = 255, outside −128 to 127. N = 1 (bit 7 " +
            "of $FF), Z = 0 (the values differ), V = 1 (signed overflow), C = 1 (borrow).\" For a branch, it says which " +
            "flags the branch tests and why it was or was not taken."),

        new("Breakpoints",
            "An instruction breakpoint stops Run after that instruction: double-click (or double-tap) the instruction in the " +
            "List View and answer Yes. BKPT replaces its line number. Double-click it again to delete it.\n" +
            "A register or variable breakpoint stops Run when a value meets a condition: at the top of the List View, choose a " +
            "register or a variable, a condition (==, !=, >, <), and a hex value, and check Enabled. For example, " +
            "Register B == 0000 stops when B reaches 0."),

        new("When the program stops with an error",
            "The status bar names the instruction's address, says what most likely went wrong, and names the line. These errors can " +
            "stop a running program:\n" +
            "• Reading from uninitialized memory at xxxx: the program read a byte it never wrote, usually a variable reserved " +
            "with RMB that was not given a value first (in the Memory panel, never-written bytes are faded).\n" +
            "• Illegal opcode fetched at xxxx: the program ran into memory that holds no instruction, usually because it " +
            "has no STOP, or a branch or jump went somewhere outside the program.\n" +
            "• Stack-related instruction fetched at xxxx, but stack undefined: PSHA, PULA, JSR, RTS, or the like before the " +
            "stack was set up. Put LDS #$01FF (or another address) at the start of the program.\n" +
            "• Stack underflow: the program pulled more than it pushed, for example an RTS without a JSR, or a PULA too many.\n" +
            "• Trying to access memory at xxxx, but no memory mapped there: the address has no memory in this processor mode " +
            "(see Processor modes and the memory map).\n" +
            "• LDAA uses register X, which has no value yet (or another instruction, register, or flag): only S, X, and I in the CCR " +
            "have known values when a 68HC11 starts. The registers show 0, but a real chip can start with anything in them, so give " +
            "each one a value first. Saving a register on the stack and pulling it again is always allowed.\n" +
            "• This is data, not an instruction: the program ran into its own FCB or FDB values, usually because a STOP, RTS, or " +
            "branch is missing.\n" +
            "After STOP, the status bar also says when bytes are left on the stack: a push without a pull, or a subroutine that " +
            "never returned.\n" +
            "Back undoes instructions from there, to see how the program got to the error."),

        new("Registers, variables, memory, and the stack",
            "M68HC11 CPU: every register can be changed by typing over it, then Tab. The CCR bits are buttons. After typing SP, the bytes " +
            "above it that hold values count as on the stack, so you can try one PULX or RTS. Base: hex " +
            "switches the registers between hex, decimal, and binary.\n" +
            "Variable Watch: the variables the program reserves or defines (RMB, FCB, FDB). An FCB or FDB table shows one " +
            "row per byte or word (TABLE, TABLE+1, ...), up to 8 rows. Type over " +
            "a value to change it; Base switches between hex, decimal, and binary; a leading $ or % enters hex or binary in " +
            "any base. Add watches a byte or a word at any address.\n" +
            "Memory: 256 bytes at a time from the address you type. X = no memory at that address in this mode, faded = never " +
            "written, red = changed by the last step or run. To change a byte, double-click it, type the new value, and press " +
            "Enter. Show ASCII adds the bytes as characters. Clear sets every byte to $00 without loading the program again (Reset loads it).\n" +
            "Stack: the bytes from SP+1 up to the stack base, each labeled with what put it there (A, B, XH, XL, RetH, RetL, " +
            "CCR, ...)."),

        new("Processor modes and the memory map",
            "The processor mode (Settings) sets where there is memory:\n" +
            "• Full Memory: all 64 KB, for programs that do not use the I/O ports.\n" +
            "• Briefcase: internal RAM at $0000-$01FF, the control registers at $1000-$103F, and RAM at $C000-$FFFF. Ports " +
            "B and C and the display work only in this mode. ORG $B000, for example, has no memory here.\n" +
            "• Rug Warrior Bootstrap and Expanded: for the Rug Warrior robot board, with RAM at $0000-$01FF and $8000-$FFFF. " +
            "In Bootstrap mode the program starts at $0000. Rug Warrior Expanded is the default.\n" +
            "The Memory Map panel shows the current mode's regions and, after Assemble, where the program's code, data, and " +
            "RMB variables are. A block where the mode has no memory is red: move it with ORG."),

        new("I/O ports, the display, the keypad, and Pin Scope",
            "I/O Registers lists $1000-$103F by peripheral; click a title such as Main timer to open or fold it. Type a value in a " +
            "register's box, or click a bit to invert it. In TFLG1 and TFLG2 a click on a set flag clears it.\n" +
            "Ports A to E also show as LEDs; each bit is marked O (output) or I (input). Click an input LED to change " +
            "the level applied to that pin. Active High or Low sets whether a lit LED means 1 or 0. STRA applies one strobe " +
            "edge to port C (it latches PORTCL and sets STAF). In Briefcase mode the light STRB at port B is the strobe B pin: a write to PORTB makes it active for two cycles, low when INVB in PIOC is 0 and high when it is 1.\n" +
            "In Full Memory and the Rug Warrior modes, ports B and C are the external bus, so they read 0 and the display " +
            "does not change; choose Briefcase mode for programs that use them.\n" +
            "The display (Briefcase mode) shows four characters: a write to PORTB shows that character at the position given " +
            "by port C bits 1-0 (0 is the rightmost). PIOC must be $00 or $02, or the display shows Incorrect PIOC Setup and ignores writes to PORTB (PIOC is $03 after reset, so clear it first).\n" +
            "Keypad (Briefcase mode) attaches 16 keys to port C. Set DDRC to $0F: PC3-PC0 are the rows (outputs) and " +
            "PC7-PC4 the columns (inputs). Key k is in row PC(k / 4) and column PC(4 + k mod 4). To scan, drive one row " +
            "low and read PORTC: a column reads 0 when its key in that row is held, and 1 otherwise. A key is down only " +
            "while the mouse button holds it. With another DDRC value the keypad does nothing and shows DDRC is not set " +
            "properly!\n" +
            "Pin Scope draws up to four pins over time, with their frequency, duty cycle, and period."),

        new("Interrupts",
            "IRQ and XIRQ (at the top of the List View) hold the IRQ or XIRQ pin low until pressed again. IRQ is taken when the I bit is clear " +
            "(CLI); XIRQ when the X bit is clear (TAP can clear X; a program cannot set it again).\n" +
            "In Briefcase mode, each interrupt vector points to a 3-byte slot in RAM, as on the EVB: put a JMP to your routine " +
            "there, for example ORG $00EE then JMP ISR for IRQ ($00EB for RTI, $00F4 for SWI). In the other modes, set the " +
            "vector itself: ORG $FFF2 then FDB ISR. An interrupt routine ends with RTI, and the stack must be set up (LDS) " +
            "first.\n" +
            "The timer, the real-time interrupt, the output compares, and input captures request their interrupts when " +
            "enabled in TMSK1 or TMSK2; clear a flag by writing 1 to it in TFLG1 or TFLG2."),

        new("Differences from Wookie",
            "uCSim follows the Motorola M68HC11 Reference Manual. Wookie 2.3.6 differs from the manual in a few places, " +
            "so a program that depends on one of them can give a different result in Wookie:\n" +
            "• Some flags: in Wookie, TAB, TBA, and most forms of EOR never clear N (TAB and TBA never clear Z either), ASR always " +
            "clears V, the V flag of LSR and ROR is different, and BCLR leaves V unchanged.\n" +
            "• SBC with M = $FF and C = 1, DAA on a value that is not the sum of two BCD numbers, and ASR n,Y.\n" +
            "• Some cycle counts: for example, MUL takes 10 cycles; Wookie counts 11.\n" +
            "• The timer flags (TFLG1 and TFLG2) are $00 after reset; in Wookie they start with other values.\n" +
            "• The S bit is 1 after reset (CCR = $D0); in Wookie it is 0 (CCR = $50).\n" +
            "• A program that uses a register or a flag before giving it a value stops with an error; Wookie starts them at 0 and runs on. " +
            "Running into data stops it too.\n" +
            "• The STRB pin shows. The serial port (SCI), the SPI, the A/D converter, and the output compares' pins work; in Wookie they do nothing.\n" +
            "• Commas between bit-instruction operands (BSET $10,$80) are an error; Wookie reads them as an indexed " +
            "instruction with a different mask.\n" +
            "• After Assemble, a program starts at the reset vector; Wookie starts at the first instruction, which is the same " +
            "address unless the program sets $FFFE itself.\n" +
            "• Wookie gives no assembler warnings, and reads the part of a line past 510 characters as another line.\n" +
            "Most programs give the same results in both."),

        new("Number Converter",
            "The Number Converter panel shows a number in every form: hex, unsigned decimal, signed decimal (8-bit and " +
            "16-bit), binary, and the ASCII character. Type it as the assembler writes numbers: $7F for hex, %01111111 for " +
            "binary, @177 for octal, 'A for a character, or 127 or -1 for decimal. A value from -128 to 255 is shown as a " +
            "byte, a larger one as a 16-bit word."),

        new("Cycles and timing",
            "Cycles (under the List View) shows each instruction's E-clock cycles after its bytes, for example 4~, as the " +
            "Motorola reference guide gives them. The status bar counts the instructions and cycles since Reset. At the EVB's 2 MHz E clock, one cycle is " +
            "0.5 µs, so a loop body of 6 cycles run 1,000 times takes about 3 ms."),

        new("Files",
            "Open (Ctrl+L), Save (Ctrl+S), Save As (Ctrl+A or Ctrl+Shift+S), and Recent (the files used most recently). " +
            "Save LST (Ctrl+P or Ctrl+T) saves the listing. On Windows and the Mac, an .asm file can also be opened from " +
            "Explorer or Finder once uCSim is its default app; if the program has changes that were not saved, uCSim " +
            "asks first. uCSim remembers the window, the Settings choices, the order of the panels and which are expanded, and the recent files between runs."),

        new("Settings and panels",
            "Settings (toolbar) holds the choices that are usually set once: the processor mode, the Run speed, " +
            "strict Motorola syntax, the code text size (also F1 and F2), the tab width, and Show tabs. The " +
            "CPU panel's title shows the processor mode. The window is columns of panels; the Program panel holds Source, " +
            "List View, Help, and Check Exercise. A panel collapses or expands when its title is clicked. In the title, " +
            "▲ and ▼ move the panel up or down, and ◀ and ▶ move it to the next column; past the outermost column a new " +
            "column starts, and an empty column disappears. Drag the dividers to resize the columns and the Program " +
            "panel. Settings can restore the default layout."),

        new("Keyboard shortcuts",
            "F7 Assemble · Space or F11 Step · Shift+F11 Back · F10 or F5 Run/Stop · F1 and F2 smaller and larger text · " +
            "Ctrl+N New · Ctrl+L Open · Ctrl+S Save · Ctrl+A Save As (outside a text box) · Ctrl+P or Ctrl+T Save LST · " +
            "Ctrl+X Exit (outside a text box). On a Mac, Cmd works in place of Ctrl. Space and Ctrl+A keep their usual " +
            "meaning while typing in the Source editor."),

        new("Checking an exercise",
            "The Check Exercise tab checks a program against an exercise file (.json): open the file, choose " +
            "the exercise, and press Check. Each exercise is for one processor, the one to choose in the toolbar. It lists each check that passed or failed and runs the test cases. Passing every " +
            "check does not mean the program is complete or correct: the checker tests only what the file lists."),

        new("Licenses",
            "uCSim is released under the MIT License, below. It was written in collaboration with the generative AI " +
            "model Claude Opus 5.6 (Anthropic). After it, the licenses of the components uCSim includes.\n\n" +
            Resource("UBoardSim.Ucsim.LICENSE.txt") + "\n\n" + Resource("UBoardSim.Ucsim.THIRD-PARTY-NOTICES.txt")),
    };

    /// <summary>The text of a file embedded in this assembly (see UBoardSim.Ucsim.csproj).</summary>
    private static string Resource(string name)
    {
        using var stream = typeof(AppGuide).Assembly.GetManifestResourceStream(name);
        if (null == stream) return "";
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Replace("\r\n", "\n");
    }
}
