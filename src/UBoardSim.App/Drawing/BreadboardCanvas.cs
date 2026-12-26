// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Modules;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Components;

namespace UBoardSim.App.Drawing;

/// <summary>
/// The breadboard view: draws the project's parts and wires and edits them with the mouse. A part goes where its
/// legs go: a leg on a breadboard hole is in that hole. While a design runs, the view shows LEDs, digits, and
/// screens, presses keypad keys and the reset button, and names the voltage of the pin under the mouse.
/// </summary>
public sealed class BreadboardCanvas : Control, ICustomHitTest
{
    /// <summary>Pixels per grid unit (0.1 in) at zoom 1.</summary>
    public const double BasePixels = 12;

    /// <summary>How close to a pin or hole, in grid units, the mouse must be to pick it.</summary>
    public const double PickRadius = 0.45;

    /// <summary>How near its middle a socket is picked, which is all of it as drawn, and how near a dragged cable's end goes into one.</summary>
    private const double SocketRadius = 1.0, CableSnapRadius = 2.5;

    private enum Gesture { None, Pan, MovePart, MoveLeg, Wire, PressKey, MoveBend, NewBend, MoveWire }

    private Gesture gesture;
    private Point pressScreen;
    private Point pressGrid;
    private Vector panStart;
    private PartInstance? dragPart;
    private string? dragLeg;
    private GridPoint dragOrigin;
    private Dictionary<string, GridPoint>? dragLegsOrigin;
    private PinRef? wireStart;
    private Wire? bendWire;
    private int bendIndex;
    private (Wire? Wire, int Index, long Ticks) lastBendPress = (null, -1, 0);
    private (string From, string To, List<GridPoint>? Bends)? wireOrigin;
    private Point mouseGrid;
    private (Keypad Keypad, char Key)? pressedKey;
    private PushbuttonState? pressedButton;
    private (IPartControls Controls, int Index)? heldControl;
    private Ft6206? heldTouch;
    private PinRef? heldPin;
    private readonly HashSet<PinRef> touchedPins = [];
    private (UBoardSim.Esp32.Boards.FeatherEsp32S3Tft Board, UBoardSim.Esp32.Boards.FeatherButton Button)? heldFeatherButton;
    private PicoBoard? heldBootsel;
    private (UBoardSim.Circuit.Simulation.CircuitSimulation Simulation, string Id)? heldReset;
    private (UBoardSim.Circuit.Simulation.CircuitSimulation Simulation, string Id)? heldBoot;
    private PinRef? hoverPin;
    private Netlist? netlist;
    private bool moved;

    public Project Project { get; private set; } = new();

    public PartLibrary Library { get; } = PartLibrary.Builtin();

    /// <summary>The running design, or null while editing.</summary>
    public RunState? Run { get; private set; }

    public double Zoom { get; private set; } = 1;

    public Vector Offset { get; private set; } = new(40, 80);

    public PartInstance? SelectedPart { get; private set; }

    public Wire? SelectedWire { get; private set; }

    /// <summary>The color new wires get.</summary>
    public string WireColor { get; set; } = "blue";

    /// <summary>A part type to drop at the next click, or null.</summary>
    public string? Placing { get; private set; }

    /// <summary>The part being pasted: the next click drops a copy of it. Null when <see cref="Placing"/> is a new
    /// part from the list.</summary>
    private PartInstance? pasting;

    /// <summary>The part Cut or Copy took, kept for the app's whole run so Paste can put it in another design.</summary>
    private static PartInstance? clipboardPart;

    /// <summary>The design a copied packaged part was made from, for a design that does not have it yet.</summary>
    private static Project? clipboardPackage;

    /// <summary>Raised after an edit is finished (a drop, a new wire, a deletion), for undo and saving.</summary>
    public event Action? Edited;

    public event Action? SelectionChanged;

    /// <summary>Raised with a line for the status bar: what is under the mouse.</summary>
    public event Action<string>? Status;

    private double Scale => BasePixels * Zoom;

    /// <summary>The whole canvas takes the mouse, drawn on or not.</summary>
    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    public BreadboardCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
    }

    /// <summary>Shows a project, as opened or after an undo.</summary>
    public void SetProject(Project project)
    {
        Project = project;
        if (null != SelectedPart)
        {
            SelectedPart = project.Parts.FirstOrDefault(part => part.Id == SelectedPart.Id);
        }
        SelectedWire = null;
        RebuildNets();
        SelectionChanged?.Invoke();
        InvalidateVisual();
    }

    public void SetRun(RunState? run)
    {
        CancelGesture();
        touchedPins.Clear();
        Run = run;
        InvalidateVisual();
    }

    /// <summary>The nets, or null when the project has a wire to a pin that doesn't exist.</summary>
    public Netlist? Nets => netlist;

    private void RebuildNets()
    {
        try
        {
            netlist = Netlist.Build(Project, Library);
        }
        catch (FormatException)
        {
            netlist = null;
        }
    }

    private void Changed()
    {
        RebuildNets();
        UpdateHover();
        Edited?.Invoke();
        InvalidateVisual();
    }

    /// <summary>The view's turn, scale, and pan: grid coordinates to the control's pixels.</summary>
    private Matrix ViewMatrix => Matrix.CreateRotation(Project.ViewRotation * Math.PI / 180) *
        Matrix.CreateScale(Scale, Scale) * Matrix.CreateTranslation(Offset);

    public Point ToGrid(Point screen) => ViewMatrix.TryInvert(out var inverse) ? screen.Transform(inverse) : screen;

    public Point ToScreen(Point grid) => grid.Transform(ViewMatrix);

    /// <summary>Turns the view a quarter turn clockwise, keeping the middle of the view in place.</summary>
    public void TurnView()
    {
        var middle = ToGrid(Bounds.Center);
        Project.ViewRotation = (Project.ViewRotation + 90) % 360;
        Offset += Bounds.Center - ToScreen(middle);
        Edited?.Invoke();
        InvalidateVisual();
    }

    /// <summary>Zooms and pans so every part is in view.</summary>
    public void FitToView()
    {
        if (0 == Project.Parts.Count || 0 >= Bounds.Width || 0 >= Bounds.Height)
        {
            return;
        }
        var bounds = Project.Parts.Select(PartBounds).Aggregate((a, b) => a.Union(b)).Inflate(2)
            .TransformToAABB(Matrix.CreateRotation(Project.ViewRotation * Math.PI / 180));
        Zoom = Math.Clamp(Math.Min(Bounds.Width / bounds.Width, Bounds.Height / bounds.Height) / BasePixels, 0.2, 6);
        Offset = new Vector(-bounds.X * Scale + (Bounds.Width - bounds.Width * Scale) / 2,
            -bounds.Y * Scale + (Bounds.Height - bounds.Height * Scale) / 2);
        InvalidateVisual();
    }

    /// <summary>A part's outline at the canvas's grid coordinates.</summary>
    public Rect PartBounds(PartInstance part)
    {
        var definition = Library.Definition(part.Type);
        if (PartArt.IsTwoLead(definition))
        {
            var (a, b) = LegPoints(part, definition);
            return new Rect(a, b).Normalize().Inflate(0.8);
        }
        return PartArt.Body(definition, part).TransformToAABB(PartMatrix(part));
    }

    public static Matrix PartMatrix(PartInstance part) =>
        Matrix.CreateRotation(part.Rotation * Math.PI / 180) * Matrix.CreateTranslation(part.X, part.Y);

    private static Point At(GridPoint point) => new(point.X, point.Y);

    private static Point SocketPoint(PartInstance part, CableSocket socket)
    {
        var place = Netlist.SocketPosition(part, socket);
        return new Point(place.X, place.Y);
    }

    private (Point First, Point Second) LegPoints(PartInstance part, PartDefinition definition) =>
        (At(Netlist.PinPosition(part, definition.Pins[0])), At(Netlist.PinPosition(part, definition.Pins[1])));

    private static bool IsBreadboard(PartInstance part) => part.Type.StartsWith("breadboard", StringComparison.Ordinal);

    /// <summary>Parts from the top of the drawing down: everything else above the breadboards.</summary>
    private IEnumerable<PartInstance> TopDown =>
        Project.Parts.AsEnumerable().Reverse().OrderBy(part => IsBreadboard(part) ? 1 : 0);

    /// <summary>Parts in drawing order: breadboards first.</summary>
    private IEnumerable<PartInstance> DrawingOrder => TopDown.Reverse();

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(new SolidColorBrush(Color.FromRgb(0xFA, 0xFA, 0xF7)), new Rect(Bounds.Size));
        using var view = context.PushTransform(ViewMatrix);
        foreach (var part in DrawingOrder)
        {
            DrawPart(context, part);
        }
        foreach (var wire in Project.Wires)
        {
            DrawWire(context, wire, wire == SelectedWire);
        }
        if (null != SelectedWire && null == Run)
        {
            foreach (var bend in SelectedWire.Bends ?? [])
            {
                context.DrawEllipse(Brushes.White, new Pen(Brushes.DodgerBlue, 0.1), At(bend), 0.3, 0.3);
            }
        }
        if (null != SelectedPart && Project.Parts.Contains(SelectedPart))
        {
            context.DrawRectangle(null, new Pen(Brushes.DodgerBlue, 0.12, new DashStyle([2, 2], 0)),
                PartBounds(SelectedPart).Inflate(0.3), 0.3, 0.3);
        }
        if (null != hoverPin && netlist?.FindNet(hoverPin.Value) is { } hoverNet)
        {
            foreach (var pin in hoverNet.Pins)
            {
                if (PinPoint(pin) is { } point)
                {
                    context.DrawEllipse(null, new Pen(Brushes.Gold, 0.12), point, 0.35, 0.35);
                }
            }
        }
        foreach (var pin in null == Run ? [] : touchedPins)
        {
            if (PinPoint(pin) is { } point)
            {
                PartArt.DrawTouched(context, point);
            }
        }
        if (Gesture.Wire == gesture && null != wireStart && PinPoint(wireStart.Value) is { } start)
        {
            if (IsSocket(wireStart.Value))
            {
                var end = WireEndAt(wireStart.Value, mouseGrid);
                foreach (var (socket, place) in SocketsFor(wireStart.Value))
                {
                    context.DrawEllipse(null, new Pen(Brushes.DarkOrange, socket == end ? 0.35 : 0.18), place, 1.35, 1.35);
                }
                var to = null != end && IsSocket(end.Value) && PinPoint(end.Value) is { } socketPlace ? socketPlace : mouseGrid;
                DrawCable(context, CableSocket.IsBattery(wireStart.Value.Pin) ? BatteryCableColors : CableColors, [start, to], false);
            }
            else
            {
                DrawWireLine(context, [start, mouseGrid], WireColor, false);
            }
        }
        if (null != Placing)
        {
            using (context.PushOpacity(0.55))
            {
                DrawPart(context, PlacedPart(Snap(mouseGrid)));
            }
        }
    }

    private static readonly IBrush PinBrush = Brushes.LimeGreen;
    private static readonly IPen PinOutline = new Pen(new SolidColorBrush(Color.FromRgb(0x20, 0x50, 0x20)), 0.05);

    private void DrawPart(DrawingContext context, PartInstance part)
    {
        var definition = Library.Definition(part.Type);
        if (PartArt.IsTwoLead(definition))
        {
            var (a, b) = LegPoints(part, definition);
            PartArt.DrawTwoLead(context, part, definition, a, b, Run);
        }
        else
        {
            using (context.PushTransform(PartMatrix(part)))
            {
                PartArt.Draw(context, part, definition, Run);
                PartArt.DrawSockets(context, definition);
            }
        }
        DrawPins(context, part, definition);
    }

    /// <summary>Marks each of a part's pins in lime green so the places a wire or a hole connects stand out. A
    /// breadboard's holes are not marked: they are where pins go, not pins.</summary>
    private static void DrawPins(DrawingContext context, PartInstance part, PartDefinition definition)
    {
        if (definition.Type.StartsWith("breadboard", StringComparison.Ordinal))
        {
            return;
        }
        foreach (var pin in definition.Pins)
        {
            var point = At(Netlist.PinPosition(part, pin));
            context.DrawRectangle(PinBrush, PinOutline, new Rect(point.X - 0.18, point.Y - 0.18, 0.36, 0.36));
        }
    }

    private static readonly Dictionary<string, Color> WireColors = new()
    {
        ["red"] = Colors.Red, ["black"] = Color.FromRgb(0x20, 0x20, 0x20), ["blue"] = Colors.RoyalBlue,
        ["green"] = Colors.ForestGreen, ["yellow"] = Colors.Gold, ["orange"] = Colors.DarkOrange,
        ["white"] = Colors.WhiteSmoke, ["purple"] = Colors.MediumPurple, ["gray"] = Colors.Gray,
        ["brown"] = Colors.SaddleBrown,
    };

    /// <summary>The wire colors offered, by name.</summary>
    public static IReadOnlyList<string> WireColorNames => [.. WireColors.Keys];

    private void DrawWire(DrawingContext context, Wire wire, bool selected)
    {
        if (PinPoint(SafeParse(wire.From)) is not { } from || PinPoint(SafeParse(wire.To)) is not { } to)
        {
            return;
        }
        var points = new List<Point> { from };
        points.AddRange((wire.Bends ?? []).Select(At));
        points.Add(to);
        if (IsCable(wire))
        {
            DrawCable(context, CableSocket.IsBattery(SafeParse(wire.From).Pin) ? BatteryCableColors : CableColors, points, selected);
        }
        else
        {
            DrawWireLine(context, points, wire.Color, selected);
        }
    }

    /// <summary>Whether a wire is a cable between two sockets.</summary>
    public bool IsCable(Wire wire) => IsSocket(SafeParse(wire.From));

    private bool IsSocket(PinRef pin) => null != SocketAt(pin);

    private CableSocket? SocketAt(PinRef pin) =>
        Project.TryPart(pin.Part) is { } part ? Library.Definition(part.Type).Socket(pin.Pin) : null;

    // A STEMMA QT cable's strands: ground black, power red, SDA blue, SCL yellow.
    private static readonly string[] CableColors = ["black", "red", "blue", "yellow"], BatteryCableColors = ["red", "black"];

    private static void DrawCable(DrawingContext context, string[] colors, IReadOnlyList<Point> points, bool selected)
    {
        if (selected)
        {
            DrawLine(context, points, new Pen(Brushes.DodgerBlue, 1.0, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round));
        }
        for (int strand = 0; colors.Length > strand; ++strand)
        {
            // Side by side, straight across each segment's direction.
            double side = 0.19 * (strand - 0.5 * (colors.Length - 1));
            var shifted = points.Select((point, i) =>
            {
                Vector along = points[Math.Min(i + 1, points.Count - 1)] - points[Math.Max(i - 1, 0)];
                double length = Math.Max(1e-6, along.Length);
                return point + new Vector(-along.Y, along.X) / length * side;
            }).ToList();
            DrawLine(context, shifted, new Pen(new SolidColorBrush(WireColors[colors[strand]]), 0.17, lineJoin: PenLineJoin.Round));
        }
    }

    private static void DrawLine(DrawingContext context, IReadOnlyList<Point> points, IPen pen)
    {
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(points[0], false);
            foreach (var point in points.Skip(1))
            {
                path.LineTo(point);
            }
            path.EndFigure(false);
        }
        context.DrawGeometry(null, pen, geometry);
    }

    private static PinRef SafeParse(string text)
    {
        try
        {
            return PinRef.Parse(text);
        }
        catch (FormatException)
        {
            return new PinRef("", "");
        }
    }

    private static void DrawWireLine(DrawingContext context, IReadOnlyList<Point> points, string color, bool selected)
    {
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(points[0], false);
            foreach (var point in points.Skip(1))
            {
                path.LineTo(point);
            }
            path.EndFigure(false);
        }
        var shade = WireColors.GetValueOrDefault(color, Colors.RoyalBlue);
        context.DrawGeometry(null, new Pen(selected ? Brushes.DodgerBlue : Brushes.Black, selected ? 0.5 : 0.34,
            lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), geometry);
        context.DrawGeometry(null, new Pen(new SolidColorBrush(shade), 0.24, lineCap: PenLineCap.Round,
            lineJoin: PenLineJoin.Round), geometry);
        foreach (var end in new[] { points[0], points[^1] })
        {
            context.DrawEllipse(Brushes.Silver, null, end, 0.14, 0.14);
        }
    }

    /// <summary>Where a pin is, at the canvas's grid coordinates, or null if the part or pin doesn't exist.</summary>
    public Point? PinPoint(PinRef pin)
    {
        var part = Project.TryPart(pin.Part);
        if (null == part)
        {
            return null;
        }
        var definition = Library.Definition(part.Type);
        return definition.HasPin(pin.Pin) ? At(Netlist.PinPosition(part, definition.Pin(pin.Pin))) : definition.Socket(pin.Pin) is { } socket ? SocketPoint(part, socket) : null;
    }

    private static Point Snap(Point grid) => new(Math.Round(grid.X), Math.Round(grid.Y));

    private static GridPoint SnapGrid(Point grid) => new((int)Math.Round(grid.X), (int)Math.Round(grid.Y));

    private static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private static double DistanceToSegment(Point point, Point a, Point b)
    {
        var ab = b - a;
        double lengthSquared = ab.X * ab.X + ab.Y * ab.Y;
        double t = 0 == lengthSquared ? 0 : Math.Clamp(((point - a).X * ab.X + (point - a).Y * ab.Y) / lengthSquared, 0, 1);
        return Distance(point, a + ab * t);
    }

    /// <summary>Why a wire cannot go from one place to another, or null if it can: a cable goes between two sockets, each of
    /// which takes one, and a wire between two pins.</summary>
    private string? WhyNotWire(PinRef from, PinRef to, Wire? moving = null)
    {
        bool cable = IsSocket(from);
        bool battery = (cable && CableSocket.IsBattery(from.Pin)) || (IsSocket(to) && CableSocket.IsBattery(to.Pin));
        if (battery && (cable != IsSocket(to) || CableSocket.IsBattery(from.Pin) != CableSocket.IsBattery(to.Pin)))
        {
            return "A battery's cable goes from its JST plug to a board's JST socket. To wire a battery by hand, use its + and - pins.";
        }
        if (cable != IsSocket(to))
        {
            return "A STEMMA QT cable goes from one QT socket to another. To reach a breadboard, use a STEMMA QT breakout or the board's header pins.";
        }
        if (!cable)
        {
            return null;
        }
        if (from.Part == to.Part)
        {
            return "Both sockets are on one board, where they are joined already.";
        }
        if (battery && Project.Part(from.Part).Type == Project.Part(to.Part).Type && UBoardSim.Circuit.Simulation.CircuitSimulation.LithiumBattery == Project.Part(to.Part).Type)
        {
            return "Two batteries' plugs do not fit each other. Drag from a battery to a board's JST socket.";
        }
        string[] ends = [from.ToString(), to.ToString()];
        return Project.Wires.Find(wire => moving != wire && (ends.Contains(wire.From) || ends.Contains(wire.To))) is null
            ? null : battery ? "A JST cable is in it already." : "That QT socket has a cable in it already.";
    }

    private bool HitsBody(PartInstance part, Point grid)
    {
        var definition = Library.Definition(part.Type);
        if (PartArt.IsTwoLead(definition))
        {
            var (a, b) = LegPoints(part, definition);
            return 0.5 > DistanceToSegment(grid, a, b);
        }
        return PartMatrix(part).TryInvert(out var inverse) && PartArt.Body(definition, part).Contains(grid.Transform(inverse));
    }

    /// <summary>The pin of <paramref name="part"/> nearest <paramref name="grid"/>, within the pick radius, or else the socket there.</summary>
    private PinDefinition? PinNear(PartInstance part, Point grid)
    {
        PinDefinition? Nearest(IEnumerable<(PinDefinition Pin, Point Place)> places, double radius) => places
            .Select(place => (place.Pin, Distance: Distance(grid, place.Place)))
            .Where(candidate => radius > candidate.Distance)
            .OrderBy(candidate => candidate.Distance)
            .Select(candidate => candidate.Pin)
            .FirstOrDefault();
        var definition = Library.Definition(part.Type);
        return Nearest(definition.Pins.Select(pin => (pin, At(Netlist.PinPosition(part, pin)))), PickRadius)
            ?? Nearest(definition.Sockets.Select(socket => (socket.End, SocketPoint(part, socket))), SocketRadius);
    }

    /// <summary>The sockets that a cable from <paramref name="start"/> can go to, and their places; none if it is no socket.</summary>
    private IEnumerable<(PinRef Socket, Point Place)> SocketsFor(PinRef start) => !IsSocket(start) ? [] :
        from part in Project.Parts
        from socket in Library.Definition(part.Type).Sockets
        let end = new PinRef(part.Id, socket.Name)
        where end != start && WhyNotWire(start, end) is null
        select (end, SocketPoint(part, socket));

    /// <summary>Where a wire from <paramref name="start"/> ends when it is let go at <paramref name="grid"/>: a cable finds a socket near there.</summary>
    private PinRef? WireEndAt(PinRef start, Point grid)
    {
        var near = SocketsFor(start).Where(end => CableSnapRadius > Distance(grid, end.Place)).OrderBy(end => Distance(grid, end.Place)).Take(1).ToList();
        return 0 < near.Count ? near[0].Socket : PinAt(grid);
    }

    /// <summary>The pin or hole under the mouse: a part's own pins first, then breadboard holes.</summary>
    public PinRef? PinAt(Point grid)
    {
        foreach (var part in TopDown)
        {
            if (PinNear(part, grid) is { } pin)
            {
                return new PinRef(part.Id, pin.Name);
            }
        }
        return null;
    }

    private Wire? WireAt(Point grid) => WireSegmentAt(grid)?.Wire;

    /// <summary>The wire under the mouse and the index of the segment hit (0 from the wire's start).</summary>
    private (Wire Wire, int Segment)? WireSegmentAt(Point grid)
    {
        foreach (var wire in Enumerable.Reverse(Project.Wires))
        {
            if (PinPoint(SafeParse(wire.From)) is not { } from || PinPoint(SafeParse(wire.To)) is not { } to)
            {
                continue;
            }
            var points = new List<Point> { from };
            points.AddRange((wire.Bends ?? []).Select(At));
            points.Add(to);
            for (int i = 0; points.Count - 1 > i; ++i)
            {
                if (0.3 > DistanceToSegment(grid, points[i], points[i + 1]))
                {
                    return (wire, i);
                }
            }
        }
        return null;
    }

    /// <summary>The bend of the selected wire under the mouse, or -1.</summary>
    private int BendAt(Point grid)
    {
        var bends = SelectedWire?.Bends;
        if (null == bends)
        {
            return -1;
        }
        for (int i = 0; bends.Count > i; ++i)
        {
            if (0.4 > Distance(grid, At(bends[i])))
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>Whether a leg sits in a hole of another part (a breadboard hole or a board socket).</summary>
    private bool InHole(PartInstance part, PinDefinition pin)
    {
        var point = Netlist.PinPosition(part, pin);
        foreach (var other in Project.Parts)
        {
            if (other == part)
            {
                continue;
            }
            foreach (var hole in Library.Definition(other.Type).Pins)
            {
                if (PinContact.Hole == hole.Contact && point == Netlist.PinPosition(other, hole))
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>The design of a packaged part type, from the user's parts, for a placed part to carry.</summary>
    public Func<string, Project?>? PackageSource { get; set; }

    /// <summary>Starts placing a new part of <paramref name="type"/>: it follows the mouse until a click drops it.</summary>
    public void BeginPlacing(string type)
    {
        if (null != Run)
        {
            Status?.Invoke("Stop the simulation to change the design.");
            return;
        }
        Placing = type;
        pasting = null;
        Focus();
        InvalidateVisual();
    }

    /// <summary>A new part at <paramref name="at"/>, with an id not yet used and its default settings.</summary>
    public PartInstance NewPart(string type, Point at)
    {
        string prefix = type switch
        {
            "resistor" => "r",
            "led" => "led",
            "capacitor" or "capacitor-electrolytic" => "c",
            "dc-supply" => "ps",
            "arduino-uno-r3" => "uno",
            "arduino-mega-2560" => "mega",
            "arduino-nano" or "arduino-nano-every" or "arduino-nano-esp32" => "nano",
            "raspberry-pi-pico" or "raspberry-pi-pico-2" => "pico",
            "seeed-xiao-esp32c3" => "xiao",
            CircuitSimulation.Inductor => "l",
            _ when VirtualDips.Is(type) => "u",
            CircuitSimulation.Crystal => "y",
            CircuitSimulation.QspiFlashChip => "flash",
            CircuitSimulation.UsbConnector => "usb",
            CircuitSimulation.LithiumBattery => "bat",
            CircuitSimulation.JstConnector => "jst",
            CircuitSimulation.Lsm6dsr => "sensor",
            "keypad-4x4" => "keypad",
            "potentiometer" => "pot",
            "pushbutton" => "sw",
            "st7789-240x320" => "screen",
            "kyx-3102as" or "kyx-3101b" => "digit",
            "slide-switch" or "dip-switch-8" => "sw",
            "slide-potentiometer" => "pot",
            "analog-joystick" => "joystick",
            "rotary-encoder" => "encoder",
            "rgb-led" => "rgb",
            "led-bar-graph" => "bar",
            "buzzer" => "bz",
            "speaker" => "speaker",
            "max4466" or "max9814" or "sph0645" or "mp34dt01" => "mic",
            "pam8302" or "max98357" => "amp",
            "ov5640" => "camera",
            "relay-module" or "relay-dpdt" => "relay",
            "clock-generator" => "clk",
            "can-pal" => "can",
            StemmaBreakout.Type => "qt",
            "text" => "text",
            "photoresistor-sensor" or "ntc-temperature-sensor" or "gas-sensor" or "pir-motion-sensor" => "sensor",
            _ when type.StartsWith("gate-", StringComparison.Ordinal) => "gate",
            "mux-2" => "mux",
            "flip-flop-d" or "flip-flop-dsr" => "ff",
            "lcd1602" or "lcd2004" or "lcd1602-i2c" or "lcd2004-i2c" => "lcd",
            "ssd1306" or "sh1107" => "oled",
            "ds1307" => "rtc",
            "mpu6050" or "bmp180" or "bme280" or "lsm6dsox" or "vl53l1x" or "pmsa003i" or "ltr390" => "sensor",
            "max7219-matrix" => "matrix",
            "nokia5110" or "ili9341" or "ili9341-cap-touch" or "epaper-29" => "screen",
            "microsd" => "sd",
            "rfid-rc522" => "rfid",
            "hc-sr04" or "dht22" or "ds18b20" or "hx711" => "sensor",
            "neopixel" or "led-ring" or "neopixel-matrix" => "pixels",
            "tm1637-7segment" => "display",
            "ir-receiver" => "ir",
            "ir-remote" => "remote",
            "servo" => "servo",
            "a4988" => "driver",
            "stepper-motor" or "dc-motor" => "motor",
            "drv2605l" => "haptic",
            _ when type.StartsWith("part-", StringComparison.Ordinal) => "part",
            _ when type.StartsWith("breadboard", StringComparison.Ordinal) => "bb",
            _ => "u",
        };
        int number = 1;
        while (null != Project.TryPart($"{prefix}{number}"))
        {
            ++number;
        }
        var part = new PartInstance { Id = $"{prefix}{number}", Type = type, X = (int)at.X, Y = (int)at.Y };
        var definition = Library.Definition(type);
        if (definition.FlexibleLeads)
        {
            part.Legs = definition.Pins.ToDictionary(pin => pin.Name, pin => new GridPoint(part.X + pin.X, part.Y + pin.Y));
        }
        part.Params = type switch
        {
            "resistor" => new Dictionary<string, JsonElement> { ["ohms"] = Project.Value(330) },
            "led" => new Dictionary<string, JsonElement> { ["color"] = Project.Value("red") },
            CircuitSimulation.Inductor => new Dictionary<string, JsonElement>
            {
                [CircuitSimulation.HenriesParam] = Project.Value(CircuitSimulation.DefaultHenries),
                [CircuitSimulation.WindingOhmsParam] = Project.Value(CircuitSimulation.DefaultWindingOhms),
            },
            "capacitor" => new Dictionary<string, JsonElement> { ["farads"] = Project.Value(1e-7) },
            "capacitor-electrolytic" => new Dictionary<string, JsonElement> { ["farads"] = Project.Value(1e-5) },
            "dc-supply" => new Dictionary<string, JsonElement> { ["volts"] = Project.Value(12) },
            "potentiometer" => new Dictionary<string, JsonElement>
            {
                ["ohms"] = Project.Value(10_000), ["position"] = Project.Value(0.5),
            },
            _ when ModuleCatalog.Find(type) is { } module => ModuleParams(module),
            _ => null,
        };
        return part;
    }

    /// <summary>A module's settings and its stored controls at their defaults; null when it has none.</summary>
    private static Dictionary<string, JsonElement>? ModuleParams(ModuleSpec module)
    {
        var values = new Dictionary<string, JsonElement>();
        foreach (var (name, value) in module.Settings)
        {
            values[name] = value is string text ? Project.Value(text) : Project.Value((double)value);
        }
        foreach (var control in module.Controls.Where(control => ControlKind.Momentary != control.Kind))
        {
            values[control.Param] = Project.Value(control.Default);
        }
        return 0 == values.Count ? null : values;
    }

    /// <summary>Raised when the wheel turns a potentiometer while the design runs, with its new position.</summary>
    public event Action<PartInstance, double>? PotentiometerTurned;

    public void Select(PartInstance? part, Wire? wire = null)
    {
        SelectedPart = part;
        SelectedWire = wire;
        SelectionChanged?.Invoke();
        InvalidateVisual();
    }

    /// <summary>Deletes the selected part, with the wires to its pins, or the selected wire.</summary>
    public void DeleteSelection()
    {
        CrashLog.Note($"delete part {SelectedPart?.Id ?? "none"}, wire {SelectedWire?.From ?? "none"} to {SelectedWire?.To ?? ""}");
        if (null != Run)
        {
            return;
        }
        if (null != SelectedPart)
        {
            string id = SelectedPart.Id;
            Project.Parts.Remove(SelectedPart);
            Project.Wires.RemoveAll(wire => SafeParse(wire.From).Part == id || SafeParse(wire.To).Part == id);
        }
        else if (null != SelectedWire)
        {
            Project.Wires.Remove(SelectedWire);
        }
        else
        {
            return;
        }
        Select(null);
        Changed();
    }

    /// <summary>Copies the selected part, with its settings, turn, legs, and program, for <see cref="Paste"/>. Wires
    /// are not copied: they belong to the places they join.</summary>
    public bool CopySelection()
    {
        CrashLog.Note($"copy part {SelectedPart?.Id ?? "none"}");
        if (null == SelectedPart)
        {
            Status?.Invoke("Select a part to copy.");
            return false;
        }
        clipboardPart = CopyOf(SelectedPart, SelectedPart.Id, 0, 0);
        clipboardPackage = (Project.Packages ?? []).FirstOrDefault(design => design.Package?.Type == SelectedPart.Type)
            is { } design ? Project.FromJson(design.ToJson()) : null;
        Status?.Invoke($"Copied {SelectedPart.Id}.");
        return true;
    }

    /// <summary>Copies the selected part, then deletes it with the wires to its pins.</summary>
    public void CutSelection()
    {
        if (null != Run)
        {
            Status?.Invoke("Stop the simulation to change the design.");
            return;
        }
        string? id = SelectedPart?.Id;
        if (CopySelection())
        {
            DeleteSelection();
            Status?.Invoke($"Cut {id}.");
        }
    }

    /// <summary>Starts placing a copy of the part Cut or Copy took: it follows the mouse until a click drops it, with
    /// an id not yet used.</summary>
    public void Paste()
    {
        CrashLog.Note($"paste part {clipboardPart?.Id ?? "none"}");
        if (null == clipboardPart)
        {
            Status?.Invoke("Nothing to paste: copy or cut a part first.");
            return;
        }
        if (null != Run)
        {
            Status?.Invoke("Stop the simulation to change the design.");
            return;
        }
        Placing = clipboardPart.Type;
        pasting = clipboardPart;
        Focus();
        Status?.Invoke($"Click to place the copy of {clipboardPart.Id}; Esc cancels.");
        InvalidateVisual();
    }

    /// <summary>The part the next click drops at <paramref name="at"/>: a copy of the pasted part, or a new part of
    /// <see cref="Placing"/>'s type.</summary>
    private PartInstance PlacedPart(Point at)
    {
        if (null == pasting)
        {
            return NewPart(Placing!, at);
        }
        string id = NewPart(pasting.Type, at).Id;
        return CopyOf(pasting, id, (int)at.X - pasting.X, (int)at.Y - pasting.Y);
    }

    /// <summary>A copy of <paramref name="part"/> named <paramref name="id"/>, moved by (<paramref name="dx"/>,
    /// <paramref name="dy"/>) grid steps, legs and all.</summary>
    private static PartInstance CopyOf(PartInstance part, string id, int dx, int dy) => new()
    {
        Id = id,
        Type = part.Type,
        X = part.X + dx,
        Y = part.Y + dy,
        Rotation = part.Rotation,
        Legs = part.Legs?.ToDictionary(leg => leg.Key, leg => new GridPoint(leg.Value.X + dx, leg.Value.Y + dy)),
        Params = null == part.Params ? null : new Dictionary<string, JsonElement>(part.Params),
        Program = part.Program,
    };

    /// <summary>Turns the selected part 90° clockwise about its first pin. Two-lead parts are turned by moving a leg.</summary>
    public void RotateSelection()
    {
        CrashLog.Note($"rotate part {SelectedPart?.Id ?? "none"}");
        if (null == Run && null != SelectedPart && !Library.Definition(SelectedPart.Type).FlexibleLeads)
        {
            SelectedPart.Rotation = (SelectedPart.Rotation + 90) % 360;
            Changed();
        }
    }

    /// <summary>
    /// Moves <paramref name="wire"/> by (<paramref name="dx"/>, <paramref name="dy"/>) grid steps: its bends move, and
    /// each end goes to the pin or hole at its new place. When an end would land on no pin or hole, or both ends on
    /// the same one, the wire stays where it is and the result is false.
    /// </summary>
    public bool MoveWire(Wire wire, int dx, int dy)
    {
        if (0 == dx && 0 == dy) return true;
        if (PinPoint(SafeParse(wire.From)) is not { } from || PinPoint(SafeParse(wire.To)) is not { } to) return false;
        var offset = new Vector(dx, dy);
        if (PinAt(from + offset) is not { } newFrom || PinAt(to + offset) is not { } newTo || newFrom == newTo || null != WhyNotWire(newFrom, newTo, wire)) return false;
        wire.From = newFrom.ToString();
        wire.To = newTo.ToString();
        wire.Bends = wire.Bends?.Select(bend => new GridPoint(bend.X + dx, bend.Y + dy)).ToList();
        return true;
    }

    /// <summary>Moves the selected wire (see <see cref="MoveWire"/>) or part one step, as the arrow keys do; false
    /// when nothing moved.</summary>
    public bool NudgeSelection(int dx, int dy)
    {
        if (null != SelectedWire) return MoveWire(SelectedWire, dx, dy);
        if (null == SelectedPart) return false;
        SelectedPart.X += dx;
        SelectedPart.Y += dy;
        if (null != SelectedPart.Legs)
            SelectedPart.Legs = SelectedPart.Legs.ToDictionary(pair => pair.Key, pair => new GridPoint(pair.Value.X + dx, pair.Value.Y + dy));
        return true;
    }

    /// <summary>Leaves the button or key under the mouse down, so that several can be: the next click without Shift lets it go.
    /// </summary>
    private void KeepPressed()
    {
        if (null == pressedKey && null == pressedButton && null == heldControl && null == heldFeatherButton && null == heldBootsel && null == heldReset && null == heldBoot && null == heldPin)
        {
            return;
        }
        pressedKey = null;
        pressedButton = null;
        heldControl = null;
        heldFeatherButton = null;
        heldBootsel = null;
        heldReset = null;
        heldBoot = null;
        heldPin = null;
        Status?.Invoke("Held down. Click it without Shift to let it go.");
    }

    private void CancelGesture()
    {
        if (null != pressedKey)
        {
            pressedKey.Value.Keypad.Release(pressedKey.Value.Key);
            pressedKey = null;
        }
        if (null != pressedButton)
        {
            pressedButton.Release();
            pressedButton = null;
            InvalidateVisual();
        }
        if (null != heldControl)
        {
            heldControl.Value.Controls.Set(heldControl.Value.Index, 0);
            heldControl = null;
            InvalidateVisual();
        }
        if (null != heldTouch)
        {
            heldTouch.Touch = null;
            heldTouch = null;
        }
        if (null != heldPin)
        {
            Run?.Simulation.Touch(heldPin.Value, false);
            touchedPins.Remove(heldPin.Value);
            heldPin = null;
        }
        if (null != heldFeatherButton)
        {
            heldFeatherButton.Value.Board.SetButton(heldFeatherButton.Value.Button, false);
            heldFeatherButton = null;
        }
        if (null != heldBootsel)
        {
            heldBootsel.Bootsel = false;
            heldBootsel = null;
            InvalidateVisual();
        }
        if (null != heldReset)
        {
            heldReset.Value.Simulation.HoldReset(heldReset.Value.Id, false);
            heldReset = null;
            InvalidateVisual();
        }
        if (null != heldBoot)
        {
            heldBoot.Value.Simulation.HoldBoot(heldBoot.Value.Id, false);
            heldBoot = null;
            InvalidateVisual();
        }
        gesture = Gesture.None;
        wireStart = null;
        dragPart = null;
        bendWire = null;
        wireOrigin = null;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var point = e.GetCurrentPoint(this);
        pressScreen = point.Position;
        pressGrid = ToGrid(point.Position);
        CrashLog.Note($"breadboard press at grid ({pressGrid.X:0.##}, {pressGrid.Y:0.##}), " +
            $"{(point.Properties.IsLeftButtonPressed ? "left" : "other")} button, placing {Placing ?? "nothing"}, " +
            $"running {null != Run}, selected part {SelectedPart?.Id ?? "none"}");
        mouseGrid = pressGrid;
        moved = false;
        panStart = Offset;
        e.Pointer.Capture(this);
        if (!point.Properties.IsLeftButtonPressed)
        {
            gesture = Gesture.Pan;
            return;
        }
        if (null != Run)
        {
            PressWhileRunning(pressGrid);
            return;
        }
        if (null != Placing)
        {
            var part = PlacedPart(Snap(pressGrid));
            CrashLog.Note($"place part {part.Id} ({part.Type}) at ({part.X}, {part.Y})");
            Project.Parts.Add(part);
            Placing = null;
            // A packaged part brings a copy of its design, so the file opens anywhere.
            if ((PackageSource?.Invoke(part.Type) ?? (null != pasting ? clipboardPackage : null)) is { } design &&
                !(Project.Packages ?? []).Any(other => other.Package?.Type == part.Type))
            {
                (Project.Packages ??= []).Add(Project.FromJson(design.ToJson()));
            }
            pasting = null;
            Select(part);
            Changed();
            return;
        }
        // Wires lie on top: a bend of the selected wire, then a wire (away from any pin, where a new wire starts).
        if (BendAt(pressGrid) is var bend and >= 0)
        {
            // A second press on the same bend within half a second removes it.
            long now = Environment.TickCount64;
            bool second = 2 <= e.ClickCount || (lastBendPress.Wire == SelectedWire && lastBendPress.Index == bend &&
                500 > now - lastBendPress.Ticks);
            lastBendPress = (SelectedWire, bend, now);
            if (second)
            {
                lastBendPress = (null, -1, 0);
                SelectedWire!.Bends!.RemoveAt(bend);
                if (0 == SelectedWire.Bends.Count)
                {
                    SelectedWire.Bends = null;
                }
                Changed();
                return;
            }
            bendWire = SelectedWire;
            bendIndex = bend;
            gesture = Gesture.MoveBend;
            return;
        }
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if ((shift || null == PinAt(pressGrid)) && WireSegmentAt(pressGrid) is { } hit)
        {
            Select(null, hit.Wire);
            if (shift)
            {
                // Shift and drag moves the whole wire.
                wireOrigin = (hit.Wire.From, hit.Wire.To, hit.Wire.Bends?.ToList());
                bendWire = hit.Wire;
                gesture = Gesture.MoveWire;
                return;
            }
            bendWire = hit.Wire;
            bendIndex = hit.Segment;
            gesture = Gesture.NewBend;
            return;
        }
        foreach (var part in TopDown.Where(part => !IsBreadboard(part)))
        {
            var pin = PinNear(part, pressGrid);
            if (null == pin && !HitsBody(part, pressGrid))
            {
                continue;
            }
            var definition = Library.Definition(part.Type);
            Select(part);
            if (definition.FlexibleLeads && null != pin)
            {
                BeginLegDrag(part, pin.Name);
            }
            else if (null != pin && (PinContact.Leg != pin.Contact || !InHole(part, pin)))
            {
                BeginWire(new PinRef(part.Id, pin.Name));
            }
            else
            {
                BeginPartDrag(part);
            }
            return;
        }
        foreach (var board in TopDown.Where(IsBreadboard))
        {
            if (PinNear(board, pressGrid) is { } hole)
            {
                Select(null);
                BeginWire(new PinRef(board.Id, hole.Name));
                return;
            }
            if (HitsBody(board, pressGrid))
            {
                Select(board);
                BeginPartDrag(board);
                return;
            }
        }
        Select(null);
        gesture = Gesture.Pan;
    }

    private void BeginLegDrag(PartInstance part, string leg)
    {
        var definition = Library.Definition(part.Type);
        part.Legs ??= definition.Pins.ToDictionary(pin => pin.Name, pin => Netlist.PinPosition(part, pin));
        dragPart = part;
        dragLeg = leg;
        gesture = Gesture.MoveLeg;
    }

    private void BeginWire(PinRef start)
    {
        wireStart = start;
        gesture = Gesture.Wire;
    }

    private void BeginPartDrag(PartInstance part)
    {
        dragPart = part;
        dragOrigin = new GridPoint(part.X, part.Y);
        dragLegsOrigin = null == part.Legs ? null : new Dictionary<string, GridPoint>(part.Legs);
        gesture = Gesture.MovePart;
    }

    private void PressWhileRunning(Point grid)
    {
        foreach (var part in TopDown)
        {
            if (!HitsBody(part, grid) || !PartMatrix(part).TryInvert(out var inverse))
            {
                continue;
            }
            if (!IsBreadboard(part) && SelectedPart != part)
            {
                Select(part); // its properties have the controls that work while the design runs
            }
            if (PressPart(part, grid.Transform(inverse)))
            {
                return;
            }
            break;
        }
        // A finger on a pin, or on a hole that leads to it: an ESP32-S3's touch pads feel it.
        if (PinAt(grid) is { } pin && true == Run?.Simulation.Touch(pin, true))
        {
            heldPin = pin;
            touchedPins.Add(pin);
            gesture = Gesture.PressKey;
            Status?.Invoke($"Touching {pin}.");
            InvalidateVisual();
            return;
        }
        gesture = Gesture.Pan;
    }

    /// <summary>The part of a packaged part's front panel under <paramref name="local"/> (in the packaged part's
    /// coordinates), as the running design knows it, and the point in that part's own coordinates.</summary>
    private (PartInstance Part, Point Local)? PanelPartAt(PartInstance package, Point local)
    {
        if (PartArt.PanelOf(Library.Definition(package.Type)) is not { } panel)
        {
            return null;
        }
        var inDesign = local - panel.Offset;
        foreach (var inner in panel.Parts.Where(inner => "text" != inner.Type).Reverse())
        {
            if (panel.BoundsOf(inner).Contains(inDesign) && panel.MatrixOf(inner).TryInvert(out var inverse))
            {
                return (PartArt.PanelPart(package, inner), inDesign.Transform(inverse));
            }
        }
        return null;
    }

    /// <summary>A click on a running part at <paramref name="local"/>, its own coordinates; false when the click is
    /// not on something that responds.</summary>
    private bool PressPart(PartInstance part, Point local)
    {
        if (PanelPartAt(part, local) is { } inside)
        {
            return PressPart(inside.Part, inside.Local);
        }
        if ("keypad-4x4" == part.Type && Run?.Keypad(part.Id) is { } keypad)
        {
            for (int row = 0; 4 > row; ++row)
            {
                for (int column = 0; 4 > column; ++column)
                {
                    if (PartArt.KeypadKey(row, column).Contains(local))
                    {
                        char key = keypad.Layout[row, column];
                        keypad.Press(key);
                        pressedKey = (keypad, key);
                        gesture = Gesture.PressKey;
                        InvalidateVisual();
                        return true;
                    }
                }
            }
        }
        if (Run?.Simulation.TouchScreen(part.Id) is { } touch && PartArt.TftGlass.Contains(local))
        {
            // The touch controller's coordinates run from the glass's opposite corner (see Ft6206).
            var glass = PartArt.TftGlass;
            int x = Math.Clamp((int)((local.X - glass.X) / glass.Width * 240), 0, 239);
            int y = Math.Clamp((int)((local.Y - glass.Y) / glass.Height * 320), 0, 319);
            touch.Touch = (239 - x, 319 - y);
            heldTouch = touch;
            gesture = Gesture.PressKey;
            return true;
        }
        if (Run?.Part<UBoardSim.Esp32.Boards.FeatherSession>(part.Id) is { } feather)
        {
            if (PartArt.FeatherReset(part.Type).Contains(local))
            {
                return HoldReset(part);
            }
            if (PartArt.FeatherUsb.Contains(local) && Run.Simulation.BoardCables.TryGetValue(part.Id, out var usb))
            {
                usb.Set(0, usb.PluggedIn ? 0 : 1);
                CableMoved?.Invoke(part, usb.PluggedIn);
                InvalidateVisual();
                return true;
            }
            var buttons = feather.Board.Layout.Buttons;
            for (int index = 0; buttons.Count > index; ++index)
            {
                if (PartArt.FeatherButton(part.Type, index).Contains(local))
                {
                    feather.Board.SetButton(buttons[index], true);
                    heldFeatherButton = (feather.Board, buttons[index]);
                    gesture = Gesture.PressKey;
                    return true;
                }
            }
        }
        if (PicoParts.IsBoard(part.Type) && Run?.Part<PicoBoard>(part.Id) is { } pico && PartArt.PicoBootsel.Contains(local))
        {
            pico.Bootsel = true;
            heldBootsel = pico;
            gesture = Gesture.PressKey;
            InvalidateVisual();
            return true;
        }
        if (Run?.Part<UBoardSim.Esp32.Boards.ArduinoNanoEsp32>(part.Id) is not null && PartArt.NanoEsp32Reset.Contains(local))
        {
            return HoldReset(part);
        }
        if (UBoardSim.Circuit.Boards.EspParts.IsXiao(part.Type))
        {
            if (PartArt.XiaoReset.Contains(local))
            {
                return HoldReset(part);
            }
            if (PartArt.XiaoBoot.Contains(local) && true == Run?.Simulation.HoldBoot(part.Id, true))
            {
                heldBoot = (Run.Simulation, part.Id);
                gesture = Gesture.PressKey;
                InvalidateVisual();
                return true;
            }
        }
        if ("pushbutton" == part.Type && Run?.Pushbutton(part.Id) is { } button)
        {
            button.Press();
            pressedButton = button;
            gesture = Gesture.PressKey;
            InvalidateVisual();
            return true;
        }
        if (Run?.Controls(part.Id) is { } controls && ModuleCatalog.Find(part.Type) is { } module &&
            PressModule(part, module, controls, local))
        {
            InvalidateVisual();
            return true;
        }
        if (PartArt.Boards.TryGetValue(part.Type, out var look) && look.ResetButton.Contains(local))
        {
            return HoldReset(part);
        }
        return false;
    }

    /// <summary>Holds a running board's reset button down until the mouse button is released, or with Shift until the next click.
    /// </summary>
    private bool HoldReset(PartInstance part)
    {
        if (true != Run?.Simulation.HoldReset(part.Id, true)) return true;
        heldReset = (Run.Simulation, part.Id);
        gesture = Gesture.PressKey;
        Status?.Invoke("Reset: the board starts when the button is let go.");
        InvalidateVisual();
        return true;
    }

    /// <summary>A click on a running module: a switch flips, a button or a sensor's trigger is held while the mouse
    /// button is down, and an encoder turns a detent (left half counterclockwise, right half clockwise) or, at its
    /// center, is pressed. Returns false when the click is not on a control.</summary>
    private bool PressModule(PartInstance part, ModuleSpec module, IPartControls controls, Point local)
    {
        void Toggle(int index)
        {
            double value = 0.5 <= controls.Get(index) ? 0 : 1;
            controls.Set(index, value);
            ControlChanged?.Invoke(part, index, value);
        }
        void Hold(int index)
        {
            controls.Set(index, 1);
            heldControl = (controls, index);
            gesture = Gesture.PressKey;
        }
        switch (part.Type)
        {
            case "slide-switch" or "rfid-rc522" or CircuitSimulation.UsbConnector:
                Toggle(0);
                return true;
            case "dip-switch-8":
                Toggle(Math.Clamp((int)Math.Round(local.X), 0, 7));
                return true;
            case "pir-motion-sensor":
                Hold(0);
                return true;
            case "ir-remote":
                for (int i = 0; ModuleCatalog.RemoteButtons.Count > i; ++i)
                {
                    if (PartArt.RemoteButton(i).Contains(local))
                    {
                        Hold(i);
                        return true;
                    }
                }
                return false;
            case "analog-joystick":
                Hold(2);
                return true;
            case "rotary-encoder":
                var center = new Point(2, -3.2);
                if (0.7 > Distance(local, center))
                {
                    Hold(2);
                }
                else
                {
                    controls.Set(local.X < center.X ? 0 : 1, 1);
                }
                return true;
        }
        return false;
    }

    /// <summary>The wheel over a running module with a slider moves its first slider: 5 % of its range a notch, or by
    /// a quarter on a logarithmic one.</summary>
    private bool TurnModule(PartInstance part, int notches)
    {
        if (Run?.Controls(part.Id) is not { } controls || ModuleCatalog.Find(part.Type) is not { } module)
        {
            return false;
        }
        int index = module.Controls.ToList().FindIndex(control => ControlKind.Slider == control.Kind);
        if (0 > index)
        {
            return false;
        }
        var control = module.Controls[index];
        double value = control.Logarithmic
            ? controls.Get(index) * Math.Pow(1.25, notches)
            : controls.Get(index) + 0.05 * (control.Maximum - control.Minimum) * notches;
        value = Math.Clamp(value, control.Minimum, control.Maximum);
        controls.Set(index, value);
        ControlChanged?.Invoke(part, index, value);
        return true;
    }

    /// <summary>Raised when a click or the wheel changes a running module's switch or slider, with the control's
    /// index and new value, so the project keeps it.</summary>
    public event Action<PartInstance, int, double>? ControlChanged;

    /// <summary>Raised when a click plugs a running board's USB cable in (true) or pulls it out.</summary>
    public event Action<PartInstance, bool>? CableMoved;

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var position = e.GetPosition(this);
        mouseGrid = ToGrid(position);
        if (Distance(position, pressScreen) > 3)
        {
            moved = true;
        }
        switch (gesture)
        {
            case Gesture.Pan:
                Offset = panStart + (position - pressScreen);
                break;
            case Gesture.MovePart when null != dragPart:
                int dx = (int)Math.Round(mouseGrid.X - pressGrid.X), dy = (int)Math.Round(mouseGrid.Y - pressGrid.Y);
                dragPart.X = dragOrigin.X + dx;
                dragPart.Y = dragOrigin.Y + dy;
                if (null != dragLegsOrigin)
                {
                    dragPart.Legs = dragLegsOrigin.ToDictionary(pair => pair.Key,
                        pair => new GridPoint(pair.Value.X + dx, pair.Value.Y + dy));
                }
                break;
            case Gesture.NewBend when null != bendWire && moved:
                // Dragging a wire's segment puts a bend there, then moves it.
                bendWire.Bends ??= [];
                bendWire.Bends.Insert(bendIndex, SnapGrid(mouseGrid));
                gesture = Gesture.MoveBend;
                break;
            case Gesture.MoveBend when null != bendWire && null != bendWire.Bends:
                bendWire.Bends[bendIndex] = SnapGrid(mouseGrid);
                break;
            case Gesture.MoveWire when null != bendWire && wireOrigin is { } origin:
                // From where the drag began; where an end would land on no hole, the wire stays where it last was.
                var before = (bendWire.From, bendWire.To, bendWire.Bends);
                (bendWire.From, bendWire.To, bendWire.Bends) = (origin.From, origin.To, origin.Bends?.ToList());
                if (!MoveWire(bendWire, (int)Math.Round(mouseGrid.X - pressGrid.X), (int)Math.Round(mouseGrid.Y - pressGrid.Y)))
                {
                    (bendWire.From, bendWire.To, bendWire.Bends) = before;
                }
                break;
            case Gesture.MoveLeg when null != dragPart && null != dragLeg && null != dragPart.Legs:
                dragPart.Legs[dragLeg] = SnapGrid(mouseGrid);
                var first = dragPart.Legs.Values.First();
                dragPart.X = first.X;
                dragPart.Y = first.Y;
                break;
        }
        UpdateHover();
        InvalidateVisual();
    }

    private void UpdateHover()
    {
        var pin = PinAt(mouseGrid);
        hoverPin = null != pin && null != netlist ? pin : null;
        if (null == pin)
        {
            Status?.Invoke("");
            return;
        }
        string text = pin.Value.ToString();
        if (SocketAt(pin.Value) is { } socket)
        {
            if (CableSocket.IsBattery(pin.Value.Pin))
            {
                Status?.Invoke($"{text}: a JST battery connector. Drag from a battery's to a board's.");
                return;
            }
            Status?.Invoke($"{text}: a STEMMA QT socket ({string.Join(", ", socket.Conductors)}). Drag from it to another board's for a cable.");
            return;
        }
        if (null != Run)
        {
            text += $": {Run.VoltsText(pin.Value)}";
            if (Run.Part<MotorState>(pin.Value.Part) is { } motor)
            {
                text += $"   motor {motor.Rpm:0} RPM, {motor.Milliamps:0.0} mA";
            }
        }
        if (null != netlist)
        {
            var others = netlist.NetOf(pin.Value).Pins.Where(other => other != pin.Value && !IsBreadboardPin(other))
                .Take(6).ToList();
            if (0 < others.Count)
            {
                text += "   connected to " + string.Join(", ", others);
            }
        }
        Status?.Invoke(text);
    }

    private bool IsBreadboardPin(PinRef pin) => Project.TryPart(pin.Part) is { } part && IsBreadboard(part);

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Pointer.Capture(null);
        var finished = gesture;
        var start = wireStart;
        var movedWire = bendWire;
        var origin = wireOrigin;
        CrashLog.Note($"breadboard release, gesture {finished}, moved {moved}, wire from {start?.ToString() ?? "none"}");
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            KeepPressed();
        }
        CancelGesture();
        switch (finished)
        {
            case Gesture.Wire when null != start:
                var end = WireEndAt(start.Value, ToGrid(e.GetPosition(this)));
                if (null != end && end != start && WhyNotWire(start.Value, end.Value) is { } why)
                {
                    Status?.Invoke(why);
                }
                else if (null != end && end != start)
                {
                    var wire = new Wire { From = start.Value.ToString(), To = end.Value.ToString(), Color = WireColor };
                    CrashLog.Note($"add wire {wire.From} to {wire.To}");
                    Project.Wires.Add(wire);
                    Select(null, wire);
                    Changed();
                }
                break;
            case Gesture.MovePart or Gesture.MoveLeg or Gesture.MoveBend when moved:
                Changed();
                break;
            case Gesture.MoveWire when null != movedWire && origin is { } before && before.From != movedWire.From:
                // A wire's ends move together, so a move changes From.
                Changed();
                break;
        }
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        e.Handled = true;
        // While the design runs, the wheel over a potentiometer turns it.
        if (null != Run)
        {
            var grid = ToGrid(e.GetPosition(this));
            foreach (var part in TopDown)
            {
                if (!HitsBody(part, grid) || !PartMatrix(part).TryInvert(out var inverse))
                {
                    continue;
                }
                if (TurnPart(part, grid.Transform(inverse), Math.Sign(e.Delta.Y)))
                {
                    InvalidateVisual();
                    return;
                }
                break;
            }
        }
        ZoomAt(e.GetPosition(this), Math.Pow(1.15, e.Delta.Y));
    }

    /// <summary>The wheel over a running part: a potentiometer turns, a module's slider moves, and a front panel
    /// passes it to its part. False when the part has nothing to turn.</summary>
    private bool TurnPart(PartInstance part, Point local, int notches)
    {
        if (PanelPartAt(part, local) is { } inside)
        {
            return TurnPart(inside.Part, inside.Local, notches);
        }
        if ("potentiometer" == part.Type && Run?.Potentiometer(part.Id) is { } pot)
        {
            pot.Position += 0.05 * notches;
            PotentiometerTurned?.Invoke(part, pot.Position);
            return true;
        }
        return TurnModule(part, notches);
    }

    /// <summary>Zooms by <paramref name="factor"/>, keeping the point under <paramref name="screen"/> in place.</summary>
    public void ZoomAt(Point screen, double factor)
    {
        double zoom = Math.Clamp(Zoom * factor, 0.2, 8);
        factor = zoom / Zoom;
        Zoom = zoom;
        Offset = new Vector(screen.X - (screen.X - Offset.X) * factor, screen.Y - (screen.Y - Offset.Y) * factor);
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        CrashLog.Note($"breadboard key {e.Key} ({e.KeyModifiers})");
        switch (e.Key)
        {
            case Key.Delete or Key.Back:
                DeleteSelection();
                e.Handled = true;
                break;
            case Key.R when KeyModifiers.None == e.KeyModifiers:
                RotateSelection();
                e.Handled = true;
                break;
            case Key.Left or Key.Right or Key.Up or Key.Down when KeyModifiers.None == e.KeyModifiers && null == Run:
                int dx = Key.Left == e.Key ? -1 : Key.Right == e.Key ? 1 : 0;
                int dy = Key.Up == e.Key ? -1 : Key.Down == e.Key ? 1 : 0;
                if (NudgeSelection(dx, dy))
                {
                    Changed();
                    InvalidateVisual();
                }
                e.Handled = null != SelectedWire || null != SelectedPart;
                break;
            case Key.Escape:
                Placing = null;
                pasting = null;
                CancelGesture();
                InvalidateVisual();
                e.Handled = true;
                break;
        }
    }
}
