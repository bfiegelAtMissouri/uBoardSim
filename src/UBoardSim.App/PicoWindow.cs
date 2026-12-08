// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia.Controls;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.App;

/// <summary>The desktop window of a Raspberry Pi Pico or Pico 2 running a program from a UF2 file.</summary>
public sealed class PicoWindow : Window
{
    public PicoView View { get; }

    /// <param name="store">Where the boot ROMs are kept; null for <see cref="FirmwareStore.DefaultFolder"/>.</param>
    public PicoWindow(FirmwareStore? store = null)
    {
        View = new PicoView(store);
        Content = View;
        Width = 1100;
        Height = 760;
        Title = "Raspberry Pi Pico - uBoardSim";
        Closing += (_, _) =>
        {
            View.Stop();
            View.StopGdbServer();
        };
    }
}
