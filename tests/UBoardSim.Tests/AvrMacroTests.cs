// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;
using UBoardSim.Core.Boards;
using UBoardSim.Ucsim.Processors;

namespace UBoardSim.Tests;

/// <summary>Macros, repeated blocks, conditions, included files, and sections in the AVR assembler. The bytes expected are those of
/// avr-gcc 7.3.0 for the ATmega328P, with its start-up code.</summary>
public class AvrMacroTests
{
    private const string Header = """
        #pragma once
        #define LED 5 /* the
           light */
        #define SETUP(port, bit) sbi _SFR_IO_ADDR(port), bit
        """;

    private const string Delay = """
        ; a delay, 3 cycles a turn
        # a comment line that isn't code
        .macro delay count:req, reg=r24
            ldi \reg, \count   ; load
        1:  dec \reg
            brne 1b
        .endm
        """;

    private const string Program = """
        #include <avr/io.h>
        #include "own.h"
        #include "own.h"
        .include "delay.inc"
        .equ limit, 12
        .global main
        .section .progmem.data,"a",@progbits
        table: .byte 1, 2, 3
        .text
        .macro push2 a, b
            push \a
            push \b
        .endm
        .macro pushall first, rest:vararg
            push \first
          .ifnb \rest
            pushall \rest
          .endif
        .endm
        .macro store reg value=7
            ldi \reg, \value
            sts var\@, \reg
            .pushsection .bss
        var\@: .space 1
            .popsection
        .endm
        main:
            SETUP(DDRB, LED)
            nop $ push2 r16, r17 $ nop
            pushall r18, r19, r20
            delay 200
            delay count=3 reg=r20
            store r16
            store r17, 9
        .if limit > 10
            ldi r18, 1
        .elseif limit > 5
            ldi r18, 2
        .else
            ldi r18, 3
        .endif
        .ifdef nothing
            .word 0
        .else
            rjmp 2f
        .endif
        .irp r, 0, 1, 2
            clr r\r
        .endr
        .irpc d, 345
            inc r1\d
        .endr
        .rept 3
            lsl r16
        .endr
        2:  ldi r30, lo8(table)
            ldi r31, hi8(table)
            lpm r16, Z+
        .set i, 0
        squares:
        .rept 5
            .byte i * i
            .set i, i + 1
        .endr
        .balign 2
            ret
        .data
        x: .word 0x1234
        .previous
            nop
        .global __do_copy_data
        .global __do_clear_bss
        .global TIMER0_OVF_vect
        TIMER0_OVF_vect:
            .irp r, r16, r17, r18
            push \r
            .endr
            reti
        """;

    private const string Nested = """
        #include <avr/io.h>
        .macro sum from=0, to=5
            .long \from
            .if \to-\from
            sum "(\from+1)",\to
            .endif
        .endm
        .macro led st
          .ifc \st, on
            sbi _SFR_IO_ADDR(PORTB), PB5
          .else
            cbi _SFR_IO_ADDR(PORTB), PB5
          .endif
        .endm
        .macro early n
            nop
            .if \n
            .exitm
            .endif
            sei
        .endm
        .global main
        main:
            led on
            led off
            early 1
            early 0
            .purgem early
        lbl_1: .word lbl_1, gs(main)
            .p2align 2
            sum 0, 3
        .macro name2 pre
        \pre\()_end: rjmp \pre\()_end
        .endm
            name2 foo
            .ifndef foo_end
            .error "x"
            .endif
            call foo_end
        .section .progmem.tab,"a"
        msg: .asciz "Hi; $5"
        """;

    private const string Aligned = """
        .global main
        .section .progmem.data
        .balign 16
        t: .byte 9
        .text
        main: ldi r16, 1
         .rept 4
         nop $ nop
         .endr
        """;

    private const string ProgramBytes =
        "0c9436000c9453000c9453000c9453000c9453000c9453000c9453000c9453000c9453000c9453000c9453000c9453000c9453000c9453000c945300" +
        "0c9453000c947c000c9453000c9453000c9453000c9453000c9453000c9453000c9453000c9453000c9453000102030011241fbecfefd8e0debfcdbf" +
        "11e0a0e0b1e0e4e0f1e002c005900d92a230b107d9f721e0a2e0b1e001c01d92a430b207e1f70e9455000c9480000c940000259a00000f931f930000" +
        "2f933f934f9388ec8a95f1f743e04a95f1f707e00093020119e01093030121e009c0002411242224d394e394f394000f000f000fe8e6f0e005910001" +
        "04091000089500000f931f932f931895f894ffcf3412";

    private const string NestedBytes =
        "0c9438000c9442000c9442000c9442000c9442000c9442000c9442000c9442000c9442000c9442000c9442000c9442000c9442000c9442000c944200" +
        "0c9442000c9442000c9442000c9442000c9442000c9442000c9442000c9442000c9442000c9442000c94420048693b202435000011241fbecfefd8e0" +
        "debfcdbf0e9444000c9458000c9400002d9a2d9800000000789492004400000000000000010000000200000003000000ffcf0e9454000000f894ffcf";

    private const string AlignedBytes =
        "0c9440000c944a000c944a000c944a000c944a000c944a000c944a000c944a000c944a000c944a000c944a000c944a000c944a000c944a000c944a00" +
        "0c944a000c944a000c944a000c944a000c944a000c944a000c944a000c944a000c944a000c944a000c944a0000000000000000000900000000000000" +
        "000000000000000011241fbecfefd8e0debfcdbf0e944c000c9455000c94000001e000000000000000000000000000000000f894ffcf";

    private static string? File(string name) => name switch
    {
        "own.h" => Header, "delay.inc" => Delay, "ports.h" => "#include <avr/io.h>\n in r16, PINB\n", "bad.inc" => " nop\n bogus\n", "self.h" => "#include \"self.h\"\n", _ => null,
    };

    private static Avr.AssemblyResult Assemble(string source) => AvrChipConfigs.Atmega328P.Assemble(source, name => File(name) is { } text ? System.Text.Encoding.UTF8.GetBytes(text) : null);

    [Theory(DisplayName = "AVR macros: macros, repeats, conditions, included files, and tables in .progmem.data give avr-gcc's bytes")]
    [InlineData(Program, ProgramBytes)]
    [InlineData(Nested, NestedBytes)]
    [InlineData(Aligned, AlignedBytes)]
    public void AsGcc(string source, string bytes)
    {
        var result = Assemble(source);
        Assert.Empty(result.Errors);
        Assert.Empty(result.Warnings);
        Assert.Equal(bytes, Convert.ToHexStringLower(result.ToBinary()));
    }

    [Theory(DisplayName = "AVR macros: a mistake is told on the line that uses the macro or file, with the place where it is written")]
    [InlineData(" .macro a x\n ldi \\x, 1\n .endm\n a r2\n", "Line 4: ldi needs a register in r16-r31 as operand 1, not r2 (macro a, line 2)")]
    [InlineData(" .macro a\nloop: rjmp loop\n .endm\n a\n a\n", "Line 5: symbol \"loop\" is already defined: in a macro, end a label's name with \\@, or use a number, such as 1: (macro a, line 2)")]
    [InlineData(" .macro a\n a\n .endm\n a\n", "Line 4: macros, blocks, or files are nested more than 100 deep")]
    [InlineData(" nop\n .rept 10000000\n .rept 0\n .endr\n .endr\n", "Line 2: the program has more than 300,000 statements")]
    [InlineData(" .include \"bad.inc\"\n", "Line 1: unknown instruction \"bogus\" (bad.inc, line 2)")]
    [InlineData("#include \"self.h\"\n", "Line 1: self.h includes itself")]
    [InlineData("#include \"no.h\"\n", "Line 1: no.h is not in the folder of the program")]
    [InlineData("#include <util/delay.h>\n", "Line 1: #include <util/delay.h> is not available: a program can include <avr/io.h>, and files of its own")]
    [InlineData("main: nop\n .if main\n .endif\n", "Line 2: \"main\" is an address, where a constant goes")]
    [InlineData(" .if later\n .endif\n .equ later, 1\n", "Line 1: \"later\" must use only symbols defined above it")]
    [InlineData(" .if 1\n nop\n", "Line 1: this .if has no .endif")]
    [InlineData(" .section .rodata\n", "Line 1: section .rodata is in SRAM on the AVR")]
    [InlineData(" .popsection\n", "Line 1: .popsection with no .pushsection")]
    public void Mistakes(string source, string message) =>
        Assert.Contains(Assemble(source).Errors, error => error.ToString().StartsWith(message, StringComparison.Ordinal));

    [Fact(DisplayName = "AVR macros: a register's name without _SFR_IO_ADDR is warned about in a header, and when a macro gets it")]
    public void RegisterNames()
    {
        var result = Assemble("#include \"ports.h\"\n .macro put reg\n out \\reg, r16\n .endm\n put PORTB\n put _SFR_IO_ADDR(PORTB)\n");
        Assert.Equal([1, 5], result.Warnings.Select(warning => warning.Line));
        Assert.Contains("write _SFR_IO_ADDR(PINB) (ports.h, line 2)", result.Warnings[0].Text);
        Assert.Contains("write _SFR_IO_ADDR(PORTB) (macro put, line 3)", result.Warnings[1].Text);
    }

    [Fact(DisplayName = "uCSim ATmega328P: the List View shows each instruction of a macro below the line that uses it, Step goes through them, and .data from a file is a variable")]
    public void ListedAndStepped()
    {
        var processor = ProcessorCatalog.Create("avr")!;
        processor.ReadFile = name => "vars.inc" == name ? " .data\ncount: .byte 7\n .text\n"u8.ToArray() : null;
        var program = processor.Assemble(" .global main\n .global __do_copy_data\n .macro twice r\n add \\r, \\r\n inc \\r\n .endm\n .include \"vars.inc\"\nmain: lds r16, count\n twice r16\n ret\n");
        Assert.True(program.Success, string.Join("\n", program.Messages.Select(message => message.Text)));
        Assert.Equal("count", Assert.Single(program.Variables).Name);
        var rows = processor.Listing(program, "a.S", 4).Where(row => row.Text.Contains(" + ") && row.Text.Contains("r16")).ToArray();
        Assert.Equal(["add r16, r16", "inc r16"], rows.Select(row => row.Text.Split("+ ")[1].Trim()));
        processor.Load(program);
        processor.Step();
        Assert.Equal(processor.ProgramCounter, rows[0].Address);
        processor.Step();
        Assert.Equal(processor.ProgramCounter, rows[1].Address);
        processor.Step();
        Assert.Equal(15, processor.ReadRegister(16));

        processor.Load(program, isReset: true);
        processor.Breakpoints.Add(rows[0].Address!.Value);
        Assert.Equal(RunOutcome.Breakpoint, processor.Run(100));
        Assert.Equal(14, processor.ReadRegister(16)); // it stops after the instruction
    }
}
