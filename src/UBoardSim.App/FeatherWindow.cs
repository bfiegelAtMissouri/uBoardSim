// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia.Controls;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.App;

/// <summary>The desktop window of a Feather ESP32-S3 TFT running CircuitPython.</summary>
public sealed class FeatherWindow : Window
{
    public FeatherView View { get; }

    /// <param name="store">Where the firmware is kept; null for <see cref="FirmwareStore.DefaultFolder"/>.</param>
    public FeatherWindow(FirmwareStore? store = null)
    {
        View = new FeatherView(store);
        Content = View;
        Width = 1200;
        Height = 760;
        Title = "Feather ESP32-S3 TFT (CircuitPython) - uBoardSim";
        Closing += (_, _) => View.Stop();
    }
}
