// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia.VisualTree;

namespace UBoardSim.Ucsim.App.Tests;

/// <summary>uCSim's main window: assembling, stepping, running to STOP, stepping back, help, the number converter,
/// and checking a program against an exercise file.</summary>
public class MainViewTests
{
    private static readonly string ProgramsDir = Path.Combine(AppContext.BaseDirectory, "Hc11Programs");

    private static string Program(string name) => File.ReadAllText(Path.Combine(ProgramsDir, name)).Replace("\r", "");

    [Fact(DisplayName = "uCSim: the window has the app's icon, starts in Rug Warrior Expanded, assembles largest.asm, steps it to STOP, shows BIGGEST, and steps back")]
    public void AssembleStepAndStepBack()
    {
        Gui.Run((window, vm) =>
        {
            Assert.Equal("Rug Warrior Expanded", vm.ProcessorModeName);
            Assert.NotNull(window.Icon);
            Assert.Equal((int)UBoardSim.Mc68hc11.ProcessorMode.RugWarriorExpanded, new AppSettings().ModeIndex);
            Assert.True(vm.StopEndsProgram);
            Assert.True(new AppSettings().StopEndsProgram);
            vm.SourceText = Program("largest.asm");
            vm.AssembleCommand.Execute(null);
            Gui.Settle();
            Assert.StartsWith("Assembled ", vm.StatusText);
            Assert.False(vm.StatusIsError);
            Assert.Contains(vm.Listing, row => row.ToString()!.Length > 0);

            for (int i = 0; 1000 > i && !vm.StatusText.StartsWith("STOP instruction reached"); ++i)
                vm.StepCommand.Execute(null);
            Gui.Settle();
            Assert.StartsWith("STOP instruction reached", vm.StatusText);
            Assert.Equal("$5B", vm.Variables.Single(v => "BIGGEST" == v.Name).ValueText);
            Gui.Screenshot(window, "ucsim-largest-stopped");

            vm.StepBackCommand.Execute(null);
            Gui.Settle();
            Assert.StartsWith("Stepped back", vm.StatusText);
        });
    }

    [Fact(DisplayName = "uCSim: an assembly error is reported in the status bar")]
    public void AssemblyError()
    {
        Gui.Run((window, vm) =>
        {
            vm.SourceText = "\tORG\t$C000\n\tLDAA\tNOWHERE\n\tSTOP\n";
            vm.AssembleCommand.Execute(null);
            Gui.Settle();
            Assert.True(vm.StatusIsError);
            Assert.StartsWith("DID NOT ASSEMBLE", vm.StatusText);
            Gui.Screenshot(window, "ucsim-assembly-error");
        });
    }

    [Fact(DisplayName = "uCSim: help shows the guide and an instruction; the number converter shows each form")]
    public void HelpAndConverter()
    {
        Gui.Run((window, vm) =>
        {
            Assert.StartsWith("Using uCSim: ", vm.Help.Title);
            vm.Help.Show("LDAA");
            Gui.Settle();
            Assert.StartsWith("LDAA", vm.Help.Title);
            vm.ConverterInput = "$C8";
            Gui.Settle();
            Assert.Contains(vm.ConverterForms, f => "Decimal (unsigned)" == f.Name && "200" == f.Text);
            Gui.Screenshot(window, "ucsim-help");
        });
    }

    [Fact(DisplayName = "uCSim: the Check Exercise tab passes largest.asm against the example exercise file")]
    public void ChecksExercise()
    {
        Gui.Run((window, vm) =>
        {
            Assert.Null(vm.ExerciseCheck.LoadFile(Program("examples.json"), "examples.json"));
            vm.SourceText = Program("largest.asm");
            vm.ExerciseCheck.CheckCommand.Execute(null);
            Gui.WaitUntil(() => !vm.ExerciseCheck.IsChecking && 0 < vm.ExerciseCheck.Rows.Count);
            Assert.DoesNotContain(vm.ExerciseCheck.Rows, r => r.IsFail);
            Assert.Contains(vm.ExerciseCheck.Rows, r => r.IsPass);
            Gui.Screenshot(window, "ucsim-check");
        });
    }

    [Fact(DisplayName = "uCSim: a crash report shows in a panel over the window that offers to send it")]
    public void CrashPanel()
    {
        Gui.Run((window, vm) =>
        {
            var report = new UBoardSim.Reporting.CrashReport("~/Library/Application Support/uCSim/logs/crash-20261220-130000-000.txt",
                "uCSim crash report, 2026-12-20 13:00:00.000\nBuild: 2026-12-20 13:00\nPlatform: test\nThrown on: the test\n\n" +
                "System.InvalidOperationException: the test's failure\n   at UBoardSim.Example.Method() in Example.cs:line 12\n");
            var panel = UBoardSim.Reporting.CrashReportPanel.Show(window, report, previousRun: false);
            Assert.NotNull(panel);
            Gui.Settle();
            Assert.True(panel!.IsEffectivelyVisible);
            Assert.Contains(panel.GetVisualDescendants().OfType<Avalonia.Controls.Button>(), b => "Report on GitHub" == b.Content as string);
            Gui.Screenshot(window, "ucsim-crash-panel");
            var close = panel.GetVisualDescendants().OfType<Avalonia.Controls.Button>().Single(b => "Close" == b.Content as string);
            close.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Gui.Settle();
            Assert.Null(panel.Parent);
        });
    }

    private sealed class MemoryWorkStore : UBoardSim.Reporting.IWorkStore
    {
        public (string Text, string FileName)? Kept { get; set; }
        public (string Text, string FileName)? Load() => Kept;
        public bool Save(string text, string fileName)
        {
            Kept = (text, fileName);
            return true;
        }
        public void KeepPendingCrash(string report) { }
        public string? TakePendingCrash() => null;
    }

    [Fact(DisplayName = "uCSim: with a work store, as in the browser, the program kept from the last visit opens again, and an edit is kept")]
    public void KeepsWork()
    {
        var store = new MemoryWorkStore { Kept = ("\tORG $C000\n\tSTOP\n", "lab1.asm") };
        Gui.Run((window, vm) =>
        {
            var keeper = new SourceKeeper(vm, store);
            keeper.Start();
            Assert.Equal("lab1.asm", vm.FileName);
            Assert.Equal("\tORG $C000\n\tSTOP\n", vm.SourceText);
            Assert.StartsWith("Your program from your last visit (lab1.asm)", vm.StatusText);
            vm.SourceText = "\tORG $C000\n\tNOP\n\tSTOP\n";
            keeper.Keep();
            Assert.Equal(("\tORG $C000\n\tNOP\n\tSTOP\n", "lab1.asm"), store.Kept);
        });
    }
}
