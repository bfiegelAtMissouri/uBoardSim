// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia.Controls;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.App;

/// <summary>The desktop window of a Feather ESP32-S3 TFT running CircuitPython, or programs compiled for it.</summary>
public sealed class FeatherWindow : Window
{
    public FeatherView View { get; }

    /// <param name="store">Where the firmware is kept; null for <see cref="FirmwareStore.DefaultFolder"/>.</param>
    /// <param name="drives">Where the CIRCUITPY drive is kept; null for <see cref="DriveStore.DefaultFolder"/>.</param>
    /// <param name="mode">CircuitPython, or compiled programs only.</param>
    public FeatherWindow(FirmwareStore? store = null, DriveStore? drives = null, FeatherMode mode = FeatherMode.CircuitPython)
    {
        View = new FeatherView(store, drives, mode);
        Content = View;
        Width = 1200;
        Height = 760;
        Title = FeatherMode.Compiled == mode
            ? "Feather ESP32-S3 TFT (Arduino, PlatformIO, ESP-IDF) - uBoardSim"
            : "Feather ESP32-S3 TFT (CircuitPython) - uBoardSim";
        // Stopping saves the drive for the next session.
        Closing += (_, _) =>
        {
            View.Stop();
            View.Gdb.Stop();
        };
    }
}
