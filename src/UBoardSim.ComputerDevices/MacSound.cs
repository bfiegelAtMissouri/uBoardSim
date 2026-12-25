// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Apple's Audio Queue Services documentation (AudioToolbox/AudioQueue.h) and Core Audio's
// (CoreAudio/AudioHardwareBase.h, AudioHardware.h).

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using UBoardSim.Components;
using UBoardSim.Components.Sound;

namespace UBoardSim.ComputerDevices;

/// <summary>The Mac's speakers and microphones, through audio queues. macOS asks its user itself before the app first gets the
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

    [LibraryImport(Library)]
    private static partial int AudioQueueSetProperty(nint queue, uint property, in nint value, uint size);

    private const string CoreAudio = "/System/Library/Frameworks/CoreAudio.framework/CoreAudio";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Property(uint Selector, uint Scope, uint Element = 0);

    [LibraryImport(CoreAudio)]
    private static partial int AudioObjectGetPropertyDataSize(uint subject, in Property property, uint qualifierSize, nint qualifier, out uint size);

    [LibraryImport(CoreAudio)]
    private static partial int AudioObjectGetPropertyData(uint subject, in Property property, uint qualifierSize, nint qualifier, ref uint size, void* data);

    [LibraryImport(CoreFoundation, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint CFStringCreateWithCString(nint allocator, string text, uint encoding);

    [LibraryImport(CoreFoundation)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool CFStringGetCString(nint text, byte* buffer, nint size, uint encoding);

    [LibraryImport(CoreFoundation)]
    private static partial void CFRelease(nint value);

    private const uint System = 1, Global = 0x676C_6F62, Input = 0x696E_7074, Output = 0x6F75_7470; // 'glob', 'inpt', 'outp'
    private const uint Devices = 0x6465_7623, Streams = 0x7374_6D23, Name = 0x6C6E_616D, Uid = 0x7569_6420; // 'dev#', 'stm#', 'lnam', 'uid '
    private const uint CurrentDevice = 0x6171_6364, Utf8 = 0x0800_0100; // 'aqcd'

    public IReadOnlyList<ComputerDevice> Speakers() => List(Output);

    public IReadOnlyList<ComputerDevice> Microphones() => List(Input);

    public IComputerSpeaker OpenSpeaker(string? id) => new Speaker(id);

    public IComputerMicrophone OpenMicrophone(string? id) => new Microphone(id);

    private static List<ComputerDevice> List(uint direction)
    {
        var devices = new List<ComputerDevice>();
        if (0 != AudioObjectGetPropertyDataSize(System, new Property(Devices, Global), 0, 0, out uint size)) return devices;
        uint[] numbers = new uint[size / sizeof(uint)];
        fixed (uint* start = numbers)
            if (0 != AudioObjectGetPropertyData(System, new Property(Devices, Global), 0, 0, ref size, start)) return devices;
        foreach (uint number in numbers.AsSpan(0, (int)(size / sizeof(uint))))
        {
            if (0 != AudioObjectGetPropertyDataSize(number, new Property(Streams, direction), 0, 0, out uint streams) || 0 == streams) continue;
            // An open queue makes a device of its own from the default one.
            if (Text(number, Uid) is { } id && !id.StartsWith("CADefaultDeviceAggregate", StringComparison.Ordinal))
                devices.Add(new ComputerDevice(id, Text(number, Name) ?? id));
        }
        return devices;
    }

    private static string? Text(uint device, uint selector)
    {
        const int Most = 1024;
        nint text = 0;
        uint size = (uint)sizeof(nint);
        if (0 != AudioObjectGetPropertyData(device, new Property(selector, Global), 0, 0, ref size, &text) || 0 == text) return null;
        byte* bytes = stackalloc byte[Most];
        string? made = CFStringGetCString(text, bytes, Most, Utf8) ? Marshal.PtrToStringUTF8((nint)bytes) : null;
        CFRelease(text);
        return made;
    }

    /// <summary>Has a queue that has not started use a device.</summary>
    private static int Choose(nint queue, string? id)
    {
        if (null == id) return 0;
        nint text = CFStringCreateWithCString(0, id, Utf8);
        int result = AudioQueueSetProperty(queue, CurrentDevice, text, (uint)sizeof(nint));
        CFRelease(text);
        return result;
    }

    private static void Check(int result, string what)
    {
        if (0 != result) throw new IOException($"macOS did not open {what} (error {result}).");
    }

    private sealed class Speaker : IComputerSpeaker
    {
        private readonly GCHandle self;
        private readonly nint queue;
        private long queuedSamples;

        public Speaker(string? id)
        {
            self = GCHandle.Alloc(this);
            int result = AudioQueueNewOutput(StreamDescription.Mono, &Done, GCHandle.ToIntPtr(self), 0, 0, 0, out queue);
            if (0 != result) self.Free();
            Check(result, "the speakers");
            result = Choose(queue, id);
            if (0 != result) Dispose();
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

        public Microphone(string? id)
        {
            self = GCHandle.Alloc(this);
            int result = AudioQueueNewInput(StreamDescription.Mono, &Heard, GCHandle.ToIntPtr(self), 0, 0, 0, out queue);
            if (0 != result) self.Free();
            Check(result, "the microphone");
            try
            {
                Check(Choose(queue, id), "the microphone");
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
