// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Hc11;
using UBoardSim.Mc68hc11;
using UBoardSim.Ucsim.Processors;

namespace UBoardSim.Tests;

/// <summary>
/// uCSim's processor interface, through the 68HC11's adapter: the catalog, assembling and listing, registers and
/// flags, stepping, running, and stepping back, memory and the stack, saved states, the instruction reference and
/// step explanations, breakpoints, and the debug target.
/// </summary>
public class UcsimProcessorTests
{
    private static readonly string ProgramsDir = Path.Combine(AppContext.BaseDirectory, "Hc11Programs");

    private static IProcessor Loaded(string source)
    {
        var processor = ProcessorCatalog.Create("hc11")!;
        var program = processor.Assemble(source);
        Assert.True(program.Success, string.Join("; ", program.Messages.Select(m => m.Text)));
        processor.Load(program);
        return processor;
    }

    private static int RegisterIndex(IProcessor processor, string shortName) =>
        processor.Registers.ToList().FindIndex(r => shortName == r.ShortName);

    private const string StackProgram =
        "\tORG\t$C000\n" +
        "\tLDS\t#$01FF\n" +
        "\tLDAA\t#$7F\n" +
        "\tPSHA\n" +
        "\tADDA\t#1\n" +
        "\tSTAA\tRESULT\n" +
        "\tSTOP\n" +
        "RESULT\tRMB\t1\n";

    [Fact(DisplayName = "uCSim processors: the catalog lists the 68HC11, the default, the ATmega328P, and the ESP32-C3 as available, then Cortex-M0+ as not yet")]
    public void Catalog()
    {
        Assert.Equal(["hc11", "avr", "rv32imc", "cortex-m0plus"], ProcessorCatalog.All.Select(p => p.Id));
        Assert.Equal(["hc11", "avr", "rv32imc"], ProcessorCatalog.Available.Select(p => p.Id));
        Assert.Equal("hc11", ProcessorCatalog.DefaultId);
        Assert.StartsWith("ATmega328P", ProcessorCatalog.All[1].Name);
        Assert.IsType<AvrProcessor>(ProcessorCatalog.Create("avr"));
        Assert.IsType<RiscVProcessor>(ProcessorCatalog.Create("rv32imc"));
        Assert.Null(ProcessorCatalog.Create("cortex-m0plus"));
        Assert.Null(ProcessorCatalog.Create("z80"));
        var hc11 = ProcessorCatalog.Create("HC11");
        Assert.IsType<Hc11Processor>(hc11);
        Assert.Equal("68HC11", hc11!.Info.Name);
        Assert.Equal("Rug Warrior Expanded", hc11.Modes[hc11.ModeIndex].Name);
        Assert.Equal(["memory"], hc11.MemorySpaces.Select(s => s.Id));
        Assert.Equal(0x10000, hc11.MemorySpaces[0].Size);
        Assert.Equal(0, hc11.CodeSpace);
    }

    [Fact(DisplayName = "uCSim processors: the 68HC11's registers are described by name, width, role, and CCR's named bits")]
    public void Registers()
    {
        var processor = ProcessorCatalog.Create("hc11")!;
        Assert.Equal(["ACCA", "ACCB", "ACCD", "IX", "IY", "SP", "PC", "CCR"], processor.Registers.Select(r => r.Name));
        Assert.Equal([8, 8, 16, 16, 16, 16, 16, 8], processor.Registers.Select(r => r.Width));
        var ccr = processor.Registers[^1];
        Assert.Equal(RegisterRole.Flags, ccr.Role);
        Assert.Equal("SXHINZVC", string.Concat(ccr.Bits.Select(b => b.Name)));
        Assert.Equal([7, 6, 5, 4, 3, 2, 1, 0], ccr.Bits.Select(b => b.Position));
        Assert.Equal(RegisterRole.ProgramCounter, processor.Registers[RegisterIndex(processor, "PC")].Role);

        processor.WriteRegister(RegisterIndex(processor, "D"), 0x1234);
        Assert.Equal(0x12, processor.ReadRegister(RegisterIndex(processor, "A")));
        Assert.Equal(0x34, processor.ReadRegister(RegisterIndex(processor, "B")));
        processor.WriteRegister(RegisterIndex(processor, "SP"), 0x01FF);
        Assert.True(processor.StackDefined);
        Assert.Equal(0x01FF, processor.StackBase);
    }

    [Fact(DisplayName = "uCSim processors: the 68HC11 assembles, lists, steps, explains, steps back, and runs to STOP through the interface")]
    public void StepAndRun()
    {
        var processor = Loaded(StackProgram);
        var program = processor.Program!;
        Assert.Equal(0xC000, processor.ProgramCounter);
        Assert.Contains(program.Lines, l => "PSHA" == l.Instruction && 3 == l.Cycles);
        Assert.Contains(processor.Listing(program, "t.asm", 8), r => 0xC000 == r.Address && 3 == r.Cycles);
        Assert.Contains("S1", processor.ObjectText(program));
        Assert.Contains(program.Variables, v => "RESULT" == v.Name && 1 == v.Size);
        Assert.Equal("LDS", processor.Next()!.Mnemonic);

        Assert.Equal(RunOutcome.Running, processor.Step());   // LDS
        Assert.Equal(RunOutcome.Running, processor.Step());   // LDAA #$7F
        Assert.Equal(RunOutcome.Running, processor.Step());   // PSHA
        var slot = Assert.Single(processor.StackContents());
        Assert.Equal((0x01FF, (byte)0x7F, "A"), (slot.Address, slot.Value, slot.Tag));
        Assert.Equal(RunOutcome.Running, processor.Step());   // ADDA #1
        var explanation = processor.ExplainLastStep();
        Assert.NotNull(explanation);
        Assert.Contains("V = 1", explanation!.Text);
        var ccr = processor.Registers.Count - 1;
        Assert.Equal(0x0A, processor.ReadRegister(ccr) & 0x0A);     // N and V

        Assert.True(processor.CanStepBack);
        Assert.True(processor.StepBack());
        Assert.Equal(0x7F, processor.ReadRegister(RegisterIndex(processor, "A")));

        Assert.Equal(RunOutcome.Stopped, processor.Run(100));
        var result = program.Variables.Single(v => "RESULT" == v.Name);
        Assert.Equal(0x80, processor.ReadVariable(result));
        Assert.Equal(6, processor.InstructionCount);                    // STOP counts
        Assert.StartsWith("ADDA: ", processor.Reference.Describe("adda"));
    }

    [Fact(DisplayName = "uCSim processors: a saved state restores the registers, memory, the stack, and the counts")]
    public void SaveAndRestore()
    {
        var processor = Loaded(StackProgram);
        processor.Step();
        processor.Step();
        var saved = processor.SaveState();
        long cycles = processor.Cycles;
        Assert.Equal(RunOutcome.Stopped, processor.Run(100));
        processor.Poke(0x0100, 0x55);
        processor.RestoreState(saved);
        Assert.Equal(0xC005, processor.ProgramCounter);
        Assert.Equal(0x7F, processor.ReadRegister(RegisterIndex(processor, "A")));
        Assert.Equal(cycles, processor.Cycles);
        Assert.Equal(2, processor.InstructionCount);
        Assert.Empty(processor.StackContents());
        Assert.Equal(0, processor.Peek(0x0100, out bool written));
        Assert.False(written);
        Assert.False(processor.CanStepBack);
        Assert.Equal(RunOutcome.Stopped, processor.Run(100));
        Assert.Equal(0x80, processor.ReadVariable(processor.Program!.Variables[0]));
        Assert.Throws<ArgumentException>(() => processor.RestoreState(new ProcessorState("avr", new object())));
    }

    [Fact(DisplayName = "uCSim processors: breakpoints stop after their instruction, and the register breakpoint stops a run")]
    public void Breakpoints()
    {
        var processor = Loaded(StackProgram);
        Assert.True(processor.Breakpoints.Add(0xC005));                 // PSHA
        Assert.Equal(RunOutcome.Breakpoint, processor.Run(100));
        Assert.Equal(0xC005, processor.LastInstructionAddress);
        processor.Breakpoints.Clear();
        processor.DataBreakpoint = new DataBreak("A", false, BreakCondition.Equal, 0x80);
        Assert.Equal(RunOutcome.DataBreakpoint, processor.Run(100));
        Assert.Equal(0xC006, processor.LastInstructionAddress);          // ADDA
    }

    [Fact(DisplayName = "uCSim processors: the 68HC11's debug target halts before a breakpoint and at a watched write, and steps one instruction")]
    public void DebugTarget()
    {
        var processor = Loaded(StackProgram);
        var target = Assert.IsAssignableFrom<IHc11DebugTarget>(processor.DebugTarget);
        Assert.Same(target.Execution, processor.Execution);
        var execution = processor.Execution;
        execution.Attached = true;
        execution.AddBreakpoint(0xC006);
        Assert.Equal(RunOutcome.Halted, processor.Run(100));
        Assert.Equal(0xC006, processor.ProgramCounter);                  // before ADDA, as a debugger halts
        Assert.Equal(UBoardSim.Debug.HaltReason.Breakpoint, execution.Reason);

        execution.RemoveBreakpoint(0xC006);
        execution.Step(0, [(uint)processor.ProgramCounter]);
        Assert.Equal(RunOutcome.Halted, processor.Run(100));
        Assert.Equal(0xC008, processor.ProgramCounter);
        Assert.Equal(UBoardSim.Debug.HaltReason.Step, execution.Reason);

        int result = processor.Program!.Symbols["RESULT"];
        execution.AddWatch((uint)result, 1, write: true);
        execution.Continue([(uint)processor.ProgramCounter]);
        Assert.Equal(RunOutcome.Halted, processor.Run(100));
        Assert.Equal(((uint)result, true), execution.WatchHit);
        Assert.Equal((byte)0x80, target.DebugRead((uint)result));
        Assert.True(target.DebugWrite((uint)result, 0x12));
        Assert.Equal(0x12, processor.ReadVariable(processor.Program.Variables[0]));

        execution.Detach();
        Assert.Equal(RunOutcome.Stopped, processor.Run(100));
        target.DebugReset();
        Assert.Equal(0xC000, processor.ProgramCounter);                  // from the reset vector
    }

    [Fact(DisplayName = "uCSim processors: the reference finds instructions, aliases, typos, and directives")]
    public void Reference()
    {
        var reference = ProcessorCatalog.Create("hc11")!.Reference;
        var ldaa = reference.Instruction("ldaa")!;
        Assert.Equal("LDAA", ldaa.Mnemonic);
        Assert.Equal("SXHINZVC", string.Concat(ldaa.Flags.Select(f => f.Name)));
        Assert.Contains(ldaa.Forms, f => "Immediate" == f.Mode && "86" == f.Opcode);
        Assert.Equal("CPD", reference.Instruction("CMPD")!.Mnemonic);
        Assert.Equal("STAA", reference.Closest("STAZ"));
        Assert.Equal("ORG", reference.Directive("org")!.Name);
        Assert.Contains(reference.Instructions, i => "LDAA" == i.Key);
        Assert.StartsWith("LDAA: ", reference.Tip("LDAA"));
    }

    [Fact(DisplayName = "uCSim processors: the source fields and messages come through the interface, and the checker runs on a given processor")]
    public void FieldsAndChecker()
    {
        var processor = ProcessorCatalog.Create("hc11")!;
        var program = processor.Assemble("LDAA\t#1\n\tLDDA\t#1\n");
        Assert.False(program.Success);
        var first = program.Line(1)!;
        Assert.Equal(SourceFieldKind.Label, first.Fields[0].Kind);
        var second = program.Line(2)!;
        var unknown = second.Fields.Single(f => SourceFieldKind.Unknown == f.Kind);
        Assert.NotNull(unknown.Problem);
        Assert.Same(second.Messages[0], unknown.Problem);

        var examples = UBoardSim.Ucsim.Checking.ExerciseSpec.LoadFile(File.ReadAllText(Path.Combine(ProgramsDir, "examples.json")));
        var spec = examples.Exercises.First(e => File.Exists(Path.Combine(ProgramsDir, $"{e.Id}.asm")));
        int made = 0;
        var checker = new UBoardSim.Ucsim.Checking.ExerciseChecker(spec, newProcessor: () => { ++made; return new Hc11Processor(); });
        var report = checker.Check(File.ReadAllText(Path.Combine(ProgramsDir, $"{spec.Id}.asm")), "x.asm");
        Assert.True(report.Assembled);
        Assert.True(0 < made);
        Assert.DoesNotContain(report.Checks, c => UBoardSim.Ucsim.Checking.CheckStatus.Fail == c.Status);
    }

    [Fact(DisplayName = "uCSim: the guide, the 68HC11's help and About text, and the assembler's messages name Wookie only on the guide's page of differences")]
    public void DifferencesPageOnly()
    {
        var processor = ProcessorCatalog.Create("hc11")!;
        var reference = processor.Reference;
        var texts = UBoardSim.Ucsim.AppGuide.Topics.Where(topic => "Differences from Wookie" != topic.Title)
            .Select(topic => topic.Title + topic.Text).ToList();
        texts.AddRange([processor.AboutText, processor.Info.Summary]);
        texts.AddRange(reference.Syntax.Concat(reference.AddressingModes).Select(topic => topic.Topic + topic.Text));
        texts.AddRange(reference.Directives.Select(item => reference.Directive(item.Key)!.ToString()));
        foreach (var item in reference.Instructions)
        {
            var entry = reference.Instruction(item.Key)!;
            texts.AddRange([entry.Operation, entry.Notes, entry.AliasText, reference.Describe(item.Key), reference.Tip(item.Key) ?? ""]);
            texts.AddRange(entry.Forms.Select(form => form.ToString()));
        }
        var program = processor.Assemble("\tLDAA\t#\n\tLDAA\t#2*3\n\tLDAA\t#(1)\n\tLDAA\t# 5\n\tBSET\t$10,$80\n\tLDAA\t<$1234\n\tNOP\t" +
            new string('x', 600) + "\n\tEND\n\tNOP\n");
        Assert.True(5 < program.Messages.Count());
        texts.AddRange(program.Messages.Select(message => message.Text));
        Assert.DoesNotContain(texts, text => text.Contains("Wookie", StringComparison.OrdinalIgnoreCase));
    }

    [Fact(DisplayName = "uCSim 68HC11: the peripherals list every named control register once; a click on a flag clears it alone, a 16-bit register writes both bytes, and TCNT does not change")]
    public void Hc11Peripherals()
    {
        var processor = ProcessorCatalog.Create("hc11")!;
        processor.Load(processor.Assemble("\tORG $C000\n\tSTOP\n"));
        var all = processor.Peripherals.SelectMany(peripheral => peripheral.Registers).ToList();
        var listed = all.SelectMany(register => Enumerable.Range(register.Address - IoPorts.Base, register.Width / 8)).Order().ToArray();
        Assert.Equal(Enumerable.Range(0, IoPorts.Count).Where(offset => 0 < IoPorts.Names[offset].Length), listed);
        Assert.All(all, register => Assert.True(0 < register.Meaning.Length && register.Bits.Select(bit => bit.Position).Distinct().Count() == register.Bits.Count, register.Name));
        PeripheralRegister Register(string name) => all.Single(register => name == register.Name);
        int Read(string name) => processor.ReadPeripheral(Register(name));
        processor.WritePeripheral(Register("TOC1"), 0x1234);
        Assert.Equal(0x1234, Read("TOC1"));
        int count = Read("TCNT");
        processor.WritePeripheral(Register("TCNT"), 0x5555);
        Assert.Equal(count, Read("TCNT"));
        processor.WritePeripheral(Register("PORTE"), 0xA5); // inputs, from outside
        Assert.Equal(0xA5, Read("PORTE"));
        processor.WritePeripheral(Register("PORTA"), 0x0F); // PA2-PA0 from outside, and PA3 as an output
        Assert.Equal(0x0F, Read("PORTA"));
        Assert.Equal(0x40, Register("TFLG2").Inverted(0xC0, 6));
    }
}
