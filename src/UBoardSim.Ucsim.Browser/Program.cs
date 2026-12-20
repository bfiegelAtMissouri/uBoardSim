// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Browser;

[assembly: SupportedOSPlatform("browser")]

internal sealed partial class Program
{
    private static Task Main(string[] args)
    {
        // The store first: CrashLog.Start reads the report of a crash that ended the last visit from it.
        UBoardSim.Reporting.WorkKeeping.Store = new UBoardSim.Reporting.BrowserWorkStore("uCSim");
        UBoardSim.Reporting.CrashLog.Start("uCSim");
        UBoardSim.Ucsim.App.SimulatorApp.ExerciseFiles = new BrowserExerciseFileStore();
        return AppBuilder.Configure<UBoardSim.Ucsim.App.SimulatorApp>()
            .WithInterFont()
            .StartBrowserAppAsync("out");
    }
}
