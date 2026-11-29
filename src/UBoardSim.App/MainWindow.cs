// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia.Controls;

namespace UBoardSim.App;

/// <summary>The desktop window: the main view, and a title that names the open project.</summary>
public sealed class MainWindow : Window
{
    public MainView View { get; }

    public MainWindow()
    {
        View = new MainView();
        Content = View;
        Width = 1400;
        Height = 900;
        Title = View.WindowTitle;
        View.TitleChanged += title => Title = title;
        Closing += (_, _) => View.Stop();
    }
}
