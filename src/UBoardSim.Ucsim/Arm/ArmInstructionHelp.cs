// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Armv6-M Architecture Reference Manual (DDI 0419), chapter A6 (each instruction's operation and flags), and the
// Cortex-M0+ Technical Reference Manual (DDI 0484), section 3.3 (the cycles).

namespace UBoardSim.Ucsim.Processors;

/// <summary>
/// Descriptions of the Cortex-M0+'s instructions and of the assembler's directives. Notation: Rd is the destination register, Rn and
/// Rm are the sources, imm a constant, and (x) the memory at the address x.
/// </summary>
internal static class ArmInstructionHelp
{
    private const string LowOnly = "Takes r0 to r7.";
    private const string Destructive = "Rd is also the first source. " + LowOnly;
    private const string Reach = "Reaches 256 bytes either way; for farther, branch the opposite way around a B.";
    private const string Port = "1 cycle for the registers of SIO (the pins).";
    private const string Compared = "CMP's flags, or those of any instruction that sets them, decide.";
    private const string LogicFlags = "**--", AllFlags = "****", NoFlags = "----", ShiftFlags = "***-";

    /// <summary>The instructions, by mnemonic in capitals.</summary>
    public static IReadOnlyDictionary<string, GnuInstructionDoc> Docs { get; } = Build();

    private static readonly Dictionary<string, string> Aliases = new()
    {
        ["CPY"] = "MOV", ["SWI"] = "SVC", ["BHS"] = "BCS", ["BLO"] = "BCC", ["BAL"] = "B", ["NEGS"] = "RSBS",
        ["LDMIA"] = "LDM", ["LDMFD"] = "LDM", ["STMIA"] = "STM", ["STMEA"] = "STM",
        ["CMPS"] = "CMP", ["CMNS"] = "CMN", ["TSTS"] = "TST", ["LDSB"] = "LDRSB", ["LDSH"] = "LDRSH",
    };

    /// <summary>The entry for a mnemonic as written, in either case. Null for none.</summary>
    public static string? KeyOf(string mnemonic)
    {
        string name = mnemonic.ToUpperInvariant();
        name = name.EndsWith(".N", StringComparison.Ordinal) ? name[..^2] : name;
        name = Aliases.GetValueOrDefault(name, name);
        return Docs.ContainsKey(name) ? name : null;
    }

    /// <summary>The other ways to write an instruction, or "".</summary>
    public static string AliasesOf(string name) => string.Join(", ", Aliases.Where(alias => name == alias.Value).Select(alias => alias.Key));

    private static Dictionary<string, GnuInstructionDoc> Build()
    {
        var docs = new Dictionary<string, GnuInstructionDoc>(StringComparer.OrdinalIgnoreCase);
        void Add(string mnemonic, string name, string operation, string cycles, string flags, string example, string notes = "") =>
            docs.Add(mnemonic, new GnuInstructionDoc(name, operation, cycles, example, notes, flags));

        Add("MOVS", "Move, and set the flags", "Rd ← imm, or Rd ← Rm", "1", LogicFlags, "movs r0, #25", "imm is 0 to 255; ldr r0, =1000 loads any number. " + LowOnly);
        Add("MOV", "Move", "Rd ← Rm", "1", NoFlags, "mov r8, r0", "Takes any two registers, and leaves the flags alone. It takes no constant: write movs.");
        Add("MVNS", "Move NOT", "Rd ← NOT Rm", "1", LogicFlags, "mvns r0, r1", "Inverts every bit. " + LowOnly);
        Add("ADDS", "Add, and set the flags", "Rd ← Rn + Rm, or Rd ← Rn + imm", "1", AllFlags, "adds r0, r1, r2", "imm is 0 to 255 when Rd is also Rn (adds r0, #25), and else 0 to 7. " + LowOnly);
        Add("ADD", "Add", "Rd ← Rd + Rm, or SP ← SP + imm", "1", NoFlags, "add r0, r8", "Takes any registers, and leaves the flags alone. With a constant it is for sp: add sp, #8, or add r0, sp, #4.");
        Add("ADCS", "Add with carry", "Rd ← Rd + Rm + C", "1", AllFlags, "adcs r0, r1", "Adds the upper halves of 64-bit numbers, after ADDS of the lower ones. " + Destructive);
        Add("SUBS", "Subtract, and set the flags", "Rd ← Rn − Rm, or Rd ← Rn − imm", "1", AllFlags, "subs r0, #1", "imm is 0 to 255 when Rd is also Rn, and else 0 to 7. C is 0 when it borrows. With BNE after it, it ends a counting loop. " + LowOnly);
        Add("SUB", "Subtract from SP", "SP ← SP − imm", "1", NoFlags, "sub sp, #8", "Makes room on the stack. imm is a multiple of 4, up to 508. For other registers write subs.");
        Add("SBCS", "Subtract with carry", "Rd ← Rd − Rm − NOT C", "1", AllFlags, "sbcs r0, r1", "Subtracts the upper halves of 64-bit numbers, after SUBS of the lower ones. " + Destructive);
        Add("RSBS", "Reverse subtract from 0", "Rd ← 0 − Rn", "1", AllFlags, "rsbs r0, r1, #0", "Changes the sign. The constant is always 0. " + LowOnly);
        Add("MULS", "Multiply", "Rd ← lower 32 bits of Rd × Rm", "1", LogicFlags, "muls r0, r1", "The same for signed and unsigned values. There is no divide instruction: SIO has a divider. " + Destructive);
        Add("CMP", "Compare", "Rn − Rm, or Rn − imm", "1", AllFlags, "cmp r0, #10", "Sets the flags and changes no register. imm is 0 to 255.");
        Add("CMN", "Compare with the negative", "Rn + Rm", "1", AllFlags, "cmn r0, r1", "Sets the flags as ADDS does, and changes no register. " + LowOnly);

        Add("ANDS", "Logical AND", "Rd ← Rd AND Rm", "1", LogicFlags, "ands r0, r1", "Keeps the bits that are 1 in Rm and clears the others. It takes no constant. " + Destructive);
        Add("ORRS", "Logical OR", "Rd ← Rd OR Rm", "1", LogicFlags, "orrs r0, r1", "Sets the bits that are 1 in Rm. " + Destructive);
        Add("EORS", "Exclusive OR", "Rd ← Rd XOR Rm", "1", LogicFlags, "eors r0, r1", "Inverts the bits that are 1 in Rm. " + Destructive);
        Add("BICS", "Bit clear", "Rd ← Rd AND NOT Rm", "1", LogicFlags, "bics r0, r1", "Clears the bits that are 1 in Rm. " + Destructive);
        Add("TST", "Test bits", "Rn AND Rm", "1", LogicFlags, "tst r0, r1", "Sets the flags and changes no register: Z is 1 when no bit is 1 in both. " + LowOnly);
        Add("LSLS", "Logical shift left", "Rd ← Rm << imm, or Rd ← Rd << Rm", "1", ShiftFlags, "lsls r0, r1, #2", "Zeros come in from the right, and C is the last bit out. Each place multiplies by 2. imm is 0 to 31. " + LowOnly);
        Add("LSRS", "Logical shift right", "Rd ← Rm >> imm, or Rd ← Rd >> Rm, unsigned", "1", ShiftFlags, "lsrs r0, r1, #2", "Zeros come in from the left. Divides an unsigned value by 2 for each place. imm is 1 to 32. " + LowOnly);
        Add("ASRS", "Arithmetic shift right", "Rd ← Rm >> imm, or Rd ← Rd >> Rm, signed", "1", ShiftFlags, "asrs r0, r1, #2", "Copies of the sign bit come in from the left. imm is 1 to 32. " + LowOnly);
        Add("RORS", "Rotate right", "Rd ← Rd rotated right by Rm", "1", ShiftFlags, "rors r0, r1", "The bits that leave on the right come in from the left. " + Destructive);
        Add("REV", "Reverse the bytes", "Rd ← Rm with its 4 bytes in reverse order", "1", NoFlags, "rev r0, r1", LowOnly);
        Add("REV16", "Reverse the bytes of each half", "Rd ← Rm with the 2 bytes of each half exchanged", "1", NoFlags, "rev16 r0, r1", LowOnly);
        Add("REVSH", "Reverse the lower half's bytes", "Rd ← the lower 2 bytes of Rm exchanged, signed", "1", NoFlags, "revsh r0, r1", LowOnly);
        Add("SXTB", "Sign-extend byte", "Rd ← lowest byte of Rm, signed", "1", NoFlags, "sxtb r0, r1", LowOnly);
        Add("SXTH", "Sign-extend halfword", "Rd ← lower 2 bytes of Rm, signed", "1", NoFlags, "sxth r0, r1", LowOnly);
        Add("UXTB", "Zero-extend byte", "Rd ← lowest byte of Rm", "1", NoFlags, "uxtb r0, r1", "Clears the upper 3 bytes. " + LowOnly);
        Add("UXTH", "Zero-extend halfword", "Rd ← lower 2 bytes of Rm", "1", NoFlags, "uxth r0, r1", "Clears the upper 2 bytes. " + LowOnly);

        Add("LDR", "Load word", "Rd ← (Rn + offset), 4 bytes", "1 or 2", NoFlags, "ldr r0, [r1, #4]",
            "offset is a multiple of 4 up to 124 (1020 with sp), or a register: ldr r0, [r1, r2]. The address must be a multiple of 4. ldr r0, =count loads an address, and ldr r0, =1000 a number, from a literal pool. " + Port);
        Add("LDRH", "Load halfword", "Rd ← (Rn + offset), 2 bytes", "1 or 2", NoFlags, "ldrh r0, [r1, #2]", "Fills the upper half with zeros. offset is a multiple of 2 up to 62, or a register.");
        Add("LDRB", "Load byte", "Rd ← (Rn + offset), 1 byte", "1 or 2", NoFlags, "ldrb r0, [r1]", "Fills the upper 3 bytes with zeros. Use it for characters. offset is 0 to 31, or a register.");
        Add("LDRSH", "Load halfword, signed", "Rd ← (Rn + Rm), 2 bytes, signed", "1 or 2", NoFlags, "ldrsh r0, [r1, r2]", "Extends the value with its sign. The offset is always a register.");
        Add("LDRSB", "Load byte, signed", "Rd ← (Rn + Rm), 1 byte, signed", "1 or 2", NoFlags, "ldrsb r0, [r1, r2]", "Extends the value with its sign. The offset is always a register.");
        Add("STR", "Store word", "(Rn + offset) ← Rd, 4 bytes", "1 or 2", NoFlags, "str r0, [r1]", "The register to store comes first. offset is as for LDR. " + Port);
        Add("STRH", "Store halfword", "(Rn + offset) ← lower 2 bytes of Rd", "1 or 2", NoFlags, "strh r0, [r1]", "Write an I/O register with STR: the chip copies a halfword to both halves of the register.");
        Add("STRB", "Store byte", "(Rn + offset) ← lowest byte of Rd", "1 or 2", NoFlags, "strb r0, [r1]", "Write an I/O register with STR: the chip copies a byte to all 4 bytes of the register.");
        Add("LDM", "Load several", "registers ← (Rn), Rn ← Rn + 4 × their number", "2 or more", NoFlags, "ldm r0!, {r1, r2}", "Takes 1 cycle and 1 more for each register. The lowest register comes from the lowest address. With Rn in the list there is no !, and Rn is loaded.");
        Add("STM", "Store several", "(Rn) ← registers, Rn ← Rn + 4 × their number", "2 or more", NoFlags, "stm r0!, {r1, r2}", "Takes 1 cycle and 1 more for each register. The lowest register goes to the lowest address.");
        Add("PUSH", "Push on the stack", "SP ← SP − 4 × number, (SP) ← registers", "2 or more", NoFlags, "push {r4, lr}", "Takes r0 to r7 and lr. A subroutine that calls another, or that changes r4 to r7, starts with it. 1 cycle and 1 more for each register.");
        Add("POP", "Pop from the stack", "registers ← (SP), SP ← SP + 4 × number", "2 or more", NoFlags, "pop {r4, pc}", "Takes r0 to r7 and pc: popping the pushed lr into pc returns from the subroutine. 1 cycle and 1 more for each register, and 2 more with pc.");
        Add("ADR", "Address near the PC", "Rd ← address", "1", NoFlags, "adr r0, table", "The address of a label in .text up to 1020 bytes farther on, on a multiple of 4. " + LowOnly);

        Add("B", "Branch", "PC ← target", "2", NoFlags, "b loop", "Reaches 2 KB either way.");
        Add("BL", "Branch with link", "LR ← return address, PC ← target", "3", NoFlags, "bl delay", "Calls a subroutine. A subroutine that calls another saves lr on the stack first.");
        Add("BX", "Branch to a register", "PC ← Rm", "2", NoFlags, "bx lr", "Returns from a subroutine. Bit 0 of the address must be 1, as in a .thumb_func label's address. In main, it ends the program.");
        Add("BLX", "Branch with link to a register", "LR ← return address, PC ← Rm", "2", NoFlags, "blx r3", "Calls a subroutine at an address in a register, such as one from ldr r3, =delay. Bit 0 of the address must be 1: put .thumb_func before the label.");
        Add("BEQ", "Branch if equal", "if Z = 1, PC ← target", "1 or 2", NoFlags, "beq done", $"{Compared} {Reach}");
        Add("BNE", "Branch if not equal", "if Z = 0, PC ← target", "1 or 2", NoFlags, "bne loop", $"{Compared} {Reach}");
        Add("BCS", "Branch if carry set", "if C = 1, PC ← target", "1 or 2", NoFlags, "bcs done", "After CMP: Rn is higher than or the same as the other, unsigned. " + Reach);
        Add("BCC", "Branch if carry clear", "if C = 0, PC ← target", "1 or 2", NoFlags, "bcc loop", "After CMP: Rn is lower than the other, unsigned. " + Reach);
        Add("BMI", "Branch if minus", "if N = 1, PC ← target", "1 or 2", NoFlags, "bmi negative", Reach);
        Add("BPL", "Branch if plus", "if N = 0, PC ← target", "1 or 2", NoFlags, "bpl loop", "The result was 0 or more. " + Reach);
        Add("BVS", "Branch if overflow", "if V = 1, PC ← target", "1 or 2", NoFlags, "bvs error", "The signed result did not fit in 32 bits. " + Reach);
        Add("BVC", "Branch if no overflow", "if V = 0, PC ← target", "1 or 2", NoFlags, "bvc fits", Reach);
        Add("BHI", "Branch if higher", "if C = 1 and Z = 0, PC ← target", "1 or 2", NoFlags, "bhi loop", "After CMP, for unsigned values, such as addresses. " + Reach);
        Add("BLS", "Branch if lower or same", "if C = 0 or Z = 1, PC ← target", "1 or 2", NoFlags, "bls loop", "After CMP, for unsigned values, such as addresses. " + Reach);
        Add("BGE", "Branch if greater or equal", "if N = V, PC ← target", "1 or 2", NoFlags, "bge done", "After CMP, for signed values. " + Reach);
        Add("BLT", "Branch if less than", "if N ≠ V, PC ← target", "1 or 2", NoFlags, "blt loop", "After CMP, for signed values. " + Reach);
        Add("BGT", "Branch if greater than", "if Z = 0 and N = V, PC ← target", "1 or 2", NoFlags, "bgt loop", "After CMP, for signed values. " + Reach);
        Add("BLE", "Branch if less or equal", "if Z = 1 or N ≠ V, PC ← target", "1 or 2", NoFlags, "ble loop", "After CMP, for signed values. " + Reach);

        Add("NOP", "No operation", "", "1", NoFlags, "nop");
        Add("CPSID", "Turn interrupts off", "PRIMASK ← 1", "1", NoFlags, "cpsid i", "An interrupt that comes waits until CPSIE.");
        Add("CPSIE", "Turn interrupts on", "PRIMASK ← 0", "1", NoFlags, "cpsie i", "They are on when the program starts.");
        Add("MRS", "Read a special register", "Rd ← special register", "3", NoFlags, "mrs r0, primask", "The registers are apsr, ipsr, epsr, xpsr, msp, psp, primask, and control.");
        Add("MSR", "Write a special register", "special register ← Rn", "3", NoFlags, "msr primask, r0", "Writing apsr sets the flags. After control, write isb.");
        Add("SVC", "Supervisor call", "exception 11", "17", NoFlags, "svc #0", "Runs isr_svcall. For an operating system's calls.");
        Add("WFI", "Wait for interrupt", "wait", "2", NoFlags, "wfi", "Stops the CPU until an enabled interrupt is waiting. The peripherals go on.");
        Add("WFE", "Wait for event", "wait", "2", NoFlags, "wfe", "Stops the CPU until an event, such as the other core's SEV or an interrupt.");
        Add("SEV", "Send an event", "wake a core that waits in WFE", "1", NoFlags, "sev");
        Add("YIELD", "Yield", "", "1", NoFlags, "yield", "A hint that does nothing on this core.");
        Add("DMB", "Data memory barrier", "finish earlier memory accesses first", "3", NoFlags, "dmb", "Orders accesses that the other core or the DMA sees.");
        Add("DSB", "Data synchronization barrier", "finish earlier memory accesses first", "3", NoFlags, "dsb", "No later instruction runs until they are done.");
        Add("ISB", "Instruction synchronization barrier", "fetch the next instructions again", "3", NoFlags, "isb", "For a program that has written instructions or CONTROL.");
        Add("BKPT", "Breakpoint", "HardFault", "15", NoFlags, "bkpt #0", "Stops a program under a debugger. Without one, it is a HardFault.");
        Add("UDF", "Undefined instruction", "HardFault", "15", NoFlags, "udf #0", "For a place that must never be reached.");
        return docs;
    }

    /// <summary>The assembler's directives, in the Help list's order.</summary>
    public static IReadOnlyList<DirectiveEntry> Directives { get; } =
    [
        new("#include", "The chip's names", "#include \"hardware/regs/sio.h\"", "Gives the program the pico-sdk's names of a peripheral's registers and their bits: SIO_GPIO_OUT_OFFSET, RESETS_RESET_PWM_BITS. The peripherals' addresses, such as SIO_BASE, are in hardware/regs/addressmap.h, which every program needs with the others."),
        .. GnuHelp.Directives("#define"),
        new(".syntax", "The kind of syntax", ".syntax unified", "Put it at the top. Without it, the GNU assembler reads an older syntax, in which ADDS is not an instruction."),
        new(".thumb_func", "A function follows", ".thumb_func", "Put it before main, an interrupt's routine, and a subroutine called with BLX: it sets bit 0 of the label's address wherever the program uses the address as data, as the chip needs. .type main, %function does the same."),
        .. GnuHelp.Directives(".equ", ".global", ".text", ".data", ".bss", ".section", ".byte"),
        new(".hword", "16-bit halfwords", "size: .hword 1000", "Two bytes for each value, the low byte first. .short and .2byte are the same."),
        .. GnuHelp.Directives(".word", ".ascii", ".asciz", ".float", ".space", ".fill", ".struct", ".org", ".comm", ".balign", ".align"),
        new(".ltorg", "The literal pool goes here", ".ltorg", "The values that ldr r0, =value loads are at the end of .text. In a program of more than 1 KB, put .ltorg after a bx lr or a b, where the program does not run into it. .pool is the same."),
        new(".req", "A name for a register", "count .req r4", "Every later count is r4."),
        new(".inst", "An instruction as a number", ".inst 0xBF00", "For an instruction by its opcode."),
        .. GnuHelp.Directives(".macro", ".altmacro", ".rept", ".if", ".include", ".incbin", ".end"),
    ];

    /// <summary>How a source line is written, a topic at a time.</summary>
    public static IReadOnlyList<ReferenceTopic> Syntax { get; } =
    [
        new("Lines", "A label ends with a colon and can be anywhere on the line (loop:). An instruction or a directive follows, then its operands with commas between them. ; ends a statement, so that another can follow on the line. Mnemonics and registers can be in either case."),
        new("Comments", "@ and // to the end of the line, and /* ... */ over several lines. A # in the first column starts a comment too, unless #include or #define follows. ; does not start one."),
        new("Constants", "A constant in an instruction has # before it: movs r0, #25. In a directive it has none: .word 25."),
        GnuHelp.Numbers,
        GnuHelp.Expressions,
        new("Registers", "r0 to r3 pass values to a subroutine, and r0 brings its result back; a subroutine may change them and r12. A subroutine that changes r4 to r11 puts them back. sp is the stack pointer (r13), lr the return address (r14), and pc the program counter (r15). Most instructions take only r0 to r7."),
        new("Flags", "An instruction whose name ends with s sets the flags: N for a negative result, Z for zero, C for a carry out of bit 31 (or no borrow), and V for a signed overflow. mov and add without s, loads, stores, and branches leave them alone."),
        GnuHelp.LocalLabels,
        new("Literal pools", "ldr r0, =value puts the value in the program, after it or at .ltorg, and loads it from there. It takes any number, and the address of any label."),
    ];

    /// <summary>How an operand says where the data is.</summary>
    public static IReadOnlyList<ReferenceTopic> AddressingModes { get; } =
    [
        new("Register   adds r0, r1, r2", "The data is in registers. Only loads and stores reach memory."),
        new("Immediate   movs r0, #25", "The constant is in the instruction, which has room for 0 to 255. ldr r0, =1000 loads any 32-bit number."),
        new("Base and offset   ldr r0, [r1, #4]", "The address is a register plus a constant: up to 31 bytes, halfwords, or words, by the size of the data."),
        new("Base and register   ldr r0, [r1, r2]", "The address is the sum of two registers."),
        new("On the stack   ldr r0, [sp, #4]", "The address is sp plus a multiple of 4 up to 1020."),
        new("Literal   ldr r0, =count", "The assembler puts the value in the program and loads it from there. Then ldr r1, [r0] reads the variable."),
        new("Several registers   ldm r0!, {r1-r3}", "One register after another from the address in r0, which goes on to the next one."),
        new("Relative   bne loop", "The target is a distance from the instruction, which the assembler works out."),
        new("Register indirect   bx lr", "The target is the address in a register, with bit 0 set."),
    ];
}

/// <summary>The Cortex-M0+'s instruction reference (<see cref="ArmInstructionHelp"/>).</summary>
public sealed class ArmReference : GnuReference
{
    public static ArmReference Instance { get; } = new();

    private ArmReference() : base(ArmInstructionHelp.Docs, ArmInstructionHelp.Directives)
    {
    }

    public override IReadOnlyList<GuideTopic> Guide => ArmGuide.Topics;

    public override IReadOnlyList<ReferenceTopic> Syntax => ArmInstructionHelp.Syntax;

    public override IReadOnlyList<ReferenceTopic> AddressingModes => ArmInstructionHelp.AddressingModes;

    public override string FlagsTitle => "Flags (xPSR)";

    public override string SearchHint => "Search: LDR, .data, branch, stack...";

    protected override string FlagNames => "NZCV";

    protected override string? KeyOf(string mnemonic) => ArmInstructionHelp.KeyOf(mnemonic);

    protected override string AliasesOf(string name) => ArmInstructionHelp.AliasesOf(name);

    protected override byte[] Code(string example)
    {
        string? label = LabelOf(example) is { } word && !ArmAssembler.IsRegisterOrSpecial(word) ? word : null;
        var result = ArmAssembler.Assemble($" .syntax unified\n {example}\n .balign 4\n{(null != label ? label + ":" : "")}\n", ArmProcessor.Layout);
        return result.Succeeded ? result.Listing[1].Bytes : [];
    }

    protected override string OpcodeText(byte[] code) => ArmProcessor.OpcodeText(code);
}
