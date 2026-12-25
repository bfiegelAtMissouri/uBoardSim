// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.App.Drawing;

/// <summary>
/// The schematic view, drawn from the breadboard's nets and never edited apart from where symbols sit: dragging a
/// symbol moves it, and clicking one selects that part. Each pin is labeled with its net's name; pins with the same
/// label are connected. While a design runs, LEDs light and the status bar gives the voltage of the pin under the
/// mouse.
/// </summary>
public sealed class SchematicCanvas : Control, ICustomHitTest
{
    public const double BasePixels = 12;

    private static readonly Typeface Sans = new("fonts:Inter#Inter");
    private static readonly IPen LinePen = new Pen(Brushes.Black, 0.12, lineCap: PenLineCap.Round);
    private static readonly IBrush BodyBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0xFB, 0xEA));
    private static readonly IBrush NetBrush = new SolidColorBrush(Color.FromRgb(0x10, 0x50, 0xA0));
    private static readonly IBrush SupplyBrush = new SolidColorBrush(Color.FromRgb(0xB0, 0x20, 0x20));

    private SchematicLayout? layout;
    private Netlist? nets;
    private Project? project;
    private PartLibrary? library;
    private Point pressScreen;
    private Point pressPlace;
    private Vector panStart;
    private SchematicSymbol? dragging;
    private bool panning;
    private bool moved;
    private PinRef? hoverPin;

    public double Zoom { get; private set; } = 1;

    public Vector Offset { get; private set; } = new(30, 30);

    /// <summary>The running design, or null while editing.</summary>
    public RunState? Run { get; set; }

    /// <summary>The selected part's id, outlined.</summary>
    public string? SelectedId { get; set; }

    public SchematicLayout? Layout => layout;

    /// <summary>Raised when a symbol is clicked, with its part.</summary>
    public event Action<PartInstance>? PartClicked;

    /// <summary>Raised after a symbol is moved, for undo and saving.</summary>
    public event Action? Edited;

    public event Action<string>? Status;

    private double Scale => BasePixels * Zoom;

    public SchematicCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
    }

    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    /// <summary>Draws the schematic of <paramref name="netlist"/>; with no netlist (a broken wire), draws nothing.</summary>
    public void Show(Project shown, PartLibrary parts, Netlist? netlist)
    {
        project = shown;
        library = parts;
        nets = netlist;
        layout = null == netlist ? null : new SchematicLayout(shown, parts, netlist);
        InvalidateVisual();
    }

    public Point ToGrid(Point screen) => new((screen.X - Offset.X) / Scale, (screen.Y - Offset.Y) / Scale);

    public Point ToScreen(Point grid) => new(grid.X * Scale + Offset.X, grid.Y * Scale + Offset.Y);

    public void FitToView()
    {
        if (null == layout || 0 == layout.Symbols.Count || 0 >= Bounds.Width)
        {
            return;
        }
        var bounds = layout.Symbols.Select(SymbolBounds).Aggregate((a, b) => a.Union(b)).Inflate(new Thickness(8, 4));
        Zoom = Math.Clamp(Math.Min(Bounds.Width / bounds.Width, Bounds.Height / bounds.Height) / BasePixels, 0.2, 4);
        Offset = new Vector(-bounds.X * Scale + (Bounds.Width - bounds.Width * Scale) / 2,
            -bounds.Y * Scale + (Bounds.Height - bounds.Height * Scale) / 2);
        InvalidateVisual();
    }

    private Rect SymbolBounds(SchematicSymbol symbol) =>
        new Rect(layout!.Places[symbol.Part.Id], symbol.Size).Inflate(new Thickness(0, 2, 0, 0));

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.White, new Rect(Bounds.Size));
        if (null == layout)
        {
            Text(context, "The schematic needs every wire to end at a pin; see Messages.", new Point(20, 20), 14,
                Brushes.Gray, false);
            return;
        }
        using var view = context.PushTransform(Matrix.CreateScale(Scale, Scale) * Matrix.CreateTranslation(Offset));
        var highlighted = null != hoverPin ? layout.NetName(hoverPin.Value) : null;
        foreach (var symbol in layout.Symbols)
        {
            var at = layout.Places[symbol.Part.Id];
            using (context.PushTransform(Matrix.CreateTranslation(at.X, at.Y)))
            {
                DrawSymbol(context, symbol);
                foreach (var pin in symbol.Pins)
                {
                    var reference = new PinRef(symbol.Part.Id, pin.Name);
                    string? net = layout.NetName(reference);
                    context.DrawLine(LinePen, pin.End, pin.Edge);
                    if (null == net)
                    {
                        // Nothing connects here: an open end.
                        context.DrawLine(new Pen(Brushes.Gray, 0.1), pin.End + new Vector(-0.3, -0.3), pin.End + new Vector(0.3, 0.3));
                        context.DrawLine(new Pen(Brushes.Gray, 0.1), pin.End + new Vector(-0.3, 0.3), pin.End + new Vector(0.3, -0.3));
                        continue;
                    }
                    context.DrawEllipse(Brushes.Black, null, pin.End, 0.15, 0.15);
                    if (null != highlighted && highlighted == net)
                    {
                        context.DrawEllipse(null, new Pen(Brushes.Gold, 0.2), pin.End, 0.5, 0.5);
                    }
                    var brush = net is "GND" or "5V" or "3V3" || net.StartsWith('+') || net.StartsWith('-') ? SupplyBrush : NetBrush;
                    Text(context, net, pin.End + new Vector(pin.LeftSide ? -0.3 : 0.3, -0.45), 0.8, brush, pin.LeftSide);
                }
            }
        }
    }

    private void DrawSymbol(DrawingContext context, SchematicSymbol symbol)
    {
        bool selected = symbol.Part.Id == SelectedId;
        var body = symbol.Body;
        string title = $"{symbol.Part.Id}  {ShortTitle(symbol)}";
        switch (symbol.Kind)
        {
            case "resistor":
            {
                var geometry = new StreamGeometry();
                using (var path = geometry.Open())
                {
                    path.BeginFigure(new Point(2, 1), false);
                    for (int i = 0; 6 > i; ++i)
                    {
                        path.LineTo(new Point(2.33 + i * 0.67, 0 == i % 2 ? 0.4 : 1.6));
                    }
                    path.LineTo(new Point(6, 1));
                    path.EndFigure(false);
                }
                context.DrawGeometry(null, LinePen, geometry);
                Text(context, title, new Point(4, -1.0), 0.7, Brushes.Black, false, true);
                Text(context, MainView.FormatOhms(PartArt.Parameter(symbol.Part, "ohms", 1000)) + " Ω", new Point(4, 2.0),
                    0.7, Brushes.DimGray, false, true);
                break;
            }
            case "led":
            {
                var led = Run?.Led(symbol.Part.Id);
                var color = PartArt.LedColor(symbol.Part);
                var triangle = new StreamGeometry();
                using (var path = triangle.Open())
                {
                    path.BeginFigure(new Point(3.2, 0.1), true);
                    path.LineTo(new Point(4.8, 1));
                    path.LineTo(new Point(3.2, 1.9));
                    path.EndFigure(true);
                }
                context.DrawLine(LinePen, new Point(2, 1), new Point(3.2, 1));
                context.DrawLine(LinePen, new Point(4.8, 1), new Point(6, 1));
                context.DrawGeometry(null != led && led.IsOn ? new SolidColorBrush(color) : Brushes.White, LinePen, triangle);
                context.DrawLine(LinePen, new Point(4.8, 0.1), new Point(4.8, 1.9));
                context.DrawLine(new Pen(Brushes.Black, 0.08), new Point(4.4, -0.2), new Point(5.0, -0.8));
                context.DrawLine(new Pen(Brushes.Black, 0.08), new Point(4.9, 0.0), new Point(5.5, -0.6));
                Text(context, title, new Point(4, -2.0), 0.7, Brushes.Black, false, true);
                break;
            }
            case CircuitSimulation.Inductor:
            {
                context.DrawLine(LinePen, new Point(2, 1), new Point(2.8, 1));
                context.DrawLine(LinePen, new Point(5.2, 1), new Point(6, 1));
                var turns = new StreamGeometry();
                using (var path = turns.Open())
                {
                    path.BeginFigure(new Point(2.8, 1), false);
                    for (int turn = 1; 4 >= turn; ++turn)
                    {
                        path.ArcTo(new Point(2.8 + 0.6 * turn, 1), new Size(0.3, 0.4), 0, false, SweepDirection.Clockwise);
                    }
                    path.EndFigure(false);
                }
                context.DrawGeometry(null, LinePen, turns);
                Text(context, title, new Point(4, -1.0), 0.7, Brushes.Black, false, true);
                Text(context, PartArt.FormatHenries(PartArt.Parameter(symbol.Part, CircuitSimulation.HenriesParam, CircuitSimulation.DefaultHenries)),
                    new Point(4, 1.4), 0.7, Brushes.DimGray, false, true);
                break;
            }
            case "capacitor" or "capacitor-electrolytic":
            {
                bool polarized = "capacitor-electrolytic" == symbol.Part.Type;
                context.DrawLine(LinePen, new Point(2, 1), new Point(3.7, 1));
                context.DrawLine(LinePen, new Point(4.3, 1), new Point(6, 1));
                context.DrawLine(LinePen, new Point(3.7, 0.1), new Point(3.7, 1.9));
                if (polarized)
                {
                    // The negative plate curved, and + marking the positive lead.
                    var plate = new StreamGeometry();
                    using (var path = plate.Open())
                    {
                        path.BeginFigure(new Point(4.6, 0.1), false);
                        path.QuadraticBezierTo(new Point(4.1, 1), new Point(4.6, 1.9));
                        path.EndFigure(false);
                    }
                    context.DrawGeometry(null, LinePen, plate);
                    Text(context, "+", new Point(2.9, -0.2), 0.7, Brushes.Black, false);
                }
                else
                {
                    context.DrawLine(LinePen, new Point(4.3, 0.1), new Point(4.3, 1.9));
                }
                Text(context, title, new Point(4, -1.0), 0.7, Brushes.Black, false, true);
                Text(context, PartArt.FormatFarads(PartArt.Parameter(symbol.Part, "farads", polarized ? 1e-5 : 1e-7)),
                    new Point(4, 2.0), 0.7, Brushes.DimGray, false, true);
                break;
            }
            case "dc-motor":
            {
                // A circle with M, + by the first lead, and the speed while running.
                context.DrawLine(LinePen, new Point(2, 1), new Point(2.8, 1));
                context.DrawLine(LinePen, new Point(5.2, 1), new Point(6, 1));
                context.DrawEllipse(Brushes.White, LinePen, new Point(4, 1), 1.2, 1.2);
                Text(context, "M", new Point(4, 0.45), 1.0, Brushes.Black, false, true);
                Text(context, "+", new Point(2.2, -0.2), 0.7, Brushes.Black, false);
                Text(context, title, new Point(4, -1.6), 0.7, Brushes.Black, false, true);
                if (Run?.Part<MotorState>(symbol.Part.Id) is { } motor)
                {
                    Text(context, $"{motor.Rpm:0} RPM", new Point(4, 2.3), 0.7, Brushes.DimGray, false, true);
                }
                break;
            }
            case "dc-supply":
                // A battery symbol: the long plate is +.
                context.DrawLine(LinePen, new Point(2, 1), new Point(3.7, 1));
                context.DrawLine(LinePen, new Point(4.3, 1), new Point(6, 1));
                context.DrawLine(LinePen, new Point(3.7, -0.2), new Point(3.7, 2.2));
                context.DrawLine(new Pen(Brushes.Black, 0.25), new Point(4.3, 0.5), new Point(4.3, 1.5));
                Text(context, title, new Point(4, -1.6), 0.7, Brushes.Black, false, true);
                Text(context, $"{PartArt.Parameter(symbol.Part, "volts", 12):0.##} V", new Point(4, 2.3), 0.7,
                    Brushes.DimGray, false, true);
                break;
            default:
                context.DrawRectangle(BodyBrush, LinePen, body);
                Text(context, title, new Point(body.X, -1.2), 0.8, Brushes.Black, false);
                foreach (var pin in symbol.Pins)
                {
                    string name = pin.Name.StartsWith("GND", StringComparison.Ordinal) ? "GND"
                        : pin.Name.StartsWith("5V", StringComparison.Ordinal) ? "5V" : pin.Name;
                    Text(context, name, new Point(pin.LeftSide ? body.X + 0.4 : body.Right - 0.4, pin.Edge.Y - 0.42),
                        0.7, Brushes.Black, !pin.LeftSide);
                }
                break;
        }
        if (selected)
        {
            context.DrawRectangle(null, new Pen(Brushes.DodgerBlue, 0.15, new DashStyle([2, 2], 0)),
                new Rect(symbol.Size).Inflate(new Thickness(0.5, 2.2, 0.5, 0.6)));
        }
    }

    private string ShortTitle(SchematicSymbol symbol) => symbol.Part.Type switch
    {
        "resistor" or "led" or "capacitor" or "capacitor-electrolytic" or CircuitSimulation.Inductor or "dc-supply" or "dc-motor" => "",
        "kyx-3102as" => "KYX-3102AS",
        "kyx-3101b" => "KYX-3101B",
        "keypad-4x4" => "keypad",
        "st7789-240x320" => "ST7789V screen",
        _ => symbol.Definition.Marking ?? symbol.Definition.Title,
    };

    private static void Text(DrawingContext context, string text, Point at, double size, IBrush brush, bool rightAligned,
        bool centered = false)
    {
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Sans, size, brush);
        double x = centered ? at.X - formatted.Width / 2 : rightAligned ? at.X - formatted.Width : at.X;
        context.DrawText(formatted, new Point(x, at.Y));
    }

    private SchematicSymbol? SymbolAt(Point grid) => layout?.Symbols.LastOrDefault(symbol =>
        new Rect(layout.Places[symbol.Part.Id], symbol.Size).Inflate(new Thickness(0, 1.5, 0, 0.5)).Contains(grid));

    private PinRef? PinAt(Point grid)
    {
        if (null == layout)
        {
            return null;
        }
        foreach (var symbol in layout.Symbols)
        {
            foreach (var pin in symbol.Pins)
            {
                var end = layout.PinEnd(symbol, pin);
                if (0.8 > Math.Abs(grid.X - end.X) + Math.Abs(grid.Y - end.Y) * 1.5)
                {
                    return new PinRef(symbol.Part.Id, pin.Name);
                }
            }
        }
        return null;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var point = e.GetCurrentPoint(this);
        pressScreen = point.Position;
        panStart = Offset;
        moved = false;
        e.Pointer.Capture(this);
        var grid = ToGrid(point.Position);
        dragging = point.Properties.IsLeftButtonPressed ? SymbolAt(grid) : null;
        panning = null == dragging;
        if (null != dragging)
        {
            pressPlace = layout!.Places[dragging.Part.Id];
            PartClicked?.Invoke(dragging.Part);
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var position = e.GetPosition(this);
        if (3 < Math.Abs(position.X - pressScreen.X) + Math.Abs(position.Y - pressScreen.Y))
        {
            moved = true;
        }
        if (panning && e.GetCurrentPoint(this).Properties is { IsLeftButtonPressed: true } or { IsRightButtonPressed: true })
        {
            Offset = panStart + (position - pressScreen);
        }
        else if (null != dragging && null != project && moved)
        {
            var delta = (position - pressScreen) / Scale;
            project.SchematicPlaces ??= [];
            project.SchematicPlaces[dragging.Part.Id] = new GridPoint((int)Math.Round(pressPlace.X + delta.X),
                (int)Math.Round(pressPlace.Y + delta.Y));
            Show(project, library!, nets);
        }
        var pin = PinAt(ToGrid(position));
        if (pin != hoverPin)
        {
            hoverPin = pin;
            if (null == pin)
            {
                Status?.Invoke("");
            }
            else
            {
                string text = $"{pin}: net {layout?.NetName(pin.Value) ?? "(not connected)"}";
                if (null != Run)
                {
                    text += $", {Run.VoltsText(pin.Value)}";
                }
                Status?.Invoke(text);
            }
        }
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Pointer.Capture(null);
        if (null != dragging && moved)
        {
            Edited?.Invoke();
        }
        dragging = null;
        panning = false;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var screen = e.GetPosition(this);
        double zoom = Math.Clamp(Zoom * Math.Pow(1.15, e.Delta.Y), 0.2, 6);
        double factor = zoom / Zoom;
        Zoom = zoom;
        Offset = new Vector(screen.X - (screen.X - Offset.X) * factor, screen.Y - (screen.Y - Offset.Y) * factor);
        InvalidateVisual();
        e.Handled = true;
    }
}
