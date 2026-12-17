// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, section 2.6.3 (XIP cache); pico-sdk src/rp2040/hardware_regs/include/hardware/regs/xip.h.

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>
/// The XIP cache's tags and XIP_CTRL: 16 KB, two-way set associative, 8-byte lines, so 1024 sets indexed by address
/// bits 3 to 12. Each access through the XIP window counts in CTR_ACC, and a cache hit also in CTR_HIT (both saturate
/// at 0xFFFFFFFF; a write clears them). The window's aliases follow the datasheet: 0x10000000 looks up and allocates,
/// 0x11000000 looks up only, 0x12000000 allocates without looking up, and 0x13000000 bypasses the cache; with CTRL.EN
/// clear nothing is looked up or allocated. A miss fills a way chosen at random, even when the other way of its set is
/// empty: on a Pico, after a flush, line A, then line B of the same set, then A again missed in about half the trials
/// (tools/measurements/rp_xip). The hardware's source of the choice is unknown; here it is a 16-bit linear feedback
/// shift register stepped at each fill. Only the tags are kept: data always comes from the flash. A core's access that reads the
/// flash stalls it <see cref="MissCycles"/> cycles of clk_sys, whatever the SSI's settings.
/// FLUSH invalidates every line at once, so STAT reads FIFO_EMPTY and FLUSH_READY (0x3), as measured on a Pico idle.
/// </summary>
public sealed class XipCache : IRpDevice
{
    /// <summary>The stall of a core's access that reads the flash, fitted to a Raspberry Pi Pico (see GAPS.md RP-1).
    /// </summary>
    public const int MissCycles = 73;
    const int Sets = 1024, Ways = 2;
    const uint Valid = 0x8000_0000;
    readonly uint[] tags = new uint[Sets * Ways];
    ushort replacement = 0xACE1;
    uint control = 3, hits, accesses, streamAddress, streamCount;

    public uint Hits => hits;

    public uint Accesses => accesses;

    bool Enabled => 0 != (control & 1);

    /// <summary>Counts an access to <paramref name="address"/> in the XIP window (0x10000000 to 0x13FFFFFF). Returns
    /// true when the access reads the flash (a miss, or an access that does not look up the cache).</summary>
    public bool Access(uint address)
    {
        if (uint.MaxValue != accesses) ++accesses;
        int alias = (int)((address >> 24) & 3);
        if (!Enabled || 3 == alias) return true;
        uint offset = address & 0xFF_FFFF;
        int set = (int)((offset >> 3) & (Sets - 1));
        uint tag = Valid | offset >> 13;
        int first = set * Ways;
        if (2 != alias)
        {
            for (int way = 0; Ways > way; ++way)
            {
                if (tag != tags[first + way]) continue;
                if (uint.MaxValue != hits) ++hits;
                return false;
            }
            if (1 == alias) return true;
        }
        // Allocate into a way chosen at random (a Galois LFSR, taps 16, 14, 13, and 11).
        int victim = replacement & 1;
        replacement = (ushort)(replacement >> 1 ^ (0 != victim ? 0xB400 : 0));
        tags[first + victim] = tag;
        return true;
    }

    /// <summary>Invalidates every line.</summary>
    public void Flush()
    {
        Array.Clear(tags);
    }

    public uint Read(uint offset) => offset switch
    {
        0x00 => control,
        // STAT: FIFO_EMPTY, and FLUSH_READY since a flush ends at once.
        0x08 => 0x3,
        0x0C => hits,
        0x10 => accesses,
        0x14 => streamAddress,
        0x18 => streamCount,
        _ => 0,
    };

    public void Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x00: control = value & 0xB; break;
            case 0x04: if (0 != (value & 1)) Flush(); break;
            case 0x0C: hits = 0; break;
            case 0x10: accesses = 0; break;
            case 0x14: streamAddress = value & 0xFFFF_FFFC; break;
            case 0x18: streamCount = value & 0x3F_FFFF; break;
        }
    }
}
