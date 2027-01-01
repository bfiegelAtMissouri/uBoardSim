// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text.RegularExpressions;
using UBoardSim.Core.Debugging;
using UBoardSim.RiscV;
using UBoardSim.Ucsim.Processors;

namespace UBoardSim.Tests;

/// <summary>The ESP32-C3 in uCSim, through <see cref="IProcessor"/>: assembling, stepping and stepping back, registers and
/// memory, the run-time checks, and the instruction reference.</summary>
public class UcsimRiscVTests
{
    /// <summary>Timer group 0's timer raises interrupt 3 every 80 cycles, whose routine counts.</summary>
    private const string Counter = """
        #include "soc/timer_group_reg.h"
        #include "soc/interrupt_core0_reg.h"
                .data
        count:  .word 5
        sum:    .word 0x12345678
        half:   .half 0x1234
                .text
                .global main
        main:   la   a0, table
                csrw mtvec, a0
                li   a0, INTERRUPT_CORE0_TG_T0_INT_MAP_REG
                li   a1, 3
                sw   a1, 0(a0)
                li   a0, INTERRUPT_CORE0_CPU_INT_PRI_3_REG
                li   a1, 5
                sw   a1, 0(a0)
                li   a0, INTERRUPT_CORE0_CPU_INT_ENABLE_REG
                li   a1, 1 << 3
                sw   a1, 0(a0)
                li   a0, TIMG_T0ALARMLO_REG(0)
                li   a1, 60             # counts of 2 APB cycles
                sw   a1, 0(a0)
                li   a0, TIMG_INT_ENA_TIMERS_REG(0)
                li   a1, 1
                sw   a1, 0(a0)
                li   a0, TIMG_T0CONFIG_REG(0)
                li   a1, TIMG_T0_EN | TIMG_T0_INCREASE | TIMG_T0_AUTORELOAD | TIMG_T0_ALARM_EN | (2 << TIMG_T0_DIVIDER_S)
                sw   a1, 0(a0)
                csrsi mstatus, 8
        loop:   lw   s0, count
                j    loop
                .balign 256
                .option push
                .option norvc
        table:  j    error
                j    error
                j    error
                j    tick
                .option pop
        error:  j    error
        tick:   addi sp, sp, -16
                sw   a0, 0(sp)
                sw   a1, 4(sp)
                la   a0, count
                lw   a1, 0(a0)
                addi a1, a1, 1
                sw   a1, 0(a0)
                li   a0, TIMG_INT_CLR_TIMERS_REG(0)
                li   a1, 1
                sw   a1, 0(a0)
                li   a0, TIMG_T0CONFIG_REG(0)
                lw   a1, 0(a0)
                ori  a1, a1, TIMG_T0_ALARM_EN
                sw   a1, 0(a0)
                lw   a0, 0(sp)
                lw   a1, 4(sp)
                addi sp, sp, 16
                mret
        """;

    private static RiscVProcessor Loaded(string source)
    {
        var processor = Assert.IsType<RiscVProcessor>(ProcessorCatalog.Create("rv32imc"));
        var program = processor.Assemble(source);
        Assert.True(program.Success, string.Join("; ", program.Messages.Select(message => $"{message.LineNumber}: {message.Text}")));
        processor.Load(program);
        return processor;
    }

    private static long Register(IProcessor processor, string name) =>
        processor.ReadRegister(processor.Registers.ToList().FindIndex(register => name == register.Name));

    private static PeripheralRegister IoRegister(IProcessor processor, string name) =>
        processor.Peripherals.SelectMany(peripheral => peripheral.Registers).First(register => name == register.Name);

    /// <summary>The registers, the time, the variables, the stack, and the timer's settings.</summary>
    private static string Snapshot(RiscVProcessor processor)
    {
        var data = processor.MemorySpaces[0];
        var bytes = Enumerable.Range(data.Start, 64).Concat(Enumerable.Range(data.Start + data.Size - 64, 64)).Select(address => (processor.Peek(address, out bool known), known));
        return string.Join(",", Enumerable.Range(0, processor.Registers.Count).Select(processor.ReadRegister)) + $"|{processor.Cycles}|{processor.InstructionCount}|" +
            string.Join(",", bytes) + $"|{processor.ReadPeripheral(IoRegister(processor, "TIMG_T0CONFIG"))}|{processor.ReadPeripheral(IoRegister(processor, "mstatus"))}";
    }

    [Fact(DisplayName = "uCSim ESP32-C3: a program starts at main with its variables in SRAM, sp at the end of SRAM, and interrupts off")]
    public void Starts()
    {
        var processor = Loaded(Counter);
        Assert.Equal(processor.Program!.StartAddress, processor.ProgramCounter);
        Assert.Equal(0x4200_0020, processor.ProgramCounter);
        Assert.Equal(0x3FCE_0000, processor.StackPointer);
        Assert.Empty(processor.StackContents());
        Assert.Equal([("count", 0x3FC8_0000, 4), ("sum", 0x3FC8_0004, 4), ("half", 0x3FC8_0008, 2)],
            processor.Program.Variables.Select(variable => (variable.Name, variable.Address, variable.Size)));
        Assert.Equal([5, 0x1234_5678, 0x1234], processor.Program.Variables.Select(processor.ReadVariable));
        Assert.Equal("AUIPC", processor.Next()!.Mnemonic); // the first half of LA
        Assert.Equal(["zero", "ra", "sp", "t6", "PC"], new[] { 0, 1, 2, 31, 32 }.Select(index => processor.Registers[index].Name));
        Assert.DoesNotContain(processor.Registers, register => RegisterRole.Flags == register.Role);
        Assert.Equal(0, processor.ReadPeripheral(IoRegister(processor, "mstatus")) & 8);
        Assert.Equal([8, 8, 8, 8, 8], processor.MemorySpaces.Select(space => space.AddressDigits));
    }

    [Fact(DisplayName = "uCSim ESP32-C3: every step back, through timer interrupts and changes made by hand, gives the state there was, cycles and timers included")]
    public void StepsBack()
    {
        var processor = Loaded(Counter);
        var states = new List<string>();
        for (int step = 0; 300 > step; ++step)
        {
            states.Add(Snapshot(processor));
            Assert.Equal(RunOutcome.Running, processor.Step());
        }
        Assert.True(5 < processor.ReadVariable(processor.Program!.Variables[0]));
        for (int step = 299; 240 <= step; --step)
        {
            Assert.True(processor.StepBack());
            Assert.Equal(states[step], Snapshot(processor));
        }
        for (int step = 240; 299 >= step; ++step)
        {
            Assert.Equal(states[step], Snapshot(processor));
            processor.Step();
        }
        // A change by hand starts the history again, and is there after a step and a step back.
        processor.WriteVariable(processor.Program.Variables[1], unchecked((int)0x8765_4321));
        Assert.False(processor.CanStepBack);
        string changed = Snapshot(processor);
        processor.Step();
        Assert.True(processor.StepBack());
        Assert.Equal(changed, Snapshot(processor));
        Assert.Equal(0x8765_4321, (uint)processor.ReadVariable(processor.Program.Variables[1]));
    }

    [Fact(DisplayName = "uCSim ESP32-C3: a run without looking at the peripherals and one that looks after each step give the same result")]
    public void LookingChangesNothing()
    {
        var watched = Loaded(Counter);
        var alone = Loaded(Counter);
        for (int step = 0; 3000 > step; ++step)
        {
            Snapshot(watched);
            watched.Step();
        }
        alone.Run(3000);
        Assert.Equal(Snapshot(alone), Snapshot(watched));
    }

    [Fact(DisplayName = "uCSim ESP32-C3: a saved state comes back, in another processor too")]
    public void SavedState()
    {
        var processor = Loaded(Counter);
        processor.Run(300);
        var state = processor.SaveState();
        string then = Snapshot(processor);
        processor.Run(500);
        processor.RestoreState(state);
        Assert.Equal(then, Snapshot(processor));
        var other = new RiscVProcessor();
        other.RestoreState(state);
        Assert.Equal(then, Snapshot(other));
        Assert.Throws<ArgumentException>(() => processor.RestoreState(new Hc11Processor().SaveState()));
    }

    [Theory(DisplayName = "uCSim ESP32-C3: a program stops with a message at what a chip does without one, or restarts at")]
    [InlineData(" li a0, 0x3FC90000\n lw a1, 0(a0)\n", "Reading from uninitialized memory at 0x3FC90000")]
    [InlineData(" addi sp, sp, -16\n lw a1, 12(sp)\n", "Reading from uninitialized memory at 0x3FCDFFFC: nothing has been stored in this place of the stack")]
    [InlineData(" nop\n", "The program ran past its end, to 0x42000022")]
    [InlineData(" li a0, 0x42001000\n jr a0\n", "The program went to 0x42001000, where it has no instructions")]
    [InlineData(" addi sp, sp, -16\n sw ra, 12(sp)\n jal main\n", "Stack overflow: the stack has grown out of SRAM, to 0x3FC7FFFC")]
    [InlineData(" lw a0, 0(sp)\n", "Stack underflow: the instruction reached 0x3FCE0000")]
    [InlineData(" li a0, 0\n lw a1, 0(a0)\n", "There is nothing to read at 0x00000000")]
    [InlineData(" li a0, 0\n sw a1, 4(a0)\n", "There is nothing to write to at 0x00000004")]
    [InlineData(" la a0, main\n sw a1, 0(a0)\n", "The program cannot write to 0x42000020, which is in flash")]
    [InlineData(" unimp\n", "The ESP32-C3's core does not have the instruction at 0x42000020")]
    [InlineData(" ebreak\n", "EBREAK at 0x42000020")]
    [InlineData(" ecall\n", "ECALL at 0x42000020")]
    [InlineData(" li a0, LEDC_CONF_REG\n sw a1, 0(a0)\n", "The peripheral at 0x600190D0 (LEDC_CONF_REG) has no clock: set SYSTEM_LEDC_CLK_EN")]
    [InlineData(" li a0, GPIO_OUT_REG\n sb a1, 0(a0)\n", "SB does nothing at 0x60004004 (GPIO_OUT_REG)")]
    public void Errors(string source, string message)
    {
        var processor = Loaded("#include \"soc/gpio_reg.h\"\n#include \"soc/ledc_reg.h\"\n.global main\nmain:\n" + source);
        Assert.Equal(RunOutcome.Error, processor.Run(100_000));
        Assert.StartsWith(message, processor.LastError);
        Assert.Equal(RunOutcome.Error, processor.Step());
        Assert.True(processor.StepBack());
        Assert.Null(processor.LastError);
    }

    [Fact(DisplayName = "uCSim ESP32-C3: a stack that grows into the variables, and an interrupt without a table, stop with a message")]
    public void StackAndTable()
    {
        var processor = Loaded(".bss\nx: .space 4\n.text\n.global main\nmain: la sp, x\n addi sp, sp, 4\n addi sp, sp, -4\n sw ra, 0(sp)\n");
        Assert.Equal(RunOutcome.Error, processor.Run(100));
        Assert.Equal("Stack overflow: the stack has grown down into the variables, at 0x3FC80000 (x). Line 8: sw ra, 0(sp)", processor.LastError);
        processor = Loaded(Counter.Replace("csrw mtvec, a0", "nop"));
        Assert.Equal(RunOutcome.Error, processor.Run(100_000));
        Assert.Equal("Interrupt 3 came, but the program has not set mtvec to its table of traps", processor.LastError);
    }

    [Fact(DisplayName = "uCSim ESP32-C3: a trap goes to the program's own routine once it has set mtvec")]
    public void OwnTraps()
    {
        var processor = Loaded("""
                    .global main
            main:   la   a0, traps
                    csrw mtvec, a0
                    li   a0, 0
                    lw   a1, 8(a0)
                    li   s1, 7
                    ret
                    .balign 256
            traps:  csrr s0, mcause
                    csrr s2, mtval
                    csrr t0, mepc
                    addi t0, t0, 2          # past the load, of 16 bits
                    csrw mepc, t0
                    mret
            """);
        while (!processor.ExplainLastStepText().Contains("trap (")) Assert.Equal(RunOutcome.Running, processor.Step());
        Assert.Contains("It caused a trap (mcause 5): PC goes to 0x42000100", processor.ExplainLastStepText());
        Assert.Equal(RunOutcome.Stopped, processor.Run(100));
        Assert.Equal((5, 8, 7), (Register(processor, "s0"), Register(processor, "s2"), Register(processor, "s1")));
    }

    [Fact(DisplayName = "uCSim ESP32-C3: a program ends when main returns, at a WFI nothing ends, and at a loop with interrupts off, and not at one with them on")]
    public void Ends()
    {
        var returns = Loaded(".global app_main\napp_main: ret\n");
        Assert.Equal(RunOutcome.Stopped, returns.Run(100));
        Assert.Equal(RunOutcome.Stopped, returns.Step());
        Assert.Equal(1, returns.InstructionCount);
        Assert.Equal(RunOutcome.Stopped, Loaded("loop: j loop\n").Run(100));
        Assert.Equal(RunOutcome.Stopped, Loaded("loop: wfi\n j loop\n").Run(100_000));
        Assert.Equal(RunOutcome.Running, Loaded(Counter.Replace("lw   s0, count", "wfi")).Run(20_000));
        Assert.Equal(RunOutcome.Running, Loaded("""
            #include "soc/interrupt_core0_reg.h"
             li a0, INTERRUPT_CORE0_CPU_INT_ENABLE_REG
             li a1, 2
             sw a1, 0(a0)
             csrsi mstatus, 8
            loop: j loop
            """).Run(100));
    }

    [Fact(DisplayName = "uCSim ESP32-C3: WFI passes the time to the next interrupt: a timer of 1 ms wakes it 100 times in 100 ms")]
    public void Waits()
    {
        var processor = Loaded(Counter.Replace("lw   s0, count", "wfi").Replace("li   a1, 60 ", "li   a1, 40000 "));
        while (105 > processor.ReadVariable(processor.Program!.Variables[0])) Assert.Equal(RunOutcome.Running, processor.Run(10));
        Assert.InRange(processor.Cycles, 100 * 160_000, 100 * 160_000 + 100_000);
        Assert.True(50_000 > processor.InstructionCount);
    }

    [Fact(DisplayName = "uCSim ESP32-C3: a watchdog the program turns on resets the chip, and the program starts again with .data's values")]
    public void WatchdogResets()
    {
        var processor = Loaded("""
            #include "soc/timer_group_reg.h"
                    .data
            value:  .word 1
                    .text
                    .global main
            main:   lw   s0, value
                    li   s1, 2
                    sw   s1, value, t0
                    lw   t1, 0x7F8(gp)
                    addi t1, t1, 1
                    sw   t1, 0x7F8(gp)
                    li   a0, TIMG_WDTWPROTECT_REG(0)
                    li   a1, 0x50D83AA1
                    sw   a1, 0(a0)
                    li   a0, TIMG_WDTCONFIG2_REG(0)
                    li   a1, 1000
                    sw   a1, 0(a0)
                    li   a0, TIMG_WDTCONFIG0_REG(0)
                    li   a1, TIMG_WDT_EN | (3 << TIMG_WDT_STG0_S)
                    sw   a1, 0(a0)
            done:   j    done
            """);
        processor.WriteVariable(new WatchVariable("starts", 0x3FC8_0FF8, 4, ""), 0);
        for (int i = 0; 1000 > i && 3 > processor.ReadVariable(new WatchVariable("starts", 0x3FC8_0FF8, 4, "")); ++i) Assert.Equal(RunOutcome.Running, processor.Run(1000));
        Assert.Equal(3, processor.ReadVariable(new WatchVariable("starts", 0x3FC8_0FF8, 4, "")));
        Assert.Equal(1, Register(processor, "s0"));
    }

    [Fact(DisplayName = "uCSim ESP32-C3: breakpoints, register breakpoints on 32 bits, a debugger's halt, and GPIO9 held low by its button")]
    public void Stops()
    {
        var processor = Loaded(Counter);
        int increment = processor.Program!.Lines.First(line => line.Source.Contains("addi a1, a1, 1")).Address!.Value;
        processor.Breakpoints.Add(increment);
        Assert.Equal(RunOutcome.Breakpoint, processor.Run(10_000));
        Assert.Equal(6, Register(processor, "a1"));
        Assert.Equal(increment, processor.LastInstructionAddress);
        processor.Breakpoints.Clear();
        processor.DataBreakpoint = new DataBreak("s0", false, BreakCondition.Equal, 9);
        Assert.Equal(RunOutcome.DataBreakpoint, processor.Run(10_000));
        processor.DataBreakpoint = new DataBreak("a1", false, BreakCondition.Greater, unchecked((int)0xE000_0000));
        Assert.Equal(RunOutcome.DataBreakpoint, processor.Run(10_000));
        Assert.True(0xE000_0000 < Register(processor, "a1"));
        processor.DataBreakpoint = null;
        processor.Execution.Attached = true;
        processor.Execution.AddBreakpoint((uint)increment);
        Assert.Equal(RunOutcome.Halted, processor.Run(10_000));
        Assert.Equal(increment, processor.ProgramCounter);

        var button = Loaded("""
            #include "soc/gpio_reg.h"
            loop:   li   a0, GPIO_IN_REG
                    lw   a1, 0(a0)
                    srli a1, a1, 9
                    andi a2, a1, 1
                    j    loop
            """);
        Assert.Equal(["GPIO9"], button.InterruptLines);
        button.Run(50);
        Assert.Equal(1, Register(button, "a2"));
        button.SetInterruptLine("GPIO9", true);
        button.Run(50);
        Assert.Equal(0, Register(button, "a2"));
        string then = Snapshot(button);
        button.Step();
        button.StepBack();
        Assert.Equal(then, Snapshot(button));
        button.SetInterruptLine("GPIO9", false);
        button.Run(50);
        Assert.Equal(1, Register(button, "a2"));
    }

    [Fact(DisplayName = "uCSim ESP32-C3: a step's explanation gives the operation, the registers and memory it changed, whether a branch was taken, and the parts of a pseudo-instruction")]
    public void Explains()
    {
        var processor = Loaded("""
             .data
            x: .word 1
             .text
            start: li a0, -5
             la a1, x
             sw a0, 0(a1)
             lbu a2, 1(a1)
             bltz a0, on
             nop
            on: bgtz a0, start
             csrsi mstatus, 8
             addi sp, sp, -4
             sw a0, 0(sp)
             ret
            """);
        string Next()
        {
            processor.Step();
            return processor.ExplainLastOperation();
        }
        Assert.Equal("LI: Load immediate. rd ← imm. a0 was 0x00000000, now 0xFFFFFFFB (-5).", Next());
        Assert.StartsWith("AUIPC (a part of LA): Add upper immediate to PC. rd ← PC + imm × 4096. a1 was", Next());
        Assert.StartsWith("ADDI (a part of LA): Add immediate. rd ← rs1 + imm. a1 was", Next());
        Assert.Equal("SW: Store word. (rs1 + imm) ← rs2, 4 bytes. Wrote 0xFFFFFFFB to 0x3FC80000 (x).", Next());
        Assert.Equal("LBU: Load byte, unsigned. rd ← (rs1 + imm), 1 byte. a2 was 0x00000000, now 0x000000FF (255). Read 0xFF from 0x3FC80001 (x+1).", Next());
        Assert.Matches("^BLTZ: Branch if less than zero. if rs1 < 0, PC ← target. The condition was true: it branches to 0x[0-9A-F]{8}.$", Next());
        Assert.EndsWith("The condition was false: no branch.", Next());
        Assert.EndsWith("mstatus is now 0x00000008.", Next());
        Assert.EndsWith("sp was 0x3FCE0000, now 0x3FCDFFFC (1070465020).", Next());
        Assert.EndsWith("Wrote 0xFFFFFFFB to 0x3FCDFFFC (the stack).", Next());
        Assert.Equal([new StackSlot(0, 0x3FCD_FFFC, -5, "", 4)], processor.StackContents());
        Assert.EndsWith("PC goes to 0x42000000.", Next());

        var interrupted = Loaded(Counter);
        while (!interrupted.ExplainLastStepText().StartsWith("Interrupt", StringComparison.Ordinal)) interrupted.Step();
        Assert.StartsWith("Interrupt 3 came. PC goes to 0x4200010C, its place in mtvec's table", interrupted.ExplainLastStepText());
    }

    [Fact(DisplayName = "uCSim ESP32-C3: the source's parts, for coloring, with the message on the part it is about")]
    public void SourceParts()
    {
        var program = new RiscVProcessor().Assemble("""
            #include "soc/gpio_reg.h"
            # a comment
            loop: LI a0, ';' # comment
             movv a1, a2
             /* two
             lines */ nop
            x = 5
             .byte 1 // end
             addi a0, a0, 5000
             li a0, 1; li a1, 2 # both
            """);
        string Kinds(int line) => string.Join(" ", program.Line(line)!.Fields.Select(field => field.Kind));
        Assert.Equal(["Directive Operand", "CommentLine", "Label Instruction Operand Comment", "Unknown Operand", "CommentLine", "Comment Instruction",
            "Directive Operand", "Directive Operand Comment", "Instruction Operand", "Instruction Operand Instruction Operand Comment"], Enumerable.Range(1, 10).Select(Kinds));
        Assert.Equal(("loop", "LI", "a0, ';'"), (program.Line(3)!.Label, program.Line(3)!.Instruction, program.Line(3)!.OperandText));
        Assert.NotNull(program.Line(4)!.Fields[0].Problem);
        Assert.NotNull(program.Line(9)!.Fields[1].Problem);
    }

    [Fact(DisplayName = "uCSim ESP32-C3: the help has every instruction the assembler takes, with an example it assembles, and cycles that are what the simulator does")]
    public void Help()
    {
        var reference = new RiscVProcessor().Reference;
        var names = reference.Instructions.Select(item => item.Key).ToHashSet();
        string golden = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "RiscVGolden", "Assembler", "instructions.S"));
        var used = Regex.Matches(golden, @"^\s*(?:\w+:\s*)?([a-z][a-z0-9.]*)(?=\s|$)", RegexOptions.Multiline).Select(match => match.Groups[1].Value).Distinct().ToArray();
        Assert.True(80 < used.Length);
        Assert.All(used, name => Assert.NotNull(reference.Instruction(name)));
        foreach (string name in names)
        {
            var entry = reference.Instruction(name)!;
            var form = entry.Forms[0];
            Assert.True(0 < form.Opcode.Length, $"{name}: {form.Example} does not assemble");
            Assert.Empty(entry.Flags);
            // The second time around a loop the code is in the cache: the cycles are the instruction's own.
            if (name is "ECALL" or "EBREAK" or "UNIMP" or "WFI" or "MRET" or "RET" or "JR" or "JALR" || form.Example.Contains("mtvec")) continue;
            string label = form.Example.Split(' ', ',')[^1];
            bool jumps = name.StartsWith('B') || name is "J" or "JAL" or "CALL" or "TAIL";
            var processor = Loaded($$"""
                 .data
                {{(jumps ? "unused" : "count")}}: .space 16
                 .text
                 li s1, 2
                again: la a1, {{(jumps ? "unused" : "count")}}
                 .balign 4
                first: {{form.Example}}
                {{(jumps ? label + ":" : "")}}
                 .balign 4
                last: nop
                 addi s1, s1, -1
                 bnez s1, again
                """);
            processor.CheckMistakes = false; // the examples' registers have no values
            var symbols = processor.Program!.Symbols;
            int before = 0;
            long started = 0, cycles = 0;
            while (RunOutcome.Running == processor.Step())
            {
                if (symbols["first"] == processor.ProgramCounter) started = processor.Cycles;
                if (symbols["last"] == processor.ProgramCounter && 2 == ++before) cycles = processor.Cycles - started;
            }
            int least = int.Parse(entry.Forms[0].Cycles.Split(' ')[0]), most = int.Parse(entry.Forms[0].Cycles.Split(' ')[^1]);
            // .balign can put a 1-cycle NOP after the instruction, and LI and MULH can wait for a load before them.
            Assert.True(least <= cycles && most + 1 >= cycles, $"{name}: {cycles} cycles, not {entry.Forms[0].Cycles}");
        }
        Assert.Equal("ADDI", reference.Closest("ADDII"));
        Assert.Null(reference.Closest("LDAA"));
        Assert.NotNull(reference.Directive("data"));
        Assert.Equal(".half", reference.Directive(".short")!.Name);
        Assert.Contains("ADDI", reference.Tip("c.addi"));
    }

    [Fact(DisplayName = "uCSim ESP32-C3: every directive the help names is one the assembler takes")]
    public void Directives()
    {
        var reference = new RiscVProcessor().Reference;
        foreach (var item in reference.Directives)
        {
            string end = item.Key switch { ".macro" => " .endm\n", ".rept" => " .endr\n", ".if" => " .endif\n", _ => "" };
            var program = new RiscVProcessor { ReadFile = _ => [] }.Assemble($" .equ limit, 12\n{(item.Key switch { ".space" or ".comm" or ".bss" => " .bss\n", ".insn" => " .text\n", _ => " .data\n" })}{reference.Directive(item.Key)!.Syntax}\n{end}");
            Assert.True(program.Success, $"{item.Key}: {string.Join("; ", program.Messages.Select(message => message.Text))}");
        }
    }

    [Fact(DisplayName = "uCSim ESP32-C3: the guide, the notes, and the sample are its own, with nothing of the other processors' and no board's name")]
    public void GuideIsItsOwn()
    {
        var processor = new RiscVProcessor();
        var texts = processor.Reference.Guide.Where(topic => "Licenses" != topic.Title).Select(topic => topic.Title + topic.Text)
            .Append(processor.AboutText).Append(processor.VariablesNote).Append(processor.SampleProgram).Append(processor.Info.Summary)
            .Concat(processor.Peripherals.Select(peripheral => peripheral.Name + peripheral.Note));
        Assert.DoesNotContain(texts, text => Regex.IsMatch(text, @"68HC11|Wookie|Motorola|RMB|FCB|\bSTOP\b|\$[0-9A-F]{2}|ATmega|AVR|SREG|XIAO|Seeed|\u2014"));
        var sample = Loaded(processor.SampleProgram);
        Assert.Empty(sample.Program!.Messages);
        Assert.Equal(0, sample.Cycles);
        Assert.Equal(RunOutcome.Stopped, sample.Run(1000));
        Assert.Equal(67, sample.ReadVariable(sample.Program.Variables.Single(variable => "sum" == variable.Name)));
        Assert.True(sample.PinEdges(sample.ScopePins.ToList().IndexOf("GPIO10"), 0)[^1].Level);
    }

    [Fact(DisplayName = "uCSim ESP32-C3: the peripherals list each register once, with the pins open; writing one acts as the program's write, a bit of GPIO_IN drives the pin, and reading one changes nothing")]
    public void Peripherals()
    {
        var processor = Loaded("""
            #include "soc/gpio_reg.h"
             li a0, GPIO_ENABLE_W1TS_REG
             li a1, 1 << 10
             sw a1, 0(a0)
            loop: nop
             j loop
            """);
        Assert.Equal(["Pins (GPIO)"], processor.Peripherals.Where(peripheral => peripheral.OpenAtFirst).Select(peripheral => peripheral.Name));
        var all = processor.Peripherals.SelectMany(peripheral => peripheral.Registers).ToList();
        Assert.Equal(all.Count, all.Select(register => register.Address).Distinct().Count());
        Assert.All(all, register => Assert.True(0 < register.Meaning.Length && 32 == register.Width, register.Name));
        Assert.All(all, register => Assert.Equal(register.Bits.Count, register.Bits.Select(bit => bit.Position).Distinct().Count()));
        int Read(string name) => processor.ReadPeripheral(IoRegister(processor, name));
        void Write(string name, int value) => processor.WritePeripheral(IoRegister(processor, name), value);
        processor.Run(4);
        Assert.Equal(1 << 10, Read("GPIO_ENABLE"));
        Write("GPIO_OUT", 1 << 10);
        Assert.Equal(1 << 10, Read("GPIO_IN") & 1 << 10);
        Write("GPIO_IN", Read("GPIO_IN") | 1 << 3); // GPIO3 held high from outside
        processor.Run(4);
        Assert.Equal(1 << 3, Read("GPIO_IN") & 1 << 3);
        Write("GPIO_IN", Read("GPIO_IN") & ~(1 << 3));
        Assert.Equal(0, Read("GPIO_IN") & 1 << 3);
        // The system timer, latched from the panel, reads the same until it is latched again.
        Write("SYSTIMER_UNIT0_OP", 1 << 30);
        int count = Read("SYSTIMER_UNIT0_VALUE_LO");
        Assert.Equal(count, Read("SYSTIMER_UNIT0_VALUE_LO"));
        processor.Run(2000);
        Write("SYSTIMER_UNIT0_OP", 1 << 30);
        Assert.True(count < Read("SYSTIMER_UNIT0_VALUE_LO"));
        Write("mscratch", 0x1234);
        Assert.Equal(0x1234, Read("mscratch"));
        Assert.Equal(["MPP1", "MPP0", "MPIE", "MIE"], IoRegister(processor, "mstatus").Bits.Select(bit => bit.Name));
        string then = Snapshot(processor);
        processor.Step();
        processor.StepBack();
        Assert.Equal(then, Snapshot(processor));
    }

    [Fact(DisplayName = "uCSim ESP32-C3: GDB's protocol reaches the program: a breakpoint, a watchpoint on count, stepping back past the watchpoint, and a reset")]
    public void DebugTarget()
    {
        var processor = Loaded(Counter);
        var stub = new RiscVGdbStub((IRiscVDebugTarget)processor.DebugTarget, RiscVGdbStub.Esp32C3CsrNames);
        stub.Attach();
        int increment = processor.Program!.Lines.First(line => line.Source.Contains("addi a1, a1, 1")).Address!.Value;
        Assert.Equal("OK", stub.Handle($"Z0,{increment:x},2"));
        stub.Handle("c");
        Assert.Equal(RunOutcome.Halted, processor.Run(10_000));
        Assert.Equal(increment, processor.ProgramCounter);
        Assert.Equal("05000000", stub.Handle("m3fc80000,4"));
        Assert.Equal("OK", stub.Handle($"z0,{increment:x},2"));
        Assert.Equal("OK", stub.Handle("Z2,3fc80000,4"));
        for (int time = 0; 2 > time; ++time)
        {
            stub.TakeStopReply();
            stub.Handle("c");
            Assert.Equal(RunOutcome.Halted, processor.Run(10_000));
            Assert.Contains("watch:3fc80000", stub.TakeStopReply());
            Assert.Equal("06000000", stub.Handle("m3fc80000,4"));
            // The replay behind Step Back runs the watched write again without halting for it.
            if (0 == time) Assert.True(processor.StepBack());
        }
        Assert.Equal("OK", stub.Handle("qRcmd,7265736574"));
        Assert.Equal(processor.Program.StartAddress, processor.ProgramCounter);
        Assert.True(processor.Execution.Halted);
    }
}
