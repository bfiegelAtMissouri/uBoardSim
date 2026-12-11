// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The ESP32-S2's remote control peripheral (ESP-IDF soc/esp32s2/register/soc/rmt_reg.h) as a transmitter: four
/// channels, each with a 64-word block of the channel RAM at +0x400 (CHnCONF0's MEM_SIZE takes the following blocks
/// too), written there directly or through the CHnDATA window. TX_START plays the channel's symbols from the start of
/// its memory at the APB clock (REF_ALWAYS_ON set, taken as 80 MHz) or the 1 MHz REF_TICK, divided by DIV_CNT (0 is
/// 256). A symbol with a zero duration ends the frame with TX_END; with TX_CONTI_MODE the frame repeats, raising
/// TX_LOOP after TX_LOOP_NUM repeats when TX_LOOP_CNT_EN is set. Every TX_LIM symbols raise TX_THR_EVENT; with
/// APB_CONF's MEM_TX_WRAP_EN the channel wraps to the start of its memory, and otherwise running off its end raises
/// CHn_ERR. A finished frame is reported as WS2812 bits (a symbol whose high time exceeds its low time is a 1), which is
/// how a NeoPixel reads it. Reception, the carrier, the idle level, and the TX_SIM synchronization are not modeled.
/// </summary>
public sealed class Esp32S2Rmt : IEspDevice
{
    public const int MemoryWords = 64;
    const int Channels = 4;
    const int MaxFrameBits = 24 * 4096;
    const uint IntRaw = 0x50, IntStatus = 0x54, IntEnable = 0x58, IntClear = 0x5C, ApbConf = 0x80, Date = 0xFC;
    const uint MemoryBase = 0x400;

    sealed class Channel
    {
        public bool Running, MemoryEmpty, EndPending;
        public int ReadIndex, WriteIndex, SinceThreshold, LoopCount;
        public long TicksOwed;
        public readonly List<bool> Bits = [];
    }

    readonly Channel[] channel = [new(), new(), new(), new()];
    readonly uint[] memory = new uint[MemoryWords * Channels];
    readonly RegRam registers = new();
    uint interruptRaw, interruptEnable;

    /// <summary>The GPIO matrix output signal of channel 0 (ESP-IDF soc/esp32s2/include/soc/gpio_sig_map.h
    /// RMT_SIG_OUT0_IDX); the others follow.</summary>
    public const int TxSignal0 = 87;

    /// <summary>Called when a channel finishes a frame, with the channel and the bits it sent.</summary>
    public Action<int, bool[]>? FrameSent { get; set; }

    public Esp32S2Rmt()
    {
        // The header's reset values: CHnCONF0 (DIV_CNT 2, IDLE_THRES 4096, MEM_SIZE 1, the carrier bits), CHnCONF1
        // (MEM_OWNER, RX_FILTER_THRES 15), the carrier duty, TX_LIM, and APB_CONF's MEM_CLK_FORCE_ON.
        for (uint n = 0; Channels > n; ++n)
        {
            registers.Write(0x10 + 8 * n, 0x3910_0002);
            registers.Write(0x14 + 8 * n, 0xF20);
            registers.Write(0x60 + 4 * n, 0x0040_0040);
            registers.Write(0x70 + 4 * n, 0x80);
        }
        registers.Write(ApbConf, 0x4);
        registers.Write(Date, 0x1907_2601);
    }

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

    uint Conf0(int n) => registers.Read(0x10 + 8 * (uint)n);
    uint Conf1(int n) => registers.Read(0x14 + 8 * (uint)n);
    uint TxLimit(int n) => registers.Read(0x70 + 4 * (uint)n);
    int BlockWords(int n) => (int)Math.Max(1, (Conf0(n) >> 24) & 7) * MemoryWords;

    public uint Read(uint offset)
    {
        switch (offset)
        {
            case >= 0x30 and <= 0x3C:
            {
                // CHnSTATUS: MEM_RADDR_EX (bits 10 to 18), STATE (bits 20 to 22; 1 sending), and MEM_EMPTY (bit 25).
                int n = (int)((offset - 0x30) / 4);
                var c = channel[n];
                uint read = (uint)(n * MemoryWords + c.ReadIndex % BlockWords(n)) & 0x1FF;
                return read << 10 | (c.Running ? 1u << 20 : 0) | (c.MemoryEmpty ? 1u << 25 : 0);
            }
            case >= 0x40 and <= 0x4C:
            {
                // CHnADDR: APB_MEM_WADDR (bits 0 to 8), where the CHnDATA window writes next.
                int n = (int)((offset - 0x40) / 4);
                return (uint)(n * MemoryWords + channel[n].WriteIndex) & 0x1FF;
            }
            case IntRaw: return interruptRaw;
            case IntStatus: return interruptRaw & interruptEnable;
            case IntEnable: return interruptEnable;
            case IntClear: return 0;
            case >= MemoryBase and < MemoryBase + MemoryWords * Channels * 4: return memory[(offset - MemoryBase) / 4];
            default: return registers.Read(offset);
        }
    }

    public WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case <= 0x0C:
            {
                // The CHnDATA window: each write fills the next word of the channel's RAM.
                int n = (int)(offset / 4);
                var c = channel[n];
                if (memory.Length > n * MemoryWords + c.WriteIndex) memory[n * MemoryWords + c.WriteIndex++] = value;
                break;
            }
            case >= 0x14 and <= 0x2C when 4 == offset % 8:
            {
                int n = (int)((offset - 0x14) / 8);
                var c = channel[n];
                // TX_START, the memory pointer resets, and TX_STOP are commands, kept clear.
                registers.Write(offset, value & ~(1u << 0 | 1u << 2 | 1u << 3 | 1u << 4 | 1u << 20));
                if (0 != (value & (1u << 4))) c.WriteIndex = 0;
                if (0 != (value & (1u << 3)))
                {
                    c.ReadIndex = 0;
                    c.MemoryEmpty = false;
                    c.EndPending = false;
                }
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
                if (0 != (value & (1u << 20))) c.Running = false;
                break;
            }
            case >= 0x70 and <= 0x7C:
            {
                int n = (int)((offset - 0x70) / 4);
                registers.Write(offset, value & ~(1u << 20));
                if (0 != (value & (1u << 20))) channel[n].LoopCount = 0;
                break;
            }
            case IntRaw or IntStatus: break;
            case IntEnable: interruptEnable = value & 0xF_FFFF; break;
            case IntClear: interruptRaw &= ~value; break;
            case >= MemoryBase and < MemoryBase + MemoryWords * Channels * 4:
                memory[(offset - MemoryBase) / 4] = value;
                break;
            default: registers.Write(offset, value); break;
        }
        return WriteEffect.None;
    }

    public void Tick(ulong ticks)
    {
        for (int n = 0; Channels > n; ++n)
            if (channel[n].Running) TickChannel(n, (long)ticks);
    }

    /// <summary>APB ticks per RMT tick: DIV_CNT ticks of the APB clock, or of the 1 MHz REF_TICK when REF_ALWAYS_ON
    /// is clear.</summary>
    long ApbTicksPerRmtTick(int n)
    {
        long divider = Conf0(n) & 0xFF;
        if (0 == divider) divider = 256;
        return 0 != (Conf1(n) & (1u << 17)) ? divider : 80 * divider;
    }

    void TickChannel(int n, long ticks)
    {
        var c = channel[n];
        c.TicksOwed += ticks;
        long perTick = ApbTicksPerRmtTick(n);
        int blockWords = BlockWords(n);
        int baseWord = n * MemoryWords;
        bool continuous = 0 != (Conf1(n) & (1u << 6));
        bool wraps = 0 != (registers.Read(ApbConf) & (1u << 1));
        uint limit = TxLimit(n);
        for (int guard = 0; 0 <= c.TicksOwed && 4096 > guard; ++guard)
        {
            if (c.EndPending)
            {
                c.EndPending = false;
                if (continuous)
                {
                    bool progressed = 0 != c.ReadIndex;
                    c.Bits.Clear();
                    c.ReadIndex = 0;
                    if (0 != (limit & (1u << 19)))
                    {
                        ++c.LoopCount;
                        if (c.LoopCount >= Math.Max(1, (int)((limit >> 9) & 0x3FF)))
                        {
                            interruptRaw |= 1u << (16 + n);
                            c.LoopCount = 0;
                        }
                    }
                    if (!progressed)
                    {
                        c.TicksOwed = 0;
                        break;
                    }
                    continue;
                }
                c.Running = false;
                interruptRaw |= 1u << (3 * n);
                if (MaxFrameBits >= c.Bits.Count) FrameSent?.Invoke(n, c.Bits.ToArray());
                c.Bits.Clear();
                break;
            }
            if (blockWords > memory.Length - baseWord || (c.ReadIndex >= blockWords && !wraps && !continuous))
            {
                c.Running = false;
                c.MemoryEmpty = true;
                interruptRaw |= 1u << (3 * n + 2);
                break;
            }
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
            c.TicksOwed -= (duration0 + duration1) * perTick;
            ++c.ReadIndex;
            ++c.SinceThreshold;
            uint threshold = limit & 0x1FF;
            if (0 != threshold && c.SinceThreshold >= threshold)
            {
                c.SinceThreshold = 0;
                interruptRaw |= 1u << (12 + n);
            }
            c.EndPending = 0 == duration1;
        }
    }
}
