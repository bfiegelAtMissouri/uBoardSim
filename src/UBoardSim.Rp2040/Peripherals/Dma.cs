// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, section 2.5 (DMA); RP2350 Datasheet, section 12.6 (DMA).

using UBoardSim.Arm;

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>
/// The DMA controller: 12 channels on the RP2040, 16 on the RP2350. Each channel moves TRANS_COUNT transfers of 1, 2,
/// or 4 bytes from its read address to its write address, incrementing either (or, on the RP2350, decrementing or
/// stepping by twice the size), wrapping one of them in a ring of 2^RING_SIZE bytes, optionally swapping bytes, paced
/// by a DREQ (a peripheral's, one of the four fractional timers', or none). A channel starts when a trigger register
/// is written with a nonzero value while it is enabled, by MULTI_CHAN_TRIGGER, or by the channel before it in a chain
/// (CHAIN_TO); at the end it raises its interrupt (or, with IRQ_QUIET, a null trigger does) and starts the channel it
/// chains to. On the RP2350, TRANS_COUNT's MODE can make a channel start itself again at the end, or never end. The
/// sniffer computes CRC-32, CRC-16-CCITT, XOR parity, or a sum over one channel's data. A bus error stops the channel
/// with READ_ERROR or WRITE_ERROR set. Clearing CTRL.EN pauses a running channel, which stays BUSY. Each channel counts the
/// requests of its DREQ, up to 63, whether it runs or not; a start clears the count, and a channel resumed after a pause
/// makes the transfers it counted at once (measured on a Pico 2 W, tools/measurements/rp2350_shared). DBG_CTDREQ reads the count
/// for the DREQs that pulse (PWM wraps and timers) and 0 for a FIFO's, whose level is read instead. Transfers take one cycle of clk_sys each, the channels taking turns (high
/// priority channels first), as many as the cycles of a step allow. On the RP2350, a channel with
/// READ_ERROR or WRITE_ERROR set does not start again until they are cleared.
/// </summary>
public sealed partial class Dma : IRpDevice, IDreqSink, IRpReadEffects
{
    public bool ReadHasEffects(uint offset) => false;

    const int DreqPermanent = 0x3F, DreqTimer0 = 0x3B;
    /// <summary>The most DREQ pulses kept for a channel to use (the 6-bit DREQ counter).</summary>
    const int CreditLimit = 63;
    readonly bool rp2350;
    readonly IArmBus bus;
    readonly uint[] readAddress, writeAddress, count, reload, control;
    readonly bool[] busy;
    readonly int[] credits;
    readonly uint[] timers = new uint[4];
    readonly ulong[] timerFractions = new ulong[4];
    readonly uint[] enable, force;
    uint raw, sniffControl, sniffData;
    readonly Dictionary<uint, uint> other = [];
    int nextChannel;

    public int Channels { get; }

    /// <summary>Whether a level DREQ (a peripheral FIFO's) is asserted.</summary>
    public Func<int, bool>? DreqLevel { get; set; }

    public Dma(IArmBus bus, bool rp2350)
    {
        this.bus = bus;
        this.rp2350 = rp2350;
        Channels = rp2350 ? 16 : 12;
        readAddress = new uint[Channels];
        writeAddress = new uint[Channels];
        count = new uint[Channels];
        reload = new uint[Channels];
        control = new uint[Channels];
        busy = new bool[Channels];
        credits = new int[Channels];
        enable = new uint[rp2350 ? 4 : 2];
        force = new uint[rp2350 ? 4 : 2];
        for (int channel = 0; Channels > channel; ++channel) control[channel] = ChainBits(channel) | TreqBits(DreqPermanent);
        channelSecurity = Enumerable.Repeat(LevelBits, Channels).ToArray();
        interruptSecurity = Enumerable.Repeat(LevelBits, enable.Length).ToArray();
        ChannelLevelsChanged();
        if (rp2350) bus.SetSecurity(false, true);
    }

    // CTRL fields, which moved on the RP2350.
    int BusyBit => rp2350 ? 26 : 24;
    int ChainShift => rp2350 ? 13 : 11;
    int TreqShift => rp2350 ? 17 : 15;
    int RingShift => rp2350 ? 8 : 6;
    int RingSelectBit => rp2350 ? 12 : 10;
    int QuietBit => rp2350 ? 23 : 21;
    int SwapBit => rp2350 ? 24 : 22;
    int SniffBit => rp2350 ? 25 : 23;
    uint ChainBits(int channel) => (uint)channel << ChainShift;
    uint TreqBits(int dreq) => (uint)dreq << TreqShift;
    uint ControlMask => rp2350 ? 0x03FF_FFFFu : 0x00FF_FFFFu;
    uint CountMask => rp2350 ? 0x0FFF_FFFFu : 0xFFFF_FFFFu;

    public bool Interrupt(int line) => line < enable.Length && 0 != ((raw | force[line]) & enable[line] & channelsUpTo[InterruptLevel(line)]);

    /// <summary>Whether a channel is running.</summary>
    public bool Busy(int channel) => busy[channel];

    /// <summary>Whether any channel is running.</summary>
    public bool Active => 0 != busyMask;

    /// <summary>Whether a running channel is paced by a peripheral's FIFO (not by a timer or permanently), so it
    /// should take turns finely with the peripheral.</summary>
    public bool PacedByFifo
    {
        get
        {
            if (0 == busyMask) return false;
            for (int channel = 0; Channels > channel; ++channel)
            {
                if (0 == (busyMask & (1u << channel))) continue;
                if (DreqTimer0 > (int)((control[channel] >> TreqShift) & 0x3F)) return true;
            }
            return false;
        }
    }

    uint busyMask;

    void SetBusy(int channel, bool value)
    {
        busy[channel] = value;
        if (value) busyMask |= 1u << channel;
        else busyMask &= ~(1u << channel);
    }

    public void Pulse(int dreq)
    {
        Request(dreq, 1);
    }

    int DreqOf(int channel) => (int)((control[channel] >> TreqShift) & 0x3F);

    void Request(int dreq, ulong pulses)
    {
        if (0 == pulses) return;
        for (int channel = 0; Channels > channel; ++channel)
            if (dreq == DreqOf(channel) && Connected(channel)) credits[channel] = (int)Math.Min(CreditLimit, (ulong)credits[channel] + pulses);
    }

    /// <summary>Lets channels make up to <paramref name="systemCycles"/> transfers.</summary>
    public void Tick(ulong systemCycles)
    {
        for (int timer = 0; 4 > timer; ++timer)
        {
            uint x = timers[timer] >> 16, y = timers[timer] & 0xFFFF;
            if (0 == x || 0 == y) continue;
            ulong total = timerFractions[timer] + x * systemCycles;
            ulong pulses = total / y;
            timerFractions[timer] = total % y;
            Request(DreqTimer0 + timer, pulses);
        }
        if (!Active) return;
        ulong budget = systemCycles;
        while (0 < budget)
        {
            int moved = 0;
            for (int pass = 0; 2 > pass && 0 < budget; ++pass)
            {
                bool highPriority = 0 == pass;
                for (int i = 0; Channels > i && 0 < budget; ++i)
                {
                    int channel = (nextChannel + i) % Channels;
                    if (0 == (busyMask & (1u << channel)) || 0 == (control[channel] & 1) || highPriority != (0 != (control[channel] & 2))) continue;
                    if (!Ready(channel)) continue;
                    Transfer(channel);
                    ++moved;
                    --budget;
                }
            }
            nextChannel = (nextChannel + 1) % Channels;
            if (0 == moved) return;
        }
    }

    bool Ready(int channel)
    {
        int dreq = DreqOf(channel);
        if (DreqPermanent == dreq) return true;
        if (0 < credits[channel])
        {
            --credits[channel];
            return true;
        }
        return DreqTimer0 > dreq && Connected(channel) && (DreqLevel?.Invoke(dreq) ?? false);
    }

    void Transfer(int channel)
    {
        uint ctrl = control[channel];
        int size = 1 << (int)((ctrl >> 2) & 3);
        if (8 == size) size = 4;
        uint value;
        if (rp2350)
        {
            PresentLevel(channel);
            if (!MpuAllows(channel, readAddress[channel]))
            {
                Fail(channel, ReadErrorBit);
                return;
            }
        }
        try
        {
            value = 4 == size ? bus.Read32(readAddress[channel] & ~3u)
                : 2 == size ? bus.Read16(readAddress[channel] & ~1u)
                : bus.Read8(readAddress[channel]);
        }
        catch (ArmBusException)
        {
            Fail(channel, ReadErrorBit);
            return;
        }
        if (0 != (ctrl & (1u << SwapBit)))
            value = 4 == size ? System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(value)
                : 2 == size ? (uint)System.Buffers.Binary.BinaryPrimitives.ReverseEndianness((ushort)value) : value;
        if (!MpuAllows(channel, writeAddress[channel]))
        {
            Fail(channel, WriteErrorBit);
            return;
        }
        try
        {
            if (4 == size) bus.Write32(writeAddress[channel] & ~3u, value);
            else if (2 == size) bus.Write16(writeAddress[channel] & ~1u, (ushort)value);
            else bus.Write8(writeAddress[channel], (byte)value);
        }
        catch (ArmBusException)
        {
            Fail(channel, WriteErrorBit);
            return;
        }
        lastWriter = channel;
        if (0 != (ctrl & (1u << SniffBit)) && 0 != (sniffControl & 1) && channel == (int)((sniffControl >> 1) & 0xF)
            && SnifferLevel >= LevelOf(channel))
            Sniff(value, size);
        uint ring = (ctrl >> RingShift) & 0xF;
        bool ringOnWrite = 0 != (ctrl & (1u << RingSelectBit));
        readAddress[channel] = Step(readAddress[channel], size, 0 != (ctrl & 0x10), rp2350 && 0 != (ctrl & 0x20), ringOnWrite ? 0 : ring);
        writeAddress[channel] = Step(writeAddress[channel], size, 0 != (ctrl & (rp2350 ? 0x40u : 0x20u)),
            rp2350 && 0 != (ctrl & 0x80), ringOnWrite ? ring : 0);
        uint mode = rp2350 ? count[channel] >> 28 : 0;
        if (0xF == mode) return;
        uint remaining = (count[channel] & CountMask) - 1;
        count[channel] = (count[channel] & ~CountMask) | remaining;
        if (0 == remaining) Complete(channel, true);
    }

    static uint Step(uint address, int size, bool increment, bool reverse, uint ring)
    {
        uint next = address;
        if (increment) next = reverse ? address - (uint)size : address + (uint)size;
        else if (reverse) next = address + 2u * (uint)size;
        if (0 == ring) return next;
        uint mask = (1u << (int)ring) - 1;
        return (address & ~mask) | (next & mask);
    }

    const int ReadErrorBit = 30, WriteErrorBit = 29;
    const uint Errors = 1u << ReadErrorBit | 1u << WriteErrorBit;

    void Fail(int channel, int bit)
    {
        control[channel] |= 1u << bit;
        SetBusy(channel, false);
        raw |= 1u << channel;
    }

    /// <summary>The channel that last completed a write, or -1. The RP2350 takes a channel with no transfers left, or one that is
    /// aborted, to have just written if it was the last to do so, and fires its CHAIN_TO then only (errata RP2350-E5 and E8).</summary>
    int lastWriter = -1;

    void Complete(int channel, bool wrote)
    {
        SetBusy(channel, false);
        uint ctrl = control[channel];
        if (0 == (ctrl & (1u << QuietBit))) raw |= 1u << channel;
        if (rp2350 && 1 == reload[channel] >> 28) Trigger(channel);
        if (wrote || !rp2350 || channel == lastWriter) FireChain(channel);
    }

    void FireChain(int channel)
    {
        int chain = (int)((control[channel] >> ChainShift) & 0xF);
        if (chain != channel && Channels > chain && LevelOf(channel) >= LevelOf(chain)) Trigger(chain);
    }

    void Abort(uint channels)
    {
        bool fires = rp2350 && 0 <= lastWriter && busy[lastWriter] && 0 != (channels & (1u << lastWriter));
        for (int channel = 0; Channels > channel; ++channel)
            if (0 != (channels & (1u << channel))) SetBusy(channel, false);
        if (fires) FireChain(lastWriter);
    }

    void Trigger(int channel)
    {
        if (0 == (control[channel] & 1) || busy[channel] || (rp2350 && 0 != (control[channel] & Errors))) return;
        SetBusy(channel, true);
        credits[channel] = 0;
        count[channel] = reload[channel];
        if (0 == (count[channel] & CountMask) && (!rp2350 || 0xF != count[channel] >> 28)) Complete(channel, false);
    }

    void Sniff(uint value, int size)
    {
        if (0 != (sniffControl & 0x200))
            value = 4 == size ? System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(value)
                : 2 == size ? (uint)System.Buffers.Binary.BinaryPrimitives.ReverseEndianness((ushort)value) : value;
        uint calc = (sniffControl >> 5) & 0xF;
        switch (calc)
        {
            case 0xE:
                sniffData ^= (uint)(System.Numerics.BitOperations.PopCount(value & SizeMask(size)) & 1);
                return;
            case 0xF:
                sniffData += value & SizeMask(size);
                return;
        }
        for (int b = 0; size > b; ++b)
        {
            uint data = (value >> (8 * b)) & 0xFF;
            if (0 != (calc & 1)) data = ReverseByte(data);
            if (2 > calc)
            {
                sniffData ^= data << 24;
                for (int bit = 0; 8 > bit; ++bit)
                    sniffData = 0 != (sniffData & 0x8000_0000) ? (sniffData << 1) ^ 0x04C1_1DB7 : sniffData << 1;
            }
            else if (4 > calc)
            {
                uint crc = sniffData & 0xFFFF;
                crc ^= data << 8;
                for (int bit = 0; 8 > bit; ++bit) crc = 0 != (crc & 0x8000) ? ((crc << 1) ^ 0x1021) & 0xFFFF : (crc << 1) & 0xFFFF;
                sniffData = (sniffData & 0xFFFF_0000) | crc;
            }
        }
    }

    static uint SizeMask(int size) => 4 == size ? 0xFFFF_FFFF : (1u << (8 * size)) - 1;

    static uint ReverseByte(uint value)
    {
        uint result = 0;
        for (int bit = 0; 8 > bit; ++bit) result |= ((value >> bit) & 1) << (7 - bit);
        return result;
    }

    // The registers of each alias block, in order: 0 read address, 1 write address, 2 transfer count, 3 control.
    static readonly int[][] Aliases = [[0, 1, 2, 3], [3, 0, 1, 2], [3, 2, 0, 1], [3, 1, 2, 0]];

    public uint Read(uint offset)
    {
        if (Channels * 0x40u > offset)
        {
            int channel = (int)(offset / 0x40);
            int field = Aliases[(offset >> 4) & 3][(offset >> 2) & 3];
            return field switch
            {
                0 => readAddress[channel],
                1 => writeAddress[channel],
                2 => count[channel],
                _ => control[channel] | (busy[channel] ? 1u << BusyBit : 0) | (0 != (control[channel] & Errors) ? 0x8000_0000u : 0),
            };
        }
        if (0x800 <= offset && 0x800 + Channels * 0x40u > offset)
        {
            int channel = (int)((offset - 0x800) / 0x40);
            return (offset & 0x3F) switch { 0x00 => (uint)credits[channel], 0x04 => reload[channel], _ => 0 };
        }
        uint local = offset - 0x400;
        uint all = (uint)((1L << Channels) - 1);
        if (rp2350)
        {
            if (0x40 > local)
            {
                int line = (int)(local >> 4);
                return (local & 0xF) switch
                {
                    0x0 => raw,
                    0x4 => enable[line],
                    0x8 => force[line],
                    _ => (raw | force[line]) & enable[line] & all & channelsUpTo[InterruptLevel(line)],
                };
            }
            if (InSecuritySettings(offset) || InMpu(offset)) return ReadSecurity(offset);
            local -= 0x20;
        }
        else
        {
            switch (local)
            {
                case 0x00: return raw;
                case 0x04: return enable[0];
                case 0x08: return force[0];
                case 0x0C: return (raw | force[0]) & enable[0] & all;
                case 0x10: return raw;
                case 0x14: return enable[1];
                case 0x18: return force[1];
                case 0x1C: return (raw | force[1]) & enable[1] & all;
            }
        }
        switch (local)
        {
            case 0x20: case 0x24: case 0x28: case 0x2C: return timers[(local - 0x20) / 4];
            case 0x34: return sniffControl;
            case 0x38:
                uint data = sniffData;
                if (0 != (sniffControl & 0x400)) data = Reverse32(data);
                if (0 != (sniffControl & 0x800)) data = ~data;
                return data;
            case 0x40: return 0;
            case 0x44: return 0;
            case 0x48: return (uint)Channels;
        }
        return other.GetValueOrDefault(offset);
    }

    static uint Reverse32(uint value)
    {
        uint result = 0;
        for (int bit = 0; 32 > bit; ++bit) result |= ((value >> bit) & 1) << (31 - bit);
        return result;
    }

    public void Write(uint offset, uint value)
    {
        if (Channels * 0x40u > offset)
        {
            int channel = (int)(offset / 0x40);
            int block = (int)((offset >> 4) & 3);
            int field = Aliases[block][(offset >> 2) & 3];
            bool trigger = 3 == ((offset >> 2) & 3);
            bool quiet = 0 != (control[channel] & (1u << QuietBit));
            if (rp2350) channelSecurity[channel] |= LockBit;
            switch (field)
            {
                case 0: readAddress[channel] = value; break;
                case 1: writeAddress[channel] = value; break;
                case 2: reload[channel] = value & (rp2350 ? 0xFFFF_FFFFu : CountMask); break;
                default:
                    // READ_ERROR and WRITE_ERROR (bits 30 and 29) clear when 1 is written.
                    uint errors = control[channel] & Errors & ~value;
                    control[channel] = (value & ControlMask & ~(1u << BusyBit)) | errors;
                    connectionsKnown = false;
                    break;
            }
            if (!trigger) return;
            if (0 == value)
            {
                // A null trigger ends a chain: with IRQ_QUIET, it raises the channel's interrupt.
                if (quiet) raw |= 1u << channel;
                return;
            }
            Trigger(channel);
            return;
        }
        if (0x800 <= offset && 0x800 + Channels * 0x40u > offset)
        {
            int channel = (int)((offset - 0x800) / 0x40);
            if (0 == (offset & 0x3F)) credits[channel] = 0;
            return;
        }
        uint local = offset - 0x400;
        uint all = (uint)((1L << Channels) - 1);
        if (rp2350)
        {
            if (0x40 > local)
            {
                int line = (int)(local >> 4);
                switch (local & 0xF)
                {
                    case 0x0: raw &= ~value; break;
                    case 0xC: raw &= ~(value & channelsUpTo[InterruptLevel(line)]); break;
                    case 0x4: enable[line] = value & all; break;
                    case 0x8: force[line] = value & all; break;
                }
                return;
            }
            if (InSecuritySettings(offset))
            {
                WriteSecuritySettings(offset, value, HighestLevel);
                return;
            }
            if (InMpu(offset))
            {
                WriteMpu(offset, value, HighestLevel);
                return;
            }
            local -= 0x20;
        }
        else
        {
            switch (local)
            {
                case 0x00: case 0x0C: case 0x10: case 0x1C: raw &= ~value; return;
                case 0x04: enable[0] = value & all; return;
                case 0x08: force[0] = value & all; return;
                case 0x14: enable[1] = value & all; return;
                case 0x18: force[1] = value & all; return;
            }
        }
        switch (local)
        {
            case 0x20: case 0x24: case 0x28: case 0x2C: timers[(local - 0x20) / 4] = value; return;
            case 0x30:
                for (int channel = 0; Channels > channel; ++channel)
                    if (0 != (value & (1u << channel))) Trigger(channel);
                return;
            case 0x34: sniffControl = value & 0xFFF; return;
            case 0x38: sniffData = value; return;
            case 0x44:
                Abort(value);
                return;
        }
        other[offset] = value;
    }
}
