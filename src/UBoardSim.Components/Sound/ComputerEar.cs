// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Components.Sound;

/// <summary>
/// What the computer's microphone hears, at the design's time, which does not pass evenly and may pass slower than the clock's. The
/// design hears it <see cref="LeadSeconds"/> late. When it falls further behind than <see cref="MostSeconds"/>, it skips to there again:
/// what it hears has the right pitch and is never old. When it has heard all there is, it hears silence until there is that much again.
/// </summary>
public sealed class ComputerEar
{
    public const double LeadSeconds = 0.08, MostSeconds = 0.4;

    private const int Lead = (int)(LeadSeconds * IComputerSound.Rate), Most = (int)(MostSeconds * IComputerSound.Rate);

    private readonly List<float> heard = [];

    /// <summary>Which sample of <see cref="heard"/> belongs to the design's time 0.</summary>
    private double origin;
    private double latest;
    private bool listening;

    /// <summary>Whether the design hears the computer's microphone now.</summary>
    public bool Listening => listening;

    /// <summary>Adds what the computer's microphone heard since the last call.</summary>
    public void Add(IReadOnlyList<float> samples)
    {
        heard.AddRange(samples);
        double place = listening ? origin + latest * IComputerSound.Rate : 0;
        if (!listening)
        {
            Drop(heard.Count - Lead);
            if (Lead > heard.Count) return;
            listening = true;
            origin = -latest * IComputerSound.Rate;
        }
        else if (Most < heard.Count - place)
        {
            Drop(heard.Count - Lead);
            origin = -latest * IComputerSound.Rate;
        }
        else
        {
            // Another part may still ask for a moment a little earlier.
            Drop((int)place - IComputerSound.Rate / 100);
        }
    }

    private void Drop(int count)
    {
        if (0 >= count) return;
        heard.RemoveRange(0, count);
        origin -= count;
    }

    /// <summary>The sound at a time of the design, from -1 to 1.</summary>
    public double At(double seconds)
    {
        if (seconds < latest - 1) listening = false; // the design was powered on again
        latest = seconds;
        if (!listening) return 0;
        double place = Math.Max(0, origin + seconds * IComputerSound.Rate);
        int index = (int)place;
        if (heard.Count <= index + 1)
        {
            listening = false;
            heard.Clear();
            return 0;
        }
        return heard[index] + (heard[index + 1] - heard[index]) * (place - index);
    }
}
