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
    /// <param name="cards">Where the microSD card is kept; null for <see cref="DriveStore.Dlc32Card"/>.</param>
    /// <param name="flashes">Where the flash is kept; null for <see cref="DriveStore.Dlc32Flash"/>.</param>
    public Dlc32Window(FirmwareStore? store = null, DriveStore? cards = null, DriveStore? flashes = null)
    {
        View = new Dlc32View(store, cards, flashes);
        Content = View;
        Width = 1200;
        Height = 760;
        Title = "MKS DLC32 V2.1 - uBoardSim";
        Closing += (_, _) =>
        {
            View.Stop();
            View.Gdb.Stop();
        };
    }
}
