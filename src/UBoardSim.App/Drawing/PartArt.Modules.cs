// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Modules;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Components;

namespace UBoardSim.App.Drawing;

/// <summary>The modules of <see cref="ModuleCatalog"/>: a board or package above a row of header pins (or a DIP), with
/// what the module shows (a lever, a knob, a lit LED) drawn from its settings or, while running, its state.</summary>
public static partial class PartArt
{
    private static readonly IBrush ModuleBlue = new SolidColorBrush(Color.FromRgb(0x1E, 0x4F, 0xA8));
    private static readonly IBrush ModuleGreen = new SolidColorBrush(Color.FromRgb(0x2A, 0x7A, 0x3A));
    private static readonly IBrush ModuleBlack = new SolidColorBrush(Color.FromRgb(0x24, 0x24, 0x24));
    private static readonly IBrush LogicWhite = new SolidColorBrush(Color.FromRgb(0xF4, 0xF4, 0xF0));

    /// <summary>A module's outline in its own coordinates, or null for a part that is not a module.</summary>
    private static Rect? ModuleBody(PartDefinition definition, PartInstance? part)
    {
        if (!ModuleCatalog.IsModule(definition.Type))
        {
            return null;
        }
        if ("text" == definition.Type)
        {
            var text = TextLabel(part);
            return new Rect(-0.2, -0.2, text.Width + 0.4, text.Height + 0.4);
        }
        int count = definition.Pins.Count;
        return definition.Type switch
        {
            "slide-switch" => new Rect(new Point(-0.8, -2.4), new Point(2.8, 0.4)),
            CircuitSimulation.QspiFlashChip or CircuitSimulation.Ap2112 or CircuitSimulation.Mcp73831 or CircuitSimulation.Lsm6dsr => DipBody(definition),
            CircuitSimulation.UsbConnector => new Rect(new Point(-0.6, -4.4), new Point(3.6, 0.4)),
            CircuitSimulation.LithiumBattery => new Rect(new Point(-3.5, -6.4), new Point(5, 0.4)),
            CircuitSimulation.JstConnector => new Rect(new Point(-1.1, -3.2), new Point(1.7, 0.4)),
            CircuitSimulation.Crystal => new Rect(new Point(-1.25, -1.9), new Point(3.25, 0.4)),
            "dip-switch-8" => new Rect(new Point(-0.45, 0.45), new Point(7.45, 2.55)),
            "led-bar-graph" => new Rect(new Point(-0.45, 0.45), new Point(9.45, 2.55)),
            "ov5640" => new Rect(new Point(-0.45, -5.4), new Point(8.45, 3.4)),
            "slide-potentiometer" => new Rect(new Point(-3.5, -3.2), new Point(5.5, 0.4)),
            "analog-joystick" => new Rect(new Point(-0.8, -6.4), new Point(4.8, 0.4)),
            "pir-motion-sensor" => new Rect(new Point(-1.6, -5.2), new Point(3.6, 0.4)),
            "rotary-encoder" => new Rect(new Point(-0.6, -5.6), new Point(4.6, 0.4)),
            "rgb-led" => new Rect(new Point(-0.4, -3.0), new Point(3.4, 0.4)),
            "buzzer" => new Rect(new Point(-1.2, -3.2), new Point(2.2, 0.4)),
            "speaker" => new Rect(new Point(-3.5, -8.4), new Point(4.5, 0.4)),
            "relay-module" => new Rect(new Point(-0.6, -6.4), new Point(5.6, 0.4)),
            "relay-dpdt" => new Rect(new Point(-0.6, -3.2), new Point(7.6, 0.4)),
            "clock-generator" => new Rect(new Point(-0.6, -2.8), new Point(3.6, 0.4)),
            _ when "Logic" == definition.Category => new Rect(new Point(-0.6, -3.0), new Point(count - 0.4, 0.4)),
            "lcd1602" or "lcd1602-i2c" => LcdBoard(false),
            "lcd2004" or "lcd2004-i2c" => LcdBoard(true),
            "ssd1306" => new Rect(new Point(-3.3, -10.2), new Point(6.3, 0.4)),
            "sh1107" => new Rect(new Point(-5.9, -15.4), new Point(9.0, 0.4)),
            "max7219-matrix" => new Rect(new Point(-0.6, -13.0),
                new Point(Math.Max(4.6, MatrixPitch * Chain(part) - 0.6), 0.4)),
            "nokia5110" => new Rect(new Point(-4.5, -17.0), new Point(11.5, 0.4)),
            "ili9341" or "ili9341-cap-touch" => new Rect(new Point(-5.5, -33.5), new Point(14.2, 0.4)),
            "epaper-29" => new Rect(new Point(-4.0, -34.8), new Point(11.0, 0.4)),
            "rfid-rc522" => new Rect(new Point(-4.4, -23.0), new Point(11.4, 0.4)),
            StemmaBreakout.Type => new Rect(new Point(-2, -4), new Point(5, 0.8)),
            _ when TimedBody(definition, part) is { } timed => timed,
            _ when 0 < definition.Sockets.Count => new Rect(new Point(-1.7, -4.8), new Point(count + 0.7, 0.4)),
            _ => new Rect(new Point(-0.6, -4.8), new Point(Math.Max(3, count) - 0.4, 0.4)),
        };
    }

    private static FormattedText TextLabel(PartInstance? part) => new(
        null == part ? "Text" : Text(part, "text", "Text"), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
        Sans, null == part ? 1 : Math.Clamp(Parameter(part, "size", 1), 0.3, 10), Brushes.Black);

    /// <summary>A control's value: from the running part, else the part's setting, else its default (a momentary
    /// control is released while not running).</summary>
    public static double ControlValue(PartInstance part, ModuleSpec spec, int index, RunState? run)
    {
        if (run?.Controls(part.Id) is { } controls)
        {
            return controls.Get(index);
        }
        var control = spec.Controls[index];
        return ControlKind.Momentary == control.Kind ? 0 : Parameter(part, control.Param, control.Default);
    }

    private static void DrawModule(DrawingContext context, PartInstance part, ModuleSpec spec, RunState? run)
    {
        var definition = spec.Definition;
        var body = Body(definition, part);
        double Value(int index) => ControlValue(part, spec, index, run);
        switch (definition.Type)
        {
            case "text":
                context.DrawText(TextLabel(part), new Point(0, 0));
                return;
            case "lcd1602" or "lcd2004" or "lcd1602-i2c" or "lcd2004-i2c":
                DrawLcd(context, part, definition, run);
                return;
            case "ssd1306" or "sh1107":
                DrawOled(context, part, definition, run);
                return;
            case "max7219-matrix":
                DrawMatrix(context, part, definition, run);
                return;
            case "nokia5110":
                DrawNokia(context, part, definition, run);
                return;
            case "ili9341" or "ili9341-cap-touch":
                DrawTft(context, part, definition, run);
                return;
            case "epaper-29":
                DrawEpaper(context, part, definition, run);
                return;
            case "rfid-rc522":
                DrawRfid(context, part, spec, definition, run);
                return;
            case var _ when DrawTimed(context, part, definition, run):
                return;
            case CircuitSimulation.QspiFlashChip:
                DrawDip(context, definition, $"W25Q {Parameter(part, CircuitSimulation.FlashMegabytesParam, 4):0} MB");
                return;
            case CircuitSimulation.Ap2112 or CircuitSimulation.Mcp73831 or CircuitSimulation.Lsm6dsr:
                DrawDip(context, definition, definition.Marking!);
                return;
            case CircuitSimulation.UsbConnector:
                DrawLegs(context, definition);
                context.DrawRectangle(ModuleBlue, Outline, new Rect(new Point(-0.6, -3.6), new Point(3.6, 0)), 0.2, 0.2);
                PinNames(context, definition, Brushes.White);
                context.DrawRectangle(Brushes.Silver, Outline, new Rect(new Point(0, -4.1), new Point(3, -1.9)), 0.3, 0.3);
                // The 5.1 kΩ resistors that a USB-C socket needs from CC1 and CC2 to ground, which breakout boards have on them.
                foreach (double x in new[] { 0.4, 2.1 })
                {
                    context.DrawRectangle(Brushes.Silver, null, new Rect(x, -1.72, 0.5, 0.35));
                    context.DrawRectangle(Brushes.Black, null, new Rect(x + 0.1, -1.72, 0.3, 0.35));
                }
                Label(context, "CC1", new Point(-0.5, -1.82), 0.42, Brushes.White);
                Label(context, "5.1k", new Point(1.05, -1.82), 0.42, Brushes.White);
                Label(context, "CC2", new Point(2.68, -1.82), 0.42, Brushes.White);
                if (0.5 <= Value(0))
                {
                    // The cable's plug, in the socket.
                    context.DrawRectangle(ModuleBlack, Outline, new Rect(new Point(0.3, -4.4), new Point(2.7, -2.6)), 0.2, 0.2);
                    Label(context, "USB", new Point(0.75, -3.9), 0.65, Brushes.White);
                }
                return;
            case CircuitSimulation.JstConnector:
                DrawLegs(context, definition);
                context.DrawRectangle(ModuleBlue, Outline, body.Deflate(new Thickness(0, 0, 0, 0.4)), 0.2, 0.2);
                PinNames(context, definition, Brushes.White);
                return;
            case CircuitSimulation.LithiumBattery:
                DrawLegs(context, definition);
                context.DrawLine(new Pen(Brushes.Firebrick, 0.25), new Point(0, -1.6), new Point(0, 0));
                context.DrawLine(new Pen(Brushes.Black, 0.25), new Point(1, -1.6), new Point(1, 0));
                context.DrawRectangle(Brushes.Silver, Outline, new Rect(new Point(-3.4, -6.3), new Point(4.4, -1.5)), 0.4, 0.4);
                Label(context, "LiPo 3.7 V", new Point(-2.6, -5.6), 0.8, Brushes.Black);
                Label(context, $"{Value(0):0} % charged", new Point(-2.6, -4.2), 0.6, Brushes.Black);
                Label(context, "+", new Point(-0.25, -2.5), 0.7, Brushes.Firebrick);
                Label(context, "-", new Point(0.85, -2.5), 0.7, Brushes.Black);
                return;
            case CircuitSimulation.Crystal:
                DrawLegs(context, definition);
                context.DrawRectangle(Brushes.Silver, Outline, new Rect(new Point(-1.2, -1.8), new Point(3.2, -0.3)), 0.7, 0.7);
                Label(context, FormatHertz(Parameter(part, CircuitSimulation.CrystalHertzParam, 12e6)), new Point(-0.4, -1.35), 0.55, Brushes.Black);
                return;
            case StemmaBreakout.Type:
                context.DrawRectangle(ModuleBlack, Outline, body.Deflate(new Thickness(0, 0, 0, 0.4)), 0.8, 0.8);
                foreach (double hole in new[] { -1.2, 4.2 }) context.DrawEllipse(Brushes.White, new Pen(Brushes.Goldenrod, 0.15), new Point(hole, -3.2), 0.4, 0.4);
                DrawLegs(context, definition);
                Label(context, "STEMMA QT", new Point(0.6, -1.9), 0.45, Brushes.White);
                bool lit = run?.Part<StemmaBreakout>(part.Id)?.Lit ?? false;
                Led(context, new Point(-1.2, -1.5), lit ? Colors.Lime : Color.FromRgb(0x20, 0x50, 0x20), lit);
                PinNames(context, definition, Brushes.White);
                return;
            case "slide-switch":
            {
                DrawLegs(context, definition);
                context.DrawRectangle(ModuleBlack, Outline, new Rect(new Point(-0.8, -2.2), new Point(2.8, -0.4)), 0.1,
                    0.1);
                context.DrawRectangle(Brushes.DimGray, null, new Rect(new Point(-0.2, -1.6), new Point(2.2, -1.0)));
                double lever = 0.5 <= Value(0) ? 1.4 : 0;
                context.DrawRectangle(Brushes.Silver, Outline, new Rect(lever - 0.1, -1.9, 0.8, 1.2), 0.1, 0.1);
                return;
            }
            case "dip-switch-8":
            {
                DrawLegs(context, definition);
                context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xC0, 0x20, 0x20)), null, body, 0.1, 0.1);
                Label(context, "ON", new Point(-0.35, 0.5), 0.35, Brushes.White);
                for (int i = 0; 8 > i; ++i)
                {
                    context.DrawRectangle(Brushes.Black, null, new Rect(i - 0.25, 0.9, 0.5, 1.4));
                    bool on = 0.5 <= Value(i);
                    // The switch's knob sits by the ON edge (the upper row) while on.
                    context.DrawRectangle(Brushes.White, null, new Rect(i - 0.2, on ? 0.95 : 1.65, 0.4, 0.6));
                    Label(context, (i + 1).ToString(CultureInfo.InvariantCulture), new Point(i - 0.12, 2.0), 0.3,
                        Brushes.White);
                }
                return;
            }
            case "led-bar-graph":
            {
                DrawLegs(context, definition);
                context.DrawRectangle(ModuleBlack, null, body, 0.1, 0.1);
                var bars = run?.Part<BarGraphState>(part.Id);
                var color = LedColor(part);
                for (int i = 0; 10 > i; ++i)
                {
                    bool on = null != bars && bars.IsOn(i);
                    var dim = Color.FromRgb((byte)(color.R / 4 + 30), (byte)(color.G / 4 + 30), (byte)(color.B / 4 + 30));
                    context.DrawRectangle(new SolidColorBrush(on ? color : dim), null, new Rect(i - 0.3, 0.8, 0.6, 1.4));
                }
                return;
            }
            case "slide-potentiometer":
            {
                DrawLegs(context, definition);
                context.DrawRectangle(ModuleBlack, Outline, body.Deflate(new Thickness(0, 0, 0, 0.4)), 0.2, 0.2);
                context.DrawRectangle(Brushes.DimGray, null, new Rect(new Point(-2.8, -1.8), new Point(4.8, -1.4)));
                double x = -2.8 + 7.6 * Value(0);
                context.DrawRectangle(Brushes.WhiteSmoke, Outline, new Rect(x - 0.4, -2.6, 0.8, 2.0), 0.1, 0.1);
                PinNames(context, definition, Brushes.White);
                return;
            }
            case "analog-joystick":
            {
                DrawLegs(context, definition);
                context.DrawRectangle(ModuleBlack, Outline, body.Deflate(new Thickness(0, 0, 0, 0.4)), 0.3, 0.3);
                var center = new Point(2, -3.6);
                context.DrawEllipse(Brushes.DimGray, null, center, 2.2, 2.2);
                double horz = Value(0), vert = Value(1);
                bool pressed = 0.5 <= Value(2);
                var stick = new Point(center.X + 1.4 * (horz - 0.5) * 2, center.Y - 1.4 * (vert - 0.5) * 2);
                if (pressed)
                {
                    DrawPressed(context, stick, 1.0);
                }
                else
                {
                    context.DrawEllipse(Brushes.Silver, Outline, stick, 1.1, 1.1);
                }
                PinNames(context, definition, Brushes.White);
                return;
            }
            case "photoresistor-sensor" or "ntc-temperature-sensor" or "gas-sensor":
            {
                DrawLegs(context, definition);
                context.DrawRectangle(ModuleBlue, Outline, body.Deflate(new Thickness(0, 0, 0, 0.4)), 0.2, 0.2);
                var center = new Point(body.Center.X, -3.1);
                switch (definition.Type)
                {
                    case "photoresistor-sensor":
                        context.DrawEllipse(Brushes.Wheat, Outline, center, 1.1, 1.1);
                        context.DrawLine(new Pen(Brushes.IndianRed, 0.15), center + new Vector(-0.7, -0.3),
                            center + new Vector(0.7, 0.3));
                        break;
                    case "ntc-temperature-sensor":
                        context.DrawEllipse(Brushes.Black, null, center, 0.6, 0.6);
                        break;
                    default:
                        context.DrawEllipse(Brushes.Silver, Outline, center, 1.4, 1.4);
                        context.DrawEllipse(Brushes.Gray, null, center, 0.9, 0.9);
                        break;
                }
                Label(context, ReadingText(spec, Value(0)), new Point(body.X + 0.2, -4.75), 0.5, Brushes.White);
                PinNames(context, definition, Brushes.White);
                return;
            }
            case "pir-motion-sensor":
            {
                DrawLegs(context, definition);
                context.DrawRectangle(ModuleGreen, Outline, body.Deflate(new Thickness(0, 0, 0, 0.4)), 0.2, 0.2);
                bool active = run?.Part<MotionSensor>(part.Id)?.Out ?? false;
                context.DrawEllipse(active ? Brushes.LightYellow : Brushes.WhiteSmoke, Outline, new Point(1, -2.8),
                    2.0, 2.0);
                if (active)
                {
                    context.DrawEllipse(Brushes.Orange, null, new Point(1, -2.8), 0.4, 0.4);
                }
                PinNames(context, definition, Brushes.White);
                return;
            }
            case "rotary-encoder":
            {
                DrawLegs(context, definition);
                context.DrawRectangle(ModuleBlue, Outline, body.Deflate(new Thickness(0, 0, 0, 0.4)), 0.2, 0.2);
                var center = new Point(2, -3.2);
                var encoder = run?.Part<RotaryEncoder>(part.Id);
                bool pressed = encoder?.Pressed ?? false;
                if (pressed)
                {
                    DrawPressed(context, center, 1.6);
                }
                else
                {
                    context.DrawEllipse(Brushes.Black, Outline, center, 1.8, 1.8);
                }
                // The knob's mark turns 18° a detent (20 detents a turn).
                double angle = (encoder?.Position ?? 0) * Math.PI / 10 - Math.PI / 2;
                context.DrawLine(new Pen(Brushes.White, 0.2, lineCap: PenLineCap.Round), center,
                    center + new Vector(1.4 * Math.Cos(angle), 1.4 * Math.Sin(angle)));
                PinNames(context, definition, Brushes.White);
                return;
            }
            case "rgb-led":
            {
                DrawLegs(context, definition);
                var led = run?.Part<RgbLedState>(part.Id);
                var center = new Point(1.5, -1.6);
                if (null != led)
                {
                    // Each color's brightness rises with its current, full at 10 mA.
                    var (red, green, blue) = led.Milliamps;
                    byte Level(double milliamps) => (byte)Math.Clamp(255 * milliamps / 10, 0, 255);
                    var mixed = Color.FromRgb(Level(red), Level(green), Level(blue));
                    if (0 < mixed.R + mixed.G + mixed.B)
                    {
                        context.DrawEllipse(new SolidColorBrush(mixed, 0.4), null, center, 2.0, 2.0);
                        context.DrawEllipse(new SolidColorBrush(mixed), Outline, center, 1.2, 1.2);
                        return;
                    }
                }
                context.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xE8, 0xE8, 0xE8), 0.9), Outline, center, 1.2, 1.2);
                return;
            }
            case "buzzer":
            {
                DrawLegs(context, definition);
                context.DrawEllipse(ModuleBlack, Outline, new Point(0.5, -1.4), 1.6, 1.6);
                context.DrawEllipse(Brushes.DimGray, null, new Point(0.5, -1.4), 0.3, 0.3);
                Label(context, "+", new Point(1.1, -0.85), 0.5, Brushes.White);
                double frequency = run?.Part<BuzzerState>(part.Id)?.Frequency ?? 0;
                if (0 < frequency)
                {
                    Label(context, $"{frequency:0} Hz", new Point(-1.2, -4.4), 0.7, Brushes.DarkOrange);
                }
                return;
            }
            case "speaker":
            {
                DrawLegs(context, definition);
                var center = new Point(0.5, -4.4);
                context.DrawEllipse(Brushes.Silver, Outline, center, 3.8, 3.8);
                context.DrawEllipse(ModuleBlack, null, center, 3.3, 3.3);
                // The cone's middle grows and shrinks with the sound.
                double volts = run?.Part<SpeakerState>(part.Id)?.Amplitude ?? 0;
                double middle = 1.3 + 0.8 * Math.Clamp(volts / SpeakerState.FullVolts, 0, 1);
                context.DrawEllipse(Brushes.DimGray, null, center, middle, middle);
                Label(context, "+", new Point(-0.8, -0.8), 0.5, Brushes.Black);
                if (0.02 < volts)
                {
                    Label(context, FormattableString.Invariant($"{volts:0.00} V peak"), new Point(-1.6, -9.4), 0.7, Brushes.DarkOrange);
                }
                return;
            }
            case "max4466" or "max9814" or "sph0645" or "mp34dt01":
            {
                DrawLegs(context, definition);
                context.DrawRectangle(ModuleBlue, Outline, body.Deflate(new Thickness(0, 0, 0, 0.4)), 0.2, 0.2);
                var center = new Point(body.Center.X, -2.9);
                if (definition.Type is "max4466" or "max9814")
                {
                    context.DrawEllipse(Brushes.Silver, Outline, center, 1.1, 1.1);
                    context.DrawEllipse(ModuleBlack, null, center, 0.8, 0.8);
                }
                else
                {
                    context.DrawRectangle(Brushes.Silver, Outline, new Rect(center.X - 0.7, center.Y - 0.6, 1.4, 1.2), 0.1, 0.1);
                    context.DrawEllipse(Brushes.Black, null, center, 0.15, 0.15);
                }
                if (run?.Part<Microphone>(part.Id) is { On: true } microphone)
                {
                    // Red while it hears what the computer's microphone does.
                    bool computer = UBoardSim.Components.Sound.SoundSource.Computer == microphone.Sound.Source && null != microphone.Sound.Ear;
                    if (computer) context.DrawEllipse(Brushes.Red, null, new Point(body.X + 0.5, -4.3), 0.25, 0.25);
                    Label(context, FormattableString.Invariant($"{microphone.Sound.Decibels:0} dB"), new Point(body.X, -5.8), 0.7, Brushes.DarkOrange);
                }
                PinNames(context, definition, Brushes.White);
                return;
            }
            case "ov5640":
            {
                DrawLegs(context, definition);
                context.DrawRectangle(ModuleBlack, Outline, body, 0.2, 0.2);
                var camera = run?.Part<CameraModule>(part.Id);
                // The camera's module, whose lens shows what it sees once it takes pictures.
                context.DrawRectangle(Brushes.DimGray, Outline, new Rect(2.0, -5.0, 4.0, 3.2), 0.2, 0.2);
                var lens = new Rect(2.4, -4.6, 3.2, 2.4);
                if (camera is { Streaming: true }) context.DrawImage(CameraView.Of(camera), lens);
                else context.DrawRectangle(Brushes.Black, null, lens, 0.6, 0.6);
                // Red while it sees through the computer's camera.
                if (null != camera?.Computer) context.DrawEllipse(Brushes.Red, null, new Point(0.2, -4.8), 0.25, 0.25);
                foreach (var pin in definition.Pins) Label(context, pin.Name, new Point(pin.X - 0.4, 0 == pin.Y ? 0.6 : 1.9), 0.4, Brushes.White);
                return;
            }
            case "relay-module":
            {
                DrawLegs(context, definition);
                context.DrawRectangle(ModuleBlue, Outline, body.Deflate(new Thickness(0, 0, 0, 0.4)), 0.2, 0.2);
                bool energized = run?.Part<RelayModule>(part.Id)?.Energized ?? false;
                context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x30, 0x60, 0xD0)), Outline,
                    new Rect(new Point(0.2, -5.8), new Point(4.8, -2.0)), 0.1, 0.1);
                Label(context, "RELAY", new Point(1.0, -4.3), 0.6, Brushes.White);
                Led(context, new Point(-0.1, -1.4), energized ? Colors.Red : Color.FromRgb(0x60, 0x20, 0x20), energized);
                PinNames(context, definition, Brushes.White);
                return;
            }
            case "relay-dpdt":
            {
                DrawLegs(context, definition);
                bool energized = run?.Part<DpdtRelay>(part.Id)?.Energized ?? false;
                context.DrawRectangle(ModuleBlack, Outline, body.Deflate(new Thickness(0, 0, 0, 0.6)), 0.1, 0.1);
                Label(context, energized ? "KS2E-M  ON" : "KS2E-M", new Point(0, -2.6), 0.55, Brushes.White);
                PinNames(context, definition, Brushes.White);
                return;
            }
            case "clock-generator":
            {
                DrawLegs(context, definition);
                context.DrawRectangle(LogicWhite, Outline, body.Deflate(new Thickness(0, 0, 0, 0.4)), 0.2, 0.2);
                Label(context, FormatHertz(Parameter(part, "frequency", 1)), new Point(-0.4, -2.6), 0.55, Brushes.Black);
                PinNames(context, definition, Brushes.Black);
                return;
            }
            case var _ when "Logic" == definition.Category:
            {
                DrawLegs(context, definition);
                context.DrawRectangle(LogicWhite, Outline, body.Deflate(new Thickness(0, 0, 0, 0.4)), 0.2, 0.2);
                string name = definition.Type switch
                {
                    "mux-2" => "MUX",
                    "flip-flop-d" or "flip-flop-dsr" => "D FF",
                    _ => definition.Type["gate-".Length..].ToUpperInvariant(),
                };
                Label(context, name, new Point(body.X + 0.2, -2.9), 0.8, Brushes.Black);
                PinNames(context, definition, Brushes.Black);
                return;
            }
        }
        context.DrawRectangle(definition.Type is "ds1307" ? ModuleBlue : ModuleGreen, Outline,
            body.Deflate(new Thickness(0, 0, 0, 0.4)), 0.2, 0.2);
        DrawLegs(context, definition);
        if (ChipNames.TryGetValue(definition.Type, out string? chip))
        {
            // The sensor's package, with its name beside it.
            context.DrawRectangle(Brushes.Black, null, new Rect(body.Center.X - 0.6, -3.6, 1.2, 1.2), 0.1, 0.1);
            Label(context, chip, new Point(body.X + 0.2, -4.6), 0.5, Brushes.White);
        }
        PinNames(context, definition, Brushes.White);
    }

    private static readonly Dictionary<string, string> ChipNames = new()
    {
        ["mpu6050"] = "MPU-6050", ["bmp180"] = "BMP180", ["bme280"] = "BME280", ["lsm6dsox"] = "LSM6DSOX",
        ["vl53l1x"] = "VL53L1X", ["ds1307"] = "DS1307 RTC", ["microsd"] = "microSD",
        ["hx711"] = "HX711", ["pmsa003i"] = "PMSA003I", ["ltr390"] = "LTR-390UV", ["can-pal"] = "CAN Pal",
        ["pam8302"] = "PAM8302", ["max98357"] = "MAX98357A",
    };

    /// <summary>How far apart the matrices of a MAX7219 chain are: 32 mm.</summary>
    private const double MatrixPitch = 12.6;

    private static int Chain(PartInstance? part) => null == part ? 1 : Math.Clamp((int)Parameter(part, "chain", 1), 1, 8);

    /// <summary>A chain of 8x8 LED matrices: matrix 0, at the pins, on the left.</summary>
    private static void DrawMatrix(DrawingContext context, PartInstance part, PartDefinition definition, RunState? run)
    {
        var body = ModuleBody(definition, part)!.Value;
        context.DrawRectangle(ModuleBlue, Outline, body.Deflate(new Thickness(0, 0, 0, 0.4)), 0.2, 0.2);
        DrawLegs(context, definition);
        var chain = run?.Part<Max7219Chain>(part.Id);
        var dark = new SolidColorBrush(Color.FromRgb(0x50, 0x18, 0x18));
        for (int matrix = 0; Chain(part) > matrix; ++matrix)
        {
            double left = MatrixPitch * matrix - 0.2;
            context.DrawRectangle(Brushes.Black, null, new Rect(left, -12.6, MatrixPitch - 0.4, MatrixPitch - 0.6));
            for (int row = 0; 8 > row; ++row)
            {
                for (int column = 0; 8 > column; ++column)
                {
                    bool lit = null != chain && chain.Lit(matrix, row, column);
                    context.DrawEllipse(lit ? Brushes.Red : dark, null,
                        new Point(left + 0.9 + 1.5 * column, -11.7 + 1.5 * row), 0.6, 0.6);
                }
            }
        }
        PinNames(context, definition, Brushes.White);
    }

    /// <summary>A Nokia 5110 module: its board, the metal frame, and the glass, lit by the backlight.</summary>
    private static void DrawNokia(DrawingContext context, PartInstance part, PartDefinition definition, RunState? run)
    {
        var body = ModuleBody(definition, part)!.Value;
        context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xB0, 0x20, 0x20)), Outline,
            body.Deflate(new Thickness(0, 0, 0, 0.4)), 0.3, 0.3);
        DrawLegs(context, definition);
        context.DrawRectangle(Brushes.Silver, Outline, new Rect(new Point(-3.6, -15.6), new Point(10.6, -3.4)), 0.2, 0.2);
        var glass = new Rect(new Point(-2.5, -13.6), new Point(9.5, -5.0));
        if (run?.ScreenImage(part.Id) is { } image)
        {
            using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }))
            {
                context.DrawImage(image, new Rect(image.Size), glass);
            }
        }
        else
        {
            context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x8A, 0x9A, 0x80)), null, glass);
        }
        PinNames(context, definition, Brushes.White);
    }

    /// <summary>Where an ILI9341 module's 240x320 glass is, upright, above its pins.</summary>
    public static Rect TftGlass => new(new Point(-4.15, -30.5), new Point(12.85, -7.8));

    private static void DrawTft(DrawingContext context, PartInstance part, PartDefinition definition, RunState? run)
    {
        var body = ModuleBody(definition, part)!.Value;
        context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xB0, 0x20, 0x20)), Outline,
            body.Deflate(new Thickness(0, 0, 0, 0.4)), 0.3, 0.3);
        DrawLegs(context, definition);
        context.DrawRectangle(Brushes.White, null, TftGlass.Inflate(0.6), 0.2, 0.2);
        if (run?.ScreenImage(part.Id) is { } image)
        {
            context.DrawImage(image, new Rect(image.Size), TftGlass);
        }
        else
        {
            context.DrawRectangle(Brushes.Black, null, TftGlass);
        }
        PinNames(context, definition, Brushes.White);
    }

    /// <summary>Where the pixels of a 2.9 in e-paper module are, upright above its pins: 29.06 x 66.9 mm on a board of 38 x 89.5 mm.</summary>
    public static Rect EpaperGlass => new(new Point(-2.2, -31.5), new Point(9.2, -5.2));

    /// <summary>An e-paper module: its board, and the glass with its frame, which reflects the light and has none of its own.</summary>
    private static void DrawEpaper(DrawingContext context, PartInstance part, PartDefinition definition, RunState? run)
    {
        var body = ModuleBody(definition, part)!.Value;
        context.DrawRectangle(ModuleBlue, Outline, body.Deflate(new Thickness(0, 0, 0, 0.4)), 0.3, 0.3);
        DrawLegs(context, definition);
        var paper = new SolidColorBrush(Color.FromUInt32(RunState.PaperColor(0)));
        context.DrawRectangle(paper, Outline, new Rect(new Point(-3.7, -32.8), new Point(10.7, -1.8)));
        // The picture has a pixel more on each side, the border's.
        double pixel = EpaperGlass.Width / Ssd1680.Width;
        if (run?.ScreenImage(part.Id) is { } image)
        {
            context.DrawImage(image, new Rect(image.Size), EpaperGlass.Inflate(pixel));
        }
        PinNames(context, definition, Brushes.White);
    }

    /// <summary>An RC522 board: its antenna coil, and the card when it is held there.</summary>
    private static void DrawRfid(DrawingContext context, PartInstance part, ModuleSpec spec, PartDefinition definition,
        RunState? run)
    {
        var body = ModuleBody(definition, part)!.Value;
        context.DrawRectangle(ModuleBlue, Outline, body.Deflate(new Thickness(0, 0, 0, 0.4)), 0.3, 0.3);
        DrawLegs(context, definition);
        var coil = new Pen(new SolidColorBrush(Color.FromRgb(0xD8, 0xB0, 0x40)), 0.25);
        for (int turn = 0; 4 > turn; ++turn)
        {
            context.DrawRectangle(null, coil, new Rect(new Point(-3.4 + 0.5 * turn, -21.8 + 0.5 * turn),
                new Point(10.4 - 0.5 * turn, -9.0 - 0.5 * turn)), 0.8, 0.8);
        }
        context.DrawRectangle(Brushes.Black, null, new Rect(2.0, -6.8, 3.0, 3.0), 0.1, 0.1);
        if (0.5 <= ControlValue(part, spec, 0, run))
        {
            context.DrawRectangle(new SolidColorBrush(Colors.White, 0.92), Outline,
                new Rect(new Point(-2.6, -20.6), new Point(8.6, -11.6)), 0.6, 0.6);
            Label(context, Text(part, "uid", "DE AD BE EF"), new Point(-1.6, -16.6), 0.8, Brushes.Black);
        }
        PinNames(context, definition, Brushes.White);
    }

    /// <summary>A character LCD module's board: 80 x 36 mm for 16x2, 98 x 60 mm for 20x4.</summary>
    private static Rect LcdBoard(bool large) => large
        ? new Rect(new Point(-1.5, -23.6), new Point(37.1, 0.4))
        : new Rect(new Point(-1.5, -14.2), new Point(30.0, 0.4));

    /// <summary>A character LCD: its board, the bezel, and the glass with its characters, lit by the backlight.</summary>
    private static void DrawLcd(DrawingContext context, PartInstance part, PartDefinition definition, RunState? run)
    {
        bool large = definition.Type.StartsWith("lcd2004", StringComparison.Ordinal);
        var board = LcdBoard(large);
        context.DrawRectangle(ModuleGreen, Outline, board.Deflate(new Thickness(0, 0, 0, 0.4)), 0.3, 0.3);
        DrawLegs(context, definition);
        var bezel = large
            ? new Rect(new Point(0.8, -21.0), new Point(34.8, -3.4))
            : new Rect(new Point(0.8, -12.4), new Point(27.7, -2.2));
        context.DrawRectangle(Brushes.Black, null, bezel, 0.2, 0.2);
        var glass = bezel.Deflate(0.8);
        int columns = large ? 20 : 16, rows = large ? 4 : 2;
        // The characters' dots at their own aspect: the picture fills the glass's width.
        double dot = (glass.Width - 0.8) / (columns * 6 - 1);
        var characters = new Rect(glass.X + 0.4, glass.Center.Y - dot * (rows * 9 - 1) / 2, dot * (columns * 6 - 1),
            dot * (rows * 9 - 1));
        if (run?.ScreenImage(part.Id) is { } image)
        {
            context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x8E, 0xC6, 0x3C)), null, glass);
            using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }))
            {
                context.DrawImage(image, new Rect(image.Size), characters);
            }
        }
        else
        {
            context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x55, 0x70, 0x2E)), null, glass);
        }
        if (definition.Type.EndsWith("-i2c", StringComparison.Ordinal))
        {
            Label(context, "I2C", new Point(-1.2, -1.6), 0.5, Brushes.White);
        }
        PinNames(context, definition, Brushes.White);
    }

    /// <summary>An I2C OLED module: its board and the glass, black until the controller lights its pixels.</summary>
    private static void DrawOled(DrawingContext context, PartInstance part, PartDefinition definition, RunState? run)
    {
        bool square = "sh1107" == definition.Type;
        var board = ModuleBody(definition, part)!.Value;
        context.DrawRectangle(square ? ModuleBlack : ModuleBlue, Outline, board.Deflate(new Thickness(0, 0, 0, 0.4)),
            0.3, 0.3);
        DrawLegs(context, definition);
        var glass = square
            ? new Rect(new Point(-4.0, -13.4), new Point(7.0, -2.4))
            : new Rect(new Point(-2.8, -7.6), new Point(5.8, -3.3));
        context.DrawRectangle(Brushes.Black, Outline, glass.Inflate(0.3));
        if (run?.ScreenImage(part.Id) is { } image)
        {
            // Smoothed, so a line one pixel wide still shows when the glass is drawn smaller than its pixels.
            using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
            {
                context.DrawImage(image, new Rect(image.Size), glass);
            }
        }
        PinNames(context, definition, Brushes.White);
    }

    /// <summary>The pin names printed above a module's header pins.</summary>
    private static void PinNames(DrawingContext context, PartDefinition definition, IBrush brush)
    {
        foreach (var pin in definition.Pins)
        {
            var formatted = new FormattedText(pin.Name, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Sans,
                0.32, brush);
            context.DrawText(formatted, new Point(pin.X - formatted.Width / 2, pin.Y - 0.85));
        }
    }

    /// <summary>A slider control's value with its unit, as the part and the properties show it.</summary>
    public static string ReadingText(ModuleSpec spec, double value)
    {
        var control = spec.Controls.First(control => ControlKind.Slider == control.Kind);
        string number = value.ToString("F" + control.Decimals.ToString(CultureInfo.InvariantCulture),
            CultureInfo.InvariantCulture);
        return 0 == control.Unit.Length ? number : $"{number} {control.Unit}";
    }

    /// <summary>A frequency as it is written: 1 Hz, 2.5 kHz, 1 MHz.</summary>
    public static string FormatHertz(double hertz) => hertz switch
    {
        >= 1e6 => $"{hertz / 1e6:0.###} MHz",
        >= 1e3 => $"{hertz / 1e3:0.###} kHz",
        _ => $"{hertz:0.###} Hz",
    };
}
