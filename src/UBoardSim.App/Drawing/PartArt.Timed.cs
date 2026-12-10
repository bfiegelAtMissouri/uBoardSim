// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using Avalonia;
using Avalonia.Media;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Modules;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.App.Drawing;

/// <summary>The parts with timed protocols: the ultrasonic and 1-Wire sensors, addressable LEDs, the TM1637 display,
/// the infrared receiver and remote, the servo, the stepper driver and motor, and the haptic motor driver.</summary>
public static partial class PartArt
{
    /// <summary>How far apart the LEDs of an addressable LED matrix are drawn.</summary>
    private const double PixelPitch = 2.0;

    private static int Setting(PartInstance? part, string name, int fallback, int maximum) =>
        null == part ? fallback : Math.Clamp((int)Parameter(part, name, fallback), 1, maximum);

    private static double RingRadius(PartInstance? part) => Math.Max(3, Setting(part, "pixels", 16, 256) * 0.36);

    /// <summary>The place of an infrared remote's button, in rows of three.</summary>
    public static Rect RemoteButton(int index) => new(0.4 + 2.6 * (index % 3), 1.6 + 1.8 * (index / 3), 2.2, 1.4);

    private static Rect? TimedBody(PartDefinition definition, PartInstance? part)
    {
        switch (definition.Type)
        {
            case "hc-sr04":
                return new Rect(new Point(-7.35, -7.9), new Point(10.35, 0.4));
            case "dht22":
                return new Rect(new Point(-1.0, -9.8), new Point(4.0, 0.4));
            case "ds18b20" or "ir-receiver":
                return new Rect(new Point(-0.6, -2.6), new Point(2.6, 0.4));
            case "neopixel":
                return new Rect(new Point(-0.4, -3.4), new Point(3.4, 0.4));
            case "led-ring":
            {
                double radius = RingRadius(part);
                return new Rect(new Point(1.5 - radius - 1.2, -2 * radius - 3.4), new Point(1.5 + radius + 1.2, 0.4));
            }
            case "neopixel-matrix":
                return new Rect(new Point(-0.6, -PixelPitch * Setting(part, "rows", 8, 32) - 1.2),
                    new Point(Math.Max(3.6, PixelPitch * Setting(part, "columns", 8, 32) - 0.6), 0.4));
            case "tm1637-7segment":
                return new Rect(new Point(-6.75, -9.4), new Point(9.75, 0.4));
            case "ir-remote":
                return new Rect(0, 0, 8.4, 2.0 + 1.8 * 7);
            case "servo":
                return new Rect(new Point(-0.6, -5.4), new Point(9.4, 0.4));
            case "a4988":
                return new Rect(new Point(-0.6, -0.6), new Point(7.6, 5.6));
            case "stepper-motor":
                return new Rect(new Point(-6.75, -16.9), new Point(9.75, 0.4));
            case "drv2605l":
                return new Rect(new Point(-0.6, -10.6), new Point(14.0, 0.4));
        }
        return null;
    }

    private static bool DrawTimed(DrawingContext context, PartInstance part, PartDefinition definition, RunState? run)
    {
        if (TimedBody(definition, part) is not { } body)
        {
            return false;
        }
        var board = body.Deflate(new Thickness(0, 0, 0, 0.4));
        switch (definition.Type)
        {
            case "hc-sr04":
                DrawLegs(context, definition);
                context.DrawRectangle(ModuleBlue, Outline, board, 0.2, 0.2);
                foreach (double x in new[] { -3.6, 6.6 })
                {
                    context.DrawEllipse(Brushes.Silver, Outline, new Point(x, -3.9), 3.3, 3.3);
                    context.DrawEllipse(Brushes.DimGray, null, new Point(x, -3.9), 2.2, 2.2);
                }
                PinNames(context, definition, Brushes.White);
                break;
            case "dht22":
                DrawLegs(context, definition);
                context.DrawRectangle(Brushes.WhiteSmoke, Outline, board, 0.2, 0.2);
                for (int row = 0; 4 > row; ++row)
                {
                    for (int column = 0; 3 > column; ++column)
                    {
                        context.DrawRectangle(Brushes.LightGray, null, new Rect(-0.2 + 1.5 * column, -8.8 + 1.4 * row, 1.0, 0.8));
                    }
                }
                Label(context, "DHT22", new Point(-0.6, -2.6), 0.55, Brushes.Black);
                PinNames(context, definition, Brushes.Black);
                break;
            case "ds18b20":
                DrawLegs(context, definition);
                context.DrawRectangle(Brushes.Black, null, new Rect(new Point(-0.6, -2.6), new Point(2.6, -0.4)), 1.0, 0.6);
                Label(context, "18B20", new Point(-0.2, -1.9), 0.45, Brushes.White);
                break;
            case "ir-receiver":
                DrawLegs(context, definition);
                context.DrawRectangle(Brushes.Black, null, new Rect(new Point(-0.6, -2.6), new Point(2.6, -0.4)), 0.3, 0.3);
                context.DrawEllipse(new SolidColorBrush(Color.FromRgb(0x30, 0x30, 0x30)), Outline, new Point(1, -1.5), 0.8, 0.8);
                break;
            case "neopixel":
            {
                DrawLegs(context, definition);
                context.DrawRectangle(Brushes.WhiteSmoke, Outline, board, 0.2, 0.2);
                DrawPixel(context, new Point(1.5, -1.6), 1.2, PixelColor(run, part, 0));
                break;
            }
            case "led-ring":
            {
                DrawLegs(context, definition);
                double radius = RingRadius(part);
                var center = new Point(1.5, -radius - 1.6);
                context.DrawEllipse(Brushes.Black, Outline, center, radius + 1.1, radius + 1.1);
                context.DrawEllipse(Brushes.White, null, center, radius - 1.1, radius - 1.1);
                int count = Setting(part, "pixels", 16, 256);
                for (int i = 0; count > i; ++i)
                {
                    double angle = 2 * Math.PI * i / count - Math.PI / 2;
                    DrawPixel(context, center + new Vector(radius * Math.Cos(angle), radius * Math.Sin(angle)), 0.7,
                        PixelColor(run, part, i));
                }
                break;
            }
            case "neopixel-matrix":
            {
                DrawLegs(context, definition);
                context.DrawRectangle(Brushes.Black, Outline, board, 0.2, 0.2);
                int rows = Setting(part, "rows", 8, 32), columns = Setting(part, "columns", 8, 32);
                for (int row = 0; rows > row; ++row)
                {
                    for (int column = 0; columns > column; ++column)
                    {
                        DrawPixel(context, new Point(0.4 + PixelPitch * column, board.Y + 1.0 + PixelPitch * row), 0.7,
                            PixelColor(run, part, row * columns + column));
                    }
                }
                break;
            }
            case "tm1637-7segment":
                DrawLegs(context, definition);
                context.DrawRectangle(ModuleBlue, Outline, board, 0.2, 0.2);
                DrawTm1637(context, run?.Part<Tm1637Display>(part.Id));
                PinNames(context, definition, Brushes.White);
                break;
            case "ir-remote":
            {
                context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x30, 0x30, 0x34)), Outline, body, 0.8, 0.8);
                var buttons = ModuleCatalog.RemoteButtons;
                for (int i = 0; buttons.Count > i; ++i)
                {
                    var key = RemoteButton(i);
                    bool held = 0.5 <= (run?.Controls(part.Id)?.Get(i) ?? 0);
                    context.DrawRectangle(held ? Brushes.Orange : 0 == i ? Brushes.IndianRed : Brushes.Silver, null,
                        key, 0.5, 0.5);
                    var text = new FormattedText(buttons[i].Label, CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight, Sans, 0.5, Brushes.Black);
                    context.DrawText(text, new Point(key.Center.X - text.Width / 2, key.Center.Y - text.Height / 2));
                }
                context.DrawEllipse(Brushes.DarkRed, null, new Point(4.2, 0.8), 0.4, 0.4);
                break;
            }
            case "servo":
            {
                DrawLegs(context, definition);
                context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x20, 0x50, 0xB0)), Outline, board, 0.2, 0.2);
                var hub = new Point(6.6, -2.5);
                double angle = (run?.Part<ServoMotor>(part.Id)?.Angle ?? 90) * Math.PI / 180;
                // 0° points right and 180° left, the horn turning over the top.
                var tip = hub + new Vector(3.2 * Math.Cos(angle), -3.2 * Math.Sin(angle));
                context.DrawLine(new Pen(Brushes.White, 0.9, lineCap: PenLineCap.Round), hub, tip);
                context.DrawEllipse(Brushes.White, Outline, hub, 1.0, 1.0);
                PinNames(context, definition, Brushes.White);
                break;
            }
            case "a4988":
                DrawLegs(context, definition);
                context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x30, 0x80, 0x30)), Outline, body, 0.2, 0.2);
                context.DrawRectangle(Brushes.Black, null, new Rect(2.4, 1.4, 2.2, 2.2), 0.1, 0.1);
                Label(context, "A4988", new Point(0.6, 3.8), 0.55, Brushes.White);
                Label(context, (run?.Part<StepperDriver>(part.Id)?.On ?? false) ? "ON" : "", new Point(5.4, 1.6), 0.5,
                    Brushes.Yellow);
                PinNames(context, definition, Brushes.White);
                break;
            case "stepper-motor":
            {
                DrawLegs(context, definition);
                context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x40, 0x40, 0x48)), Outline, board, 0.6, 0.6);
                var center = board.Center;
                context.DrawEllipse(Brushes.Silver, Outline, center, 4.4, 4.4);
                double angle = (run?.Part<StepperMotor>(part.Id)?.Angle ?? 0) * Math.PI / 180 - Math.PI / 2;
                context.DrawEllipse(Brushes.Gainsboro, Outline, center, 1.4, 1.4);
                context.DrawLine(new Pen(Brushes.Black, 0.35, lineCap: PenLineCap.Round), center,
                    center + new Vector(1.3 * Math.Cos(angle), 1.3 * Math.Sin(angle)));
                PinNames(context, definition, Brushes.White);
                break;
            }
            case "drv2605l":
                DrawHaptic(context, definition, run?.Part<HapticMotorDriver>(part.Id));
                break;
            default:
                return false;
        }
        return true;
    }

    private static readonly IBrush AdafruitPurple = new SolidColorBrush(Color.FromRgb(0x5C, 0x2D, 0x91));

    /// <summary>Adafruit's DRV2605L breakout: the purple board (25.8 mm by 17.8 mm) with a STEMMA QT connector on
    /// each side, the chip, and the coin motor on its leads from OUT- and OUT+, which shakes and rings while
    /// driven.</summary>
    private static void DrawHaptic(DrawingContext context, PartDefinition definition, HapticMotorDriver? driver)
    {
        DrawLegs(context, definition);
        context.DrawRectangle(AdafruitPurple, Outline, new Rect(new Point(-0.6, -10.2), new Point(6.6, 0)), 0.5, 0.5);
        foreach (double x in new[] { -0.7, 5.3 })
        {
            // A STEMMA QT (JST SH, 4 pins) connector on the board's edge.
            context.DrawRectangle(Brushes.WhiteSmoke, Outline, new Rect(x, -7.6, 1.4, 2.6), 0.1, 0.1);
            context.DrawRectangle(Brushes.DimGray, null, new Rect(x + 0.35, -7.2, 0.7, 1.8));
        }
        context.DrawRectangle(Brushes.Black, null, new Rect(2.2, -6.6, 1.6, 1.6), 0.1, 0.1);
        Label(context, "DRV2605L", new Point(0.9, -9.6), 0.5, Brushes.White);
        Label(context, "Haptic", new Point(1.6, -4.4), 0.45, Brushes.White);
        double level = driver?.DriveLevel ?? 0;
        var center = new Point(10.8, -6.0);
        if (0 < level)
        {
            // The motor shakes with its drive, and rings show how strongly.
            double phase = Environment.TickCount64 * 0.09;
            center += new Vector(0.3 * level * Math.Sin(phase), 0.3 * level * Math.Cos(1.7 * phase));
            var ring = new Pen(new SolidColorBrush(Color.FromArgb((byte)(80 + 175 * level), 0xFF, 0xA0, 0x20)), 0.15);
            context.DrawEllipse(null, ring, center, 2.7 + 0.5 * level, 2.7 + 0.5 * level);
            context.DrawEllipse(null, ring, center, 3.0 + level, 3.0 + level);
        }
        context.DrawLine(new Pen(Brushes.Black, 0.2, lineCap: PenLineCap.Round), new Point(5.0, -1.0),
            center + new Vector(-0.6, 2.2));
        context.DrawLine(new Pen(Brushes.Red, 0.2, lineCap: PenLineCap.Round), new Point(6.0, -1.0),
            center + new Vector(0.6, 2.2));
        context.DrawEllipse(Brushes.Silver, Outline, center, 2.4, 2.4);
        context.DrawEllipse(Brushes.Gainsboro, null, center, 1.6, 1.6);
        Label(context, driver?.Chip.Lra ?? false ? "LRA" : "ERM", center + new Vector(-0.7, -0.35), 0.45,
            Brushes.Black);
        PinNames(context, definition, Brushes.White);
    }

    private static Color? PixelColor(RunState? run, PartInstance part, int index)
    {
        var chain = run?.Part<NeoPixelChain>(part.Id);
        if (null == chain || index >= chain.Count)
        {
            return null;
        }
        int color = chain.Color(index);
        return 0 == color ? null : Color.FromRgb((byte)(color >> 16), (byte)(color >> 8), (byte)color);
    }

    /// <summary>An addressable LED: dark, or its color with a glow brighter colors make larger.</summary>
    private static void DrawPixel(DrawingContext context, Point center, double size, Color? color)
    {
        context.DrawRectangle(Brushes.WhiteSmoke, Outline, new Rect(center.X - size, center.Y - size, 2 * size, 2 * size),
            0.1, 0.1);
        if (null == color)
        {
            context.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xD8, 0xD8, 0xD8)), null, center, size * 0.6, size * 0.6);
            return;
        }
        var shown = color.Value;
        // Low values still show: the drawing scales the color up to full brightness and shows the level by size.
        int peak = Math.Max(shown.R, Math.Max(shown.G, shown.B));
        var full = Color.FromRgb((byte)(shown.R * 255 / peak), (byte)(shown.G * 255 / peak), (byte)(shown.B * 255 / peak));
        double glow = size * (0.7 + 0.6 * peak / 255.0);
        context.DrawEllipse(new SolidColorBrush(full, 0.35), null, center, glow, glow);
        context.DrawEllipse(new SolidColorBrush(full), null, center, size * 0.6, size * 0.6);
    }

    /// <summary>The TM1637 module's four digits and colon.</summary>
    private static void DrawTm1637(DrawingContext context, Tm1637Display? display)
    {
        context.DrawRectangle(Brushes.Black, null, new Rect(new Point(-5.8, -8.6), new Point(8.8, -2.2)), 0.2, 0.2);
        var lit = Brushes.Red;
        var dark = new SolidColorBrush(Color.FromRgb(0x40, 0x10, 0x10));
        for (int digit = 0; 4 > digit; ++digit)
        {
            byte segments = display is { On: true } ? display.Digit(digit) : (byte)0;
            double left = -5.0 + 3.4 * digit + (1 < digit ? 0.8 : 0);
            // Segments A to G as bars in a 2 x 4 cell.
            (double X, double Y, double W, double H)[] bars =
            [
                (0.3, 0, 1.6, 0.3), (2.0, 0.3, 0.3, 1.6), (2.0, 2.3, 0.3, 1.6), (0.3, 3.9, 1.6, 0.3),
                (0, 2.3, 0.3, 1.6), (0, 0.3, 0.3, 1.6), (0.3, 1.95, 1.6, 0.3),
            ];
            for (int segment = 0; 7 > segment; ++segment)
            {
                var (x, y, w, h) = bars[segment];
                context.DrawRectangle(0 != (segments >> segment & 1) ? lit : dark, null,
                    new Rect(left + x, -7.7 + y, w, h));
            }
        }
        bool colon = display is { On: true } && 0 != (display.Digit(1) & 0x80);
        foreach (double y in new[] { -6.6, -4.6 })
        {
            context.DrawEllipse(colon ? lit : dark, null, new Point(1.8, y), 0.25, 0.25);
        }
    }
}
