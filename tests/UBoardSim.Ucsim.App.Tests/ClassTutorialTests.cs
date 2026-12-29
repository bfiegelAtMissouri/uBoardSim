// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using UBoardSim.Ucsim.App.ViewModels;
using UBoardSim.Ucsim.App.Views;

namespace UBoardSim.Ucsim.App.Tests;

/// <summary>What a student of an assembly class does with a 68HC11 simulator, step by step in uCSim's window: stepping with the space
/// bar, breakpoints, changing registers, variables, and memory, the stack, port C's lights, an interrupt, and the error messages.</summary>
public class ClassTutorialTests
{
    private const string Subroutine =
        "\tORG\t$B000\nVALUE\tFCB\t21\nRESULT\tRMB\t1\n\tORG\t$C000\n\tLDS\t#$01FF\n\tLDAA\tVALUE\n\tJSR\tDOUBLE\n\tSTAA\tRESULT\n\tSTOP\n" +
        "DOUBLE\tPSHB\n\tTAB\n\tABA\n\tPULB\n\tRTS\n";

    private static void Assemble(MainViewModel vm, string source)
    {
        vm.SourceText = source;
        vm.AssembleCommand.Execute(null);
        Gui.Settle();
        Assert.False(vm.StatusIsError, vm.StatusText);
    }

    private static void Press(MainWindow window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.None);
        window.KeyReleaseQwerty(key, RawInputModifiers.None);
        Gui.Settle();
    }

    /// <summary>Lets the window's timers run, as Run needs, until <paramref name="done"/> is true, for at most 5 seconds.</summary>
    private static void RunUntil(Func<bool> done)
    {
        var frame = new DispatcherFrame();
        var end = DateTime.UtcNow.AddSeconds(5);
        using var poll = DispatcherTimer.Run(() => frame.Continue = !done() && end > DateTime.UtcNow, TimeSpan.FromMilliseconds(10));
        Dispatcher.UIThread.PushFrame(frame);
        Gui.Settle();
        Assert.True(done(), "timed out");
    }

    private static RegisterViewModel Register(MainViewModel vm, string name) => vm.Registers.Single(r => name == r.Name);

    [Fact(DisplayName = "uCSim, a class's steps: the space bar steps right after Assemble, the stack shows its bytes, and registers, variables, and memory are changed by typing")]
    public void StepAndChange()
    {
        Gui.Run((window, vm) =>
        {
            // As a student does it: type in the Source tab, press F7, and step at once.
            window.GetVisualDescendants().OfType<AvaloniaEdit.TextEditor>().First(e => e.IsEffectivelyVisible).TextArea.Focus();
            vm.SourceText = Subroutine;
            Press(window, PhysicalKey.F7);
            Assert.StartsWith("Assembled ", vm.StatusText);
            Assert.Equal("Undefined", vm.StackHeader);
            for (int i = 0; 4 > i; ++i) Press(window, PhysicalKey.Space);
            Assert.Equal(3, vm.StackRows.Count);
            Assert.Contains(vm.StackRows, row => row.Contains("RetH"));
            Gui.Screenshot(window, "tutorial-stack");
            Register(vm, "ACCA").Text = "30";
            Assert.Equal("$30", Register(vm, "ACCA").Text);
            Press(window, PhysicalKey.F10);
            RunUntil(() => vm.StatusText.StartsWith("STOP"));
            Assert.Equal("$60", vm.Variables.Single(v => "RESULT" == v.Name).ValueText);

            vm.ResetCommand.Execute(null);
            vm.Variables.Single(v => "VALUE" == v.Name).ValueText = "04";
            vm.MemoryAddressText = "0100";
            vm.GoToMemoryCommand.Execute(null);
            Gui.Settle();
            var cell = window.GetVisualDescendants().OfType<TextBlock>().First(t => vm.MemoryRows[0].Cells[1] == t.DataContext);
            cell.BringIntoView();
            Gui.Settle();
            var place = cell.TranslatePoint(new Point(5, 5), window)!.Value;
            for (int i = 0; 2 > i; ++i)
            {
                window.MouseDown(place, MouseButton.Left);
                window.MouseUp(place, MouseButton.Left);
            }
            Gui.Settle();
            Assert.Equal("0101", vm.PokeAddressText);
            window.KeyTextInput("7F");
            Press(window, PhysicalKey.Enter);
            Assert.StartsWith("Memory $0101 = $7F", vm.StatusText);
            vm.RunStopCommand.Execute(null);
            RunUntil(() => vm.StatusText.StartsWith("STOP"));
            Assert.Equal("$08", vm.Variables.Single(v => "RESULT" == v.Name).ValueText);
        });
    }

    [Fact(DisplayName = "uCSim, a class's steps: an instruction breakpoint stops after its instruction, and a data breakpoint takes hex without a $")]
    public void Breakpoints()
    {
        Gui.Run((window, vm) =>
        {
            Assemble(vm, Subroutine);
            var row = vm.Listing.Single(r => 0xC003 == r.Address && r.Text.Contains("LDAA"));
            Assert.NotNull(vm.BreakpointQuestion(row));
            vm.ToggleBreakpoint(row);
            Press(window, PhysicalKey.F10);
            RunUntil(() => vm.StatusText.StartsWith("Breakpoint: stopped"));
            Assert.Equal("$15", Register(vm, "ACCA").Text);
            Gui.Screenshot(window, "tutorial-breakpoint");
            vm.ToggleBreakpoint(row);

            vm.BreakSourceIndex = vm.BreakSources.IndexOf("RESULT");
            vm.BreakConditionIndex = 2;
            vm.BreakValueText = "20";
            vm.BreakEnabled = true;
            vm.ResetCommand.Execute(null);
            vm.RunStopCommand.Execute(null);
            RunUntil(() => vm.StatusText.StartsWith("Register/variable breakpoint"));
            Assert.Equal("$2A", vm.Variables.Single(v => "RESULT" == v.Name).ValueText);
        });
    }

    [Fact(DisplayName = "uCSim, a class's steps: port C's four outputs and two lit inputs read back as $63 in Briefcase mode, and IRQ held for one step runs its routine once")]
    public void PortsAndInterrupt()
    {
        Gui.Run((window, vm) =>
        {
            Assert.False(vm.DisplayPiocIncorrect, "the warning shows in a mode without the display");
            vm.ModeIndex = 1;
            Gui.Settle();
            Assert.True(vm.DisplayPiocIncorrect);
            Assemble(vm, "PORTC\tEQU\t$1003\nDDRC\tEQU\t$1007\n\tORG\t$C000\n\tLDAA\t#$F0\n\tSTAA\tDDRC\n\tLDAA\t#$60\n\tSTAA\tPORTC\n\tLDAA\tPORTC\n\tSTOP\n");
            for (int i = 0; 4 > i; ++i) vm.StepCommand.Execute(null);
            var port = vm.Peripherals.Single(p => "Port C" == p.Name).Port!;
            port.TogglePin(0);
            port.TogglePin(1);
            vm.StepCommand.Execute(null);
            Assert.Equal("$63", Register(vm, "ACCA").Text);
            Gui.Screenshot(window, "tutorial-port-c");

            Assemble(vm, "\tORG\t$C000\n\tLDS\t#$01FF\n\tCLR\tCOUNT\n\tCLI\nLOOP\tBRA\tLOOP\nISR\tINC\tCOUNT\n\tRTI\nCOUNT\tRMB\t1\n\tORG\t$FFF2\n\tFDB\tISR\n");
            for (int i = 0; 5 > i; ++i) vm.StepCommand.Execute(null);
            var irq = vm.InterruptLines.Single(line => "IRQ" == line.Name);
            irq.IsActive = true;
            vm.StepCommand.Execute(null);
            irq.IsActive = false;
            for (int i = 0; 8 > i; ++i) vm.StepCommand.Execute(null);
            Assert.Equal("$01", vm.Variables.Single(v => "COUNT" == v.Name).ValueText);
        });
    }

    [Theory(DisplayName = "uCSim, a class's steps: the status bar gives each run-time error and its likely cause")]
    [InlineData("missing-stop", "\tORG\t$C000\n\tLDAA\t#1\n", "End the program with STOP")]
    [InlineData("no-value", "\tORG\t$B000\nCOUNT\tRMB\t1\n\tORG\t$C000\n\tLDAA\tCOUNT\n\tSTOP\n", "COUNT (line 2) has no value yet")]
    [InlineData("no-stack", "\tORG\t$C000\n\tJSR\tSUB\n\tSTOP\nSUB\tRTS\n", "LDS #$01FF")]
    [InlineData("missing-hash", "\tORG\t$C000\n\tLDAA\t5\n\tSTOP\n", "write LDAA #5")]
    public void Errors(string name, string source, string cause)
    {
        Gui.Run((window, vm) =>
        {
            Assemble(vm, source);
            vm.RunStopCommand.Execute(null);
            RunUntil(() => vm.StatusIsError);
            Assert.Contains(cause, vm.StatusText);
            Gui.Screenshot(window, "tutorial-error-" + name);
        });
    }
}
