// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp-periph/src/rmt.rs), Copyright (c) 2026 Joakim Eriksson, Alice, and Mattia Fiumara, MIT
// License.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The remote control peripheral's four transmit channels, playing symbols from channel RAM (48 words per block) at the
/// group clock divided by the channel divider. A finished frame raises TX_END and is reported as WS2812 bits (a symbol whose
/// high time exceeds its low time is a 1), which is how a board's own NeoPixel reads it. Rmt.Lines.cs has the channels' output
/// lines. The four receive channels measure the
/// levels on their input pins (see <see cref="Edge"/>).
/// </summary>
public sealed partial class Rmt : EspDevice
{
    public const int MemoryWords = 48;
    const int Channels = 4;
    const int MaxFrameBits = 24 * 4096;

    sealed class TxChannel
    {
        public uint Conf0, TxLimit, Carrier;
        public bool Running, MemoryEmpty, EndPending;
        public int ReadIndex, WriteIndex, SinceThreshold, LoopCount;
        public double TicksOwed;
        public readonly List<bool> Bits = [];
        public readonly Queue<(double At, bool Level)> Edges = new();
        public bool Line;

        // The carrier goes on while the channel is idle.
        public bool IdleCarrier;
    }

    readonly TxChannel[] channel = [new(), new(), new(), new()];
    readonly uint[] memory = new uint[MemoryWords * 8];
    readonly RegRam other = new();

    // The receive channels (CH4 to CH7, here 0 to 3): CHnCONF0 (0x30 + 8n) holds DIV_CNT (bits 0 to 7), IDLE_THRES
    // (bits 8 to 22), and MEM_SIZE (bits 24 to 27); CHnCONF1 (0x34 + 8n) RX_EN (bit 0), MEM_WR_RST (bit 1),
    // APB_MEM_RST (bit 2), and MEM_RX_WRAP_EN (bit 13); CHn_RX_LIM (0xB0 + 4n) the threshold in symbols.
    sealed class RxChannel
    {
        public bool Receiving, Half;
        public bool Level;
        public ulong LastEdge;

        // An edge that the filter has not passed yet, by its time.
        public ulong? Unfiltered;
        public bool UnfilteredLevel;
        public int WriteOffset, SinceThreshold;
        public uint Pending;
    }

    readonly RxChannel[] rx = [new(), new(), new(), new()];
    ulong now;
    double ticksPerSecond = 80_000_000;
    /// <summary>GPIO matrix input signal of receive channel 0 on the ESP32-S3 (ESP-IDF soc/gpio_sig_map.h:
    /// RMT_SIG_IN0_IDX).</summary>
    public const int RxSignal0 = 81;

    /// <summary>The GPIO matrix input signal of receive channel 0 on this chip; the others follow.</summary>
    public int RxSignal { get; init; } = RxSignal0;
    uint interruptRaw, interruptEnable, systemConf;

    /// <summary>Called when a channel finishes a frame, with the channel and the bits it sent, while the GPIO matrix
    /// still routes the channel to its pin.</summary>
    public Action<int, bool[]>? FrameSent { get; set; }

    public override ulong InterruptSources => 0 != (interruptRaw & interruptEnable) ? 1ul : 0ul;

    public override ClockDomain? Clock => ClockDomain.Apb;

    protected override void Clear()
    {
        for (int n = 0; Channels > n; ++n)
        {
            channel[n] = new();
            rx[n] = new();
            LineChanged?.Invoke(n, 0);
        }
        other.ModuleReset();
        interruptRaw = interruptEnable = systemConf = 0;
    }

    public override ulong? NextDeadline
    {
        get
        {
            ulong? best = null;
            foreach (var c in channel)
            {
                if (!c.Running) continue;
                ulong wait = 0 > c.TicksOwed ? (ulong)Math.Max(1, Math.Ceiling(-c.TicksOwed - TickError)) : 1;
                if (best is null || wait < best) best = wait;
            }
            if (NextEdge is ulong edge && (best is null || edge < best)) best = edge;
            for (int n = 0; Channels > n; ++n)
            {
                if (rx[n].Unfiltered is null && !rx[n].Receiving) continue;
                ulong end = rx[n].Unfiltered + FilterApbTicks(n) ?? rx[n].LastEdge + IdleApbTicks(n);
                ulong wait = end > now ? end - now : 0;
                if (best is null || wait < best) best = wait;
            }
            return best;
        }
    }

    public override uint Read(uint offset)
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
                return (uint)(c.WriteIndex + n * MemoryWords) << 11 | (uint)(c.ReadIndex + n * MemoryWords) | (c.MemoryEmpty ? 1u << 25 : 0) | (c.Running ? 2u << 22 : 0);
            }
            case >= 0x30 and <= 0x4C when 4 == offset % 8: return other.Read(offset) & ~(1u << 1 | 1u << 2 | 1u << 14 | 1u << 15);
            case >= 0x60 and <= 0x6C:
            {
                // CHnSTATUS: MEM_WADDR_EX (bits 0 to 9), the absolute RAM word the receiver writes next, and APB_MEM_RADDR
                // (bits 11 to 20), the one that the FIFO reads next.
                int n = (int)((offset - 0x60) / 4);
                return (uint)((n + 4) * MemoryWords + rx[n].WriteOffset) | (uint)((n + 4) * MemoryWords) << 11 | (rx[n].Receiving ? 2u << 22 : 0);
            }
            case 0x70: return interruptRaw;
            case 0x74: return interruptRaw & interruptEnable;
            case 0x78: return interruptEnable;
            case >= 0x80 and <= 0x8C: return channel[(offset - 0x80) / 4].Carrier;
            case >= 0xA0 and <= 0xAC: return channel[(offset - 0xA0) / 4].TxLimit;
            case 0xC0: return systemConf;
            case 0xCC: return 0x0210_1271;
            case >= 0x800 and <= 0xDFC: return memory[(offset - 0x800) / 4];
            default: return other.Read(offset);
        }
    }

    public override WriteEffect Write(uint offset, uint value)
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
                    c.IdleCarrier = false;
                    c.Edges.Clear();
                }
                if (0 != (value & (1u << 7)))
                {
                    c.Running = c.IdleCarrier = false;
                    c.Edges.Clear();
                    SetLine((int)((offset - 0x20) / 4), IdleLevel(c), 0);
                }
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
            case >= 0x30 and <= 0x4C when 4 == offset % 8:
            {
                int n = (int)((offset - 0x34) / 8);
                other.Write(offset, value);
                if (0 != (value & (1u << 1))) rx[n].WriteOffset = 0;
                if (0 == (value & 1))
                {
                    rx[n].Receiving = false;
                    rx[n].Half = false;
                    rx[n].Unfiltered = null;
                }
                break;
            }
            case >= 0x800 and <= 0xDFC: memory[(offset - 0x800) / 4] = value; break;
            default: other.Write(offset, value); break;
        }
        return WriteEffect.None;
    }

    public override void Tick(ulong ticks)
    {
        now += ticks;
        for (int n = 0; Channels > n; ++n)
        {
            if (channel[n].Running) TickChannel(n, ticks);
            if (0 < channel[n].Edges.Count) MoveLine(n);
        }
        if (!EndsFramesAfterEdges) EndIdleFrames();
    }

    /// <summary>Whether the chip calls <see cref="EndIdleFrames"/> once the edges of the time counted have come.</summary>
    public bool EndsFramesAfterEdges { get; init; }

    /// <summary>Ends the frames of the receive channels whose line has been idle for IDLE_THRES.</summary>
    public void EndIdleFrames()
    {
        for (int n = 0; Channels > n; ++n)
        {
            var r = rx[n];
            if (r.Unfiltered is ulong at)
            {
                if (now < at + FilterApbTicks(n)) continue;
                Pass(n, at);
            }
            if (r.Receiving && now >= r.LastEdge + IdleApbTicks(n)) EndReceive(n);
        }
    }

    // Less than any fraction of a tick that a program can set.
    const double TickError = 1e-6;

    /// <summary>The group clock's configuration in SYS_CONF's layout, where the chip keeps it elsewhere.</summary>
    public Func<uint>? GroupClockConf { get; set; }

    /// <summary>APB ticks a tick of the group clock (SYS_CONF): the source SCLK_SEL selects (bits 24 and 25) over SCLK_DIV_NUM
    /// (bits 4 to 11) + 1 + SCLK_DIV_A / SCLK_DIV_B (bits 12 to 17 and 18 to 23). As a Feather ESP32-S3 TFT has it
    /// (tools/measurements/s3_rmt_pcnt), the fraction is at most 1, and a DIV_B of 0 is 64.</summary>
    double GroupTicks
    {
        get
        {
            uint conf = GroupClockConf?.Invoke() ?? systemConf;
            double sourceHz = ((conf >> 24) & 3) switch { 2 => 17_500_000, 3 => 40_000_000, _ => 80_000_000 };
            uint a = conf >> 12 & 0x3F, b = conf >> 18 & 0x3F;
            return 80_000_000 / sourceHz * ((conf >> 4 & 0xFF) + 1 + Math.Min(1, (double)a / (0 == b ? 64 : b)));
        }
    }

    /// <summary>A channel's DIV_CNT, of which 0 is 256.</summary>
    static uint Divider(uint field) => 0 == (field & 0xFF) ? 256 : field & 0xFF;

    /// <summary>APB ticks per RMT tick of receive channel <paramref name="n"/>.</summary>
    double ApbTicksPerRmtTick(int n) => GroupTicks * Divider(other.Read(0x30 + (uint)n * 8));

    /// <summary>The length of the pulses that a receive channel's filter passes, in APB ticks (CHmCONF1: RX_FILTER_EN, bit 4, and
    /// RX_FILTER_THRES, bits 5 to 12, in ticks of the group clock), or 0 without it.</summary>
    ulong FilterApbTicks(int n)
    {
        uint conf = other.Read(0x34 + (uint)n * 8);
        return 0 == (conf & 1u << 4) ? 0 : (ulong)Math.Ceiling((conf >> 5 & 0xFF) * GroupTicks - TickError);
    }

    ulong IdleApbTicks(int n) =>
        (ulong)Math.Ceiling(((other.Read(0x30 + (uint)n * 8) >> 8) & 0x7FFF) * ApbTicksPerRmtTick(n));

    /// <summary>
    /// A pin changed level: each receive channel that is enabled and takes that pin (through the GPIO matrix) records
    /// the time the level lasted as half a symbol. The first edge after idle starts a frame; a level that lasts
    /// longer than IDLE_THRES ends it with an end marker (duration 0) and RX_END. Symbols fill the channel's memory
    /// blocks, wrapping when MEM_RX_WRAP_EN is set, and RX_LIM symbols raise RX_THR_EVENT. The receive filter
    /// drops a pulse shorter than RX_FILTER_THRES.
    /// </summary>
    public void Edge(Gpio gpio, int pin, bool level)
    {
        for (int n = 0; Channels > n; ++n)
        {
            if (0 == (other.Read(0x34 + (uint)n * 8) & 1) || gpio.Signal(RxSignal + n) is not var (signalPin, signalLevel)
                || pin != signalPin)
                continue;
            var r = rx[n];
            ulong at = now - Math.Min(now, (ulong)Math.Round(gpio.EdgeAge * ticksPerSecond));
            ulong filter = FilterApbTicks(n);
            if (r.Unfiltered is ulong earlier)
            {
                r.Unfiltered = null;
                if (at < earlier + filter) continue;
                Pass(n, earlier);
            }
            if (0 != filter)
            {
                r.Unfiltered = at;
                r.UnfilteredLevel = signalLevel;
                continue;
            }
            r.UnfilteredLevel = signalLevel;
            Pass(n, at);
        }
    }

    // An edge at a time, by which an idle may have ended a frame, comes to the receiver.
    void Pass(int n, ulong at)
    {
        var r = rx[n];
        r.Unfiltered = null;
        if (r.Receiving && at >= r.LastEdge + IdleApbTicks(n)) EndReceive(n);
        if (!r.Receiving)
        {
            r.Receiving = true;
            r.Half = false;
            r.SinceThreshold = 0;
        }
        else
        {
            // The divider runs on from one level to the next, so a level's ticks are the divider's between its edges, and at least 1.
            double tick = ApbTicksPerRmtTick(n);
            double ticks = Math.Floor(at / tick + TickError) - Math.Floor(Math.Min(at, r.LastEdge) / tick + TickError);
            AddHalf(n, (uint)Math.Clamp(ticks, 1, 0x7FFF), r.Level);
        }
        r.Level = r.UnfilteredLevel;
        r.LastEdge = at;
    }

    void AddHalf(int n, uint duration, bool level)
    {
        var r = rx[n];
        uint half = duration | (level ? 0x8000u : 0);
        if (!r.Half)
        {
            r.Pending = half;
            r.Half = true;
            return;
        }
        r.Half = false;
        StoreSymbol(n, r.Pending | half << 16);
    }

    void StoreSymbol(int n, uint symbol)
    {
        var r = rx[n];
        int blockWords = (int)Math.Max(1, (other.Read(0x30 + (uint)n * 8) >> 24) & 0xF) * MemoryWords;
        int baseWord = (n + 4) * MemoryWords;
        if (r.WriteOffset >= blockWords)
        {
            if (0 == (other.Read(0x34 + (uint)n * 8) & (1u << 13)))
            {
                // Memory full without wrapping: CHn_ERR.
                interruptRaw |= 1u << (20 + n);
                return;
            }
            r.WriteOffset = 0;
        }
        if (memory.Length > baseWord + r.WriteOffset) memory[baseWord + r.WriteOffset] = symbol;
        ++r.WriteOffset;
        uint limit = other.Read(0xB0 + (uint)n * 4) & 0x1FF;
        if (0 != limit && ++r.SinceThreshold >= limit)
        {
            r.SinceThreshold = 0;
            interruptRaw |= 1u << (24 + n);
        }
    }

    void EndReceive(int n)
    {
        var r = rx[n];
        r.Receiving = false;
        // The level that went idle ends the frame as the end marker.
        AddHalf(n, 0, r.Level);
        if (r.Half) AddHalf(n, 0, r.Level);
        interruptRaw |= 1u << (16 + n);
    }

    void TickChannel(int n, ulong ticks)
    {
        var c = channel[n];
        c.TicksOwed += ticks;
        double divider = GroupTicks * Divider(c.Conf0 >> 8);
        int blockWords = (int)Math.Max(1, (c.Conf0 >> 16) & 0xF) * MemoryWords;
        int baseWord = n * MemoryWords;
        bool continuous = 0 != (c.Conf0 & (1u << 3));
        bool repeats = 0 != (c.Conf0 & (1u << 3 | 1u << 4));
        for (int guard = 0; (TickError < c.TicksOwed || (-TickError <= c.TicksOwed && c.EndPending)) && 4096 > guard; ++guard)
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
                LayIdle(n, c);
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
            LaySymbol(n, c, symbol, divider);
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
