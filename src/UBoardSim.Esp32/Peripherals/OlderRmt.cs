// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The remote control peripheral of the ESP32-S2 (<see cref="ForEsp32S2"/>, ESP-IDF
/// soc/esp32s2/register/soc/rmt_reg.h) and the classic ESP32 (<see cref="ForEsp32"/>, soc/esp32/register/soc/rmt_reg.h):
/// four channels on the S2 and eight on the ESP32, each with a 64-word block of the channel RAM (at +0x400 on the S2 and
/// +0x800 on the ESP32; CHnCONF0's MEM_SIZE takes the following blocks too, the first after the last), written there
/// directly or through the CHnDATA window. Each sends or receives (OlderRmt.Receiver.cs). TX_START plays the channel's
/// symbols from the start of its memory at the APB clock (REF_ALWAYS_ON set) or REF_TICK, divided by DIV_CNT (0 is
/// 256). A symbol with a zero duration ends the frame with TX_END; with TX_CONTI_MODE the frame repeats, on the ESP32
/// after an idle level of one RMT tick (TRM 30.2.2), raising
/// TX_LOOP (S2 only) after TX_LOOP_NUM repeats when TX_LOOP_CNT_EN is set. Every TX_LIM symbols raise TX_THR_EVENT; with
/// APB_CONF's MEM_TX_WRAP_EN the channel wraps to the start of its memory, and otherwise running off its end raises
/// CHn_ERR. A finished frame is reported as WS2812 bits (a symbol whose high time exceeds its low time is a 1), which is
/// how a NeoPixel reads it. OlderRmt.Lines.cs has the channels' output lines, with the carrier and the idle level.
/// The TX_SIM synchronization is not modeled.
/// </summary>
public sealed partial class OlderRmt : EspDevice
{
    public const int MemoryWords = 64;
    const int MaxFrameBits = 24 * 4096;
    const uint Date = 0xFC;

    /// <summary>Where a chip puts the registers: the channel count, the first CHnCONF0, CHnSTATUS, CHnADDR, the
    /// interrupt registers, the carrier duties, the TX_LIM registers, APB_CONF, the channel RAM, MEM_SIZE's mask, and
    /// the first TX_THR_EVENT bit.</summary>
    sealed record Layout(int Channels, uint Conf, uint Status, uint Address, uint IntRaw, uint Carrier, uint TxLimit,
        uint ApbConf, uint MemoryBase, uint MemorySizeMask, int ThresholdBit, bool Esp32S2);

    static readonly Layout S2Layout = new(4, 0x10, 0x30, 0x40, 0x50, 0x60, 0x70, 0x80, 0x400, 7, 12, true);
    static readonly Layout ClassicLayout = new(8, 0x20, 0x60, 0x80, 0xA0, 0xB0, 0xD0, 0xF0, 0x800, 15, 24, false);

    readonly Layout layout;
    int Channels => layout.Channels;
    uint IntRaw => layout.IntRaw;
    uint IntStatus => layout.IntRaw + 4;
    uint IntEnable => layout.IntRaw + 8;
    uint IntClear => layout.IntRaw + 12;
    uint ApbConf => layout.ApbConf;
    uint MemoryBase => layout.MemoryBase;
    uint MemoryEnd => MemoryBase + (uint)(MemoryWords * Channels * 4);

    sealed class Channel
    {
        public bool Running, MemoryEmpty, EndPending;
        public int ReadIndex, WriteIndex, SinceThreshold, LoopCount;
        public long TicksOwed;
        /// <summary>The symbol being sent, once the channel has taken one.</summary>
        public uint? Symbol;
        public readonly List<bool> Bits = [];
        /// <summary>The level of the last end marker, which the line keeps.</summary>
        public bool EndLevel;
        /// <summary>The levels the line is yet to take, and when, while something follows it; and the level it has then.</summary>
        public readonly Queue<(double At, bool Level)> Edges = new();
        public bool Line, Reporting;
        public Receiver Receiver = new();
    }

    readonly Channel[] channel;
    readonly uint[] memory;
    readonly RegRam registers = new();
    uint interruptRaw, interruptEnable;
    /// <summary>APB ticks counted.</summary>
    ulong now;

    /// <summary>The APB ticks in one of REF_TICK.</summary>
    public Func<long> ApbTicksPerReferenceTick { get; set; } = () => 80;

    /// <summary>The GPIO matrix output signal of channel 0 (ESP-IDF gpio_sig_map.h RMT_SIG_OUT0_IDX, the same on the
    /// S2 and the ESP32); the others follow.</summary>
    public const int TxSignal0 = 87;

    /// <summary>Called when a channel finishes a frame, with the channel and the bits it sent.</summary>
    public Action<int, bool[]>? FrameSent { get; set; }

    OlderRmt(Layout layout)
    {
        this.layout = layout;
        channel = Enumerable.Range(0, layout.Channels).Select(_ => new Channel()).ToArray();
        memory = new uint[MemoryWords * layout.Channels];
    }

    /// <summary>The ESP32-S2's RMT.</summary>
    public static OlderRmt ForEsp32S2()
    {
        // The header's reset values: CHnCONF0 (DIV_CNT 2, IDLE_THRES 4096, MEM_SIZE 1, the carrier bits), CHnCONF1
        // (MEM_OWNER, RX_FILTER_THRES 15), the carrier duty, TX_LIM, and APB_CONF's MEM_CLK_FORCE_ON.
        var rmt = new OlderRmt(S2Layout);
        rmt.SetResetValues(0x3910_0002, 0x1907_2601, 0x4);
        return rmt;
    }

    /// <summary>The classic ESP32's RMT.</summary>
    public static OlderRmt ForEsp32()
    {
        // The header's reset values: CHnCONF0 (DIV_CNT 2, IDLE_THRES 4096, MEM_SIZE 1, CARRIER_EN, CARRIER_OUT_LV),
        // CHnCONF1 (MEM_OWNER, RX_FILTER_THRES 15), the carrier duty, and TX_LIM.
        var rmt = new OlderRmt(ClassicLayout);
        rmt.SetResetValues(0x3110_0002, 0x1602_2600, 0);
        return rmt;
    }

    void SetResetValues(uint conf0, uint date, uint apbConf)
    {
        registers.ResetValues =
        [
            .. Enumerable.Range(0, Channels).SelectMany(n => new (uint, uint)[]
            {
                (layout.Conf + 8 * (uint)n, conf0), (layout.Conf + 4 + 8 * (uint)n, 0xF20), (layout.Carrier + 4 * (uint)n, 0x0040_0040),
                (layout.TxLimit + 4 * (uint)n, 0x80),
            }),
            (ApbConf, apbConf), (Date, date),
        ];
        registers.ModuleReset();
    }

    /// <summary>The registers and the channels' work; the channel RAM keeps what it holds.</summary>
    protected override void Clear()
    {
        for (int n = 0; Channels > n; ++n)
        {
            bool input = channel[n].Receiver.Input;
            channel[n] = new Channel { Line = OutputLevel(n), Receiver = new Receiver { Input = input, Level = input } };
        }
        registers.ModuleReset();
        interruptRaw = interruptEnable = 0;
        ReportIdleLevels();
    }

    public override ulong InterruptSources => 0 != (interruptRaw & interruptEnable) ? 1ul : 0ul;

    public override ClockDomain? Clock => ClockDomain.Apb;

    public override ulong? NextDeadline
    {
        get
        {
            double? best = null;
            void Consider(double wait)
            {
                if (!(best <= wait)) best = wait;
            }
            for (int n = 0; Channels > n; ++n)
            {
                var c = channel[n];
                if (c.Running) Consider(-c.TicksOwed);
                if (c.Edges.TryPeek(out var edge)) Consider(edge.At - now);
                if (IdleEnd(n) is double end) Consider(end - now);
            }
            return best is double soonest ? (ulong)Math.Max(1, Math.Ceiling(soonest)) : null;
        }
    }

    uint Conf0(int n) => registers.Read(layout.Conf + 8 * (uint)n);
    uint Conf1(int n) => registers.Read(layout.Conf + 4 + 8 * (uint)n);
    uint TxLimit(int n) => registers.Read(layout.TxLimit + 4 * (uint)n);
    int BlockWords(int n) => (int)Math.Max(1, (Conf0(n) >> 24) & layout.MemorySizeMask) * MemoryWords;
    uint StatusEnd => layout.Status + 4 * (uint)(Channels - 1);
    uint AddressEnd => layout.Address + 4 * (uint)(Channels - 1);

    public override uint Read(uint offset)
    {
        if (layout.Status <= offset && StatusEnd >= offset)
        {
            int n = (int)((offset - layout.Status) / 4);
            var c = channel[n];
            uint read = (uint)(n * MemoryWords + c.ReadIndex % BlockWords(n));
            uint write = (uint)(n * MemoryWords + c.Receiver.WriteIndex);
            uint flags = (c.Running ? 1u : c.Receiver.Receiving ? 3u : 0) | (c.Receiver.OwnerError ? 1u << 3 : 0)
                | (c.Receiver.Full ? 1u << 4 : 0) | (c.MemoryEmpty ? 1u << 5 : 0);
            // CHnSTATUS on the S2: MEM_WADDR_EX (bits 0 to 8), MEM_RADDR_EX (bits 10 to 18), STATE (bits 20 to 22; 1
            // sending, 3 receiving), MEM_OWNER_ERR, MEM_FULL, and MEM_EMPTY (bits 23 to 25). On the ESP32: MEM_WADDR_EX (bits 0
            // to 9), MEM_RADDR_EX (bits 12 to 21), STATE (bits 24 to 26), and the other three in bits 27 to 29.
            return layout.Esp32S2
                ? (write & 0x1FF) | (read & 0x1FF) << 10 | flags << 20
                : (write & 0x3FF) | (read & 0x3FF) << 12 | flags << 24;
        }
        // CHnADDR: where the CHnDATA window writes next (APB_MEM_WADDR, bits 0 to 8, on the S2).
        if (layout.Address <= offset && AddressEnd >= offset)
        {
            int n = (int)((offset - layout.Address) / 4);
            return (uint)(n * MemoryWords + channel[n].WriteIndex) & 0x3FF;
        }
        if (IntRaw == offset) return interruptRaw;
        if (IntStatus == offset) return interruptRaw & interruptEnable;
        if (IntEnable == offset) return interruptEnable;
        if (IntClear == offset) return 0;
        if (MemoryBase <= offset && MemoryEnd > offset) return memory[(offset - MemoryBase) / 4];
        return registers.Read(offset);
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        uint confEnd = layout.Conf + 8 * (uint)(Channels - 1) + 4;
        uint limitEnd = layout.TxLimit + 4 * (uint)(Channels - 1);
        if (4 * (uint)Channels > offset)
        {
            // The CHnDATA window: each write fills the next word of the channel's RAM.
            int n = (int)(offset / 4);
            var c = channel[n];
            if (memory.Length > n * MemoryWords + c.WriteIndex) memory[n * MemoryWords + c.WriteIndex++] = value;
        }
        else if (layout.Conf + 4 <= offset && confEnd >= offset && 4 == (offset - layout.Conf) % 8)
            WriteConf1((int)((offset - layout.Conf - 4) / 8), offset, value);
        else if (layout.Esp32S2 && layout.TxLimit <= offset && limitEnd >= offset)
        {
            // TX_LOOP_CNT_RESET (bit 20) is a command.
            int n = (int)((offset - layout.TxLimit) / 4);
            registers.Write(offset, value & ~(1u << 20));
            if (0 != (value & (1u << 20))) channel[n].LoopCount = 0;
        }
        else if (IntRaw == offset || IntStatus == offset) { }
        else if (IntEnable == offset) interruptEnable = value & (layout.Esp32S2 ? 0xF_FFFFu : 0xFFFF_FFFFu);
        else if (IntClear == offset) interruptRaw = interruptRaw & ~value | StandingErrors();
        else if (MemoryBase <= offset && MemoryEnd > offset) memory[(offset - MemoryBase) / 4] = value;
        else registers.Write(offset, value);
        if (MemoryBase > offset) ReportIdleLevels();
        return WriteEffect.None;
    }

    void WriteConf1(int n, uint offset, uint value)
    {
        var c = channel[n];
        // TX_START, the memory pointer resets, and the S2's TX_STOP (bit 20) are commands, kept clear.
        uint stop = layout.Esp32S2 ? 1u << 20 : 0;
        registers.Write(offset, value & ~(1u << 0 | 1u << 2 | 1u << 3 | 1u << 4 | stop));
        if (0 != (value & (1u << 4))) c.WriteIndex = 0;
        if (0 != (value & (1u << 2))) c.Receiver.ResetMemory();
        EnableReceiver(n, 0 != (value & (1u << 1)));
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
            c.Symbol = null;
            c.Bits.Clear();
            StopEdges(n);
        }
        if (0 != (value & stop))
        {
            c.Running = false;
            StopEdges(n);
        }
    }

    public override void Tick(ulong ticks)
    {
        now += ticks;
        for (int n = 0; Channels > n; ++n)
        {
            if (channel[n].Running) TickChannel(n, (long)ticks);
            if (0 < channel[n].Edges.Count) MoveLine(n);
        }
    }

    /// <summary>APB ticks per tick of the channel's base clock: the APB clock with REF_ALWAYS_ON, and else REF_TICK.</summary>
    long ApbTicksPerBaseTick(int n) => 0 != (Conf1(n) & (1u << 17)) ? 1 : ApbTicksPerReferenceTick();

    /// <summary>APB ticks per RMT tick: DIV_CNT ticks of the base clock.</summary>
    long ApbTicksPerRmtTick(int n)
    {
        long divider = Conf0(n) & 0xFF;
        return ApbTicksPerBaseTick(n) * (0 == divider ? 256 : divider);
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
                    if (layout.Esp32S2 && 0 != (limit & (1u << 19)))
                    {
                        ++c.LoopCount;
                        if (c.LoopCount >= Math.Max(1, (int)((limit >> 9) & 0x3FF)))
                        {
                            interruptRaw |= 1u << (16 + n);
                            c.LoopCount = 0;
                        }
                    }
                    if (!layout.Esp32S2)
                    {
                        LayIdle(n);
                        c.Symbol = null;
                        c.TicksOwed -= perTick;
                    }
                    else if (!progressed)
                    {
                        c.TicksOwed = 0;
                        break;
                    }
                    continue;
                }
                c.Running = false;
                LayIdle(n);
                interruptRaw |= 1u << (3 * n);
                if (MaxFrameBits >= c.Bits.Count) FrameSent?.Invoke(n, c.Bits.ToArray());
                c.Bits.Clear();
                break;
            }
            if (c.ReadIndex >= blockWords && !wraps && !continuous)
            {
                c.Running = false;
                LayIdle(n);
                c.MemoryEmpty = true;
                interruptRaw |= 1u << (3 * n + 2);
                break;
            }
            uint symbol = memory[(baseWord + c.ReadIndex % blockWords) % memory.Length];
            c.Symbol = symbol;
            long duration0 = symbol & 0x7FFF, duration1 = (symbol >> 16) & 0x7FFF;
            bool level0 = 0 != (symbol & 0x8000), level1 = 0 != (symbol & 0x8000_0000);
            if (0 == duration0)
            {
                c.EndPending = true;
                c.EndLevel = level0;
                continue;
            }
            long high = (level0 ? duration0 : 0) + (level1 ? duration1 : 0);
            long low = (level0 ? 0 : duration0) + (level1 ? 0 : duration1);
            if (MaxFrameBits >= c.Bits.Count) c.Bits.Add(high > low);
            LaySymbol(n, symbol, perTick);
            c.TicksOwed -= (duration0 + duration1) * perTick;
            ++c.ReadIndex;
            ++c.SinceThreshold;
            uint threshold = limit & 0x1FF;
            if (0 != threshold && c.SinceThreshold >= threshold)
            {
                c.SinceThreshold = 0;
                interruptRaw |= 1u << (layout.ThresholdBit + n);
            }
            c.EndPending = 0 == duration1;
            if (c.EndPending) c.EndLevel = level1;
        }
    }
}
