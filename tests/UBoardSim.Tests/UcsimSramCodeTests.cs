// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Ucsim.Processors;

namespace UBoardSim.Tests;

/// <summary>Code that an ESP32-C3 program puts in SRAM (.iram1), in uCSim.</summary>
public class UcsimSramCodeTests
{
    private const string Program = """
                .global main
                .section .iram1, "ax"
        sum:    li   a2, 0
        1:      lbu  a3, 0(a0)
                addi a0, a0, 1
                add  a2, a2, a3
                addi a1, a1, -1
                bnez a1, 1b
                la   a4, total
                sw   a2, 0(a4)
                ret
                .balign 8
        k:      .word 0x12345678, sum, main
                .text
        main:   addi sp, sp, -16
                sw   ra, 12(sp)
                la   a0, table
                li   a1, 5
                call sum
                la   t0, twice
                jalr t0
                lw   a5, k
                lw   ra, 12(sp)
                addi sp, sp, 16
                ret
                .section .rodata
        table:  .byte 1, 2, 3, 4, 5
                .data
        x:      .word 7, twice
                .bss
        total:  .space 4
                .section .iram1, "ax"
        twice:  la   a0, x
                lw   a1, 0(a0)
                slli a1, a1, 1
                sw   a1, 0(a0)
                beqz a1, 2f
                tail flashy
        2:      j    twice
                .text
        flashy: nop
                ret
        """;

    // .rodata, .data, .iram1, and .text as riscv32-esp-elf's as and ld give them, without .iram1's last 2 bytes, which only fill it.
    private const string Bytes =
        "0102030405" + "070000002c003840"
        + "01468346050005053696fd15fdf9170790ff1307270410c38280010013000000785634120000384020000042170590ff1305c5010c4186050cc189c51703c80167002301e5b7"
        + "411106c6170510fa1305c5fd9545970038fee78020fd970238fe938262ff8292970738fe83a707feb2404101828001008280";

    private static IProcessor Loaded(string source)
    {
        var processor = ProcessorCatalog.Create("rv32imc")!;
        var program = processor.Assemble(source);
        Assert.True(program.Success, string.Join("; ", program.Messages.Select(message => $"{message.LineNumber}: {message.Text}")));
        processor.Load(program);
        return processor;
    }

    [Fact(DisplayName = "uCSim SRAM code: .iram1 goes to 0x40380000 with the variables after it, in the bytes GNU as and ld give")]
    public void AsGnu()
    {
        var program = Loaded(Program).Program!;
        Assert.Equal(Bytes, Convert.ToHexStringLower([.. program.Image.OrderBy(entry => (uint)entry.Key).Select(entry => entry.Value)]));
        Assert.Equal([0x4038_0000, 0x4038_002C, 0x3FC8_0048, 0x3FC8_0050], new[] { "sum", "twice", "x", "total" }.Select(name => program.Symbols[name]));
        Assert.Equal(["x", "x+4", "total"], program.Variables.Select(variable => variable.Name));
    }

    [Fact(DisplayName = "uCSim SRAM code: it runs, steps, steps back, and stops at breakpoints without the cache, and Memory and the map show it")]
    public void Runs()
    {
        var processor = Loaded(Program);
        var program = processor.Program!;
        processor.Breakpoints.Add(program.Symbols["sum"]);
        Assert.Equal(RunOutcome.Breakpoint, processor.Run(1000));
        Assert.Equal(0x4038_0002, processor.ProgramCounter); // it stops after the instruction
        Assert.Equal("LBU", processor.Next()!.Mnemonic);
        long reads = processor.Cache!.Reads;
        processor.Step(); // the constant is still in flash
        Assert.Equal(reads + 1, processor.Cache.Reads);
        for (int i = 0; 4 > i; ++i) processor.Step();
        Assert.Equal(reads + 1, processor.Cache.Reads);
        Assert.Equal(0x4038_0002, processor.ProgramCounter);
        Assert.True(processor.StepBack());
        Assert.Equal(0x4038_000C, processor.ProgramCounter);
        processor.Breakpoints.Clear();
        Assert.NotEqual(RunOutcome.Error, processor.Run(100_000));
        Assert.Equal((15, 14), (processor.ReadVariable(program.Variables[2]), processor.ReadVariable(program.Variables[0])));

        int space = processor.MemorySpaces.ToList().FindIndex(space => "sram-code" == space.Id);
        Assert.Equal((0x82, true), (processor.Peek(0x4038_0018, out bool known, space), known));
        Assert.Equal(0x82, processor.Peek(0x3FC8_0018, out _));
        Assert.Equal([0x3FC8_0000, 0x4038_0000, 0x4200_0020], processor.ProgramBlocks(program).Where(block => block.IsCode).Select(block => block.Start).Order());
    }

    [Theory(DisplayName = "uCSim SRAM code: running past its end, and a stack that grows into it, stop the program with a message")]
    [InlineData("main: call f\n ret\n .data\nx: .word 0x13\n .section .iram1, \"ax\"\nf: nop\n nop\n", "The program ran past its end, to 0x40380004")]
    [InlineData("main: call f\n ret\n .section .iram1, \"ax\"\nf: li sp, 0x3FC80010\n sw a0, -16(sp)\n ret\n", "the stack has grown down into the code in SRAM")]
    [InlineData("main: call f\n ret\n .section .iram1, \"ax\"\nf: nop\n .word 0x13\n", "ran into its data at 0x40380002")]
    public void Mistakes(string source, string message)
    {
        var processor = Loaded(" .global main\n" + source);
        Assert.Equal(RunOutcome.Error, processor.Run(1000));
        Assert.Contains(message, processor.LastError);
    }
}
