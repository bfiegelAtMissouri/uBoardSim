// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-S3 Technical Reference Manual, chapter 37 (Remote Control Peripheral), section 37.3.4 (transmitter: the
// idle level and the carrier); fields from ESP-IDF soc/esp32s3/register/soc/rmt_reg.h.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>The transmit channels' output lines: each symbol's two levels, with the carrier on them when it is enabled, and
/// the idle level between frames.</summary>
public sealed partial class Rmt
{
    // CHnCONF0.
    const uint IdleHigh = 1u << 5, CarrierEnable = 1u << 21, CarrierOnHigh = 1u << 22;

    /// <summary>Whether something follows a channel's line now, so that each edge has to appear on it.</summary>
    public Func<int, bool>? LineWatched { get; set; }

    /// <summary>Called with a channel whose line changed and how many APB ticks ago it did.</summary>
    public Action<int, double>? LineChanged { get; set; }

    public const int TransmitChannels = Channels;

    /// <summary>Puts the first <paramref name="count"/> transmit channels on the GPIO matrix's output signals from
    /// <paramref name="signal0"/>.</summary>
    internal void Connect(Gpio gpio, int signal0, double apbHz, int count)
    {
        for (int n = 0; count > n; ++n)
        {
            int own = n;
            gpio.ConnectSignal((uint)(signal0 + n), () => Level(own));
        }
        LineWatched = n => count > n && gpio.Watched((uint)(signal0 + n));
        LineChanged = (n, age) => gpio.Report((uint)(signal0 + n), age / apbHz);
        ticksPerSecond = apbHz;
        gpio.ListenOn(Enumerable.Range(RxSignal, Channels));
    }

    /// <summary>The level of a transmit channel's line.</summary>
    public bool Level(int n) => channel[n].Running || 0 < channel[n].Edges.Count ? channel[n].Line : IdleLevel(channel[n]);

    static bool IdleLevel(TxChannel c) => 0 != (c.Conf0 & IdleHigh);

    /// <summary>APB ticks until the next edge that something follows, or null.</summary>
    ulong? NextEdge
    {
        get
        {
            ulong? best = null;
            foreach (var c in channel)
                if (c.Edges.TryPeek(out var edge))
                {
                    ulong wait = (ulong)Math.Max(1, Math.Ceiling(edge.At - now));
                    if (best is null || wait < best) best = wait;
                }
            return best;
        }
    }

    void SetLine(int n, bool level, double age)
    {
        if (level == channel[n].Line) return;
        channel[n].Line = level;
        LineChanged?.Invoke(n, age);
    }

    void MoveLine(int n)
    {
        var edges = channel[n].Edges;
        while (edges.TryPeek(out var edge) && edge.At <= now)
        {
            edges.Dequeue();
            SetLine(n, edge.Level, now - edge.At);
        }
    }

    // A symbol starts TicksOwed ago.
    void LaySymbol(int n, TxChannel c, uint symbol, long divider)
    {
        if (true != LineWatched?.Invoke(n)) return;
        double at = (double)now - c.TicksOwed;
        long first = (symbol & 0x7FFF) * divider, second = (symbol >> 16 & 0x7FFF) * divider;
        LayLevel(c, at, first, 0 != (symbol & 0x8000));
        if (0 != second) LayLevel(c, at + first, second, 0 != (symbol & 0x8000_0000));
    }

    void LayLevel(TxChannel c, double at, long duration, bool level)
    {
        c.Edges.Enqueue((at, level));
        if (0 == (c.Conf0 & CarrierEnable) || level != (0 != (c.Conf0 & CarrierOnHigh))) return;
        // CHnCARRIER_DUTY: the carrier's high (bits 16 to 31) and low (bits 0 to 15) times, each plus 1, in ticks of the group
        // clock, which the transmitters take for the APB clock here.
        uint high = (c.Carrier >> 16) + 1, low = (c.Carrier & 0xFFFF) + 1;
        uint on = level ? high : low, off = level ? low : high;
        double t = at + on;
        for (bool isOn = false; at + duration > t; isOn = !isOn)
        {
            c.Edges.Enqueue((t, isOn ? level : !level));
            t += isOn ? on : off;
        }
    }

    void LayIdle(int n, TxChannel c)
    {
        if (true == LineWatched?.Invoke(n) || 0 < c.Edges.Count) c.Edges.Enqueue(((double)now - c.TicksOwed, IdleLevel(c)));
        else c.Line = IdleLevel(c);
    }
}
