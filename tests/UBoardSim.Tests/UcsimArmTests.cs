// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text.RegularExpressions;
using UBoardSim.Arm;
using UBoardSim.Core.Debugging;
using UBoardSim.Ucsim.Processors;

namespace UBoardSim.Tests;

/// <summary>The RP2040 in uCSim, through <see cref="IProcessor"/>: assembling, stepping and stepping back, registers and memory,
/// interrupts, the run-time checks, and the instruction reference.</summary>
public class UcsimArmTests
{
    private const string Headers = """
        #include "hardware/regs/addressmap.h"
        #include "hardware/regs/m0plus.h"
        #include "hardware/regs/resets.h"
        #include "hardware/regs/sio.h"
        #include "hardware/regs/timer.h"
        #include "hardware/regs/uart.h"
        #include "hardware/regs/watchdog.h"
                .syntax unified

        """;

    /// <summary>The timer's alarm 0 raises interrupt 0 every microsecond or two, and SysTick its own, whose routines count.</summary>
    private const string Counter = Headers + """
                .data
        count:  .word 5
        sum:    .word 0x12345678
        half:   .hword 0x1234
                .balign 4
        ticks:  .word 0
                .text
                .global main
                .thumb_func
        main:   ldr  r0, =TIMER_BASE
                movs r1, #1
                str  r1, [r0, #TIMER_INTE_OFFSET]
                ldr  r2, =PPB_BASE + M0PLUS_NVIC_ISER_OFFSET
                str  r1, [r2]
                ldr  r2, [r0, #TIMER_TIMERAWL_OFFSET]
                adds r2, #3
                str  r2, [r0, #TIMER_ALARM0_OFFSET]
                ldr  r2, =PPB_BASE + M0PLUS_SYST_CSR_OFFSET
                ldr  r1, =700
                str  r1, [r2, #4]
                movs r1, #7
                str  r1, [r2]
        loop:   ldr  r4, =count
                ldr  r4, [r4]
                b    loop

                .global isr_irq0
                .thumb_func
        isr_irq0:
                ldr  r0, =TIMER_BASE
                movs r1, #1
                str  r1, [r0, #TIMER_INTR_OFFSET]
                ldr  r2, [r0, #TIMER_TIMERAWL_OFFSET]
                adds r2, #2             @ microseconds
                str  r2, [r0, #TIMER_ALARM0_OFFSET]
                ldr  r0, =count
                ldr  r1, [r0]
                adds r1, #1
                str  r1, [r0]
                bx   lr

                .global isr_systick
                .thumb_func
        isr_systick:
                push {r4, lr}
                ldr  r0, =ticks
                ldr  r4, [r0]
                adds r4, #1
                str  r4, [r0]
                pop  {r4, pc}
        """;

    private static ArmProcessor Loaded(string source)
    {
        var processor = Assert.IsType<ArmProcessor>(ProcessorCatalog.Create("cortex-m0plus"));
        var program = processor.Assemble(source);
        Assert.True(program.Success, string.Join("; ", program.Messages.Select(message => $"{message.LineNumber}: {message.Text}")));
        processor.Load(program);
        return processor;
    }

    private static ArmProcessor LoadedMain(string body) => Loaded(Headers + " .text\n .global main\n .thumb_func\nmain:\n" + body);

    private static long Register(IProcessor processor, string name) =>
        processor.ReadRegister(processor.Registers.ToList().FindIndex(register => name == register.Name));

    private static PeripheralRegister IoRegister(IProcessor processor, string name) =>
        processor.Peripherals.SelectMany(peripheral => peripheral.Registers).First(register => name == register.Name);

    private static int Variable(IProcessor processor, string name) => processor.ReadVariable(processor.Program!.Variables.Single(variable => name == variable.Name));

    /// <summary>The registers, the time, the variables, the stack, and the timers.</summary>
    private static string Snapshot(ArmProcessor processor)
    {
        var data = processor.MemorySpaces[0];
        var bytes = Enumerable.Range(data.Start, 256).Concat(Enumerable.Range(data.Start + data.Size - 128, 128)).Select(address => (processor.Peek(address, out bool known), known));
        string[] registers = ["TIMER_TIMERAWL", "TIMER_ARMED", "TIMER_INTR", "M0PLUS_SYST_CSR", "M0PLUS_SYST_CVR", "M0PLUS_NVIC_ISPR", "M0PLUS_ICSR"];
        return string.Join(",", Enumerable.Range(0, processor.Registers.Count).Select(processor.ReadRegister)) + $"|{processor.Cycles}|{processor.InstructionCount}|" +
            string.Join(",", bytes) + "|" + string.Join(",", registers.Select(name => processor.ReadPeripheral(IoRegister(processor, name))));
    }

    [Fact(DisplayName = "uCSim RP2040: a program starts at main with its variables in SRAM after the vector table, sp at the end of SRAM, and interrupts on")]
    public void Starts()
    {
        var processor = Loaded(Counter);
        Assert.Equal(0x1000_0200, processor.ProgramCounter);
        Assert.Equal(processor.Program!.StartAddress, processor.ProgramCounter);
        Assert.Equal(0x2004_2000, processor.StackPointer);
        Assert.Empty(processor.StackContents());
        Assert.Equal([("count", 0x2000_00C0, 4), ("sum", 0x2000_00C4, 4), ("half", 0x2000_00C8, 2), ("ticks", 0x2000_00CC, 4)],
            processor.Program.Variables.Select(variable => (variable.Name, variable.Address, variable.Size)));
        Assert.Equal([5, 0x1234_5678, 0x1234, 0], processor.Program.Variables.Select(processor.ReadVariable));
        Assert.Equal("LDR", processor.Next()!.Mnemonic);
        Assert.Equal(["r0", "r12", "sp", "lr", "PC", "PRIMASK", "xPSR"], new[] { 0, 12, 13, 14, 15, 16, 17 }.Select(index => processor.Registers[index].Name));
        Assert.Equal(["N", "Z", "C", "V"], processor.Registers[^1].Bits.Select(bit => bit.Name));
        Assert.Equal(0, Register(processor, "PRIMASK"));
        Assert.Equal(0, processor.Cycles);
        Assert.Equal([8, 8, 8], processor.MemorySpaces.Select(space => space.AddressDigits));
        // As the pico-sdk's start-up code leaves the chip.
        Assert.Equal(0, processor.ReadPeripheral(IoRegister(processor, "RESETS_RESET")));
        Assert.Equal(0x2000_0000, processor.ReadPeripheral(IoRegister(processor, "M0PLUS_VTOR")));
    }

    [Fact(DisplayName = "uCSim RP2040: the CPU runs at 125 MHz, and the timer counts microseconds")]
    public void Speed()
    {
        var processor = LoadedMain("""
                ldr  r0, =TIMER_BASE + TIMER_TIMERAWL_OFFSET
                ldr  r1, [r0]
                ldr  r2, =25000
        wait:   subs r2, #1
                bne  wait
                ldr  r2, [r0]
                subs r2, r1
                bx   lr
        """);
        Assert.Equal(RunOutcome.Stopped, processor.Run(100_000));
        Assert.InRange(Register(processor, "r2"), 600, 602); // 25,000 times 3 cycles, and the first reads of the loop from flash
        Assert.InRange(processor.Cycles, 75_000, 75_700);
    }

    [Fact(DisplayName = "uCSim RP2040: every step back, through interrupts and changes made by hand, gives the state there was, cycles and timers included")]
    public void StepsBack()
    {
        var processor = Loaded(Counter);
        var states = new List<string>();
        for (int step = 0; 1600 > step; ++step)
        {
            states.Add(Snapshot(processor));
            Assert.Equal(RunOutcome.Running, processor.Step());
        }
        Assert.True(7 < Variable(processor, "count") && 2 < Variable(processor, "ticks"));
        for (int step = 1599; 1300 <= step; --step)
        {
            Assert.True(processor.StepBack());
            Assert.Equal(states[step], Snapshot(processor));
        }
        for (int step = 1300; 1599 >= step; ++step)
        {
            Assert.Equal(states[step], Snapshot(processor));
            processor.Step();
        }
        // A change by hand starts the history again, and is there after a step and a step back.
        processor.WriteVariable(processor.Program!.Variables[1], unchecked((int)0x8765_4321));
        Assert.False(processor.CanStepBack);
        string changed = Snapshot(processor);
        processor.Step();
        Assert.True(processor.StepBack());
        Assert.Equal(changed, Snapshot(processor));
        Assert.Equal(0x8765_4321, (uint)Variable(processor, "sum"));
    }

    [Fact(DisplayName = "uCSim RP2040: a run without looking at the peripherals and one that looks after each step give the same result")]
    public void LookingChangesNothing()
    {
        var watched = Loaded(Counter);
        var alone = Loaded(Counter);
        for (int step = 0; 5000 > step; ++step)
        {
            Snapshot(watched);
            watched.Step();
        }
        alone.Run(5000);
        Assert.Equal(Snapshot(alone), Snapshot(watched));
    }

    [Fact(DisplayName = "uCSim RP2040: a saved state comes back, in another processor too")]
    public void SavedState()
    {
        var processor = Loaded(Counter);
        processor.Run(700);
        var state = processor.SaveState();
        string then = Snapshot(processor);
        processor.Run(500);
        processor.RestoreState(state);
        Assert.Equal(then, Snapshot(processor));
        var other = new ArmProcessor();
        other.RestoreState(state);
        Assert.Equal(then, Snapshot(other));
        Assert.Throws<ArgumentException>(() => processor.RestoreState(new Hc11Processor().SaveState()));
    }

    [Theory(DisplayName = "uCSim RP2040: a program stops with a message at what a chip does without one, or answers with a HardFault")]
    [InlineData(" ldr r0, =0x20001000\n ldr r1, [r0]\n", "Reading from uninitialized memory at 0x20001000")]
    [InlineData(" sub sp, #16\n ldr r1, [sp, #12]\n", "Reading from uninitialized memory at 0x20041FFC: nothing has been stored in this place of the stack")]
    [InlineData(" nop\n", "The program ran past its end, to 0x10000202: end it with bx lr")]
    [InlineData(" ldr r0, =1000\n", "The program ran past its end, into the values that ldr = loads, at 0x10000204")]
    [InlineData(" ldr r0, =0x10001001\n bx r0\n", "The program went to 0x10001000, where it has no instructions")]
    [InlineData(" push {r0-r7, lr}\n bl main\n", "Stack overflow: the stack has grown down into the vector table, at 0x200000")]
    [InlineData(" pop {r0}\n", "Stack underflow: the instruction reached 0x20042000")]
    [InlineData(" ldr r0, =0x30000000\n ldr r1, [r0]\n", "There is nothing at 0x30000000: no memory or I/O register has this address")]
    [InlineData(" ldr r0, =0x30000000\n str r1, [r0, #4]\n", "There is nothing at 0x30000004")]
    [InlineData(" movs r0, #0\n ldr r1, [r0]\n", "Reading 0x00000000, in the chip's boot ROM")]
    [InlineData(" movs r0, #0\n str r1, [r0, #8]\n", "The program cannot write to 0x00000008, which is in the chip's boot ROM")]
    [InlineData(" ldr r0, =0x10000200\n str r1, [r0]\n", "The program cannot write to 0x10000200, which is in flash")]
    [InlineData(" ldr r0, =0x200000C2\n str r1, [r0]\n", "0x200000C2 is not a multiple of 4, the size of the data there")]
    [InlineData(" ldr r0, =0x200000C1\n movs r1, #0\n ldrsh r1, [r0, r1]\n", "0x200000C1 is not a multiple of 2, the size of the data there")]
    [InlineData(" ldr r0, =0x200000C2\n stm r0!, {r1, r2}\n", "0x200000C2 is not a multiple of 4")]
    [InlineData(" udf #0\n", "UDF at 0x10000200")]
    [InlineData(" .inst 0xB100\n", "The Cortex-M0+ does not have the instruction at 0x10000200")]
    [InlineData(" bkpt #0\n", "BKPT at 0x10000200: it stops a program under a debugger")]
    [InlineData(" svc #0\n", "SVCall came, but the program has no routine for it: add one with .global isr_svcall, .thumb_func")]
    [InlineData(" cpsid i\n svc #0\n", "SVC at 0x10000202 with interrupts off (PRIMASK)")]
    [InlineData(" ldr r0, =next\n bx r0\nnext: nop\n", "The program branched to 0x10000204, whose bit 0 is 0: that is a HardFault. Put .thumb_func before the label")]
    [InlineData(" ldr r0, =next\n push {r0}\n pop {pc}\nnext: nop\n", "The program branched to 0x10000206, whose bit 0 is 0")]
    [InlineData(" ldr r0, =RESETS_BASE\n movs r1, #RESETS_RESET_ADC_BITS\n str r1, [r0]\n ldr r0, =ADC_BASE\n ldr r1, [r0]\n",
        "ADC is still in reset, so 0x4004C000 (ADC_CS) does not answer: clear RESETS_RESET_ADC_BITS in RESETS_RESET, and wait until RESETS_RESET_DONE has the bit")]
    [InlineData(" ldr r0, =SIO_BASE\n strb r1, [r0, #0x10]\n", "STRB writes the byte to all 4 bytes of the I/O register at 0xD0000010 (SIO_GPIO_OUT): write the whole word with STR")]
    public void Errors(string source, string message)
    {
        var processor = LoadedMain(source);
        Assert.Equal(RunOutcome.Error, processor.Run(200_000));
        Assert.StartsWith(message, processor.LastError);
        Assert.Equal(RunOutcome.Error, processor.Step());
        if (0 == processor.InstructionCount) return;
        Assert.True(processor.StepBack());
        Assert.Null(processor.LastError);
    }

    [Fact(DisplayName = "uCSim RP2040: main and an interrupt's routine without .thumb_func, a routine that is missing, and a stack that grows into the variables stop with a message")]
    public void Functions()
    {
        string ErrorOf(string source, int most = 100_000)
        {
            var processor = Loaded(source);
            Assert.Equal(RunOutcome.Error, processor.Run(most));
            return processor.LastError!;
        }
        Assert.Equal("main has no .thumb_func before it: the start-up code's call to it is a HardFault on the chip", ErrorOf(" .syntax unified\n .global main\nmain: bx lr\n"));
        Assert.StartsWith("Interrupt 0 (TIMER_IRQ_0) came, but its routine's address in the vector table, 0x100002", ErrorOf(Counter.Replace(".thumb_func\nisr_irq0", "\nisr_irq0")));
        Assert.Equal("Interrupt 0 (TIMER_IRQ_0) came, but the program has no routine for it: add one with .global isr_irq0, .thumb_func, and the label isr_irq0", ErrorOf(Counter.Replace(".global isr_irq0", "")));
        Assert.StartsWith("SysTick's interrupt came, but the program has no routine for it", ErrorOf(Counter.Replace("isr_systick", "other")));
        Assert.Equal("Stack overflow: the stack has grown down into the variables, at 0x200000C0 (x). Line 9: push {r0}",
            ErrorOf(" .syntax unified\n .bss\nx: .space 4\n .text\n .global main\n .thumb_func\nmain: ldr r0, =x + 4\n mov sp, r0\n push {r0}\n"));
    }

    [Fact(DisplayName = "uCSim RP2040: a HardFault goes to the program's own isr_hardfault, and a fault in it stops with a message")]
    public void OwnHardFault()
    {
        const string Source = """
                    .syntax unified
                    .global main, isr_hardfault
                    .thumb_func
            main:   ldr  r0, =0x30000000
                    movs r7, #1
                    ldr  r1, [r0]
                    movs r7, #7
                    bx   lr
                    .thumb_func
            isr_hardfault:
                    ldr  r1, [sp, #24]      @ the load's address
                    adds r1, #2
                    str  r1, [sp, #24]      @ go on after it
                    movs r6, #6
                    bx   lr
            """;
        var processor = Loaded(Source);
        while (!processor.ExplainLastStepText().Contains("HardFault")) Assert.Equal(RunOutcome.Running, processor.Step());
        Assert.StartsWith("LDR: Load word. Rd ← (Rn + offset), 4 bytes. It caused HardFault: r0 to r3, r12, lr, the address to go back to, and xPSR go on the stack; PC goes to 0x1000020A, the address of isr_hardfault", processor.ExplainLastStepText());
        Assert.Equal(8, processor.StackContents().Count);
        Assert.Equal(RunOutcome.Stopped, processor.Run(100));
        Assert.Equal((6, 7, 0x2004_2000), (Register(processor, "r6"), Register(processor, "r7"), processor.StackPointer));
        processor = Loaded(Source.Replace("movs r6, #6", "ldr r6, [r0]"));
        Assert.Equal(RunOutcome.Error, processor.Run(100));
        Assert.StartsWith("There is nothing at 0x30000000: no memory or I/O register has this address, in the routine of a HardFault or on the way to it, so the core has stopped. Line 14 (ldr r6, [r0]): r0 holds 0x30000000.", processor.LastError);
    }

    [Fact(DisplayName = "uCSim RP2040: a program ends when main returns, at a WFI nothing ends, and at a loop that no interrupt can come to")]
    public void Ends()
    {
        var returns = LoadedMain(" bx lr\n");
        Assert.Equal(RunOutcome.Stopped, returns.Run(100));
        Assert.Equal(RunOutcome.Stopped, returns.Step());
        Assert.Equal(1, returns.InstructionCount);
        Assert.Equal(RunOutcome.Stopped, LoadedMain("loop: b loop\n").Run(100));
        Assert.Equal(RunOutcome.Stopped, LoadedMain("loop: wfi\n b loop\n").Run(100_000));
        Assert.Equal(RunOutcome.Running, Loaded(Counter.Replace("b    loop", "b    .")).Run(20_000));
        Assert.Equal(RunOutcome.Stopped, Loaded(Counter.Replace("b    loop", "cpsid i\nhere: b here")).Run(20_000));
    }

    [Fact(DisplayName = "uCSim RP2040: WFI passes the time to the next interrupt: an alarm of 1 ms wakes it 100 times in 100 ms")]
    public void Waits()
    {
        var processor = Loaded(Counter.Replace("movs r1, #7\n", "movs r1, #0\n").Replace("ldr  r4, [r4]", "wfi").Replace("adds r2, #2 ", "ldr r1, =1000\n adds r2, r1\n"));
        while (106 > Variable(processor, "count")) Assert.Equal(RunOutcome.Running, processor.Run(10));
        Assert.InRange(processor.Cycles, 100 * 125_000, 100 * 125_000 + 25_000);
        Assert.True(10_000 > processor.InstructionCount);
    }

    [Fact(DisplayName = "uCSim RP2040: SysTick counts the CPU's clock and the 1 MHz tick, awake and in WFI")]
    public void SysTick()
    {
        foreach (var (control, period) in new[] { (7, 1000), (3, 125_000) })
        {
            foreach (string wait in new[] { "nop", "wfi" })
            {
                var processor = LoadedMain($"""
                            ldr  r0, =PPB_BASE + M0PLUS_SYST_CSR_OFFSET
                            ldr  r1, =999
                            str  r1, [r0, #4]
                            str  r1, [r0, #8]
                            movs r1, #{control}
                            str  r1, [r0]
                            movs r4, #0
                    loop:   {wait}
                            b    loop
                            .global isr_systick
                            .thumb_func
                    isr_systick:
                            adds r4, #1
                            bx   lr
                    """);
                while (2 > Register(processor, "r4")) Assert.Equal(RunOutcome.Running, processor.Step());
                long first = processor.Cycles;
                while (12 > Register(processor, "r4")) Assert.Equal(RunOutcome.Running, processor.Step());
                Assert.InRange(processor.Cycles - first, 10 * period - 20, 10 * period + 20);
            }
        }
    }

    [Fact(DisplayName = "uCSim RP2040: a watchdog and SYSRESETREQ reset the chip, and the program starts again with .data's values")]
    public void Resets()
    {
        const string Source = Headers + """
                    .data
            value:  .word 1
                    .text
                    .global main
                    .thumb_func
            main:   ldr  r4, =value
                    ldr  r5, [r4]
                    movs r1, #2
                    str  r1, [r4]
                    ldr  r0, =0x20001000    @ keeps its value
                    ldr  r1, [r0]
                    adds r1, #1
                    str  r1, [r0]
            """;
        const string ByWatchdog = """

                    ldr  r0, =WATCHDOG_BASE
                    ldr  r1, =1000          @ 500 microseconds
                    str  r1, [r0, #WATCHDOG_LOAD_OFFSET]
                    ldr  r1, =WATCHDOG_CTRL_ENABLE_BITS
                    str  r1, [r0]
            done:   b    done
            """;
        const string ByRequest = """

                    ldr  r0, =PPB_BASE + M0PLUS_AIRCR_OFFSET
                    ldr  r1, =0x05FA0004
                    str  r1, [r0]
            done:   b    done
            """;
        foreach (string source in new[] { Source + ByWatchdog, Source + ByRequest })
        {
            var processor = Loaded(source);
            var starts = new WatchVariable("starts", 0x2000_1000, 4, "");
            processor.WriteVariable(starts, 0);
            for (int i = 0; 10_000 > i && 3 > processor.ReadVariable(starts); ++i) Assert.Equal(RunOutcome.Running, processor.Run(20));
            Assert.Equal(3, processor.ReadVariable(starts));
            Assert.Equal(1, Register(processor, "r5"));
            if (source.EndsWith(ByWatchdog, StringComparison.Ordinal)) Assert.InRange(processor.Cycles, 2 * 62_500, 2 * 62_500 + 6000);
        }
    }

    [Fact(DisplayName = "uCSim RP2040: with the option on, the peripherals start in reset, and a program releases them through RESETS")]
    public void StartsInReset()
    {
        const string Body = """
                    ldr  r0, =RESETS_BASE
                    ldr  r1, =RESETS_RESET_TIMER_BITS
                    ldr  r2, =RESETS_BASE + 0x3000
                    str  r1, [r2]
            wait:   ldr  r2, [r0, #RESETS_RESET_DONE_OFFSET]
                    tst  r2, r1
                    beq  wait
                    ldr  r0, =TIMER_BASE
                    ldr  r3, [r0, #TIMER_TIMERAWL_OFFSET]
                    bx   lr
            """;
        var processor = LoadedMain(Body);
        Assert.Equal([ArmProcessor.ResetsOption], processor.Options.Select(option => option.Id));
        processor.SetOption(ArmProcessor.ResetsOption, true);
        Assert.True(processor.GetOption(ArmProcessor.ResetsOption));
        Assert.Equal(RunOutcome.Stopped, processor.Run(100));
        processor.StepBack();
        Assert.Equal(1 << 21, ~processor.ReadPeripheral(IoRegister(processor, "RESETS_RESET")) & 1 << 21);
        var without = LoadedMain(Body.Replace("str  r1, [r2]", "nop").Replace("beq  wait", "nop"));
        without.SetOption(ArmProcessor.ResetsOption, true);
        Assert.Equal(RunOutcome.Error, without.Run(100));
        Assert.StartsWith("TIMER is still in reset, so 0x40054028 (TIMER_TIMERAWL) does not answer", without.LastError);
    }

    [Fact(DisplayName = "uCSim RP2040: breakpoints, register breakpoints on 32 bits, a debugger's halt, and GPIO15 held low by its button")]
    public void Stops()
    {
        var processor = Loaded(Counter);
        int increment = processor.Program!.Lines.First(line => line.Source.Contains("adds r1, #1")).Address!.Value;
        processor.Breakpoints.Add(increment);
        Assert.Equal(RunOutcome.Breakpoint, processor.Run(10_000));
        Assert.Equal(6, Register(processor, "r1"));
        Assert.Equal(increment, processor.LastInstructionAddress);
        processor.Breakpoints.Clear();
        processor.DataBreakpoint = new DataBreak("r4", false, BreakCondition.Equal, 9);
        Assert.Equal(RunOutcome.DataBreakpoint, processor.Run(10_000));
        processor.DataBreakpoint = new DataBreak("lr", false, BreakCondition.Greater, unchecked((int)0xE000_0000));
        Assert.Equal(RunOutcome.DataBreakpoint, processor.Run(10_000));
        Assert.Equal(0xFFFF_FFF9, Register(processor, "lr"));
        processor.DataBreakpoint = null;
        processor.Execution.Attached = true;
        processor.Execution.AddBreakpoint((uint)increment);
        Assert.Equal(RunOutcome.Halted, processor.Run(10_000));
        Assert.Equal(increment, processor.ProgramCounter);

        var button = LoadedMain("""
                    ldr  r0, =PADS_BANK0_BASE + 0x40
                    movs r1, #0x4A          @ the input and the pull-up on
                    str  r1, [r0]
            loop:   ldr  r0, =SIO_BASE
                    ldr  r2, [r0, #SIO_GPIO_IN_OFFSET]
                    lsrs r2, r2, #15
                    b    loop
            """);
        Assert.Equal(["GPIO15"], button.InterruptLines);
        button.Run(50);
        Assert.Equal(1, Register(button, "r2") & 1);
        button.SetInterruptLine("GPIO15", true);
        button.Run(50);
        Assert.Equal(0, Register(button, "r2") & 1);
        string then = Snapshot(button);
        button.Step();
        button.StepBack();
        Assert.Equal(then, Snapshot(button));
        button.SetInterruptLine("GPIO15", false);
        button.Run(50);
        Assert.Equal(1, Register(button, "r2") & 1);
    }

    [Fact(DisplayName = "uCSim RP2040: a step's explanation gives the operation, the registers, memory, and flags it changed, and whether a branch was taken")]
    public void Explains()
    {
        var processor = Loaded("""
             .syntax unified
             .data
            x: .word 1
             .text
            start: movs r0, #5
             rsbs r0, r0, #0
             ldr r1, =x
             str r0, [r1]
             ldrb r2, [r1, #1]
             cmp r0, #0
             blt on
             nop
            on: bgt start
             push {r0}
             bl sub
            sub: bx lr
            """);
        string Next()
        {
            processor.Step();
            return processor.ExplainLastOperation();
        }
        Assert.Equal("MOVS: Move, and set the flags. Rd ← imm, or Rd ← Rm. r0 was 0x00000000, now 0x00000005 (5). Flags: N 0, Z 0, C 0, V 0.", Next());
        Assert.Equal("RSBS: Reverse subtract from 0. Rd ← 0 − Rn. r0 was 0x00000005, now 0xFFFFFFFB (-5). Flags: N 1, Z 0, C 0, V 0.", Next());
        Assert.Matches(@"^LDR: Load word. .* r1 was 0x00000000, now 0x200000C0 \(536871104\). Read 0x200000C0 from 0x10000[0-9A-F]{3}.$", Next());
        Assert.Equal("STR: Store word. (Rn + offset) ← Rd, 4 bytes. Wrote 0xFFFFFFFB to 0x200000C0 (x).", Next());
        Assert.Equal("LDRB: Load byte. Rd ← (Rn + offset), 1 byte. r2 was 0x00000000, now 0x000000FF (255). Read 0xFF from 0x200000C1 (x+1).", Next());
        Assert.EndsWith("Flags: N 1, Z 0, C 1, V 0.", Next());
        Assert.Matches("^BLT: Branch if less than. if N ≠ V, PC ← target. The condition was true: it branches to 0x[0-9A-F]{8}.$", Next());
        Assert.EndsWith("The condition was false: no branch.", Next());
        Assert.EndsWith("sp was 0x20042000, now 0x20041FFC (537141244). Wrote 0xFFFFFFFB to 0x20041FFC (the stack).", Next());
        Assert.Equal([new StackSlot(0, 0x2004_1FFC, -5, "", 4)], processor.StackContents());
        Assert.StartsWith("BL: Branch with link.", Next());
        Assert.StartsWith("BX: Branch to a register. PC ← Rm.", Next());

        var interrupted = Loaded(Counter);
        while (!interrupted.ExplainLastStepText().StartsWith("Interrupt", StringComparison.Ordinal)) interrupted.Step();
        Assert.Matches("^Interrupt 0 \\(TIMER_IRQ_0\\) came before the instruction at 0x[0-9A-F]{8}. r0 to r3, r12, lr, .*the address of isr_irq0 in the vector table; and lr is 0xFFFFFFF9, with which bx lr goes back.$", interrupted.ExplainLastStepText());
    }

    [Fact(DisplayName = "uCSim RP2040: the source's parts, for coloring, with the message on the part it is about")]
    public void SourceParts()
    {
        var program = new ArmProcessor().Assemble("""
            #include "hardware/regs/sio.h"
            @ a comment
            loop: MOVS r0, #';' @ comment
             movz r1, r2
             /* two
             lines */ nop
            x = 5
             .byte 1 // end
             adds r0, r0, #5000
             movs r0, #1; movs r1, #2 @ both
             .syntax unified
            """);
        string Kinds(int line) => string.Join(" ", program.Line(line)!.Fields.Select(field => field.Kind));
        Assert.Equal(["Directive Operand", "CommentLine", "Label Instruction Operand Comment", "Unknown Operand", "CommentLine", "Comment Instruction",
            "Directive Operand", "Directive Operand Comment", "Instruction Operand", "Instruction Operand Instruction Operand Comment"], Enumerable.Range(1, 10).Select(Kinds));
        Assert.Equal(("loop", "MOVS", "r0, #';'"), (program.Line(3)!.Label, program.Line(3)!.Instruction, program.Line(3)!.OperandText));
        Assert.NotNull(program.Line(4)!.Fields[0].Problem);
        Assert.NotNull(program.Line(9)!.Fields[1].Problem);
    }

    [Fact(DisplayName = "uCSim RP2040: the listing shows each literal pool's values after the line they follow")]
    public void ListsLiterals()
    {
        var processor = LoadedMain(" ldr r0, =12345678\n bx lr\n");
        var rows = processor.Listing(processor.Program!, "a.S", 8);
        Assert.Contains(rows, row => row.Text.StartsWith("     10000204 4e 61 bc 00", StringComparison.Ordinal) && row.Text.TrimEnd().EndsWith("=12345678", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "uCSim RP2040: the help has every instruction the assembler takes, with an example it assembles, and cycles and flags that are what the simulator does")]
    public void Help()
    {
        var reference = new ArmProcessor().Reference;
        var names = reference.Instructions.Select(item => item.Key).ToHashSet();
        string golden = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "ArmGolden", "Assembler", "instructions.S"));
        var used = Regex.Matches(golden, @"^\s*(?:\w+:\s*)?([a-z][a-z0-9.]*)(?=\s|$)(?!\s+\.req)", RegexOptions.Multiline).Select(match => match.Groups[1].Value).Distinct().ToArray();
        Assert.True(70 < used.Length);
        Assert.All(used, name => Assert.NotNull(reference.Instruction(name)));
        foreach (string name in names)
        {
            var entry = reference.Instruction(name)!;
            var form = entry.Forms[0];
            Assert.True(0 < form.Opcode.Length, $"{name}: {form.Example} does not assemble");
            if (name is "BX" or "BLX" or "SVC" or "WFI" or "WFE" or "BKPT" or "UDF" or "MSR" or "POP") continue;
            // The second time around a loop the code is in the cache: the cycles are the instruction's own.
            string label = form.Example.Split(' ', ',')[^1];
            bool jumps = name.StartsWith('B') && "BICS" != name;
            var processor = Loaded($$"""
                 .syntax unified
                 .data
                {{(jumps ? "unused" : "count")}}: .space 16
                 .text
                 .global main
                 .thumb_func
                main: movs r6, #2
                again: ldr r0, ={{(jumps ? "unused" : "count")}}
                 mov r1, r0
                 mov r8, r0
                 movs r2, #4
                 movs r3, #0
                 cmp r3, #1
                 .balign 4
                first: {{form.Example}}
                last: .balign 4
                 nop
                 .balign 4
                {{(jumps ? label + ":" : "table:")}}
                 nop
                 subs r6, #1
                 bne again
                """);
            var symbols = processor.Program!.Symbols;
            int first = symbols["first"], before = 0;
            long cycles = 0;
            while (RunOutcome.Running == processor.Step())
            {
                if (first != processor.ProgramCounter || 2 != ++before) continue;
                long started = processor.Cycles, flags = Register(processor, "xPSR") >> 28;
                processor.Step();
                cycles = processor.Cycles - started;
                long changed = flags ^ Register(processor, "xPSR") >> 28;
                long allowed = entry.Flags.Select((flag, index) => "not changed" == flag.Meaning ? 0L : 8L >> index).Sum();
                Assert.True(0 == (changed & ~allowed), $"{name} changes a flag that the help says it does not: {changed:X}");
                break;
            }
            int least = int.Parse(form.Cycles.Split(' ')[0]), most = form.Cycles.EndsWith("more", StringComparison.Ordinal) ? 4 : int.Parse(form.Cycles.Split(' ')[^1]);
            Assert.True(least <= cycles && most >= cycles, $"{name}: {cycles} cycles, not {form.Cycles}");
        }
        Assert.Equal("ADDS", reference.Closest("ADDSS"));
        Assert.Null(reference.Closest("LDAA"));
        Assert.NotNull(reference.Directive("data"));
        Assert.Equal(".hword", reference.Directive(".short")!.Name);
        Assert.Contains("LDM", reference.Tip("ldmia"));
    }

    [Fact(DisplayName = "uCSim RP2040: every directive the help names is one the assembler takes")]
    public void Directives()
    {
        var reference = new ArmProcessor().Reference;
        foreach (var item in reference.Directives)
        {
            string section = item.Key is ".space" or ".comm" or ".bss" ? " .bss\n" : item.Key is ".inst" or ".ltorg" or ".thumb_func" ? " .text\n" : " .data\n";
            string end = item.Key switch { ".macro" => " .endm\n", ".rept" => " .endr\n", ".if" => " .endif\n", _ => "" };
            var program = new ArmProcessor { ReadFile = _ => [] }.Assemble($" .equ limit, 12\n{section}{reference.Directive(item.Key)!.Syntax}\n{end}");
            Assert.True(program.Success, $"{item.Key}: {string.Join("; ", program.Messages.Select(message => message.Text))}");
        }
    }

    [Fact(DisplayName = "uCSim RP2040: the guide, the notes, and the sample are its own, with nothing of the other processors' and no board's name")]
    public void GuideIsItsOwn()
    {
        var processor = new ArmProcessor();
        var texts = processor.Reference.Guide.Where(topic => "Licenses" != topic.Title).Select(topic => topic.Title + topic.Text)
            .Append(processor.AboutText).Append(processor.VariablesNote).Append(processor.SampleProgram).Append(processor.Info.Summary)
            .Concat(processor.Peripherals.Select(peripheral => peripheral.Name + peripheral.Note));
        Assert.True(12 < processor.Reference.Guide.Count);
        Assert.DoesNotContain(texts, text => Regex.IsMatch(text, @"68HC11|Wookie|Motorola|RMB|FCB|\bSTOP\b|\$[0-9A-F]{2}|ATmega|AVR|SREG|ESP|\bLED\b|Raspberry Pi Pico|\u2014"));
        var sample = Loaded(processor.SampleProgram);
        Assert.Empty(sample.Program!.Messages);
        Assert.Equal(0, sample.Cycles);
        Assert.Equal(RunOutcome.Stopped, sample.Run(1000));
        Assert.Equal(67, Variable(sample, "sum"));
        Assert.True(sample.PinEdges(sample.ScopePins.ToList().IndexOf("GPIO15"), 0)[^1].Level);
    }

    [Fact(DisplayName = "uCSim RP2040: the peripherals list each register once, with the pins open; writing one acts as the program's write, a bit of GPIO_IN drives the pin, and reading one changes nothing")]
    public void Peripherals()
    {
        var processor = LoadedMain("""
                    ldr  r0, =IO_BANK0_BASE + 0x7C
                    movs r1, #5
                    str  r1, [r0]
                    ldr  r0, =SIO_BASE
                    ldr  r1, =1 << 15
                    str  r1, [r0, #SIO_GPIO_OE_SET_OFFSET]
            loop:   nop
                    b    loop
            """);
        Assert.Equal(["Pins (SIO)"], processor.Peripherals.Where(peripheral => peripheral.OpenAtFirst).Select(peripheral => peripheral.Name));
        var all = processor.Peripherals.SelectMany(peripheral => peripheral.Registers).ToList();
        Assert.Equal(all.Count, all.Select(register => register.Address).Distinct().Count());
        Assert.All(all, register => Assert.True(0 < register.Meaning.Length && 32 == register.Width, register.Name));
        Assert.All(all, register => Assert.Equal(register.Bits.Count, register.Bits.Select(bit => bit.Position).Distinct().Count()));
        int Read(string name) => processor.ReadPeripheral(IoRegister(processor, name));
        void Write(string name, int value) => processor.WritePeripheral(IoRegister(processor, name), value);
        processor.Run(8);
        Assert.Equal(1 << 15, Read("SIO_GPIO_OE"));
        Assert.Equal(5, Read("IO_BANK0_GPIO15_CTRL"));
        Write("SIO_GPIO_OUT", 1 << 15);
        processor.Run(4);
        Assert.Equal(1 << 15, Read("SIO_GPIO_IN") & 1 << 15);
        Write("SIO_GPIO_IN", Read("SIO_GPIO_IN") | 1 << 3); // GPIO3 held high from outside
        processor.Run(4);
        Assert.Equal(1 << 3, Read("SIO_GPIO_IN") & 1 << 3);
        Write("SIO_GPIO_IN", Read("SIO_GPIO_IN") & ~(1 << 3));
        processor.Run(4);
        Assert.Equal(0, Read("SIO_GPIO_IN") & 1 << 3);
        // SysTick's flag that it has reached 0 stays for the program to read.
        Write("M0PLUS_SYST_RVR", 10);
        Write("M0PLUS_SYST_CSR", 5);
        processor.Run(40);
        Assert.Equal(1 << 16, Read("M0PLUS_SYST_CSR") & 1 << 16);
        Assert.Equal(1 << 16, Read("M0PLUS_SYST_CSR") & 1 << 16);
        Assert.Equal(["CLKSOURCE", "TICKINT", "ENABLE"], IoRegister(processor, "M0PLUS_SYST_CSR").Bits.Select(bit => bit.Name).TakeLast(3));
        string then = Snapshot(processor);
        processor.Step();
        processor.StepBack();
        Assert.Equal(then, Snapshot(processor));
    }

    [Fact(DisplayName = "uCSim RP2040: GDB's protocol reaches the program: a breakpoint, a watchpoint on count, stepping back past the watchpoint, and a reset")]
    public void DebugTarget()
    {
        var processor = Loaded(Counter);
        var stub = new ArmGdbStub((IArmDebugTarget)processor.DebugTarget);
        stub.Attach();
        int increment = processor.Program!.Lines.First(line => line.Source.Contains("adds r1, #1")).Address!.Value;
        Assert.Equal("OK", stub.Handle($"Z0,{increment:x},2"));
        stub.Handle("c");
        Assert.Equal(RunOutcome.Halted, processor.Run(10_000));
        Assert.Equal(increment, processor.ProgramCounter);
        Assert.Equal("05000000", stub.Handle("m200000c0,4"));
        Assert.Equal("OK", stub.Handle($"z0,{increment:x},2"));
        Assert.Equal("OK", stub.Handle("Z2,200000c0,4"));
        for (int time = 0; 2 > time; ++time)
        {
            stub.TakeStopReply();
            stub.Handle("c");
            Assert.Equal(RunOutcome.Halted, processor.Run(10_000));
            Assert.Contains("watch:200000c0", stub.TakeStopReply());
            Assert.Equal("06000000", stub.Handle("m200000c0,4"));
            // The replay behind Step Back runs the watched write again without halting for it.
            if (0 == time) Assert.True(processor.StepBack());
        }
        Assert.Equal("OK", stub.Handle("qRcmd,7265736574"));
        Assert.Equal(processor.Program.StartAddress, processor.ProgramCounter);
        Assert.True(processor.Execution.Halted);
    }
}
