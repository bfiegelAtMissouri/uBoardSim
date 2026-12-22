// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Apple's Objective-C Runtime (objc/runtime.h, objc/message.h) and Foundation documentation.

using System.Runtime.InteropServices;

namespace UBoardSim.Bluetooth.Mac;

/// <summary>The few calls into the Objective-C runtime and Foundation that <see cref="MacBluetooth"/> needs. An object is a
/// pointer; whoever makes one with alloc or copy releases it.</summary>
internal static unsafe partial class ObjectiveC
{
    private const string Library = "/usr/lib/libobjc.A.dylib";

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint objc_getClass(string name);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint sel_registerName(string name);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint objc_allocateClassPair(nint superclass, string name, nint extraBytes);

    [LibraryImport(Library)]
    private static partial void objc_registerClassPair(nint type);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static partial bool class_addMethod(nint type, nint selector, nint implementation, string types);

    [LibraryImport(Library)]
    public static partial nint objc_autoreleasePoolPush();

    [LibraryImport(Library)]
    public static partial void objc_autoreleasePoolPop(nint pool);

    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    private static partial nint Message(nint target, nint selector);

    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    private static partial nint Message(nint target, nint selector, nint first);

    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    private static partial nint Message(nint target, nint selector, nint first, nint second);

    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    private static partial nint Message(nint target, nint selector, nint first, nint second, nint third);

    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    private static partial nint Message(nint target, nint selector, nint first, nint second, nint third, nint fourth);

    private static readonly Dictionary<string, nint> selectors = [];

    private static nint Selector(string name)
    {
        lock (selectors)
        {
            return selectors.TryGetValue(name, out nint known) ? known : selectors[name] = sel_registerName(name);
        }
    }

    public static nint Class(string name) => objc_getClass(name);

    /// <summary>Sends a message; a nil target answers 0. All arguments and results here are pointers or whole numbers.</summary>
    public static nint Send(nint target, string selector) => Message(target, Selector(selector));

    public static nint Send(nint target, string selector, nint first) => Message(target, Selector(selector), first);

    public static nint Send(nint target, string selector, nint first, nint second) => Message(target, Selector(selector), first, second);

    public static nint Send(nint target, string selector, nint first, nint second, nint third) =>
        Message(target, Selector(selector), first, second, third);

    public static nint Send(nint target, string selector, nint first, nint second, nint third, nint fourth) =>
        Message(target, Selector(selector), first, second, third, fourth);

    /// <summary>Makes a class from NSObject with the given methods: a selector, a function that takes the object, the selector,
    /// and then the arguments, and its type encoding.</summary>
    public static nint MakeClass(string name, params (string Selector, nint Function, string Types)[] methods)
    {
        nint made = objc_allocateClassPair(Class("NSObject"), name, 0);
        foreach (var (selector, function, types) in methods)
        {
            class_addMethod(made, Selector(selector), function, types);
        }
        objc_registerClassPair(made);
        return made;
    }

    // Foundation's values. The strings, data, and arrays made here are autoreleased.

    public static nint String(string text)
    {
        nint utf8 = Marshal.StringToCoTaskMemUTF8(text);
        try
        {
            return Send(Class("NSString"), "stringWithUTF8String:", utf8);
        }
        finally
        {
            Marshal.FreeCoTaskMem(utf8);
        }
    }

    public static string Text(nint text) => 0 == text ? "" : Marshal.PtrToStringUTF8(Send(text, "UTF8String")) ?? "";

    public static nint Data(byte[] bytes)
    {
        fixed (byte* start = bytes)
        {
            return Send(Class("NSData"), "dataWithBytes:length:", (nint)start, bytes.Length);
        }
    }

    public static byte[] Bytes(nint data)
    {
        var bytes = new byte[0 == data ? 0 : (int)Send(data, "length")];
        if (0 < bytes.Length)
        {
            Marshal.Copy(Send(data, "bytes"), bytes, 0, bytes.Length);
        }
        return bytes;
    }

    public static nint List(IEnumerable<nint> items)
    {
        nint list = Send(Class("NSMutableArray"), "array");
        foreach (nint item in items)
        {
            Send(list, "addObject:", item);
        }
        return list;
    }

    public static IEnumerable<nint> Items(nint list)
    {
        for (nint i = 0, count = Send(list, "count"); count > i; ++i)
        {
            yield return Send(list, "objectAtIndex:", i);
        }
    }

    /// <summary>What an NSError says, or null for none.</summary>
    public static string? Error(nint error) => 0 == error ? null : Text(Send(error, "localizedDescription"));
}
