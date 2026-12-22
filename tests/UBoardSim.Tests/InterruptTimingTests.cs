// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Tests of interrupt timing from the ATmega328P datasheet (Microchip document DS40002061A), sections "Reset and
// Interrupt Handling", "Interrupt Response Time", and "Sleep Modes", where uBoardSim differs from avr8js.

using UBoardSim.Core.Peripherals;
using UBoardSim.Avr;

namespace UBoardSim.Tests;

public class InterruptTimingTests
{
    private const int SREG = 95;
    private const int SMCR = 0x53;
    private const byte SE = 0x01;

    private const ushort Nop = 0x0000;
    private const ushort Reti = 0x9518;
    private const ushort Sei = 0x9478;
    private const ushort Sleep = 0x9588;

    /// <summary>An interrupt with its flag and enable bits in otherwise unused I/O registers, enabled.</summary>
    private static AvrInterruptConfig PendingInterrupt(AvrCpu cpu)
    {
        var interrupt = cpu.Interrupts.Add(new AvrInterruptConfig
        {
            Address = 0x10, FlagRegister = 0x40, FlagMask = 1, EnableRegister = 0x41, EnableMask = 1,
        });
        cpu.Data[0x41] = 1;
        cpu.Interrupts.Raise(interrupt);
        return interrupt;
    }

    private static AvrCpu CpuWithProgram(params ushort[] words)
    {
        var program = new ushort[0x100];
        words.CopyTo(program, 0);
        return new AvrCpu(program, new AvrDataSpace());
    }

    private static void Step(AvrCpu cpu)
    {
        AvrInstruction.Execute(cpu);
        cpu.Tick();
    }

    [Fact(DisplayName = "Interrupt timing (datasheet): after RETI, one more instruction runs before a pending interrupt")]
    public void OneInstructionAfterReti()
    {
        var cpu = CpuWithProgram(Reti, Nop, Nop, Nop);
        cpu.SP = 0x8FD;
        cpu.PokeWord(0x8FE, 0x0200); // return address 2, high byte first
        PendingInterrupt(cpu);

        Step(cpu); // RETI
        Assert.Equal(2, cpu.PC);
        Assert.Equal(0x80, cpu.Data[SREG] & 0x80);

        Step(cpu); // the instruction at the return address
        Assert.Equal(0x10, cpu.PC);
    }

    [Fact(DisplayName = "Interrupt timing (datasheet): after SEI, the next instruction runs before a pending interrupt")]
    public void OneInstructionAfterSei()
    {
        var cpu = CpuWithProgram(Sei, Nop, Nop);
        PendingInterrupt(cpu);

        Step(cpu); // SEI
        Assert.Equal(1, cpu.PC);

        Step(cpu); // NOP
        Assert.Equal(0x10, cpu.PC);

        // The return address is the instruction after the NOP.
        Assert.Equal(2, (cpu.Data[cpu.SP + 1] << 8) | cpu.Data[cpu.SP + 2]);
    }

    [Fact(DisplayName = "Interrupt timing (datasheet): SEI followed by SLEEP enters sleep before a pending interrupt")]
    public void SeiThenSleep()
    {
        var cpu = CpuWithProgram(Sei, Sleep, Nop);
        cpu.Data[SMCR] = SE;
        PendingInterrupt(cpu);

        Step(cpu); // SEI
        AvrInstruction.Execute(cpu); // SLEEP
        Assert.True(cpu.Sleeping);
        long cycles = cpu.Cycles;
        cpu.Tick(); // the pending interrupt wakes the CPU
        Assert.False(cpu.Sleeping);
        Assert.Equal(0x10, cpu.PC);

        // The interrupt response time (4 cycles) plus 4 more for waking from sleep.
        Assert.Equal(cycles + 8, cpu.Cycles);
    }

    [Fact(DisplayName = "Interrupt timing (datasheet): SLEEP sleeps only when SMCR.SE is set")]
    public void SleepNeedsSleepEnable()
    {
        var cpu = CpuWithProgram(Sleep, Sleep);
        Step(cpu);
        Assert.False(cpu.Sleeping);
        cpu.Data[SMCR] = SE;
        Step(cpu);
        Assert.True(cpu.Sleeping);
    }

    [Fact(DisplayName = "Interrupt timing: writing the I bit through SREG takes a pending interrupt after that instruction")]
    public void OutToSregNotDeferred()
    {
        // out 0x3F, r16 with r16 = 0x80; only SEI and RETI have the one-instruction rule in the datasheet.
        var cpu = CpuWithProgram(0xBF0F, Nop);
        cpu.Data[16] = 0x80;
        PendingInterrupt(cpu);
        Step(cpu);
        Assert.Equal(0x10, cpu.PC);
    }
}
