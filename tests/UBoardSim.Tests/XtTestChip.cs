// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Peripherals.Xt;

namespace UBoardSim.Tests;

/// <summary>An ATmega4809 that a test gives an assembly program.</summary>
public sealed class XtTestChip(XtFuses? fuses = null)
{
    public Atmega4809 Chip { get; } = new(fuses);

    public AvrCpu Cpu => Chip.Cpu;

    /// <summary>Assembles a program, turns the power on, and lets the reset time pass.</summary>
    public void Load(string source, bool powerOn = true)
    {
        var result = AvrAssembler.Assemble(source, Atmega4809.FlashBytes);
        Assert.Empty(result.Errors);
        foreach (var block in result.Blocks)
        {
            Cpu.LoadProgramBytes(block.Bytes, block.Address);
        }
        if (powerOn)
        {
            Chip.PowerOn();
            Until(() => Cpu.Cycles >= Cpu.StalledUntil);
        }
        else
        {
            Cpu.PC = 0;
        }
    }

    /// <summary>Loads a program and runs each of its instructions once.</summary>
    public void Run(string source)
    {
        Load(source);
        Steps(source.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
    }

    public void Steps(int count)
    {
        for (int step = 0; count > step; ++step)
        {
            Chip.Step();
        }
    }

    /// <summary>Runs until a condition is true, and fails when it is not within a million steps.</summary>
    public void Until(Func<bool> condition)
    {
        for (int step = 0; 1_000_000 > step; ++step)
        {
            if (condition())
            {
                return;
            }
            Chip.Step();
        }
        Assert.Fail("The condition did not come true.");
    }
}
