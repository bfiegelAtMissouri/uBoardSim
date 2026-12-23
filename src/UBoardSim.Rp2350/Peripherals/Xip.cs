// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, section 4.4 (external flash and PSRAM, XIP) and appendix D.10 (erratum E11); pico-sdk
// src/rp2350/hardware_regs (xip.h, xip_aux.h).

using UBoardSim.Rp2040.Peripherals;

namespace UBoardSim.Rp2350.Peripherals;

/// <summary>
/// The XIP subsystem in front of the QMI: the cache, XIP_CTRL, the streaming read, and XIP_AUX. The cache is 16 KB,
/// two-way set associative, with 8-byte lines: 1024 sets indexed by address bits 3 to 12, and tags of bits 13 to 25. A
/// line is invalid, clean, dirty, or pinned, and keeps its own copy of the data. A miss fills a way chosen at random,
/// even when the other way of its set is empty; when the choice falls on a pinned line, the access goes to the QMI and
/// allocates nothing. On a Pico 2 W (tools/measurements/rp2350_bus) line A was gone after A, then B of the same set, in
/// 442 to 532 of 1000 trials from an empty set, and with one way pinned a line read once missed again in 472 to 539.
/// The hardware's source of the choice is unknown; here it is a 16-bit linear feedback shift register.
/// <para>
/// CTR_ACC counts the accesses that look up the cache and CTR_HIT those that hit, so neither counts the uncached
/// windows or, with the cache off, any access (measured). A write to a line of a read-only window (CTRL.WRITABLE_M0,
/// WRITABLE_M1) counts and allocates as a read does and changes nothing, in a pinned line too (measured). Dirty lines
/// of a writable window hold their data until they are evicted or cleaned, when it is lost: no memory that takes writes
/// is modeled behind the QMI. Writes at 0x18000000 to 0x1BFFFFFF maintain the cache by the 3 low address bits.
/// </para>
/// <para>
/// A nonzero write to STREAM_CTR streams that many words from STREAM_ADDR into the 2-entry FIFO, each when the QMI has
/// read it, STREAM_ADDR advancing and STREAM_CTR counting down; a write of 0 halts the stream. The flash is read at the
/// address's offset, without the QMI's address translation (unverified). STREAM_ADDR keeps bits 2 to 25: a Pico 2 W read
/// 0x00000108 back after a stream from 0x10000100 had taken two words.
/// </para>
/// </summary>
public sealed class Xip
{
    enum LineState : byte
    {
        Invalid, Clean, Dirty, Pinned,
    }

    public const int CacheSize = 0x4000;
    const int Sets = 1024, Ways = 2, LineSize = 8, StreamDepth = 2;
    const uint WindowMask = 0x03FF_FFFF, ChipSelectSize = 0x0100_0000, WaySize = 0x2000;
    const uint EnableSecure = 1, PowerDown = 8, NoUncachedSecure = 0x10, NoUntranslatedSecure = 0x40, SplitWays = 0x200,
        WritableM0 = 0x400, WritableM1 = 0x800;

    /// <summary>How long after the last access to the QMI a stream goes on (the data sheet).</summary>
    const int StreamCooldownCycles = 9;
    readonly uint[] tags = new uint[Sets * Ways];
    readonly LineState[] states = new LineState[Sets * Ways];
    readonly byte[] data = new byte[CacheSize];
    readonly RegisterBlock registers = new(RegisterTables.Xip);
    readonly Queue<uint> stream = new();
    readonly Qmi qmi;
    ushort replacement = 0xACE1;
    uint hits, accesses;

    /// <summary>When the stream could start its next word, and when the word under way arrives (0 for none).</summary>
    ulong streamStart, streamWordReady;

    public Xip(Qmi qmi)
    {
        this.qmi = qmi;
        Control = new ControlRegisters(this);
        Aux = new AuxRegisters(this);
    }

    /// <summary>The current cycle of clk_sys, which times a stream; null gives its words at once.</summary>
    public Func<ulong>? Cycle { get; init; }

    /// <summary>XIP_CTRL at 0x400C8000.</summary>
    public IRpDevice Control { get; }

    /// <summary>XIP_AUX at 0x50500000.</summary>
    public IRpDevice Aux { get; }

    /// <summary>DREQ_XIP_STREAM.</summary>
    public bool StreamDreqReady
    {
        get
        {
            Fill();
            return 0 < stream.Count;
        }
    }

    bool CacheEnabled => 0 != (registers[0x00] & EnableSecure);

    /// <summary>Whether <paramref name="address"/>, in 0x10000000 to 0x1FFFFFFF, is in the cached window.</summary>
    static bool IsCachedWindow(uint address) => 0 == (address & 0x0C00_0000);

    /// <summary>The line that holds a window offset, or -1.</summary>
    int Find(uint offset)
    {
        int first = Ways * (int)((offset / LineSize) % Sets);
        uint tag = offset / WaySize;
        int ways = 0 != (registers[0x00] & SplitWays) ? 1 : Ways;
        for (int way = 0; ways > way; ++way)
            if (LineState.Invalid != states[first + way] && tag == tags[first + way]) return first + way;
        return -1;
    }

    /// <summary>The line maintenance by set and way selects: address bits 3 to 12 the set and bit 13 the way.</summary>
    static int Select(uint offset) => Ways * (int)((offset / LineSize) % Sets) + (int)((offset / WaySize) & 1);

    /// <summary>A byte as a read of <paramref name="address"/> gives it. Returns null where the access faults.</summary>
    byte? Peek(uint address)
    {
        uint offset = address & WindowMask;
        uint control = registers[0x00];
        switch ((address >> 26) & 3)
        {
            case 0:
                if (!CacheEnabled) break;
                int line = Find(offset);
                if (0 <= line) return data[line * LineSize + (int)(offset % LineSize)];
                break;
            case 1:
                if (0 != (control & NoUncachedSecure)) return null;
                break;
            case 2: return 0;
            default:
                if (0 != (control & NoUntranslatedSecure)) return null;
                uint storage = offset % ChipSelectSize;
                return ChipSelectSize > offset && storage < (uint)qmi.Flash.Data.Length ? qmi.Flash.Data[storage] : (byte)0xFF;
        }
        return Memory(offset);
    }

    /// <summary>What a read of <paramref name="size"/> bytes gives, after <see cref="Access"/> where the read is a
    /// master's; it changes nothing. Returns null where the access faults.</summary>
    public uint? Read(uint address, int size)
    {
        if (IsCachedWindow(address) && CacheEnabled && Find(address & WindowMask) is >= 0 and int line)
        {
            int at = line * LineSize + (int)(address % LineSize);
            return size switch { 1 => data[at], 2 => BitConverter.ToUInt16(data, at), _ => BitConverter.ToUInt32(data, at) };
        }
        uint value = 0;
        for (int i = 0; size > i; ++i)
        {
            if (Peek(address + (uint)i) is not byte part) return null;
            value |= (uint)part << (8 * i);
        }
        return value;
    }

    /// <summary>Drops the line of a flash address that a debugger has written.</summary>
    public void Forget(uint offset)
    {
        int line = Find(offset);
        if (0 <= line && LineState.Pinned != states[line]) states[line] = LineState.Invalid;
    }

    /// <summary>What the QMI reads at a window offset: the flash on chip select 0, nothing on chip select 1; null
    /// above both.</summary>
    byte? Memory(uint offset) => ChipSelectSize > offset ? qmi.ReadXip(offset)
        : 2 * ChipSelectSize > offset ? (byte)0xFF : null;

    /// <summary>A bus access of <paramref name="size"/> bytes to 0x10000000 to 0x17FFFFFF or the untranslated window:
    /// looks up the cache, allocates and counts, and returns the cycles it stalls its master from cycle
    /// <paramref name="now"/>, or 0 when that is null.</summary>
    public int Access(uint address, int size, ulong? now)
    {
        uint offset = address & WindowMask;
        if (2 == ((address >> 26) & 3)) return 0;
        if (!IsCachedWindow(address) || !CacheEnabled)
            return 2 * ChipSelectSize <= offset ? 0 : qmi.TransferCycles(offset, size, now);
        int found = Find(offset);
        if (0 > found && 2 * ChipSelectSize <= offset) return 0;
        if (uint.MaxValue != accesses) ++accesses;
        if (0 <= found)
        {
            if (uint.MaxValue != hits) ++hits;
            return 0;
        }
        int victim = Ways * (int)((offset / LineSize) % Sets);
        if (0 == (registers[0x00] & SplitWays))
        {
            // A Galois LFSR, taps 16, 14, 13, and 11.
            int way = replacement & 1;
            replacement = (ushort)(replacement >> 1 ^ (0 != way ? 0xB400 : 0));
            victim += way;
        }
        uint lineOffset = offset & ~(uint)(LineSize - 1);
        if (LineState.Pinned == states[victim]) return qmi.TransferCycles(offset, size, now);
        states[victim] = LineState.Clean;
        tags[victim] = offset / WaySize;
        for (uint i = 0; LineSize > i; ++i) data[victim * LineSize + (int)i] = Memory(lineOffset + i) ?? 0;
        return qmi.TransferCycles(lineOffset, LineSize, now);
    }

    /// <summary>A write of the low <paramref name="size"/> bytes of <paramref name="value"/>, after
    /// <see cref="Access"/>. Returns false where the access faults.</summary>
    public bool Write(uint address, uint value, int size)
    {
        uint offset = address & WindowMask;
        if (2 == ((address >> 26) & 3))
        {
            Maintain(offset);
            return true;
        }
        if (Peek(address) is null) return false;
        if (!IsCachedWindow(address) || !CacheEnabled) return true;
        uint writable = ChipSelectSize > offset ? WritableM0 : 2 * ChipSelectSize > offset ? WritableM1 : 0;
        if (0 != writable && 0 == (registers[0x00] & writable)) return true;
        int line = Find(offset);
        if (0 > line) return true;
        for (int i = 0; size > i; ++i) data[line * LineSize + (int)(offset % LineSize) + i] = (byte)(value >> (8 * i));
        if (LineState.Clean == states[line]) states[line] = LineState.Dirty;
        return true;
    }

    void Maintain(uint offset)
    {
        const uint invalidateWay = 0, cleanWay = 1, invalidateAddress = 2, cleanAddress = 3, pin = 7;
        int selected = Select(offset), found = Find(offset);
        switch (offset % LineSize)
        {
            case invalidateWay: states[selected] = LineState.Invalid; break;
            case cleanWay:
                if (LineState.Dirty != states[selected]) break;
                states[selected] = LineState.Clean;
                // Erratum E11: cleaning a dirty line by set and way gives it the tag of the maintenance write.
                tags[selected] = offset / WaySize;
                break;
            case invalidateAddress:
                if (0 <= found) states[found] = LineState.Invalid;
                break;
            case cleanAddress:
                if (0 <= found && LineState.Dirty == states[found]) states[found] = LineState.Clean;
                break;
            case pin:
                if (0 <= found) states[found] = LineState.Invalid;
                states[selected] = LineState.Pinned;
                tags[selected] = offset / WaySize;
                break;
        }
    }

    /// <summary>Moves the words the QMI has read by now into the FIFO.</summary>
    void Fill()
    {
        while (StreamDepth > stream.Count && 0 != registers[0x18])
        {
            uint address = registers[0x14], offset = address & 0x00FF_FFFC;
            if (Cycle?.Invoke() is ulong now)
            {
                if (0 == streamWordReady)
                    streamWordReady = streamStart + (ulong)qmi.StreamCycles(address & WindowMask, streamStart, StreamCooldownCycles);
                if (now < streamWordReady) return;
                streamStart = streamWordReady;
            }
            byte[] flash = qmi.Flash.Data;
            stream.Enqueue(offset + 3 < flash.Length ? BitConverter.ToUInt32(flash, (int)offset) : 0xFFFF_FFFF);
            streamWordReady = 0;
            registers[0x14] = (address + 4) & 0x03FF_FFFC;
            registers[0x18] -= 1;
        }
    }

    uint Pop()
    {
        Fill();
        if (StreamDepth == stream.Count) streamStart = Cycle?.Invoke() ?? 0;
        uint value = 0 < stream.Count ? stream.Dequeue() : 0;
        Fill();
        return value;
    }

    sealed class ControlRegisters(Xip xip) : IRpDevice, IRpReadEffects
    {
        public bool ReadHasEffects(uint offset) => 0x1C == offset;

        public uint Read(uint offset)
        {
            xip.Fill();
            return offset switch
            {
                // STAT: FIFO_FULL, FIFO_EMPTY, and bit 0, which reads 1 on a Pico 2 W.
                0x08 => 1u | (StreamDepth == xip.stream.Count ? 4u : 0) | (0 == xip.stream.Count ? 2u : 0),
                0x0C => xip.hits,
                0x10 => xip.accesses,
                0x1C => xip.Pop(),
                _ => xip.registers.Read(offset),
            };
        }

        public void Write(uint offset, uint value)
        {
            switch (offset)
            {
                case 0x00:
                    // POWER_DOWN forces both enables to 0.
                    xip.registers.Write(offset, 0 != (value & PowerDown) ? value & ~3u : value);
                    break;
                case 0x0C: xip.hits = 0; break;
                case 0x10: xip.accesses = 0; break;
                case 0x14: xip.registers.Write(offset, value & 0x03FF_FFFC); break;
                case 0x18:
                    xip.streamWordReady = 0;
                    xip.streamStart = xip.Cycle?.Invoke() ?? 0;
                    xip.registers.Write(offset, value);
                    xip.Fill();
                    break;
                default: xip.registers.Write(offset, value); break;
            }
        }
    }

    sealed class AuxRegisters(Xip xip) : IRpDevice, IRpReadEffects
    {
        public bool ReadHasEffects(uint offset) => 0x00 == offset || 0x08 == offset;

        public uint Read(uint offset) => offset switch
        {
            0x00 => xip.Pop(),
            0x08 => xip.qmi.Read(0x08),
            _ => 0,
        };

        public void Write(uint offset, uint value)
        {
            if (0x04 == offset) xip.qmi.Write(0x04, value);
        }
    }
}
