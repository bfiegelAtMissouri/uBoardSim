// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, section 2.1.1 (AHB-Lite crossbar); RP2350 Datasheet, section 2.1.1 (bus priority).

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>The bus masters that wait for one another: a core, and the DMA's read and write masters.</summary>
public enum BusMaster : byte
{
    Core, DmaRead, DmaWrite,
}

/// <summary>A bus that knows the crossbar port behind each address.</summary>
public interface IBusPorts
{
    /// <summary>The number of the downstream port behind <paramref name="address"/>, or -1 where masters never meet.</summary>
    int PortOf(uint address);
}

/// <summary>
/// The crossbar's downstream ports as the DMA and the cores share them: each port takes one access at a time, and of two
/// masters that ask in the same cycle, the one of higher BUS_PRIORITY goes first, else the one the port did not serve last.
/// After the port has stood idle, the RP2350 prefers a core to the DMA and the DMA's read to its write; the RP2040 prefers the
/// DMA's write to its read, and between a core and the DMA still the one it did not serve last. The APB's port knows no
/// priorities, and the AHB peripherals' port only the cores'. These rules give the times of a Pico and a Pico 2 W (tools/measurements/rp_dma_bus).
/// Only accesses made while the DMA runs without waiting for a peripheral are kept here: the cores do not wait for each
/// other, nor for the DMA in their instruction fetches.
/// </summary>
/// <param name="rp2350">Whether the chip is an RP2350.</param>
/// <param name="apbPort">The number of the APB's port.</param>
/// <param name="ahbPort">The number of the AHB peripherals' port.</param>
public sealed class BusArbiter(bool rp2350, int apbPort = -1, int ahbPort = -1)
{
    const int Ports = 32;
    readonly ulong[] freeAt = new ulong[Ports];
    readonly BusMaster[] servedLast = new BusMaster[Ports];

    /// <summary>The cycle each core's last access left the bus in, before which its next one, perhaps of the same instruction,
    /// does not start.</summary>
    public ulong[] CoreFree { get; } = new ulong[2];

    /// <summary>The DMA while its channels run without waiting for a peripheral, so that the cores may meet it; else null.</summary>
    public Dma? Runner { get; set; }

    /// <summary>Called when a DMA channel raises an interrupt.</summary>
    public Action? InterruptRaised { get; init; }

    /// <summary>BUS_PRIORITY: bit 0 core 0's, bit 4 core 1's, bit 8 the DMA's reads', and bit 12 its writes' level.</summary>
    public uint Priority { get; set; }

    bool High(BusMaster master, int core, int port) => apbPort != port && (ahbPort != port || BusMaster.Core == master) && 0 != (Priority >> master switch
    {
        BusMaster.DmaRead => 8,
        BusMaster.DmaWrite => 12,
        _ => 4 * core,
    } & 1);

    /// <summary>The first cycle from <paramref name="cycle"/> on in which <paramref name="port"/> is free.</summary>
    public ulong FreeFrom(int port, ulong cycle) => 0 > port ? cycle : Math.Max(cycle, freeAt[port]);

    /// <summary>Gives <paramref name="port"/> to a master for <paramref name="cycles"/> cycles.</summary>
    public void Take(int port, BusMaster master, ulong cycle, int cycles)
    {
        if (0 > port) return;
        freeAt[port] = cycle + (ulong)cycles;
        servedLast[port] = master;
    }

    /// <summary>Whether <paramref name="first"/> goes before <paramref name="second"/>, both asking for the free
    /// <paramref name="port"/> in <paramref name="cycle"/>.</summary>
    public bool Prefers(BusMaster first, BusMaster second, int port, ulong cycle, int core = 0)
    {
        bool firstHigh = High(first, core, port), secondHigh = High(second, core, port);
        if (firstHigh != secondHigh) return firstHigh;
        bool withCore = BusMaster.Core == first || BusMaster.Core == second;
        if (freeAt[port] == cycle || (withCore && !rp2350))
        {
            if (servedLast[port] == first) return false;
            if (servedLast[port] == second) return true;
        }
        return BusMaster.Core == first || (BusMaster.Core != second && rp2350 == (BusMaster.DmaRead == first));
    }
}
