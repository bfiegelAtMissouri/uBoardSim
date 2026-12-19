// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia;
using Avalonia.Controls;

namespace UBoardSim.Ucsim.App.Views;

public partial class MainWindow : Window
{
    private AppSettings? settings;

    public MainWindow() => InitializeComponent();

    /// <summary>
    /// Puts the window where it was when uCSim last closed, if that place is still on a screen, and saves the place
    /// again when the window closes.
    /// </summary>
    public void RestorePlacement(AppSettings saved)
    {
        settings = saved;
        if (saved.WindowWidth is double w && saved.WindowHeight is double h && w >= MinWidth && h >= MinHeight)
        {
            Width = w;
            Height = h;
        }
        if (saved.WindowX is double x && saved.WindowY is double y)
        {
            var place = new PixelPoint((int)x, (int)y);
            // Only when some screen still shows the window's top-left corner (a second monitor may be gone).
            if (Screens.All.Any(s => s.WorkingArea.Contains(place + new PixelPoint(20, 20))))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Position = place;
            }
        }
        if (saved.WindowMaximized) WindowState = WindowState.Maximized;
        Closing += (_, _) => SavePlacement();
    }

    private void SavePlacement()
    {
        if (null == settings) return;
        settings.WindowMaximized = WindowState.Maximized == WindowState;
        if (WindowState.Normal == WindowState)
        {
            settings.WindowX = Position.X;
            settings.WindowY = Position.Y;
            settings.WindowWidth = Width;
            settings.WindowHeight = Height;
        }
        settings.Save();
    }
}
