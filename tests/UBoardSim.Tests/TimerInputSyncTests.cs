// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// The synchronizer and edge detector of the Tn and ICPn pins. Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet
/// (Microchip document DS40002061A), section "External Clock Source" of the Timer/Counter0 and Timer/Counter1
/// prescalers: the Tn pin is sampled once every system clock cycle; the synchronization and edge detector logic delays
/// an edge 2.5 to 3.5 system clock cycles; each half period of the external clock must be longer than one system clock
/// cycle to be sampled; and the edge detector works whatever clock the timer selects.
/// </summary>
public class TimerInputSyncTests
{
    private const int TCCR0B = 0x45, TCNT0 = 0x46, T0 = 4;
    private const byte FallingEdge = 6, RisingEdge = 7, Clk1 = 1;

    private static (AvrCpu Cpu, AvrIoPort PortD) Timer0()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        var portD = new AvrIoPort(cpu, AvrPortConfigs.PortD);
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);
        return (cpu, portD);
    }

    private static void StepTo(AvrCpu cpu, long cycle)
    {
        while (cycle > cpu.Cycles)
        {
            ++cpu.Cycles;
            cpu.Tick();
        }
    }

    [Fact(DisplayName = "Timer input sync: a rising edge on T0 counts 3 cycles after the pin changes")]
    public void EdgeDelay()
    {
        var (cpu, port) = Timer0();
        cpu.WriteData(TCCR0B, RisingEdge);
        StepTo(cpu, 10);
        port.SetPin(T0, true);
        StepTo(cpu, 12);
        Assert.Equal(0, cpu.ReadData(TCNT0));
        StepTo(cpu, 13);
        Assert.Equal(1, cpu.ReadData(TCNT0));
    }

    [Fact(DisplayName = "Timer input sync: with T0 an output, writing PORTD clocks the counter, as the datasheet says (software counting)")]
    public void OutputCounts()
    {
        const int DDRD = 0x2A, PORTD = 0x2B;
        var (cpu, _) = Timer0();
        cpu.WriteData(DDRD, 1 << T0);
        cpu.WriteData(TCCR0B, RisingEdge);
        StepTo(cpu, 10);
        cpu.WriteData(PORTD, 1 << T0);
        StepTo(cpu, 20);
        Assert.Equal(1, cpu.ReadData(TCNT0));
        cpu.WriteData(PORTD, 0);
        StepTo(cpu, 30);
        cpu.WriteData(PORTD, 1 << T0);
        StepTo(cpu, 40);
        Assert.Equal(2, cpu.ReadData(TCNT0));
    }

    [Fact(DisplayName = "Timer input sync: a TCNT0 write while T0 clocks the timer takes effect at once, so the next edge counts from the written value")]
    public void WriteThenEdge()
    {
        const int DDRD = 0x2A, PORTD = 0x2B;
        var (cpu, _) = Timer0();
        cpu.WriteData(DDRD, 1 << T0);
        cpu.WriteData(TCCR0B, RisingEdge);
        StepTo(cpu, 10);
        cpu.WriteData(TCNT0, 5);
        StepTo(cpu, 20);
        cpu.WriteData(PORTD, 1 << T0);
        StepTo(cpu, 30);
        Assert.Equal(6, cpu.ReadData(TCNT0));
    }

    [Fact(DisplayName = "Timer input sync: a pulse on T0 that ends within the cycle it starts is not sampled, so it does not count")]
    public void ShortPulseMissed()
    {
        var (cpu, port) = Timer0();
        cpu.WriteData(TCCR0B, RisingEdge);
        StepTo(cpu, 10);
        port.SetPin(T0, true);
        port.SetPin(T0, false);
        StepTo(cpu, 20);
        Assert.Equal(0, cpu.ReadData(TCNT0));
    }

    [Fact(DisplayName = "Timer input sync: T0 at half the system clock (each half period one cycle) counts every period")]
    public void HalfSystemClock()
    {
        var (cpu, port) = Timer0();
        cpu.WriteData(TCCR0B, FallingEdge);
        StepTo(cpu, 10);
        for (int period = 0; period < 50; ++period)
        {
            port.SetPin(T0, true);
            StepTo(cpu, cpu.Cycles + 1);
            port.SetPin(T0, false);
            StepTo(cpu, cpu.Cycles + 1);
        }
        StepTo(cpu, cpu.Cycles + 4);
        Assert.Equal(50, cpu.ReadData(TCNT0));
    }

    [Fact(DisplayName = "Timer input sync: the edge detector follows T0 while the timer counts its prescaled clock, so selecting the external clock later counts no stale edge")]
    public void EdgeDetectorRunsWithInternalClock()
    {
        var (cpu, port) = Timer0();
        cpu.WriteData(TCCR0B, Clk1);
        StepTo(cpu, 5);
        port.SetPin(T0, true);
        StepTo(cpu, 20);
        cpu.WriteData(TCCR0B, 0); // stop
        StepTo(cpu, 21);
        int stopped = cpu.ReadData(TCNT0);
        cpu.WriteData(TCCR0B, RisingEdge);
        StepTo(cpu, 40);
        Assert.Equal(stopped, cpu.ReadData(TCNT0));
        port.SetPin(T0, false);
        StepTo(cpu, 45);
        port.SetPin(T0, true);
        StepTo(cpu, 50);
        Assert.Equal(stopped + 1, cpu.ReadData(TCNT0));
    }
}
