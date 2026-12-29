// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Hc11;
using UBoardSim.Mc68hc11;

namespace UBoardSim.Tests;

/// <summary>
/// Common mistakes in 68HC11 programs: each stops with an error, a note, or an assembler warning that names its cause, and correct
/// programs that look similar run without one.
/// </summary>
public class Hc11MistakeTests
{
    private static Simulator Run(string code, string data = "", ProcessorMode mode = ProcessorMode.RugWarriorExpanded, int steps = 2000)
    {
        var program = new Hc11Assembler().Assemble($"\tORG\t$B000\n{data}\tORG\t$C000\n{code}");
        Assert.True(program.Success);
        var sim = new Simulator { Mode = mode };
        sim.Load(program);
        for (int i = 0; i < steps; ++i)
            if (StopReason.None != sim.Step() || sim.AtStop) break;
        return sim;
    }

    private static string Warnings(string code, string data) =>
        string.Join("; ", new Hc11Assembler().Assemble($"\tORG\t$B000\n{data}\tORG\t$C000\n{code}").Messages.Select(m => m.Text));

    [Fact(DisplayName = "68HC11 mistakes: reset sets S, X, and I, as on the chip")]
    public void Reset()
    {
        var sim = new Simulator();
        sim.Reset();
        Assert.Equal(0xD0, sim.Cpu.CCR);
    }

    [Theory(DisplayName = "68HC11 mistakes: a register or flag used before it has a value stops the program")]
    [InlineData("\tADDA\t#1\n\tSTOP\n", "ADDA uses register A")]
    [InlineData("\tINCB\n\tSTOP\n", "INCB uses register B")]
    [InlineData("\tLDAA\t#1\n\tSTD\t$B010\n\tSTOP\n", "STD uses register B")]
    [InlineData("\tLDAA\t0,X\n\tSTOP\n", "LDAA uses register X")]
    [InlineData("\tINY\n\tSTOP\n", "INY uses register Y")]
    [InlineData("\tLDAA\t#1\n\tADCA\t#1\n\tSTOP\n", "ADCA uses the carry flag")]
    [InlineData("\tLDS\t#$01FF\n\tPSHA\n\tPULB\n\tTBA\n\tSTOP\n", "TBA uses register B")]
    public void NoValue(string code, string message)
    {
        var sim = Run(code);
        Assert.Contains(message, sim.LastError);
        Assert.Contains("no value yet", sim.LastError);
        Assert.NotEqual("", ErrorExplainer.Explain(sim));
    }

    [Theory(DisplayName = "68HC11 mistakes: saving, clearing, and setting registers is no mistake")]
    [InlineData("\tLDS\t#$01FF\n\tPSHA\n\tPSHB\n\tPSHX\n\tPULX\n\tPULB\n\tPULA\n\tSTOP\n")]
    [InlineData("\tCLRA\n\tCLRB\n\tADDD\t#5\n\tXGDX\n\tINX\n\tSTOP\n")]
    [InlineData("\tCLC\n\tLDAA\t#1\n\tADCA\t#1\n\tDAA\n\tSTOP\n")]
    [InlineData("\tLDS\t#$01FF\n\tJSR\tSUB\n\tSTOP\nSUB\tPSHX\n\tLDX\t#$B000\n\tPULX\n\tRTS\n")]
    public void NoMistake(string code)
    {
        var sim = Run(code);
        Assert.Null(sim.LastError);
        Assert.True(sim.AtStop);
        Assert.Equal("", ErrorExplainer.StackNote(sim));
    }

    [Fact(DisplayName = "68HC11 mistakes: a value typed in a register counts, and Step Back takes a register's value away again")]
    public void TypedAndSteppedBack()
    {
        var program = new Hc11Assembler().Assemble("\tORG\t$C000\n\tLDAA\t#1\n\tSTAA\t$B000\n\tSTAB\t$B001\n\tSTOP\n");
        var sim = new Simulator();
        sim.Load(program);
        sim.Step();
        Assert.True(sim.StepBack());
        sim.Cpu.PC = 0xC002;
        sim.Step();
        Assert.Contains("register A", sim.LastError);
        sim.Load(program);
        sim.Cpu.B = 7;
        sim.RegisterSet(1);
        sim.Step();
        sim.Step();
        sim.Step();
        Assert.Null(sim.LastError);
        Assert.Equal(7, sim.Memory[0xB001]);
    }

    [Theory(DisplayName = "68HC11 mistakes: a run-time error says its likely cause")]
    [InlineData("\tLDAA\t#1\n", "", "ran past line 3")]
    [InlineData("", "", "no instructions yet")]
    [InlineData("\tLDAA\t5\n\tSTOP\n", "", "write LDAA #5")]
    [InlineData("\tLDAA\tCOUNT\n\tSTOP\n", "COUNT\tRMB\t1\n", "COUNT (line 2) has no value yet")]
    [InlineData("\tJSR\tSUB\n\tSTOP\nSUB\tRTS\n", "", "LDS #$01FF")]
    [InlineData("SUB\tPSHA\n\tPULA\n\tRTS\nMAIN\tLDS\t#$01FF\n\tJSR\tSUB\n\tSTOP\n", "", "Put the main program above its subroutines")]
    [InlineData("\tLDS\t#$01FF\n\tPULA\n\tSTOP\n", "", "takes more bytes off the stack")]
    [InlineData("\tLDS\t#$01FF\nSUB\tRTS\n", "", "Without a STOP before the subroutine")]
    public void Explained(string code, string data, string cause)
    {
        var sim = Run(code, data);
        Assert.NotNull(sim.LastError);
        Assert.Contains(cause, ErrorExplainer.Explain(sim));
    }

    [Theory(DisplayName = "68HC11 mistakes: with SP and the bytes above it typed in, one stack instruction runs as on the chip")]
    [InlineData("\tRTS\n", 1, 0x01F4, 0x4455, 0xABCD)]
    [InlineData("\tDES\n\tPULX\n", 2, 0x01F3, 0xC002, 0x3344)]
    [InlineData("\tINS\n\tTSX\n\tLDX\t0,X\n", 3, 0x01F3, 0xC004, 0x5500)]
    public void StackTyped(string code, int steps, int sp, int pc, int x)
    {
        var sim = new Simulator();
        sim.Load(new Hc11Assembler().Assemble("\tORG\t$C000\n" + code));
        foreach (var (value, i) in new byte[] { 0x11, 0x22, 0x33, 0x44, 0x55, 0x00 }.Select((value, i) => (value, i))) sim.Poke(0x01F0 + i, value);
        sim.Cpu.X = 0xABCD;
        sim.RegisterSet(3);
        sim.SetStackPointer(0x01F2);
        Assert.Equal([0x44, 0x55, 0x00], sim.StackContents().Select(e => (int)e.Value));
        for (int i = 0; i < steps; ++i) sim.Step();
        Assert.Null(sim.LastError);
        Assert.Equal((sp, pc, x), (sim.Cpu.SP, sim.Cpu.PC, sim.Cpu.X));
        for (int i = 0; i < steps; ++i) Assert.True(sim.StepBack());
        Assert.Equal(0x01F2, sim.Cpu.SP);
        Assert.Equal(3, sim.StackContents().Count);
    }

    [Fact(DisplayName = "68HC11 mistakes: with SP typed in, bytes the program puts above it with FCB are on the stack")]
    public void StackTypedOverData()
    {
        var sim = new Simulator();
        sim.Load(new Hc11Assembler().Assemble("\tORG\t$01F1\n\tFCB\t$22,$33,$44,$55\n\tORG\t$C000\n\tPULX\n\tSTOP\n"));
        sim.SetStackPointer(0x01F2);
        sim.Step();
        Assert.Null(sim.LastError);
        Assert.Equal((0x4455, 0x01F4), (sim.Cpu.X, sim.Cpu.SP));
    }

    [Fact(DisplayName = "68HC11 mistakes: a space inside an indexed operand is an error that shows how to write it")]
    public void IndexedSpace() => Assert.Contains("without a space: 3,X", Warnings("\tLDAA\t3, X\n\tSTOP\n", ""));

    [Fact(DisplayName = "68HC11 mistakes: data that runs stops the program")]
    public void DataRuns()
    {
        var sim = Run("\tLDAA\t#1\nTABLE\tFCB\t$4C,$4C\n");
        Assert.Contains("This is data, not an instruction", sim.LastError);
        Assert.Contains("STOP, RTS, or branch missing", ErrorExplainer.Explain(sim));
    }

    [Fact(DisplayName = "68HC11 mistakes: Briefcase mode has no memory at $B000, and the message says so")]
    public void Briefcase()
    {
        var program = new Hc11Assembler().Assemble("\tORG\t$C000\n\tLDAA\t#1\n\tSTAA\t$B000\n\tSTOP\n");
        var sim = new Simulator { Mode = ProcessorMode.Briefcase };
        sim.Load(program);
        sim.Step();
        sim.Step();
        Assert.Contains("Briefcase mode has no memory at $B000", ErrorExplainer.Explain(sim));
    }

    [Fact(DisplayName = "68HC11 mistakes: an interrupt routine where Briefcase mode has no memory is named, not the interrupted line")]
    public void RoutineWithoutMemory()
    {
        var sim = new Simulator { Mode = ProcessorMode.Briefcase };
        sim.Load(new Hc11Assembler().Assemble("\tORG\t$C000\n\tLDS\t#$01FF\n\tCLI\nLOOP\tBRA\tLOOP\n\tORG\t$B000\nISR\tRTI\n\tORG\t$FFF2\n\tFDB\tISR\n"));
        for (int i = 0; i < 4; ++i) sim.Step();
        sim.Cpu.IrqAsserted = true;
        for (int i = 0; i < 4 && null == sim.LastError; ++i) sim.Step();
        Assert.StartsWith("Line 6 belongs at $B000", ErrorExplainer.Explain(sim));
    }

    [Fact(DisplayName = "68HC11 mistakes: bytes left on the stack at STOP are counted")]
    public void StackNote()
    {
        Assert.StartsWith("1 byte is left", ErrorExplainer.StackNote(Run("\tLDS\t#$01FF\n\tLDAA\t#1\n\tPSHA\n\tSTOP\n")));
        Assert.StartsWith("2 bytes are left", ErrorExplainer.StackNote(Run("\tLDS\t#$01FF\n\tJSR\tSUB\nSUB\tSTOP\n")));
    }

    [Theory(DisplayName = "68HC11 mistakes: the assembler warns about a variable too small for the instruction, or without memory")]
    [InlineData("\tLDD\t#1\n\tSTD\tSUM\n\tSTOP\n", "SUM\tRMB\t1\nNEXT\tRMB\t1\n", "STD uses 2 bytes, but SUM (line 2) has only 1; the other is NEXT")]
    [InlineData("\tLDAA\t#1\n\tSTAA\tSUM\n\tSTOP\n", "SUM\n", "has no memory of its own")]
    [InlineData("LOOP\tLDAA\t#1\n\tSTAA\tLOOP\n\tSTOP\n", "", "writes over the instruction at LOOP")]
    [InlineData("\tLDAA\tTABLE +1\n\tSTOP\n", "TABLE\tFCB\t1,2\n", "+1")]
    public void Warned(string code, string data, string warning) => Assert.Contains(warning, Warnings(code, data));

    [Theory(DisplayName = "68HC11 mistakes: correct lines give no warning")]
    [InlineData("\tLDD\t#1\n\tSTD\tSUM\n\tSTOP\n", "SUM\tRMB\t2\n")]
    [InlineData("\tLDAA\tTABLE\t+ *pointer2 + CF\n\tSTAA\tTABLE   -> result\n\tSTOP\n", "TABLE\tFCB\t1\n")]
    [InlineData("\tLDAA\t#1\n\tSTAA\tSUM\n\tSTOP\n", "SUM\n\tRMB\t1\n")]
    public void NotWarned(string code, string data) => Assert.Equal("", Warnings(code, data));

    [Fact(DisplayName = "68HC11 mistakes: ADD, SUB, and the shifts set the flags as the manual's formulas do, for every operand")]
    public void ConditionCodes()
    {
        var bus = new Ram();
        var cpu = new Hc11Cpu(bus);
        for (int a = 0; a < 256; ++a)
        {
            for (int m = 0; m < 256; ++m)
            {
                int sum = a + m, difference = a - m;
                int half = 0x0F < (a & 0x0F) + (m & 0x0F) ? 0x20 : 0;
                Check(0x8B, a, m, half | Flags(sum & 0xFF, sbyte.MinValue > (sbyte)a + (sbyte)m || sbyte.MaxValue < (sbyte)a + (sbyte)m, 0xFF < sum));
                Check(0x80, a, m, Flags(difference & 0xFF, sbyte.MinValue > (sbyte)a - (sbyte)m || sbyte.MaxValue < (sbyte)a - (sbyte)m, 0 > difference));
            }
            Shift(0x48, a, a << 1 & 0xFF, 0 != (a & 0x80));
            Shift(0x47, a, a >> 1 | a & 0x80, 0 != (a & 1));
            Shift(0x44, a, a >> 1, 0 != (a & 1));
        }

        void Shift(byte opcode, int a, int result, bool carry) => Check(opcode, a, 0, Flags(result, 0 != (result & 0x80) ^ carry, carry));

        static int Flags(int result, bool overflow, bool carry) =>
            (0 != (result & 0x80) ? 8 : 0) | (0 == result ? 4 : 0) | (overflow ? 2 : 0) | (carry ? 1 : 0);

        void Check(byte opcode, int a, int m, int expected)
        {
            bus.Bytes[0x1000] = opcode;
            bus.Bytes[0x1001] = (byte)m;
            cpu.PC = 0x1000;
            cpu.A = (byte)a;
            cpu.CCR = 0xD0;
            cpu.Step();
            if (cpu.CCR != (0xD0 | expected)) Assert.Fail($"{opcode:X2} A={a:X2} M={m:X2}: {cpu.CCR:X2}, not {0xD0 | expected:X2}");
        }
    }

    private sealed class Ram : IHc11Bus
    {
        public readonly byte[] Bytes = new byte[0x10000];
        public byte Read8(ushort address) => Bytes[address];
        public void Write8(ushort address, byte value) => Bytes[address] = value;
        public byte Fetch8(ushort address) => Bytes[address];
    }
}
