// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Runtime.InteropServices.JavaScript;
using UBoardSim.Components;

namespace UBoardSim.Browser;

/// <summary>The computer's devices as the page knows them. A browser names them only after its user has allowed the page a microphone or
/// camera, so the lists are empty until then. The choices of them are kept in the browser's local storage.</summary>
internal static partial class BrowserDevices
{
    private const string ChoicesKey = "uBoardSim.devices";

    /// <summary>Each device's id and then its name.</summary>
    [JSImport("devices.list", "main.js")]
    [return: JSMarshalAs<JSType.Array<JSType.String>>]
    private static partial string[] Known(string kind);

    [JSImport("storage.get", "main.js")]
    private static partial string? Get(string key);

    [JSImport("storage.set", "main.js")]
    private static partial bool Set(string key, string value);

    public static List<ComputerDevice> List(string kind) => [.. Known(kind).Chunk(2).Select(pair => new ComputerDevice(pair[0], pair[1]))];

    public static string? LoadChoices() => Get(ChoicesKey);

    public static void SaveChoices(string text) => Set(ChoicesKey, text);
}
