// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: AVR Instruction Set Manual (Atmel document 0856), each instruction's operation, SREG effects, and cycles.

namespace UBoardSim.Avr;

/// <summary>Plain-language description of one mnemonic for the in-app instruction reference.</summary>
/// <param name="Name">What the instruction is called.</param>
/// <param name="Operation">What it does, in register-transfer notation (← means "is loaded with").</param>
/// <param name="Flags">Its effect on I T H S V N Z C, in that order: '*' set or cleared by the result, '0' always
/// cleared, '1' always set, '-' not changed.</param>
/// <param name="Cycles">Its clock cycles on the ATmega328P, such as "1" or "1 or 2".</param>
/// <param name="Example">One use of it.</param>
/// <param name="Notes">Extra guidance; may be empty.</param>
public sealed record AvrInstructionDoc(string Name, string Operation, string Flags, string Cycles, string Example, string Notes)
{
    /// <summary>The fewest cycles it takes.</summary>
    public int LeastCycles => int.Parse(Cycles.Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>A directive's entry: its name, what it does in a few words, its form, and notes.</summary>
public sealed record AvrDirectiveDoc(string Name, string Title, string Syntax, string Notes);

/// <summary>
/// Descriptions of the AVR's instructions and the assembler's directives, written for uCSim. Notation: Rd and Rr are
/// registers, K a constant, k an address, A an I/O address, b a bit number; (X) is the byte at the address in X; C, Z,
/// N, V, S, H, T, and I are the bits of SREG.
/// </summary>
public static class AvrInstructionHelp
{
    private const string Upper = "Works only on r16 to r31.";
    private const string LowIo = "Works only on I/O addresses 0 to 31, which hold the ports.";
    private const string Unsigned = "For unsigned values, after CP, CPI, SUB, or SUBI.";
    private const string Signed = "For signed two's-complement values, after CP, CPI, SUB, or SUBI.";
    private const string Target = "Reaches 64 words back and 63 ahead; for farther, branch around an RJMP.";
    private const string Pointer = "X is r27:r26, Y is r29:r28, and Z is r31:r30. X+ adds 1 after the access, and -X subtracts 1 before it.";

    /// <summary>The instructions, by mnemonic in capitals.</summary>
    public static IReadOnlyDictionary<string, AvrInstructionDoc> Docs { get; } = Build();

    private static Dictionary<string, AvrInstructionDoc> Build()
    {
        var docs = new Dictionary<string, AvrInstructionDoc>(StringComparer.OrdinalIgnoreCase);
        void Add(string mnemonic, string name, string operation, string flags, string cycles, string example, string notes = "") =>
            docs.Add(mnemonic, new AvrInstructionDoc(name, operation, flags, cycles, example, notes));

        // Flags: I T H S V N Z C.
        Add("ADD", "Add without carry", "Rd ← Rd + Rr", "--******", "1", "add r16, r17");
        Add("ADC", "Add with carry", "Rd ← Rd + Rr + C", "--******", "1", "adc r17, r19", "Adds the high bytes of a 16-bit sum, after ADD on the low bytes.");
        Add("ADIW", "Add immediate to word", "Rd+1:Rd ← Rd+1:Rd + K", "---*****", "2", "adiw r30, 1", "K is 0 to 63. Works only on r25:r24, X, Y, and Z.");
        Add("SUB", "Subtract without carry", "Rd ← Rd − Rr", "--******", "1", "sub r16, r17", "C is the borrow: 1 when Rr is larger than Rd, unsigned.");
        Add("SUBI", "Subtract immediate", "Rd ← Rd − K", "--******", "1", "subi r16, 5", Upper + " There is no add immediate: SUBI with -5 adds 5.");
        Add("SBC", "Subtract with carry", "Rd ← Rd − Rr − C", "--******", "1", "sbc r17, r19", "Subtracts the high bytes of a 16-bit difference. Z stays 1 only if it was 1 and the result is 0.");
        Add("SBCI", "Subtract immediate with carry", "Rd ← Rd − K − C", "--******", "1", "sbci r17, hi8(1000)", Upper + " Z stays 1 only if it was 1 and the result is 0.");
        Add("SBIW", "Subtract immediate from word", "Rd+1:Rd ← Rd+1:Rd − K", "---*****", "2", "sbiw r24, 1", "K is 0 to 63. Works only on r25:r24, X, Y, and Z.");
        Add("AND", "Logical AND", "Rd ← Rd AND Rr", "---*0**-", "1", "and r16, r17", "Keeps the bits of Rd that are 1 in Rr and clears the others.");
        Add("ANDI", "Logical AND with immediate", "Rd ← Rd AND K", "---*0**-", "1", "andi r16, 0x0F", Upper + " Clears the bits that are 0 in K.");
        Add("OR", "Logical OR", "Rd ← Rd OR Rr", "---*0**-", "1", "or r16, r17");
        Add("ORI", "Logical OR with immediate", "Rd ← Rd OR K", "---*0**-", "1", "ori r16, 0x80", Upper + " Sets the bits that are 1 in K.");
        Add("EOR", "Exclusive OR", "Rd ← Rd XOR Rr", "---*0**-", "1", "eor r16, r17", "Inverts the bits of Rd that are 1 in Rr.");
        Add("COM", "One's complement", "Rd ← 0xFF − Rd", "---*0**1", "1", "com r16", "Inverts every bit.");
        Add("NEG", "Two's complement", "Rd ← 0 − Rd", "--******", "1", "neg r16", "Changes the sign. 0x80 stays 0x80 and sets V.");
        Add("SBR", "Set bits in register", "Rd ← Rd OR K", "---*0**-", "1", "sbr r16, 0x03", Upper + " The same instruction as ORI: K is a mask, not a bit number.");
        Add("CBR", "Clear bits in register", "Rd ← Rd AND (0xFF − K)", "---*0**-", "1", "cbr r16, 0x03", Upper + " K is a mask of the bits to clear, not a bit number.");
        Add("INC", "Increment", "Rd ← Rd + 1", "---****-", "1", "inc r16", "Does not change C, so it can count in a loop that adds with carry.");
        Add("DEC", "Decrement", "Rd ← Rd − 1", "---****-", "1", "dec r16", "Does not change C.");
        Add("TST", "Test for zero or minus", "Rd ← Rd AND Rd", "---*0**-", "1", "tst r16", "Sets N and Z from Rd, which does not change.");
        Add("CLR", "Clear register", "Rd ← 0", "---0001-", "1", "clr r16", "EOR of a register with itself, so it changes the flags; LDI r16, 0 does not.");
        Add("SER", "Set all bits in register", "Rd ← 0xFF", "--------", "1", "ser r16", Upper);
        Add("MUL", "Multiply unsigned", "R1:R0 ← Rd × Rr", "------**", "2", "mul r16, r17", "The product is in r1:r0. C is bit 15 of it.");
        Add("MULS", "Multiply signed", "R1:R0 ← Rd × Rr", "------**", "2", "muls r16, r17", Upper + " The product is in r1:r0.");
        Add("MULSU", "Multiply signed with unsigned", "R1:R0 ← Rd × Rr", "------**", "2", "mulsu r16, r17", "Rd is signed and Rr is not. Works only on r16 to r23.");
        Add("FMUL", "Fractional multiply unsigned", "R1:R0 ← (Rd × Rr) << 1", "------**", "2", "fmul r16, r17", "Works only on r16 to r23.");
        Add("FMULS", "Fractional multiply signed", "R1:R0 ← (Rd × Rr) << 1", "------**", "2", "fmuls r16, r17", "Works only on r16 to r23.");
        Add("FMULSU", "Fractional multiply signed with unsigned", "R1:R0 ← (Rd × Rr) << 1", "------**", "2", "fmulsu r16, r17", "Works only on r16 to r23.");

        Add("RJMP", "Relative jump", "PC ← k", "--------", "2", "rjmp loop", "Reaches 2,048 words back and 2,047 ahead.");
        Add("IJMP", "Indirect jump", "PC ← Z", "--------", "2", "ijmp", "Z holds a word address: pm(label) gives it.");
        Add("JMP", "Jump", "PC ← k", "--------", "3", "jmp far", "Reaches all of flash.");
        Add("RCALL", "Relative call to subroutine", "STACK ← PC, PC ← k", "--------", "3", "rcall delay", "Pushes the 2-byte return address. Reaches 2,048 words back and 2,047 ahead.");
        Add("ICALL", "Indirect call to subroutine", "STACK ← PC, PC ← Z", "--------", "3", "icall", "Z holds a word address: pm(label) gives it.");
        Add("CALL", "Call to subroutine", "STACK ← PC, PC ← k", "--------", "4", "call delay", "Pushes the 2-byte return address.");
        Add("RET", "Return from subroutine", "PC ← STACK", "--------", "4", "ret", "Whatever the subroutine pushed must be popped first.");
        Add("RETI", "Return from interrupt", "PC ← STACK, I ← 1", "1-------", "4", "reti", "Enables interrupts again. The routine must save SREG itself.");
        Add("CPSE", "Compare, skip if equal", "if Rd = Rr, skip the next instruction", "--------", "1 to 3", "cpse r16, r17");
        Add("CP", "Compare", "Rd − Rr", "--******", "1", "cp r16, r17", "Only the flags change.");
        Add("CPC", "Compare with carry", "Rd − Rr − C", "--******", "1", "cpc r17, r19", "Compares the high bytes of 16-bit values, after CP on the low bytes. Z stays 1 only if it was 1 and the bytes match.");
        Add("CPI", "Compare with immediate", "Rd − K", "--******", "1", "cpi r16, 10", Upper + " Only the flags change.");
        Add("SBRC", "Skip if bit in register is cleared", "if Rr(b) = 0, skip the next instruction", "--------", "1 to 3", "sbrc r16, 7");
        Add("SBRS", "Skip if bit in register is set", "if Rr(b) = 1, skip the next instruction", "--------", "1 to 3", "sbrs r16, 7");
        Add("SBIC", "Skip if bit in I/O register is cleared", "if I/O(A, b) = 0, skip the next instruction", "--------", "1 to 3", "sbic _SFR_IO_ADDR(PIND), PIND2", LowIo);
        Add("SBIS", "Skip if bit in I/O register is set", "if I/O(A, b) = 1, skip the next instruction", "--------", "1 to 3", "sbis _SFR_IO_ADDR(PIND), PIND2", LowIo);
        Add("BRBS", "Branch if status flag set", "if SREG(s) = 1, PC ← k", "--------", "1 or 2", "brbs SREG_T, done", Target);
        Add("BRBC", "Branch if status flag cleared", "if SREG(s) = 0, PC ← k", "--------", "1 or 2", "brbc SREG_T, done", Target);
        Add("BREQ", "Branch if equal", "if Z = 1, PC ← k", "--------", "1 or 2", "breq done", Target);
        Add("BRNE", "Branch if not equal", "if Z = 0, PC ← k", "--------", "1 or 2", "brne loop", Target);
        Add("BRCS", "Branch if carry set", "if C = 1, PC ← k", "--------", "1 or 2", "brcs error", Target);
        Add("BRCC", "Branch if carry cleared", "if C = 0, PC ← k", "--------", "1 or 2", "brcc ok", Target);
        Add("BRSH", "Branch if same or higher", "if C = 0, PC ← k", "--------", "1 or 2", "brsh big", Unsigned + " " + Target);
        Add("BRLO", "Branch if lower", "if C = 1, PC ← k", "--------", "1 or 2", "brlo small", Unsigned + " " + Target);
        Add("BRMI", "Branch if minus", "if N = 1, PC ← k", "--------", "1 or 2", "brmi negative", Target);
        Add("BRPL", "Branch if plus", "if N = 0, PC ← k", "--------", "1 or 2", "brpl positive", Target);
        Add("BRGE", "Branch if greater or equal", "if S = 0, PC ← k", "--------", "1 or 2", "brge big", Signed + " " + Target);
        Add("BRLT", "Branch if less than", "if S = 1, PC ← k", "--------", "1 or 2", "brlt small", Signed + " " + Target);
        Add("BRHS", "Branch if half carry set", "if H = 1, PC ← k", "--------", "1 or 2", "brhs adjust", Target);
        Add("BRHC", "Branch if half carry cleared", "if H = 0, PC ← k", "--------", "1 or 2", "brhc ok", Target);
        Add("BRTS", "Branch if T set", "if T = 1, PC ← k", "--------", "1 or 2", "brts found", Target);
        Add("BRTC", "Branch if T cleared", "if T = 0, PC ← k", "--------", "1 or 2", "brtc missing", Target);
        Add("BRVS", "Branch if overflow set", "if V = 1, PC ← k", "--------", "1 or 2", "brvs overflow", Target);
        Add("BRVC", "Branch if overflow cleared", "if V = 0, PC ← k", "--------", "1 or 2", "brvc ok", Target);
        Add("BRIE", "Branch if interrupts enabled", "if I = 1, PC ← k", "--------", "1 or 2", "brie on", Target);
        Add("BRID", "Branch if interrupts disabled", "if I = 0, PC ← k", "--------", "1 or 2", "brid off", Target);

        Add("MOV", "Copy register", "Rd ← Rr", "--------", "1", "mov r0, r16");
        Add("MOVW", "Copy register pair", "Rd+1:Rd ← Rr+1:Rr", "--------", "1", "movw r30, r24", "Both registers are even: the low bytes of the pairs.");
        Add("LDI", "Load immediate", "Rd ← K", "--------", "1", "ldi r16, 0xFF", Upper + " For a 16-bit value use lo8() and hi8() in two registers.");
        Add("LDS", "Load direct from data space", "Rd ← (k)", "--------", "2", "lds r16, count", "Reads a variable, or an I/O register at its data address.");
        Add("LD", "Load indirect", "Rd ← (X), (Y), or (Z)", "--------", "2", "ld r16, X+", Pointer);
        Add("LDD", "Load indirect with displacement", "Rd ← (Y + q) or (Z + q)", "--------", "2", "ldd r16, Y+3", "q is 0 to 63. X has no displacement.");
        Add("STS", "Store direct to data space", "(k) ← Rr", "--------", "2", "sts count, r16", "Writes a variable, or an I/O register at its data address.");
        Add("ST", "Store indirect", "(X), (Y), or (Z) ← Rr", "--------", "2", "st X+, r16", Pointer);
        Add("STD", "Store indirect with displacement", "(Y + q) or (Z + q) ← Rr", "--------", "2", "std Y+3, r16", "q is 0 to 63. X has no displacement.");
        Add("LPM", "Load program memory", "Rd ← flash(Z)", "--------", "3", "lpm r16, Z+", "Reads a constant from flash; Z is a byte address: lo8(table) and hi8(table). LPM alone loads r0.");
        Add("SPM", "Store program memory", "flash(Z) ← R1:R0", "--------", "1", "spm", "Writes flash a page at a time, for boot loaders: see SPMCSR in the datasheet.");
        Add("IN", "Read an I/O register", "Rd ← I/O(A)", "--------", "1", "in r16, _SFR_IO_ADDR(PINB)", "A is an I/O address, 0 to 63: 0x20 below the data address. Registers above that need LDS.");
        Add("OUT", "Write an I/O register", "I/O(A) ← Rr", "--------", "1", "out _SFR_IO_ADDR(PORTB), r16", "A is an I/O address, 0 to 63: 0x20 below the data address. Registers above that need STS.");
        Add("PUSH", "Push register on stack", "STACK ← Rr", "--------", "2", "push r16", "The stack grows down: SP is 1 lower afterward.");
        Add("POP", "Pop register from stack", "Rd ← STACK", "--------", "2", "pop r16", "Pop in the opposite order of the pushes.");

        Add("SBI", "Set bit in I/O register", "I/O(A, b) ← 1", "--------", "2", "sbi _SFR_IO_ADDR(PORTB), PORTB5", LowIo);
        Add("CBI", "Clear bit in I/O register", "I/O(A, b) ← 0", "--------", "2", "cbi _SFR_IO_ADDR(PORTB), PORTB5", LowIo);
        Add("LSL", "Logical shift left", "C ← Rd(7), Rd ← Rd << 1", "--******", "1", "lsl r16", "Multiplies by 2. The same instruction as ADD of a register to itself.");
        Add("LSR", "Logical shift right", "C ← Rd(0), Rd ← Rd >> 1", "---**0**", "1", "lsr r16", "Divides an unsigned value by 2.");
        Add("ROL", "Rotate left through carry", "Rd(0) ← C, Rd ← Rd << 1, C ← Rd(7)", "--******", "1", "rol r17", "After LSL on the low byte, shifts a 16-bit value.");
        Add("ROR", "Rotate right through carry", "Rd(7) ← C, Rd ← Rd >> 1, C ← Rd(0)", "---*****", "1", "ror r16", "After LSR on the high byte, shifts a 16-bit value.");
        Add("ASR", "Arithmetic shift right", "C ← Rd(0), Rd ← Rd >> 1, Rd(7) stays", "---*****", "1", "asr r16", "Divides a signed value by 2, rounding down.");
        Add("SWAP", "Swap nibbles", "Rd(3..0) ↔ Rd(7..4)", "--------", "1", "swap r16");
        Add("BSET", "Set a bit of SREG", "SREG(s) ← 1", "********", "1", "bset SREG_T", "Changes only the bit it names.");
        Add("BCLR", "Clear a bit of SREG", "SREG(s) ← 0", "********", "1", "bclr SREG_T", "Changes only the bit it names.");
        Add("BST", "Store a register's bit in T", "T ← Rr(b)", "-*------", "1", "bst r16, 3");
        Add("BLD", "Load a register's bit from T", "Rd(b) ← T", "--------", "1", "bld r17, 0");
        const string order = "ITHSVNZC", letters = "CZNVSHTI";
        string[] names = ["carry", "zero", "negative", "overflow", "sign", "half carry", "T", "global interrupt"];
        for (int bit = 0; 8 > bit; ++bit)
        {
            char letter = letters[bit];
            string Flag(char value) => string.Concat(order.Select(flag => letter == flag ? value : '-'));
            string interrupts = 'I' == letter ? " The next instruction runs before any interrupt." : "";
            Add("SE" + letter, $"Set the {names[bit]} flag", $"{letter} ← 1", Flag('1'), "1", $"se{char.ToLowerInvariant(letter)}", ('I' == letter ? "Enables interrupts." : "") + interrupts);
            Add("CL" + letter, $"Clear the {names[bit]} flag", $"{letter} ← 0", Flag('0'), "1", $"cl{char.ToLowerInvariant(letter)}", 'I' == letter ? "Disables interrupts at once." : "");
        }

        Add("NOP", "No operation", "", "--------", "1", "nop", "Takes one cycle.");
        Add("SLEEP", "Sleep", "stops the CPU until an interrupt", "--------", "1", "sleep", "Only with SE set in SMCR, which also chooses the sleep mode. Enable interrupts first (SEI).");
        Add("WDR", "Reset the watchdog", "watchdog timer ← 0", "--------", "1", "wdr");
        Add("BREAK", "Break", "", "--------", "1", "break", "Stops a chip under a debugger; otherwise does nothing.");
        return docs;
    }

    /// <summary>The assembler's directives, those a beginner meets first.</summary>
    public static IReadOnlyList<AvrDirectiveDoc> Directives { get; } =
    [
        new("#include", "The chip's names", "#include <avr/io.h>", "Gives the program the names of the chip's registers, bits, and interrupt vectors: PORTB, DDB5, TIMER0_OVF_vect, RAMEND. Put it on the first line."),
        new("#define", "A name for a text", "#define LED PORTB5", "Every later LED is replaced by PORTB5. It is not an instruction: nothing runs."),
        new(".equ", "A name for a number", ".equ limit, 100", "Also written limit = 100. .set can change the value later."),
        new(".global", "Makes a label known outside", ".global main", "With .global main the program starts at main, after the start-up code that sets the stack pointer. An interrupt routine runs only when its label, such as TIMER0_OVF_vect, is .global."),
        new(".text", "Instructions follow", ".text", "The program's code, in flash. A program starts in .text."),
        new(".data", "Variables with values follow", ".data", "Variables in SRAM that start with a value. The values are copied from flash only when the program also has .global __do_copy_data."),
        new(".section", "Another section follows", ".section .bss", ".section .bss holds variables in SRAM without values. .global __do_clear_bss clears them at the start; without it they hold anything on a real chip. .section .progmem.data holds tables in flash, which lpm reads."),
        new(".byte", "Bytes", "count: .byte 5", "One byte for each value: table: .byte 1, 2, 3."),
        new(".word", "16-bit words", "total: .word 1000", "Two bytes for each value, the low byte first."),
        new(".ascii", "Text", ".ascii \"hello\"", ".asciz adds a 0 at the end."),
        new(".space", "Room", "buffer: .space 16", "Sets bytes aside, in .section .bss for a variable. .skip is the same."),
        new(".org", "Move ahead", ".org 0x100", "Continues at this address of the section, which can only move forward."),
        new(".balign", "Align", ".balign 2", "Moves to a multiple of the number. An instruction must be at an even address, so put .balign 2 after text of odd length in .text."),
    ];

    /// <summary>How a source line is written, a topic at a time.</summary>
    public static IReadOnlyList<(string Topic, string Text)> Syntax { get; } =
    [
        ("Lines", "A label ends with a colon and can be anywhere on the line (loop:). An instruction or a directive follows, then its operands with commas between them. Mnemonics can be in either case; labels cannot."),
        ("Comments", "; and // to the end of the line, and /* ... */ over several lines."),
        ("Numbers", "Decimal 100, hexadecimal 0x64, binary 0b01100100, and a character 'A'. A number that starts with 0 is octal: 010 is 8."),
        ("Expressions", "+ - * / % << >> & | ^ ~ and parentheses, worked out by the assembler. Use parentheses: + and - bind less tightly than & and |, unlike in C. lo8(x) and hi8(x) give the bytes of a 16-bit value, and _BV(5) is 1 << 5."),
        ("I/O registers", "IN, OUT, SBI, CBI, SBIC, and SBIS take an I/O address: _SFR_IO_ADDR(PORTB). LDS and STS take the data address: TCCR1B. A register above I/O address 63 has only the second."),
        ("Microchip's assembler", "The AVR assembler in Microchip Studio (AVRASM2) is written differently: .include \"m328pdef.inc\", .def, .cseg, .dseg, .db, .dw, LOW() and HIGH(), and out PORTB, r16 without _SFR_IO_ADDR. uCSim takes the GNU assembler's form, as the Arduino tools do."),
    ];

    /// <summary>How an operand says where the data is.</summary>
    public static IReadOnlyList<(string Mode, string Example, string Meaning)> AddressingModes { get; } =
    [
        ("Register", "add r16, r17", "The data is in registers. Many instructions with a constant work only on r16 to r31."),
        ("Immediate", "ldi r16, 25", "The constant is in the instruction."),
        ("I/O direct", "out _SFR_IO_ADDR(PORTB), r16", "One of the first 64 I/O registers."),
        ("Data direct", "lds r16, count", "The address is in the instruction."),
        ("Data indirect", "ld r16, X", "The address is in X, Y, or Z."),
        ("Indirect, then add 1", "ld r16, X+", "For going through a table."),
        ("Indirect, subtract 1 first", "ld r16, -X", "For going through a table backward."),
        ("Indirect with displacement", "ldd r16, Y+2", "The address is Y or Z plus 0 to 63."),
        ("Program memory", "lpm r16, Z", "Constants in flash, at the byte address in Z."),
        ("Relative", "brne loop", "The target is a distance from the instruction, which the assembler works out."),
    ];
}
