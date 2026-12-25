// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.IO.Ports;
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
        if (OperatingSystem.IsWindows()) UBoardSim.App.MainView.ComputerSound = new UBoardSim.ComputerDevices.WindowsSound();
        if (OperatingSystem.IsWindows()) UBoardSim.App.MainView.ComputerCameras = new UBoardSim.ComputerDevices.WindowsCamera();
        if (OperatingSystem.IsMacOS()) UBoardSim.App.MainView.ComputerSound = new UBoardSim.ComputerDevices.MacSound();
        if (OperatingSystem.IsMacOS()) UBoardSim.App.MainView.ComputerCameras = new UBoardSim.ComputerDevices.MacCamera();
        UBoardSim.App.MainView.SerialPorts = (ListPorts, OpenPort);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>The ports a board on USB can be on: on macOS and Linux, not the system's own.</summary>
    private static IReadOnlyList<string> ListPorts() =>
        [.. SerialPort.GetPortNames().Where(name => OperatingSystem.IsWindows() || name.StartsWith("/dev/cu.usb", StringComparison.Ordinal)
            || name.StartsWith("/dev/ttyACM", StringComparison.Ordinal) || name.StartsWith("/dev/ttyUSB", StringComparison.Ordinal))
            .Distinct().OrderBy(name => name.Length).ThenBy(name => name, StringComparer.Ordinal)];

    private static Stream OpenPort(string name)
    {
        var port = new SerialPort(name, 921600) { DtrEnable = true, RtsEnable = true };
        port.Open();
        return port.BaseStream;
    }

    /// <summary>Also used by the visual designer.</summary>
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<UBoardSim.App.App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
