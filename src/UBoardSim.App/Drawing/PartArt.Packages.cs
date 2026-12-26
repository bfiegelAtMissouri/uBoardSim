// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using Avalonia;
using Avalonia.Media;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Packages;

namespace UBoardSim.App.Drawing;

/// <summary>
/// Packaged parts: a purple board with the part's title above its header pins, and its front panel (the parts of its
/// design chosen to show: a keypad, a screen, buttons, LEDs) drawn in the same arrangement as in the design.
/// </summary>
public static partial class PartArt
{
    private static readonly IBrush PackagePurple = new SolidColorBrush(Color.FromRgb(0x5B, 0x3A, 0x8E));

    /// <summary>The parts a front panel shows: the built-in ones and the packaged parts seen so far.</summary>
    private static readonly PartLibrary PanelLibrary = PartLibrary.Builtin();

    /// <summary>Remembers the packaged parts <paramref name="project"/> places, to draw them on others' front panels.</summary>
    public static void Remember(Project project)
    {
        foreach (var design in project.Packages ?? [])
        {
            if (null != design.Package)
            {
                RememberPart(design);
            }
        }
    }

    /// <summary>Remembers a packaged part, to draw it on another's front panel.</summary>
    public static void RememberPart(Project design)
    {
        PanelLibrary.Add(PartPackages.Definition(design));
        Remember(design);
    }

    /// <summary>
    /// A packaged part's front panel: the parts it shows, their outline in the design's coordinates, where that outline
    /// sits on the part (<see cref="Offset"/> takes the design's coordinates to the part's), and the part's board. A part between holes is at
    /// the hole before its place, and in <see cref="Shifts"/> with the rest of the way.
    /// </summary>
    public sealed record FrontPanel(IReadOnlyList<PartInstance> Parts, IReadOnlyDictionary<string, Vector> Shifts, Rect Bounds, Vector Offset, Rect Body)
    {
        public Vector ShiftOf(PartInstance part) => Shifts.TryGetValue(part.Id, out var shift) ? shift : default;

        /// <summary>A part's outline.</summary>
        public Rect BoundsOf(PartInstance part) => DesignBounds(part).Translate(ShiftOf(part));

        /// <summary>From a part's own coordinates to the panel's.</summary>
        public Matrix MatrixOf(PartInstance part) => PlacedMatrix(part) * Matrix.CreateTranslation(ShiftOf(part));
    }

    /// <summary>The front panel of a packaged part, or null when it shows none.</summary>
    public static FrontPanel? PanelOf(PartDefinition definition) =>
        definition.Design is { } design ? PanelOf(definition, design) : null;

    /// <summary>The front panel of the part that an open design becomes.</summary>
    public static FrontPanel? FinishedPanel(Project design) => PanelOf(PartPackages.Definition(design), design);

    /// <summary>The board of the part that an open design becomes.</summary>
    public static Rect FinishedBody(Project design)
    {
        var definition = PartPackages.Definition(design);
        return PackageBody(definition, PanelOf(definition, design));
    }

    /// <summary>Draws the part that an open design becomes.</summary>
    public static void DrawFinished(DrawingContext context, Project design)
    {
        var definition = PartPackages.Definition(design);
        DrawPackage(context, new PartInstance { Id = "", Type = definition.Type, X = 0, Y = 0 }, definition, PanelOf(definition, design), null);
        DrawSockets(context, definition);
    }

    /// <summary>What the pins and their names cover on the part that an open design becomes.</summary>
    public static IEnumerable<Rect> PinAreas(Project design)
    {
        var definition = PartPackages.Definition(design);
        return PinAreas(definition, PackageBody(definition, null));
    }

    private static IEnumerable<Rect> PinAreas(PartDefinition definition, Rect body)
    {
        const double NameLength = 1.3;
        return definition.Pins.Select(pin => new Rect(pin.X - 0.5, body.Center.Y < pin.Y ? pin.Y - NameLength : pin.Y - 0.5, 1, NameLength + 0.5));
    }

    private static FrontPanel? PanelOf(PartDefinition definition, Project design)
    {
        if (design.Package?.Panel is not { Count: > 0 } ids)
        {
            return null;
        }
        var parts = ids.Select(design.TryPart).OfType<PartInstance>().ToList();
        if (0 == parts.Count)
        {
            return null;
        }
        if (!PartPackages.IsHeader(definition))
        {
            var board = BoardOutline(definition);
            var placed = parts.Select(part => OnBoard(part, design.Package, board)).ToList();
            return new FrontPanel(placed.Select(found => found.Part).ToList(), placed.ToDictionary(found => found.Part.Id, found => found.Shift), board, default, board);
        }
        var bounds = parts.Select(DesignBounds).Aggregate((a, b) => a.Union(b));
        double width = Math.Max(Math.Max(4, definition.Pins.Count), bounds.Width + 1);
        double top = -1.4 - bounds.Height - 1.4;
        var offset = new Vector(-0.1 - bounds.X, -1.4 - bounds.Height - bounds.Y);
        return new FrontPanel(parts, new Dictionary<string, Vector>(), bounds, offset, new Rect(new Point(-0.6, top), new Point(width - 0.6, 0.4)));
    }

    /// <summary>The board of a packaged part whose pins are not in one row: as its maker set it, or a margin around the pins.</summary>
    private static Rect BoardOutline(PartDefinition definition) => definition.Board is { } board ? new Rect(board.Left, board.Top, board.Width, board.Height)
        : 0 == definition.Pins.Count ? new Rect(-0.6, -0.6, 4, 4) : new Rect(
        new Point(definition.Pins.Min(pin => pin.X) - 0.6, definition.Pins.Min(pin => pin.Y) - 0.6),
        new Point(definition.Pins.Max(pin => pin.X) + 0.6, definition.Pins.Max(pin => pin.Y) + 0.6));

    /// <summary>A front panel's part moved from its place in the design to its place on the board, or to the board's middle.</summary>
    private static (PartInstance Part, Vector Shift) OnBoard(PartInstance part, PackageInfo info, Rect board)
    {
        GridPoint at;
        var shift = default(Vector);
        int turn = part.Rotation;
        if (null != info.PanelPlaces && info.PanelPlaces.TryGetValue(part.Id, out var place))
        {
            at = new GridPoint((int)Math.Floor(place.X), (int)Math.Floor(place.Y));
            shift = new Vector(place.X - at.X, place.Y - at.Y);
            if (null != info.PanelTurns && info.PanelTurns.TryGetValue(part.Id, out int chosen)) turn = chosen;
        }
        else
        {
            var bounds = DesignBounds(part);
            at = new GridPoint((int)Math.Round(part.X + board.Center.X - bounds.Center.X), (int)Math.Round(part.Y + board.Center.Y - bounds.Center.Y));
        }
        int dx = at.X - part.X, dy = at.Y - part.Y;
        return (new PartInstance
        {
            Id = part.Id, Type = part.Type, X = at.X, Y = at.Y, Rotation = turn, Params = null == SolderedBody(PanelLibrary.Definition(part.Type)) ? part.Params : SolderedParams(part),
            Legs = part.Legs?.ToDictionary(leg => leg.Key, leg => new GridPoint(leg.Value.X + dx, leg.Value.Y + dy)),
        }, shift);
    }

    /// <summary>A part's outline in its design's coordinates.</summary>
    public static Rect DesignBounds(PartInstance part)
    {
        var definition = PanelLibrary.Definition(part.Type);
        if (IsTwoLead(definition))
        {
            var (a, b) = LegPoints(part, definition);
            if (IsSoldered(part) && SolderedBody(definition) is { } small) return small.TransformToAABB(BetweenLegs(a, b));
            return new Rect(a, b).Normalize().Inflate(0.8);
        }
        return (IsSoldered(part) && SolderedBody(definition) is { } body ? body : Body(definition, part)).TransformToAABB(PlacedMatrix(part));
    }

    private static Matrix BetweenLegs(Point a, Point b) =>
        Matrix.CreateRotation(Math.Atan2(b.Y - a.Y, b.X - a.X)) * Matrix.CreateTranslation((a + b) / 2);

    /// <summary>A part's own coordinates to its design's: turned, then moved to its place.</summary>
    public static Matrix PlacedMatrix(PartInstance part) =>
        Matrix.CreateRotation(part.Rotation * Math.PI / 180) * Matrix.CreateTranslation(part.X, part.Y);

    private static (Point First, Point Second) LegPoints(PartInstance part, PartDefinition definition)
    {
        var first = Netlist.PinPosition(part, definition.Pins[0]);
        var second = Netlist.PinPosition(part, definition.Pins[1]);
        return (new Point(first.X, first.Y), new Point(second.X, second.Y));
    }

    /// <summary>A front panel's part as the running design knows it: its id after the placed part's.</summary>
    public static PartInstance PanelPart(PartInstance package, PartInstance inner) => new()
    {
        Id = $"{package.Id}/{inner.Id}", Type = inner.Type, X = inner.X, Y = inner.Y, Rotation = inner.Rotation,
        Legs = inner.Legs, Params = inner.Params,
    };

    /// <summary>The definition of a part a front panel shows.</summary>
    public static PartDefinition PanelDefinition(PartInstance inner) => PanelLibrary.Definition(inner.Type);

    /// <summary>A packaged part's board: as wide as its header and its panel, tall enough for its title and panel.</summary>
    private static Rect PackageBody(PartDefinition definition) => PackageBody(definition, PanelOf(definition));

    private static Rect PackageBody(PartDefinition definition, FrontPanel? panel) => panel?.Body ??
        (!PartPackages.IsHeader(definition) ? BoardOutline(definition) : new Rect(new Point(-0.6, -4.4), new Point(Math.Max(4, definition.Pins.Count) - 0.4, 0.4)));

    private static void DrawPackage(DrawingContext context, PartInstance part, PartDefinition definition, RunState? run) =>
        DrawPackage(context, part, definition, PanelOf(definition), run);

    private static void DrawPackage(DrawingContext context, PartInstance part, PartDefinition definition, FrontPanel? panel, RunState? run)
    {
        var body = PackageBody(definition, panel);
        if (!PartPackages.IsHeader(definition))
        {
            DrawPackagedBoard(context, definition, body, panel);
            DrawPanel(context, part, panel, run);
            return;
        }
        DrawLegs(context, definition);
        context.DrawRectangle(PackagePurple, Outline, body.Deflate(new Thickness(0, 0, 0, 0.4)), 0.3, 0.3);
        var title = new FormattedText(definition.Title, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Sans,
            0.7, Brushes.White) { MaxTextWidth = body.Width - 0.4, MaxTextHeight = null == panel ? 2.4 : 1.0 };
        context.DrawText(title, new Point(body.X + 0.2, body.Y + 0.3));
        PinNames(context, definition, Brushes.White);
        DrawPanel(context, part, panel, run);
    }

    /// <summary>A board with pins on two sides or more: each pin's name beside it, toward the board's middle, and the title there.</summary>
    private static void DrawPackagedBoard(DrawingContext context, PartDefinition definition, Rect body, FrontPanel? panel)
    {
        context.DrawRectangle(PackagePurple, Outline, body, 0.4, 0.4);
        foreach (var pin in definition.Pins)
        {
            context.DrawEllipse(Brushes.Goldenrod, null, new Point(pin.X, pin.Y), 0.32, 0.32);
            context.DrawEllipse(PackagePurple, null, new Point(pin.X, pin.Y), 0.14, 0.14);
            bool lower = body.Center.Y < pin.Y;
            Vertical(context, pin.Name, new Point(pin.X - 0.2, lower ? pin.Y - 0.5 : pin.Y + 0.5), 0.36, !lower);
        }
        DrawTitle(context, definition, body, panel);
    }

    /// <summary>A board's title at the free place nearest its middle, in the largest letters that fit one; none where no letters do.</summary>
    private static void DrawTitle(DrawingContext context, PartDefinition definition, Rect body, FrontPanel? panel)
    {
        const double Step = 0.25;
        var taken = PinAreas(definition, body)
            .Concat(panel?.Parts.Select(panel.BoundsOf) ?? []).ToList();
        foreach (double size in new[] { 0.7, 0.6, 0.5, 0.4 })
        {
            var title = new FormattedText(definition.Title, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Sans, size, Brushes.White);
            Point? best = null;
            double nearest = double.MaxValue;
            for (double y = body.Y + 0.1; body.Bottom - title.Height - 0.1 >= y; y += Step)
            {
                for (double x = body.X + 0.2; body.Right - title.Width - 0.2 >= x; x += Step)
                {
                    var place = new Rect(x, y, title.Width, title.Height);
                    double away = Math.Abs(place.Center.X - body.Center.X) + Math.Abs(place.Center.Y - body.Center.Y);
                    if (away < nearest && !taken.Any(other => other.Intersects(place))) (best, nearest) = (place.TopLeft, away);
                }
            }
            if (best is not { } at) continue;
            context.DrawText(title, at);
            return;
        }
    }

    private static void DrawPanel(DrawingContext context, PartInstance part, FrontPanel? panel, RunState? run)
    {
        if (null == panel)
        {
            return;
        }
        using (context.PushTransform(Matrix.CreateTranslation(panel.Offset)))
        {
            foreach (var inner in panel.Parts)
            {
                using var shifted = context.PushTransform(Matrix.CreateTranslation(panel.ShiftOf(inner)));
                var shown = PanelPart(part, inner);
                var innerDefinition = PanelDefinition(inner);
                if (IsTwoLead(innerDefinition))
                {
                    var (a, b) = LegPoints(inner, innerDefinition);
                    if (IsSoldered(inner))
                    {
                        using var between = context.PushTransform(BetweenLegs(a, b));
                        DrawSoldered(context, shown, innerDefinition, run);
                        continue;
                    }
                    DrawTwoLead(context, shown, innerDefinition, a, b, run);
                    continue;
                }
                using (context.PushTransform(PlacedMatrix(inner)))
                {
                    if ("text" == inner.Type)
                    {
                        // Printed on the board.
                        var text = TextLabel(inner);
                        text.SetForegroundBrush(Brushes.White);
                        context.DrawText(text, new Point(0, 0));
                        continue;
                    }
                    if (IsSoldered(inner)) DrawSoldered(context, shown, innerDefinition, run);
                    else Draw(context, shown, innerDefinition, run);
                }
            }
        }
    }
}
