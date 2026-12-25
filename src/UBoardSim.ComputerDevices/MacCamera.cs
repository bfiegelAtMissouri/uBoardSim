// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Apple's AVFoundation documentation (AVCaptureSession, AVCaptureVideoDataOutput) and Objective-C Runtime documentation.

using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using UBoardSim.Components;
using UBoardSim.Components.Camera;

namespace UBoardSim.ComputerDevices;

/// <summary>The Mac's cameras, through an AVCaptureSession. macOS asks its user itself before the app first gets the camera's pictures.</summary>
[SupportedOSPlatform("macos")]
public sealed unsafe partial class MacCamera : IComputerCameras
{
    private const string Runtime = "/usr/lib/libobjc.A.dylib", Frameworks = "/System/Library/Frameworks/";
    private const string CoreMedia = Frameworks + "CoreMedia.framework/CoreMedia", CoreVideo = Frameworks + "CoreVideo.framework/CoreVideo";

    [LibraryImport(Runtime, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint objc_getClass(string name);

    [LibraryImport(Runtime, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint sel_registerName(string name);

    [LibraryImport(Runtime, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint objc_allocateClassPair(nint parent, string name, nint extraBytes);

    [LibraryImport(Runtime)]
    private static partial void objc_registerClassPair(nint type);

    [LibraryImport(Runtime, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool class_addMethod(nint type, nint selector, nint method, string types);

    [LibraryImport(Runtime)]
    private static partial nint objc_autoreleasePoolPush();

    [LibraryImport(Runtime)]
    private static partial void objc_autoreleasePoolPop(nint pool);

    [LibraryImport(Runtime, EntryPoint = "objc_msgSend")]
    private static partial nint Send(nint receiver, nint selector);

    [LibraryImport(Runtime, EntryPoint = "objc_msgSend")]
    private static partial nint Send(nint receiver, nint selector, nint argument);

    [LibraryImport(Runtime, EntryPoint = "objc_msgSend")]
    private static partial nint Send(nint receiver, nint selector, nint first, nint second);

    [LibraryImport("/usr/lib/libSystem.B.dylib", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint dispatch_queue_create(string label, nint attributes);

    [LibraryImport("/usr/lib/libSystem.B.dylib")]
    private static partial void dispatch_release(nint queue);

    [LibraryImport(CoreMedia)]
    private static partial nint CMSampleBufferGetImageBuffer(nint sample);

    [LibraryImport(CoreVideo)]
    private static partial int CVPixelBufferLockBaseAddress(nint buffer, ulong flags);

    [LibraryImport(CoreVideo)]
    private static partial int CVPixelBufferUnlockBaseAddress(nint buffer, ulong flags);

    [LibraryImport(CoreVideo)]
    private static partial byte* CVPixelBufferGetBaseAddress(nint buffer);

    [LibraryImport(CoreVideo)]
    private static partial nint CVPixelBufferGetBytesPerRow(nint buffer);

    [LibraryImport(CoreVideo)]
    private static partial nint CVPixelBufferGetWidth(nint buffer);

    [LibraryImport(CoreVideo)]
    private static partial nint CVPixelBufferGetHeight(nint buffer);

    private const nint AccessRestricted = 1, AccessDenied = 2;
    private const int Bgra = 0x4247_5241; // 'BGRA'
    private const ulong ReadOnly = 1;

    private static readonly ConcurrentDictionary<nint, Camera> receivers = new();
    private static readonly Lazy<nint> receiverClass = new(MakeReceiver);

    public IComputerCamera Open(string? id) => new Camera(id);

    public IReadOnlyList<ComputerDevice> Cameras()
    {
        NativeLibrary.Load(Frameworks + "AVFoundation.framework/AVFoundation");
        var cameras = new List<ComputerDevice>();
        nint pool = objc_autoreleasePoolPush();
        nint devices = Send(Class("AVCaptureDevice"), "devicesWithMediaType:", Text("vide"));
        nint count = Send(devices, "count");
        for (nint i = 0; count > i; ++i)
        {
            nint device = Send(devices, "objectAtIndex:", i);
            if (Read(Send(device, "uniqueID")) is { } id) cameras.Add(new ComputerDevice(id, Read(Send(device, "localizedName")) ?? "Camera"));
        }
        objc_autoreleasePoolPop(pool);
        return cameras;
    }

    private static string? Read(nint text) => Marshal.PtrToStringUTF8(Send(text, "UTF8String"));

    private static nint Class(string name) => objc_getClass(name);

    private static nint Send(nint receiver, string selector) => Send(receiver, sel_registerName(selector));

    private static nint Send(nint receiver, string selector, nint argument) => Send(receiver, sel_registerName(selector), argument);

    private static nint Send(nint receiver, string selector, nint first, nint second) => Send(receiver, sel_registerName(selector), first, second);

    private static nint New(nint type) => Send(Send(type, "alloc"), "init");

    /// <summary>An NSString that the current pool frees.</summary>
    private static nint Text(string text)
    {
        nint bytes = Marshal.StringToCoTaskMemUTF8(text);
        nint made = Send(Class("NSString"), "stringWithUTF8String:", bytes);
        Marshal.FreeCoTaskMem(bytes);
        return made;
    }

    /// <summary>The class of the object that the session gives its pictures to.</summary>
    private static nint MakeReceiver()
    {
        nint type = objc_allocateClassPair(Class("NSObject"), "UBoardSimCameraReceiver", 0);
        delegate* unmanaged<nint, nint, nint, nint, nint, void> method = &Seen;
        class_addMethod(type, sel_registerName("captureOutput:didOutputSampleBuffer:fromConnection:"), (nint)method, "v@:@@@");
        objc_registerClassPair(type);
        return type;
    }

    // On the camera's own queue.
    [UnmanagedCallersOnly]
    private static void Seen(nint self, nint selector, nint output, nint sample, nint connection)
    {
        if (!receivers.TryGetValue(self, out var camera)) return;
        nint image = CMSampleBufferGetImageBuffer(sample);
        if (0 == image || 0 != CVPixelBufferLockBaseAddress(image, ReadOnly)) return;
        camera.Seen(Pictures.FromBgra(CVPixelBufferGetBaseAddress(image), (int)CVPixelBufferGetBytesPerRow(image),
            (int)CVPixelBufferGetWidth(image), (int)CVPixelBufferGetHeight(image)));
        CVPixelBufferUnlockBaseAddress(image, ReadOnly);
    }

    private sealed class Camera : IComputerCamera
    {
        private readonly nint session, output, receiver, queue;
        private volatile CameraPicture? latest;

        public Camera(string? id)
        {
            NativeLibrary.Load(Frameworks + "AVFoundation.framework/AVFoundation");
            nint pool = objc_autoreleasePoolPush();
            try
            {
                nint devices = Class("AVCaptureDevice"), video = Text("vide");
                if (Send(devices, "authorizationStatusForMediaType:", video) is AccessRestricted or AccessDenied)
                    throw new IOException("macOS does not let uBoardSim use it (System Settings > Privacy & Security > Camera).");
                nint device = null == id ? Send(devices, "defaultDeviceWithMediaType:", video) : Send(devices, "deviceWithUniqueID:", Text(id));
                if (0 == device) throw new IOException(null == id ? "this Mac has none." : "the one chosen for uBoardSim is no longer connected.");
                nint input = Send(Class("AVCaptureDeviceInput"), "deviceInputWithDevice:error:", device, 0);
                if (0 == input) throw new IOException("macOS did not open it.");
                session = New(Class("AVCaptureSession"));
                nint preset = Text("AVCaptureSessionPreset640x480");
                if (0 != (byte)Send(session, "canSetSessionPreset:", preset)) Send(session, "setSessionPreset:", preset);
                Send(session, "addInput:", input);
                output = New(Class("AVCaptureVideoDataOutput"));
                nint format = Send(Class("NSNumber"), "numberWithInt:", Bgra);
                Send(output, "setVideoSettings:", Send(Class("NSDictionary"), "dictionaryWithObject:forKey:", format, Text("PixelFormatType")));
                receiver = New(receiverClass.Value);
                receivers[receiver] = this;
                queue = dispatch_queue_create("uBoardSim camera", 0);
                Send(output, "setSampleBufferDelegate:queue:", receiver, queue);
                Send(session, "addOutput:", output);
                Send(session, "startRunning");
            }
            finally
            {
                objc_autoreleasePoolPop(pool);
            }
        }

        public CameraPicture? Latest => latest;

        public void Seen(CameraPicture picture) => latest = picture;

        public void Dispose()
        {
            nint pool = objc_autoreleasePoolPush();
            Send(session, "stopRunning");
            Send(output, "setSampleBufferDelegate:queue:", 0, 0);
            receivers.TryRemove(receiver, out _);
            Send(session, "release");
            Send(output, "release");
            // The receiver itself is kept: the queue may still be handing it a last picture.
            dispatch_release(queue);
            objc_autoreleasePoolPop(pool);
        }
    }
}
