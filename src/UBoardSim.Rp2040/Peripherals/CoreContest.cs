// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, section 2.1.1 (AHB-Lite crossbar); RP2350 Datasheet, section 2.1.1 (bus priority).

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>
/// The two cores competing for the crossbar's downstream ports, by the cycle of each access: a port takes one access at a time,
/// and of two masters that ask in the same cycle, the one of higher BUS_PRIORITY goes first,
/// else the one the port did not serve last. These rules give the times and the contested accesses a Pico and a Pico 2 W count
/// (tools/measurements/rp_contention).
/// <para>
/// The chip runs whichever core is behind, one instruction at a time, so an access may come before one that the other core has made
/// already. That one is then put off, and its master owes the wait (<see cref="TakeOwed"/>).
/// </para>
/// </summary>
/// <param name="separateFetches">Whether a core's instruction fetches and data accesses are masters of their own, as a Cortex-M33's
/// are, or share one, as a Cortex-M0+'s do.</param>
/// <param name="contested">Called for each wait of an access with the port, the number of accesses it waited for, and whether it had
/// not waited before.</param>
/// <param name="equalPort">The number of a port that knows no priorities (the RP2350's APB), or -1.</param>
public sealed class CoreContest(bool separateFetches, Action<int, int, bool> contested, int equalPort = -1)
{
    /// <summary>Core c's data accesses are master 2c, and its instruction fetches 2c + 1.</summary>
    public const int Masters = 4;
    const int Ports = 32, Nobody = -1;

    /// <summary>A master's latest accesses to a port, which followed one another without a gap: from <c>Start</c> to <c>End</c>, each
    /// <c>Length</c> cycles long. <c>Before</c> is whom the port served before them, and <c>Waited</c> the start of the last of them
    /// that had to wait.</summary>
    struct Run
    {
        public ulong Start, End, Length, Waited;
        public int Before;
    }

    readonly Run[] runs = new Run[Ports * Masters];
    readonly int[] servedLast = Enumerable.Repeat(Nobody, Ports).ToArray();
    readonly int[] owed = new int[Masters];

    /// <summary>The cycle each port's latest access ends in, whoever made it: an access from then on meets nothing.</summary>
    readonly ulong[] portEnd = new ulong[Ports];

    /// <summary>Whether a master owes cycles (<see cref="TakeOwed"/>).</summary>
    public bool Owing { get; private set; }

    /// <summary>BUS_PRIORITY: bit 0 is core 0's level and bit 4 core 1's.</summary>
    public uint Priority { get; set; }

    /// <summary>The cycles the master's last accesses were put off by the other core's since the last call.</summary>
    public int TakeOwed(int master)
    {
        int cycles = owed[master];
        owed[master] = 0;
        Owing = 0 != (owed[0] | owed[1] | owed[2] | owed[3]);
        return cycles;
    }

    int Requester(int master) => separateFetches ? master : master >> 1;

    bool High(int master, int port) => equalPort != port && 0 != (Priority >> (4 * (master >> 1)) & 1);

    /// <summary>Gives <paramref name="port"/> to <paramref name="master"/> for <paramref name="length"/> cycles, from
    /// <paramref name="cycle"/> on or as soon after as its turn comes. Returns the cycle it starts in.</summary>
    public ulong Take(int port, int master, ulong cycle, int length)
    {
        ulong start = cycle, span = (ulong)length;
        if (portEnd[port] <= cycle)
        {
            portEnd[port] = cycle + span;
            Append(ref runs[port * Masters + master], port, cycle, span);
            servedLast[port] = separateFetches ? master : master >> 1;
            return cycle;
        }
        int first = port * Masters, requester = Requester(master), waitedFor = 0;
        for (int other = 0; Masters > other; ++other)
        {
            if (requester == Requester(other)) continue;
            ref var run = ref runs[first + other];
            if (run.End <= start || run.Start >= start + span) continue;
            if (run.Start <= start && !GoesFirst(master, other, port, start, run))
            {
                // Wait for the access under way, or for the one that goes first, and look at every master again.
                start = run.Start + ((start - run.Start) / run.Length + 1) * run.Length;
                ++waitedFor;
                other = -1;
                continue;
            }
            ulong from = Math.Max(run.Start, start), delay = start + span - from;
            owed[other] += (int)delay;
            Owing = true;
            contested(port, 1, run.Waited != from);
            run.Start = run.Waited = from + delay;
            run.End += delay;
            portEnd[port] = Math.Max(portEnd[port], run.End);
            run.Before = requester;
        }
        if (start != cycle) contested(port, waitedFor, true);
        portEnd[port] = Math.Max(portEnd[port], start + span);
        Record(port, master, start, span, start != cycle);
        return start;
    }

    /// <summary>Whether <paramref name="master"/> goes before <paramref name="other"/>, whose accesses <paramref name="run"/>
    /// has at <paramref name="cycle"/> or began before it.</summary>
    bool GoesFirst(int master, int other, int port, ulong cycle, in Run run)
    {
        if (0 != (cycle - run.Start) % run.Length) return false;
        bool high = High(master, port);
        if (high != High(other, port)) return high;
        return cycle != run.Start || run.Before != Requester(master);
    }

    /// <summary>Adds an access to a master's run, or starts a new one with it.</summary>
    void Append(ref Run run, int port, ulong start, ulong span)
    {
        if (run.End != start || run.Length != span)
        {
            run.Start = start;
            run.Length = span;
            run.Waited = 0;
            run.Before = servedLast[port];
        }
        run.End = start + span;
    }

    void Record(int port, int master, ulong start, ulong span, bool waited)
    {
        int first = port * Masters, requester = Requester(master);
        bool last = true;
        for (int other = 0; Masters > other; ++other)
        {
            ref var later = ref runs[first + other];
            if (other == master || later.Start <= start || later.End <= start) continue;
            later.Before = requester;
            last = false;
        }
        ref var run = ref runs[first + master];
        Append(ref run, port, start, span);
        if (waited) run.Waited = start;
        if (last) servedLast[port] = requester;
    }
}
