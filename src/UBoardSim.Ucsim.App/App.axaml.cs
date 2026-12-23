// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using UBoardSim.Ucsim.App.ViewModels;
using UBoardSim.Ucsim.App.Views;

namespace UBoardSim.Ucsim.App;

public sealed class SimulatorApp : Application
{
    /// <summary>Where exercise files are found and remembered; set by the platform before the app starts.</summary>
    public static IExerciseFileStore ExerciseFiles { get; set; } = new DesktopExerciseFileStore();

    /// <summary>Settings kept between runs (window placement, Settings and toolbar choices, panel order, recent files).</summary>
    public static AppSettings Settings { get; } = AppSettings.Load();

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        var vm = new MainViewModel { OpenPeripherals = Settings.OpenPeripherals };
        vm.OpenPeripheralsChanged += Settings.Save;
        ApplySettings(vm);
        // An exception thrown on the user interface thread is reported and uCSim goes on, so the program is not lost;
        // a failure that repeats ten times in five seconds ends it instead. A report saves the source beside it and
        // shows in a panel that offers to send it; a crash that ended the last run shows once the window is open.
        Dispatcher.UIThread.UnhandledException += (_, e) =>
            e.Handled = CrashLog.Report(e.Exception, "the user interface thread").MayContinue;
        CrashLog.Recovery = () => (".asm", vm.SourceText);
        Visual? shown = null;
        CrashLog.Reported += (report, mayContinue) => Dispatcher.UIThread.Post(() =>
        {
            if (null != shown) CrashReportPanel.Show(shown, report, previousRun: false, mayContinue);
        });
        _ = vm.ExerciseCheck.LoadDefaultAsync(ExerciseFiles);
        // The browser version keeps the program between visits.
        if (WorkKeeping.Store is { } store) new SourceKeeper(vm, store).Start();
        switch (ApplicationLifetime)
        {
            case IClassicDesktopStyleApplicationLifetime desktop:   // Windows, macOS, Linux
                var window = new MainWindow { DataContext = vm };
                window.RestorePlacement(Settings);
                desktop.MainWindow = window;
                shown = window;
                // Windows and Linux pass a file opened from Explorer or the file manager on the command line.
                foreach (string arg in desktop.Args ?? [])
                    if (File.Exists(arg)) RequestOpen(Path.GetFullPath(arg));
                break;
            case ISingleViewApplicationLifetime single:             // browser, iPad, Android
                single.MainView = new MainView { DataContext = vm };
                shown = single.MainView;
                break;
        }
        if (null != shown)
            shown.AttachedToVisualTree += (_, _) =>
            {
                if (CrashLog.TakePreviousCrash() is { } previous)
                    Dispatcher.UIThread.Post(() => CrashReportPanel.Show(shown, previous, previousRun: true));
            };
        // macOS sends a file opened from Finder (or dropped on the Dock icon) as an activation, both at launch and
        // while uCSim is running.
        if (this.TryGetFeature<IActivatableLifetime>() is { } activatable)
            activatable.Activated += (_, e) =>
            {
                if (e is FileActivatedEventArgs opened)
                    foreach (var item in opened.Files)
                        if (item.TryGetLocalPath() is { } path) RequestOpen(path);
            };
        base.OnFrameworkInitializationCompleted();
    }

    // ------------------------------------------------------------------ files opened from Explorer or Finder

    /// <summary>A file asked for before the window could open it; only the last one is kept (there is one editor).</summary>
    private static string? pendingOpen;

    private static Func<string, Task>? fileOpener;

    /// <summary>Opens a file in the editor, now or as soon as the window is ready.</summary>
    public static void RequestOpen(string path)
    {
        if (null != fileOpener) _ = fileOpener(path);
        else pendingOpen = path;
    }

    /// <summary>Called by the main view once it can open files; opens a file asked for before then.</summary>
    public static void SetFileOpener(Func<string, Task> opener)
    {
        fileOpener = opener;
        if (pendingOpen is { } path)
        {
            pendingOpen = null;
            _ = opener(path);
        }
    }

    /// <summary>Restores the Settings and toolbar choices from the last run and saves them whenever they change.</summary>
    private static void ApplySettings(MainViewModel vm)
    {
        vm.SelectProcessor(Settings.Processor);           // an id that is not available keeps the default
        if (0 <= Settings.ModeIndex && Settings.ModeIndex < vm.Modes.Length) vm.ModeIndex = Settings.ModeIndex;
        if (vm.BehaviorChoiceVisible && 0 <= Settings.BehaviorIndex && Settings.BehaviorIndex < vm.Behaviors.Length)
            vm.BehaviorIndex = Settings.BehaviorIndex;
        vm.StrictSyntax = Settings.StrictSyntax;
        vm.StopEndsProgram = Settings.StopEndsProgram;
        vm.PeripheralsInReset = Settings.PeripheralsInReset;
        if (Settings.CodeFontSize is >= 8 and <= 40) vm.CodeFontSize = Settings.CodeFontSize;
        vm.ShowWhitespace = Settings.ShowWhitespace;
        if (vm.TabWidths.Contains(Settings.TabWidth)) vm.TabWidth = Settings.TabWidth;
        vm.ShowCycles = Settings.ShowCycles;
        vm.MemoryDecimal = Settings.MemoryDecimal;
        if (0 <= Settings.RunSpeedIndex && Settings.RunSpeedIndex < vm.RunSpeeds.Length) vm.RunSpeedIndex = Settings.RunSpeedIndex;
        if (Settings.RegisterBase is >= 0 and <= 2) vm.RegisterBase = (NumberBase)Settings.RegisterBase;
        if (Settings.WatchBase is >= 0 and <= 2) vm.WatchBase = (NumberBase)Settings.WatchBase;
        vm.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(MainViewModel.ProcessorId): Settings.Processor = vm.ProcessorId; break;
                case nameof(MainViewModel.ModeIndex): Settings.ModeIndex = vm.ModeIndex; break;
                case nameof(MainViewModel.BehaviorIndex): Settings.BehaviorIndex = vm.BehaviorIndex; break;
                case nameof(MainViewModel.StrictSyntax): Settings.StrictSyntax = vm.StrictSyntax; break;
                case nameof(MainViewModel.StopEndsProgram): Settings.StopEndsProgram = vm.StopEndsProgram; break;
                case nameof(MainViewModel.PeripheralsInReset): Settings.PeripheralsInReset = vm.PeripheralsInReset; break;
                case nameof(MainViewModel.CodeFontSize): Settings.CodeFontSize = vm.CodeFontSize; break;
                case nameof(MainViewModel.ShowWhitespace): Settings.ShowWhitespace = vm.ShowWhitespace; break;
                case nameof(MainViewModel.TabWidth): Settings.TabWidth = vm.TabWidth; break;
                case nameof(MainViewModel.ShowCycles): Settings.ShowCycles = vm.ShowCycles; break;
                case nameof(MainViewModel.MemoryDecimal): Settings.MemoryDecimal = vm.MemoryDecimal; break;
                case nameof(MainViewModel.RunSpeedIndex): Settings.RunSpeedIndex = vm.RunSpeedIndex; break;
                case nameof(MainViewModel.RegisterBase): Settings.RegisterBase = (int)vm.RegisterBase; break;
                case nameof(MainViewModel.WatchBase): Settings.WatchBase = (int)vm.WatchBase; break;
                default: return;
            }
            Settings.Save();
        };
    }
}
