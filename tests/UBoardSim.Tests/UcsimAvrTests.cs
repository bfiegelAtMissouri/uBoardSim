// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;
using UBoardSim.Ucsim.Processors;

namespace UBoardSim.Tests;

/// <summary>The ATmega328P in uCSim, through <see cref="IProcessor"/>: assembling, stepping and stepping back, registers and
/// memory, the run-time checks, and the instruction reference.</summary>
public class UcsimAvrTests
{
    private const string Counter = """
        #include <avr/io.h>
                .global __do_copy_data
                .data
        count:  .byte 5
        sum:    .word 0x1234
                .text
                .global main
        main:   ldi  r16, _BV(CS00)     ; timer 0 counts every cycle
                out  _SFR_IO_ADDR(TCCR0B), r16
                ldi  r16, _BV(TOIE0)
                sts  TIMSK0, r16
                sei
        loop:   lds  r20, count
                rjmp loop
                .global TIMER0_OVF_vect
        TIMER0_OVF_vect:
                push r24
                lds  r24, count
                inc  r24
                sts  count, r24
                pop  r24
                reti
        """;

    private static AvrProcessor Loaded(string source)
    {
        var processor = Assert.IsType<AvrProcessor>(ProcessorCatalog.Create("avr"));
        var program = processor.Assemble(source);
        Assert.True(program.Success, string.Join("; ", program.Messages.Select(message => $"{message.LineNumber}: {message.Text}")));
        processor.Load(program);
        return processor;
    }

    private static string Snapshot(AvrProcessor processor) =>
        string.Join(",", Enumerable.Range(0, processor.Registers.Count).Select(processor.ReadRegister)) + $"|{processor.Cycles}|{processor.InstructionCount}|" +
        Convert.ToHexString(Enumerable.Range(0, processor.MemorySpaces[0].Size).Select(address => processor.Peek(address, out _)).ToArray());

    [Fact(DisplayName = "uCSim ATmega328P: a program starts at main with its variables in SRAM and SP at the end, less main's return address")]
    public void Starts()
    {
        var processor = Loaded(Counter);
        Assert.Equal(processor.Program!.StartAddress, processor.ProgramCounter);
        Assert.Equal(0x08FD, processor.StackPointer);
        Assert.Equal(["count", "sum"], processor.Program.Variables.Select(variable => variable.Name));
        Assert.Equal([5, 0x1234], processor.Program.Variables.Select(processor.ReadVariable));
        Assert.Equal("LDI", processor.Next()!.Mnemonic);
        Assert.Equal(["R0", "R31", "X", "SP", "PC", "SREG"],
            new[] { 0, 31, 32, 35, 36, 37 }.Select(index => processor.Registers[index].Name));
        Assert.Equal(2, processor.StackContents().Count);
    }

    [Fact(DisplayName = "uCSim ATmega328P: every step back, through timer interrupts and changes made by hand, gives the state there was, cycles and timers included")]
    public void StepsBack()
    {
        var processor = Loaded(Counter);
        var states = new List<string>();
        for (int step = 0; 400 > step; ++step)
        {
            states.Add(Snapshot(processor));
            Assert.Equal(RunOutcome.Running, processor.Step());
        }
        Assert.True(5 < processor.ReadVariable(processor.Program!.Variables[0]));
        for (int step = 399; 340 <= step; --step)
        {
            Assert.True(processor.StepBack());
            Assert.Equal(states[step], Snapshot(processor));
        }
        // Forward again, it goes the same way.
        for (int step = 340; 399 >= step; ++step)
        {
            Assert.Equal(states[step], Snapshot(processor));
            processor.Step();
        }
        // A change by hand starts the history again, and is there after a step and a step back.
        processor.WriteVariable(processor.Program.Variables[1], 0x4321);
        Assert.False(processor.CanStepBack);
        string changed = Snapshot(processor);
        processor.Step();
        Assert.True(processor.StepBack());
        Assert.Equal(changed, Snapshot(processor));
        Assert.Equal(0x4321, processor.ReadVariable(processor.Program.Variables[1]));
    }

    [Fact(DisplayName = "uCSim ATmega328P: a saved state comes back, in another processor too")]
    public void SavedState()
    {
        var processor = Loaded(Counter);
        processor.Run(300);
        var state = processor.SaveState();
        string then = Snapshot(processor);
        processor.Run(500);
        processor.RestoreState(state);
        Assert.Equal(then, Snapshot(processor));
        var other = new AvrProcessor();
        other.RestoreState(state);
        Assert.Equal(then, Snapshot(other));
        Assert.Throws<ArgumentException>(() => processor.RestoreState(new Hc11Processor().SaveState()));
    }

    [Theory(DisplayName = "uCSim ATmega328P: a program stops with a message at what a chip does without one")]
    [InlineData(".section .bss\nx: .space 1\n.text\n.global main\nmain: lds r16, x\n", "Reading from uninitialized memory at 0x0100 (x)")]
    [InlineData(".global main\nmain: nop\n jmp 0x7000\n", "The program ran past its end, to 0x7000")]
    [InlineData(".global main\nmain: rcall main\n", "Stack overflow: the stack has grown out of SRAM, into the registers at 0x00FF")]
    [InlineData(".section .bss\nx: .space 2000\n.text\n.global main\nmain: push r16\n rjmp main\n", "Stack overflow: the stack has grown down into the variables, at 0x08CF (x+1999)")]
    [InlineData(".global main\nmain: pop r16\n pop r16\n pop r16\n", "Stack underflow: the instruction took 0x0900")]
    public void Errors(string source, string message)
    {
        var processor = Loaded("#include <avr/io.h>\n" + source);
        Assert.Equal(RunOutcome.Error, processor.Run(5000));
        Assert.StartsWith(message, processor.LastError);
        Assert.Equal(RunOutcome.Error, processor.Step());
        if (processor.CanStepBack)
        {
            processor.StepBack();
            Assert.Null(processor.LastError);
        }
    }

    [Fact(DisplayName = "uCSim ATmega328P: a program ends when main returns, at a sleep nothing ends, and at a loop with interrupts off, and not at one with them on")]
    public void Ends()
    {
        var returns = Loaded("#include <avr/io.h>\n.global main\nmain: ret\n");
        Assert.Equal(RunOutcome.Stopped, returns.Run(100));
        Assert.Equal(RunOutcome.Stopped, returns.Step());
        Assert.Equal(RunOutcome.Stopped, Loaded("loop: rjmp loop\n").Run(100));
        Assert.Equal(RunOutcome.Stopped, Loaded("ldi r16, 1\nout 0x33, r16\nsleep\nloop: rjmp loop\n").Run(100_000));
        Assert.Equal(RunOutcome.Running, Loaded("sei\nloop: rjmp loop\n").Run(100));
    }

    [Fact(DisplayName = "uCSim ATmega328P: breakpoints, a register breakpoint, a debugger's halt, and INT0 held low by its button")]
    public void Stops()
    {
        var processor = Loaded(Counter);
        int increment = processor.Program!.Lines.First(line => "INC" == line.Instruction).Address!.Value;
        processor.Breakpoints.Add(increment);
        Assert.Equal(RunOutcome.Breakpoint, processor.Run(10_000));
        Assert.Equal(6, processor.ReadRegister(24));
        Assert.Equal(increment, processor.LastInstructionAddress);
        processor.Breakpoints.Clear();
        processor.DataBreakpoint = new DataBreak("R20", false, BreakCondition.Equal, 9);
        Assert.Equal(RunOutcome.DataBreakpoint, processor.Run(10_000));
        Assert.Equal(9, processor.ReadRegister(20));
        processor.DataBreakpoint = null;
        processor.Execution.Attached = true;
        processor.Execution.AddBreakpoint((uint)increment);
        Assert.Equal(RunOutcome.Halted, processor.Run(10_000));
        Assert.Equal(increment, processor.ProgramCounter);

        var button = Loaded("""
            #include <avr/io.h>
                    .global main
            main:   sbi _SFR_IO_ADDR(EIMSK), INT0
                    sbi _SFR_IO_ADDR(PORTD), PORTD2
                    ldi r17, 0
                    sei
            loop:   rjmp loop
                    .global INT0_vect
            INT0_vect: inc r17
                    reti
            """);
        button.SetInterruptLine("INT0", false);
        button.Run(200);
        Assert.Equal(0, button.ReadRegister(17));
        button.SetInterruptLine("INT0", true);
        button.Run(50);
        Assert.NotEqual(0, button.ReadRegister(17));
        string then = Snapshot(button);
        button.Step();
        button.StepBack();
        Assert.Equal(then, Snapshot(button));
    }

    [Fact(DisplayName = "uCSim ATmega328P: a step's explanation gives the operation, the registers, memory, and flags it changed, and whether a branch was taken")]
    public void Explains()
    {
        var processor = Loaded("#include <avr/io.h>\n.data\nx: .byte 1\n.text\nstart: ldi r16, 200\n ldi r17, 100\n add r16, r17\n sts x, r16\n brcs start\n lsl r16\n");
        string Next()
        {
            processor.Step();
            return processor.ExplainLastStep()!.Text;
        }
        Next();
        Next();
        Assert.Equal("ADD: Add without carry. Rd ← Rd + Rr. r16 was 0xC8, now 0x2C (44). Flags: C is now 1.", Next());
        Assert.Equal("STS: Store direct to data space. (k) ← Rr. Wrote 0x2C to 0x0100 (x).", Next());
        Assert.Equal("BRCS: Branch if carry set. if C = 1, PC ← k. The condition was true: it branches to 0x0000.", Next());
    }

    [Fact(DisplayName = "uCSim ATmega328P: the source's parts, for coloring, with the message on the part it is about")]
    public void SourceParts()
    {
        var program = new AvrProcessor().Assemble("""
            #include <avr/io.h>
            # a comment
            loop: LDI r16, ';' ; comment
             movv r1, r2
             /* two
             lines */ nop
            x = 5
             .byte 1 // end
             ldi r1, 5
            """);
        string Kinds(int line) => string.Join(" ", program.Line(line)!.Fields.Select(field => field.Kind));
        Assert.Equal(["Directive Operand", "CommentLine", "Label Instruction Operand Comment", "Unknown Operand", "CommentLine", "Comment Instruction",
            "Directive Operand", "Directive Operand Comment", "Instruction Operand"], Enumerable.Range(1, 9).Select(Kinds));
        Assert.Equal(("loop", "LDI", "r16, ';'"), (program.Line(3)!.Label, program.Line(3)!.Instruction, program.Line(3)!.OperandText));
        Assert.NotNull(program.Line(4)!.Fields[0].Problem);
        Assert.NotNull(program.Line(9)!.Fields[1].Problem);
    }

    [Fact(DisplayName = "uCSim ATmega328P: the help has every instruction the assembler takes for the chip, with an example it assembles, and flags and cycles that are what the simulator does")]
    public void Help()
    {
        var reference = new AvrProcessor().Reference;
        Assert.Equal(["EICALL", "EIJMP", "ELPM"], AvrInstructionHelpMissing());
        foreach (var item in reference.Instructions)
        {
            var entry = reference.Instruction(item.Key)!;
            Assert.True(0 < entry.Forms[0].Opcode.Length, $"{item.Key}: {entry.Forms[0].Example} does not assemble");
            Assert.Equal(8, entry.Flags.Count);
        }
        Assert.Equal("LDI", reference.Closest("LDII"));
        Assert.Null(reference.Closest("LDAA"));
        Assert.NotNull(reference.Directive("data"));
        // Each instruction with register operands: a flag the help says stays does, and one it says is 0 or 1 is.
        foreach (var (name, doc) in AvrInstructionHelp.Docs.Where(doc => doc.Value.Example.StartsWith(doc.Key.ToLowerInvariant() + " r", StringComparison.Ordinal)
                     && !doc.Value.Example.Contains("count") && !doc.Value.Example.Contains("X+") && !doc.Value.Example.Contains("Z+") && !doc.Value.Example.Contains("Y+")))
        {
            foreach (int before in new[] { 0x00, 0x7F })
            {
                foreach (int value in new[] { 0x00, 0x01, 0x7F, 0x80, 0xFF })
                {
                    var processor = Loaded($"#include <avr/io.h>\n {doc.Example}\n nop\n nop\n nop\n");
                    for (int register = 0; 32 > register; ++register) processor.WriteRegister(register, value);
                    processor.WriteRegister(37, before);
                    long cycles = processor.Cycles;
                    processor.Step();
                    long after = processor.ReadRegister(37);
                    for (int flag = 0; 8 > flag; ++flag)
                    {
                        long bit = after >> (7 - flag) & 1;
                        long expected = doc.Flags[flag] switch { '0' => 0, '1' => 1, '-' => before >> (7 - flag) & 1, _ => bit };
                        Assert.True(expected == bit, $"{name}: {"ITHSVNZC"[flag]} with registers {value:X2} and SREG {before:X2}");
                    }
                    Assert.InRange(processor.Cycles - cycles, doc.LeastCycles, doc.Cycles.Contains(' ') ? int.Parse(doc.Cycles.Split(' ')[^1]) : doc.LeastCycles);
                }
            }
        }
    }

    /// <summary>The assembler's mnemonics that the help leaves out: those no ATmega328P has.</summary>
    private static string[] AvrInstructionHelpMissing()
    {
        var table = typeof(AvrAssembler).Assembly.GetType("UBoardSim.Avr.AvrInstructionSet")!;
        var known = (System.Collections.IEnumerable)table.GetField("ByMnemonic")!.GetValue(null)!;
        return known.Cast<object>().Select(entry => (string)entry.GetType().GetProperty("Key")!.GetValue(entry)!)
            .Where(name => !AvrInstructionHelp.Docs.ContainsKey(name)).Order(StringComparer.Ordinal).ToArray();
    }

    [Fact(DisplayName = "uCSim ATmega328P: the guide, the notes, and the sample are the AVR's, with nothing of the 68HC11's")]
    public void GuideIsItsOwn()
    {
        var processor = new AvrProcessor();
        var texts = processor.Reference.Guide.Where(topic => "Licenses" != topic.Title).Select(topic => topic.Title + topic.Text)
            .Append(processor.AboutText).Append(processor.VariablesNote).Append(processor.SampleProgram);
        Assert.DoesNotContain(texts, text => System.Text.RegularExpressions.Regex.IsMatch(text, @"68HC11|Wookie|Motorola|RMB|FCB|\bSTOP\b|\$[0-9A-F]{2}"));
        var sample = Loaded(processor.SampleProgram);
        Assert.Empty(sample.Program!.Messages);
        Assert.Equal(0, sample.Cycles);
        Assert.Equal(RunOutcome.Stopped, sample.Run(1000));
        Assert.Equal(67, sample.ReadVariable(sample.Program.Variables.Single(variable => "sum" == variable.Name)));
    }
}
