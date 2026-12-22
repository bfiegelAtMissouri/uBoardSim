// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia;

namespace UBoardSim.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        UBoardSim.Reporting.CrashLog.Start("uBoardSim");
        UBoardSim.Reporting.CrashLog.Note($"start, arguments: {string.Join(' ', args)}");
#if WINDOWS
        UBoardSim.App.MainView.ComputerBluetooth = () => new UBoardSim.Bluetooth.Windows.WindowsBluetooth();
#else
        if (OperatingSystem.IsMacOS())
        {
            UBoardSim.App.MainView.ComputerBluetooth = () => new UBoardSim.Bluetooth.Mac.MacBluetooth();
        }
#endif
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>Also used by the visual designer.</summary>
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<UBoardSim.App.App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
