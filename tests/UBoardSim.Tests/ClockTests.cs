// SPDX-License-Identifier: MIT
// Ported from avr8js, src/peripherals/clock.spec.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Tests;

public class ClockTests
{
    private const int CLKPR = 0x61;
    private const byte CLKPCE = 128;

    private static (AvrCpu Cpu, AvrClock Clock) Create()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        return (cpu, new AvrClock(cpu, 16_000_000));
    }

    private static void SetPrescaler(AvrCpu cpu, byte clkps)
    {
        cpu.WriteData(CLKPR, CLKPCE);
        cpu.WriteData(CLKPR, clkps);
    }

    [Fact(DisplayName = "Clock: should set the prescaler when double-writing CLKPC")]
    public void DoubleWrite()
    {
        var (cpu, clock) = Create();
        SetPrescaler(cpu, 3); // Divide by 8 (2^3)
        Assert.Equal(2e6, clock.Frequency);
        Assert.Equal(3, cpu.ReadData(CLKPR));
    }

    [Fact(DisplayName = "Clock: should not update the prescaler if CLKPCE was not set CLKPC")]
    public void NeedsChangeEnable()
    {
        var (cpu, clock) = Create();
        cpu.WriteData(CLKPR, 3);
        Assert.Equal(16e6, clock.Frequency);
        Assert.Equal(0, cpu.ReadData(CLKPR));
    }

    [Fact(DisplayName = "Clock: should not update the prescaler if more than 4 cycles passed since setting CLKPCE")]
    public void ChangeEnableExpires()
    {
        var (cpu, clock) = Create();
        cpu.WriteData(CLKPR, CLKPCE);
        cpu.Cycles += 6;
        cpu.WriteData(CLKPR, 3);
        Assert.Equal(16e6, clock.Frequency);
        Assert.Equal(0, cpu.ReadData(CLKPR));
    }

    [Fact(DisplayName = "Clock prescaler property: should return the current prescaler value")]
    public void PrescalerProperty()
    {
        var (cpu, clock) = Create();
        SetPrescaler(cpu, 5); // Divide by 32 (2^5)
        cpu.Cycles = 16_000_000;
        Assert.Equal(32, clock.Prescaler);
    }

    [Fact(DisplayName = "Clock time properties: should return current number of microseconds, derived from base freq + prescaler")]
    public void TimeMillis()
    {
        var (cpu, clock) = Create();
        SetPrescaler(cpu, 2); // Divide by 4 (2^2)
        cpu.Cycles = 16_000_000;
        Assert.Equal(4000, clock.TimeMillis); // 4 seconds
    }

    [Fact(DisplayName = "Clock time properties: should return current number of milliseconds, derived from base freq + prescaler")]
    public void TimeMicros()
    {
        var (cpu, clock) = Create();
        SetPrescaler(cpu, 2);
        cpu.Cycles = 16_000_000;
        Assert.Equal(4e6, clock.TimeMicros);
    }

    [Fact(DisplayName = "Clock time properties: should return current number of nanoseconds, derived from base freq + prescaler")]
    public void TimeNanos()
    {
        var (cpu, clock) = Create();
        SetPrescaler(cpu, 2);
        cpu.Cycles = 16_000_000;
        Assert.Equal(4e9, clock.TimeNanos);
    }

    [Fact(DisplayName = "Clock time properties: should correctly calculate time when changing the prescale value at runtime")]
    public void TimeAcrossChanges()
    {
        var (cpu, clock) = Create();
        cpu.Cycles = 16_000_000; // run 1 second at 16MHz
        SetPrescaler(cpu, 2); // Divide by 4 (2^2)
        cpu.Cycles += 2 * 4_000_000; // run 2 more seconds at 4MhZ
        Assert.Equal(3000, clock.TimeMillis); // 3 seconds in total

        SetPrescaler(cpu, 1); // Divide by 2 (2^1)
        cpu.Cycles += 4_000_000; // run 0.5 more seconds at 8MhZ
        Assert.Equal(3500, clock.TimeMillis); // 3.5 seconds in total
    }
}
