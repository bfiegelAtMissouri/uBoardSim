// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace UBoardSim.App;

/// <summary>The application: a main window on the desktop, the main view alone in a browser.</summary>
public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        // An exception thrown on the user interface thread is reported and the app goes on, so the design is not
        // lost; a failure that repeats ten times in five seconds ends the app instead.
        Dispatcher.UIThread.UnhandledException += (_, e) =>
            e.Handled = CrashLog.Report(e.Exception, "the user interface thread").MayContinue;
        switch (ApplicationLifetime)
        {
            case IClassicDesktopStyleApplicationLifetime desktop:
                desktop.MainWindow = new MainWindow();
                break;
            case ISingleViewApplicationLifetime singleView:
                singleView.MainView = new MainView();
                break;
        }
        base.OnFrameworkInitializationCompleted();
    }
}
