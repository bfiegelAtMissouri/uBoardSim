// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia;
using Avalonia.Media;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Esp32.Boards;

namespace UBoardSim.App.Drawing;

/// <summary>
/// The Feather ESP32-S3 TFT and Reverse TFT, seen from the display's side with the USB connector at the left: the
/// board, its TFT showing the running program's picture, the NeoPixel and red LED, and the buttons, which a click on a
/// running board presses. Positions are from Adafruit's board files, in the part's own coordinates (the long header's
/// legs at y = 0 from x = 0, RST, to x = 15, DB).
/// </summary>
public static partial class PartArt
{
    /// <summary>The Feather's board, 2.0 by 0.9 in.</summary>
    private static readonly Rect FeatherBody = new(new Point(-2.5, -0.5), new Point(17.5, 8.5));

    /// <summary>Where the TFT's 240 x 135 glass is.</summary>
    public static readonly Rect FeatherGlass = new(new Point(4.2, 1.1), new Point(15.2, 7.3));

    private static readonly IBrush FeatherBrush = new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x28));

    /// <summary>The USB connector at the left edge.</summary>
    public static readonly Rect FeatherUsb = new(-2.9, 2.8, 2.0, 2.4);

    /// <summary>The Reset button.</summary>
    public static Rect FeatherReset(string type) => EspParts.FeatherS3ReverseTft == type
        ? new Rect(1.2, 6.9, 1.5, 1.0)
        : new Rect(0.5, 1.5, 1.1, 0.9);

    /// <summary>Where each of the board's other buttons is (the TFT's BOOT; the Reverse TFT's D0, D1, and D2).</summary>
    public static Rect FeatherButton(string type, int index) => EspParts.FeatherS3ReverseTft == type
        ? new Rect(-0.1, 0.8 + 2.75 * index, 1.5, 1.0)
        : new Rect(2.35, 1.5, 1.1, 0.9);

    /// <summary>The part's sockets for cables, which look like STEMMA QT's: black, with four contacts.</summary>
    public static void DrawSockets(DrawingContext context, PartDefinition definition)
    {
        foreach (var socket in definition.Sockets)
        {
            if (CableSocket.IsBattery(socket.Name))
            {
                context.DrawRectangle(Brushes.Ivory, Outline, new Rect(socket.X - 0.9, socket.Y - 0.85, 1.8, 1.7), 0.1, 0.1);
                context.DrawRectangle(Brushes.Firebrick, null, new Rect(socket.X - 0.55, socket.Y - 0.5, 0.3, 1.0));
                context.DrawRectangle(Brushes.Black, null, new Rect(socket.X + 0.25, socket.Y - 0.5, 0.3, 1.0));
                continue;
            }
            context.DrawRectangle(Brushes.Black, new Pen(Brushes.LightGray, 0.06), new Rect(socket.X - 0.35, socket.Y - 0.85, 0.7, 1.7), 0.1, 0.1);
            for (int i = 0; socket.Conductors.Count > i; ++i)
            {
                context.DrawRectangle(Brushes.Goldenrod, null, new Rect(socket.X - 0.2, socket.Y - 0.66 + 0.4 * i, 0.4, 0.12));
            }
        }
    }

    private static void DrawFeather(DrawingContext context, PartInstance part, PartDefinition definition, RunState? run)
    {
        var layout = EspParts.FeatherLayout(definition.Type)!;
        var session = run?.Part<FeatherSession>(part.Id);
        context.DrawRectangle(FeatherBrush, Outline, FeatherBody, 0.5, 0.5);
        context.DrawRectangle(Brushes.Silver, Outline, FeatherUsb, 0.3, 0.3);
        if (null != run && run.Simulation.BoardCables.TryGetValue(part.Id, out var cable) ? cable.PluggedIn : 0.5 <= Parameter(part, CircuitSimulation.PluggedInParam, 1))
        {
            context.DrawRectangle(ModuleBlack, Outline, new Rect(-4.6, 3.1, 2.3, 1.8), 0.2, 0.2);
            Label(context, "USB", new Point(-4.3, 3.65), 0.6, Brushes.White);
        }
        bool powered = null == run || run.Simulation.HasPower(part.Id);
        // The TFT: its picture while running, else a dark glass.
        context.DrawRectangle(Brushes.Black, null, FeatherGlass.Inflate(0.25), 0.15, 0.15);
        if (powered && run?.ScreenImage(part.Id) is { } image)
        {
            context.DrawImage(image, new Rect(image.Size), FeatherGlass);
        }
        else
        {
            context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x10, 0x14, 0x18)), null, FeatherGlass);
        }
        // The NeoPixel and the red LED on GPIO13.
        int pixel = powered ? session?.Board.NeoPixel ?? 0 : 0;
        var pixelColor = 0 == pixel ? Color.FromRgb(0xE8, 0xE8, 0xE0)
            : Color.FromRgb((byte)Math.Min(255, 64 + (pixel >> 16 & 0xFF)), (byte)Math.Min(255, 64 + (pixel >> 8 & 0xFF)),
                (byte)Math.Min(255, 64 + (pixel & 0xFF)));
        var pixelAt = EspParts.FeatherS3ReverseTft == definition.Type ? new Point(16.3, 2.8) : new Point(-0.5, 6.4);
        context.DrawRectangle(new SolidColorBrush(pixelColor), Outline, new Rect(pixelAt.X - 0.35, pixelAt.Y - 0.35, 0.7, 0.7));
        double red = session?.Board.DutyCycle(FeatherEsp32S3Tft.RedLed) ?? 0;
        var ledAt = EspParts.FeatherS3ReverseTft == definition.Type ? new Point(-1.9, 6.4) : new Point(-1.9, 6.35);
        Led(context, ledAt, Color.FromRgb((byte)(0x60 + 0x9F * red), 0x18, 0x18), 0.5 <= red);
        // The buttons.
        DrawButton(context, FeatherReset(definition.Type), true == run?.Simulation.ResetHeld(part.Id));
        Label(context, "RST", FeatherReset(definition.Type).BottomLeft + new Vector(0, 0.05), 0.35, Brushes.White);
        for (int index = 0; layout.Buttons.Count > index; ++index)
        {
            var place = FeatherButton(definition.Type, index);
            DrawButton(context, place, true == session?.Board.IsPressed(layout.Buttons[index]));
            Label(context, layout.Buttons[index].Label, place.TopRight + new Vector(0.1, 0.15), 0.35, Brushes.White);
        }
        Label(context, EspParts.FeatherS3ReverseTft == definition.Type ? "Feather S3 Reverse TFT" : "Feather S3 TFT",
            new Point(4.2, 7.45), 0.4, Brushes.LightGray);
        foreach (var pin in definition.Pins)
        {
            context.DrawEllipse(Brushes.Goldenrod, null, new Point(pin.X, pin.Y), 0.32, 0.32);
            context.DrawEllipse(FeatherBrush, null, new Point(pin.X, pin.Y), 0.14, 0.14);
            string name = "3V_2" == pin.Name ? "3V" : pin.Name;
            // The names outside the board, clear of the display.
            bool lower = 0 < pin.Y;
            Vertical(context, name, new Point(pin.X - 0.2, lower ? pin.Y + 0.7 : pin.Y - 0.7), 0.42, lower, Brushes.Black);
        }
    }
}
