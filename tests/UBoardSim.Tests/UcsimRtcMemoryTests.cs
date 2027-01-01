// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Ucsim.Processors;

namespace UBoardSim.Tests;

/// <summary>Code and variables that an ESP32-C3 program puts in RTC memory (.rtc.text, .rtc.data, .rtc.bss, and .rtc_noinit), in uCSim.</summary>
public class UcsimRtcMemoryTests
{
    private const string Program = """
                .global main
                .section .rtc.text, "ax"
        count:  la   a0, boots
                lw   a1, 0(a0)
                addi a1, a1, 1
                sw   a1, 0(a0)
                lw   a2, limit
                ret
                .balign 8
        limit:  .word 9, count, main
                c.nop
                .text
        main:   mv   s0, ra
                call count
                la   t0, last
                sb   a1, 0(t0)
                jr   s0
                .section .rtc.data, "aw"
                .byte 5
                .balign 8
        boots:  .word 41, last
                .section .rtc.bss, "aw", @nobits
                .space 1
        last:   .space 5
                .section .rtc.rodata, "a"
        k:      .half 7
                .data
        x:      .word boots, k
        """;

    // .data, .text, .rtc.text, and .rtc.data as riscv32-esp-elf's as and ld give them, without .rtc.text's last bytes, which only fill it.
    private const string Bytes = "3000005038000050" + "06849700000ee780e0fd9702000e938232012380b2000284"
        + "17050000130505030c4185050cc1170600000326a6008280090000000000005020000042" + "0100" + "0500000000000000290000003d0000500700";

    /// <summary>Sleeps deeply for 1 ms each time it starts, until it has started three times.</summary>
    private const string Sleeper = """
        #include "soc/rtc_cntl_reg.h"
                .global main
                .section .rtc.data, "aw"
        starts: .word 0
                .section .rtc.bss, "aw"
        kept:   .space 4
                .section .rtc.text, "ax"
        again:  addi a1, a1, 1
                ret
                .data
        plain:  .word 7
                .section .iram1, "ax"
        fast:   lw   a4, plain
                addi a4, a4, 1
                sw   a4, plain, t0
                ret
                .text
        main:   mv   s0, ra
                call fast
                la   a0, starts
                lw   a1, 0(a0)
                call again
                sw   a1, 0(a0)
                lw   a2, kept
                add  a2, a2, a1
                sw   a2, kept, t0
                li   t1, 3
                bgeu a1, t1, done
                li   t0, RTC_CNTL_TIME_UPDATE_REG
                li   t1, RTC_CNTL_TIME_UPDATE
                sw   t1, 0(t0)
                li   t0, RTC_CNTL_TIME_LOW0_REG
                lw   t1, 0(t0)
                addi t1, t1, 136
                li   t0, RTC_CNTL_SLP_TIMER0_REG
                sw   t1, 0(t0)
                li   t0, RTC_CNTL_SLP_TIMER1_REG
                li   t1, RTC_CNTL_MAIN_TIMER_ALARM_EN
                sw   t1, 0(t0)
                li   t0, RTC_CNTL_WAKEUP_STATE_REG
                li   t1, 8 << RTC_CNTL_WAKEUP_ENA_S
                sw   t1, 0(t0)
                li   t0, RTC_CNTL_DIG_PWC_REG
                li   t1, RTC_CNTL_DG_WRAP_PD_EN
                sw   t1, 0(t0)
                li   t0, RTC_CNTL_STATE0_REG
                li   t1, RTC_CNTL_SLEEP_EN
                sw   t1, 0(t0)
        stay:   j    stay
        done:   li   t0, RTC_CNTL_RESET_STATE_REG
                lw   a3, 0(t0)
                andi a3, a3, RTC_CNTL_RESET_CAUSE_PROCPU
                jr   s0
        """;

    private static IProcessor Loaded(string source)
    {
        var processor = ProcessorCatalog.Create("rv32imc")!;
        var program = processor.Assemble(source);
        Assert.True(program.Success, string.Join("; ", program.Messages.Select(message => $"{message.LineNumber}: {message.Text}")));
        processor.Load(program);
        return processor;
    }

    private static int Variable(IProcessor processor, string name) => processor.ReadVariable(processor.Program!.Variables.First(variable => name == variable.Name));

    private static long Register(IProcessor processor, string name) => processor.ReadRegister(processor.Registers.ToList().FindIndex(register => name == register.Name));

    [Fact(DisplayName = "uCSim RTC memory: code, then values, then what starts at 0, from 0x50000000, in the bytes GNU as and ld give")]
    public void AsGnu()
    {
        var program = Loaded(Program).Program!;
        Assert.Equal(Bytes, Convert.ToHexStringLower([.. program.Image.OrderBy(entry => (uint)entry.Key).Select(entry => entry.Value)]));
        Assert.Equal([0x5000_0000, 0x5000_0030, 0x5000_0038, 0x5000_003D], new[] { "count", "boots", "k", "last" }.Select(name => program.Symbols[name]));
    }

    [Fact(DisplayName = "uCSim RTC memory: its code runs, steps back, and takes 2 cycles for a word, and Memory and the map show it")]
    public void Runs()
    {
        var processor = Loaded(Program);
        processor.Breakpoints.Add(processor.Program!.Symbols["count"]);
        Assert.Equal(RunOutcome.Breakpoint, processor.Run(1000));
        Assert.True(processor.StepBack());
        processor.Breakpoints.Clear();
        Assert.NotEqual(RunOutcome.Error, processor.Run(1000));
        Assert.Equal((42, 42), (Variable(processor, "boots"), Variable(processor, "last") & 0xFF));
        int space = processor.MemorySpaces.ToList().FindIndex(space => "rtc" == space.Id);
        Assert.Equal((42, true), (processor.Peek(0x5000_0030, out bool known, space), known));
        Assert.Contains(processor.ProgramBlocks(processor.Program!), block => block.IsCode && 0x5000_0000 == block.Start);

        processor = Loaded(" .global main\n .option norvc\nmain: la t0, f\n jr t0\n .section .rtc.text, \"ax\"\nf:\n .rept 40\n nop\n .endr\nend: j end\n");
        while (processor.Program!.Symbols["f"] != processor.ProgramCounter) processor.Step();
        for (int i = 0; 4 > i; ++i) processor.Step();
        long before = processor.Cycles;
        for (int i = 0; 32 > i; ++i) processor.Step();
        Assert.Equal(64, processor.Cycles - before);
    }

    [Fact(DisplayName = "uCSim RTC memory: it keeps its values in deep sleep, where SRAM's start again, and a reset by the program starts both again")]
    public void DeepSleep()
    {
        var processor = Loaded(Sleeper);
        var outcome = processor.Run(1_000_000);
        Assert.True(RunOutcome.Error != outcome, processor.LastError);
        Assert.Equal((3, 1 + 2 + 3, 8), (Variable(processor, "starts"), Variable(processor, "kept"), Variable(processor, "plain")));
        Assert.Equal(5, Register(processor, "a3"));
        Assert.InRange(processor.Cycles, 2 * 160_000, 3 * 160_000);

        // The same with a restart in place of the sleep: the start-up code gives RTC memory its values again, so the starts stay at 1.
        processor = Loaded(Sleeper.Replace("li   t1, RTC_CNTL_SLEEP_EN", "li   t1, 0").Replace("stay:   j    stay",
            "li t0, RTC_CNTL_OPTIONS0_REG\n li t1, RTC_CNTL_SW_SYS_RST\n sw t1, 0(t0)\nstay:   j    stay"));
        outcome = processor.Run(5_000);
        Assert.True(RunOutcome.Error != outcome, processor.LastError);
        Assert.InRange(Variable(processor, "starts"), 0, 1);
    }

    /// <summary>Counts its starts in .rtc_noinit, and restarts the chip until there are three.</summary>
    private const string Restarter = """
        #include "soc/rtc_cntl_reg.h"

                .equ    MAGIC, 0x600DF00D

                .section .rtc_noinit, "aw"
        magic:  .space  4                               # MAGIC once starts has a value
        starts: .space  4

                .text
                .global main
        main:   lw      a0, magic
                li      a1, MAGIC
                beq     a0, a1, count                   # a reset, not the power-on?
                sw      a1, magic, t0
                sw      zero, starts, t0                # power-on: start from 0
        count:  lw      a0, starts
                addi    a0, a0, 1
                sw      a0, starts, t0
                li      a1, 3
                beq     a0, a1, done
                li      t0, RTC_CNTL_OPTIONS0_REG
                li      t1, RTC_CNTL_SW_SYS_RST
                sw      t1, 0(t0)                       # restart the chip
        wait:   j       wait
        done:   ret
        """;

    [Fact(DisplayName = "uCSim RTC memory: .rtc_noinit comes last, at the addresses ld gives, keeps its values through a reset, and has none to rely on at power-on")]
    public void NoInit()
    {
        var program = Loaded(" .global main\n .section .rtc.text, \"ax\"\nf: ret\n .section .rtc.data, \"aw\"\nd: .word 5\n .section .rtc.bss, \"aw\"\nb: .space 5\n"
            + " .section .rtc_noinit, \"aw\", @nobits\nn: .space 4\nm: .space 1\n .balign 8\no: .space 2\n .text\nmain: ret\n").Program!;
        Assert.Equal([0x5000_0004, 0x5000_0008, 0x5000_0010, 0x5000_0014, 0x5000_0018], new[] { "d", "b", "n", "m", "o" }.Select(name => program.Symbols[name]));

        var processor = Loaded(Restarter);
        Assert.NotEqual(0, Variable(processor, "starts"));
        int atPowerOn = Variable(processor, "starts");
        var outcome = processor.Run(100_000);
        Assert.True(RunOutcome.Error != outcome, processor.LastError);
        Assert.Equal(3, Variable(processor, "starts"));
        processor.Load(processor.Program!);
        Assert.Equal(atPowerOn, Variable(processor, "starts"));
    }

    [Theory(DisplayName = "uCSim RTC memory: mistakes get a message")]
    [InlineData("main: call f\n ret\n .section .rtc.data, \"aw\"\nx: .word 0x13\n .section .rtc.text, \"ax\"\nf: nop\n nop\n", "The program ran past its end, to 0x50000004")]
    [InlineData("main: call f\n ret\n .section .rtc.text, \"ax\"\nf: nop\n .word 0x13\n", "ran into its data at 0x50000002")]
    public void Mistakes(string source, string message)
    {
        var processor = Loaded(" .global main\n" + source);
        Assert.Equal(RunOutcome.Error, processor.Run(1000));
        Assert.Contains(message, processor.LastError);
    }

    [Theory(DisplayName = "uCSim RTC memory: a section that is not one, has no flags, is too large, or has a value where none can be is an error")]
    [InlineData("rv32imc", ".section .rtc_slow, \"aw\"", "RTC memory's are .rtc.text for code")]
    [InlineData("rv32imc", ".section .rtc_noinit", "needs flags, or the chip does not get it: .section .rtc_noinit, \"aw\"")]
    [InlineData("rv32imc", ".section .rtc_noinit, \"aw\"\n .word 1", "has no value until the program stores one")]
    [InlineData("rv32imc", ".section .rtc.data", "needs flags, or the chip does not get it: .section .rtc.data, \"aw\"")]
    [InlineData("rv32imc", ".section .rtc.bss, \"aw\"\n .space 8193", "larger than the memory left")]
    [InlineData("rv32imc", ".section .rtc.data, \"aw\"\n .space 8192\n .word 1", "which has 8192 bytes")]
    [InlineData("rv32imc", ".section .rtc.bss, \"aw\"\n .word 1", "or .rtc.data for a variable with a value")]
    [InlineData("cortex-m0plus", ".section .rtc.data, \"aw\"", "is not supported")]
    public void Refused(string processor, string lines, string message) =>
        Assert.Contains(ProcessorCatalog.Create(processor)!.Assemble($" {lines}\n .text\n .global main\nmain: nop\n").Messages, found => !found.IsWarning && found.Text.Contains(message, StringComparison.Ordinal));
}
