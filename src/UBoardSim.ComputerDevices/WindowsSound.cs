// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Microsoft's documentation of the waveform audio functions (mmeapi.h), waveOutOpen to waveInClose, and of the
// device messages DRV_QUERYFUNCTIONINSTANCEID and DRV_QUERYFUNCTIONINSTANCEIDSIZE.

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using UBoardSim.Components;
using UBoardSim.Components.Sound;

namespace UBoardSim.ComputerDevices;

/// <summary>A Windows PC's speakers and microphones, through the waveform audio functions, which every Windows has and which convert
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

    [LibraryImport("winmm.dll")]
    private static partial uint waveOutGetNumDevs();

    [LibraryImport("winmm.dll")]
    private static partial uint waveInGetNumDevs();

    [LibraryImport("winmm.dll")]
    private static partial uint waveOutGetDevCapsW(nuint id, byte* capabilities, uint size);

    [LibraryImport("winmm.dll")]
    private static partial uint waveInGetDevCapsW(nuint id, byte* capabilities, uint size);

    [LibraryImport("winmm.dll")]
    private static partial uint waveOutMessage(nint id, uint message, nuint first, nuint second);

    [LibraryImport("winmm.dll")]
    private static partial uint waveInMessage(nint id, uint message, nuint first, nuint second);

    // WAVEOUTCAPSW and WAVEINCAPSW: the name, cut at 31 characters, comes after two numbers of 16 bits and one of 32.
    private const int OutCapabilitiesSize = 84, InCapabilitiesSize = 80, NameOffset = 8, NameLength = 32;
    private const uint QueryId = 0x811, QueryIdSize = 0x812;

    public IReadOnlyList<ComputerDevice> Speakers() => List(false);

    public IReadOnlyList<ComputerDevice> Microphones() => List(true);

    public IComputerSpeaker OpenSpeaker(string? id) => new Speaker(NumberOf(id, false, "the speakers"));

    public IComputerMicrophone OpenMicrophone(string? id) => new Microphone(NumberOf(id, true, "the microphone"));

    private static List<ComputerDevice> List(bool microphones)
    {
        var devices = new List<ComputerDevice>();
        uint count = microphones ? waveInGetNumDevs() : waveOutGetNumDevs();
        for (uint number = 0; count > number; ++number)
        {
            if (IdOf(number, microphones) is { } id && NameOf(number, id, microphones) is { } name) devices.Add(new ComputerDevice(id, name));
        }
        return devices;
    }

    /// <summary>The number that a device has now: numbers change as devices come and go.</summary>
    private static uint NumberOf(string? id, bool microphones, string what)
    {
        if (null == id) return DefaultDevice;
        uint count = microphones ? waveInGetNumDevs() : waveOutGetNumDevs();
        for (uint number = 0; count > number; ++number)
            if (id == IdOf(number, microphones)) return number;
        throw new IOException($"{what} chosen for uBoardSim is no longer connected.");
    }

    /// <summary>The device's endpoint ID, such as {0.0.1.00000000}.{a GUID}.</summary>
    private static string? IdOf(uint number, bool microphone)
    {
        uint bytes = 0;
        uint result = microphone ? waveInMessage((nint)number, QueryIdSize, (nuint)(&bytes), 0) : waveOutMessage((nint)number, QueryIdSize, (nuint)(&bytes), 0);
        if (0 != result || sizeof(char) > bytes || 4096 < bytes) return null;
        char[] text = new char[bytes / sizeof(char)];
        fixed (char* start = text)
        {
            result = microphone ? waveInMessage((nint)number, QueryId, (nuint)start, bytes) : waveOutMessage((nint)number, QueryId, (nuint)start, bytes);
        }
        return 0 == result ? new string(text).TrimEnd('\0') : null;
    }

    private static string? NameOf(uint number, string id, bool microphone)
    {
        byte* capabilities = stackalloc byte[OutCapabilitiesSize];
        uint result = microphone ? waveInGetDevCapsW(number, capabilities, InCapabilitiesSize) : waveOutGetDevCapsW(number, capabilities, OutCapabilitiesSize);
        if (0 != result) return null;
        string name = new string((char*)(capabilities + NameOffset), 0, NameLength).Split('\0')[0];
        return FullName(id, microphone) is { } full && full.StartsWith(name, StringComparison.Ordinal) ? full : name;
    }

    /// <summary>The name that Windows's own settings show, "Microphone (Its maker's name)", which the waveform functions cut short.
    /// </summary>
    private static string? FullName(string id, bool microphone)
    {
        const int GuidLength = 38; // with its braces
        if (GuidLength > id.Length) return null;
        try
        {
            using var properties = Registry.LocalMachine.OpenSubKey(
                $@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\{(microphone ? "Capture" : "Render")}\{id[^GuidLength..]}\Properties");
            return properties?.GetValue("{a45c254e-df1c-4efd-8020-67d146a850e0},2") is string kind
                && properties.GetValue("{b3f8fa53-0004-438e-9003-51a46e139bfc},6") is string maker ? $"{kind} ({maker})" : null;
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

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

        public Speaker(uint number) => Check(waveOutOpen(out device, number, WaveFormat.Mono, 0, 0, 0), "the speakers");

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

        public Microphone(uint number)
        {
            Check(waveInOpen(out device, number, WaveFormat.Mono, 0, 0, 0), "the microphone");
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
