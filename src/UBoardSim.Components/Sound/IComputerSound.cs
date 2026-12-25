// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Components.Sound;

/// <summary>The computer's own sound hardware. Samples are from -1 to 1, <see cref="Rate"/> of them a second, one channel. Its
/// objects are used from one thread.</summary>
public interface IComputerSound
{
    public const int Rate = 48_000;

    /// <summary>The speakers that are connected now, headphones among them. Can take a while; callable from any thread.</summary>
    IReadOnlyList<ComputerDevice> Speakers();

    /// <summary>The microphones that are connected now. Can take a while; callable from any thread.</summary>
    IReadOnlyList<ComputerDevice> Microphones();

    /// <summary>Opens speakers.</summary>
    /// <param name="id">Which of <see cref="Speakers"/>; null for the ones chosen in the system's settings.</param>
    /// <exception cref="IOException">The computer has none, or refuses.</exception>
    IComputerSpeaker OpenSpeaker(string? id);

    /// <summary>Opens a microphone. The system may ask the user first; until the user agrees, the
    /// microphone gives nothing or silence.</summary>
    /// <param name="id">Which of <see cref="Microphones"/>; null for the one chosen in the system's settings.</param>
    /// <exception cref="IOException">The computer has none, or refuses.</exception>
    IComputerMicrophone OpenMicrophone(string? id);
}

public interface IComputerSpeaker : IDisposable
{
    /// <summary>Plays the samples after those it has not finished.</summary>
    void Play(ReadOnlySpan<float> samples);

    /// <summary>How much of what it was given is still to be heard, in seconds.</summary>
    double QueuedSeconds { get; }
}

public interface IComputerMicrophone : IDisposable
{
    /// <summary>Adds what was heard since the last call, without waiting for more.</summary>
    /// <exception cref="IOException">The user or the system refused the microphone after all.</exception>
    void Read(List<float> heard);
}
