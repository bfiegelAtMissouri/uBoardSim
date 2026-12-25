// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Components.Sound;

public enum SoundSource { Quiet, Computer, Tone, File }

/// <summary>The sound that reaches a simulated microphone: a quiet room, and in it what the computer's microphone hears, a tone, or a
/// sound file.</summary>
public sealed class HeardSound(int seed)
{
    /// <summary>The pressure of 0 dB of sound, in pascals (root mean square).</summary>
    public const double ReferencePascals = 20e-6;

    /// <summary>A quiet room's noise: 40 dB.</summary>
    public const double RoomPascals = 100 * ReferencePascals;

    /// <summary>How long the sound shown as <see cref="Decibels"/> is measured.</summary>
    private const double MeterSeconds = 0.1;

    private readonly Random random = new(seed);
    private double loudness = 94, meterFrom, meterSum, decibels, peak = Math.Sqrt(2);
    private int meterCount;

    public SoundSource Source { get; set; }

    /// <summary>How loud the loudest sine of the source is, in decibels of sound pressure; 94 dB is 1 Pa.</summary>
    public double Loudness
    {
        get => loudness;
        set
        {
            loudness = value;
            peak = Math.Sqrt(2) * ReferencePascals * Math.Pow(10, value / 20);
        }
    }

    public double ToneHertz { get; set; } = 440;

    public SoundFile? File { get; set; }

    /// <summary>The computer's microphone, once it is open.</summary>
    public ComputerEar? Ear { get; set; }

    /// <summary>How loud it was last, in decibels.</summary>
    public double Decibels => decibels;

    /// <summary>The sound pressure at a time, in pascals.</summary>
    public double At(double seconds)
    {
        double level = Source switch
        {
            SoundSource.Tone => Math.Sin(2 * Math.PI * ToneHertz * seconds),
            SoundSource.File => File?.At(seconds) ?? 0,
            SoundSource.Computer => Ear?.At(seconds) ?? 0,
            _ => 0,
        };
        // The computer's microphone brings its own room's noise.
        bool ownRoom = SoundSource.Computer == Source && true == Ear?.Listening;
        double pascals = level * peak + (ownRoom ? 0 : Noise(RoomPascals));
        if (seconds < meterFrom || MeterSeconds <= seconds - meterFrom)
        {
            if (0 < meterCount) decibels = 20 * Math.Log10(Math.Sqrt(meterSum / meterCount) / ReferencePascals);
            (meterFrom, meterSum, meterCount) = (seconds, 0, 0);
        }
        meterSum += pascals * pascals;
        ++meterCount;
        return pascals;
    }

    /// <summary>A sample of noise with the given root mean square, close to normal.</summary>
    public double Noise(double rootMeanSquare) =>
        rootMeanSquare * (random.NextDouble() + random.NextDouble() + random.NextDouble() + random.NextDouble() - 2) * Math.Sqrt(3);
}
