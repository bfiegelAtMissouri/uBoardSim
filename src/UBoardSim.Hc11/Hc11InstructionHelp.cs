// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Hc11;

/// <summary>Plain-language description of one mnemonic for the in-app instruction reference.</summary>
/// <param name="Name">What the instruction is called.</param>
/// <param name="Operation">What it does, in register-transfer notation (← means "is loaded with").</param>
/// <param name="Notes">Extra guidance (signed/unsigned, common uses, pitfalls); may be empty.</param>
public sealed record Hc11InstructionDoc(string Name, string Operation, string Notes);

/// <summary>
/// Descriptions of every 68HC11 mnemonic, written for this simulator. Opcodes, sizes, cycle counts, and condition-code
/// effects are not repeated here: they come from <see cref="OpcodeTable"/> (generated from the Freescale guide).
/// Notation: M is the memory byte at the effective address; M:M+1 is the 16-bit value there (high byte first);
/// D is A:B; C, V, N, Z, H, I are condition-code bits.
/// </summary>
public static class Hc11InstructionHelp
{
    private const string Unsigned = "For unsigned values (0 to 255, or 0 to 65,535).";
    private const string Signed = "For signed two's-complement values (-128 to 127).";

    public static readonly IReadOnlyDictionary<string, Hc11InstructionDoc> Docs = new Dictionary<string, Hc11InstructionDoc>(StringComparer.OrdinalIgnoreCase)
    {
        // ---- load and store
        ["LDAA"] = new("Load accumulator A", "A ← M", "Sets N and Z from the value loaded; clears V."),
        ["LDAB"] = new("Load accumulator B", "B ← M", "Sets N and Z from the value loaded; clears V."),
        ["LDD"] = new("Load double accumulator D", "A ← M, B ← M+1", "Loads 16 bits: the high byte goes to A, the low byte to B."),
        ["LDX"] = new("Load index register X", "X ← M:M+1", "Often used to load a pointer: LDX #TABLE."),
        ["LDY"] = new("Load index register Y", "Y ← M:M+1", ""),
        ["LDS"] = new("Load stack pointer", "SP ← M:M+1", "Initialize the stack before any PSH, PUL, JSR, or interrupt: LDS #$01FF."),
        ["STAA"] = new("Store accumulator A", "M ← A", "There is no immediate mode: STAA #5 is an error."),
        ["STAB"] = new("Store accumulator B", "M ← B", ""),
        ["STD"] = new("Store double accumulator D", "M ← A, M+1 ← B", "Stores 16 bits, high byte first (big-endian)."),
        ["STX"] = new("Store index register X", "M:M+1 ← X", ""),
        ["STY"] = new("Store index register Y", "M:M+1 ← Y", ""),
        ["STS"] = new("Store stack pointer", "M:M+1 ← SP", ""),

        // ---- transfers and exchanges
        ["TAB"] = new("Transfer A to B", "B ← A", ""),
        ["TBA"] = new("Transfer B to A", "A ← B", ""),
        ["TAP"] = new("Transfer A to condition codes", "CCR ← A", "The X bit can be cleared this way but not set."),
        ["TPA"] = new("Transfer condition codes to A", "A ← CCR", ""),
        ["TSX"] = new("Transfer stack pointer to X", "X ← SP + 1", "X then points at the last byte pushed, so 0,X is the top of the stack."),
        ["TSY"] = new("Transfer stack pointer to Y", "Y ← SP + 1", ""),
        ["TXS"] = new("Transfer X to stack pointer", "SP ← X - 1", "The reverse of TSX."),
        ["TYS"] = new("Transfer Y to stack pointer", "SP ← Y - 1", ""),
        ["XGDX"] = new("Exchange D with X", "D ↔ X", ""),
        ["XGDY"] = new("Exchange D with Y", "D ↔ Y", ""),

        // ---- arithmetic
        ["ABA"] = new("Add B to A", "A ← A + B", ""),
        ["ABX"] = new("Add B to X", "X ← X + B (B unsigned)", "No condition codes change."),
        ["ABY"] = new("Add B to Y", "Y ← Y + B (B unsigned)", "No condition codes change."),
        ["ADDA"] = new("Add memory to A", "A ← A + M", "C is set on unsigned overflow (carry out); V on signed overflow."),
        ["ADDB"] = new("Add memory to B", "B ← B + M", "C is set on unsigned overflow (carry out); V on signed overflow."),
        ["ADDD"] = new("Add 16-bit memory to D", "D ← D + M:M+1", "Use for 2-byte sums, for example a 2-byte RESULT."),
        ["ADCA"] = new("Add with carry to A", "A ← A + M + C", "Adds the upper byte in multi-byte (multiple precision) addition."),
        ["ADCB"] = new("Add with carry to B", "B ← B + M + C", "Adds the upper byte in multi-byte (multiple precision) addition."),
        ["SUBA"] = new("Subtract memory from A", "A ← A - M", "C is set when an unsigned borrow occurs (M was larger than A)."),
        ["SUBB"] = new("Subtract memory from B", "B ← B - M", "C is set when an unsigned borrow occurs."),
        ["SUBD"] = new("Subtract 16-bit memory from D", "D ← D - M:M+1", ""),
        ["SBA"] = new("Subtract B from A", "A ← A - B", ""),
        ["SBCA"] = new("Subtract with carry from A", "A ← A - M - C", "Subtracts the upper byte in multi-byte subtraction."),
        ["SBCB"] = new("Subtract with carry from B", "B ← B - M - C", ""),
        ["INC"] = new("Increment memory", "M ← M + 1", "C is not affected, so INC cannot detect unsigned overflow."),
        ["INCA"] = new("Increment A", "A ← A + 1", "C is not affected."),
        ["INCB"] = new("Increment B", "B ← B + 1", "C is not affected."),
        ["INX"] = new("Increment X", "X ← X + 1", "Only Z is affected. Moves a pointer to the next byte."),
        ["INY"] = new("Increment Y", "Y ← Y + 1", "Only Z is affected."),
        ["INS"] = new("Increment stack pointer", "SP ← SP + 1", "Removes one byte from the stack without reading it (closes a hole)."),
        ["DEC"] = new("Decrement memory", "M ← M - 1", "C is not affected. Useful for loop counters."),
        ["DECA"] = new("Decrement A", "A ← A - 1", "C is not affected."),
        ["DECB"] = new("Decrement B", "B ← B - 1", "C is not affected."),
        ["DEX"] = new("Decrement X", "X ← X - 1", "Only Z is affected."),
        ["DEY"] = new("Decrement Y", "Y ← Y - 1", "Only Z is affected."),
        ["DES"] = new("Decrement stack pointer", "SP ← SP - 1", "Opens a one-byte hole on the stack (for example for a local variable)."),
        ["NEG"] = new("Negate memory (two's complement)", "M ← 0 - M", ""),
        ["NEGA"] = new("Negate A (two's complement)", "A ← 0 - A", ""),
        ["NEGB"] = new("Negate B (two's complement)", "B ← 0 - B", ""),
        ["MUL"] = new("Multiply A by B (unsigned)", "D ← A × B", "8 × 8 → 16-bit unsigned product. C ← bit 7 of the product (useful for rounding)."),
        ["IDIV"] = new("Integer divide (unsigned)", "X ← D ÷ X, D ← remainder", "Dividing by zero gives X = $FFFF and sets C."),
        ["FDIV"] = new("Fractional divide (unsigned)", "X ← (D × 65,536) ÷ X, D ← remainder", "Requires D < X; otherwise V is set and X = $FFFF."),
        ["DAA"] = new("Decimal adjust A", "Corrects A to two BCD digits after adding BCD values", "Use right after ADDA, ADCA, or ABA on BCD numbers."),

        // ---- logic and bit operations
        ["ANDA"] = new("AND A with memory", "A ← A AND M", "Clears the bits that are 0 in M (masking)."),
        ["ANDB"] = new("AND B with memory", "B ← B AND M", ""),
        ["ORAA"] = new("OR A with memory", "A ← A OR M", "Sets the bits that are 1 in M."),
        ["ORAB"] = new("OR B with memory", "B ← B OR M", ""),
        ["EORA"] = new("Exclusive-OR A with memory", "A ← A XOR M", "Inverts the bits that are 1 in M."),
        ["EORB"] = new("Exclusive-OR B with memory", "B ← B XOR M", ""),
        ["COM"] = new("Complement memory (one's complement)", "M ← $FF - M", "Inverts every bit. Sets C."),
        ["COMA"] = new("Complement A (one's complement)", "A ← $FF - A", "Sets C."),
        ["COMB"] = new("Complement B (one's complement)", "B ← $FF - B", "Sets C."),
        ["CLR"] = new("Clear memory", "M ← 0", "Clears N, V, C and sets Z."),
        ["CLRA"] = new("Clear A", "A ← 0", ""),
        ["CLRB"] = new("Clear B", "B ← 0", ""),
        ["BITA"] = new("Bit test A", "Sets flags from A AND M; A is unchanged", "Tests bits without changing A."),
        ["BITB"] = new("Bit test B", "Sets flags from B AND M; B is unchanged", ""),
        ["BSET"] = new("Set bits in memory", "M ← M OR mask", "Operands: address mask, separated by a space. Example: BSET $10 $80. Direct or indexed only."),
        ["BCLR"] = new("Clear bits in memory", "M ← M AND (NOT mask)", "Operands: address mask. Example: BCLR 0,X $01."),
        ["BRSET"] = new("Branch if all masked bits are set", "If (NOT M) AND mask = 0, branch", "Operands: address mask target. Example: BRSET 0,X $80 THEN."),
        ["BRCLR"] = new("Branch if all masked bits are clear", "If M AND mask = 0, branch", "Operands: address mask target."),

        // ---- shifts and rotates
        ["ASL"] = new("Arithmetic shift left memory", "C ← bit 7 … bit 0 ← 0", "Multiplies an unsigned or signed value by 2. Same as LSL."),
        ["ASLA"] = new("Arithmetic shift left A", "C ← A7 … A0 ← 0", "Same as LSLA."),
        ["ASLB"] = new("Arithmetic shift left B", "C ← B7 … B0 ← 0", "Same as LSLB."),
        ["ASLD"] = new("Arithmetic shift left D", "C ← D15 … D0 ← 0", "Same as LSLD."),
        ["LSL"] = new("Logical shift left memory", "C ← bit 7 … bit 0 ← 0", "Same as ASL."),
        ["LSLA"] = new("Logical shift left A", "C ← A7 … A0 ← 0", "Same as ASLA."),
        ["LSLB"] = new("Logical shift left B", "C ← B7 … B0 ← 0", "Same as ASLB."),
        ["LSLD"] = new("Logical shift left D", "C ← D15 … D0 ← 0", "Same as ASLD."),
        ["ASR"] = new("Arithmetic shift right memory", "bit 7 (kept) → … bit 0 → C", "Divides a signed value by 2 (bit 7 is copied)."),
        ["ASRA"] = new("Arithmetic shift right A", "A7 (kept) → … A0 → C", "Divides a signed value by 2."),
        ["ASRB"] = new("Arithmetic shift right B", "B7 (kept) → … B0 → C", ""),
        ["LSR"] = new("Logical shift right memory", "0 → bit 7 … bit 0 → C", "Divides an unsigned value by 2."),
        ["LSRA"] = new("Logical shift right A", "0 → A7 … A0 → C", "Divides an unsigned value by 2."),
        ["LSRB"] = new("Logical shift right B", "0 → B7 … B0 → C", ""),
        ["LSRD"] = new("Logical shift right D", "0 → D15 … D0 → C", ""),
        ["ROL"] = new("Rotate left through carry, memory", "C ← bit 7 … bit 0 ← C", "With ASL on the low byte, shifts a multi-byte value left."),
        ["ROLA"] = new("Rotate left through carry, A", "C ← A7 … A0 ← C", ""),
        ["ROLB"] = new("Rotate left through carry, B", "C ← B7 … B0 ← C", ""),
        ["ROR"] = new("Rotate right through carry, memory", "C → bit 7 … bit 0 → C", ""),
        ["RORA"] = new("Rotate right through carry, A", "C → A7 … A0 → C", ""),
        ["RORB"] = new("Rotate right through carry, B", "C → B7 … B0 → C", ""),

        // ---- compare and test
        ["CMPA"] = new("Compare A with memory", "Sets flags from A - M; A is unchanged", "Follow with a branch: BHI/BHS/BLO/BLS for unsigned, BGT/BGE/BLT/BLE for signed."),
        ["CMPB"] = new("Compare B with memory", "Sets flags from B - M; B is unchanged", "Follow with an unsigned or signed branch."),
        ["CBA"] = new("Compare A with B", "Sets flags from A - B", ""),
        ["CPD"] = new("Compare D with 16-bit memory", "Sets flags from D - M:M+1", "Some assemblers also accept CMPD."),
        ["CPX"] = new("Compare X with 16-bit memory", "Sets flags from X - M:M+1", "Some assemblers also accept CMPX."),
        ["CPY"] = new("Compare Y with 16-bit memory", "Sets flags from Y - M:M+1", "Some assemblers also accept CMPY."),
        ["TST"] = new("Test memory", "Sets flags from M - 0", "Sets N and Z from M; clears V and C. TST I then BEQ tests I = 0."),
        ["TSTA"] = new("Test A", "Sets flags from A - 0", ""),
        ["TSTB"] = new("Test B", "Sets flags from B - 0", ""),

        // ---- branches
        ["BRA"] = new("Branch always", "PC ← PC + offset", "Range -128 to +127 bytes. Use JMP for longer jumps."),
        ["BRN"] = new("Branch never", "No branch (2-byte no-op)", ""),
        ["BEQ"] = new("Branch if equal", "Branch if Z = 1", "After a compare: branch if the values are equal."),
        ["BNE"] = new("Branch if not equal", "Branch if Z = 0", ""),
        ["BHI"] = new("Branch if higher", "Branch if C + Z = 0", "Unsigned >. " + Unsigned),
        ["BHS"] = new("Branch if higher or same", "Branch if C = 0", "Unsigned ≥. Same opcode as BCC. " + Unsigned),
        ["BLO"] = new("Branch if lower", "Branch if C = 1", "Unsigned <. Same opcode as BCS. " + Unsigned),
        ["BLS"] = new("Branch if lower or same", "Branch if C + Z = 1", "Unsigned ≤. " + Unsigned),
        ["BGT"] = new("Branch if greater than", "Branch if Z + (N XOR V) = 0", "Signed >. " + Signed),
        ["BGE"] = new("Branch if greater than or equal", "Branch if N XOR V = 0", "Signed ≥. " + Signed),
        ["BLT"] = new("Branch if less than", "Branch if N XOR V = 1", "Signed <. " + Signed),
        ["BLE"] = new("Branch if less than or equal", "Branch if Z + (N XOR V) = 1", "Signed ≤. " + Signed),
        ["BCC"] = new("Branch if carry clear", "Branch if C = 0", "Same opcode as BHS."),
        ["BCS"] = new("Branch if carry set", "Branch if C = 1", "Same opcode as BLO."),
        ["BMI"] = new("Branch if minus", "Branch if N = 1", ""),
        ["BPL"] = new("Branch if plus", "Branch if N = 0", ""),
        ["BVC"] = new("Branch if overflow clear", "Branch if V = 0", ""),
        ["BVS"] = new("Branch if overflow set", "Branch if V = 1", ""),

        // ---- jumps and subroutines
        ["JMP"] = new("Jump", "PC ← effective address", "Reaches any address, unlike a branch."),
        ["JSR"] = new("Jump to subroutine", "Push return address (low byte first); PC ← address", "The stack must be initialized with LDS first."),
        ["BSR"] = new("Branch to subroutine", "Push return address; PC ← PC + offset", ""),
        ["RTS"] = new("Return from subroutine", "Pull return address into PC", "The return address must be on top of the stack."),

        // ---- stack
        ["PSHA"] = new("Push A", "Stack ← A, SP ← SP - 1", ""),
        ["PSHB"] = new("Push B", "Stack ← B, SP ← SP - 1", ""),
        ["PSHX"] = new("Push X", "Stack ← X (low byte first), SP ← SP - 2", "The high byte ends up at the lower address."),
        ["PSHY"] = new("Push Y", "Stack ← Y (low byte first), SP ← SP - 2", ""),
        ["PULA"] = new("Pull A", "SP ← SP + 1, A ← stack", ""),
        ["PULB"] = new("Pull B", "SP ← SP + 1, B ← stack", ""),
        ["PULX"] = new("Pull X", "SP ← SP + 2, X ← stack (high byte first)", ""),
        ["PULY"] = new("Pull Y", "SP ← SP + 2, Y ← stack (high byte first)", ""),

        // ---- interrupts and control
        ["SWI"] = new("Software interrupt", "Push all registers; I ← 1; PC ← vector at $FFF6", ""),
        ["RTI"] = new("Return from interrupt", "Pull CCR, B, A, X, Y, PC", "Ends an interrupt service routine."),
        ["WAI"] = new("Wait for interrupt", "Push all registers, then wait for an interrupt", ""),
        ["CLI"] = new("Clear interrupt mask", "I ← 0", "Enables IRQ interrupts."),
        ["SEI"] = new("Set interrupt mask", "I ← 1", "Disables IRQ interrupts."),
        ["CLC"] = new("Clear carry", "C ← 0", ""),
        ["SEC"] = new("Set carry", "C ← 1", ""),
        ["CLV"] = new("Clear overflow", "V ← 0", ""),
        ["SEV"] = new("Set overflow", "V ← 1", ""),
        ["NOP"] = new("No operation", "Nothing (2 cycles)", ""),
        ["STOP"] = new("Stop", "Ends the program in the simulator", "Use exactly one STOP at the end of the main program."),
        ["TEST"] = new("Test mode instruction", "Factory test only", "Illegal in normal operating modes."),
    };

    /// <summary>Addressing-mode names and how to write each one.</summary>
    public static readonly (string Mode, string Example, string Meaning)[] AddressingModes =
    {
        ("Inherent", "INCA", "No operand; the instruction names its register."),
        ("Immediate", "LDAA #$10", "# means the operand is the value itself."),
        ("Direct", "LDAA $10", "Address $00-$FF (1-byte address, faster)."),
        ("Extended", "LDAA $B000", "Any 16-bit address. A label defined later in the program is always assembled as extended."),
        ("Indexed", "LDAA 2,X", "Address = X (or Y) + an unsigned offset 0 to 255."),
        ("Relative", "BNE WHILE", "Branches: the target must be within -128 to +127 bytes."),
    };

    /// <summary>Short reference for the source-line format, numbers, and expressions.</summary>
    public static readonly (string Topic, string Text)[] Syntax =
    {
        ("Line format", "LABEL  MNEMONIC  OPERAND  comment. A label starts in column 1; everything else starts after a tab or space. Fields are separated by tabs or spaces, so there are no spaces inside the operand: LDAA COUNT+1, not LDAA COUNT + 1."),
        ("Comments", "A * or ; in column 1 makes the whole line a comment. A * or ; where the mnemonic would start also begins a comment, after a tab or after a label (LOOP\t* top of the loop defines LOOP at the next instruction's address). Anything after the operand is a comment; no special character is needed. An instruction with no operand (INCA) treats everything after it as a comment."),
        ("Labels", "Start with a letter, '.', or '_'. Upper and lower case are different (LOOP and loop are two labels). Each label may be defined only once. Mnemonics and directives can be written in either case."),
        ("Numbers", "Decimal 25, hexadecimal $19, binary %00011001, octal @31, character 'A."),
        ("Expressions", "+ - / % & | ^ are worked strictly left to right: 10-2/4 is 2. There is no * and no parentheses; as in Wookie, the operand ends where they start (the assembler warns)."),
        ("Directives", "ORG, EQU, FCB, FDB, FCC, RMB, BSZ, ZMB, FILL, END, OPT, PAGE, NAM, TTL, and SPC are described at the top of the list on the left."),
    };

    /// <summary>One assembler directive: what it does, how to write it, and notes.</summary>
    public sealed record DirectiveDoc(string Name, string Title, string Syntax, string Notes);

    /// <summary>The directives, in the order the Help tab lists them (before the instructions).</summary>
    public static readonly DirectiveDoc[] Directives =
    {
        new("ORG", "Set the address", "ORG address",
            "The code or data on the following lines goes at this address. A program usually has several: for example " +
            "ORG $B000 before the data and ORG $C000 before the code. The address can use only labels defined on earlier lines."),
        new("EQU", "Give a name to a value", "NAME  EQU  value",
            "Defines NAME as the value, for example PORTC EQU $1003 or COUNT EQU 5. It uses no memory. The label is " +
            "required, and the value can use only labels defined on earlier lines."),
        new("FCB", "Store bytes (form constant byte)", "[label]  FCB  value,value,...",
            "Stores one byte for each value, for example TABLE FCB 23,7,$5B,'A. Each value must fit in one byte " +
            "(0 to 255, or -128 to -1). Separate the values with commas."),
        new("FDB", "Store 16-bit values (form double byte)", "[label]  FDB  value,value,...",
            "Stores two bytes for each value, high byte first: W FDB $1234 stores $12 and then $34. " +
            "Separate the values with commas."),
        new("FCC", "Store characters (form constant characters)", "[label]  FCC  /text/",
            "Stores the ASCII code of each character between two matching delimiters. The delimiter can be any " +
            "character that is not in the text, for example / or \". Spaces between the delimiters are stored."),
        new("RMB", "Reserve bytes (reserve memory bytes)", "[label]  RMB  count",
            "Reserves count bytes without giving them a value, for example RESULT RMB 2. The simulator stops with an " +
            "error if the program reads one of these bytes before writing it. The count can use only labels defined on earlier lines."),
        new("BSZ", "Store zero bytes (block storage of zeros)", "[label]  BSZ  count",
            "Stores count bytes of 0. ZMB is the same directive."),
        new("ZMB", "Store zero bytes (zero memory bytes)", "[label]  ZMB  count",
            "Stores count bytes of 0. BSZ is the same directive."),
        new("FILL", "Store a value several times", "[label]  FILL  value,count",
            "Stores the value count times: FILL $AA,4 stores four bytes of $AA."),
        new("END", "End of the program", "END",
            "Marks the end of the source. As in Wookie, lines after END are still assembled; the assembler warns at the first one."),
        new("OPT", "Assembler options (ignored)", "OPT  option",
            "Other Motorola assemblers use OPT to turn listing features on or off. Wookie and this assembler accept it and ignore it."),
        new("PAGE", "Start a new listing page", "PAGE",
            "Starts a new page in the listing (.lst file), with the file name and page number at the top, as Wookie does. " +
            "It does not change the program."),
        new("NAM", "Program name (ignored)", "NAM  name",
            "Other Motorola assemblers print the name at the top of the listing. Wookie and this assembler accept it and ignore it."),
        new("TTL", "Listing title (ignored)", "TTL  title",
            "Other Motorola assemblers print the title at the top of each listing page. Wookie and this assembler accept it and ignore it."),
        new("SPC", "Blank lines in the listing (ignored)", "SPC  count",
            "Other Motorola assemblers skip lines in the listing. Wookie and this assembler accept it and ignore it."),
    };

    /// <summary>The directive with this name (any case), or null.</summary>
    public static DirectiveDoc? Directive(string name)
    {
        string n = name.ToUpperInvariant();
        return Directives.FirstOrDefault(d => d.Name == n);
    }

    /// <summary>Closest known mnemonic or directive to a mistyped one, or null if nothing is close.</summary>
    public static string? Suggest(string word)
    {
        string w = word.ToUpperInvariant();
        string? best = null;
        int bestDistance = int.MaxValue;
        foreach (var candidate in Hc11OpcodeTable.ByMnemonic.Keys.Concat(Hc11OpcodeTable.Aliases.Keys).Concat(Directives.Select(d => d.Name)))
        {
            string c = candidate.ToUpperInvariant();
            int d = Distance(w, c);
            // Ties go to a candidate that starts with what was typed (BIT -> BITA), then to one with the same first
            // letter (typos rarely change the first letter).
            bool better = d < bestDistance ||
                          (d == bestDistance && null != best && Rank(c) > Rank(best));
            if (better) { bestDistance = d; best = c; }
        }
        return bestDistance <= (3 >= w.Length ? 1 : 2) ? best : null;

        int Rank(string candidate) =>
            candidate.StartsWith(w, StringComparison.Ordinal) ? 2 : 0 < candidate.Length && candidate[0] == w[0] ? 1 : 0;
    }

    /// <summary>The candidate closest to a mistyped name (ignoring case), or null if nothing is close.</summary>
    public static string? Closest(string word, IEnumerable<string> candidates)
    {
        string w = word.ToUpperInvariant();
        string? best = null;
        int bestDistance = int.MaxValue;
        foreach (var candidate in candidates)
        {
            int d = Distance(w, candidate.ToUpperInvariant());
            if (d < bestDistance) { bestDistance = d; best = candidate; }
        }
        return 3 <= w.Length && bestDistance <= (4 >= w.Length ? 1 : 2) ? best : null;
    }

    /// <summary>Edit distance counting insertions, deletions, substitutions, and swaps of adjacent letters.</summary>
    private static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; ++i) d[i, 0] = i;
        for (int j = 0; j <= b.Length; ++j) d[0, j] = j;
        for (int i = 1; i <= a.Length; ++i)
        {
            for (int j = 1; j <= b.Length; ++j)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (1 < i && 1 < j && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                    d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
            }
        }
        return d[a.Length, b.Length];
    }
}
