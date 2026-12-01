// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia.Controls;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.App;

/// <summary>The desktop window of an MKS DLC32 V2.1 laser and CNC controller.</summary>
public sealed class Dlc32Window : Window
{
    public Dlc32View View { get; }

    /// <param name="store">Where the ESP32 ROM is kept; null for <see cref="FirmwareStore.DefaultFolder"/>.</param>
    public Dlc32Window(FirmwareStore? store = null)
    {
        View = new Dlc32View(store);
        Content = View;
        Width = 1200;
        Height = 760;
        Title = "MKS DLC32 V2.1 - uBoardSim";
        Closing += (_, _) => View.Stop();
    }
}
