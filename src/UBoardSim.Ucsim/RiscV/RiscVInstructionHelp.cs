// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: The RISC-V Instruction Set Manual, Volume I (each instruction's operation, and the pseudo-instructions in the
// RISC-V Assembly Programmer's Manual), and tools/measurements/c3_cycles for the cycles.

namespace UBoardSim.Ucsim.Processors;

/// <summary>Plain-language description of one mnemonic for the instruction reference.</summary>
/// <param name="Name">What the instruction is called.</param>
/// <param name="Operation">What it does, in register-transfer notation (← means "is loaded with").</param>
/// <param name="Cycles">Its clock cycles on the ESP32-C3, such as "1" or "1 or 3".</param>
/// <param name="Example">One use of it.</param>
/// <param name="Notes">Extra guidance; may be empty.</param>
internal sealed record RiscVInstructionDoc(string Name, string Operation, string Cycles, string Example, string Notes)
{
    /// <summary>The fewest cycles it takes.</summary>
    public int LeastCycles => int.Parse(Cycles.Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>
/// Descriptions of the RV32IMC instructions, the pseudo-instructions, and the assembler's directives. Notation: rd is the
/// destination register, rs1 and rs2 are the sources, imm a constant, and (x) the memory at the address x.
/// </summary>
internal static class RiscVInstructionHelp
{
    private const string Constant12 = "imm is -2048 to 2047.";
    private const string Reach = "Reaches 4 KB either way; for farther, the assembler branches around a jump.";
    private const string Swaps = " The assembler writes ";
    private const string AfterLoad = "The next instruction waits 1 more cycle if it uses rd.";
    private const string CsrConstant = "imm is 0 to 31, so it reaches the CSR's lowest 5 bits.";

    /// <summary>The instructions, by mnemonic in capitals.</summary>
    public static IReadOnlyDictionary<string, RiscVInstructionDoc> Docs { get; } = Build();

    /// <summary>The entry for a mnemonic as written, in either case: C.ADDI is ADDI in 16 bits. Null for none.</summary>
    public static string? KeyOf(string mnemonic)
    {
        string name = mnemonic.ToUpperInvariant();
        if (name.StartsWith("C.", StringComparison.Ordinal))
        {
            name = name[2..] switch { "LWSP" => "LW", "SWSP" => "SW", "ADDI16SP" or "ADDI4SPN" => "ADDI", var other => other };
        }
        name = name switch { "LLA" => "LA", "MOVE" => "MV", _ => name };
        return Docs.ContainsKey(name) ? name : null;
    }

    private static Dictionary<string, RiscVInstructionDoc> Build()
    {
        var docs = new Dictionary<string, RiscVInstructionDoc>(StringComparer.OrdinalIgnoreCase);
        void Add(string mnemonic, string name, string operation, string cycles, string example, string notes = "") =>
            docs.Add(mnemonic, new RiscVInstructionDoc(name, operation, cycles, example, notes));

        Add("ADD", "Add", "rd ← rs1 + rs2", "1", "add a0, a1, a2", "A carry out of bit 31 is lost: there are no flags. With a constant, the assembler writes ADDI.");
        Add("ADDI", "Add immediate", "rd ← rs1 + imm", "1", "addi a0, a0, 1", Constant12 + " There is no SUBI: add a negative constant.");
        Add("SUB", "Subtract", "rd ← rs1 − rs2", "1", "sub a0, a1, a2");
        Add("AND", "Logical AND", "rd ← rs1 AND rs2", "1", "and a0, a1, a2", "Keeps the bits of rs1 that are 1 in rs2 and clears the others.");
        Add("ANDI", "Logical AND with immediate", "rd ← rs1 AND imm", "1", "andi a0, a0, 0x0F", Constant12 + " Clears the bits that are 0 in imm.");
        Add("OR", "Logical OR", "rd ← rs1 OR rs2", "1", "or a0, a1, a2", "Sets the bits that are 1 in rs2.");
        Add("ORI", "Logical OR with immediate", "rd ← rs1 OR imm", "1", "ori a0, a0, 0x80", Constant12 + " Sets the bits that are 1 in imm.");
        Add("XOR", "Exclusive OR", "rd ← rs1 XOR rs2", "1", "xor a0, a1, a2", "Inverts the bits that are 1 in rs2.");
        Add("XORI", "Exclusive OR with immediate", "rd ← rs1 XOR imm", "1", "xori a0, a0, 1", Constant12 + " With -1 it inverts every bit (NOT).");
        Add("SLL", "Shift left logical", "rd ← rs1 << rs2", "1", "sll a0, a1, a2", "Shifts by the lowest 5 bits of rs2, with zeros from the right.");
        Add("SLLI", "Shift left logical by immediate", "rd ← rs1 << imm", "1", "slli a0, a0, 2", "imm is 0 to 31. Each place multiplies by 2.");
        Add("SRL", "Shift right logical", "rd ← rs1 >> rs2, unsigned", "1", "srl a0, a1, a2", "Zeros come in from the left.");
        Add("SRLI", "Shift right logical by immediate", "rd ← rs1 >> imm, unsigned", "1", "srli a0, a0, 2", "imm is 0 to 31. Divides an unsigned value by 2 for each place.");
        Add("SRA", "Shift right arithmetic", "rd ← rs1 >> rs2, signed", "1", "sra a0, a1, a2", "Copies of the sign bit come in from the left.");
        Add("SRAI", "Shift right arithmetic by immediate", "rd ← rs1 >> imm, signed", "1", "srai a0, a0, 2", "imm is 0 to 31. Copies of the sign bit come in from the left.");
        Add("SLT", "Set if less than", "rd ← 1 if rs1 < rs2, else 0", "1", "slt a0, a1, a2", "Compares signed values.");
        Add("SLTI", "Set if less than immediate", "rd ← 1 if rs1 < imm, else 0", "1", "slti a0, a1, 10", Constant12 + " Compares signed values.");
        Add("SLTU", "Set if less than, unsigned", "rd ← 1 if rs1 < rs2, else 0", "1", "sltu a0, a1, a2", "Compares unsigned values. After ADD, it gives the carry: sltu a3, a0, a1 for a0 = a1 + a2.");
        Add("SLTIU", "Set if less than immediate, unsigned", "rd ← 1 if rs1 < imm, else 0", "1", "sltiu a0, a1, 10", "The constant is extended with its sign first, and then taken as unsigned.");
        Add("LUI", "Load upper immediate", "rd ← imm × 4096", "1", "lui a0, 0x60004", "Sets the upper 20 bits and clears the lower 12. LI and LA use it for you.");
        Add("AUIPC", "Add upper immediate to PC", "rd ← PC + imm × 4096", "1", "auipc a0, 0", "The first half of LA and CALL.");

        Add("MUL", "Multiply", "rd ← lower 32 bits of rs1 × rs2", "1", "mul a0, a1, a2", "The same for signed and unsigned values.");
        Add("MULH", "Multiply, upper half", "rd ← upper 32 bits of rs1 × rs2", "5", "mulh a0, a1, a2", "Both are signed.");
        Add("MULHU", "Multiply, upper half, unsigned", "rd ← upper 32 bits of rs1 × rs2", "5", "mulhu a0, a1, a2", "Both are unsigned.");
        Add("MULHSU", "Multiply, upper half, signed with unsigned", "rd ← upper 32 bits of rs1 × rs2", "5", "mulhsu a0, a1, a2", "rs1 is signed, and rs2 is not.");
        Add("DIV", "Divide", "rd ← rs1 / rs2", "3 to 35", "div a0, a1, a2", "Signed; rounds toward 0. A divisor of 0 gives -1, with no error. A larger divisor takes fewer cycles.");
        Add("DIVU", "Divide, unsigned", "rd ← rs1 / rs2", "3 to 35", "divu a0, a1, a2", "A divisor of 0 gives 0xFFFFFFFF, with no error.");
        Add("REM", "Remainder", "rd ← remainder of rs1 / rs2", "3 to 35", "rem a0, a1, a2", "Has the sign of rs1. A divisor of 0 gives rs1.");
        Add("REMU", "Remainder, unsigned", "rd ← remainder of rs1 / rs2", "3 to 35", "remu a0, a1, a2", "A divisor of 0 gives rs1.");

        Add("LW", "Load word", "rd ← (rs1 + imm), 4 bytes", "1", "lw a0, 4(a1)", $"{Constant12} {AfterLoad} An I/O register is read this way. lw a0, count reads a variable by its name.");
        Add("LH", "Load halfword", "rd ← (rs1 + imm), 2 bytes, signed", "1", "lh a0, 2(a1)", "Extends the value with its sign. " + AfterLoad);
        Add("LHU", "Load halfword, unsigned", "rd ← (rs1 + imm), 2 bytes", "1", "lhu a0, 2(a1)", "Fills the upper half with zeros. " + AfterLoad);
        Add("LB", "Load byte", "rd ← (rs1 + imm), 1 byte, signed", "1", "lb a0, 0(a1)", "Extends the value with its sign. " + AfterLoad);
        Add("LBU", "Load byte, unsigned", "rd ← (rs1 + imm), 1 byte", "1", "lbu a0, 0(a1)", "Fills the upper 3 bytes with zeros. Use it for characters. " + AfterLoad);
        Add("SW", "Store word", "(rs1 + imm) ← rs2, 4 bytes", "1", "sw a0, 4(a1)", Constant12 + " An I/O register is written this way. sw a0, count, t0 writes a variable by its name, with t0 for its address.");
        Add("SH", "Store halfword", "(rs1 + imm) ← lower 2 bytes of rs2", "1", "sh a0, 2(a1)", "Does not work on I/O registers: they take only words.");
        Add("SB", "Store byte", "(rs1 + imm) ← lowest byte of rs2", "1", "sb a0, 0(a1)", "Does not work on I/O registers: they take only words.");

        Add("BEQ", "Branch if equal", "if rs1 = rs2, PC ← target", "1 or 3", "beq a0, a1, same", Reach);
        Add("BNE", "Branch if not equal", "if rs1 ≠ rs2, PC ← target", "1 or 3", "bne a0, a1, loop", Reach);
        Add("BLT", "Branch if less than", "if rs1 < rs2, PC ← target", "1 or 3", "blt a0, a1, loop", "Compares signed values. " + Reach);
        Add("BGE", "Branch if greater or equal", "if rs1 ≥ rs2, PC ← target", "1 or 3", "bge a0, a1, done", "Compares signed values. " + Reach);
        Add("BLTU", "Branch if less than, unsigned", "if rs1 < rs2, PC ← target", "1 or 3", "bltu a0, a1, loop", "Compares unsigned values, such as addresses. " + Reach);
        Add("BGEU", "Branch if greater or equal, unsigned", "if rs1 ≥ rs2, PC ← target", "1 or 3", "bgeu a0, a1, done", "Compares unsigned values, such as addresses. " + Reach);
        Add("BGT", "Branch if greater than", "if rs1 > rs2, PC ← target", "1 or 3", "bgt a0, a1, loop", "Compares signed values." + Swaps + "BLT with the registers the other way around.");
        Add("BLE", "Branch if less or equal", "if rs1 ≤ rs2, PC ← target", "1 or 3", "ble a0, a1, loop", "Compares signed values." + Swaps + "BGE with the registers the other way around.");
        Add("BGTU", "Branch if greater than, unsigned", "if rs1 > rs2, PC ← target", "1 or 3", "bgtu a0, a1, loop", "Compares unsigned values." + Swaps + "BLTU with the registers the other way around.");
        Add("BLEU", "Branch if less or equal, unsigned", "if rs1 ≤ rs2, PC ← target", "1 or 3", "bleu a0, a1, loop", "Compares unsigned values." + Swaps + "BGEU with the registers the other way around.");
        Add("BEQZ", "Branch if zero", "if rs1 = 0, PC ← target", "1 or 3", "beqz a0, done", "BEQ with the register zero.");
        Add("BNEZ", "Branch if not zero", "if rs1 ≠ 0, PC ← target", "1 or 3", "bnez a0, loop", "BNE with the register zero. After addi a0, a0, -1, it ends a counting loop.");
        Add("BLEZ", "Branch if zero or less", "if rs1 ≤ 0, PC ← target", "1 or 3", "blez a0, done", "Signed.");
        Add("BGEZ", "Branch if zero or greater", "if rs1 ≥ 0, PC ← target", "1 or 3", "bgez a0, loop", "Signed.");
        Add("BLTZ", "Branch if less than zero", "if rs1 < 0, PC ← target", "1 or 3", "bltz a0, negative", "Signed.");
        Add("BGTZ", "Branch if greater than zero", "if rs1 > 0, PC ← target", "1 or 3", "bgtz a0, loop", "Signed.");
        Add("J", "Jump", "PC ← target", "2", "j loop", "JAL that keeps no return address. Reaches 1 MB either way.");
        Add("JAL", "Jump and link", "rd ← PC + 4, PC ← target", "2", "jal delay", "Calls a subroutine: with one operand, rd is ra. In 16 bits the return address is PC + 2. A subroutine that calls another saves ra on the stack first.");
        Add("JR", "Jump to register", "PC ← rs1", "2", "jr a0", "Jumps to an address in a register, such as one from a table.");
        Add("JALR", "Jump and link register", "rd ← PC + 4, PC ← rs1 + imm", "2", "jalr a0", "Calls a subroutine at an address in a register: with one operand, rd is ra. In 16 bits the return address is PC + 2.");
        Add("CALL", "Call a subroutine", "ra ← PC + 8, PC ← target", "3", "call delay", "Two instructions, AUIPC and JALR, which reach any address. JAL is shorter.");
        Add("TAIL", "Jump to a subroutine as the last thing", "PC ← target", "3", "tail delay", "The subroutine returns to this one's caller. Two instructions, which change t1.");
        Add("RET", "Return from subroutine", "PC ← ra", "2", "ret", "In main, it ends the program.");

        Add("LI", "Load immediate", "rd ← imm", "1", "li a0, 1000", "Any 32-bit number: ADDI, or LUI and ADDI (2 cycles). It also takes a register's address by name: li a0, GPIO_OUT_REG.");
        Add("LA", "Load address", "rd ← address", "2", "la a0, count", "The address of a label. Two instructions, AUIPC and ADDI.");
        Add("MV", "Move", "rd ← rs1", "1", "mv a0, a1", "Copies a register.");
        Add("NOT", "One's complement", "rd ← NOT rs1", "1", "not a0, a1", "Inverts every bit.");
        Add("NEG", "Two's complement", "rd ← 0 − rs1", "1", "neg a0, a1", "Changes the sign.");
        Add("SEQZ", "Set if zero", "rd ← 1 if rs1 = 0, else 0", "1", "seqz a0, a1");
        Add("SNEZ", "Set if not zero", "rd ← 1 if rs1 ≠ 0, else 0", "1", "snez a0, a1");
        Add("SLTZ", "Set if less than zero", "rd ← 1 if rs1 < 0, else 0", "1", "sltz a0, a1", "Signed.");
        Add("SGTZ", "Set if greater than zero", "rd ← 1 if rs1 > 0, else 0", "1", "sgtz a0, a1", "Signed.");
        Add("SGT", "Set if greater than", "rd ← 1 if rs1 > rs2, else 0", "1", "sgt a0, a1, a2", "Compares signed values.");
        Add("SGTU", "Set if greater than, unsigned", "rd ← 1 if rs1 > rs2, else 0", "1", "sgtu a0, a1, a2", "Compares unsigned values.");
        Add("ZEXT.B", "Zero-extend byte", "rd ← lowest byte of rs1", "1", "zext.b a0, a1", "Clears the upper 3 bytes.");
        Add("ZEXT.H", "Zero-extend halfword", "rd ← lower 2 bytes of rs1", "2", "zext.h a0, a1", "Two shifts.");
        Add("SEXT.B", "Sign-extend byte", "rd ← lowest byte of rs1, signed", "2", "sext.b a0, a1", "Two shifts.");
        Add("SEXT.H", "Sign-extend halfword", "rd ← lower 2 bytes of rs1, signed", "2", "sext.h a0, a1", "Two shifts.");
        Add("NOP", "No operation", "", "1", "nop");

        Add("CSRRW", "Read and write a CSR", "rd ← CSR, CSR ← rs1", "1 or 4", "csrrw a0, mscratch, a1", "CSRs are the CPU's control and status registers, such as mstatus. mstatus takes 4 cycles, and the others 1.");
        Add("CSRRS", "Read a CSR and set bits", "rd ← CSR, CSR ← CSR OR rs1", "1 or 4", "csrrs a0, mstatus, a1");
        Add("CSRRC", "Read a CSR and clear bits", "rd ← CSR, CSR ← CSR AND NOT rs1", "1 or 4", "csrrc a0, mstatus, a1");
        Add("CSRRWI", "Read and write a CSR, immediate", "rd ← CSR, CSR ← imm", "1 or 4", "csrrwi a0, mscratch, 5", CsrConstant);
        Add("CSRRSI", "Read a CSR and set bits, immediate", "rd ← CSR, CSR ← CSR OR imm", "1 or 4", "csrrsi a0, mstatus, 8", CsrConstant);
        Add("CSRRCI", "Read a CSR and clear bits, immediate", "rd ← CSR, CSR ← CSR AND NOT imm", "1 or 4", "csrrci a0, mstatus, 8", CsrConstant);
        Add("CSRR", "Read a CSR", "rd ← CSR", "1 or 4", "csrr a0, mcause");
        Add("CSRW", "Write a CSR", "CSR ← rs1", "1 or 4", "csrw mtvec, a0");
        Add("CSRS", "Set bits of a CSR", "CSR ← CSR OR rs1", "1 or 4", "csrs mstatus, a0");
        Add("CSRC", "Clear bits of a CSR", "CSR ← CSR AND NOT rs1", "1 or 4", "csrc mstatus, a0");
        Add("CSRWI", "Write a CSR, immediate", "CSR ← imm", "1 or 4", "csrwi mscratch, 0", CsrConstant);
        Add("CSRSI", "Set bits of a CSR, immediate", "CSR ← CSR OR imm", "1 or 4", "csrsi mstatus, 8", CsrConstant + " csrsi mstatus, 8 turns interrupts on (MIE).");
        Add("CSRCI", "Clear bits of a CSR, immediate", "CSR ← CSR AND NOT imm", "1 or 4", "csrci mstatus, 8", CsrConstant + " csrci mstatus, 8 turns interrupts off (MIE).");
        Add("MRET", "Return from a trap", "PC ← mepc, MIE ← MPIE", "5", "mret", "The last instruction of an interrupt routine.");
        Add("WFI", "Wait for interrupt", "wait", "1", "wfi", "Stops the CPU until an enabled interrupt is waiting. The peripherals go on.");
        Add("ECALL", "Environment call", "trap to mtvec, mcause ← 11", "4", "ecall", "For an operating system's calls. Without a trap routine it stops the program with an error.");
        Add("EBREAK", "Breakpoint", "trap to mtvec, mcause ← 3", "4", "ebreak", "Stops a program under a debugger. Without one, it is a trap.");
        Add("FENCE", "Fence", "finish earlier memory accesses first", "4", "fence", "Orders accesses that others see. One CPU sees its own in order without it.");
        Add("FENCE.I", "Instruction fence", "finish earlier stores before the next fetch", "4", "fence.i", "For a program that writes instructions into memory and then runs them.");
        Add("UNIMP", "Illegal instruction", "trap to mtvec, mcause ← 2", "4", "unimp", "An opcode that no RISC-V core has, for a place that must never be reached.");
        return docs;
    }

    /// <summary>The assembler's directives, in the Help list's order.</summary>
    public static IReadOnlyList<DirectiveEntry> Directives { get; } =
    [
        new("#include", "The chip's names", "#include \"soc/gpio_reg.h\"", "Gives the program ESP-IDF's names of a peripheral's registers and their bits: GPIO_OUT_REG, UART_FIFO_REG(0). The headers are gpio_reg.h, io_mux_reg.h, uart_reg.h, ledc_reg.h, timer_group_reg.h, systimer_reg.h, interrupt_core0_reg.h, system_reg.h, and others."),
        new("#define", "A name for a text", "#define LED (1 << 10)", "Every later LED is replaced by (1 << 10). It is not an instruction: nothing runs."),
        new(".equ", "A name for a number", ".equ limit, 100", "Also written limit = 100. .set can change the value later."),
        new(".global", "Makes a label known outside", ".global main", "With .global main the program starts at main; without it, at the first instruction. .globl is the same."),
        new(".text", "Instructions follow", ".text", "The program's code, in flash. A program starts in .text."),
        new(".data", "Variables with values follow", ".data", "Variables in SRAM that start with a value."),
        new(".bss", "Variables without values follow", ".bss", "Variables in SRAM that start as 0. Also written .section .bss."),
        new(".section", "Another section follows", ".section .rodata", ".section .rodata holds constants, in flash, where a program can only read them."),
        new(".byte", "Bytes", "count: .byte 5", "One byte for each value: table: .byte 1, 2, 3."),
        new(".half", "16-bit halfwords", "size: .half 1000", "Two bytes for each value, the low byte first. .short and .2byte are the same."),
        new(".word", "32-bit words", "total: .word 100000", "Four bytes for each value, the lowest first. .long and .4byte are the same."),
        new(".dword", "64-bit doublewords", "big: .dword 1", "Eight bytes for each value, the lowest first."),
        new(".ascii", "Text", ".ascii \"hello\"", "The characters, one byte each."),
        new(".asciz", "Text that ends with 0", ".asciz \"hello\"", ".string is the same."),
        new(".space", "Room", "buffer: .space 16", "Sets bytes aside, in .bss for a variable. .skip and .zero are the same."),
        new(".comm", "Room by name", ".comm buffer, 16", "A label and its bytes in .bss."),
        new(".balign", "Align", ".balign 4", "Moves to a multiple of the number. Put .balign 4 before a .word that follows bytes."),
        new(".align", "Align to a power of 2", ".align 2", "The number is the power: .align 2 moves to a multiple of 4. .p2align is the same."),
        new(".option", "How instructions are written", ".option norvc", "norvc keeps every instruction at 32 bits, as an interrupt table needs, and rvc allows 16 bits again. push and pop save the choice and put it back."),
        new(".end", "The program's end", ".end", "The assembler reads nothing after it. It is not needed."),
    ];

    /// <summary>How a source line is written, a topic at a time.</summary>
    public static IReadOnlyList<ReferenceTopic> Syntax { get; } =
    [
        new("Lines", "A label ends with a colon and can be anywhere on the line (loop:). An instruction or a directive follows, then its operands with commas between them. ; ends a statement, so that another can follow on the line. Mnemonics can be in either case; registers are in lower case."),
        new("Comments", "# and // to the end of the line, and /* ... */ over several lines. ; does not start a comment."),
        new("Numbers", "Decimal 100, hexadecimal 0x64, binary 0b01100100, and a character 'A'. A number that starts with 0 is octal: 010 is 8."),
        new("Expressions", "+ - * / % << >> & | ^ ~ and parentheses, worked out by the assembler. Use parentheses: + and - bind less tightly than & and |, unlike in C."),
        new("Registers", "zero is always 0. a0 to a7 pass values to a subroutine, and a0 brings its result back. t0 to t6 are for any use. s0 to s11 are too, but a subroutine that changes one puts it back. sp is the stack pointer, and ra the return address. x0 to x31 name the same registers by number."),
        new("Local labels", "A label can be a number, such as 1:, and be used again. 1b is the nearest 1: before the line, and 1f the nearest after."),
        new("16-bit instructions", "Many instructions have a 16-bit form for the usual registers and small constants. The assembler uses it by itself. c.addi and the like insist on it."),
        new("Address halves", "%hi(name) and %lo(name) are the parts of an address for LUI and for the instruction after it: lui a0, %hi(count) and lw a1, %lo(count)(a0). LA, and LW with a name, do this for you."),
    ];

    /// <summary>How an operand says where the data is.</summary>
    public static IReadOnlyList<ReferenceTopic> AddressingModes { get; } =
    [
        new("Register   add a0, a1, a2", "The data is in registers. Only loads and stores reach memory."),
        new("Immediate   addi a0, a0, 25", "The constant is in the instruction: -2048 to 2047. LI loads any 32-bit number."),
        new("Base and offset   lw a0, 4(a1)", "The address is a register plus a constant of -2048 to 2047."),
        new("By name   lw a0, count", "The assembler writes two instructions, AUIPC and the load. A store also names a register for the address: sw a0, count, t0."),
        new("Relative   bnez a0, loop", "The target is a distance from the instruction, which the assembler works out."),
        new("Register indirect   jalr a0", "The target is the address in a register."),
        new("CSR   csrr a0, mcause", "A control and status register of the CPU, by its name or number."),
    ];
}
