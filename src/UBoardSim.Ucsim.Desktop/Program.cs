// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using UBoardSim.Reporting;
using UBoardSim.Ucsim.App;
using Microsoft.Win32;

namespace UBoardSim.Ucsim.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        CrashLog.Start("uCSim");
        CrashLog.Note($"start, arguments: {string.Join(' ', args)}");
        if (OperatingSystem.IsWindows()) WindowsFileTypes.RegisterAsm();
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<SimulatorApp>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}

/// <summary>
/// Lists uCSim in Explorer's "Open with" for .asm files, for the current user only (no administrator rights needed).
/// The Windows program is a single file with no installer, so it does this each time it starts; the keys then follow the
/// program if it is moved. Windows does not let a program make itself the default: the first time an .asm file is
/// opened, Windows asks which app to use, and choosing uCSim with "Always" makes it the default.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class WindowsFileTypes
{
    private const string ProgId = "uCSim.asm";

    public static void RegisterAsm()
    {
        try
        {
            if (Environment.ProcessPath is not { } exe) return;
            string command = $"\"{exe}\" \"%1\"";
            using var classes = Registry.CurrentUser.CreateSubKey(@"Software\Classes");
            using (var existing = classes.OpenSubKey($@"{ProgId}\shell\open\command"))
                if (existing?.GetValue("") as string == command) return;     // already registered at this path

            using (var progId = classes.CreateSubKey(ProgId))
            {
                progId.SetValue("", "68HC11 assembly source");
                using (var icon = progId.CreateSubKey("DefaultIcon")) icon.SetValue("", $"\"{exe}\",0");
                using (var open = progId.CreateSubKey(@"shell\open\command")) open.SetValue("", command);
            }
            using (var openWith = classes.CreateSubKey(@".asm\OpenWithProgids"))
                openWith.SetValue(ProgId, Array.Empty<byte>(), RegistryValueKind.None);
            using (var app = classes.CreateSubKey(@"Applications\" + Path.GetFileName(exe)))
            {
                app.SetValue("FriendlyAppName", "uCSim");
                using (var open = app.CreateSubKey(@"shell\open\command")) open.SetValue("", command);
                using (var types = app.CreateSubKey("SupportedTypes")) types.SetValue(".asm", "");
            }
            SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, IntPtr.Zero, IntPtr.Zero);   // Explorer rereads the keys
        }
        catch (Exception)
        {
            // Registry access can be blocked by policy; the program still runs, and Open still works.
        }
    }

    private const int SHCNE_ASSOCCHANGED = 0x08000000;
    private const uint SHCNF_IDLIST = 0;

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
