// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using UBoardSim.App;

namespace UBoardSim.App.Tests;

/// <summary>One headless Avalonia session for all the tests, which run their code on its user-interface thread.</summary>
public static class Gui
{
    private static readonly Lazy<HeadlessUnitTestSession> Session =
        new(() => HeadlessUnitTestSession.StartNew(typeof(Gui)));

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<UBoardSim.App.App>()
        .UseSkia()
        .WithInterFont()
        .With(new FontManagerOptions { DefaultFamilyName = "fonts:Inter#Inter" })
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    /// <summary>Runs <paramref name="test"/> with a shown window holding the main view, laid out at 1400 x 900, and
    /// closes the window afterward (the mouse is shared by all windows). My parts starts empty, in a new temporary
    /// folder, so a test never touches the parts the app keeps.</summary>
    /// <param name="store">The work store the window keeps the design in, as the browser version's does; null for
    /// none, as on the desktop.</param>
    public static void Run(Action<MainWindow> test, UBoardSim.Reporting.IWorkStore? store = null) => Session.Value.Dispatch(() =>
    {
        PartStore.Folder = Path.Combine(Path.GetTempPath(), "uboardsim-parts-" + Guid.NewGuid().ToString("N"));
        MainView.ExamplesFolder = Path.Combine(Path.GetTempPath(), "uboardsim-examples-" + Guid.NewGuid().ToString("N"));
        DeviceChoices.Location = Path.Combine(Path.GetTempPath(), "uboardsim-devices-" + Guid.NewGuid().ToString("N"), "devices.txt");
        UBoardSim.Reporting.WorkKeeping.Store = store;
        MainWindow window;
        try
        {
            window = new MainWindow { Width = 1400, Height = 900 };
        }
        finally
        {
            UBoardSim.Reporting.WorkKeeping.Store = null;
        }
        window.Show();
        Settle();
        try
        {
            test(window);
        }
        finally
        {
            window.View.Stop();
            window.Close();
            Settle();
        }
    }, TestContext.Current.CancellationToken).GetAwaiter().GetResult();

    /// <summary>Runs <paramref name="test"/> with a shown Feather window whose firmware comes from
    /// <paramref name="store"/>, and closes the window afterward.</summary>
    /// <param name="drives">Where the window keeps the CIRCUITPY drive; null for a new temporary folder, so a test
    /// never touches the drive the app keeps.</param>
    public static void RunFeather(UBoardSim.Esp32.Firmware.FirmwareStore store, Action<FeatherWindow> test,
        DriveStore? drives = null, FeatherMode mode = FeatherMode.CircuitPython,
        UBoardSim.Esp32.Boards.FeatherLayout? layout = null) =>
        Session.Value.Dispatch(() =>
        {
            drives ??= new DriveStore(Path.Combine(Path.GetTempPath(), "uboardsim-drive-" + Guid.NewGuid().ToString("N")));
            var window = new FeatherWindow(store, drives, mode, layout) { Width = 1200, Height = 760 };
            window.Show();
            Settle();
            try
            {
                test(window);
            }
            finally
            {
                window.View.Stop();
                window.Close();
                Settle();
            }
        }, TestContext.Current.CancellationToken).GetAwaiter().GetResult();

    /// <summary>Runs <paramref name="test"/> with a shown MKS DLC32 window whose ROM comes from
    /// <paramref name="store"/>, and closes the window afterward, which saves its flash and SD card.
    /// </summary>
    /// <param name="folder">Where the window keeps its flash and SD card; null for a new temporary folder, so a test
    /// never touches the ones the app keeps.</param>
    public static void RunDlc32(UBoardSim.Esp32.Firmware.FirmwareStore store, Action<Dlc32Window> test, string? folder = null) =>
        Session.Value.Dispatch(() =>
        {
            folder ??= Path.Combine(Path.GetTempPath(), "uboardsim-dlc32-" + Guid.NewGuid().ToString("N"));
            var window = new Dlc32Window(store, new DriveStore(folder, "sdcard.sparse", true),
                new DriveStore(folder, "flash.sparse", true, 0xFF)) { Width = 1200, Height = 760 };
            window.Show();
            Settle();
            try
            {
                test(window);
            }
            finally
            {
                window.View.Stop();
                window.Close();
                Settle();
            }
        }, TestContext.Current.CancellationToken).GetAwaiter().GetResult();

    /// <summary>Runs <paramref name="test"/> with a shown Pico window whose boot ROMs come from
    /// <paramref name="store"/>, and closes the window afterward.</summary>
    public static void RunPico(UBoardSim.Esp32.Firmware.FirmwareStore store, Action<PicoWindow> test) =>
        Session.Value.Dispatch(() =>
        {
            var window = new PicoWindow(store) { Width = 1100, Height = 760 };
            window.Show();
            Settle();
            try
            {
                test(window);
            }
            finally
            {
                window.View.Stop();
                window.Close();
                Settle();
            }
        }, TestContext.Current.CancellationToken).GetAwaiter().GetResult();

    /// <summary>Runs <paramref name="test"/> with a shown XIAO ESP32C3 window whose mask ROM comes from
    /// <paramref name="store"/>, and closes the window afterward.</summary>
    public static void RunXiao(UBoardSim.Esp32.Firmware.FirmwareStore store, Action<XiaoWindow> test) =>
        Session.Value.Dispatch(() =>
        {
            var window = new XiaoWindow(store) { Width = 1100, Height = 760 };
            window.Show();
            Settle();
            try
            {
                test(window);
            }
            finally
            {
                window.View.Stop();
                window.View.Gdb.Stop();
                window.Close();
                Settle();
            }
        }, TestContext.Current.CancellationToken).GetAwaiter().GetResult();

    /// <summary>Runs <paramref name="test"/> with a shown Arduino Nano ESP32 window whose mask ROM comes from
    /// <paramref name="store"/>, and closes the window afterward.</summary>
    public static void RunNanoEsp32(UBoardSim.Esp32.Firmware.FirmwareStore store, Action<NanoEsp32Window> test) =>
        Session.Value.Dispatch(() =>
        {
            var window = new NanoEsp32Window(store) { Width = 1200, Height = 760 };
            window.Show();
            Settle();
            try
            {
                test(window);
            }
            finally
            {
                window.View.Stop();
                window.View.Gdb.Stop();
                window.Close();
                Settle();
            }
        }, TestContext.Current.CancellationToken).GetAwaiter().GetResult();

    /// <summary>The most turns that running designs take in one <see cref="Settle"/>, and after it until the next: Avalonia's mouse
    /// and keyboard methods for tests (MouseUp, KeyPressQwerty) run all the jobs that wait too.</summary>
    public const int SettleTurns = 4;

    /// <summary>Runs queued work (layout, posted calls) and renders a frame. A running design takes a few turns at most, so that the
    /// work comes to an end on a computer that cannot keep up with it.</summary>
    public static void Settle()
    {
        RunLoop.TurnsLeft = SettleTurns;
        try
        {
            Dispatcher.UIThread.RunJobs();
            for (int frame = 0; 3 > frame; ++frame)
            {
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
            }
        }
        finally
        {
            RunLoop.TurnsLeft = SettleTurns;
        }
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

    /// <summary>The second byte of a pixel that the window draws: its green, and all of a gray's.</summary>
    public static byte GreenAt(Avalonia.Controls.Window window, Point at)
    {
        Settle();
        window.InvalidateVisual();
        using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("The window drew nothing.");
        using var buffer = frame.Lock();
        double scale = frame.PixelSize.Width / window.Width;
        return System.Runtime.InteropServices.Marshal.ReadByte(buffer.Address + (int)(at.Y * scale) * buffer.RowBytes + (int)(at.X * scale) * 4 + 1);
    }
}
