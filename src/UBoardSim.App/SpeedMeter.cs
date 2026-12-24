// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;

namespace UBoardSim.App;

/// <summary>
/// The status line's time and speed, kept calm: the time in whole seconds, and the speed only while the simulation cannot keep
/// up with real time, as an average over some seconds, in tens of percent, that changes when the average has clearly moved.
/// </summary>
public sealed class SpeedMeter
{
    private const double SampleMilliseconds = 1000;

    private const int Samples = 6, FewestSamples = 4;

    // Below the first the speed shows, and it goes away above the second.
    private const double SlowPercent = 90, KeepingUpPercent = 96, ClearChangePercent = 8;

    private readonly Queue<(double Wall, double Seconds)> samples = new();
    private double lastWall;
    private int? shownPercent;

    /// <summary>Begins at a run's start, with the wall clock at 0, or when a debugger holds the simulation.</summary>
    /// <param name="wallMilliseconds">The wall clock.</param>
    /// <param name="seconds">The simulated time.</param>
    public void Restart(double wallMilliseconds, double seconds)
    {
        samples.Clear();
        samples.Enqueue((wallMilliseconds, seconds));
        lastWall = wallMilliseconds;
        shownPercent = null;
    }

    /// <summary>Takes a sample when a second has passed since the last, and returns whether it did.</summary>
    public bool Sample(double wallMilliseconds, double seconds)
    {
        if (SampleMilliseconds > wallMilliseconds - lastWall)
        {
            return false;
        }
        lastWall = wallMilliseconds;
        samples.Enqueue((wallMilliseconds, seconds));
        if (Samples < samples.Count)
        {
            samples.Dequeue();
        }
        var (firstWall, firstSeconds) = samples.Peek();
        double percent = (seconds - firstSeconds) * 100_000 / (wallMilliseconds - firstWall);
        if (FewestSamples > samples.Count || KeepingUpPercent <= percent)
        {
            shownPercent = null;
        }
        else if (null == shownPercent ? SlowPercent > percent : ClearChangePercent <= Math.Abs(percent - shownPercent.Value))
        {
            shownPercent = Math.Min(90, (int)Math.Round(percent / 10) * 10);
        }
        return true;
    }

    /// <summary>"1:23", or "1:23, about 40 % of real time".</summary>
    public string Text(double seconds)
    {
        long whole = (long)seconds;
        string time = 3600 > whole
            ? string.Create(CultureInfo.InvariantCulture, $"{whole / 60}:{whole % 60:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{whole / 3600}:{whole / 60 % 60:00}:{whole % 60:00}");
        return time + (shownPercent switch
        {
            null => "",
            0 => ", under 5 % of real time",
            { } percent => $", about {percent} % of real time",
        });
    }
}
