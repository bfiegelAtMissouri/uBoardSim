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

    private static readonly Dictionary<string, Project> Designs = [];

    /// <summary>Remembers the designs of the packaged parts <paramref name="project"/> places, to draw them.</summary>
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

    /// <summary>Remembers a packaged part's design, to draw it.</summary>
    public static void RememberPart(Project design)
    {
        Designs[design.Package!.Type] = design;
        PanelLibrary.Add(PartPackages.Definition(design));
        Remember(design);
    }

    /// <summary>
    /// A packaged part's front panel: the parts it shows, their outline in the design's coordinates, where that outline
    /// sits on the part (<see cref="Offset"/> takes the design's coordinates to the part's), and the part's board.
    /// </summary>
    public sealed record FrontPanel(IReadOnlyList<PartInstance> Parts, Rect Bounds, Vector Offset, Rect Body);

    /// <summary>The front panel of a packaged part, or null when it shows none.</summary>
    public static FrontPanel? PanelOf(PartDefinition definition)
    {
        if (!Designs.TryGetValue(definition.Type, out var design) || design.Package?.Panel is not { Count: > 0 } ids)
        {
            return null;
        }
        var parts = ids.Select(design.TryPart).OfType<PartInstance>().ToList();
        if (0 == parts.Count)
        {
            return null;
        }
        var bounds = parts.Select(DesignBounds).Aggregate((a, b) => a.Union(b));
        double width = Math.Max(Math.Max(4, definition.Pins.Count), bounds.Width + 1);
        double top = -1.4 - bounds.Height - 1.4;
        var offset = new Vector(-0.1 - bounds.X, -1.4 - bounds.Height - bounds.Y);
        return new FrontPanel(parts, bounds, offset, new Rect(new Point(-0.6, top), new Point(width - 0.6, 0.4)));
    }

    /// <summary>A part's outline in its design's coordinates.</summary>
    public static Rect DesignBounds(PartInstance part)
    {
        var definition = PanelLibrary.Definition(part.Type);
        if (IsTwoLead(definition))
        {
            var (a, b) = LegPoints(part, definition);
            return new Rect(a, b).Normalize().Inflate(0.8);
        }
        return Body(definition, part).TransformToAABB(PlacedMatrix(part));
    }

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
    private static Rect PackageBody(PartDefinition definition) => PanelOf(definition)?.Body ??
        new Rect(new Point(-0.6, -4.4), new Point(Math.Max(4, definition.Pins.Count) - 0.4, 0.4));

    private static void DrawPackage(DrawingContext context, PartInstance part, PartDefinition definition, RunState? run)
    {
        DrawLegs(context, definition);
        var panel = PanelOf(definition);
        var body = PackageBody(definition);
        context.DrawRectangle(PackagePurple, Outline, body.Deflate(new Thickness(0, 0, 0, 0.4)), 0.3, 0.3);
        var title = new FormattedText(definition.Title, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Sans,
            0.7, Brushes.White) { MaxTextWidth = body.Width - 0.4, MaxTextHeight = null == panel ? 2.4 : 1.0 };
        context.DrawText(title, new Point(body.X + 0.2, body.Y + 0.3));
        PinNames(context, definition, Brushes.White);
        if (null == panel)
        {
            return;
        }
        using (context.PushTransform(Matrix.CreateTranslation(panel.Offset)))
        {
            foreach (var inner in panel.Parts)
            {
                var shown = PanelPart(part, inner);
                var innerDefinition = PanelDefinition(inner);
                if (IsTwoLead(innerDefinition))
                {
                    var (a, b) = LegPoints(inner, innerDefinition);
                    DrawTwoLead(context, shown, innerDefinition, a, b, run);
                    continue;
                }
                using (context.PushTransform(PlacedMatrix(inner)))
                {
                    Draw(context, shown, innerDefinition, run);
                }
            }
        }
    }
}
