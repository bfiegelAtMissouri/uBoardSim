// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Microsoft's documentation of the waveform audio functions (mmeapi.h), waveOutOpen to waveInClose.

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using UBoardSim.Components.Sound;

namespace UBoardSim.ComputerDevices;

/// <summary>Windows's default speakers and microphone, through the waveform audio functions, which every Windows has and which convert
/// to the hardware's own format.</summary>
[SupportedOSPlatform("windows")]
public sealed unsafe partial class WindowsSound : IComputerSound
{
    private const uint DefaultDevice = 0xFFFF_FFFF, HeaderDone = 1;
    private const int BytesPerSample = 2;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WaveFormat
    {
        public ushort Tag, Channels;
        public uint SamplesPerSecond, BytesPerSecond;
        public ushort BlockAlign, BitsPerSample, ExtraSize;

        public static WaveFormat Mono => new()
        {
            Tag = 1, Channels = 1, SamplesPerSecond = IComputerSound.Rate, BytesPerSecond = IComputerSound.Rate * BytesPerSample,
            BlockAlign = BytesPerSample, BitsPerSample = 8 * BytesPerSample,
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader
    {
        public short* Data;
        public uint BufferLength, BytesRecorded;
        public nuint User;
        public uint Flags, Loops;
        public nint Next;
        public nuint Reserved;
    }

    [LibraryImport("winmm.dll")]
    private static partial uint waveOutOpen(out nint device, uint id, in WaveFormat format, nint callback, nint instance, uint flags);

    [LibraryImport("winmm.dll")]
    private static partial uint waveOutPrepareHeader(nint device, WaveHeader* header, uint size);

    [LibraryImport("winmm.dll")]
    private static partial uint waveOutWrite(nint device, WaveHeader* header, uint size);

    [LibraryImport("winmm.dll")]
    private static partial uint waveOutUnprepareHeader(nint device, WaveHeader* header, uint size);

    [LibraryImport("winmm.dll")]
    private static partial uint waveOutReset(nint device);

    [LibraryImport("winmm.dll")]
    private static partial uint waveOutClose(nint device);

    [LibraryImport("winmm.dll")]
    private static partial uint waveInOpen(out nint device, uint id, in WaveFormat format, nint callback, nint instance, uint flags);

    [LibraryImport("winmm.dll")]
    private static partial uint waveInPrepareHeader(nint device, WaveHeader* header, uint size);

    [LibraryImport("winmm.dll")]
    private static partial uint waveInAddBuffer(nint device, WaveHeader* header, uint size);

    [LibraryImport("winmm.dll")]
    private static partial uint waveInUnprepareHeader(nint device, WaveHeader* header, uint size);

    [LibraryImport("winmm.dll")]
    private static partial uint waveInStart(nint device);

    [LibraryImport("winmm.dll")]
    private static partial uint waveInReset(nint device);

    [LibraryImport("winmm.dll")]
    private static partial uint waveInClose(nint device);

    public IComputerSpeaker OpenSpeaker() => new Speaker();

    public IComputerMicrophone OpenMicrophone() => new Microphone();

    private static void Check(uint result, string what)
    {
        if (0 != result) throw new IOException($"Windows did not open {what} (error {result}).");
    }

    /// <summary>A header with its samples behind it, outside the garbage collector's reach while Windows has it.</summary>
    private static WaveHeader* Allocate(int samples)
    {
        var header = (WaveHeader*)NativeMemory.AllocZeroed((nuint)(sizeof(WaveHeader) + samples * BytesPerSample));
        header->Data = (short*)(header + 1);
        header->BufferLength = (uint)(samples * BytesPerSample);
        return header;
    }

    private sealed class Speaker : IComputerSpeaker
    {
        private readonly nint device;
        private readonly Queue<nint> queued = [];
        private long queuedSamples;

        public Speaker() => Check(waveOutOpen(out device, DefaultDevice, WaveFormat.Mono, 0, 0, 0), "the speakers");

        public double QueuedSeconds
        {
            get
            {
                while (queued.TryPeek(out nint first) && 0 != (Volatile.Read(ref ((WaveHeader*)first)->Flags) & HeaderDone)) Free(queued.Dequeue());
                return (double)queuedSamples / IComputerSound.Rate;
            }
        }

        public void Play(ReadOnlySpan<float> samples)
        {
            if (0 == samples.Length) return;
            var header = Allocate(samples.Length);
            for (int i = 0; samples.Length > i; ++i) header->Data[i] = (short)(short.MaxValue * Math.Clamp(samples[i], -1, 1));
            queuedSamples += samples.Length;
            if (0 != waveOutPrepareHeader(device, header, (uint)sizeof(WaveHeader)) || 0 != waveOutWrite(device, header, (uint)sizeof(WaveHeader)))
            {
                Free((nint)header); // the speakers are gone: a sound that is not heard
                return;
            }
            queued.Enqueue((nint)header);
        }

        private void Free(nint address)
        {
            var header = (WaveHeader*)address;
            queuedSamples -= header->BufferLength / BytesPerSample;
            waveOutUnprepareHeader(device, header, (uint)sizeof(WaveHeader));
            NativeMemory.Free(header);
        }

        public void Dispose()
        {
            waveOutReset(device);
            while (queued.TryDequeue(out nint header)) Free(header);
            waveOutClose(device);
        }
    }

    private sealed class Microphone : IComputerMicrophone
    {
        private const int Buffers = 25, BufferSamples = IComputerSound.Rate / 50;

        private readonly nint device;
        private readonly Queue<nint> waiting = [];

        public Microphone()
        {
            Check(waveInOpen(out device, DefaultDevice, WaveFormat.Mono, 0, 0, 0), "the microphone");
            for (int i = 0; Buffers > i; ++i)
            {
                var header = Allocate(BufferSamples);
                waveInPrepareHeader(device, header, (uint)sizeof(WaveHeader));
                waveInAddBuffer(device, header, (uint)sizeof(WaveHeader));
                waiting.Enqueue((nint)header);
            }
            Check(waveInStart(device), "the microphone");
        }

        public void Read(List<float> heard)
        {
            for (int i = 0; Buffers > i; ++i)
            {
                var header = (WaveHeader*)waiting.Peek();
                if (0 == (Volatile.Read(ref header->Flags) & HeaderDone)) return;
                for (int sample = 0; header->BytesRecorded / BytesPerSample > sample; ++sample) heard.Add(header->Data[sample] / 32768f);
                header->Flags &= ~HeaderDone;
                header->BytesRecorded = 0;
                waveInAddBuffer(device, header, (uint)sizeof(WaveHeader));
                waiting.Enqueue(waiting.Dequeue());
            }
        }

        public void Dispose()
        {
            waveInReset(device);
            while (waiting.TryDequeue(out nint address))
            {
                waveInUnprepareHeader(device, (WaveHeader*)address, (uint)sizeof(WaveHeader));
                NativeMemory.Free((void*)address);
            }
            waveInClose(device);
        }
    }
}
