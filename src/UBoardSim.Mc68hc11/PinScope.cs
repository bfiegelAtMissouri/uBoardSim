// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Hc11;
namespace UBoardSim.Mc68hc11;

/// <summary>A level change of one pin.</summary>
public readonly record struct Edge(long Cycle, bool Level);

/// <summary>Measured period, frequency, and duty cycle of one pin.</summary>
public sealed record PinMeasurement(long PeriodCycles, long HighCycles, double FrequencyHz, double DutyPercent);

/// <summary>Extracts single-pin waveforms from <see cref="IoPorts.PinLog"/> and measures them.</summary>
public static class PinScope
{
    /// <summary>E-clock frequency used to convert cycles to time: 2 MHz (8 MHz crystal, the usual 68HC11 configuration).</summary>
    public const double EClockHz = 2_000_000;

    /// <summary>Level changes of one pin, in time order, starting with the pin's level at the first log entry.</summary>
    public static List<Edge> Edges(IReadOnlyList<PinEvent> log, PortId port, int bit)
    {
        var edges = new List<Edge>();
        bool? last = null;
        foreach (var e in log)
        {
            if (e.Port != port) continue;
            bool level = 0 != (e.Pins & (1 << bit));
            if (level == last) continue;
            edges.Add(new Edge(e.Cycle, level));
            last = level;
        }
        return edges;
    }

    /// <summary>
    /// Like <see cref="Edges"/>, but scans the log backward and stops once it has the level at
    /// <paramref name="sinceCycle"/> and at least <paramref name="minEdges"/> edges. Fast enough to call on every screen update.
    /// </summary>
    public static List<Edge> RecentEdges(IReadOnlyList<PinEvent> log, PortId port, int bit, long sinceCycle, int minEdges = 5)
    {
        var rev = new List<Edge>();
        bool? newer = null;   // level of the event just after the one being examined
        long newerCycle = 0;
        for (int i = log.Count - 1; 0 <= i; --i)
        {
            var e = log[i];
            if (e.Port != port) continue;
            bool level = 0 != (e.Pins & (1 << bit));
            if (newer is bool n && n != level) rev.Add(new Edge(newerCycle, n));
            newer = level;
            newerCycle = e.Cycle;
            if (e.Cycle < sinceCycle && rev.Count >= minEdges) break;
        }
        if (newer is bool first) rev.Add(new Edge(newerCycle, first));
        rev.Reverse();
        return rev;
    }

    /// <summary>
    /// Measures the most recent complete period (rising edge to rising edge). Returns null if the pin has not
    /// completed a full period. <paramref name="clockHz"/> is the frequency of the clock the edges' cycles count.
    /// </summary>
    public static PinMeasurement? Measure(IReadOnlyList<Edge> edges, double clockHz = EClockHz)
    {
        // Find the last two rising edges with a falling edge between them.
        int lastRise = -1, prevRise = -1;
        for (int i = edges.Count - 1; 0 < i; --i)
        {
            if (!edges[i].Level || edges[i - 1].Level) continue;   // rising edge = low followed by high
            if (0 > lastRise) lastRise = i;
            else { prevRise = i; break; }
        }
        if (0 > prevRise) return null;
        long period = edges[lastRise].Cycle - edges[prevRise].Cycle;
        if (0 >= period) return null;
        long high = edges[prevRise + 1].Cycle - edges[prevRise].Cycle;   // next edge after a rise is a fall
        return new PinMeasurement(period, high, clockHz / period, 100.0 * high / period);
    }
}
