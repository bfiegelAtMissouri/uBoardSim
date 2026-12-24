// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia;
using Avalonia.Media;
using UBoardSim.Circuit;
using UBoardSim.Esp32.Boards;

namespace UBoardSim.App.Drawing;

/// <summary>
/// The Arduino Nano ESP32, seen from above with the USB connector at the left: the board, its power LED, LED_BUILTIN and
/// RGB LED, and the RESET button, which a click on a running board presses. Positions are from the drawing on Arduino's
/// pinout, in the part's own coordinates (D12 at the origin, D13 at y = 6).
/// </summary>
public static partial class PartArt
{
    /// <summary>The board, 43.18 by 17.78 mm.</summary>
    private static readonly Rect NanoEsp32Body = new(new Point(-1.5, -0.5), new Point(15.5, 6.5));

    /// <summary>The RESET button.</summary>
    public static readonly Rect NanoEsp32Reset = new(2.15, 2.25, 1.1, 1.5);

    private static readonly IBrush NanoEsp32Brush = new SolidColorBrush(Color.FromRgb(0x00, 0x5C, 0x5F));

    private static void DrawNanoEsp32(DrawingContext context, PartInstance part, PartDefinition definition, RunState? run)
    {
        var board = run?.Part<ArduinoNanoEsp32>(part.Id);
        context.DrawRectangle(NanoEsp32Brush, Outline, NanoEsp32Body, 0.15, 0.15);
        context.DrawRectangle(Brushes.Silver, Outline, new Rect(-2.0, 1.2, 2.6, 3.5), 0.3, 0.3);
        // The flash chip, and the radio module with its antenna.
        context.DrawRectangle(ChipBrush, null, new Rect(4.5, 1.6, 2.0, 2.4), 0.1, 0.1);
        context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x5A, 0x8A, 0x2A)), null, new Rect(13.9, 1.4, 1.6, 3.2));
        context.DrawRectangle(Brushes.Silver, Outline, new Rect(9.9, 1.4, 4.0, 3.2), 0.1, 0.1);
        Label(context, "ESP32-S3", new Point(10.3, 2.7), 0.55, Brushes.DimGray);
        Label(context, "Nano ESP32", new Point(6.8, 2.0), 0.45, Brushes.White);
        // LED_BUILTIN is amber and the power LED green.
        double builtin = board?.BuiltinLed ?? 0;
        Led(context, new Point(-1.05, 5.3), Color.FromRgb((byte)(0x60 + 0x9F * builtin), (byte)(0x48 + 0x68 * builtin), 0x10), 0.5 <= builtin);
        Led(context, new Point(-1.05, 0.7), null == board ? Color.FromRgb(0x18, 0x50, 0x20) : Color.FromRgb(0x30, 0xE0, 0x50), null != board);
        var (red, green, blue) = board?.RgbLed ?? default;
        static byte Shade(double brightness) => (byte)(0x40 + 0xBF * brightness);
        Led(context, new Point(2.7, 1.6), Color.FromRgb(Shade(red), Shade(green), Shade(blue)), 0.5 <= Math.Max(red, Math.Max(green, blue)));
        DrawButton(context, NanoEsp32Reset, true == run?.Simulation.ResetHeld(part.Id));
        Label(context, "RST", NanoEsp32Reset.TopRight + new Vector(0.1, 0.5), 0.35, Brushes.White);
        foreach (var pin in definition.Pins)
        {
            context.DrawEllipse(Brushes.Goldenrod, null, new Point(pin.X, pin.Y), 0.32, 0.32);
            context.DrawEllipse(NanoEsp32Brush, null, new Point(pin.X, pin.Y), 0.14, 0.14);
            bool lower = 0 < pin.Y;
            Vertical(context, "GND2" == pin.Name ? "GND" : pin.Name, new Point(pin.X - 0.2, lower ? pin.Y - 0.5 : pin.Y + 0.5), 0.36, !lower);
        }
    }
}
