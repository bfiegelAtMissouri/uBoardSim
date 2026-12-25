// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.App.Tests;

/// <summary>The bare chips in the app: the example designs around them, and their properties.</summary>
public class VirtualDipViewTests
{
    [Theory(DisplayName = "Bare chip example: every leg is in a hole, and the chip's properties say that it is a virtual DIP")]
    [InlineData("rp2040-chip", "QFN-56", "QSPI_SS", "IOVDD")]
    [InlineData("rp2350-chip", "QFN-60", "QSPI_SS", "IOVDD")]
    [InlineData("esp32s3-chip", "QFN-56", "SPICS0", "VDD3P3")]
    public void Example(string name, string package, string select, string supply) => Gui.Run(window =>
    {
        window.Width = 2400;
        window.Height = 1300;
        var view = window.View;
        view.OpenExample(name);
        Gui.Settle();
        Assert.Empty(view.Board.Nets!.UnconnectedLegs);
        var nets = view.Board.Nets;
        Assert.True(nets.Connected(new PinRef("u1", select), new PinRef("flash", "/CS")));
        Assert.False(nets.Connected(new PinRef("u1", supply), new PinRef("u1", "GND")));
        view.Board.Select(view.Board.Project.Part("u1"));
        Gui.Settle();
        var texts = view.FindControl<Panel>("PropertiesPanel")!.Children.OfType<TextBlock>().Select(text => text.Text ?? "").ToList();
        Assert.Contains(texts, text => text.Contains("A virtual DIP", StringComparison.Ordinal) && text.Contains(package, StringComparison.Ordinal));
        view.Board.FitToView();
        Gui.Screenshot(window, name);
    });

    [Fact(DisplayName = "ATmega4809 on the breadboard: a real DIP with all legs in holes, whose properties show its fuses and what they select")]
    public void Atmega4809() => Gui.Run(window =>
    {
        window.Width = 1900;
        window.Height = 1000;
        var view = window.View;
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "bb", Type = "breadboard-830", X = 0, Y = 0 });
        project.Parts.Add(new PartInstance { Id = "u1", Type = UBoardSim.Circuit.Boards.XtParts.Atmega4809, X = 8, Y = 3 });
        view.Board.SetProject(project);
        Gui.Settle();
        Assert.Empty(view.Board.Nets!.UnconnectedLegs);
        view.Board.Select(view.Board.Project.Part("u1"));
        view.Board.FitToView();
        Gui.Settle();
        var texts = view.FindControl<Panel>("PropertiesPanel")!.Children.OfType<TextBlock>().Select(text => text.Text ?? "").ToList();
        Assert.DoesNotContain(texts, text => text.Contains("virtual DIP", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(texts, text => text.Contains("internal 20 MHz oscillator", StringComparison.Ordinal) && text.Contains("0xEC", StringComparison.Ordinal));
        Gui.Screenshot(window, "atmega4809");
    });

    [Fact(DisplayName = "A board of your own: the example's board sits in the breadboard with its battery beside it, and its design opens")]
    public void OwnBoard() => Gui.Run(window =>
    {
        window.Width = 1900;
        window.Height = 800;
        var view = window.View;
        view.OpenExample("rp2040-feather-shaped-board");
        Gui.Settle();
        Assert.Empty(view.Board.Nets!.UnconnectedLegs);
        Assert.True(view.Board.Nets.Connected(new PinRef("board", "D4"), new PinRef("r1", "1")));
        Assert.True(view.Board.Nets.Connected(new PinRef("board", "JST_+"), new PinRef("bat", "+")));
        Assert.True(view.Board.Nets.Connected(new PinRef("board", "JST_-"), new PinRef("bat", "-")));
        view.Board.Select(view.Board.Project.Part("board"));
        view.Board.FitToView();
        Gui.Settle();
        Gui.Screenshot(window, "own-board");
        var inside = view.OpenPartDesign(view.Board.Project.Packages![0]);
        try
        {
            inside.Width = 1900;
            inside.Height = 1300;
            Gui.Settle();
            Assert.Empty(inside.View.Board.Nets!.UnconnectedLegs);
            inside.View.Board.FitToView();
            Gui.Screenshot(inside, "own-board-inside");
        }
        finally
        {
            inside.Close();
            Gui.Settle();
        }
    });

    [Fact(DisplayName = "A board of your own: it runs a Pico's program loaded for it; clicks on the board pull its USB cable out and hold its reset button")]
    public void OwnBoardRuns() => Gui.Run(window =>
    {
        string? rom = Environment.GetEnvironmentVariable("UBOARDSIM_RP2040_ROM"), program = Environment.GetEnvironmentVariable("UBOARDSIM_PICO_SKETCH_UF2");
        Assert.SkipUnless(null != rom && File.Exists(rom), "UBOARDSIM_RP2040_ROM does not name the boot ROM image.");
        Assert.SkipUnless(null != program && File.Exists(program), "UBOARDSIM_PICO_SKETCH_UF2 does not name a built UF2 file.");
        window.Width = 1900;
        var view = window.View;
        string folder = Path.Combine(Path.GetTempPath(), "uboardsim-firmware-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        File.Copy(rom!, Path.Combine(folder, UBoardSim.Circuit.Boards.PicoBoard.Rp2040RomName));
        view.Firmware = new UBoardSim.Esp32.Firmware.FirmwareStore(folder, "");
        try
        {
            view.OpenExample("rp2040-feather-shaped-board");
            view.Board.FitToView();
            Gui.Settle();
            var board = view.Board.Project.Part("board");
            Assert.True(view.SetUf2Program(board, "PicoCheck.ino.uf2", File.ReadAllBytes(program!), null));
            view.Run();
            view.Runner!.Advance(300);
            var run = view.Board.Run!;
            Assert.True(run.Led("board/power")!.IsOn);
            Assert.True(run.Led("board/charge")!.IsOn);
            Assert.InRange(run.Volts(new PinRef("board", "VBAT")), 3.8, 4.2);
            Point At(double x, double y) => view.Board.TranslatePoint(view.Board.ToScreen(new Point(board.X + x, board.Y + y)), window)!.Value;
            void Down(Point at)
            {
                window.MouseMove(at);
                window.MouseDown(at, MouseButton.Left);
                view.Runner!.Advance(20);
            }
            var cable = At(0.5, 4.5);
            Down(cable);
            window.MouseUp(cable, MouseButton.Left);
            Assert.False(run.Led("board/charge")!.IsOn);
            Assert.True(run.Led("board/power")!.IsOn);
            Assert.Equal(3.3, run.Volts(new PinRef("board", "3V3")), 0.01);
            // On the button's printed name.
            var reset = At(5.5, 3.3);
            Down(reset);
            Assert.Equal(0, run.Volts(new PinRef("board", "RUN")), 0.01);
            Gui.Settle();
            Gui.Screenshot(window, "own-board-running");
            window.MouseUp(reset, MouseButton.Left);
            view.Runner!.Advance(20);
            Assert.InRange(run.Volts(new PinRef("board", "RUN")), 3, 3.31);
            view.Stop();
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    });
}
