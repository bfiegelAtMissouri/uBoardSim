// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Components.Sound;

/// <summary>
/// Turns a level that changes at any moment (the voltage across a speaker) into samples at <see cref="IComputerSound.Rate"/>. Each
/// sample is the level's average over its time, so that a voltage switched much faster than sound (pulse width modulation) is heard as
/// its average, as a real speaker's cone follows it. A steady level makes no sound: what is below 50 Hz is filtered out.
/// </summary>
public sealed class SoundRecorder(Func<double> clock)
{
    /// <summary>More than this many samples that nobody takes are dropped.</summary>
    private const int MostSamples = 4 * IComputerSound.Rate;

    private const double SamplePeriod = 1.0 / IComputerSound.Rate;

    private readonly List<float> samples = [];
    /// <summary>The high-pass filter's factor from one sample to the next.</summary>
    private static readonly double Hold = Math.Exp(-2 * Math.PI * 50 * SamplePeriod);

    private double level, at, area, previous, filtered;
    private long sample;

    public double Level
    {
        get => level;
        set
        {
            if (value == level) return;
            Advance();
            level = value;
        }
    }

    /// <summary>Takes the samples up to now.</summary>
    public float[] Take()
    {
        Advance();
        float[] taken = [.. samples];
        samples.Clear();
        return taken;
    }

    private void Advance()
    {
        double now = clock();
        if (now < at || now - at > (double)MostSamples / IComputerSound.Rate)
        {
            // The design was powered on again, or nobody has listened for long.
            samples.Clear();
            (at, sample, previous, filtered) = (now, (long)Math.Floor(now * IComputerSound.Rate), level, 0);
            area = level * Math.Max(0, now - sample * SamplePeriod);
            return;
        }
        while ((sample + 1) * SamplePeriod is var end && end <= now)
        {
            area += level * Math.Max(0, end - at);
            double average = area * IComputerSound.Rate;
            filtered = Hold * (filtered + average - previous);
            previous = average;
            samples.Add((float)filtered);
            (at, area) = (end, 0);
            ++sample;
        }
        area += level * (now - at);
        at = now;
        if (MostSamples < samples.Count) samples.RemoveRange(0, samples.Count - MostSamples);
    }
}
