// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;
using UBoardSim.Hc11;
using UBoardSim.Ucsim.ObjectFiles;
using UBoardSim.Ucsim.Processors;

namespace UBoardSim.Tests;

/// <summary>Opening a program that another assembler made, a .hex or .s19 file, in uCSim.</summary>
public class UcsimObjectFileTests
{
    private const string Hc11Program = """
        N       EQU 5
                ORG $B000
        TABLE   FCB 3,9,1,7,5
        MOST    RMB 1
                ORG $C000
        MAIN    LDS #$01FF
                LDX #TABLE
                LDAB #N
                CLRA
        LOOP    BRCLR 0,X $80 PLUS
                BRA NEXT
        PLUS    JSR LARGER
        NEXT    INX
                DECB
                BNE LOOP
                STAA MOST
                STOP
        LARGER  CMPA 0,X
                BHS DONE
                LDAA 0,X
        DONE    RTS
        """;

    private const string AvrProgram = """
                .global main
                .global __do_copy_data
                .global __do_clear_bss
        main:   ldi  r30, lo8(table)
                ldi  r31, hi8(table)
                ldi  r18, 5
                clr  r24
        1:      lpm  r19, Z+
                sbrc r19, 0
                rjmp 2f
                rcall twice
        2:      add  r24, r19
                dec  r18
                brne 1b
                sts  sum, r24
                lds  r25, step
                ret
        table:  .byte 1, 2, 3, 4, 5
                .balign 2
        twice:  lsl  r19
                ret
                .data
        step:   .byte 7
                .section .bss
        sum:    .space 1
        """;

    private const string RiscVProgram = """
                .global main
        main:   addi sp, sp, -16
                sw   ra, 12(sp)
                la   t0, routines
                lw   t1, 4(t0)
                li   a0, 6
                jalr t1
                la   t0, total
                lw   t2, 0(t0)
                add  a0, a0, t2
                .option norvc
                addi a0, a0, 1
                .option rvc
                sw   a0, 0(t0)
                call fast
                lw   ra, 12(sp)
                addi sp, sp, 16
                ret
        once:   ret
        square: mul  a0, a0, a0
                ret
                .section .iram1, "ax"
        fast:   addi a0, a0, 2
                ret
                .section .rodata
        routines: .word once, square
                .data
        seven:  .word 7
                .bss
        total:  .space 4
        """;

    private const string ArmProgram = """
                .syntax unified
                .global main
                .thumb_func
        main:   push {r4, lr}
                ldr  r0, =values
                ldr  r1, [r0]
                adr  r2, cases
                movs r3, #4
                ldr  r2, [r2, r3]
                mov  pc, r2
                .balign 4
        cases:  .word first, second
        first:  movs r0, #1
                b    done
        second: ldr  r0, =0x12345678
                adds r0, r0, r1
        done:   ldr  r3, =total
                ldr  r4, [r3]
                adds r0, r0, r4
                str  r0, [r3]
                pop  {r4, pc}
                .data
        values: .word 9
                .bss
        total:  .space 4
        """;

    private static IProcessor New(string id) => ProcessorCatalog.Create(id)!;

    /// <summary>A program for each processor with calls, tables, and variables.</summary>
    private static string ProgramFor(string id) => id switch { "hc11" => Hc11Program, "avr" => AvrProgram, "rv32imc" => RiscVProgram, _ => ArmProgram };

    private static AssembledProgram Assembled(IProcessor processor, string source)
    {
        var program = processor.Assemble(source);
        Assert.True(program.Success, string.Join("\n", program.Messages));
        return program;
    }

    private static string Result(IProcessor processor, AssembledProgram program)
    {
        processor.Load(program);
        var outcome = processor.Run(100_000);
        Assert.True(RunOutcome.Stopped == outcome, $"{outcome}: {processor.LastError}");
        string result = string.Join(" ", processor.Registers.Select((_, index) => processor.ReadRegister(index).ToString("X")));
        // The ATmega328P's file has the start-up code in it, which then runs as part of the program.
        return AvrProcessor.Id == processor.Info.Id ? result : $"{result} after {processor.InstructionCount} in {processor.Cycles}";
    }

    [Theory(DisplayName = "uCSim: a program opened from its object file has the same bytes and runs the same")]
    [InlineData("hc11", false)]
    [InlineData("avr", false)]
    [InlineData("rv32imc", false)]
    [InlineData("cortex-m0plus", false)]
    [InlineData("hc11", true)]
    [InlineData("avr", true)]
    [InlineData("rv32imc", true)]
    [InlineData("cortex-m0plus", true)]
    public void RoundTrip(string id, bool sample)
    {
        var processor = New(id);
        var program = Assembled(processor, sample ? processor.SampleProgram : ProgramFor(id));
        string file = processor.ObjectText(program)!;
        var made = processor.SourceFromObject(file, "x" + processor.ObjectExtension);
        var opened = Assembled(processor, made.Source);
        Assert.Equal(0, opened.WarningCount);
        foreach (var (address, value) in program.Image) Assert.Equal(value, opened.Image[address]);
        Assert.Equal(program.Lines.Sum(line => line.IsInstruction ? 1 : 0) > 0, opened.Lines.Any(line => line.IsInstruction));
        Assert.Equal(Result(processor, program), Result(processor, opened));
    }

    [Fact(DisplayName = "uCSim: an opened program's source has labels, a routine known only by its address, and data")]
    public void Source()
    {
        string hc11 = New("hc11").SourceFromObject(New("hc11").ObjectText(New("hc11").Assemble(Hc11Program))!, "most.s19").Source;
        Assert.Contains("* Made by uCSim from most.s19", hc11);
        Assert.Contains("D_B000\tFCB $03,$09,$01,$07,$05", hc11);
        Assert.Contains("START\tLDS #$01FF", hc11);
        Assert.Contains("\tJSR L_C01A", hc11);
        var riscV = New("rv32imc");
        string source = riscV.SourceFromObject(riscV.ObjectText(riscV.Assemble(RiscVProgram))!, "x.hex").Source;
        Assert.Contains("mul a0, a0, a0", source);
        Assert.Contains("\t.option norvc\n\taddi a0, a0, 0x1\n\t.option rvc", source);
        var arm = New("cortex-m0plus");
        Assert.Contains("movs r0, #1", arm.SourceFromObject(arm.ObjectText(arm.Assemble(ArmProgram))!, "x.hex").Source);
    }

    [Theory(DisplayName = "uCSim: the start comes from the file's start record, or is the first code")]
    [InlineData("S903C00339", 0xC003, false)]
    [InlineData("S9030000FC", 0xC000, true)]
    public void Start(string end, int start, bool isGuess)
    {
        var hc11 = New("hc11");
        string lines = hc11.ObjectText(hc11.Assemble("\tORG $C000\n\tNOP\n\tLDAA #1\n\tLDAA #2\n\tSTOP\n"))!;
        var made = hc11.SourceFromObject(lines.Replace("S9030000FC", end), "x.s19");
        Assert.Equal((start, isGuess), (made.Start, made.StartIsGuess));
        Assert.Equal(start, hc11.Assemble(made.Source).StartAddress);
    }

    [Fact(DisplayName = "uCSim: an opened 68HC11 program with a reset vector starts there, and an interrupt routine is code")]
    public void Vectors()
    {
        var hc11 = New("hc11");
        string file = hc11.ObjectText(hc11.Assemble("\tORG $C000\n\tFCB 1,2\n\tLDAA #1\n\tSTOP\n\tFCB $41\nISR\tINCA\n\tRTI\n\tORG $FFF2\n\tFDB ISR\n\tORG $FFFE\n\tFDB $C002\n"))!;
        var made = hc11.SourceFromObject(file, "x.s19");
        Assert.Equal((0xC002, false), (made.Start, made.StartIsGuess));
        Assert.Contains("INCA", made.Source);
        Assert.Equal(0xC002, hc11.Assemble(made.Source).StartAddress);
    }

    [Theory(DisplayName = "uCSim: a file that cannot be opened says why")]
    [InlineData("hc11", ":00000001FF", "Intel HEX")]
    [InlineData("avr", "S9030000FC", "choose the 68HC11")]
    [InlineData("hc11", "S104C00001FF\nS9030000FC", "Line 1: the record's sum is FF, but its bytes give 3A")]
    [InlineData("hc11", "S104C000013A", "no end record")]
    [InlineData("hc11", "S1", "cut off")]
    [InlineData("hc11", "S10AC00001\nS9030000FC", "the record says 10 bytes, but has 3")]
    [InlineData("hc11", "hello", "must start with S")]
    [InlineData("hc11", "S205C000000139\nS9030000FC", "no address $C00000")]
    [InlineData("hc11", "S9030000FC", "no program in it")]
    [InlineData("avr", ":0100000000FE", "Line 1: Checksum error")]
    [InlineData("avr", ":00000001FF", "no program in it")]
    [InlineData("avr", ":020000040001F9\n:020000000000FE\n:00000001FF", "at 0x10000")]
    [InlineData("rv32imc", ":020000008280FC\n:00000001FF", "-Ttext=0x42000020")]
    [InlineData("cortex-m0plus", ":020000041000EA\n:0200000070474 7\n:00000001FF", "odd number")]
    [InlineData("cortex-m0plus", ":020000041000EA\n:02000000704747\n:00000001FF", "-Ttext=0x10000200")]
    public void Errors(string id, string file, string part)
    {
        var exception = Assert.Throws<ObjectFileException>(() => New(id).SourceFromObject(file, "x"));
        Assert.Contains(part, exception.Message);
    }

    [Fact(DisplayName = "uCSim: every instruction of the 68HC11 comes back from an object file, in strict syntax too")]
    public void EveryInstruction()
    {
        string file = Path.Combine(AppContext.BaseDirectory, "Hc11Golden", "asm", "P01_all_opcodes.s19");
        var hc11 = New("hc11");
        foreach (bool strict in new[] { false, true })
        {
            hc11.SetOption(Hc11Processor.StrictSyntaxOption, strict);
            var made = hc11.SourceFromObject(File.ReadAllText(file), "x.s19");
            Assert.True(hc11.Assemble(made.Source).Success);
        }
    }

    [Fact(DisplayName = "uCSim: the source's name differs from the object file's")]
    public void Names()
    {
        Assert.Equal(("a.S", "a.asm", "a.asm"), (ObjectFile.SourceName("a.HEX"), ObjectFile.SourceName("a.s19"), ObjectFile.SourceName("a.srec")));
        Assert.True(ObjectFile.IsNamed("A.S19") && ObjectFile.IsNamed("a.ihex") && !ObjectFile.IsNamed("a.asm") && !ObjectFile.IsNamed("a.S"));
        IntelHex.Parse(":0400000512345678E3\n:00000001FF", out int? start);
        Assert.Equal(0x12345678, start);
    }
}
