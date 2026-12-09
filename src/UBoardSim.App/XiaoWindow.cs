// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia.Controls;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.App;

/// <summary>The desktop window of a Seeed Studio XIAO ESP32C3 running a program compiled for it.</summary>
public sealed class XiaoWindow : Window
{
    public XiaoView View { get; }

    /// <param name="store">Where the ESP32-C3 mask ROM is kept; null for <see cref="FirmwareStore.DefaultFolder"/>.</param>
    public XiaoWindow(FirmwareStore? store = null)
    {
        View = new XiaoView(store);
        Content = View;
        Width = 1100;
        Height = 760;
        Title = "Seeed Studio XIAO ESP32C3 - uBoardSim";
        Closing += (_, _) =>
        {
            View.Stop();
            View.Gdb.Stop();
        };
    }
}
