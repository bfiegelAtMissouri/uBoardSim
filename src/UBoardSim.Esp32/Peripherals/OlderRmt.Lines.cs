// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32 Technical Reference Manual, section 30.2.4 (transmitter: the carrier and the idle level) and register 30.11, whose
// unit for the carrier's times, REF_TICK or APB_CLK cycles, ESP-IDF's rmt_tx.c and rmt_legacy.c also take; ESP32-S2 Technical
// Reference Manual, section 31.2.4 (the end marker's level, and the carrier's times plus 1).

namespace UBoardSim.Esp32.Peripherals;

/// <summary>The channels' output lines: each symbol's two levels, with the carrier on them when it is enabled, and the idle level
/// between frames. The carrier begins with its on time at each level's start.</summary>
public sealed partial class OlderRmt
{
    // CHnCONF0's CARRIER_EN and CARRIER_OUT_LV, and CHnCONF1's IDLE_OUT_LV and IDLE_OUT_EN.
    const uint CarrierEnable = 1u << 28, CarrierOnHigh = 1u << 29, IdleHigh = 1u << 18, IdleEnable = 1u << 19;

    /// <summary>Whether something follows a channel's line now, so that each edge has to appear on it.</summary>
    public Func<int, bool>? LineWatched { get; set; }

    /// <summary>Called with a channel whose line changed and how many APB ticks ago it did.</summary>
    public Action<int, double>? LineChanged { get; set; }

    /// <summary>Channel <paramref name="n"/>'s output level: that of the symbol being sent, with the carrier, or when idle IDLE_OUT_LV
    /// if IDLE_OUT_EN is set and the last end marker's level if not, low before the first.</summary>
    public bool OutputLevel(int n)
    {
        var c = channel[n];
        if (c.Reporting) return c.Line;
        if (!c.Running || c.Symbol is not uint symbol || 0 <= c.TicksOwed) return IdleLevel(n);
        long perTick = ApbTicksPerRmtTick(n), remaining = -c.TicksOwed;
        long first = (symbol & 0x7FFF) * perTick, second = (symbol >> 16 & 0x7FFF) * perTick;
        bool isFirst = remaining > second;
        bool level = 0 != (symbol & (isFirst ? 0x8000u : 0x8000_0000u));
        if (Carrier(n, level) is not var (on, off)) return level;
        long into = (isFirst ? first + second : second) - remaining;
        return into % (on + off) < on ? level : !level;
    }

    bool IdleLevel(int n)
    {
        uint conf1 = Conf1(n);
        return 0 != (conf1 & IdleEnable) ? 0 != (conf1 & IdleHigh) : channel[n].EndLevel;
    }

    /// <summary>How long the carrier leaves <paramref name="level"/> as it is and then inverts it, in APB ticks, or null if the
    /// channel puts none on that level.</summary>
    (long On, long Off)? Carrier(int n, bool level)
    {
        uint conf0 = Conf0(n);
        if (0 == (conf0 & CarrierEnable) || level != (0 != (conf0 & CarrierOnHigh))) return null;
        // CHnCARRIER_DUTY: the high time in bits 16 to 31 and the low time in bits 0 to 15. The ESP32 takes 0 as 65536 (rmt_ll.h).
        uint duty = registers.Read(layout.Carrier + 4 * (uint)n);
        long Time(uint field) => (layout.Esp32S2 ? field + 1 : 0 == field ? 0x1_0000 : field) * ApbTicksPerBaseTick(n);
        long high = Time(duty >> 16), low = Time(duty & 0xFFFF);
        return level ? (high, low) : (low, high);
    }

    void SetLine(int n, bool level, double age)
    {
        if (level == channel[n].Line) return;
        channel[n].Line = level;
        LineChanged?.Invoke(n, age);
    }

    void MoveLine(int n)
    {
        var c = channel[n];
        while (c.Edges.TryPeek(out var edge) && edge.At <= now)
        {
            c.Edges.Dequeue();
            SetLine(n, edge.Level, now - edge.At);
        }
        if (0 == c.Edges.Count && !c.Running) c.Reporting = false;
    }

    /// <summary>The line leaves what it was sending for the idle level.</summary>
    void StopEdges(int n)
    {
        channel[n].Edges.Clear();
        channel[n].Reporting = false;
        SetLine(n, IdleLevel(n), 0);
    }

    /// <summary>The idle level's settings may have been written.</summary>
    void ReportIdleLevels()
    {
        for (int n = 0; Channels > n; ++n)
            if (!channel[n].Running && !channel[n].Reporting) SetLine(n, IdleLevel(n), 0);
    }

    /// <summary>A symbol starts TicksOwed ago.</summary>
    void LaySymbol(int n, uint symbol, long perTick)
    {
        var c = channel[n];
        if (true != LineWatched?.Invoke(n))
        {
            if (0 == c.Edges.Count) c.Reporting = false;
            return;
        }
        double at = (double)now - c.TicksOwed;
        bool level = 0 != (symbol & 0x8000);
        // The first edge that something follows is told of whatever the line was.
        if (!c.Reporting) (c.Reporting, c.Line) = (true, !level);
        long first = (symbol & 0x7FFF) * perTick, second = (symbol >> 16 & 0x7FFF) * perTick;
        LayLevel(n, at, first, level);
        if (0 != second) LayLevel(n, at + first, second, 0 != (symbol & 0x8000_0000));
    }

    void LayLevel(int n, double at, long duration, bool level)
    {
        var edges = channel[n].Edges;
        edges.Enqueue((at, level));
        if (Carrier(n, level) is not var (on, off)) return;
        double time = at + on;
        for (bool isOn = false; at + duration > time; isOn = !isOn)
        {
            edges.Enqueue((time, isOn ? level : !level));
            time += isOn ? on : off;
        }
    }

    /// <summary>The idle level begins TicksOwed ago.</summary>
    void LayIdle(int n)
    {
        var c = channel[n];
        if (c.Reporting) c.Edges.Enqueue(((double)now - c.TicksOwed, IdleLevel(n)));
        else c.Line = IdleLevel(n);
    }
}
