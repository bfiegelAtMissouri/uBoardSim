// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;

namespace UBoardSim.Reporting;

/// <summary>
/// Keeps the open work in the browser's local storage, which stays with this browser on this computer until the
/// student clears the site's data. Compiled into the browser hosts only (each host's main.js provides storage.get
/// and storage.set); the keys start with the app's name, since both apps are served from one site.
/// </summary>
[SupportedOSPlatform("browser")]
public sealed partial class BrowserWorkStore(string appName) : IWorkStore
{
    private string WorkKey => $"{appName}.work";
    private string FileNameKey => $"{appName}.fileName";
    private string PendingCrashKey => $"{appName}.pendingCrash";

    public (string Text, string FileName)? Load()
    {
        string? text = Get(WorkKey);
        return string.IsNullOrEmpty(text) ? null : (text, Get(FileNameKey) ?? "Untitled");
    }

    public bool Save(string text, string fileName) => Set(WorkKey, text) && Set(FileNameKey, fileName);

    public void KeepPendingCrash(string report) => Set(PendingCrashKey, report);

    public string? TakePendingCrash()
    {
        string? report = Get(PendingCrashKey);
        if (string.IsNullOrEmpty(report)) return null;
        Set(PendingCrashKey, "");
        return report;
    }

    [JSImport("storage.get", "main.js")]
    private static partial string? Get(string key);

    [JSImport("storage.set", "main.js")]
    private static partial bool Set(string key, string value);
}
