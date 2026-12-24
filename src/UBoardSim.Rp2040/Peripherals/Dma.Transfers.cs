// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, section 2.5 (DMA); RP2350 Datasheet, section 12.6 (DMA).

using System.Buffers.Binary;
using System.Numerics;
using UBoardSim.Arm;

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>
/// The DMA's transfers in time, as a Pico and a Pico 2 W make them (tools/measurements/rp_dma_bus). A read master and a write
/// master work side by side, each with one access on the bus at a time. A transfer's read can start in the cycle after the read
/// before it, or as many cycles later as that read held its bus (3 on the APB), and its write in the second cycle after its
/// read ends. So transfers between memories that never meet take a cycle each, and those that share a port take turns with
/// it. The channel that a finished one chains to makes its first read in the second cycle after the last write.
/// <para>
/// The reads of the running channels follow one another in rounds: each high-priority channel once, then one of the others.
/// A channel paced by a peripheral's FIFO makes its first read two cycles later, and moves its data when it reads, since the FIFO's level at that time decides
/// whether the next transfer may go.
/// </para>
/// </summary>
public sealed partial class Dma
{
    /// <summary>The transfers that can have been read and not yet written (the depth is unmeasured, but is at least 4).</summary>
    const int PipelineDepth = 8;

    /// <summary>The longest a core waits for one access, so that an endless high-priority channel does not stop the simulation.
    /// </summary>
    const ulong LongestCoreWait = 100_000;

    const ulong Never = ulong.MaxValue;

    struct Transfer
    {
        public int Channel, Size, Cycles, Port;
        public uint Address, Value;
        public ulong Ready;
        public bool Written, Last;
    }

    readonly Transfer[] pipeline = new Transfer[PipelineDepth];
    int oldest, inPipeline;

    /// <summary>The cycle the DMA has run up to, and those from which each master can start an access.</summary>
    ulong now, readFree, writeFree;

    /// <summary>The cycle in which the last write made ahead of its turn ends (see <see cref="Read"/>).</summary>
    ulong storedUntil;

    /// <summary>The first cycle a channel can read in.</summary>
    readonly ulong[] startCycle;

    readonly BusArbiter arbiter;
    readonly IBusPorts? ports;

    /// <summary>The cycle of clk_sys a core's present access is made in; null takes the DMA's own.</summary>
    public Func<ulong>? CoreCycle { get; set; }

    /// <summary>The cycle of the DMA's present access, or null while it makes none.</summary>
    public ulong? AccessCycle { get; private set; }

    /// <summary>The first read of a channel that the present access or completion starts.</summary>
    ulong? followingStart;

    /// <summary>The transfers made for a peripheral's FIFO since power-on.</summary>
    public ulong LevelTransfers { get; private set; }

    /// <summary>The cycle of clk_sys in which a level DREQ that is not asserted will be, where that is known; else 0.</summary>
    public Func<int, ulong>? DreqCycle { get; init; }

    /// <summary>Lets the DMA run for <paramref name="cycles"/> more cycles.</summary>
    public void Tick(ulong cycles) => RunTo(now + cycles);

    /// <summary>Runs the DMA up to cycle <paramref name="end"/>, counted since power-on.</summary>
    public void RunTo(ulong end)
    {
        if (now >= end) return;
        while (0 != busyMask || 0 != inPipeline)
        {
            var next = Next();
            if (Math.Min(next.ReadCycle, next.WriteCycle) >= end) break;
            if (next.WriteFirst(this)) Write(next.WriteCycle);
            else Read(next.Reader, next.ReadPort, next.ReadCycle);
        }
        now = end;
        CountTimers(end);
    }

    /// <summary>The next read and the next write, each at the first cycle its master and its port are free, or never.</summary>
    readonly record struct Accesses(int Reader, int ReadPort, ulong ReadCycle, int WritePort, ulong WriteCycle)
    {
        public bool WriteFirst(Dma dma) => WriteCycle < ReadCycle || (WriteCycle == ReadCycle
            && (0 > ReadPort || ReadPort != WritePort || dma.arbiter.Prefers(BusMaster.DmaWrite, BusMaster.DmaRead, ReadPort, ReadCycle)));
    }

    Accesses Next()
    {
        int reader = -1, readPort = -1, writePort = -1;
        ulong readCycle = Never, writeCycle = Never;
        if (0 != inPipeline)
        {
            ref var transfer = ref pipeline[oldest];
            writePort = transfer.Port;
            writeCycle = arbiter.FreeFrom(writePort, Math.Max(now, Math.Max(transfer.Ready, writeFree)));
        }
        if (0 != busyMask && PipelineDepth > inPipeline)
        {
            reader = NextReader(out ulong ready);
            if (0 <= reader)
            {
                readPort = PortOf(readAddress[reader]);
                readCycle = arbiter.FreeFrom(readPort, ready);
            }
        }
        return new Accesses(reader, readPort, readCycle, writePort, writeCycle);
    }

    int PortOf(uint address) => ports?.PortOf(address) ?? -1;

    // ------------------------------------------------------------------------------------------------ Scheduling

    int lastHigh = -1, lastLow = -1;

    /// <summary>The high-priority channels that have read in this round.</summary>
    uint servedHigh;

    bool HighPriority(int channel) => 0 != (control[channel] & 2);

    /// <summary>The channel whose read comes next and the cycle it could start in, or -1 when none can read.</summary>
    int NextReader(out ulong ready)
    {
        ready = Never;
        ulong from = Math.Max(now, readFree);
        uint candidates = 0;
        for (uint rest = busyMask; 0 != rest; rest &= rest - 1)
        {
            int channel = BitOperations.TrailingZeroCount(rest);
            ulong cycle = ReadyFrom(channel, from);
            if (cycle > ready || Never == cycle) continue;
            if (cycle < ready) candidates = 0;
            ready = cycle;
            candidates |= 1u << channel;
        }
        if (0 == (candidates & (candidates - 1))) return 0 == candidates ? -1 : BitOperations.TrailingZeroCount(candidates);
        uint high = 0;
        for (uint rest = candidates; 0 != rest; rest &= rest - 1)
        {
            int channel = BitOperations.TrailingZeroCount(rest);
            if (HighPriority(channel)) high |= 1u << channel;
        }
        uint low = candidates & ~high, unserved = high & ~servedHigh;
        return 0 != unserved ? After(unserved, lastHigh) : 0 != low ? After(low, lastLow) : After(high, lastHigh);
    }

    /// <summary>The first channel of a set after <paramref name="last"/>, in a circle.</summary>
    static int After(uint channels, int last)
    {
        uint later = channels & ~((2u << last) - 1);
        return BitOperations.TrailingZeroCount(0 > last || 0 == later ? channels : later);
    }

    void Served(int channel)
    {
        if (HighPriority(channel))
        {
            if (0 != (servedHigh & (1u << channel))) servedHigh = 0;
            servedHigh |= 1u << channel;
            lastHigh = channel;
            return;
        }
        servedHigh = 0;
        lastLow = channel;
    }

    /// <summary>The first cycle from <paramref name="from"/> on in which a running channel may read, or never as things are.
    /// </summary>
    ulong ReadyFrom(int channel, ulong from)
    {
        if (0 == (control[channel] & 1) || (0 == (count[channel] & CountMask) && !Endless(channel))) return Never;
        ulong cycle = Math.Max(from, startCycle[channel]);
        int dreq = DreqOf(channel);
        if (DreqPermanent == dreq || 0 < credits[channel]) return cycle;
        if (!Connected(channel)) return Never;
        if (DreqTimer0 <= dreq) return Math.Max(cycle, NextPulse(dreq - DreqTimer0));
        AccessCycle = cycle;
        bool asserted = DreqLevel?.Invoke(dreq) ?? false;
        AccessCycle = null;
        if (asserted) return cycle;
        ulong later = DreqCycle?.Invoke(dreq) ?? 0;
        return later > cycle ? later : Never;
    }

    bool Endless(int channel) => rp2350 && 0xF == count[channel] >> 28;

    // ------------------------------------------------------------------------------------------------ Pacing timers

    /// <summary>The cycle the pacing timers have counted up to.</summary>
    ulong timersCounted;

    /// <summary>Counts the pacing timers' pulses up to <paramref name="cycle"/>.</summary>
    void CountTimers(ulong cycle)
    {
        if (cycle <= timersCounted) return;
        ulong cycles = cycle - timersCounted;
        timersCounted = cycle;
        for (int timer = 0; 4 > timer; ++timer)
        {
            uint x = timers[timer] >> 16, y = timers[timer] & 0xFFFF;
            if (0 == x || 0 == y) continue;
            ulong total = timerFractions[timer] + x * cycles;
            timerFractions[timer] = total % y;
            Request(DreqTimer0 + timer, total / y);
        }
    }

    ulong NextPulse(int timer)
    {
        uint x = timers[timer] >> 16, y = timers[timer] & 0xFFFF;
        return 0 == x || 0 == y ? Never : timersCounted + (y - timerFractions[timer] + x - 1) / x;
    }

    // ------------------------------------------------------------------------------------------------ Transfers

    void Read(int channel, int port, ulong cycle)
    {
        CountTimers(cycle);
        Served(channel);
        bool byLevel = false;
        if (0 < credits[channel]) --credits[channel];
        else byLevel = DreqPermanent != DreqOf(channel);
        uint ctrl = control[channel], address = readAddress[channel];
        int size = (int)((ctrl >> 2) & 3) switch { 0 => 1, 1 => 2, _ => 4 };
        uint value = 0;
        int cycles = 1;
        bool refused = false;
        AccessCycle = cycle;
        if (rp2350) PresentLevel(channel);
        if (!MpuAllows(channel, address)) refused = true;
        else
        {
            try
            {
                cycles += bus.AccessWaitCycles(address, size, false);
                value = size switch { 4 => bus.Read32(address & ~3u), 2 => bus.Read16(address & ~1u), _ => bus.Read8(address) };
                cycles += bus.TakeWaitCycles();
            }
            catch (ArmBusException)
            {
                refused = true;
            }
        }
        AccessCycle = null;
        readFree = cycle + (ulong)cycles;
        arbiter.Take(port, BusMaster.DmaRead, cycle, cycles);
        if (refused)
        {
            Fail(channel, ReadErrorBit);
            return;
        }
        if (0 != (ctrl & (1u << SwapBit)))
            value = size switch { 4 => BinaryPrimitives.ReverseEndianness(value), 2 => BinaryPrimitives.ReverseEndianness((ushort)value), _ => value };
        var transfer = new Transfer
        {
            Channel = channel, Size = size, Value = value, Address = writeAddress[channel], Port = PortOf(writeAddress[channel]), Ready = readFree + 1,
        };
        uint ring = (ctrl >> RingShift) & 0xF;
        bool ringOnWrite = 0 != (ctrl & (1u << RingSelectBit));
        readAddress[channel] = Step(address, size, 0 != (ctrl & 0x10), rp2350 && 0 != (ctrl & 0x20), ringOnWrite ? 0 : ring);
        writeAddress[channel] = Step(writeAddress[channel], size, 0 != (ctrl & (rp2350 ? 0x40u : 0x20u)),
            rp2350 && 0 != (ctrl & 0x80), ringOnWrite ? ring : 0);
        if (!Endless(channel))
        {
            uint remaining = (count[channel] & CountMask) - 1;
            count[channel] = (count[channel] & ~CountMask) | remaining;
            transfer.Last = 0 == remaining;
        }
        if (byLevel)
        {
            ulong turn = Math.Max(Math.Max(transfer.Ready, writeFree), storedUntil);
            if (!Store(ref transfer, turn)) return;
            storedUntil = turn + (ulong)transfer.Cycles;
            ++LevelTransfers;
        }
        pipeline[(oldest + inPipeline) % PipelineDepth] = transfer;
        ++inPipeline;
    }

    /// <summary>Makes the write of the oldest transfer.</summary>
    void Write(ulong cycle)
    {
        var transfer = pipeline[oldest];
        oldest = (oldest + 1) % PipelineDepth;
        --inPipeline;
        if (!transfer.Written && !Store(ref transfer, cycle)) return;
        writeFree = cycle + (ulong)transfer.Cycles;
        arbiter.Take(transfer.Port, BusMaster.DmaWrite, cycle, transfer.Cycles);
        if (!transfer.Last || !busy[transfer.Channel]) return;
        // The RP2040 ends a channel a cycle before a slow write leaves the bus.
        ulong ended = writeFree - (!rp2350 && 1 < transfer.Cycles ? 1u : 0);
        followingStart = ended + 1;
        Complete(transfer.Channel, true);
        followingStart = null;
    }

    /// <summary>Puts a transfer's data on the bus. Returns false for a refused write, which stops the channel.</summary>
    bool Store(ref Transfer transfer, ulong cycle)
    {
        int channel = transfer.Channel;
        uint address = transfer.Address, value = transfer.Value;
        transfer.Written = true;
        transfer.Cycles = 1;
        AccessCycle = cycle;
        followingStart = cycle + 2;
        try
        {
            if (rp2350) PresentLevel(channel);
            if (!MpuAllows(channel, address)) throw new ArmBusException(address, true);
            transfer.Cycles += bus.AccessWaitCycles(address, transfer.Size, true);
            switch (transfer.Size)
            {
                case 4: bus.Write32(address & ~3u, value); break;
                case 2: bus.Write16(address & ~1u, (ushort)value); break;
                default: bus.Write8(address, (byte)value); break;
            }
            transfer.Cycles += bus.TakeWaitCycles();
        }
        catch (ArmBusException)
        {
            DropTransfers(channel);
            Fail(channel, WriteErrorBit);
            return false;
        }
        finally
        {
            AccessCycle = null;
            followingStart = null;
        }
        lastWriter = channel;
        if (0 != (control[channel] & (1u << SniffBit)) && 0 != (sniffControl & 1) && channel == (int)((sniffControl >> 1) & 0xF)
            && SnifferLevel >= LevelOf(channel))
            Sniff(value, transfer.Size);
        return true;
    }

    /// <summary>Takes the writes of a channel that failed out of the pipeline.</summary>
    void DropTransfers(int channel)
    {
        int kept = 0;
        for (int i = 0; inPipeline > i; ++i)
        {
            var transfer = pipeline[(oldest + i) % PipelineDepth];
            if (channel != transfer.Channel) pipeline[(oldest + kept++) % PipelineDepth] = transfer;
        }
        inPipeline = kept;
    }

    // ------------------------------------------------------------------------------------------------ The cores

    /// <summary>
    /// Runs the DMA up to a core's access in <paramref name="cycle"/> and gives the cycles that access waits for a port the
    /// DMA holds. The access itself takes <paramref name="cycles"/>. The cores' turns run one after the other, so an access of
    /// a turn that the DMA has already run past waits for nothing.
    /// </summary>
    public int DelayCore(int core, uint address, ulong cycle, int cycles)
    {
        int port = PortOf(address);
        cycle = Math.Max(cycle, arbiter.CoreFree[core]);
        if (now > cycle) return 0;
        ulong start = cycle;
        for (;;)
        {
            RunTo(start);
            if (0 > port) return 0;
            ulong free = arbiter.FreeFrom(port, start);
            if (free > start)
            {
                start = free;
                continue;
            }
            if (cycle + LongestCoreWait < start || !Precedes(core, port, start)) break;
            RunTo(start + 1);
        }
        arbiter.Take(port, BusMaster.Core, start, cycles);
        arbiter.CoreFree[core] = start + (ulong)cycles;
        return (int)(start - cycle);
    }

    /// <summary>Whether the DMA takes <paramref name="port"/> in <paramref name="cycle"/> before a core that asks for it then.
    /// </summary>
    bool Precedes(int core, int port, ulong cycle)
    {
        var next = Next();
        return (port == next.ReadPort && cycle == next.ReadCycle && arbiter.Prefers(BusMaster.DmaRead, BusMaster.Core, port, cycle, core))
            || (port == next.WritePort && cycle == next.WriteCycle && arbiter.Prefers(BusMaster.DmaWrite, BusMaster.Core, port, cycle, core));
    }

    /// <summary>Tells the arbiter whether the cores may meet the DMA.</summary>
    void RunnerChanged() => arbiter.Runner = Active && !PacedByFifo ? this : null;
}
