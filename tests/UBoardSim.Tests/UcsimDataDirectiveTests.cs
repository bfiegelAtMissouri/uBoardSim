// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Ucsim.Processors;

namespace UBoardSim.Tests;

/// <summary>The GNU assembler's directives for data and for places in memory, in uCSim's three GNU assemblers.</summary>
public class UcsimDataDirectiveTests
{
    private const string Data = """
        first:
         .byte 1
         . = . + 2
         .byte 2
         .org first - first + 8, 0xFF
         .fill 2, 2, 0x1234
         .fill 1, 8, -2
         .fill 2
         .float 1.5, -2.25e3, 0.1, 16777217, 1e-40
         .double 0.1, -1e300
         .single 0f3, inf
         .octa 0x123456789abcdef0112233445566
         .quad 0x1122334455667788
         .hword 1, 2
         .sleb128 -65
         .uleb128 300
         .string16 "ab"
         .string8 "c"
         .ascii "d" "e", "f"
         .dc.b 1, 2
         .dc.w 3
         .dc.l 4
         .dcb.b 3, 7
         .dcb.w 2, 1
         .dcb.s 1, 1.5
         .ds.w 2
         .balign 2
         .balignw 8, 0x5678
         .byte 9
         .balign 16, 0, 3
         .byte 10
         .p2align 2, 0xAA, 3
         .eqv five, 5
         six == 6
         .byte five, six
         .rep 2
         .byte 0
         .endr
         .zero 3
         .list
         .title "x"
         .line 5
         .byte 11
        """;

    /// <summary>.data as riscv32-esp-elf-as, arm-none-eabi-as, and avr-as all give it.</summary>
    private const string Bytes = "01000002ffffffff34123412feffffff0000000000000000c03f00a00cc5cdcccc3d0100804bc21601009a9999999999b93f9c7500883ce437fe000040400000807f665544332211f0debc"
        + "9a785634120000887766554433221101000200bf7fac0261006200000063006465660102030004000000070707010001000000c03f0000000078567856090aaaaa050600000000000b";

    private static AssembledProgram Assembled(string id, string lines) =>
        ProcessorCatalog.Create(id)!.Assemble($" .data\n{lines}\n .text\n .balign 4\n .global __do_copy_data\n .global main\nmain: nop\n");

    private static string BytesFrom(AssembledProgram program, int start, int count)
    {
        Assert.True(program.Success, string.Join("; ", program.Messages.Select(message => $"{message.LineNumber}: {message.Text}")));
        return Convert.ToHexStringLower([.. program.AllLines.Where(line => line.Address is int address && start <= address && start + count > address)
            .SelectMany(line => line.Bytes.Select((value, i) => (Address: line.Address!.Value + i, Value: value))).OrderBy(entry => entry.Address).Select(entry => entry.Value)]);
    }

    [Theory(DisplayName = "uCSim data: .org, .fill, .float, .octa, .dc, alignments, and the others give GNU as's bytes for every processor")]
    [InlineData("avr")]
    [InlineData("rv32imc")]
    [InlineData("cortex-m0plus")]
    public void AsGnu(string id)
    {
        var program = Assembled(id, Data);
        Assert.Equal(Bytes, BytesFrom(program, program.Symbols["first"], Bytes.Length / 2));
    }

    [Theory(DisplayName = "uCSim data: .org and the alignments in code give GNU as's bytes")]
    [InlineData("rv32imc", "nop\n .org 8\n nop\n . = main + 12\n nop\n .p2align 4,,1\n nop", "0100000000000000010000000100" + "0100")]
    [InlineData("cortex-m0plus", "nop\n .org 8\n nop\n . = main + 12\n nop\n .p2align 4,,1\n nop", "c046000000000000c0460000c046" + "c046")]
    public void InCode(string id, string lines, string bytes)
    {
        var program = ProcessorCatalog.Create(id)!.Assemble($" {("cortex-m0plus" == id ? ".syntax unified" : "")}\n .global main\nmain: {lines}\n");
        Assert.Equal(bytes, BytesFrom(program, program.Symbols["main"], bytes.Length / 2));
    }

    [Fact(DisplayName = "uCSim data: strings with no comma between them are one for .asciz, and each ends with 0 for Arduino's avr-as")]
    public void JoinedStrings()
    {
        foreach (var (id, bytes) in new[] { ("rv32imc", "616200"), ("cortex-m0plus", "616200"), ("avr", "61006200") })
        {
            var program = Assembled(id, "first: .asciz \"a\" \"b\"");
            Assert.Equal(bytes, BytesFrom(program, program.Symbols["first"], bytes.Length / 2));
        }
    }

    private const string Fields = """
         .byte 1
         .struct 0
        a: .space 4
        b: .space 2
         .balign 4
        c: .byte 0
         . = . + 2
        d: .org 16
        e:
         .equ size, . - a
         .previous
        first: .byte a, b, c, d, e, size
         .struct c + 2
        f: .space 1
         .offset f
        g:
         .offset
        h: .hword 0
        i:
         .struct -8
        j:
         .data
         .space b
         .byte f, g, h, i, j
         .pushsection .data
         .struct 3
        k: .space 1
         .popsection
         .byte k
        """;

    [Theory(DisplayName = "uCSim data: .incbin, .float16, .weakref, .sect, and \\+ give GNU as's bytes")]
    [InlineData("rv32imc")]
    [InlineData("cortex-m0plus")]
    [InlineData("avr")]
    public void FilesAndCounts(string id)
    {
        bool isAvr = "avr" == id;
        var processor = ProcessorCatalog.Create(id)!;
        processor.ReadFile = name => "ten.bin" == name ? [1, 2, 3, 4, 5, 6, 7, 8, 9, 0xFF] : null;
        string recent = isAvr ? "" : """
             .float16 1.5, 0.1, -2, 65504, 1e-8, nan, inf, 1.00048828125, 1.00146484375
             .rept 2
             .byte \+
             .irp x, 7, 8
             .byte \+, \x
             .endr
             .endr
             .irp x, 7, 8
             .byte \+, \x
             .endr
             .macro m a
             .byte \+, \a
             .endm
             m 5
             m 6
            """;
        var program = processor.Assemble($"""
             .sect .data
            first: .incbin "ten.bin", 0, 3
             .incbin "ten.bin", 5, 1 + 1
             .incbin "ten.bin", 8
             .weakref other, first
             .byte other - first
             .dc.a 1
            {recent}
             .text
             nop
            """);
        string bytes = "0102030607" + "09ff" + "00" + "01000000" + (isAvr ? "" : "003e662e00c0ff7b0000ff7f007c003c013c" + "00000700080101070108" + "00070108" + "00050106");
        Assert.Equal(bytes, BytesFrom(program, program.Symbols["first"], bytes.Length / 2));
        foreach (var (operands, message) in new[] { ("90", "has 10 bytes"), ("3, 90", "has 10 bytes"), ("2, 0", "cannot take 0 bytes") })
        {
            Assert.Contains(processor.Assemble($" .data\n .incbin \"ten.bin\", {operands}\n").Messages, found => found.Text.Contains(message, StringComparison.Ordinal));
        }
        Assert.Contains(processor.Assemble(" .data\n .incbin \"none.bin\"\n").Messages, found => found.Text.Contains("is not in the folder", StringComparison.Ordinal));
        var warned = processor.Assemble(" .fail 500\n nop\n");
        Assert.True(warned.Success);
        Assert.Contains(warned.Messages, found => found.IsWarning && ".fail 500" == found.Text);
    }

    /// <summary>One instruction on a line, with the bytes that riscv32-esp-elf-as gives for it.</summary>
    private const string MoreRiscV = """
        jr a0, 5 = 67005500
        jalr a0, -1 = e700f5ff
        jalr t0, a1 = e7820500
        csrrw a0, mstatus, 3 = 73d50130
        csrrs a0, mstatus, 0x1F = 73e50f30
        scall = 73000000
        sbreak = 0290
        fence.tso = 0f003083
        rdcycle a0 = 732500c0
        rdtimeh a1 = f32510c8
        .nop = 0100
        .insn r 0x33, 0, 1, a0, a1, a2 = 3385c502
        .insn r OP, 0, 1, a0, a1, a2 = 3385c502
        .insn r CUSTOM_0, 1, 2, a0, a1, a2 = 0b95c504
        .insn r 0x33, 0, 0, a0, a1, a2, a3 = 3385c568
        .insn i OP_IMM, 0, a0, a1, 5 = 13855500
        .insn i 3, 2, a0, 4(a1) = 03a54500
        .insn s 0x23, 2, a0, 4(a1) = 23a2a500
        .insn b 0x63, 0, a0, a1, . = 6300b500
        .insn u 0x37, a0, 0x12345 = 37553412
        .insn j 0x6F, ra, . = ef000000
        .insn 0x13 = 13000000
        .insn 2, 0x952E = 2e95
        .option arch, -c; add a0, a0, a1 = 3305b500
        .option arch, rv32im; add a0, a0, a1 = 3305b500
        .option arch, -c, +c; add a0, a0, a1 = 2e95
        """;

    /// <summary>The same for the RP2040, from arm-none-eabi-as.</summary>
    private const string MoreArm = """
        ldsb r0, [r1, r2] = 8856
        ldsh r0, [r1, r2] = 885e
        movs r0, r1, lsl #3 = c800
        movs r0, r1, lsr #32 = 0808
        movs r0, r0, ror r1 = c841
        dmb ish = bff35b8f
        dsb ishst = bff34a8f
        dmb #3 = bff3538f
        isb #3 = bff3638f
        cmps r0, #1 = 0128
        tsts r0, r1 = 0842
        .nop = c046
        """;

    [Theory(DisplayName = "uCSim: the less common names of instructions, .insn, and .option arch give GNU as's bytes")]
    [InlineData("rv32imc", MoreRiscV)]
    [InlineData("cortex-m0plus", MoreArm)]
    public void OtherNames(string id, string lines)
    {
        foreach (string line in lines.ReplaceLineEndings("\n").Split('\n'))
        {
            int end = line.LastIndexOf(" = ", StringComparison.Ordinal);
            var program = ProcessorCatalog.Create(id)!.Assemble($" {("cortex-m0plus" == id ? ".syntax unified" : "")}\nfirst:\n {line[..end]}\n");
            Assert.True(program.Success, line + ": " + program.Messages.FirstOrDefault()?.Text);
            Assert.Equal(line[(end + 3)..], BytesFrom(program, program.Symbols["first"], 8));
        }
    }

    [Theory(DisplayName = "uCSim: an instruction with operands that GNU as refuses gets a message")]
    [InlineData("rv32imc", "c.lw a0, 4(sp)", "not from sp")]
    [InlineData("rv32imc", "c.lwsp a0, 4(a1)", "only from sp")]
    [InlineData("rv32imc", "c.add a0, 5", "is a number, where a register goes")]
    [InlineData("rv32imc", "c.addi4spn a0, a0, 8", "adds to sp")]
    [InlineData("rv32imc", "c.addi16sp 32", "takes 2 operands")]
    [InlineData("rv32imc", ".insn r 0x33, 8, 0, a0, a1, a2", "funct3 is 0 to 7")]
    [InlineData("rv32imc", ".insn 4, 1", "is not an instruction of 4 bytes")]
    [InlineData("rv32imc", ".insn cr C2, 9, a0, a1", "by its number")]
    [InlineData("rv32imc", ".option arch, +a", "does not have all of a")]
    [InlineData("cortex-m0plus", "swi", "takes one operand")]
    [InlineData("cortex-m0plus", "isb ish", "takes nothing, or sy")]
    public void RefusedOperands(string id, string line, string message) =>
        Assert.Contains(ProcessorCatalog.Create(id)!.Assemble($" {("cortex-m0plus" == id ? ".syntax unified" : "")}\n {line}\n").Messages,
            found => !found.IsWarning && found.Text.Contains(message, StringComparison.Ordinal));

    [Fact(DisplayName = "uCSim: an ESP32-C3 program runs through .insn and jump")]
    public void InsnRuns()
    {
        var processor = ProcessorCatalog.Create("rv32imc")!;
        var program = processor.Assemble(" .global main\nmain: li a1, 6\n li a2, 7\n .insn r OP, 0, 1, a0, a1, a2\n jump done, t0\n li a0, 0\ndone: ret\n");
        processor.Load(program);
        Assert.Contains(3, program.LineOfAddress.Values);
        Assert.True(RunOutcome.Stopped == processor.Run(1000), processor.LastError);
        Assert.Equal(42, processor.ReadRegister(processor.Registers.ToList().FindIndex(entry => "a0" == entry.ShortName.ToLowerInvariant())));
    }

    [Theory(DisplayName = "uCSim data: .struct and .offset make labels the places of fields, as GNU as does, and put nothing in memory")]
    [InlineData("avr", "ldi r28, lo8(first)\n ldi r29, hi8(first)\n ldd r24, Y+b", "r24")]
    [InlineData("rv32imc", "la a1, first\n lbu a0, b(a1)", "a0")]
    [InlineData("cortex-m0plus", "ldr r1, =first\n ldrb r0, [r1, #b]", "r0")]
    public void Structure(string id, string load, string register)
    {
        var program = Assembled(id, Fields);
        // The bytes that riscv32-esp-elf-as, arm-none-eabi-as, and avr-as give.
        Assert.Equal("000408" + "0b1010" + "00000000" + "0a0a0002f8" + "03", BytesFrom(program, program.Symbols["first"], 16));
        Assert.DoesNotContain(program.Variables, variable => variable.Name is "a" or "b" or "k");
        Assert.All(program.Lines.Where(line => line.Label is "a" or "b" or "j"), line => Assert.Null(line.Address));

        var processor = ProcessorCatalog.Create(id)!;
        var (before, returns) = "cortex-m0plus" == id ? (".thumb_func\n", "bx lr") : ("", "ret");
        processor.Load(processor.Assemble($" .data\n .global __do_copy_data\n{Fields}\n .text\n .global main\n {before}main: {load}\n {returns}\n"));
        Assert.True(RunOutcome.Stopped == processor.Run(1000), processor.LastError);
        Assert.Equal(0x10, processor.ReadRegister(processor.Registers.ToList().FindIndex(entry => register == entry.ShortName.ToLowerInvariant())));
    }

    [Theory(DisplayName = "uCSim data: a mistake in a directive, and a directive that is not supported, get a message")]
    [InlineData("rv32imc", ".byte 1, 2\n .org 1", ".org cannot move backward")]
    [InlineData("avr", ".byte 1, 2\n . = 1", "would move backward")]
    [InlineData("rv32imc", ".org later\n .equ later, 4", "must use only symbols defined above it")]
    [InlineData("rv32imc", ".fill -1", "a count that is not negative")]
    [InlineData("rv32imc", ".fill 1000000", "more than the memory has left")]
    [InlineData("avr", ".float abc", "\"abc\" is not a number")]
    [InlineData("rv32imc", ".byte 1\n .balignl 8, 5", "which a value of 4 bytes cannot fill")]
    [InlineData("rv32imc", ".ascii \"a\" b", "expected a string in double quotes")]
    [InlineData("rv32imc", "a = 1\n a == 2", "\"a\" is already defined")]
    [InlineData("rv32imc", ".data 1", "subsections are not supported")]
    [InlineData("avr", ".data 1", "subsections are not supported")]
    [InlineData("cortex-m0plus", ".struct 0, 4", "takes one value")]
    [InlineData("rv32imc", ".struct 0\n .word 5", "has no value: use .space")]
    [InlineData("avr", ".struct 0\n .byte 5", "has no value: use .space")]
    [InlineData("avr", "here: .byte 1\n .struct here", "is an address, where a constant goes")]
    [InlineData("rv32imc", "here: .byte 1\n .offset here", "is an address, where a constant goes")]
    [InlineData("rv32imc", ".struct later\n .equ later, 4", "must use only symbols defined above it")]
    [InlineData("avr", ".struct 0\n nop", "an instruction belongs in .text")]
    [InlineData("cortex-m0plus", ".struct 0\n nop", "an instruction belongs in .text")]
    [InlineData("avr", ".incbin \"a.bin\"", "save the program as a file there first")]
    [InlineData("avr", ".incbin a.bin", "needs a file's name in quotes")]
    [InlineData("rv32imc", ".float16 1e9", "more than .float16 can hold")]
    [InlineData("avr", ".float16 1", "unknown directive .float16")]
    [InlineData("avr", ".nop", "unknown directive .nop")]
    [InlineData("rv32imc", ".fail 499", ".fail 499")]
    [InlineData("rv32imc", ".section .data, aw", "flags go in quotes")]
    [InlineData("avr", ".section .data, aw", "flags go in quotes")]
    [InlineData("cortex-m0plus", ".section .mine, \"aw\", @progbits", "write % in its place")]
    [InlineData("cortex-m0plus", ".type main, @function", ".type main, %function")]
    [InlineData("cortex-m0plus", ".dword 1", "unknown directive .dword")]
    [InlineData("rv32imc", ".uleb128 1, 2", "takes one value")]
    [InlineData("avr", ".base64 \"YQ==\"", "unknown directive .base64")]
    public void Mistakes(string id, string lines, string message) =>
        Assert.Contains(Assembled(id, " " + lines).Messages, found => !found.IsWarning && found.Text.Contains(message, StringComparison.Ordinal));
}
