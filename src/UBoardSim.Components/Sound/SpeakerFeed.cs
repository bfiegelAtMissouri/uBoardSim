// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Components.Sound;

/// <summary>
/// Plays a running design's sound on the computer's speakers. The design's time does not pass evenly, and may pass slower than the
/// clock's, so a sound starts <see cref="LeadSeconds"/> late. When the speakers run out of sound because the design is too slow, the
/// rest waits until that much is there again: the pitch stays right, and the sound has gaps. Silence is not played, and the speakers
/// are opened at the first sound, on another thread, since that can take seconds.
/// </summary>
/// <param name="openSpeaker">Opens the computer's speakers; throws an <see cref="IOException"/> if it cannot.</param>
public sealed class SpeakerFeed(Func<IComputerSpeaker> openSpeaker) : IDisposable
{
    public const double LeadSeconds = 0.12;

    /// <summary>Sound further ahead of the speakers than this is dropped.</summary>
    public const double MostQueuedSeconds = 1;

    private const float Quiet = 1e-4f;
    private const int Lead = (int)(LeadSeconds * IComputerSound.Rate);

    private readonly List<float> pending = [];
    private Task<IComputerSpeaker>? opening;
    private IComputerSpeaker? speaker;
    private bool playing, sounds;
    private int quietFor;

    /// <summary>Whether the design is heard now.</summary>
    public bool Playing => playing;

    /// <summary>Why the computer's speakers did not open; null while nothing went wrong.</summary>
    public string? Problem { get; private set; }

    public void Add(ReadOnlySpan<float> samples)
    {
        if (0 == samples.Length || null != Problem) return;
        bool quiet = true;
        foreach (float sample in samples)
        {
            if (Quiet < Math.Abs(sample))
            {
                quiet = false;
                break;
            }
        }
        quietFor = quiet ? quietFor + samples.Length : 0;
        if (playing && (0 == speaker!.QueuedSeconds || quietFor > IComputerSound.Rate / 2)) playing = false;
        if (playing)
        {
            if (MostQueuedSeconds > speaker!.QueuedSeconds) speaker.Play(samples);
            return;
        }
        foreach (float sample in samples) pending.Add(sample);
        sounds |= !quiet;
        if (!sounds)
        {
            // The silence before a sound is its lead.
            if (Lead < pending.Count) pending.RemoveRange(0, pending.Count - Lead);
            return;
        }
        if (Lead > pending.Count) return;
        if (null == speaker && !Open())
        {
            const int Most = (int)(MostQueuedSeconds * IComputerSound.Rate);
            if (Most < pending.Count) pending.RemoveRange(0, pending.Count - Most);
            return;
        }
        speaker!.Play(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(pending));
        pending.Clear();
        (playing, sounds) = (true, false);
    }

    /// <summary>Whether the speakers are open; asks for them if nobody has.</summary>
    private bool Open()
    {
        opening ??= OperatingSystem.IsBrowser() ? Opened(openSpeaker) : Task.Run(openSpeaker);
        if (!opening.IsCompleted) return false;
        if (opening.IsCompletedSuccessfully)
        {
            speaker = opening.Result;
            return true;
        }
        Problem = opening.Exception?.InnerException?.Message ?? "They did not open.";
        pending.Clear();
        return false;
    }

    /// <summary>A browser has one thread, and opens its speakers at once.</summary>
    private static Task<IComputerSpeaker> Opened(Func<IComputerSpeaker> openSpeaker)
    {
        try
        {
            return Task.FromResult(openSpeaker());
        }
        catch (IOException problem)
        {
            return Task.FromException<IComputerSpeaker>(problem);
        }
    }

    public void Dispose() => opening?.ContinueWith(opened => opened.Result.Dispose(), TaskContinuationOptions.OnlyOnRanToCompletion);
}
