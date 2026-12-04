// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Text;

namespace UBoardSim.Components.Instruments;

/// <summary>
/// A logic analyzer's recording: for each channel, its level when the recording started and each change of level
/// after, in seconds of the simulation's time. Changes may arrive out of order (a source can describe a waveform it
/// sends ahead of time); each channel keeps them sorted by time. A recording stops taking changes at
/// <see cref="MaxEdges"/>.
/// </summary>
public sealed class LogicCapture
{
    readonly List<(double Seconds, bool Level)>[] edges;
    readonly bool[] startLevels;
    int count;

    /// <param name="channels">The channels' names.</param>
    /// <param name="startLevels">Each channel's level when the recording starts.</param>
    /// <param name="startSeconds">The time the recording starts.</param>
    public LogicCapture(IReadOnlyList<string> channels, IReadOnlyList<bool> startLevels, double startSeconds)
    {
        if (channels.Count != startLevels.Count)
            throw new ArgumentException("Each channel needs a start level.", nameof(startLevels));
        Channels = channels.ToArray();
        this.startLevels = startLevels.ToArray();
        edges = new List<(double, bool)>[Channels.Count];
        for (int channel = 0; Channels.Count > channel; ++channel) edges[channel] = [];
        StartSeconds = EndSeconds = startSeconds;
    }

    /// <summary>The most changes a recording keeps, over all channels.</summary>
    public int MaxEdges { get; init; } = 2_000_000;

    public IReadOnlyList<string> Channels { get; }

    public IReadOnlyList<bool> StartLevels => startLevels;

    public double StartSeconds { get; }

    /// <summary>The time the recording reaches: the latest change or <see cref="Extend"/>.</summary>
    public double EndSeconds { get; private set; }

    /// <summary>Whether changes were dropped at <see cref="MaxEdges"/>.</summary>
    public bool Truncated { get; private set; }

    public int EdgeCount => count;

    /// <summary>Records that <paramref name="channel"/> went to <paramref name="level"/> at
    /// <paramref name="seconds"/>. A change to the level the channel already has there is ignored.</summary>
    public void Add(int channel, double seconds, bool level)
    {
        if (seconds < StartSeconds) return;
        if (count >= MaxEdges)
        {
            Truncated = true;
            return;
        }
        var list = edges[channel];
        if (0 == list.Count || list[^1].Seconds <= seconds)
        {
            if (LevelAt(channel, seconds) == level) return;
            list.Add((seconds, level));
        }
        else
        {
            int at = IndexAfter(list, seconds);
            bool before = 0 == at ? startLevels[channel] : list[at - 1].Level;
            if (before == level) return;
            list.Insert(at, (seconds, level));
        }
        ++count;
        EndSeconds = Math.Max(EndSeconds, seconds);
    }

    /// <summary>Moves <see cref="EndSeconds"/> to <paramref name="seconds"/>, when the recording has run that long
    /// without changes.</summary>
    public void Extend(double seconds) => EndSeconds = Math.Max(EndSeconds, seconds);

    /// <summary>The index of the first change after <paramref name="seconds"/>.</summary>
    static int IndexAfter(List<(double Seconds, bool Level)> list, double seconds)
    {
        int low = 0, high = list.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (list[middle].Seconds <= seconds) low = middle + 1;
            else high = middle;
        }
        return low;
    }

    /// <summary>The number of the channel's changes at or before <paramref name="seconds"/>: the index in
    /// <see cref="EdgesOf"/> of the first change after it.</summary>
    public int CountThrough(int channel, double seconds) => IndexAfter(edges[channel], seconds);

    /// <summary>The channel's level at <paramref name="seconds"/>.</summary>
    public bool LevelAt(int channel, double seconds)
    {
        var list = edges[channel];
        int at = IndexAfter(list, seconds);
        return 0 == at ? startLevels[channel] : list[at - 1].Level;
    }

    /// <summary>The channel's changes, in time order.</summary>
    public IReadOnlyList<(double Seconds, bool Level)> EdgesOf(int channel) => edges[channel];

    /// <summary>The index of the channel named <paramref name="name"/>, or -1.</summary>
    public int IndexOf(string name)
    {
        for (int channel = 0; Channels.Count > channel; ++channel)
            if (Channels[channel] == name) return channel;
        return -1;
    }

    /// <summary>The recording as a Value Change Dump file, with nanosecond times from the start.</summary>
    public string ToVcd()
    {
        var text = new StringBuilder();
        text.Append("$timescale 1 ns $end\n$scope module logic $end\n");
        for (int channel = 0; Channels.Count > channel; ++channel)
            text.Append($"$var wire 1 {Code(channel)} {Channels[channel].Replace(' ', '_')} $end\n");
        text.Append("$upscope $end\n$enddefinitions $end\n#0\n$dumpvars\n");
        for (int channel = 0; Channels.Count > channel; ++channel)
            text.Append(startLevels[channel] ? '1' : '0').Append(Code(channel)).Append('\n');
        text.Append("$end\n");
        var all = new List<(long Ns, int Channel, bool Level)>();
        for (int channel = 0; Channels.Count > channel; ++channel)
            foreach (var (seconds, level) in edges[channel])
                all.Add(((long)Math.Round((seconds - StartSeconds) * 1e9), channel, level));
        long last = -1;
        foreach (var (ns, channel, level) in all.OrderBy(e => e.Ns))
        {
            if (ns != last)
            {
                text.Append('#').Append(ns.ToString(CultureInfo.InvariantCulture)).Append('\n');
                last = ns;
            }
            text.Append(level ? '1' : '0').Append(Code(channel)).Append('\n');
        }
        long end = (long)Math.Round((EndSeconds - StartSeconds) * 1e9);
        if (end > last) text.Append('#').Append(end.ToString(CultureInfo.InvariantCulture)).Append('\n');
        return text.ToString();
    }

    /// <summary>A channel's VCD identifier: printable characters from '!'.</summary>
    static string Code(int channel)
    {
        var code = new StringBuilder();
        do
        {
            code.Append((char)('!' + channel % 94));
            channel /= 94;
        }
        while (0 < channel);
        return code.ToString();
    }
}

/// <summary>Something whose pins a logic analyzer can record: a running board or circuit.</summary>
public interface ILogicProbe
{
    /// <summary>The signals it offers, by name.</summary>
    IReadOnlyList<string> ChannelNames { get; }

    /// <summary>The simulation's time now, in seconds.</summary>
    double Now { get; }

    /// <summary>A channel's level now.</summary>
    bool LevelOf(int channel);

    /// <summary>Starts recording <paramref name="channels"/> (indices into <see cref="ChannelNames"/>) into a new
    /// capture, whose channel i is <paramref name="channels"/>[i].</summary>
    LogicCapture Start(IReadOnlyList<int> channels);

    /// <summary>Stops recording, bringing the capture's end to <see cref="Now"/>.</summary>
    void Stop();
}
