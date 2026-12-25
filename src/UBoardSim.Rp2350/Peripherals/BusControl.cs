// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, sections 2.1.1 (bus fabric) and 12.15.4 (BUSCTRL); pico-sdk
// src/rp2350/hardware_regs (busctrl.h).

using UBoardSim.Rp2040.Peripherals;

namespace UBoardSim.Rp2350.Peripherals;

/// <summary>The crossbar's downstream ports in the order of the performance events: port n's are 4n (STALL_UPSTREAM),
/// 4n + 1 (STALL_DOWNSTREAM), 4n + 2 (ACCESS_CONTESTED), and 4n + 3 (ACCESS).</summary>
public enum BusPort
{
    SioProcessor1, SioProcessor0, Apb, FastPeripherals, Sram9, Sram8, Sram7, Sram6, Sram5, Sram4, Sram3, Sram2, Sram1,
    Sram0, XipOdd, XipEven, Rom,
}

/// <summary>
/// BUSCTRL: BUS_PRIORITY, which BUS_PRIORITY_ACK acknowledges at once, and the four 24-bit performance counters. While
/// PERFCTR_EN is set each counts the event its PERFSEL selects, and stays at its highest value; a write clears it. The
/// cores' accesses are counted, not the DMA's; the contested accesses are those of a core that wait for the other core's
/// (<see cref="CoreContest"/>), which are upstream stalls too. Every other stall is taken as a downstream one, which both stall
/// events count.
/// </summary>
public sealed class BusControl : IRpDevice
{
    const int Counters = 4, NoEvent = 0x1F, EventsPerPort = 4, StallUpstream = 0, Contested = 2, Access = 3;
    const uint CounterLimit = 0xFF_FFFF;
    uint priority, enable;
    readonly uint[] counts = new uint[Counters], events = [NoEvent, NoEvent, NoEvent, NoEvent];

    /// <summary>Called with BUS_PRIORITY when it is written.</summary>
    public Action<uint>? PriorityChanged { get; set; }

    /// <summary>Whether the counters are on, so that accesses must be reported.</summary>
    public bool Counting => 0 != enable;

    /// <summary>Counts one access to <paramref name="port"/> that stalled its master <paramref name="stallCycles"/>
    /// cycles.</summary>
    public void Count(BusPort port, int stallCycles)
    {
        for (int i = 0; Counters > i; ++i)
        {
            if ((uint)port != events[i] / EventsPerPort) continue;
            uint kind = events[i] % EventsPerPort;
            if (Contested == kind) continue;
            counts[i] = Math.Min(CounterLimit, counts[i] + (Access == kind ? 1 : (uint)stallCycles));
        }
    }

    /// <summary>Counts the wait of an access to <paramref name="port"/> for the other core's: an upstream stall for each of the
    /// <paramref name="accesses"/> it waited for, however long they were, as a Pico 2 W counts them. <paramref name="first"/>
    /// says whether it had not waited before.</summary>
    public void CountContested(BusPort port, int accesses, bool first)
    {
        for (int i = 0; Counters > i; ++i)
        {
            if ((uint)port != events[i] / EventsPerPort) continue;
            uint kind = events[i] % EventsPerPort;
            if (Contested == kind) counts[i] = Math.Min(CounterLimit, counts[i] + (first ? 1u : 0));
            else if (StallUpstream == kind) counts[i] = Math.Min(CounterLimit, counts[i] + (uint)accesses);
        }
    }

    /// <summary>The port an address is behind, for <paramref name="core"/>'s accesses, or null where none is.</summary>
    public static BusPort? Port(int core, uint address) => (address >> 28) switch
    {
        0x0 => BusPort.Rom,
        0x1 => 0 == (address & 8) ? BusPort.XipEven : BusPort.XipOdd,
        0x2 => 0x2008_0000 > address ? BusPort.Sram0 - (int)((address >> 2) & 3) - (0x2004_0000 > address ? 0 : 4)
            : 0x2008_1000 > address ? BusPort.Sram8 : BusPort.Sram9,
        0x4 => BusPort.Apb,
        0x5 => BusPort.FastPeripherals,
        0xD => 0 == core ? BusPort.SioProcessor0 : BusPort.SioProcessor1,
        _ => null,
    };

    public uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x00: return priority;
            case 0x04: return 1;
            case 0x08: return enable;
            case >= 0x0C and <= 0x28:
                uint index = (offset - 0x0C) / 8;
                return 0 == ((offset - 0x0C) & 4) ? counts[index] : events[index];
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
            case 0x08: enable = value & 1; break;
            case >= 0x0C and <= 0x28:
                uint index = (offset - 0x0C) / 8;
                if (0 == ((offset - 0x0C) & 4)) counts[index] = 0;
                else events[index] = value & 0x7F;
                break;
        }
    }
}
