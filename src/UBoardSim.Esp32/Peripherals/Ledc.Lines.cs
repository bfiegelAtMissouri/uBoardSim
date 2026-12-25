// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Numerics;

namespace UBoardSim.Esp32.Peripherals;

/// <summary>The channels' output lines, edge by edge, for the channels something follows: a line rises when its timer
/// starts a period and falls when the count reaches the duty.</summary>
public sealed partial class Ledc
{
    /// <summary>The channels whose lines something follows now, a bit for each.</summary>
    public Func<uint>? Watched { get; set; }

    /// <summary>Called with a channel whose line may have changed its level and how long ago, in seconds, it did.</summary>
    public Action<int, double>? LineChanged { get; set; }

    /// <summary>Puts the channels on the GPIO matrix.</summary>
    internal void Connect(Gpio gpio)
    {
        for (int channel = 0; channels > channel; ++channel)
        {
            int own = channel;
            gpio.ConnectSignal(Layout.Signal0 + (uint)channel, () => ChannelLevel(own));
        }
        int version = -1;
        uint watched = 0;
        Watched = () =>
        {
            if (version == gpio.WatchVersion) return watched;
            watched = gpio.WatchedFrom(Layout.Signal0, channels);
            version = gpio.WatchVersion;
            return watched;
        };
        LineChanged = (channel, age) => gpio.Report(Layout.Signal0 + (uint)channel, age);
    }

    /// <summary>The channels of <paramref name="mask"/> that timer <paramref name="n"/> clocks.</summary>
    uint ChannelsOf(int n, uint mask)
    {
        uint result = 0;
        for (; 0 != mask; mask &= mask - 1)
        {
            int channel = BitOperations.TrailingZeroCount(mask);
            if (n == ChannelTimerIndex(channel)) result |= 1u << channel;
        }
        return result;
    }

    /// <summary>The phase at which a channel's line falls, or null if its duty is none or all of the period.</summary>
    ulong? FallPhase(int channel, ulong countUnit, ulong period)
    {
        ulong counts = (duty[channel] + 15ul) / 16;
        return 0 == counts || period <= counts ? null : counts * countUnit;
    }

    // Counts a timer up to each edge in turn. The phase and the time are in the units of phase, hz of them to a tick.
    void TickLines(int n, uint followed, UInt128 left, ulong hz, ulong countUnit, ulong period)
    {
        ulong modulus = countUnit * period;
        while (0 != left)
        {
            ulong next = modulus;
            for (uint mask = followed; 0 != mask; mask &= mask - 1)
                if (FallPhase(BitOperations.TrailingZeroCount(mask), countUnit, period) is ulong fall && fall > phase[n]) next = Math.Min(next, fall);
            if (next - phase[n] > left)
            {
                phase[n] += (ulong)left;
                return;
            }
            left -= next - phase[n];
            phase[n] = next;
            if (modulus == next)
            {
                phase[n] = 0;
                Wrap(n, 1);
            }
            ReportLines(followed, (double)left / hz / TickHz());
        }
    }

    void ReportLines(uint mask, double age)
    {
        for (; 0 != mask; mask &= mask - 1) LineChanged?.Invoke(BitOperations.TrailingZeroCount(mask), age);
    }

    /// <summary>Ticks until the next edge on a line that something follows, or null.</summary>
    ulong? NextLineEdge
    {
        get
        {
            if (0 == active) return null;
            ulong? best = null;
            for (uint mask = Watched?.Invoke() ?? 0; 0 != mask; mask &= mask - 1)
            {
                int channel = BitOperations.TrailingZeroCount(mask), n = ChannelTimerIndex(channel);
                ulong hz = PhasePerTick(n);
                if (0 == hz || ChannelTimer(channel) is not var (period, divider) || FallPhase(channel, TickUnit * divider, period) is not ulong fall) continue;
                ulong left = (fall > phase[n] ? fall : TickUnit * divider * period) - phase[n];
                ulong ticks = Math.Max(1, (left + hz - 1) / hz);
                if (null == best || ticks < best) best = ticks;
            }
            return best;
        }
    }
}
