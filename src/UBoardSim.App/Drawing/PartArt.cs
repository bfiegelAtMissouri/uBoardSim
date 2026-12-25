// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using Avalonia;
using Avalonia.Media;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.App.Drawing;

/// <summary>
/// The look and the outline of each kind of part, drawn in grid units (0.1 in) in the part's own coordinates: the
/// canvas turns and moves them to the part's place. Two-lead parts (resistors, LEDs, capacitors) are drawn between
/// their legs instead.
/// </summary>
public static partial class PartArt
{
    private static readonly Typeface Sans = new("Inter");
    private static readonly IBrush HoleBrush = new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x3A));
    private static readonly IBrush BoardBrush = new SolidColorBrush(Color.FromRgb(0xF2, 0xF0, 0xEA));
    private static readonly IBrush GapBrush = new SolidColorBrush(Color.FromRgb(0xD8, 0xD5, 0xCC));
    private static readonly IBrush UnoBrush = new SolidColorBrush(Color.FromRgb(0x00, 0x7F, 0x86));
    private static readonly IBrush ChipBrush = new SolidColorBrush(Color.FromRgb(0x24, 0x24, 0x24));
    private static readonly IBrush LegBrush = new SolidColorBrush(Color.FromRgb(0xB8, 0xB8, 0xB8));
    private static readonly IBrush SocketBrush = new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x1A));
    private static readonly IBrush SegmentOff = new SolidColorBrush(Color.FromRgb(0x4A, 0x2A, 0x2A));
    private static readonly IBrush SegmentOn = new SolidColorBrush(Color.FromRgb(0xFF, 0x30, 0x20));
    private static readonly IPen Outline = new Pen(Brushes.Black, 0.06);

    /// <summary>A button, key, or knob that is held down: orange, with a glowing ring around it, so that one that Shift and a click
    /// left down stands out.</summary>
    private static readonly IBrush PressedBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0x90, 0x10));

    private static readonly IPen PressedRing = new Pen(PressedBrush, 0.18), PressedGlow = new Pen(new SolidColorBrush(Color.FromArgb(0x70, 0xFF, 0xB0, 0x30)), 0.5);

    private static void DrawPressed(DrawingContext context, Rect button, double radius)
    {
        context.DrawRectangle(null, PressedGlow, button.Inflate(0.35), radius + 0.35, radius + 0.35);
        context.DrawRectangle(null, PressedRing, button.Inflate(0.18), radius + 0.18, radius + 0.18);
        context.DrawRectangle(PressedBrush, Outline, button, radius, radius);
    }

    private static void DrawButton(DrawingContext context, Rect button, bool pressed)
    {
        if (pressed) DrawPressed(context, button, 0.15);
        else context.DrawRectangle(Brushes.WhiteSmoke, Outline, button, 0.15, 0.15);
    }

    private static void DrawPressed(DrawingContext context, Point center, double radius) =>
        DrawPressed(context, new Rect(center.X - radius, center.Y - radius, 2 * radius, 2 * radius), radius);

    /// <summary>Marks a pin that a finger is on.</summary>
    public static void DrawTouched(DrawingContext context, Point pin) => DrawPressed(context, pin, 0.3);

    private static readonly IPen LeadPen = new Pen(LegBrush, 0.12, lineCap: PenLineCap.Round);
    private static readonly IPen RedRail = new Pen(Brushes.Red, 0.08);
    private static readonly IPen BlueRail = new Pen(Brushes.RoyalBlue, 0.08);

    /// <summary>The keypad's printed key faces, row by row.</summary>
    public static readonly string[] KeypadFaces = ["123A", "456B", "789C", "*0#D"];

    /// <summary>Whether a part is a chip in a DIP package: a logic chip, a linear IC, or a microcontroller.</summary>
    public static bool IsChip(PartDefinition definition) =>
        definition.Category is "74LS TTL" or "74HC CMOS" or "CD4000 CMOS" or "Linear ICs" or PartLibrary.MicrocontrollerChips;

    /// <summary>Whether a part is a three-lead package in a row (a regulator or a transistor: TO-220, TO-92, or
    /// TO-18).</summary>
    public static bool IsInLine(PartDefinition definition) =>
        (definition.Category is "Power" or "Transistors" && null != definition.Marking && 3 == definition.Pins.Count) ||
        ("Diodes" == definition.Category && !definition.FlexibleLeads);

    /// <summary>Whether a part is drawn between its legs rather than in its own coordinates.</summary>
    public static bool IsTwoLead(PartDefinition definition) => definition.FlexibleLeads;

    /// <summary>The outline used to pick a part, in its own coordinates. A text label's outline depends on its text,
    /// so it needs <paramref name="part"/>.</summary>
    public static Rect Body(PartDefinition definition, PartInstance? part = null)
    {
        if (ModuleBody(definition, part) is { } module)
        {
            return module;
        }
        if (UBoardSim.Circuit.Packages.PartPackages.IsPackage(definition))
        {
            return PackageBody(definition);
        }
        switch (definition.Type)
        {
            case var type when Boards.ContainsKey(type):
                return Boards[definition.Type].Body;
            case var type when VirtualDips.Is(type):
                return VirtualDipBody(definition);
            case var type when PicoParts.IsPico(type):
                return PicoBody;
            case var type when EspParts.IsXiao(type):
                return XiaoBody;
            case EspParts.NanoEsp32:
                return NanoEsp32Body;
            case var type when null != EspParts.FeatherLayout(type):
                return FeatherBody;
            case "keypad-4x4":
                return new Rect(new Point(-9, -30), new Point(16, 0.4));
            case "st7789-240x320":
                return new Rect(new Point(-2.5, -21), new Point(9.5, 0.4));
            case "kyx-3102as" or "kyx-3101b":
                return new Rect(new Point(-0.45, -1.4), new Point(6.45, 4.4));
            case var _ when IsChip(definition):
                return DipBody(definition);
            case var _ when IsInLine(definition):
                return new Rect(new Point(-0.6, -3.8), new Point(definition.Pins.Count - 0.4, 0.4));
            case "dc-supply":
                return new Rect(new Point(-2, -7), new Point(6, 1.4));
            case "potentiometer":
                return new Rect(new Point(-0.7, -3.4), new Point(2.7, 0.5));
            case "pushbutton":
                return new Rect(new Point(-0.5, -0.3), new Point(2.5, 3.3));
        }
        if (definition.Type.StartsWith("breadboard", StringComparison.Ordinal))
        {
            double right = definition.Pins.Max(pin => pin.X);
            return new Rect(new Point(-1.2, -4.4), new Point(right + 1.2, 15.4));
        }
        double minX = definition.Pins.Min(pin => pin.X), maxX = definition.Pins.Max(pin => pin.X);
        double minY = definition.Pins.Min(pin => pin.Y), maxY = definition.Pins.Max(pin => pin.Y);
        return new Rect(new Point(minX - 0.6, minY - 0.6), new Point(maxX + 0.6, maxY + 0.6));
    }

    private static Rect DipBody(PartDefinition definition)
    {
        double maxX = definition.Pins.Max(pin => pin.X), maxY = definition.Pins.Max(pin => pin.Y);
        return new Rect(new Point(-0.45, 0.45), new Point(maxX + 0.45, maxY - 0.45));
    }

    /// <summary>Draws a part in its own coordinates.</summary>
    public static void Draw(DrawingContext context, PartInstance part, PartDefinition definition, RunState? run)
    {
        if (UBoardSim.Circuit.Modules.ModuleCatalog.Find(definition.Type) is { } module)
        {
            DrawModule(context, part, module, run);
            return;
        }
        if (UBoardSim.Circuit.Packages.PartPackages.IsPackage(definition))
        {
            DrawPackage(context, part, definition, run);
            return;
        }
        switch (definition.Type)
        {
            case var type when Boards.ContainsKey(type):
                DrawBoard(context, part, definition, Boards[definition.Type], run);
                return;
            case var type when VirtualDips.Is(type):
                DrawVirtualDip(context, definition, $"QFN-{VirtualDips.PackagePins(type)}", index => VirtualDips.PackagePinNumber(type, index));
                return;
            case var type when PicoParts.IsPico(type):
                DrawPico(context, part, definition, run);
                return;
            case var type when EspParts.IsXiao(type):
                DrawXiao(context, part, definition, run);
                return;
            case EspParts.NanoEsp32:
                DrawNanoEsp32(context, part, definition, run);
                return;
            case var type when null != EspParts.FeatherLayout(type):
                DrawFeather(context, part, definition, run);
                return;
            case "keypad-4x4":
                DrawKeypad(context, part, definition, run);
                return;
            case "st7789-240x320":
                DrawScreen(context, part, definition, run);
                return;
            case "kyx-3102as" or "kyx-3101b":
                DrawDigit(context, part, definition, run);
                return;
            case var _ when IsChip(definition):
                DrawDip(context, definition, definition.Marking ?? definition.Type.ToUpperInvariant());
                return;
            case var _ when IsInLine(definition):
                DrawInLine(context, definition);
                return;
            case "dc-supply":
                DrawSupply(context, part, definition);
                return;
            case "potentiometer":
                DrawPotentiometer(context, part, definition, run);
                return;
            case "pushbutton":
                DrawPushbutton(context, part, definition, run);
                return;
        }
        if (definition.Type.StartsWith("breadboard", StringComparison.Ordinal))
        {
            DrawBreadboard(context, definition);
            return;
        }
        context.DrawRectangle(Brushes.LightGray, Outline, Body(definition), 0.2, 0.2);
        DrawLegs(context, definition);
        Label(context, definition.Title, new Point(Body(definition).X + 0.2, Body(definition).Y + 0.1), 0.6,
            Brushes.Black);
    }

    private static void DrawBreadboard(DrawingContext context, PartDefinition definition)
    {
        var body = Body(definition);
        context.DrawRectangle(BoardBrush, new Pen(Brushes.Gray, 0.05), body, 0.4, 0.4);
        context.DrawRectangle(GapBrush, null, new Rect(body.X, 5.2, body.Width, 0.6));
        context.DrawLine(RedRail, new Point(body.X + 1, -3.6), new Point(body.Right - 1, -3.6));
        context.DrawLine(BlueRail, new Point(body.X + 1, -1.4), new Point(body.Right - 1, -1.4));
        context.DrawLine(RedRail, new Point(body.X + 1, 12.4), new Point(body.Right - 1, 12.4));
        context.DrawLine(BlueRail, new Point(body.X + 1, 14.6), new Point(body.Right - 1, 14.6));
        foreach (var pin in definition.Pins)
        {
            context.DrawRectangle(HoleBrush, null, new Rect(pin.X - 0.17, pin.Y - 0.17, 0.34, 0.34));
        }
        foreach (var (letter, y) in new[] { ("a", 0), ("e", 4), ("f", 7), ("j", 11) })
        {
            Label(context, letter, new Point(body.X + 0.3, y - 0.35), 0.55, Brushes.Gray);
        }
        int columns = definition.Pins.Count(pin => 0 == pin.Y);
        for (int column = 1; columns >= column; ++column)
        {
            if (1 == column || 0 == column % 5)
            {
                Label(context, column.ToString(CultureInfo.InvariantCulture), new Point(column - 1.3, 4.95), 0.42,
                    Brushes.Gray);
            }
        }
    }

    /// <summary>Where a board's features are drawn, in its own coordinates.</summary>
    public sealed record BoardLook(Rect Body, string Label, Point LabelAt, double LabelSize, Rect Usb, Rect? PowerJack,
        Rect Chip, string ChipLabel, Rect ResetButton, Point LedL, Point LedOn, bool TopLabels);

    public static readonly Dictionary<string, BoardLook> Boards = new()
    {
        ["arduino-uno-r3"] = new(new Rect(0, 0, 27, 21), "UNO", new Point(18.5, 6.2), 2.2, new Rect(-0.6, 3, 5.6, 4.6),
            new Rect(-0.6, 15, 5.2, 4.2), new Rect(11.5, 11.2, 13.6, 2.8), "ATMEGA328P", new Rect(1.2, 0.8, 2, 2),
            new Point(14.5, 5), new Point(24.5, 8.5), true),
        ["arduino-mega-2560"] = new(new Rect(0, 0, 40, 21), "MEGA 2560", new Point(19, 6.2), 2.2,
            new Rect(-0.6, 3, 5.6, 4.6), new Rect(-0.6, 15, 5.2, 4.2), new Rect(17, 10, 7, 7), "ATMEGA2560",
            new Rect(1.2, 0.8, 2, 2), new Point(14.5, 5), new Point(32, 8.5), true),
        ["arduino-nano"] = new(new Rect(new Point(-1.6, -0.6), new Point(16.4, 6.6)), "NANO", new Point(1.5, 3.6), 1.0,
            new Rect(14.6, 1.6, 2.4, 2.8), null, new Rect(5.5, 1.6, 3.6, 2.8), "328P", new Rect(10.2, 2.2, 1.6, 1.6),
            new Point(12.8, 1.6), new Point(12.8, 4.4), false),
        [XtParts.NanoEvery] = new(new Rect(new Point(-1.6, -0.6), new Point(16.4, 6.6)), "NANO EVERY", new Point(-0.9, 2.6), 0.95,
            new Rect(14.6, 1.6, 2.4, 2.8), null, new Rect(6.2, 1.7, 2.6, 2.6), "4809", new Rect(10.2, 2.2, 1.6, 1.6),
            new Point(12.8, 1.6), new Point(12.8, 4.4), false),
    };

    private static void DrawBoard(DrawingContext context, PartInstance part, PartDefinition definition, BoardLook look,
        RunState? run)
    {
        context.DrawRectangle(UnoBrush, Outline, look.Body, 0.6, 0.6);
        context.DrawRectangle(Brushes.Silver, Outline, look.Usb, 0.1, 0.1);
        if (look.PowerJack is { } jack)
        {
            context.DrawRectangle(SocketBrush, Outline, jack, 0.1, 0.1);
        }
        context.DrawRectangle(ChipBrush, null, look.Chip, 0.1, 0.1);
        Label(context, look.ChipLabel, new Point(look.Chip.X + 0.3, look.Chip.Center.Y - 0.35), 0.6, Brushes.LightGray);
        Label(context, look.Label, look.LabelAt, look.LabelSize, Brushes.White);
        foreach (var pin in definition.Pins)
        {
            if (PinContact.Hole == pin.Contact)
            {
                context.DrawRectangle(SocketBrush, null, new Rect(pin.X - 0.5, pin.Y - 0.5, 1, 1));
                context.DrawRectangle(HoleBrush, null, new Rect(pin.X - 0.17, pin.Y - 0.17, 0.34, 0.34));
            }
            else
            {
                context.DrawEllipse(Brushes.Goldenrod, null, new Point(pin.X, pin.Y), 0.3, 0.3);
                context.DrawEllipse(SocketBrush, null, new Point(pin.X, pin.Y), 0.14, 0.14);
            }
            string name = pin.Name.StartsWith("GND", StringComparison.Ordinal) ? "GND"
                : pin.Name.StartsWith("5V", StringComparison.Ordinal) ? "5V"
                : "RESET2" == pin.Name ? "RST" : "RESET" == pin.Name && !look.TopLabels ? "RST" : pin.Name;
            if (look.TopLabels)
            {
                bool upper = definition.Pins.Min(other => other.Y) == pin.Y;
                bool lower = definition.Pins.Max(other => other.Y) == pin.Y;
                if (upper || lower)
                {
                    Vertical(context, name, new Point(pin.X - 0.2, upper ? 1.7 : pin.Y - 0.7), 0.45, upper);
                }
                else
                {
                    Label(context, name, new Point(pin.X - 2.6, pin.Y - 0.3), 0.4, Brushes.White);
                }
            }
            else
            {
                bool lower = 0 < pin.Y;
                Vertical(context, name, new Point(pin.X - 0.2, lower ? pin.Y - 0.5 : pin.Y + 0.5), 0.4, !lower);
            }
        }
        if (true == run?.Simulation.ResetHeld(part.Id)) DrawPressed(context, look.ResetButton, 0.2);
        else context.DrawRectangle(Brushes.Silver, Outline, look.ResetButton, 0.2, 0.2);
        context.DrawEllipse(Brushes.DarkRed, null, look.ResetButton.Center, look.ResetButton.Width * 0.3,
            look.ResetButton.Width * 0.3);
        bool lit = null != run && run.Volts(new PinRef(part.Id, "D13")) > 2.5;
        Led(context, look.LedL, lit ? Colors.Orange : Color.FromRgb(0x80, 0x60, 0x30), lit);
        Label(context, "L", new Point(look.LedL.X + 0.6, look.LedL.Y - 0.35), 0.5, Brushes.White);
        Led(context, look.LedOn, null != run ? Colors.LimeGreen : Color.FromRgb(0x30, 0x60, 0x30), null != run);
        Label(context, "ON", new Point(look.LedOn.X + 0.6, look.LedOn.Y - 0.35), 0.5, Brushes.White);
    }

    /// <summary>The Pico's board, 51 by 21 mm, in its own coordinates: the legs run from x = 0 (pin 1 and pin 40, at the
    /// USB end) to x = 19, in rows at y = 0 and y = 7.</summary>
    private static readonly Rect PicoBody = new(new Point(-1.5, -0.65), new Point(20.5, 7.65));

    /// <summary>A Pico's BOOTSEL button.</summary>
    public static readonly Rect PicoBootsel = new(3.0, 4.3, 1.4, 1.2);

    private static readonly IBrush PicoBrush = new SolidColorBrush(Color.FromRgb(0x1E, 0x6B, 0x35));

    private static void DrawPico(DrawingContext context, PartInstance part, PartDefinition definition, RunState? run)
    {
        context.DrawRectangle(PicoBrush, Outline, PicoBody, 0.4, 0.4);
        context.DrawRectangle(Brushes.Silver, Outline, new Rect(-2.1, 2.5, 2.4, 2.6), 0.1, 0.1);
        context.DrawRectangle(ChipBrush, null, new Rect(8.6, 2.1, 2.8, 2.8), 0.1, 0.1);
        bool pico2 = PicoParts.Pico2 == definition.Type;
        Label(context, pico2 ? "RP2350" : "RP2040", new Point(8.75, 3.15), 0.5, Brushes.LightGray);
        Label(context, pico2 ? "Pico 2" : "Pico", new Point(13.2, 3.0), 1.0, Brushes.White);
        // BOOTSEL, and the LED on GP25.
        if (true == run?.Part<PicoBoard>(part.Id)?.Bootsel)
        {
            DrawPressed(context, PicoBootsel, 0.15);
        }
        else
        {
            context.DrawRectangle(Brushes.WhiteSmoke, Outline, PicoBootsel, 0.15, 0.15);
        }
        Label(context, "BOOTSEL", new Point(2.6, 5.6), 0.35, Brushes.White);
        double brightness = run?.Part<PicoBoard>(part.Id)?.LedBrightness ?? 0;
        var ledColor = Color.FromRgb((byte)(0x30 + 0xCF * brightness), (byte)(0x60 + 0x9F * brightness), 0x30);
        Led(context, new Point(1.4, 2.0), ledColor, 0.5 <= brightness);
        foreach (var pin in definition.Pins)
        {
            context.DrawEllipse(Brushes.Goldenrod, null, new Point(pin.X, pin.Y), 0.32, 0.32);
            context.DrawEllipse(PicoBrush, null, new Point(pin.X, pin.Y), 0.14, 0.14);
            string name = pin.Name.StartsWith("GND", StringComparison.Ordinal) ? "GND" : pin.Name;
            bool lower = 0 < pin.Y;
            Vertical(context, name, new Point(pin.X - 0.2, lower ? pin.Y - 0.5 : pin.Y + 0.5), 0.36, !lower);
        }
    }

    /// <summary>The XIAO's board, 21 by 17.5 mm, in its own coordinates: the legs run from x = 0 (D0 and 5V, at the USB
    /// end) to x = 6, in rows at y = 0 and y = 6.</summary>
    private static readonly Rect XiaoBody = new(new Point(-1.4, -0.45), new Point(6.87, 6.45));

    private static readonly IBrush XiaoBrush = new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x1A));

    /// <summary>The XIAO's buttons, on either side of its USB connector.</summary>
    public static readonly Rect XiaoReset = new(-1.15, 0.65, 0.75, 1.0), XiaoBoot = new(-1.15, 4.35, 0.75, 1.0);

    private static void DrawXiao(DrawingContext context, PartInstance part, PartDefinition definition, RunState? run)
    {
        context.DrawRectangle(XiaoBrush, Outline, XiaoBody, 0.4, 0.4);
        context.DrawRectangle(Brushes.Silver, Outline, new Rect(-1.9, 1.9, 2.9, 2.2), 0.4, 0.4);
        context.DrawRectangle(Brushes.Silver, Outline, new Rect(1.6, 1.0, 4.4, 4.0), 0.1, 0.1);
        Label(context, EspParts.XiaoEsp32C6 == definition.Type ? "ESP32-C6" : "ESP32-C3", new Point(2.2, 2.6), 0.5, Brushes.DimGray);
        Label(context, "XIAO", new Point(2.6, 1.3), 0.55, Brushes.DimGray);
        DrawButton(context, XiaoReset, true == run?.Simulation.ResetHeld(part.Id));
        Label(context, "R", XiaoReset.TopRight + new Vector(0.1, 0.2), 0.4, Brushes.White);
        DrawButton(context, XiaoBoot, true == run?.Simulation.BootHeld(part.Id));
        Label(context, "B", XiaoBoot.TopRight + new Vector(0.1, 0.2), 0.4, Brushes.White);
        foreach (var pin in definition.Pins)
        {
            context.DrawEllipse(Brushes.Goldenrod, null, new Point(pin.X, pin.Y), 0.32, 0.32);
            context.DrawEllipse(XiaoBrush, null, new Point(pin.X, pin.Y), 0.14, 0.14);
            bool lower = 0 < pin.Y;
            Vertical(context, pin.Name, new Point(pin.X - 0.2, lower ? pin.Y - 0.5 : pin.Y + 0.5), 0.36, !lower);
        }
    }

    private static void Led(DrawingContext context, Point center, Color color, bool lit)
    {
        if (lit)
        {
            context.DrawEllipse(new SolidColorBrush(color, 0.35), null, center, 0.9, 0.9);
        }
        context.DrawRectangle(new SolidColorBrush(color), null, new Rect(center.X - 0.35, center.Y - 0.25, 0.7, 0.5));
    }

    /// <summary>A key's rectangle on the keypad, in the keypad's coordinates.</summary>
    public static Rect KeypadKey(int row, int column) => new(-7.8 + column * 6.1, -28.6 + row * 6.1, 5.3, 5.3);

    private static void DrawKeypad(DrawingContext context, PartInstance part, PartDefinition definition,
        RunState? run)
    {
        context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xE8, 0xE8, 0xE8)), Outline,
            new Rect(new Point(-9, -30), new Point(16, -3)), 0.4, 0.4);
        context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xC8, 0xA0, 0x40)), null,
            new Rect(new Point(-0.5, -3), new Point(7.5, 0.2)));
        var keypad = run?.Keypad(part.Id);
        for (int row = 0; 4 > row; ++row)
        {
            for (int column = 0; 4 > column; ++column)
            {
                char face = KeypadFaces[row][column];
                bool pressed = null != keypad && keypad.IsPressed(keypad.Layout[row, column]);
                var key = KeypadKey(row, column);
                if (pressed)
                {
                    DrawPressed(context, key, 0.5);
                }
                else
                {
                    var color = char.IsDigit(face) ? Color.FromRgb(0x20, 0x60, 0xC0) : Color.FromRgb(0xD0, 0x30, 0x30);
                    context.DrawRectangle(new SolidColorBrush(color), Outline, key, 0.5, 0.5);
                }
                Label(context, face.ToString(), new Point(key.X + 1.9, key.Y + 1.1), 2.4, Brushes.White);
            }
        }
        DrawLegs(context, definition);
    }

    private static void DrawScreen(DrawingContext context, PartInstance part, PartDefinition definition,
        RunState? run)
    {
        context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x20, 0x40, 0x90)), Outline, Body(definition), 0.3,
            0.3);
        var active = new Rect(new Point(-1.9, -19.6), new Point(8.9, -5.2));
        var image = run?.ScreenImage(part.Id);
        if (null != image)
        {
            context.DrawImage(image, new Rect(image.Size), active);
        }
        else
        {
            context.DrawRectangle(Brushes.Black, null, active);
        }
        context.DrawRectangle(SocketBrush, null, new Rect(-0.5, -0.5, 8, 1));
        foreach (var pin in definition.Pins)
        {
            context.DrawRectangle(LegBrush, null, new Rect(pin.X - 0.17, pin.Y - 0.17, 0.34, 0.34));
            Vertical(context, pin.Name, new Point(pin.X - 0.2, -1.0), 0.45, false);
        }
    }

    private static void DrawDip(DrawingContext context, PartDefinition definition, string label)
    {
        DrawLegs(context, definition);
        var body = DipBody(definition);
        context.DrawRectangle(ChipBrush, null, body, 0.1, 0.1);
        context.DrawEllipse(Brushes.DimGray, null, new Point(body.X, body.Center.Y), 0.35, 0.35);
        // A long marking on a short body (an 8-pin DIP's) gets smaller type, about 0.6 em a character.
        double size = Math.Min(0.7, (body.Width - 0.9) / (0.6 * Math.Max(1, label.Length)));
        Label(context, label, new Point(body.X + 0.7, body.Center.Y - size / 2 - 0.05), size, Brushes.White);
    }

    private static readonly IBrush BreakoutBrush = new SolidColorBrush(Color.FromRgb(0x5A, 0x3A, 0x7A));

    private static Rect VirtualDipBody(PartDefinition definition) => new(new Point(-0.6, -0.6),
        new Point(definition.Pins.Max(pin => pin.X) + 0.6, definition.Pins.Max(pin => pin.Y) + 0.6));

    /// <summary>A chip that is made in no DIP, on a plain breakout board, which says so: the chip in its real package's outline, and each
    /// leg's name with its pin number on that package.</summary>
    /// <param name="number">The package's pin number of the pin at an index among the definition's.</param>
    private static void DrawVirtualDip(DrawingContext context, PartDefinition definition, string package, Func<int, int> number)
    {
        var body = VirtualDipBody(definition);
        context.DrawRectangle(BreakoutBrush, Outline, body, 0.3, 0.3);
        var chip = new Rect(body.Center.X - 0.8, body.Center.Y - 0.8, 1.6, 1.6);
        context.DrawRectangle(ChipBrush, new Pen(Brushes.Silver, 0.12) { DashStyle = new DashStyle([0.8, 0.8], 0) }, chip);
        context.DrawEllipse(Brushes.DimGray, null, new Point(chip.X + 0.25, chip.Bottom - 0.25), 0.1, 0.1);
        Label(context, definition.Marking!, new Point(chip.X + 0.12, chip.Center.Y - 0.25), 6 < definition.Marking!.Length ? 0.32 : 0.4, Brushes.White);
        Label(context, "VIRTUAL DIP", new Point(body.X + 5.5, body.Center.Y - 0.4), 0.75, Brushes.White);
        Label(context, $"no such chip: a {package}", new Point(body.X + 5.5, body.Center.Y + 0.55), 0.42, Brushes.White);
        for (int i = 0; definition.Pins.Count > i; ++i)
        {
            var pin = definition.Pins[i];
            context.DrawEllipse(Brushes.Goldenrod, null, new Point(pin.X, pin.Y), 0.32, 0.32);
            context.DrawEllipse(BreakoutBrush, null, new Point(pin.X, pin.Y), 0.14, 0.14);
            string name = pin.Name.StartsWith("GND", StringComparison.Ordinal) ? "GND"
                : pin.Name.StartsWith("IOVDD", StringComparison.Ordinal) ? "IOVDD" : pin.Name.StartsWith("DVDD", StringComparison.Ordinal) ? "DVDD"
                : pin.Name.EndsWith("_2", StringComparison.Ordinal) ? pin.Name[..^2] : pin.Name;
            bool lower = 0 < pin.Y;
            Vertical(context, $"{number(i)} {name}", new Point(pin.X - 0.2, lower ? pin.Y - 0.42 : pin.Y + 0.42), 0.28, !lower);
        }
    }

    /// <summary>A TO-220 regulator (body and metal tab above its legs) or a TO-92 one (a smaller black half-round).</summary>
    private static void DrawInLine(DrawingContext context, PartDefinition definition)
    {
        DrawLegs(context, definition);
        bool to92 = definition.Title.Contains("TO-92", StringComparison.Ordinal);
        if ("kbp02m" == definition.Type)
        {
            // A flat black block, + by its cut corner.
            context.DrawRectangle(ChipBrush, null, new Rect(new Point(-0.6, -2.6), new Point(3.6, -0.3)), 0.15, 0.15);
            Label(context, definition.Marking!, new Point(0.2, -2.1), 0.5, Brushes.White);
            Label(context, "+   ~   ~   −", new Point(-0.15, -1.1), 0.45, Brushes.White);
            return;
        }
        if (definition.Title.Contains("TO-225", StringComparison.Ordinal) || definition.Title.Contains("SCR", StringComparison.Ordinal))
        {
            context.DrawRectangle(ChipBrush, null, new Rect(new Point(-0.6, -2.8), new Point(2.6, -0.4)), 0.1, 0.1);
            context.DrawEllipse(Brushes.DimGray, null, new Point(1, -2.1), 0.3, 0.3);
            Label(context, definition.Marking!, new Point(-0.4, -1.3), 0.5, Brushes.White);
            return;
        }
        if (definition.Title.Contains("TO-18", StringComparison.Ordinal) || definition.Title.Contains("TO-39", StringComparison.Ordinal))
        {
            // A metal can seen from above, its tab by the emitter (the first lead).
            context.DrawEllipse(Brushes.Silver, Outline, new Point(1, -1.2), 1.0, 1.0);
            context.DrawRectangle(Brushes.Silver, Outline, new Rect(new Point(-0.3, -0.5), new Point(0.1, -0.2)));
            Label(context, definition.Marking!, new Point(0.15, -1.45), 0.3, Brushes.Black);
            return;
        }
        if (to92)
        {
            context.DrawRectangle(ChipBrush, null, new Rect(new Point(-0.5, -1.6), new Point(2.5, -0.3)), 0.6, 0.6);
            Label(context, definition.Marking!, new Point(-0.3, -1.35), 0.45, Brushes.White);
            return;
        }
        context.DrawRectangle(Brushes.Silver, Outline, new Rect(new Point(-0.6, -3.8), new Point(2.6, -2.6)), 0.1, 0.1);
        context.DrawEllipse(Brushes.DimGray, null, new Point(1, -3.2), 0.3, 0.3);
        context.DrawRectangle(ChipBrush, null, new Rect(new Point(-0.6, -2.6), new Point(2.6, -0.4)));
        Label(context, definition.Marking!, new Point(-0.4, -1.9), 0.55, Brushes.White);
        for (int i = 0; definition.Pins.Count > i; ++i)
        {
            Label(context, definition.Pins[i].Name, new Point(definition.Pins[i].X - 0.4, 0.4), 0.35, Brushes.DimGray);
        }
    }

    /// <summary>A bench power supply: its set voltage, and red (+) and black (−) binding posts.</summary>
    private static void DrawSupply(DrawingContext context, PartInstance part, PartDefinition definition)
    {
        context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xD8, 0xDC, 0xE0)), Outline, Body(definition), 0.4, 0.4);
        context.DrawRectangle(Brushes.Black, null, new Rect(new Point(-1.2, -6.2), new Point(5.2, -3.4)), 0.2, 0.2);
        Label(context, $"{Parameter(part, "volts", 12):0.00} V", new Point(-0.8, -5.9), 1.4, Brushes.LimeGreen);
        Label(context, "DC SUPPLY", new Point(-0.8, -2.6), 0.6, Brushes.DimGray);
        context.DrawEllipse(Brushes.Red, Outline, new Point(0, 0), 0.7, 0.7);
        context.DrawEllipse(Brushes.Black, Outline, new Point(4, 0), 0.7, 0.7);
        context.DrawEllipse(HoleBrush, null, new Point(0, 0), 0.2, 0.2);
        context.DrawEllipse(Brushes.Gray, null, new Point(4, 0), 0.2, 0.2);
        Label(context, "+", new Point(1.0, -0.6), 0.8, Brushes.Red);
        Label(context, "−", new Point(4.9, -0.6), 0.8, Brushes.Black);
    }

    /// <summary>Capacitance as it is written: 100 nF, 10 µF.</summary>
    public static string FormatHenries(double henries) => henries switch
    {
        >= 1e-3 => $"{henries * 1e3:0.###} mH",
        >= 1e-6 => $"{henries * 1e6:0.###} µH",
        _ => $"{henries * 1e9:0.###} nH",
    };

    public static string FormatFarads(double farads) => farads switch
    {
        >= 1e-6 => $"{farads * 1e6:0.###} µF",
        >= 1e-9 => $"{farads * 1e9:0.###} nF",
        _ => $"{farads * 1e12:0.###} pF",
    };

    /// <summary>A trimmer potentiometer: a blue square with its adjusting dial, whose slot points at the wiper's
    /// position (from end 1, lower left, around to end 3, lower right).</summary>
    private static void DrawPotentiometer(DrawingContext context, PartInstance part, PartDefinition definition,
        RunState? run)
    {
        DrawLegs(context, definition);
        context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x2B, 0x5C, 0xB8)), Outline,
            new Rect(new Point(-0.7, -3.4), new Point(2.7, -0.2)), 0.2, 0.2);
        var center = new Point(1, -1.8);
        context.DrawEllipse(Brushes.WhiteSmoke, Outline, center, 1.2, 1.2);
        double position = run?.Potentiometer(part.Id)?.Position ?? Parameter(part, "position", 0.5);
        // The dial turns through 270°: end 1 at 225° (lower left), end 3 at -45° (lower right), screen angles.
        double angle = (225 - 270 * position) * Math.PI / 180;
        var tip = new Point(center.X + Math.Cos(angle), center.Y - Math.Sin(angle));
        context.DrawLine(new Pen(Brushes.Black, 0.25, lineCap: PenLineCap.Round), center, tip);
        Label(context, FormatOhmsShort(Parameter(part, "ohms", 10_000)), new Point(-0.6, -3.35), 0.5, Brushes.White);
    }

    private static string FormatOhmsShort(double ohms) => ohms switch
    {
        >= 1e6 => $"{ohms / 1e6:0.#}M",
        >= 1e3 => $"{ohms / 1e3:0.#}k",
        _ => $"{ohms:0}",
    };

    /// <summary>A tactile pushbutton: a black square body with a round cap.</summary>
    private static void DrawPushbutton(DrawingContext context, PartInstance part, PartDefinition definition,
        RunState? run)
    {
        DrawLegs(context, definition);
        context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x30, 0x30, 0x30)), Outline,
            new Rect(new Point(-0.5, -0.3), new Point(2.5, 3.3)), 0.15, 0.15);
        bool pressed = run?.Pushbutton(part.Id)?.IsPressed ?? false;
        var cap = new Point(1, 1.5);
        if (pressed)
        {
            DrawPressed(context, cap, 0.8);
        }
        else
        {
            context.DrawEllipse(Brushes.Silver, Outline, cap, 0.9, 0.9);
        }
    }

    private static void DrawLegs(DrawingContext context, PartDefinition definition)
    {
        foreach (var pin in definition.Pins)
        {
            context.DrawRectangle(LegBrush, null, new Rect(pin.X - 0.2, pin.Y - 0.2, 0.4, 0.4));
        }
    }

    /// <summary>Segment shapes of the digit, a to g and DP, in the display's coordinates.</summary>
    private static readonly Rect[] SegmentRects =
    [
        new(1.6, -0.9, 3.0, 0.45), new(4.6, -0.5, 0.45, 2.2), new(4.6, 1.9, 0.45, 2.2), new(1.6, 4.0 - 0.1, 3.0, 0.45),
        new(1.15, 1.9, 0.45, 2.2), new(1.15, -0.5, 0.45, 2.2), new(1.6, 1.5, 3.0, 0.45),
    ];

    private static void DrawDigit(DrawingContext context, PartInstance part, PartDefinition definition,
        RunState? run)
    {
        DrawLegs(context, definition);
        context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x30, 0x30, 0x30)), Outline,
            new Rect(new Point(-0.45, -1.4), new Point(6.45, 4.4)), 0.15, 0.15);
        int lit = run?.Digit(part.Id)?.LitSegments ?? 0;
        // The digit reads upright with its pin rows vertical (pins to its left and right), as on the KYX parts, so
        // it is drawn a quarter turn counterclockwise from the part's own axes, about the body's center.
        var center = new Point(3.0, 1.5);
        using var upright = context.PushTransform(Matrix.CreateTranslation(-center.X, -center.Y)
            * Matrix.CreateRotation(-Math.PI / 2) * Matrix.CreateTranslation(center.X, center.Y));
        using (context.PushTransform(Matrix.CreateSkew(-0.12, 0)))
        {
            for (int i = 0; SegmentRects.Length > i; ++i)
            {
                context.DrawRectangle(0 != (lit & 1 << i) ? SegmentOn : SegmentOff, null, SegmentRects[i], 0.2, 0.2);
            }
        }
        context.DrawEllipse(0 != (lit & 0x80) ? SegmentOn : SegmentOff, null, new Point(5.7, 4.0), 0.25, 0.25);
        if ("kyx-3101b" == definition.Type)
        {
            // The KYX-3101B's second decimal point, at the digit's lower left.
            context.DrawEllipse(0 != (lit & 0x100) ? SegmentOn : SegmentOff, null, new Point(0.45, 4.0), 0.25, 0.25);
        }
    }

    /// <summary>Draws a two-lead part between its legs, at the canvas's grid coordinates.</summary>
    public static void DrawTwoLead(DrawingContext context, PartInstance part, PartDefinition definition,
        Point first, Point second, RunState? run)
    {
        if ("dc-motor" != definition.Type)
        {
            context.DrawLine(LeadPen, first, second); // a motor's two leads each run to the motor on their own
        }
        foreach (var point in new[] { first, second })
        {
            context.DrawRectangle(LegBrush, null, new Rect(point.X - 0.17, point.Y - 0.17, 0.34, 0.34));
        }
        var middle = (first + second) / 2;
        var along = second - first;
        double length = Math.Max(0.001, Math.Sqrt(along.X * along.X + along.Y * along.Y));
        double angle = Math.Atan2(along.Y, along.X);
        using var turned = context.PushTransform(Matrix.CreateRotation(angle) * Matrix.CreateTranslation(middle));
        switch (definition.Type)
        {
            case "resistor":
                double body = Math.Min(2.6, Math.Max(1.2, length - 1.0));
                context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xE4, 0xC9, 0x96)), Outline,
                    new Rect(-body / 2, -0.38, body, 0.76), 0.3, 0.3);
                var bands = ResistorBands(Parameter(part, "ohms", 1000));
                for (int i = 0; bands.Length > i; ++i)
                {
                    double x = -body / 2 + body * (0.18 + 0.19 * i) + (3 == i ? body * 0.08 : 0);
                    context.DrawRectangle(new SolidColorBrush(bands[i]), null, new Rect(x, -0.38, body * 0.09, 0.76));
                }
                break;
            case "led":
                var color = LedColor(part);
                var led = run?.Led(part.Id);
                bool on = null != led && led.IsOn;
                if (on)
                {
                    context.DrawEllipse(new SolidColorBrush(color, 0.35), null, new Point(0, 0), 1.4, 1.4);
                }
                var dome = on ? color : Color.FromArgb(0xFF, (byte)(color.R / 2 + 40), (byte)(color.G / 2 + 40),
                    (byte)(color.B / 2 + 40));
                context.DrawEllipse(new SolidColorBrush(dome), Outline, new Point(0, 0), 0.65, 0.65);
                // The flat edge marks the cathode (K), the second leg: the dome is cut off on that side.
                context.DrawRectangle(Brushes.Black, null, new Rect(0.42, -0.55, 0.18, 1.1));
                // A diode arrow pointing from the anode (A) to the cathode (K), and + by the anode.
                var arrow = new StreamGeometry();
                using (var figure = arrow.Open())
                {
                    figure.BeginFigure(new Point(-0.3, -0.3), true);
                    figure.LineTo(new Point(0.15, 0));
                    figure.LineTo(new Point(-0.3, 0.3));
                    figure.EndFigure(true);
                }
                context.DrawGeometry(Brushes.Black, null, arrow);
                context.DrawLine(new Pen(Brushes.Black, 0.09), new Point(0.18, -0.3), new Point(0.18, 0.3));
                Label(context, "+", new Point(-1.05, -0.75), 0.8, Brushes.Black);
                break;
            case CircuitSimulation.Inductor:
                // A choke of the axial kind: a green body with three turns showing.
                context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x5E, 0x8C, 0x61)), Outline, new Rect(-0.7, -0.4, 1.4, 0.8), 0.35, 0.35);
                for (double x = -0.35; 0.4 > x; x += 0.35)
                {
                    context.DrawLine(new Pen(Brushes.SaddleBrown, 0.12), new Point(x, -0.38), new Point(x, 0.38));
                }
                break;
            case "capacitor":
                context.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xE8, 0x9A, 0x30)), Outline, new Point(0, 0),
                    0.55, 0.45);
                break;
            case var _ when "Diodes" == definition.Category:
            {
                // A glass signal diode (orange) or a black rectifier or zener, the band on the cathode (K), the
                // second leg.
                bool glass = "1n4148" == definition.Type;
                double half = Math.Min(1.0, Math.Max(0.5, (length - 1.0) / 2));
                context.DrawRectangle(glass ? new SolidColorBrush(Color.FromRgb(0xE0, 0x80, 0x40), 0.85) : Brushes.Black,
                    Outline, new Rect(-half, -0.3, 2 * half, 0.6), 0.15, 0.15);
                context.DrawRectangle(glass ? Brushes.Black : Brushes.Silver, null,
                    new Rect(half - 0.35, -0.3, 0.2, 0.6));
                break;
            }
            case "dc-motor":
                DrawMotor(context, part, length, run);
                break;
            case "capacitor-electrolytic":
                // A can lying along its leads, the stripe on the negative side.
                context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x20, 0x40, 0x90)), Outline,
                    new Rect(-0.9, -0.6, 1.8, 1.2), 0.3, 0.3);
                context.DrawRectangle(Brushes.LightGray, null, new Rect(0.45, -0.6, 0.3, 1.2));
                break;
        }
    }

    /// <summary>How many times slower than the motor its drawn flag turns, so the eye can follow it.</summary>
    public const double MotorDrawnSlowdown = 100;

    private static readonly IBrush CanBrush = new SolidColorBrush(Color.FromRgb(0xC8, 0xCC, 0xD0));
    private static readonly IBrush EndCapBrush = new SolidColorBrush(Color.FromRgb(0xE8, 0xE0, 0xC8));
    private static readonly IBrush FlagBrush = new SolidColorBrush(Color.FromRgb(0xF0, 0xA0, 0x30));
    private static readonly IBrush FlagBackBrush = new SolidColorBrush(Color.FromRgb(0xA8, 0x70, 0x28));

    /// <summary>
    /// A small DC motor standing on its leads, drawn from the side between its legs (+ first): the red and black leads
    /// up to the terminals in the end cap, the steel can, and the shaft with a tape flag that turns at
    /// 1/<see cref="MotorDrawnSlowdown"/> of the motor's speed, seen slightly from above. While it turns, an arrow
    /// in front of the shaft shows the direction (clockwise seen from the shaft end with current from + to −) and
    /// the can shows the speed.
    /// </summary>
    private static void DrawMotor(DrawingContext context, PartInstance part, double length, RunState? run)
    {
        double half = length / 2;
        context.DrawLine(new Pen(Brushes.Red, 0.14, lineCap: PenLineCap.Round), new Point(-half, 0), new Point(-0.8, -4.8));
        context.DrawLine(new Pen(Brushes.Black, 0.14, lineCap: PenLineCap.Round), new Point(half, 0), new Point(0.8, -4.8));
        Label(context, "+", new Point(-half - 0.9, -1.1), 0.8, Brushes.Red);
        Label(context, "−", new Point(half + 0.3, -1.1), 0.8, Brushes.Black);
        context.DrawRectangle(EndCapBrush, Outline, new Rect(new Point(-1.9, -5.5), new Point(1.9, -4.7)), 0.2, 0.2);
        context.DrawRectangle(CanBrush, Outline, new Rect(new Point(-2.4, -10.1), new Point(2.4, -5.4)), 0.4, 0.4);
        context.DrawRectangle(Brushes.DarkGray, null, new Rect(new Point(-2.4, -9.4), new Point(2.4, -9.2)));
        context.DrawRectangle(Brushes.Gray, Outline, new Rect(new Point(-0.6, -10.5), new Point(0.6, -10.1)));
        var motor = run?.Part<MotorState>(part.Id);
        double rpm = motor?.Rpm ?? 0;
        Label(context, "RF-300", new Point(-1.6, -8.9), 0.7, Brushes.DimGray);
        if (null != motor)
        {
            Label(context, $"{rpm:0}", new Point(-1.6, -7.9), 0.8, Brushes.Black);
            Label(context, "RPM", new Point(-1.6, -6.9), 0.6, Brushes.DimGray);
        }
        // The flag: a strip from the shaft whose tip runs around an ellipse as the shaft turns. Positive turns carry
        // its front (lower) half toward the left, which is clockwise seen from the shaft end.
        double angle = 2 * Math.PI * (motor?.Turns ?? 0) / MotorDrawnSlowdown + Math.PI / 4;
        var hub = new Point(0, -11.6);
        var tip = new Point(hub.X + 1.9 * Math.Cos(angle), hub.Y + 0.5 * Math.Sin(angle));
        bool front = 0 <= Math.Sin(angle);
        var flagPen = new Pen(front ? FlagBrush : FlagBackBrush, 0.45, lineCap: PenLineCap.Flat);
        var shaftPen = new Pen(Brushes.Silver, 0.22, lineCap: PenLineCap.Round);
        if (!front)
        {
            context.DrawLine(flagPen, hub, tip);
        }
        context.DrawLine(shaftPen, new Point(0, -10.5), new Point(0, -12.2));
        if (front)
        {
            context.DrawLine(flagPen, hub, tip);
        }
        if (1 <= Math.Abs(rpm))
        {
            // An arrow along the front of the flag's ellipse, below it, the way the front moves.
            double direction = 0 < rpm ? -1 : 1;
            var arc = new StreamGeometry();
            using (var figure = arc.Open())
            {
                figure.BeginFigure(new Point(-1.4 * direction, -10.9), false);
                figure.QuadraticBezierTo(new Point(0, -10.2), new Point(1.4 * direction, -10.9));
                figure.EndFigure(false);
            }
            var arrowPen = new Pen(Brushes.SeaGreen, 0.12);
            context.DrawGeometry(null, arrowPen, arc);
            var head = new StreamGeometry();
            using (var figure = head.Open())
            {
                var end = new Point(1.4 * direction, -10.9);
                figure.BeginFigure(end, true);
                figure.LineTo(new Point(end.X - 0.5 * direction, end.Y - 0.05));
                figure.LineTo(new Point(end.X - 0.35 * direction, end.Y + 0.4));
                figure.EndFigure(true);
            }
            context.DrawGeometry(Brushes.SeaGreen, null, head);
            Label(context, 0 < rpm ? "CW" : "CCW", new Point(1.7, -11.8), 0.6, Brushes.SeaGreen);
        }
    }

    public static double Parameter(PartInstance part, string name, double fallback) =>
        null != part.Params && part.Params.TryGetValue(name, out var value) &&
        System.Text.Json.JsonValueKind.Number == value.ValueKind
            ? value.GetDouble()
            : fallback;

    public static string Text(PartInstance part, string name, string fallback) =>
        null != part.Params && part.Params.TryGetValue(name, out var value) &&
        System.Text.Json.JsonValueKind.String == value.ValueKind
            ? value.GetString() ?? fallback
            : fallback;

    public static Color LedColor(PartInstance part) => Text(part, "color", "red") switch
    {
        "green" => Color.FromRgb(0x20, 0xD0, 0x40),
        "yellow" => Color.FromRgb(0xF0, 0xD0, 0x20),
        "blue" => Color.FromRgb(0x30, 0x60, 0xFF),
        "white" => Color.FromRgb(0xF4, 0xF4, 0xF4),
        _ => Color.FromRgb(0xF0, 0x20, 0x20),
    };

    private static readonly Color[] BandColors =
    [
        Colors.Black, Color.FromRgb(0x8B, 0x45, 0x13), Colors.Red, Colors.Orange, Colors.Yellow, Colors.Green,
        Colors.Blue, Colors.Violet, Colors.Gray, Colors.White,
    ];

    /// <summary>A resistor's four bands: two digits, the multiplier, and gold for 5 %.</summary>
    public static Color[] ResistorBands(double ohms)
    {
        if (1 > ohms)
        {
            return [Colors.Black, Colors.Black, Colors.Black, Colors.Gold];
        }
        int exponent = (int)Math.Floor(Math.Log10(ohms)) - 1;
        int digits = (int)Math.Round(ohms / Math.Pow(10, exponent));
        if (100 <= digits)
        {
            digits /= 10;
            ++exponent;
        }
        var multiplier = 0 > exponent ? Colors.Gold : BandColors[Math.Min(9, exponent)];
        return [BandColors[digits / 10], BandColors[digits % 10], multiplier, Colors.Gold];
    }

    public static void Label(DrawingContext context, string text, Point origin, double size, IBrush brush)
    {
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Sans, size,
            brush);
        context.DrawText(formatted, origin);
    }

    /// <summary>Text running up the page (or down, below a header), as pin names are printed.</summary>
    private static void Vertical(DrawingContext context, string text, Point origin, double size, bool downward, IBrush? brush = null)
    {
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Sans, size,
            brush ?? Brushes.White);
        var turn = downward
            ? Matrix.CreateRotation(Math.PI / 2) * Matrix.CreateTranslation(origin.X + 0.6, origin.Y)
            : Matrix.CreateRotation(-Math.PI / 2) * Matrix.CreateTranslation(origin.X, origin.Y);
        using (context.PushTransform(turn))
        {
            context.DrawText(formatted, new Point(0, 0));
        }
    }
}
