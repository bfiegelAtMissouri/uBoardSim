// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Runtime.InteropServices.JavaScript;
using UBoardSim.Components;
using UBoardSim.Components.Sound;

namespace UBoardSim.Browser;

/// <summary>The browser's sound, through the page's sound module in main.js (the Web Audio API).</summary>
internal sealed partial class BrowserSound : IComputerSound
{
    [JSImport("sound.play", "main.js")]
    private static partial void Play([JSMarshalAs<JSType.MemoryView>] Span<double> samples, int rate);

    [JSImport("sound.queued", "main.js")]
    private static partial double Queued();

    [JSImport("sound.stop", "main.js")]
    private static partial void Stop();

    [JSImport("sound.useSpeaker", "main.js")]
    private static partial void UseSpeaker(string id);

    public IReadOnlyList<ComputerDevice> Speakers() => BrowserDevices.List("audiooutput");

    public IReadOnlyList<ComputerDevice> Microphones() => BrowserDevices.List("audioinput");

    public IComputerSpeaker OpenSpeaker(string? id)
    {
        UseSpeaker(id ?? "");
        return new Speaker();
    }

    [JSImport("sound.listen", "main.js")]
    private static partial void Listen(int rate, string id);

    /// <summary>What the microphone heard since the last call.</summary>
    [JSImport("sound.heard", "main.js")]
    [return: JSMarshalAs<JSType.Array<JSType.Number>>]
    private static partial double[] Heard();

    /// <summary>Why there is no microphone, or an empty text.</summary>
    [JSImport("sound.refusal", "main.js")]
    private static partial string Refusal();

    [JSImport("sound.stopListening", "main.js")]
    private static partial void StopListening();

    public IComputerMicrophone OpenMicrophone(string? id) => new Microphone(id ?? "");

    private sealed class Microphone : IComputerMicrophone
    {
        public Microphone(string id) => Listen(IComputerSound.Rate, id);

        public void Read(List<float> heard)
        {
            if (Refusal() is { Length: > 0 } refusal) throw new IOException(refusal);
            foreach (double sample in Heard()) heard.Add((float)sample);
        }

        public void Dispose() => StopListening();
    }

    private sealed class Speaker : IComputerSpeaker
    {
        public double QueuedSeconds => Queued();

        public void Play(ReadOnlySpan<float> samples)
        {
            double[] values = new double[samples.Length];
            for (int i = 0; samples.Length > i; ++i) values[i] = samples[i];
            BrowserSound.Play(values, IComputerSound.Rate);
        }

        public void Dispose() => Stop();
    }
}
