// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Rp2350;

namespace UBoardSim.Tests;

/// <summary>The RP2350's bus wait states, as tools/measurements/rp2350_bus measured them on a Pico 2 W, and BUSCTRL's
/// performance counters.</summary>
public class Rp2350BusTests
{
    const uint CounterEnable = 0x4006_8008, Counter0 = 0x4006_800C, Event0 = 0x4006_8010, Counter1 = 0x4006_8014,
        Event1 = 0x4006_8018;

    static CoreBus Core(Rp2350Chip chip) => new(chip.Bus, 0) { Clocks = chip.Clocks };

    [Theory(DisplayName = "RP2350: an APB read takes 3 cycles, a write 4, an atomic write to a UART, SPI, or I2C register 6, and the USB RAM's read 2")]
    [InlineData(0x400B_0028u, false, 2)]
    [InlineData(0x400D_800Cu, true, 3)]
    [InlineData(0x400D_A00Cu, true, 3)]
    [InlineData(0x4007_2024u, true, 5)]
    [InlineData(0x4008_2010u, true, 5)]
    [InlineData(0x4009_2030u, true, 5)]
    [InlineData(0x4007_0024u, true, 3)]
    [InlineData(0x400E_0000u, false, 2)]
    [InlineData(0x5010_0F00u, false, 1)]
    [InlineData(0x5010_0F00u, true, 0)]
    [InlineData(0x5000_02C0u, false, 0)]
    [InlineData(0x2000_0000u, false, 0)]
    [InlineData(0x2008_0100u, true, 0)]
    [InlineData(0xD000_0004u, false, 0)]
    public void WaitStates(uint address, bool write, int expected) =>
        Assert.Equal(expected, Core(new Rp2350Chip()).AccessWaitCycles(address, 4, write));

    [Fact(DisplayName = "RP2350: BUSCTRL counts a port's accesses and stall cycles while PERFCTR_EN is set")]
    public void PerformanceCounters()
    {
        const uint apbStallDownstream = 9, apbAccess = 11, sram3Access = 43;
        var bus = Core(new Rp2350Chip());
        uint Read(uint address)
        {
            bus.AccessWaitCycles(address, 4, false);
            return bus.Read32(address);
        }
        bus.Write32(Event0, apbAccess);
        bus.Write32(Event1, apbStallDownstream);
        Read(0x400B_0028);
        Assert.Equal((0u, 0u), (bus.Read32(Counter0), bus.Read32(Counter1)));
        bus.Write32(CounterEnable, 1);
        for (int i = 0; 5 > i; ++i) Read(0x400B_0028);
        Read(0x2000_0000);
        Assert.Equal((5u, 10u), (bus.Read32(Counter0), bus.Read32(Counter1)));
        bus.Write32(Counter0, 0x1234);
        Assert.Equal(0u, bus.Read32(Counter0));
        bus.Write32(Event0, sram3Access);
        for (uint i = 0; 8 > i; ++i) Read(0x2000_0000 + 4 * i);
        Read(0x2004_000C);                                    // SRAM7
        Assert.Equal(2u, bus.Read32(Counter0));
        Assert.Equal(1u, bus.Read32(0x4006_8004));            // BUS_PRIORITY_ACK
    }
}
