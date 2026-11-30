// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp-periph/src/rmt.rs), Copyright (c) 2026 Joakim Eriksson, Alice, and Mattia Fiumara, MIT
// License.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The remote control peripheral's four transmit channels, playing symbols from channel RAM (48 words per block) at the
/// APB clock divided by the channel divider. A finished frame raises TX_END and is reported as WS2812 bits (a symbol whose
/// high time exceeds its low time is a 1), which is how a NeoPixel reads it. The receive channels are register memory.
/// </summary>
public sealed class Rmt : IEspDevice
{
    public const int MemoryWords = 48;
    const int Channels = 4;
    const int MaxFrameBits = 24 * 4096;

    sealed class TxChannel
    {
        public uint Conf0, TxLimit, Carrier;
        public bool Running, MemoryEmpty, EndPending;
        public int ReadIndex, WriteIndex, SinceThreshold, LoopCount;
        public long TicksOwed;
        public readonly List<bool> Bits = [];
    }

    readonly TxChannel[] channel = [new(), new(), new(), new()];
    readonly uint[] memory = new uint[MemoryWords * 8];
    readonly RegRam other = new();
    uint interruptRaw, interruptEnable, systemConf;

    /// <summary>Called when a channel finishes a frame, with the channel and the bits it sent, while the GPIO matrix
    /// still routes the channel to its pin.</summary>
    public Action<int, bool[]>? FrameSent { get; set; }

    public ulong InterruptSources => 0 != (interruptRaw & interruptEnable) ? 1ul : 0ul;

    public ClockDomain? Clock => ClockDomain.Apb;

    public ulong? NextDeadline
    {
        get
        {
            ulong? best = null;
            foreach (var c in channel)
            {
                if (!c.Running) continue;
                ulong wait = 0 > c.TicksOwed ? (ulong)-c.TicksOwed : 1;
                if (best is null || wait < best) best = wait;
            }
            return best;
        }
    }

    public uint Read(uint offset)
    {
        switch (offset)
        {
            case >= 0x20 and <= 0x2C:
                // TX_START, MEM_RD_RST, APB_MEM_RST, TX_STOP, CONF_UPDATE and AFIFO_RST read as zero.
                return channel[(offset - 0x20) / 4].Conf0 & ~(1u << 0 | 1u << 1 | 1u << 2 | 1u << 7 | 1u << 23 | 1u << 24);
            case >= 0x50 and <= 0x5C:
            {
                int n = (int)((offset - 0x50) / 4);
                var c = channel[n];
                return (uint)(c.WriteIndex + n * MemoryWords) << 11 | (c.MemoryEmpty ? 1u << 25 : 0) | (c.Running ? 2u << 22 : 0);
            }
            case 0x70: return interruptRaw;
            case 0x74: return interruptRaw & interruptEnable;
            case 0x78: return interruptEnable;
            case >= 0x80 and <= 0x8C: return channel[(offset - 0x80) / 4].Carrier;
            case >= 0xA0 and <= 0xAC: return channel[(offset - 0xA0) / 4].TxLimit;
            case 0xC0: return systemConf;
            case 0xCC: return 0x0210_1271;
            case >= 0x800 and <= 0xBFC: return memory[(offset - 0x800) / 4];
            default: return other.Read(offset);
        }
    }

    public WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case <= 0x0C:
            {
                // The FIFO window: each write fills the next word of the channel's RAM.
                int n = (int)(offset / 4);
                var c = channel[n];
                if (MemoryWords > c.WriteIndex) memory[n * MemoryWords + c.WriteIndex++] = value;
                break;
            }
            case >= 0x20 and <= 0x2C:
            {
                var c = channel[(offset - 0x20) / 4];
                // TX_STOP is a command, not state: a read-modify-write after a stop must not stop the next start.
                c.Conf0 = value & ~(1u << 7);
                if (0 != (value & (1u << 2))) c.WriteIndex = 0;
                if (0 != (value & (1u << 1))) { c.ReadIndex = 0; c.MemoryEmpty = false; c.EndPending = false; }
                if (0 != (value & 1u))
                {
                    c.Running = true;
                    c.ReadIndex = 0;
                    c.MemoryEmpty = false;
                    c.EndPending = false;
                    c.SinceThreshold = 0;
                    c.TicksOwed = 0;
                    c.LoopCount = 0;
                    c.Bits.Clear();
                }
                if (0 != (value & (1u << 7))) c.Running = false;
                break;
            }
            case 0x78: interruptEnable = value; break;
            case 0x7C: interruptRaw &= ~value; break;
            case >= 0x80 and <= 0x8C: channel[(offset - 0x80) / 4].Carrier = value; break;
            case >= 0xA0 and <= 0xAC:
            {
                var c = channel[(offset - 0xA0) / 4];
                c.TxLimit = value & ~(1u << 20);
                if (0 != (value & (1u << 20))) c.LoopCount = 0;
                break;
            }
            case 0xC0: systemConf = value; break;
            case >= 0x800 and <= 0xBFC: memory[(offset - 0x800) / 4] = value; break;
            default: other.Write(offset, value); break;
        }
        return WriteEffect.None;
    }

    public void Tick(ulong ticks)
    {
        for (int n = 0; Channels > n; ++n)
            if (channel[n].Running) TickChannel(n, (long)ticks);
    }

    void TickChannel(int n, long ticks)
    {
        var c = channel[n];
        c.TicksOwed += ticks;
        long divider = Math.Max(1, (c.Conf0 >> 8) & 0xFF);
        int blockWords = (int)Math.Max(1, (c.Conf0 >> 16) & 0xF) * MemoryWords;
        int baseWord = n * MemoryWords;
        bool continuous = 0 != (c.Conf0 & (1u << 3));
        bool repeats = 0 != (c.Conf0 & (1u << 3 | 1u << 4));
        for (int guard = 0; (0 < c.TicksOwed || (0 == c.TicksOwed && c.EndPending)) && 4096 > guard; ++guard)
        {
            if (c.EndPending)
            {
                c.EndPending = false;
                if (continuous)
                {
                    bool progressed = 0 != c.ReadIndex;
                    c.Bits.Clear();
                    c.ReadIndex = 0;
                    if (0 != (c.TxLimit & (1u << 19)))
                    {
                        ++c.LoopCount;
                        if (c.LoopCount >= Math.Max(1, (int)((c.TxLimit >> 9) & 0x3FF)))
                        {
                            interruptRaw |= 1u << (12 + n);
                            c.LoopCount = 0;
                            if (0 != (c.TxLimit & (1u << 21))) { c.Running = false; break; }
                        }
                    }
                    if (!progressed) { c.TicksOwed = 0; break; }
                    continue;
                }
                c.Running = false;
                interruptRaw |= 1u << n;
                if (MaxFrameBits >= c.Bits.Count) FrameSent?.Invoke(n, c.Bits.ToArray());
                c.Bits.Clear();
                break;
            }
            if (blockWords > memory.Length - baseWord || (c.ReadIndex >= blockWords && !repeats))
            {
                c.Running = false;
                c.MemoryEmpty = true;
                interruptRaw |= 1u << (4 + n);
                break;
            }
            if (0 != c.ReadIndex && 0 == c.ReadIndex % blockWords && continuous) c.Bits.Clear();
            uint symbol = memory[baseWord + c.ReadIndex % blockWords];
            long duration0 = symbol & 0x7FFF, duration1 = (symbol >> 16) & 0x7FFF;
            bool level0 = 0 != (symbol & 0x8000), level1 = 0 != (symbol & 0x8000_0000);
            if (0 == duration0)
            {
                c.EndPending = true;
                continue;
            }
            long high = (level0 ? duration0 : 0) + (level1 ? duration1 : 0);
            long low = (level0 ? 0 : duration0) + (level1 ? 0 : duration1);
            if (MaxFrameBits >= c.Bits.Count) c.Bits.Add(high > low);
            c.TicksOwed -= (duration0 + duration1) * divider;
            ++c.ReadIndex;
            ++c.SinceThreshold;
            uint threshold = c.TxLimit & 0x1FF;
            if (0 != threshold && c.SinceThreshold >= threshold)
            {
                c.SinceThreshold = 0;
                interruptRaw |= 1u << (8 + n);
            }
            c.EndPending = 0 == duration1;
        }
    }
}
