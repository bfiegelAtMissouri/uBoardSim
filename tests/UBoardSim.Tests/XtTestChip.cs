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

    /// <summary>Assembles a program into a chip's flash.</summary>
    public static void Assemble(Atmega4809 chip, string source)
    {
        var result = AvrAssembler.Assemble(source, Atmega4809.FlashBytes);
        Assert.Empty(result.Errors);
        foreach (var block in result.Blocks)
        {
            chip.Cpu.LoadProgramBytes(block.Bytes, block.Address);
        }
    }

    /// <summary>Assembles a program, turns the power on, and lets the reset time pass.</summary>
    public void Load(string source, bool powerOn = true)
    {
        Assemble(Chip, source);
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

    /// <summary>Turns the power on with a flash of NOPs, so that the peripherals run cycle by cycle, at the oscillator's full
    /// frequency.</summary>
    public void RunIdle()
    {
        Array.Clear(Cpu.ProgramMemory);
        Chip.PowerOn();
        Until(() => Cpu.Cycles >= Cpu.StalledUntil);
        StoreProtected(0x0061, 0);
    }

    /// <summary>Writes registers in a row, as store instructions do.</summary>
    public void Store(int address, params byte[] values)
    {
        foreach (byte value in values)
        {
            long cycles = 0;
            Chip.System.Space.Write8(address++, value, 0xFF, ref cycles);
        }
    }

    public void StoreWord(int address, int value) => Store(address, (byte)value, (byte)(value >> 8));

    public void StoreProtected(int address, byte value)
    {
        Store(0x0034, 0xD8);
        Store(address, value);
    }

    public byte Fetch(int address)
    {
        long cycles = 0;
        return Chip.System.Space.Read8(address, ref cycles);
    }

    public int FetchWord(int address) => Fetch(address) | Fetch(address + 1) << 8;

    /// <summary>Runs cycles of the NOPs.</summary>
    public void Cycles(long count)
    {
        while (0 < count)
        {
            long part = Math.Min(count, 10_000);
            Cpu.PC = 0;
            Chip.RunCycles(part);
            count -= part;
        }
    }

    /// <summary>Runs until a pin has a level, and gives the cycle of that.</summary>
    public long UntilPin(string pin, bool high, long limit = 2_000_000)
    {
        long end = Cpu.Cycles + limit;
        while (Chip.Pin(pin).Level != high)
        {
            Assert.True(Cpu.Cycles < end, $"{pin} did not become {(high ? "high" : "low")}.");
            Cycles(1);
        }
        return Cpu.Cycles;
    }
}
