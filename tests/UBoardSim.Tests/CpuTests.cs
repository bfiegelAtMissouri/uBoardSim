// SPDX-License-Identifier: MIT
// Ported from avr8js, src/cpu/cpu.spec.ts and src/cpu/interrupt.spec.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Core.Peripherals;
using UBoardSim.Avr;

namespace UBoardSim.Tests;

public class CpuTests
{
    /// <summary>Each event records (expected cycles, actual cycles).</summary>
    private readonly List<(long Expected, long Actual)> events = [];

    [Fact(DisplayName = "cpu: should set initial value of SP to the last byte of internal SRAM")]
    public void InitialStackPointer()
    {
        var cpu = new AvrCpu(new ushort[1024], new AvrDataSpace(0x1000));
        Assert.Equal(0x10FF, cpu.SP);
    }

    [Fact(DisplayName = "cpu events: should execute queued events after the given number of cycles has passed")]
    public void EventsRunInOrder()
    {
        var cpu = new AvrCpu(new ushort[1024], new AvrDataSpace(0x1000));
        foreach (int i in new[] { 1, 4, 10 })
        {
            cpu.Events.Add(() => events.Add((i, cpu.Cycles)), i);
        }
        RunCycles(cpu, 10);
        Assert.Equal([(1, 1), (4, 4), (10, 10)], events);
    }

    [Fact(DisplayName = "cpu events: should correctly sort the events when added in reverse order")]
    public void EventsAddedInReverseOrder()
    {
        var cpu = new AvrCpu(new ushort[1024], new AvrDataSpace(0x1000));
        foreach (int i in new[] { 10, 4, 1 })
        {
            cpu.Events.Add(() => events.Add((i, cpu.Cycles)), i);
        }
        RunCycles(cpu, 10);
        Assert.Equal([(1, 1), (4, 4), (10, 10)], events);
    }

    [Fact(DisplayName = "cpu events updateClockEvent: should update the number of cycles for the given clock event")]
    public void UpdateClockEvent()
    {
        var cpu = new AvrCpu(new ushort[1024], new AvrDataSpace(0x1000));
        var callbacks = new Dictionary<int, Action>();
        foreach (int i in new[] { 1, 4, 10 })
        {
            callbacks[i] = cpu.Events.Add(() => events.Add((i, cpu.Cycles)), i);
        }
        cpu.Events.Update(callbacks[4], 2);
        cpu.Events.Update(callbacks[1], 12);
        RunCycles(cpu, 14);
        Assert.Equal([(4, 2), (10, 10), (1, 12)], events);
    }

    [Fact(DisplayName = "cpu events clearClockEvent: should remove the given clock event")]
    public void ClearClockEvent()
    {
        var cpu = new AvrCpu(new ushort[1024], new AvrDataSpace(0x1000));
        var callbacks = new Dictionary<int, Action>();
        foreach (int i in new[] { 1, 4, 10 })
        {
            callbacks[i] = cpu.Events.Add(() => events.Add((i, cpu.Cycles)), i);
        }
        cpu.Events.Remove(callbacks[4]);
        RunCycles(cpu, 10);
        Assert.Equal([(1, 1), (10, 10)], events);
    }

    [Fact(DisplayName = "cpu events clearClockEvent: should return false if the provided clock event is not scheduled")]
    public void ClearUnscheduledClockEvent()
    {
        var cpu = new AvrCpu(new ushort[1024], new AvrDataSpace(0x1000));
        var event4 = cpu.Events.Add(() => { }, 4);
        var event10 = cpu.Events.Add(() => { }, 10);
        cpu.Events.Add(() => { }, 1);

        // Both events should be removed.
        Assert.True(cpu.Events.Remove(event4));
        Assert.True(cpu.Events.Remove(event10));
        // Now they are already removed, so the result is false.
        Assert.False(cpu.Events.Remove(event4));
        Assert.False(cpu.Events.Remove(event10));
    }

    [Fact(DisplayName = "cpu events: an event that resets the CPU and schedules a new event keeps the new event")]
    public void EventScheduledAfterReset()
    {
        // avr8js removes an event from the queue after running it, which drops events the callback adds after a
        // CPU reset (the watchdog's system reset does this).
        var cpu = new AvrCpu(new ushort[1024], new AvrDataSpace(0x1000));
        cpu.Events.Add(() =>
        {
            cpu.Reset();
            cpu.Events.Add(() => events.Add((2, cpu.Cycles)), 5);
        }, 1);
        cpu.Events.Add(() => events.Add((1, cpu.Cycles)), 3);
        RunCycles(cpu, 10);
        Assert.Equal([(2, 6)], events);
    }

    [Fact(DisplayName = "cpu events: one tick runs every event that is due, in order")]
    public void TickRunsAllDueEvents()
    {
        // avr8js runs one event per tick, which delays the others by an instruction each.
        var cpu = new AvrCpu(new ushort[1024], new AvrDataSpace(0x1000));
        foreach (int i in new[] { 3, 1, 2, 9 })
        {
            cpu.Events.Add(() => events.Add((i, cpu.Cycles)), i);
        }
        cpu.Cycles = 5;
        cpu.Tick();
        Assert.Equal([(1, 5), (2, 5), (3, 5)], events);
    }

    [Fact(DisplayName = "avrInterrupt: should execute interrupt handler")]
    public void InterruptHandler()
    {
        var cpu = new AvrCpu(new ushort[0x8000], new AvrDataSpace());
        cpu.PC = 0x520;
        cpu.Data[94] = 0;
        cpu.Data[93] = 0x80; // SP <- 0x80
        cpu.Data[95] = 0b10000001; // SREG <- I------C
        AvrInterrupt.Raise(cpu, 5);
        Assert.Equal(4, cpu.Cycles);  // avr8js: 2; the datasheet's interrupt response time is 4 cycles
        Assert.Equal(5, cpu.PC);
        Assert.Equal(0x7E, cpu.Data[93]); // SP
        Assert.Equal(0x20, cpu.Data[0x80]); // Return address, low byte
        Assert.Equal(0x5, cpu.Data[0x7F]); // Return address, high byte
        Assert.Equal(0b00000001, cpu.Data[95]); // SREG: -------C
    }

    [Fact(DisplayName = "avrInterrupt: should push a 3-byte return address when running in 22-bit PC mode (issue #58)")]
    public void InterruptHandler22BitPc()
    {
        var cpu = new AvrCpu(new ushort[0x80000], new AvrDataSpace());
        Assert.True(cpu.Pc22Bits);

        cpu.PC = 0x10520;
        cpu.Data[94] = 0;
        cpu.Data[93] = 0x80; // SP <- 0x80
        cpu.Data[95] = 0b10000001; // SREG <- I------C

        AvrInterrupt.Raise(cpu, 5);
        Assert.Equal(5, cpu.Cycles); // avr8js: 2; the datasheet's interrupt response time is 5 cycles with a 22-bit PC
        Assert.Equal(5, cpu.PC);
        Assert.Equal(0x7D, cpu.Data[93]); // SP decrements by 3
        Assert.Equal(0x20, cpu.Data[0x80]); // Return address, low byte
        Assert.Equal(0x05, cpu.Data[0x7F]); // Return address, high byte
        Assert.Equal(0x1, cpu.Data[0x7E]); // Return address, extended byte
        Assert.Equal(0b00000001, cpu.Data[95]); // SREG: -------C
    }

    private static void RunCycles(AvrCpu cpu, int count)
    {
        for (int i = 0; i < count; ++i)
        {
            ++cpu.Cycles;
            cpu.Tick();
        }
    }
}
