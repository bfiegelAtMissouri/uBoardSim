// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, section 2.1.6 (atomic register access and the global exclusive monitor).

namespace UBoardSim.Rp2350;

/// <summary>
/// The global exclusive monitor of the SRAM: one reservation for each core, of 16 aligned bytes. An exclusive read in SRAM
/// makes it; an exclusive write by the same core uses it up, and a write into it by the other core or the DMA ends it and
/// sends the core that held it an event (WFE's on an Arm core, H3.BLOCK's unblock signal on a RISC-V one).
/// </summary>
public sealed class ExclusiveMonitor
{
    /// <summary>The DMA's number as a writer; the cores are 0 and 1.</summary>
    public const int Dma = 2;

    const uint GranuleMask = ~15u;
    readonly uint?[] reservations = new uint?[2];

    /// <summary>True while a core holds a reservation: writes need to be reported only then.</summary>
    public bool Reserved { get; private set; }

    /// <summary>Called with a core that loses its reservation to another's write.</summary>
    public Action<int>? Lost { get; set; }

    static bool Supports(uint address) => address - 0x2000_0000 < Rp2350Bus.SramSize;

    /// <summary>An exclusive read by <paramref name="core"/>. False where the memory takes no exclusive accesses, which
    /// leaves the core without a reservation.</summary>
    public bool Read(int core, uint address)
    {
        bool supported = Supports(address);
        reservations[core] = supported ? address & GranuleMask : null;
        Update();
        return supported;
    }

    /// <summary>An exclusive write by <paramref name="core"/>, which ends its reservation. True if it held one for
    /// <paramref name="address"/>.</summary>
    public bool Write(int core, uint address)
    {
        bool held = reservations[core] == (address & GranuleMask);
        reservations[core] = null;
        Update();
        return held;
    }

    /// <summary>A write that <paramref name="writer"/> (a core or <see cref="Dma"/>) made at <paramref name="address"/>.
    /// </summary>
    public void Written(int writer, uint address)
    {
        for (int core = 0; 2 > core; ++core)
        {
            if (core == writer || reservations[core] != (address & GranuleMask)) continue;
            reservations[core] = null;
            Update();
            Lost?.Invoke(core);
        }
    }

    void Update() => Reserved = null != reservations[0] || null != reservations[1];
}
