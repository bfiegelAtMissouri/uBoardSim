// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Packages;

namespace UBoardSim.App.Tests;

/// <summary>The Finished board view, where the board that a design becomes is arranged.</summary>
public class FinishedBoardTests
{
    private static void Drag(MainWindow window, Point from, Point to)
    {
        var board = window.View.FinishedBoard;
        Point At(Point grid) => board.TranslatePoint(board.ToScreen(grid), window)!.Value;
        // The view fits the board again after a drag, so both ends are taken first.
        var (start, end) = (At(from), At(to));
        window.MouseMove(start);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(start + (end - start) / 2);
        window.MouseMove(end);
        window.MouseUp(end, MouseButton.Left);
        Gui.Settle();
    }

    private static T Named<T>(MainWindow window, string name) where T : Control => window.GetVisualDescendants().OfType<T>().First(control => name == control.Name);

    [Fact(DisplayName = "App: on the finished board, parts and pins are dragged, turned, and nudged, edges and typed sizes set its size, and undo takes a change back")]
    public void Arrange() => Gui.Run(outer =>
    {
        outer.View.OpenExample("rp2040-feather-shaped-board");
        var window = outer.View.OpenPartDesign(outer.View.Board.Project.Packages![0]);
        try
        {
            window.Width = 1500;
            window.Height = 1000;
            var (view, board) = (window.View, window.View.FinishedBoard);
            Gui.Settle();
            view.ShowingFinishedBoard = true;
            Gui.Settle();
            Gui.Screenshot(window, "finished-board");
            PackageInfo Info() => view.Board.Project.Package!;
            Assert.Equal((20, 9), board.Size);

            // The microSD socket: dragged, nudged by a key, turned about its middle, and all of it undone.
            var middle = board.PlaceOf("sd").Center;
            Drag(window, middle, middle + new Vector(-2.4, 0.9));
            Assert.Equal(new BoardPoint(12.5, 5), Info().PanelPlaces!["sd"]);
            Assert.Equal("sd", board.SelectedId);
            window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            Assert.Equal(new BoardPoint(13, 5), Info().PanelPlaces!["sd"]);
            window.KeyPress(Key.R, RawInputModifiers.None, PhysicalKey.R, "r");
            Assert.Equal(90, Info().PanelTurns!["sd"]);
            Assert.True(1.1 > Math.Abs(13 - board.PlaceOf("sd").Center.X));
            for (int i = 0; 3 > i; ++i) view.Undo();
            Assert.Equal(new BoardPoint(15, 4), Info().PanelPlaces!["sd"]);
            Assert.False(Info().PanelTurns!.ContainsKey("sd"));

            // The battery's socket takes its contacts along, between holes too.
            CableSocket Jst() => PartPackages.Definition(view.Board.Project).Socket("JST")!;
            var before = (X: Jst().X, Y: Jst().Y);
            Drag(window, board.PlaceOf("jst").Center, board.PlaceOf("jst").Center + new Vector(1.5, 0.5));
            Assert.Equal((before.X + 1.5, before.Y + 0.5), (Jst().X, Jst().Y));
            Assert.True(board.PlaceOf("jst").Contains(new Point(Jst().X, Jst().Y)));
            Gui.Screenshot(window, "finished-board-jst");

            // In My parts, the changed board leaves the placed one whole, with its button for the new one.
            Assert.True(view.AddToMyParts());
            CableSocket Placed() => outer.View.Board.Library.Definition(Info().Type).Socket("JST")!;
            Rect PlacedJst()
            {
                var panel = Drawing.PartArt.PanelOf(outer.View.Board.Library.Definition(Info().Type))!;
                return panel.BoundsOf(panel.Parts.First(part => "jst" == part.Id));
            }
            Assert.Equal(before, (Placed().X, Placed().Y));
            Assert.True(PlacedJst().Contains(new Point(Placed().X, Placed().Y)));
            outer.View.UsePartVersion(Project.FromJson(view.Board.Project.ToJson()));
            Assert.Equal(before.X + 1.5, Placed().X);
            Assert.True(PlacedJst().Contains(new Point(Placed().X, Placed().Y)));
            view.Undo();

            // A pin; one cannot go onto another.
            Drag(window, new Point(15, 0), new Point(16, 0));
            Assert.Equal(new GridPoint(16, 0), Info().Pins.First(pin => "SDA" == pin.Name).At);
            Drag(window, new Point(16, 0), new Point(14, 0));
            Assert.NotEqual(new GridPoint(14, 0), Info().Pins.First(pin => "SDA" == pin.Name).At);
            view.Undo();
            view.Undo();

            // The right side's handle, and then so far that the pins stop it.
            Drag(window, new Point(board.Outline.Right + 0.4, board.Outline.Center.Y), new Point(board.Outline.Right + 3.4, board.Outline.Center.Y));
            Assert.Equal((23, 9), board.Size);
            Drag(window, new Point(board.Outline.Right + 0.4, board.Outline.Center.Y), new Point(5, board.Outline.Center.Y));
            Assert.Equal((18, 9), board.Size);
            var width = Named<TextBox>(window, "BoardWidth");
            width.Focus();
            width.Text = "50.8 mm";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Gui.Settle();
            Assert.Equal(20, board.Size.Width, 0.001);
            Assert.Empty(PartPackages.Problems(view.Board.Project, view.Board.Library));

            // A part checked on the breadboard's settings shows up on the finished board, at once and selected.
            view.ShowingFinishedBoard = false;
            Gui.Settle();
            CheckBox Check(string id) => window.GetVisualDescendants().OfType<CheckBox>().First(box => ((string)box.Content!).StartsWith(id + " (", StringComparison.Ordinal));
            Check("sd").IsChecked = false;
            Gui.Settle();
            Assert.DoesNotContain("sd", Info().Panel!);
            Check("sd").IsChecked = true;
            Gui.Settle();
            Assert.True(view.ShowingFinishedBoard);
            Assert.Equal("sd", board.SelectedId);
            Assert.False(board.PlaceOf("sd").Intersects(board.PlaceOf("bootsel")));
            view.Board.Focus();
            board.Remove();
            Assert.DoesNotContain("sd", Info().Panel!);
        }
        finally
        {
            window.Close();
            Gui.Settle();
        }
    });

    [Fact(DisplayName = "App: a module with one row of pins becomes a board of its own size with the first change on the finished board, everything staying where it was drawn")]
    public void Module() => Gui.Run(window =>
    {
        var view = window.View;
        view.Show(Project.FromJson("""
            {
              "format": 1,
              "parts": [
                { "id": "sw", "type": "pushbutton", "x": 0, "y": 0 },
                { "id": "led", "type": "led", "x": 5, "y": 0, "legs": { "A": { "x": 5, "y": 0 }, "K": { "x": 6, "y": 0 } }, "params": { "color": "green" } }
              ],
              "wires": [],
              "package": { "type": "part-lamp-1", "title": "Lamp", "panel": ["sw", "led"],
                "pins": [{ "name": "A", "net": "led.A" }, { "name": "B", "net": "sw.1" }, { "name": "C", "net": "led.K" }, { "name": "D", "net": "sw.3" }] }
            }
            """), "lamp.ubpart", null);
        view.ShowingFinishedBoard = true;
        Gui.Settle();
        var board = view.FinishedBoard;
        Gui.Screenshot(window, "finished-module");
        var (button, light, outline) = (board.PlaceOf("sw"), board.PlaceOf("led"), board.Outline);
        Drag(window, light.Center, light.Center + new Vector(1, 0));
        Gui.Screenshot(window, "finished-module-changed");
        // Their middles: soldered to a board, they are drawn smaller.
        const double HalfStep = 0.2501;
        var (buttonNow, lightNow) = (board.PlaceOf("sw").Center, board.PlaceOf("led").Center);
        Assert.InRange(lightNow.X - light.Center.X - 1, -HalfStep, HalfStep);
        Assert.InRange(lightNow.Y - light.Center.Y, -HalfStep, HalfStep);
        Assert.InRange(buttonNow.X - button.Center.X, -HalfStep, HalfStep);
        Assert.InRange(buttonNow.Y - button.Center.Y, -HalfStep, HalfStep);
        Assert.True(1.1 > Math.Abs(outline.Width - board.Outline.Width) && 1.1 > Math.Abs(outline.Height - board.Outline.Height));
        Assert.Empty(PartPackages.Problems(view.Board.Project, view.Board.Library));
        view.NewProject();
        Assert.False(view.ShowingFinishedBoard);
    });

    [Theory(DisplayName = "App: a board's size typed in holes, inches, or millimeters")]
    [InlineData("20", 20.0)]
    [InlineData("2 in", 20.0)]
    [InlineData("0.9\"", 9.0)]
    [InlineData("25.4 mm", 10.0)]
    [InlineData("wide", null)]
    [InlineData("-3", null)]
    [InlineData("300", null)]
    public void Lengths(string text, double? holes) => Assert.Equal(holes, MainView.ParseLength(text));
}
