// SPDX-License-Identifier: MIT
// Ported from avr8js, src/utils/test-utils.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.

using ATMegaSim.Core.Cpu;

namespace ATMegaSim.Tests;

/// <summary>Helpers for tests that assemble a program and run it.</summary>
public static class TestUtilities
{
    /// <summary>The BREAK instruction, used by test programs to mark where to stop.</summary>
    public const ushort BreakOpcode = 0x9598;

    /// <summary>Assembles <paramref name="source"/> into program-memory words; throws if assembly fails.</summary>
    public static (ushort[] Program, IReadOnlyList<AssembledLine> Lines, int InstructionCount, IReadOnlyDictionary<string, int> Labels)
        AsmProgram(string source)
    {
        var result = TestAssembler.Assemble(source);
        if (result.Errors.Count > 0)
        {
            throw new InvalidOperationException("Assembly failed: " + string.Join(",", result.Errors));
        }
        var program = new ushort[result.Bytes.Length / 2];
        for (int i = 0; i < program.Length; ++i)
        {
            program[i] = (ushort)(result.Bytes[2 * i] | (result.Bytes[2 * i + 1] << 8));
        }
        return (program, result.Lines, result.Lines.Count, result.Labels);
    }
}

/// <summary>Runs a test program instruction by instruction, calling the CPU's Tick after each one.</summary>
public sealed class TestProgramRunner(AvrCpu cpu, Action<AvrCpu>? onBreak = null)
{
    private readonly Action<AvrCpu> onBreak =
        onBreak ?? (_ => throw new InvalidOperationException("BREAK instruction encountered"));

    public void RunInstructions(int count)
    {
        for (int i = 0; i < count; ++i)
        {
            if (TestUtilities.BreakOpcode == cpu.ProgramWord(cpu.PC))
            {
                onBreak(cpu);
            }
            AvrInstruction.Execute(cpu);
            cpu.Tick();
        }
    }

    public void RunUntil(Func<AvrCpu, bool> predicate, int maxIterations = 5000)
    {
        for (int i = 0; i < maxIterations; ++i)
        {
            if (TestUtilities.BreakOpcode == cpu.ProgramWord(cpu.PC))
            {
                onBreak(cpu);
            }
            if (predicate(cpu))
            {
                return;
            }
            AvrInstruction.Execute(cpu);
            cpu.Tick();
        }
        throw new InvalidOperationException("Test program ran for too long, check your predicate");
    }

    public void RunToBreak() => RunUntil(c => TestUtilities.BreakOpcode == c.ProgramWord(c.PC));

    public void RunToAddress(int byteAddress) => RunUntil(c => c.PC * 2 == byteAddress);
}
