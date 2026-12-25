// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Apple's Audio Queue Services documentation (AudioToolbox/AudioQueue.h).

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using UBoardSim.Components.Sound;

namespace UBoardSim.ComputerDevices;

/// <summary>The Mac's chosen speakers and microphone, through audio queues. macOS asks its user itself before the app first gets the
/// microphone's sound, and gives silence until then.</summary>
[SupportedOSPlatform("macos")]
public sealed unsafe partial class MacSound : IComputerSound
{
    private const string Library = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";

    [StructLayout(LayoutKind.Sequential)]
    private struct StreamDescription
    {
        public double SampleRate;
        public uint FormatId, FormatFlags, BytesPerPacket, FramesPerPacket, BytesPerFrame, ChannelsPerFrame, BitsPerChannel, Reserved;

        /// <summary>Linear PCM ('lpcm'), 32-bit floating point, packed.</summary>
        public static StreamDescription Mono => new()
        {
            SampleRate = IComputerSound.Rate, FormatId = 0x6C70_636D, FormatFlags = 1 | 8, BytesPerPacket = sizeof(float), FramesPerPacket = 1,
            BytesPerFrame = sizeof(float), ChannelsPerFrame = 1, BitsPerChannel = 8 * sizeof(float),
        };
    }

    /// <summary>The start of an AudioQueueBuffer; the rest is not used here.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Buffer
    {
        public uint Capacity;
        public float* Data;
        public uint ByteSize;
    }

    [LibraryImport(Library)]
    private static partial int AudioQueueNewOutput(in StreamDescription format, delegate* unmanaged<nint, nint, Buffer*, void> done, nint user,
        nint runLoop, nint mode, uint flags, out nint queue);

    [LibraryImport(Library)]
    private static partial int AudioQueueNewInput(in StreamDescription format,
        delegate* unmanaged<nint, nint, Buffer*, nint, uint, nint, void> heard, nint user, nint runLoop, nint mode, uint flags, out nint queue);

    [LibraryImport(Library)]
    private static partial int AudioQueueAllocateBuffer(nint queue, uint bytes, out Buffer* buffer);

    [LibraryImport(Library)]
    private static partial int AudioQueueFreeBuffer(nint queue, Buffer* buffer);

    [LibraryImport(Library)]
    private static partial int AudioQueueEnqueueBuffer(nint queue, Buffer* buffer, uint packets, nint descriptions);

    [LibraryImport(Library)]
    private static partial int AudioQueueStart(nint queue, nint time);

    [LibraryImport(Library)]
    private static partial int AudioQueueStop(nint queue, [MarshalAs(UnmanagedType.U1)] bool immediate);

    [LibraryImport(Library)]
    private static partial int AudioQueueDispose(nint queue, [MarshalAs(UnmanagedType.U1)] bool immediate);

    public IComputerSpeaker OpenSpeaker() => new Speaker();

    public IComputerMicrophone OpenMicrophone() => new Microphone();

    private static void Check(int result, string what)
    {
        if (0 != result) throw new IOException($"macOS did not open {what} (error {result}).");
    }

    private sealed class Speaker : IComputerSpeaker
    {
        private readonly GCHandle self;
        private readonly nint queue;
        private long queuedSamples;

        public Speaker()
        {
            self = GCHandle.Alloc(this);
            int result = AudioQueueNewOutput(StreamDescription.Mono, &Done, GCHandle.ToIntPtr(self), 0, 0, 0, out queue);
            if (0 != result) self.Free();
            Check(result, "the speakers");
        }

        public double QueuedSeconds => (double)Interlocked.Read(ref queuedSamples) / IComputerSound.Rate;

        public void Play(ReadOnlySpan<float> samples)
        {
            uint bytes = (uint)(samples.Length * sizeof(float));
            // A queue that has run dry skips what comes after: its time went on without it. It starts again from 0.
            bool dry = 0 == Interlocked.Read(ref queuedSamples);
            if (dry) AudioQueueStop(queue, true);
            if (0 == bytes || 0 != AudioQueueAllocateBuffer(queue, bytes, out var buffer)) return;
            samples.CopyTo(new Span<float>(buffer->Data, samples.Length));
            buffer->ByteSize = bytes;
            Interlocked.Add(ref queuedSamples, samples.Length);
            if (0 == AudioQueueEnqueueBuffer(queue, buffer, 0, 0))
            {
                if (dry) AudioQueueStart(queue, 0);
                return;
            }
            Interlocked.Add(ref queuedSamples, -samples.Length);
            AudioQueueFreeBuffer(queue, buffer);
        }

        // On the audio queue's own thread.
        [UnmanagedCallersOnly]
        private static void Done(nint user, nint queue, Buffer* buffer)
        {
            if (GCHandle.FromIntPtr(user).Target is Speaker speaker) Interlocked.Add(ref speaker.queuedSamples, -(buffer->ByteSize / sizeof(float)));
            AudioQueueFreeBuffer(queue, buffer);
        }

        public void Dispose()
        {
            AudioQueueDispose(queue, true); // returns after the last call of Done
            self.Free();
        }
    }

    private sealed class Microphone : IComputerMicrophone
    {
        private const int Buffers = 6, BufferSamples = IComputerSound.Rate / 50;

        /// <summary>Sound that nobody has read for this long is dropped.</summary>
        private const int MostSamples = 2 * IComputerSound.Rate;

        private readonly GCHandle self;
        private readonly nint queue;
        private readonly List<float> unread = [];

        public Microphone()
        {
            self = GCHandle.Alloc(this);
            int result = AudioQueueNewInput(StreamDescription.Mono, &Heard, GCHandle.ToIntPtr(self), 0, 0, 0, out queue);
            if (0 != result) self.Free();
            Check(result, "the microphone");
            try
            {
                for (int i = 0; Buffers > i; ++i)
                {
                    Check(AudioQueueAllocateBuffer(queue, BufferSamples * sizeof(float), out var buffer), "the microphone");
                    AudioQueueEnqueueBuffer(queue, buffer, 0, 0);
                }
                Check(AudioQueueStart(queue, 0), "the microphone");
            }
            catch (IOException)
            {
                Dispose();
                throw;
            }
        }

        // On the audio queue's own thread.
        [UnmanagedCallersOnly]
        private static void Heard(nint user, nint queue, Buffer* buffer, nint time, uint packets, nint descriptions)
        {
            if (GCHandle.FromIntPtr(user).Target is Microphone microphone)
            {
                lock (microphone.unread)
                {
                    if (MostSamples < microphone.unread.Count) microphone.unread.Clear();
                    microphone.unread.AddRange(new ReadOnlySpan<float>(buffer->Data, (int)(buffer->ByteSize / sizeof(float))));
                }
            }
            AudioQueueEnqueueBuffer(queue, buffer, 0, 0);
        }

        public void Read(List<float> heard)
        {
            lock (unread)
            {
                heard.AddRange(unread);
                unread.Clear();
            }
        }

        public void Dispose()
        {
            AudioQueueDispose(queue, true);
            self.Free();
        }
    }
}
