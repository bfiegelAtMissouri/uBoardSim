// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace UBoardSim.Ucsim.App.Views;

/// <summary>
/// One character of the 4-character display drawn as a 14-segment display, as Wookie draws it: uppercase letters,
/// digits, and punctuation ($20-$5F). Lowercase letters and control codes show nothing, and bit 7 is ignored, as
/// in Wookie. The segment patterns are uCSim's own.
/// </summary>
public sealed class SegmentCharacter : Control
{
    public static readonly StyledProperty<int> CodeProperty =
        AvaloniaProperty.Register<SegmentCharacter, int>(nameof(Code), 0x20);

    static SegmentCharacter() => AffectsRender<SegmentCharacter>(CodeProperty);

    /// <summary>The byte written to PORTB for this position.</summary>
    public int Code
    {
        get => GetValue(CodeProperty);
        set => SetValue(CodeProperty, value);
    }

    // Segments: the outer rectangle, the split middle bar, the center verticals, the four diagonals, and three dots.
    [Flags]
    private enum Seg
    {
        None = 0,
        Top = 1 << 0, UpperRight = 1 << 1, LowerRight = 1 << 2, Bottom = 1 << 3, LowerLeft = 1 << 4, UpperLeft = 1 << 5,
        MiddleLeft = 1 << 6, MiddleRight = 1 << 7, UpperCenter = 1 << 8, LowerCenter = 1 << 9,
        DiagUpperLeft = 1 << 10, DiagUpperRight = 1 << 11, DiagLowerLeft = 1 << 12, DiagLowerRight = 1 << 13,
        DotUpper = 1 << 14, DotLower = 1 << 15, DotBottom = 1 << 16,
    }

    private const Seg Middle = Seg.MiddleLeft | Seg.MiddleRight;
    private const Seg Center = Seg.UpperCenter | Seg.LowerCenter;
    private const Seg Box = Seg.Top | Seg.UpperRight | Seg.LowerRight | Seg.Bottom | Seg.LowerLeft | Seg.UpperLeft;
    private const Seg Left = Seg.UpperLeft | Seg.LowerLeft;
    private const Seg Right = Seg.UpperRight | Seg.LowerRight;

    /// <summary>Segment patterns for $20-$5F.</summary>
    private static readonly Dictionary<char, Seg> Font = new()
    {
        [' '] = Seg.None,
        ['!'] = Seg.UpperCenter | Seg.DotBottom,
        ['"'] = Seg.UpperLeft | Seg.UpperCenter,
        ['#'] = Right | Seg.Bottom | Middle | Center,
        ['$'] = Seg.Top | Seg.UpperLeft | Middle | Seg.LowerRight | Seg.Bottom | Center,
        ['%'] = Seg.UpperLeft | Seg.LowerRight | Seg.DiagUpperRight | Seg.DiagLowerLeft | Seg.MiddleLeft | Seg.MiddleRight,
        ['&'] = Seg.Top | Seg.DiagUpperLeft | Seg.UpperCenter | Seg.MiddleLeft | Seg.LowerLeft | Seg.Bottom | Seg.DiagLowerRight,
        ['\''] = Seg.UpperCenter,
        ['('] = Seg.DiagUpperRight | Seg.DiagLowerRight,
        [')'] = Seg.DiagUpperLeft | Seg.DiagLowerLeft,
        ['*'] = Middle | Center | Seg.DiagUpperLeft | Seg.DiagUpperRight | Seg.DiagLowerLeft | Seg.DiagLowerRight,
        ['+'] = Middle | Center,
        [','] = Seg.DiagLowerLeft,
        ['-'] = Middle,
        ['.'] = Seg.DotBottom,
        ['/'] = Seg.DiagUpperRight | Seg.DiagLowerLeft,
        ['0'] = Box,
        ['1'] = Right | Seg.DiagUpperRight,
        ['2'] = Seg.Top | Seg.UpperRight | Middle | Seg.LowerLeft | Seg.Bottom,
        ['3'] = Seg.Top | Right | Seg.Bottom | Seg.MiddleRight,
        ['4'] = Seg.UpperLeft | Middle | Right,
        ['5'] = Seg.Top | Seg.UpperLeft | Middle | Seg.LowerRight | Seg.Bottom,
        ['6'] = Seg.Top | Left | Seg.Bottom | Seg.LowerRight | Middle,
        ['7'] = Seg.Top | Right,
        ['8'] = Box | Middle,
        ['9'] = Seg.Top | Right | Seg.Bottom | Seg.UpperLeft | Middle,
        [':'] = Seg.DotUpper | Seg.DotLower,
        [';'] = Seg.DotUpper | Seg.DiagLowerLeft,
        ['<'] = Seg.DiagUpperRight | Seg.DiagLowerRight,
        ['='] = Middle | Seg.Bottom,
        ['>'] = Seg.DiagUpperLeft | Seg.DiagLowerLeft,
        ['?'] = Seg.Top | Seg.UpperRight | Seg.MiddleRight | Seg.LowerCenter,
        ['@'] = Seg.Top | Seg.UpperRight | Seg.MiddleRight | Seg.UpperCenter | Left | Seg.Bottom,
        ['A'] = Seg.Top | Right | Left | Middle,
        ['B'] = Seg.Top | Right | Seg.Bottom | Seg.MiddleRight | Center,
        ['C'] = Seg.Top | Left | Seg.Bottom,
        ['D'] = Seg.Top | Right | Seg.Bottom | Center,
        ['E'] = Seg.Top | Left | Seg.Bottom | Seg.MiddleLeft,
        ['F'] = Seg.Top | Left | Seg.MiddleLeft,
        ['G'] = Seg.Top | Left | Seg.Bottom | Seg.LowerRight | Seg.MiddleRight,
        ['H'] = Left | Right | Middle,
        ['I'] = Seg.Top | Seg.Bottom | Center,
        ['J'] = Right | Seg.Bottom | Seg.LowerLeft,
        ['K'] = Left | Seg.MiddleLeft | Seg.DiagUpperRight | Seg.DiagLowerRight,
        ['L'] = Left | Seg.Bottom,
        ['M'] = Left | Right | Seg.DiagUpperLeft | Seg.DiagUpperRight,
        ['N'] = Left | Right | Seg.DiagUpperLeft | Seg.DiagLowerRight,
        ['O'] = Box,
        ['P'] = Seg.Top | Seg.UpperRight | Left | Middle,
        ['Q'] = Box | Seg.DiagLowerRight,
        ['R'] = Seg.Top | Seg.UpperRight | Left | Middle | Seg.DiagLowerRight,
        ['S'] = Seg.Top | Seg.UpperLeft | Middle | Seg.LowerRight | Seg.Bottom,
        ['T'] = Seg.Top | Center,
        ['U'] = Left | Right | Seg.Bottom,
        ['V'] = Left | Seg.DiagLowerLeft | Seg.DiagUpperRight,
        ['W'] = Left | Right | Seg.DiagLowerLeft | Seg.DiagLowerRight,
        ['X'] = Seg.DiagUpperLeft | Seg.DiagUpperRight | Seg.DiagLowerLeft | Seg.DiagLowerRight,
        ['Y'] = Seg.DiagUpperLeft | Seg.DiagUpperRight | Seg.LowerCenter,
        ['Z'] = Seg.Top | Seg.Bottom | Seg.DiagUpperRight | Seg.DiagLowerLeft,
        ['['] = Seg.Top | Left | Seg.Bottom,
        ['\\'] = Seg.DiagUpperLeft | Seg.DiagLowerRight,
        [']'] = Seg.Top | Right | Seg.Bottom,
        ['^'] = Seg.DiagLowerLeft | Seg.DiagLowerRight,
        ['_'] = Seg.Bottom,
    };

    /// <summary>The segments lit for a byte written to PORTB.</summary>
    private static Seg Pattern(int code)
    {
        char c = (char)(code & 0x7F);
        return Font.TryGetValue(c, out var seg) ? seg : Seg.None;
    }

    private static readonly IPen LitPen = new Pen(new SolidColorBrush(Color.FromRgb(0xFF, 0x3B, 0x1F)), 2.6, lineCap: PenLineCap.Round);
    private static readonly IPen DarkPen = new Pen(new SolidColorBrush(Color.FromRgb(0x3A, 0x14, 0x10)), 2.6, lineCap: PenLineCap.Round);
    private static readonly IBrush LitDot = new SolidColorBrush(Color.FromRgb(0xFF, 0x3B, 0x1F));
    private static readonly IBrush DarkDot = new SolidColorBrush(Color.FromRgb(0x3A, 0x14, 0x10));

    public override void Render(DrawingContext context)
    {
        double w = Bounds.Width, h = Bounds.Height;
        context.FillRectangle(new SolidColorBrush(Color.FromRgb(0x1B, 0x1B, 0x1B)), new Rect(0, 0, w, h), 3);

        double x0 = w * 0.18, x1 = w * 0.82, xc = w / 2, y0 = h * 0.12, y1 = h * 0.88, ym = h / 2, gap = 2.2;
        Seg lit = Pattern(Code);
        void Line(Seg s, double ax, double ay, double bx, double by) =>
            context.DrawLine((lit & s) != 0 ? LitPen : DarkPen, new Point(ax, ay), new Point(bx, by));
        void Dot(Seg s, double x, double y)
        {
            if ((lit & s) != 0) context.FillRectangle(LitDot, new Rect(x - 1.6, y - 1.6, 3.2, 3.2));
            else if (Seg.DotBottom == s) context.FillRectangle(DarkDot, new Rect(x - 1.6, y - 1.6, 3.2, 3.2));
        }

        Line(Seg.Top, x0 + gap, y0, x1 - gap, y0);
        Line(Seg.Bottom, x0 + gap, y1, x1 - gap, y1);
        Line(Seg.MiddleLeft, x0 + gap, ym, xc - gap, ym);
        Line(Seg.MiddleRight, xc + gap, ym, x1 - gap, ym);
        Line(Seg.UpperLeft, x0, y0 + gap, x0, ym - gap);
        Line(Seg.LowerLeft, x0, ym + gap, x0, y1 - gap);
        Line(Seg.UpperRight, x1, y0 + gap, x1, ym - gap);
        Line(Seg.LowerRight, x1, ym + gap, x1, y1 - gap);
        Line(Seg.UpperCenter, xc, y0 + gap, xc, ym - gap);
        Line(Seg.LowerCenter, xc, ym + gap, xc, y1 - gap);
        Line(Seg.DiagUpperLeft, x0 + gap, y0 + gap, xc - gap, ym - gap);
        Line(Seg.DiagUpperRight, x1 - gap, y0 + gap, xc + gap, ym - gap);
        Line(Seg.DiagLowerLeft, xc - gap, ym + gap, x0 + gap, y1 - gap);
        Line(Seg.DiagLowerRight, xc + gap, ym + gap, x1 - gap, y1 - gap);
        Dot(Seg.DotUpper, xc, (y0 + ym) / 2);
        Dot(Seg.DotLower, xc, (ym + y1) / 2);
        Dot(Seg.DotBottom, xc, y1 + (h - y1) / 2);
    }
}
