// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using UBoardSim.Ucsim.App.ViewModels;
using UBoardSim.Ucsim.App.Views;

namespace UBoardSim.Ucsim.App.Tests;

/// <summary>One headless Avalonia session for all the tests, which run their code on its user-interface thread.</summary>
public static class Gui
{
    private static readonly Lazy<HeadlessUnitTestSession> Session =
        new(() => HeadlessUnitTestSession.StartNew(typeof(Gui)));

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<SimulatorApp>()
        .UseSkia()
        .WithInterFont()
        .With(new FontManagerOptions { DefaultFamilyName = "fonts:Inter#Inter" })
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    /// <summary>Runs <paramref name="test"/> with a shown main window, laid out at 1360 x 860, and closes the window
    /// afterward. The settings live in a new temporary folder, so a test never touches the ones the app keeps.</summary>
    public static void Run(Action<MainWindow, MainViewModel> test) => Session.Value.Dispatch(() =>
    {
        AppSettings.Folder = Path.Combine(Path.GetTempPath(), "ucsim-settings-" + Guid.NewGuid().ToString("N"));
        var vm = new MainViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1360, Height = 860 };
        window.Show();
        Settle();
        try
        {
            test(window, vm);
        }
        finally
        {
            window.Close();
            Settle();
        }
    }, TestContext.Current.CancellationToken).GetAwaiter().GetResult();

    /// <summary>Runs the user-interface jobs and three frames.</summary>
    public static void Settle()
    {
        Dispatcher.UIThread.RunJobs();
        for (int frame = 0; 3 > frame; ++frame)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>Runs the user-interface jobs until <paramref name="done"/> is true, for at most 30 seconds.</summary>
    public static void WaitUntil(Func<bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!done() && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(10);
            Settle();
        }
        Assert.True(done(), "timed out");
    }

    /// <summary>Saves the window's picture to UBOARDSIM_SCREENSHOTS/<paramref name="name"/>.png, when that is set.</summary>
    public static void Screenshot(Avalonia.Controls.Window window, string name)
    {
        string? folder = Environment.GetEnvironmentVariable("UBOARDSIM_SCREENSHOTS");
        Settle();
        var frame = window.CaptureRenderedFrame();
        for (int attempt = 0; null == frame && 10 > attempt; ++attempt)
        {
            window.InvalidateVisual();
            Settle();
            frame = window.CaptureRenderedFrame();
        }
        Assert.NotNull(frame);
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
            frame.Save(Path.Combine(folder, name + ".png"), PngBitmapEncoderOptions.Default);
        }
    }
}
