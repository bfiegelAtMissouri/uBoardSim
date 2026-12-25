// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia.Controls;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.App.Tests;

/// <summary>A bare RP2040 in the app: the example design around it, and its properties.</summary>
public class VirtualDipViewTests
{
    [Fact(DisplayName = "RP2040 example: every leg is in a hole, and the chip's properties say that it is a virtual DIP")]
    public void Example() => Gui.Run(window =>
    {
        window.Width = 2400;
        window.Height = 1300;
        var view = window.View;
        view.OpenExample("rp2040-chip");
        Gui.Settle();
        Assert.Empty(view.Board.Nets!.UnconnectedLegs);
        var nets = view.Board.Nets;
        Assert.True(nets.Connected(new PinRef("u1", "QSPI_SS"), new PinRef("flash", "/CS")));
        Assert.False(nets.Connected(new PinRef("u1", "IOVDD"), new PinRef("u1", "GND")));
        view.Board.Select(view.Board.Project.Part("u1"));
        Gui.Settle();
        var texts = view.FindControl<Panel>("PropertiesPanel")!.Children.OfType<TextBlock>().Select(text => text.Text ?? "").ToList();
        Assert.Contains(texts, text => text.Contains("A virtual DIP", StringComparison.Ordinal));
        view.Board.FitToView();
        Gui.Screenshot(window, "rp2040-chip");
    });
}
