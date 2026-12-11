// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia.Controls;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.App;

/// <summary>The desktop window of an Arduino Nano ESP32 running a program compiled for it.</summary>
public sealed class NanoEsp32Window : Window
{
    public NanoEsp32View View { get; }

    /// <param name="store">Where the ESP32-S3 mask ROM is kept; null for <see cref="FirmwareStore.DefaultFolder"/>.</param>
    public NanoEsp32Window(FirmwareStore? store = null)
    {
        View = new NanoEsp32View(store);
        Content = View;
        Width = 1200;
        Height = 760;
        Title = "Arduino Nano ESP32 - uBoardSim";
        Closing += (_, _) =>
        {
            View.Stop();
            View.Gdb.Stop();
        };
    }
}
