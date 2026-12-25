// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, sections 2.1.1.2 (bus performance counters) and 2.1.5; pico-sdk
// src/rp2040/hardware_regs (busctrl.h).

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>The crossbar's downstream ports, whose completed accesses the performance counters count: PERFSEL selects
/// port n's contested accesses with 2n and all its accesses with 2n + 1.</summary>
public enum BusPort
{
    Apb, FastPeripherals, Sram5, Sram4, Sram3, Sram2, Sram1, Sram0, Xip, Rom,
}

/// <summary>
/// BUSCTRL: BUS_PRIORITY, which BUS_PRIORITY_ACK acknowledges at once, and the four 24-bit performance counters, each
/// counting the accesses its PERFSEL selects and staying at its highest value; a write clears a counter. The contested
/// events count the cores' accesses that wait for each other (<see cref="CoreContest"/>), not those that wait for the DMA.
/// </summary>
public sealed class BusControl : IRpDevice
{
    const int Counters = 4, NoEvent = 0x1F;
    const uint CounterLimit = 0xFF_FFFF;
    uint priority;
    readonly uint[] counts = new uint[Counters], events = [NoEvent, NoEvent, NoEvent, NoEvent];

    /// <summary>Called with BUS_PRIORITY when it is written.</summary>
    public Action<uint>? PriorityChanged { get; set; }

    /// <summary>Whether a counter's event can happen, so that accesses must be reported.</summary>
    public bool Counting { get; private set; }

    /// <summary>Counts one access to <paramref name="port"/>.</summary>
    public void Count(BusPort port)
    {
        for (int i = 0; Counters > i; ++i)
            if (2 * (uint)port + 1 == events[i] && CounterLimit > counts[i]) ++counts[i];
    }

    /// <summary>Counts one access to <paramref name="port"/> that waited for another master's.</summary>
    public void CountContested(BusPort port)
    {
        for (int i = 0; Counters > i; ++i)
            if (2 * (uint)port == events[i] && CounterLimit > counts[i]) ++counts[i];
    }

    public uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x00: return priority;
            case 0x04: return 1;
            case >= 0x08 and <= 0x24:
                uint index = (offset - 0x08) / 8;
                return 0 == (offset & 4) ? counts[index] : events[index];
            default: return 0;
        }
    }

    public void Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x00:
                priority = value & 0x1111;
                PriorityChanged?.Invoke(priority);
                break;
            case >= 0x08 and <= 0x24:
                uint index = (offset - 0x08) / 8;
                if (0 == (offset & 4)) counts[index] = 0;
                else events[index] = value & NoEvent;
                Counting = Array.Exists(events, selected => 2 * (uint)BusPort.Rom + 1 >= selected && 0 != (selected & 1));
                break;
        }
    }
}
