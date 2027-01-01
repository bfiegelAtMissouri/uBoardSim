// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;
using UBoardSim.Ucsim.Processors;

namespace UBoardSim.Tests;

/// <summary>Macros, repeated blocks, conditions, included files, and sections in uCSim's GNU assemblers. The bytes expected are those of
/// GNU as (riscv32-esp-elf 2601, and arm-none-eabi).</summary>
public class UcsimMacroTests
{
    private const string Macros = """
            .text
            .global main
            .macro delay count=5, reg:req, extra
        1:  addi \reg, \reg, -1
            bnez \reg, 1b
            li \reg, \count
            .ifnb \extra
            addi \reg, \reg, \extra
            .endif
            .endm
            .macro push2 a, b
            addi sp, sp, -16
            sw \a, 0(sp)
            sw \b, 4(sp)
            .endm
            .macro lab
        here\@: j here\@
            .endm
            .macro tab first, last
            .byte \first
            .if \last-\first
            tab "(\first+1)",\last
            .endif
            .endm
            .macro va op, rest:vararg
            \op \rest
            .endm
            .macro ex n
            .rept 10
            nop
            .endr
            .if \n == 1
            .exitm
            .endif
            li a0, 99
            .endm
            .macro nm pre
        \pre\()_x: addi a0,a0,1
            j \pre\()_x
            .endm
        main:
            delay reg=a0
            delay 7, a1
            delay 7 a1 3
            delay , t0, 4+4
            DELAY extra=2, reg=s1
            push2 a0, a1
            push2 a0 a1
            lab
            lab
            va add a0, a1, a2
            va lw a0, 4(sp)
            ex 1
            ex 2
            nm foo; nm bar
            nop; push2 s0,s1; nop
            .irp r, a0, a1, s0
            mv \r, zero
            .endr
            .irp r a2 a3
            mv \r, zero
            .endr
            .irpc d,135
            li a\d, \d
            .endr
            .set n, 0
            .rept 4
            li a0, n
            .set n, n+1
            .endr
            .if n > 3
            li t1, 1
            .elseif n > 2
            li t1, 2
            .else
            li t1, 3
            .endif
            .ifdef n
            li t2, 1
            .else
            li t2, 2
            .endif
            .ifndef later
            li t2, 5
            .endif
            .ifc a b,a b
            li t2, 7
            .endif
            .ifc a,b
            li t2, 8
            .elseif 1
            li t2, 9
            .endif
            .purgem lab
        later:
            ret
            .align 2
            tab 1, 6
            .align 2
        """;

    private const string MacroBytes = "7d157dfd1545fd15fdfd9d45fd15fdfd9d458d05fd12e39f02fe9542a102fd14fdfc9544890441112ac02ec241112ac02ec201a001a03385c500124501000100010001000100010001000100010001000100010001000100010001000100010001000100130530060505fdbf0505fdbf0100411122c026c20100130500009305000013040000130600009306000085458d4695470145054509450d450543854395439d43a54382800102030405060100";

    private const string Includes = """
            .text
            .global main
            .include "d.inc"
        main: li a0, SIZE
            wait a0
            .macro sp1 a b c
            .word \a, \b, \c
            .endm
            .align 2
            sp1 1 2 3
            sp1 1 + 2, 3 , 4
            sp1 1 +2 -3, 5 6
            sp1 (1 + 2), (3 - 4), 5
            sp1 -1 -2 -3, 4 5
            sp1 1,0,3
            .macro s txt
            .asciz "\txt"
            .endm
            s "hello there"
            s hello
            s "a, b"
            .align 2
        """;

    private const string Included = """
        /* a comment
           over lines */
            .equ SIZE, 12
            .macro wait r
        1:  addi \r, \r, -1   # count
            bnez \r, 1b
            .endm
        helper: ret
        """;

    private const string IncludeBytes = "828031457d157dfd01000000020000000300000003000000030000000400000000000000050000000600000003000000ffffffff05000000faffffff040000000500000001000000000000000300000068656c6c6f2074686572650068656c6c6f00612c20620000";

    private const string Arm = """
            .syntax unified
            .cpu cortex-m0plus
            .thumb
            .text
            .global main
            .macro wait reg, n=3   @ a comment
            ldr \reg, =\n
        loop\@: subs \reg, \reg, #1
            bne loop\@
            .endm
            .macro save regs:vararg
            push {\regs}
            .endm
            .thumb_func
        main:
            save r4, r5
            wait r0
            wait r1, 100000
            .rept 3
            adds r0, #1
            .endr
            .irp r, r0, r1
            movs \r, #0
            .endr
            pop {r4, r5}
            bx lr
        """;

    private const string ArmBytes = "30b406480138fdd105490139fdd10130013001300020002130bc704703000000a0860100";

    private const string Global = " .global main\n";

    private static IProcessor Processor(string id, params (string Name, string Text)[] files)
    {
        var processor = ProcessorCatalog.Create(id)!;
        processor.ReadFile = name => files.FirstOrDefault(file => name == file.Name).Text is { } text ? System.Text.Encoding.UTF8.GetBytes(text) : null;
        return processor;
    }

    private static string BytesOf(AssembledProgram program)
    {
        Assert.True(program.Success, string.Join("; ", program.Messages.Select(message => $"{message.LineNumber}: {message.Text}")));
        return string.Concat(program.Image.OrderBy(place => place.Key).Select(place => place.Value.ToString("x2")));
    }

    private static string Messages(IProcessor processor, string source) =>
        string.Join("\n", processor.Assemble(source).Messages.Select(message => $"{message.LineNumber}: {message.Text}"));

    [Fact(DisplayName = "uCSim macros: parameters, defaults, repeats, and conditions give GNU as's bytes for the ESP32-C3")]
    public void MacrosAsGnu() => Assert.Equal(MacroBytes, BytesOf(Processor("rv32imc").Assemble(Macros)));

    [Fact(DisplayName = "uCSim macros: an included file's macros and symbols, and values split at spaces, give GNU as's bytes")]
    public void IncludesAsGnu() => Assert.Equal(IncludeBytes, BytesOf(Processor("rv32imc", ("d.inc", Included)).Assemble(Includes)));

    [Fact(DisplayName = "uCSim macros: labels with \\@, lists of registers, and literals in macros give GNU as's bytes for the RP2040")]
    public void ArmMacros() => Assert.StartsWith(ArmBytes[..56], BytesOf(Processor("cortex-m0plus").Assemble(Arm)));

    /// <summary>What .altmacro changes, in data that every GNU assembler gives the same bytes for.</summary>
    private const string Alternate = """
        first:
        .altmacro
        .equ nn, 7
        .equ six, 6
        .macro put n, m=3
         LOCAL a, b
        a: .byte n, m
        b: .byte b - a, n & 1, 0x&n, \n
        lab&n&x: .byte 9, nn, n + n
        .endm
         put 4
         put %nn+1, 5
         put %(nn*2) %six-1
        .macro str t, u=<x, y>
         .ascii "t"
         .ascii "a&t&b u"
        .endm
         str <hi, you>
         str <a!>b>, <c <d> e>
        .macro quoted t
         .ascii t
        .endm
         quoted "q!!r"
         quoted <"hi there">
        .macro count n
         .if n
         .byte n
         count %n-1
         .endif
        .endm
         count 5
        .irp q,%(1+1),<3,4>
         .byte q, \q
        .endr
        .irpc c,12
         .byte c, 3&c
        .endr
        .macro outer n
         .rept 2
         .byte n
         .endr
         .macro inner k
         .byte k, n
         .endm
        .endm
         outer 7
         inner 1
        .macro both n
         .byte n, \n
        .endm
        .equ n, 5
         both 3
        .macro all n:vararg
         .byte n
        .endm
         all 1, 2,3
        .macro tag
        lp\@: local k
        k: .byte 3
         .byte k - lp\@
        .endm
         tag
         tag
        .noaltmacro
         both 3
        .macro named r, s=2
         .byte \r + \s
        .endm
         named s=4, r=1
        """;

    private const string AlternateBytes = "0403022904040907080805025108080907100103020b010109070268692c796f756168692c796f756220782c79613e6261613e626220633c643e6571217268692074686572650504030201020203040304011f022007070107030301020303000300050305";

    [Theory(DisplayName = "uCSim macros: .altmacro's LOCAL labels, %expressions, <texts>, and names without \\ give GNU as's bytes for every processor")]
    [InlineData("avr", ".text")]
    [InlineData("rv32imc", ".section .rodata")]
    [InlineData("cortex-m0plus", ".section .rodata")]
    public void AlternateMacros(string id, string section)
    {
        var program = ProcessorCatalog.Create(id)!.Assemble($" {section}\n{Alternate}\n .text\n .balign 4\n .global main\nmain: nop\n");
        Assert.True(program.Success, string.Join("; ", program.Messages.Select(message => $"{message.LineNumber}: {message.Text}")));
        int start = program.Symbols["first"];
        Assert.Equal(AlternateBytes, Convert.ToHexStringLower([.. program.Image.Where(entry => start <= entry.Key && start + AlternateBytes.Length / 2 > entry.Key).OrderBy(entry => entry.Key).Select(entry => entry.Value)]));
    }

    [Theory(DisplayName = "uCSim macros: a mistake with .altmacro gets a message")]
    [InlineData(".macro m a\n LOCAL a\n .endm\n m 1", "LOCAL a: the macro has a parameter")]
    [InlineData(".macro m a\n LOCAL 1b\n .endm\n m 1", "\"1b\" is not a name")]
    [InlineData(".macro m a\n .byte a\n .endm\n m a=1", "by their order alone")]
    [InlineData(".macro m a\n .byte a\n .endm\n m <1", "has no > that ends the value")]
    [InlineData(".macro m a\n .byte a\n .endm\n m %later\n .equ later, 1", "must use only symbols defined above it")]
    public void AlternateMistakes(string lines, string message) =>
        Assert.Contains(ProcessorCatalog.Create("rv32imc")!.Assemble($" .altmacro\n .data\n {lines}\n .text\n .global main\nmain: nop\n").Messages, found => !found.IsWarning && found.Text.Contains(message, StringComparison.Ordinal));

    [Theory(DisplayName = "uCSim macros: a mistake is told on the line that uses the macro or file, with the place where it is written")]
    [InlineData(" .macro a x\n addi \\x, \\x, 5000\n .endm\nmain: a a0\n", "5: addi's immediate 5000 is out of range (-2048 to 2047): put it in a register with li (macro a, line 3)")]
    [InlineData(" .macro a x:req\n nop\n .endm\nmain: a\n", "5: macro a needs a value for x: a x")]
    [InlineData(" .macro a x\n nop\n .endm\nmain: a 1, 2\n", "5: macro a takes at most 1 value: a x")]
    [InlineData(" .macro a x\n nop\n .endm\nmain: a y=1\n", "5: macro a has no parameter y: a x")]
    [InlineData("main: nop\n .macro a\n nop\n", "3: this .macro has no .endm")]
    [InlineData("main: nop\n .if 1\n nop\n", "3: this .if has no .endif")]
    [InlineData("main: nop\n .rept 2\n nop\n", "3: this .rept has no .endr")]
    [InlineData(" .macro a\n a\n a\n .endm\nmain: a\n", "6: macros, blocks, or files are nested more than 100 deep")]
    [InlineData("main: nop\n .rept 10000000\n nop\n .endr\n", "3: the program has more than 300,000 statements")]
    [InlineData("main: nop\n .rept 10000000\n .rept 0\n .endr\n .endr\n", "3: the program has more than 300,000 statements")]
    [InlineData("main: nop\n .include \"bad.inc\"\n", "3: unknown instruction \"bogus\" (bad.inc, line 2)")]
    [InlineData("#include \"bad.h\"\nmain: nop\n", "2: missing expression (bad.h, line 1)")]
    [InlineData("main: nop\n .include \"no.inc\"\n", "3: no.inc is not in the folder of the program")]
    [InlineData("#include \"no.h\"\nmain: nop\n", "2: no.h is not in the folder of the program")]
    [InlineData("#include \"self.h\"\nmain: nop\n", "2: self.h includes itself")]
    [InlineData("main: nop\n .error \"too big\"\n", "3: too big")]
    [InlineData("main: nop\n .section .mine\n", "3: section .mine needs flags")]
    [InlineData("main: nop\n .section .iram1.f\n", "3: section .iram1.f needs flags, or the chip does not get it: .section .iram1.f, \"ax\"")]
    [InlineData("main: call f\n jal f\n ret\n .section .iram1, \"ax\"\nf: ret\n", "3: f is -29884456 bytes away, beyond a jump's reach of 1 MB: use call")]
    [InlineData(" .macro a\nloop: j loop\n .endm\nmain: a\n a\n", "6: symbol \"loop\" is already defined, on line 5: in a macro, end a label's name with \\@, or use a number, such as 1:")]
    public void Mistakes(string source, string message) => Assert.Contains(message,
        Messages(Processor("rv32imc", ("bad.inc", " nop\n bogus\n"), ("bad.h", "#if\n#endif\n"), ("self.h", "#include \"self.h\"\n")), Global + source));

    [Fact(DisplayName = "uCSim macros: without a folder, an included file asks for the program to be saved")]
    public void NoFolder()
    {
        var processor = ProcessorCatalog.Create("rv32imc")!;
        Assert.Contains("save the program as a file there first", Messages(processor, Global + "main: ret\n .include \"a.inc\"\n"));
    }

    [Fact(DisplayName = "uCSim macros: a header of the program's own gives its #defines and macros once")]
    public void OwnHeader()
    {
        const string Header = "#pragma once\n#define LIMIT 40\n .macro limit r\n li \\r, LIMIT\n .endm\n";
        var program = Processor("rv32imc", ("own.h", Header)).Assemble("#include \"own.h\"\n#include \"own.h\"\n .global main\nmain: limit a0\n ret\n");
        Assert.Equal("130580028280", BytesOf(program));
    }

    [Fact(DisplayName = "uCSim macros: sections by the program's own names go to code, constants, or variables by their flags")]
    public void Sections()
    {
        var program = Processor("rv32imc").Assemble("""
                    .global main
                    .section .tables, "a"
            t:      .word 7
                    .section .mine, "aw"
            v:      .word 8
                    .section .empty, "aw", @nobits
            z:      .space 4
                    .section .fast, "ax"
            main:   la a0, t
                    .pushsection .rodata
            u:      .word 9
                    .popsection
                    ret
            """);
        BytesOf(program);
        Assert.Equal([0x3C, 0x3C, 0x3F, 0x3F, 0x42], new[] { "t", "u", "v", "z", "main" }.Select(name => program.Symbols[name] >> 24));
    }

    [Fact(DisplayName = "uCSim macros: the List View shows each instruction of a macro below the line that uses it, and Step goes through them")]
    public void ListedAndStepped()
    {
        var processor = Processor("rv32imc");
        var program = processor.Assemble("""
                    .global main
                    .macro twice r
                    add  \r, \r, \r
                    addi \r, \r, 1
                    .endm
            main:   li   a0, 5
                    twice a0
                    ret
            """);
        BytesOf(program);
        var rows = processor.Listing(program, "a.S", 4).Where(row => row.Text.Contains(" + ")).ToArray();
        Assert.Equal(["add  a0, a0, a0", "addi a0, a0, 1"], rows.Select(row => row.Text.Split("+ ")[1].Trim()));
        processor.Load(program);
        processor.Step();
        Assert.Equal(processor.ProgramCounter, rows[0].Address);
        processor.Step();
        Assert.Equal(processor.ProgramCounter, rows[1].Address);
        processor.Step();
        Assert.Equal(11, processor.ReadRegister(10));

        processor.Load(program, isReset: true);
        processor.Breakpoints.Add(rows[0].Address!.Value);
        Assert.Equal(RunOutcome.Breakpoint, processor.Run(100));
        Assert.Equal(10, processor.ReadRegister(10)); // it stops after the instruction
    }

    [Fact(DisplayName = "uCSim macros: a program finds the files of its folder and the folders in it, and no others")]
    public void FilesOfTheFolder()
    {
        string folder = Directory.CreateTempSubdirectory("ucsim").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(folder, "program", "parts"));
            File.WriteAllText(Path.Combine(folder, "outside.inc"), "x");
            File.WriteAllText(Path.Combine(folder, "program", "a.inc"), "a");
            File.WriteAllText(Path.Combine(folder, "program", "parts", "b.inc"), "b");
            var read = IncludedFiles.In(Path.Combine(folder, "program"));
            Assert.Equal(["a", "b", null, null], new[] { "a.inc", "parts/b.inc", "../outside.inc", "none.inc" }.Select(name => read(name) is { } bytes ? IncludedFiles.Text(bytes) : null));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
