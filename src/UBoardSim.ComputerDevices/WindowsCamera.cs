// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Microsoft's Media Foundation documentation (mfapi.h, mfidl.h, mfobjects.h, and mfreadwrite.h, whose interfaces' methods are
// called by their places).

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using UBoardSim.Components;
using UBoardSim.Components.Camera;

namespace UBoardSim.ComputerDevices;

/// <summary>A Windows PC's cameras, through Media Foundation's source reader, on a thread of its own.</summary>
[SupportedOSPlatform("windows")]
public sealed unsafe partial class WindowsCamera : IComputerCameras
{
    private const uint Version = 0x0002_0070, FirstVideoStream = 0xFFFF_FFFC;

    private static readonly Guid SourceType = new("c60ac5fe-252a-478f-a0ef-bc8fa5f7cad3"), VideoCapture = new("8ac3587a-4ae7-42d8-99e0-0a6013eef90f"),
        VideoProcessing = new("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d"), MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"),
        Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"), FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d"),
        DefaultStride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6"), Video = new("73646976-0000-0010-8000-00aa00389b71"),
        Rgb32 = new("00000016-0000-0010-8000-00aa00389b71"), MediaSource = new("279a808d-aec7-40c8-9c6b-a6b492c78a66"),
        FriendlyName = new("60d0e559-52f8-4fa2-bbce-acdb34a8ec01"), SymbolicLink = new("58f0aad8-22bf-4f8a-bb3d-d2c4978c6e2f");

    // Places in the interfaces' tables of methods, after IUnknown's three and, where it is the base, IMFAttributes' thirty.
    private const int Release = 2, GetUint32 = 7, GetUint64 = 8, GetText = 13, SetUint32 = 21, SetGuid = 24, ActivateObject = 33, CurrentMediaType = 6,
        SetCurrentMediaType = 7, ReadSample = 9, ContiguousBuffer = 41, LockBuffer = 3, UnlockBuffer = 4, ShutdownSource = 12;

    [LibraryImport("mfplat.dll")]
    private static partial int MFStartup(uint version, uint flags);

    [LibraryImport("mfplat.dll")]
    private static partial int MFShutdown();

    [LibraryImport("mfplat.dll")]
    private static partial int MFCreateAttributes(out nint attributes, uint size);

    [LibraryImport("mfplat.dll")]
    private static partial int MFCreateMediaType(out nint type);

    [LibraryImport("mfplat.dll")]
    private static partial int MFGetStrideForBitmapInfoHeader(uint format, uint width, out int stride);

    [LibraryImport("mf.dll")]
    private static partial int MFEnumDeviceSources(nint attributes, out nint* devices, out uint count);

    [LibraryImport("mfreadwrite.dll")]
    private static partial int MFCreateSourceReaderFromMediaSource(nint source, nint attributes, out nint reader);

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint reserved, uint model);

    [LibraryImport("ole32.dll")]
    private static partial void CoUninitialize();

    [LibraryImport("ole32.dll")]
    private static partial void CoTaskMemFree(nint memory);

    public IComputerCamera Open(string? id) => new Camera(id);

    public IReadOnlyList<ComputerDevice> Cameras()
    {
        var cameras = new List<ComputerDevice>();
        // On a thread of its own: the caller's may have joined COM in another way.
        var thread = new Thread(() =>
        {
            CoInitializeEx(0, 0);
            try
            {
                Check(MFStartup(Version, 0));
                try
                {
                    WithDevices((devices, count) =>
                    {
                        for (int i = 0; count > i; ++i)
                            if (TextOf(devices[i], SymbolicLink) is { } id) cameras.Add(new ComputerDevice(id, TextOf(devices[i], FriendlyName) ?? "Camera"));
                    });
                }
                finally
                {
                    MFShutdown();
                }
            }
            catch (Exception exception) when (exception is IOException or DllNotFoundException or EntryPointNotFoundException)
            {
                // No Media Foundation: no cameras.
            }
            CoUninitialize();
        }) { IsBackground = true, Name = "Camera list" };
        thread.Start();
        thread.Join();
        return cameras;
    }

    private delegate void DeviceUser(nint* devices, int count);

    /// <summary>Hands over the cameras that are connected now, and frees them afterward.</summary>
    private static void WithDevices(DeviceUser use)
    {
        nint wanted = 0;
        nint* devices = null;
        uint count = 0;
        try
        {
            Check(MFCreateAttributes(out wanted, 1));
            Set(wanted, SourceType, VideoCapture);
            Check(MFEnumDeviceSources(wanted, out devices, out count));
            use(devices, (int)count);
        }
        finally
        {
            for (uint i = 0; count > i; ++i) Free(ref devices[i]);
            CoTaskMemFree((nint)devices);
            Free(ref wanted);
        }
    }

    private static string? TextOf(nint attributes, Guid key)
    {
        char* text = null;
        uint length = 0;
        if (0 > ((delegate* unmanaged<nint, Guid*, char**, uint*, int>)Method(attributes, GetText))(attributes, &key, &text, &length)) return null;
        string made = new(text, 0, (int)length);
        CoTaskMemFree((nint)text);
        return made;
    }

    private static nint Method(nint unknown, int place) => (*(nint**)unknown)[place];

    private static void Free(ref nint unknown)
    {
        if (0 != unknown) ((delegate* unmanaged<nint, uint>)Method(unknown, Release))(unknown);
        unknown = 0;
    }

    private static void Check(int result)
    {
        if (0 <= result) return;
        throw new IOException(unchecked((int)0x80070005) == result
            ? "Windows does not let apps use it (Settings > Privacy & security > Camera)."
            : unchecked((int)0xC00D3EA3) == result || unchecked((int)0xC00D3704) == result ? "another program uses it." : $"Windows did not open it (error 0x{result:X8}).");
    }

    private static void Set(nint attributes, Guid key, Guid value) =>
        Check(((delegate* unmanaged<nint, Guid*, Guid*, int>)Method(attributes, SetGuid))(attributes, &key, &value));

    private static void Set(nint attributes, Guid key, uint value) =>
        Check(((delegate* unmanaged<nint, Guid*, uint, int>)Method(attributes, SetUint32))(attributes, &key, value));

    private sealed class Camera : IComputerCamera
    {
        private readonly TaskCompletionSource opened = new();
        private readonly Thread thread;
        private readonly string? id;
        private volatile CameraPicture? latest;
        private volatile IOException? problem;
        private volatile bool closed;
        private nint source, reader;
        private int width, height, stride;

        public Camera(string? id)
        {
            this.id = id;
            thread = new Thread(Run) { IsBackground = true, Name = "Camera" };
            thread.Start();
            opened.Task.GetAwaiter().GetResult();
        }

        public CameraPicture? Latest => null == problem ? latest : throw problem;

        /// <summary>Waits until the camera is free for the next one that opens it, after the picture it is taking. A camera that gives no
        /// more pictures is not waited for.</summary>
        public void Dispose()
        {
            closed = true;
            thread.Join(TimeSpan.FromSeconds(2));
        }

        private void Run()
        {
            CoInitializeEx(0, 0); // any thread may call the camera's objects
            bool started = false;
            try
            {
                Check(MFStartup(Version, 0));
                started = true;
                OpenReader();
                LearnFormat();
                opened.SetResult();
                while (!closed) Read();
            }
            catch (Exception exception) when (exception is IOException or DllNotFoundException or EntryPointNotFoundException)
            {
                var failure = exception as IOException ?? new IOException("this Windows has no Media Foundation (the Media Feature Pack has it).");
                if (!opened.TrySetException(failure)) problem = failure;
            }
            Free(ref reader);
            if (0 != source) ((delegate* unmanaged<nint, int>)Method(source, ShutdownSource))(source);
            Free(ref source);
            if (started) MFShutdown();
            CoUninitialize();
        }

        private void OpenReader()
        {
            nint settings = 0, type = 0;
            WithDevices((devices, count) =>
            {
                if (0 == count) throw new IOException("this computer has none.");
                int chosen = 0;
                while (null != id && count > chosen && id != TextOf(devices[chosen], SymbolicLink)) ++chosen;
                if (count == chosen) throw new IOException("the one chosen for uBoardSim is no longer connected.");
                Guid kind = MediaSource;
                nint made = 0;
                Check(((delegate* unmanaged<nint, Guid*, nint*, int>)Method(devices[chosen], ActivateObject))(devices[chosen], &kind, &made));
                source = made;
            });
            try
            {
                Check(MFCreateAttributes(out settings, 1));
                Set(settings, VideoProcessing, 1); // converts whatever the camera gives to RGB
                Check(MFCreateSourceReaderFromMediaSource(source, settings, out reader));
                Check(MFCreateMediaType(out type));
                Set(type, MajorType, Video);
                Set(type, Subtype, Rgb32);
                Check(((delegate* unmanaged<nint, uint, uint*, nint, int>)Method(reader, SetCurrentMediaType))(reader, FirstVideoStream, null, type));
            }
            finally
            {
                Free(ref settings);
                Free(ref type);
            }
        }

        private void LearnFormat()
        {
            nint type = 0;
            Check(((delegate* unmanaged<nint, uint, nint*, int>)Method(reader, CurrentMediaType))(reader, FirstVideoStream, &type));
            Guid sizeKey = FrameSize, strideKey = DefaultStride;
            ulong size = 0;
            uint step = 0;
            int result = ((delegate* unmanaged<nint, Guid*, ulong*, int>)Method(type, GetUint64))(type, &sizeKey, &size);
            int stepResult = ((delegate* unmanaged<nint, Guid*, uint*, int>)Method(type, GetUint32))(type, &strideKey, &step);
            Free(ref type);
            Check(result);
            (width, height, stride) = ((int)(size >> 32), (int)size, (int)step);
            // A negative step means that the picture's last line comes first.
            if (0 > stepResult) Check(MFGetStrideForBitmapInfoHeader(22, (uint)width, out stride));
        }

        private void Read()
        {
            uint stream = 0, flags = 0;
            long time = 0;
            nint sample = 0, buffer = 0;
            try
            {
                // Waits for the camera's next picture.
                Check(((delegate* unmanaged<nint, uint, uint, uint*, uint*, long*, nint*, int>)Method(reader, ReadSample))
                    (reader, FirstVideoStream, 0, &stream, &flags, &time, &sample));
                if (0 != (flags & 0x20)) LearnFormat(); // MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED
                if (0 != (flags & 3)) throw new IOException("it was unplugged, or stopped."); // an error, or the stream's end
                if (0 == sample) return;
                Check(((delegate* unmanaged<nint, nint*, int>)Method(sample, ContiguousBuffer))(sample, &buffer));
                byte* data = null;
                uint most = 0, length = 0;
                Check(((delegate* unmanaged<nint, byte**, uint*, uint*, int>)Method(buffer, LockBuffer))(buffer, &data, &most, &length));
                int step = Math.Abs(stride);
                if ((long)step * height <= length && 4 * width <= step)
                {
                    latest = Pictures.FromBgra(0 > stride ? data + (long)step * (height - 1) : data, stride, width, height);
                }
                ((delegate* unmanaged<nint, int>)Method(buffer, UnlockBuffer))(buffer);
            }
            finally
            {
                Free(ref buffer);
                Free(ref sample);
            }
        }
    }
}
