// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Packages;

namespace UBoardSim.App.Drawing;

/// <summary>
/// The board that a design becomes as a part, to arrange by hand: parts of the front panel are dragged to their places, half a hole
/// at a time, pins from hole to hole, and the board's edges to its size. A module with one row of pins becomes a board of its own size with the first change.
/// </summary>
public sealed class FinishedBoardCanvas : Control, ICustomHitTest
{
    private const double PinRadius = 0.45, HandleRadius = 0.45, Step = 0.5, PinMargin = 0.5;

    private enum Gesture { None, Part, Pin, Size }

    private static readonly IBrush Background = new SolidColorBrush(Color.FromRgb(0xFB, 0xFB, 0xF7));
    private static readonly IBrush DotBrush = new SolidColorBrush(Color.FromRgb(0xC4, 0xC4, 0xBC));

    private Project? design;
    private Gesture gesture;
    private Point pressed;
    private GridPoint origin;
    private BoardPoint partOrigin;
    private PackageBoard startBoard = new(0, 0, 0, 0);
    private (int X, int Y) handle;
    private PackagePin? pin;
    private bool changed;
    private double scale = 20;
    private Vector offset;

    /// <summary>Whether the design can be changed: false while it runs.</summary>
    public bool Editable { get; set; } = true;

    /// <summary>The front panel's selected part, or null.</summary>
    public string? SelectedId { get; private set; }

    /// <summary>Raised after a change, for undo and saving.</summary>
    public event Action? Edited;

    public event Action<string>? Status;

    public FinishedBoardCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
    }

    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    /// <summary>Shows the board of <paramref name="shown"/>, or nothing for a design that is no part.</summary>
    public void Show(Project shown)
    {
        design = null == shown.Package ? null : shown;
        if (null != SelectedId && true != design?.Package!.Panel?.Contains(SelectedId)) SelectedId = null;
        InvalidateVisual();
    }

    /// <summary>The board's outline, in holes from the origin of its pins' places.</summary>
    public Rect Outline => null == design ? default : PartArt.FinishedBody(design);

    public Point ToGrid(Point screen) => new((screen.X - offset.X) / scale, (screen.Y - offset.Y) / scale);

    public Point ToScreen(Point grid) => new(grid.X * scale + offset.X, grid.Y * scale + offset.Y);

    private IReadOnlyList<PartInstance> FrontParts => null == design ? [] : PartArt.FinishedPanel(design)?.Parts ?? [];

    /// <summary>Where a front panel's part is drawn.</summary>
    public Rect PlaceOf(string id) => null != design && PartArt.FinishedPanel(design) is { } panel && panel.Parts.FirstOrDefault(part => id == part.Id) is { } part
        ? panel.BoundsOf(part).Translate(panel.Offset) : default;

    // The view fits the board and what lies beside it, and holds still while something is dragged.
    private void Fit()
    {
        const double Margin = 2.5, LargestScale = 48;
        if (Gesture.None != gesture || null == design || 0 >= Bounds.Width || 0 >= Bounds.Height) return;
        var shown = FrontParts.Select(part => PlaceOf(part.Id)).Aggregate(Outline, (all, part) => all.Union(part)).Inflate(Margin);
        scale = Math.Min(LargestScale, Math.Min(Bounds.Width / shown.Width, Bounds.Height / shown.Height));
        offset = new Vector(Bounds.Width / 2 - shown.Center.X * scale, Bounds.Height / 2 - shown.Center.Y * scale);
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Background, new Rect(Bounds.Size));
        if (null == design) return;
        Fit();
        using var view = context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(offset));
        var (first, last) = (ToGrid(default), ToGrid(new Point(Bounds.Width, Bounds.Height)));
        for (int x = (int)Math.Ceiling(first.X); last.X >= x; ++x)
        {
            for (int y = (int)Math.Ceiling(first.Y); last.Y >= y; ++y) context.FillRectangle(DotBrush, new Rect(x - 0.04, y - 0.04, 0.08, 0.08));
        }
        PartArt.DrawFinished(context, design);
        if (null != SelectedId)
        {
            context.DrawRectangle(null, new Pen(Brushes.DodgerBlue, 0.12, new DashStyle([2, 2], 0)), PlaceOf(SelectedId).Inflate(0.1));
        }
        if (!Editable) return;
        foreach (var (_, at) in Handles())
        {
            context.DrawRectangle(Brushes.White, new Pen(Brushes.DodgerBlue, 0.08), new Rect(at.X - 0.22, at.Y - 0.22, 0.44, 0.44));
        }
    }

    // The middles of the board's sides and its corners, just outside it, so that a connector at the edge does not cover them.
    private IEnumerable<((int X, int Y) Handle, Point At)> Handles()
    {
        var board = Outline.Inflate(0.4);
        for (int x = -1; 1 >= x; ++x)
        {
            for (int y = -1; 1 >= y; ++y)
            {
                if (0 != x || 0 != y) yield return ((x, y), new Point(board.Center.X + x * board.Width / 2, board.Center.Y + y * board.Height / 2));
            }
        }
    }

    private static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private PackagePin? PinAt(Point grid)
    {
        var pins = PartPackages.Definition(design!).Pins;
        for (int i = 0; pins.Count > i; ++i)
        {
            if (PinRadius > Distance(grid, new Point(pins[i].X, pins[i].Y))) return design!.Package!.Pins[i];
        }
        return null;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (null == design || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        pressed = ToGrid(e.GetPosition(this));
        changed = false;
        e.Handled = true;
        var grip = Handles().Where(at => HandleRadius > Distance(pressed, at.At)).Select(at => ((int X, int Y)?)at.Handle).FirstOrDefault();
        if (Editable && null != grip)
        {
            handle = grip.Value;
            startBoard = Board();
            gesture = Gesture.Size;
        }
        else if (Editable && PinAt(pressed) is { } found)
        {
            pin = found;
            gesture = Gesture.Pin;
            var place = PartPackages.Definition(design).Pin(found.Name);
            origin = new GridPoint(place.X, place.Y);
            Status?.Invoke($"Pin {found.Name}, for {found.Net}. Drag it to its place.");
        }
        else if (FrontParts.LastOrDefault(part => PlaceOf(part.Id).Contains(pressed)) is { } part)
        {
            Select(part.Id);
            if (Editable)
            {
                gesture = Gesture.Part;
                partOrigin = PartPlace(part.Id);
            }
        }
        else
        {
            Select(null);
        }
        if (Gesture.None != gesture) e.Pointer.Capture(this);
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (null == design) return;
        var grid = ToGrid(e.GetPosition(this));
        if (Gesture.None == gesture)
        {
            var over = Editable ? Handles().Where(at => HandleRadius > Distance(grid, at.At)).Select(at => ((int X, int Y)?)at.Handle).FirstOrDefault() : null;
            Cursor = over switch
            {
                null => Cursor.Default,
                (0, _) => new Cursor(StandardCursorType.SizeNorthSouth),
                (_, 0) => new Cursor(StandardCursorType.SizeWestEast),
                var (x, y) => new Cursor(x == y ? StandardCursorType.TopLeftCorner : StandardCursorType.TopRightCorner),
            };
            return;
        }
        var by = grid - pressed;
        var to = new GridPoint(origin.X + (int)Math.Round(by.X), origin.Y + (int)Math.Round(by.Y));
        switch (gesture)
        {
            case Gesture.Part when new BoardPoint(partOrigin.X + Snap(by.X), partOrigin.Y + Snap(by.Y)) != PartPlace(SelectedId!):
                if (!changed && Freeze()) partOrigin = PartPlace(SelectedId!); // it has places of its own from here on
                MovePart(SelectedId!, new BoardPoint(partOrigin.X + Snap(by.X), partOrigin.Y + Snap(by.Y)));
                changed = true;
                break;
            case Gesture.Pin when null == pin!.At || to != pin.At:
                if (to == origin && !changed) return;
                if (!changed) Freeze();
                if (PartPackages.Definition(design).Pins.Any(other => other.Name != pin.Name && (other.X, other.Y) == (to.X, to.Y))) return; // taken
                pin.At = to;
                KeepPinsOnBoard();
                changed = true;
                break;
            case Gesture.Size:
                double dx = Snap(by.X), dy = Snap(by.Y);
                var (left, top, right, bottom) = (startBoard.Left, startBoard.Top, startBoard.Left + startBoard.Width, startBoard.Top + startBoard.Height);
                if (0 > handle.X) left += dx;
                if (0 < handle.X) right += dx;
                if (0 > handle.Y) top += dy;
                if (0 < handle.Y) bottom += dy;
                var size = AroundPins(left, top, right, bottom);
                if (size == Board()) return;
                Freeze();
                design.Package!.Board = size;
                changed = true;
                Status?.Invoke(SizeText(size));
                break;
            default:
                return;
        }
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Pointer.Capture(null);
        End();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        End();
    }

    private void End()
    {
        gesture = Gesture.None;
        pin = null;
        InvalidateVisual();
        if (!changed) return;
        changed = false;
        Edited?.Invoke();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!Editable || null == design || KeyModifiers.None != e.KeyModifiers || null == SelectedId) return;
        switch (e.Key)
        {
            case Key.Left or Key.Right or Key.Up or Key.Down:
                Freeze();
                var at = PartPlace(SelectedId);
                MovePart(SelectedId, new BoardPoint(at.X + (Key.Left == e.Key ? -Step : Key.Right == e.Key ? Step : 0), at.Y + (Key.Up == e.Key ? -Step : Key.Down == e.Key ? Step : 0)));
                break;
            case Key.R:
                Turn();
                e.Handled = true;
                return;
            case Key.Delete or Key.Back:
                Remove();
                e.Handled = true;
                return;
            default:
                return;
        }
        e.Handled = true;
        InvalidateVisual();
        Edited?.Invoke();
    }

    public void Select(string? id)
    {
        SelectedId = id;
        InvalidateVisual();
        Status?.Invoke(null == id ? "" : $"{id}: drag it, or press the arrow keys, to move it; R turns it; Delete takes it off the board and leaves it in the design.");
    }

    /// <summary>Turns the selected part a quarter turn clockwise about its middle.</summary>
    public void Turn()
    {
        if (!Editable || null == design || null == SelectedId) return;
        if (null != design.Part(SelectedId).Legs)
        {
            Status?.Invoke($"{SelectedId} lies as its legs do in the design: move them there to turn it.");
            return;
        }
        Freeze();
        var before = PlaceOf(SelectedId).Center;
        var info = design.Package!;
        int turn = null != info.PanelTurns && info.PanelTurns.TryGetValue(SelectedId, out int chosen) ? chosen : design.Part(SelectedId).Rotation;
        (info.PanelTurns ??= [])[SelectedId] = (turn + 90) % 360;
        var by = before - PlaceOf(SelectedId).Center;
        var at = PartPlace(SelectedId);
        MovePart(SelectedId, new BoardPoint(at.X + Snap(by.X), at.Y + Snap(by.Y)));
        InvalidateVisual();
        Edited?.Invoke();
    }

    /// <summary>Takes the selected part off the front panel; it stays in the design.</summary>
    public void Remove()
    {
        if (!Editable || null == SelectedId) return;
        ShowPart(SelectedId, false);
        Edited?.Invoke();
    }

    /// <summary>Puts a part of the design on the front panel, at a free place near the board's middle or else beside the board, or takes it off.</summary>
    public void ShowPart(string id, bool shown)
    {
        if (null == design) return;
        var info = design.Package!;
        info.Panel ??= [];
        info.Panel.Remove(id);
        info.PanelPlaces?.Remove(id);
        info.PanelTurns?.Remove(id);
        if (shown)
        {
            info.Panel.Add(id);
            if (!PartPackages.IsHeader(PartPackages.Definition(design)))
            {
                (info.PanelPlaces ??= [])[id] = PartPlace(id);
                MovePart(id, FreePlace(id));
            }
        }
        if (0 == info.Panel.Count) info.Panel = null;
        if (0 == info.PanelPlaces?.Count) info.PanelPlaces = null;
        if (0 == info.PanelTurns?.Count) info.PanelTurns = null;
        Select(shown ? id : null);
    }

    private BoardPoint FreePlace(string id)
    {
        var (at, bounds, board) = (PartPlace(id), PlaceOf(id), Outline);
        var taken = FrontParts.Where(part => id != part.Id).Select(part => PlaceOf(part.Id)).Concat(PartArt.PinAreas(design!)).ToList();
        (BoardPoint Place, double Away)? best = null;
        for (int dx = (int)-board.Width; board.Width >= dx; ++dx)
        {
            for (int dy = (int)-board.Height; board.Height >= dy; ++dy)
            {
                var moved = bounds.Translate(new Vector(dx, dy));
                double away = Distance(moved.Center, board.Center);
                if (board.Contains(moved) && !(best?.Away <= away) && !taken.Any(moved.Intersects)) best = (new BoardPoint(at.X + dx, at.Y + dy), away);
            }
        }
        if (null != best) return best.Value.Place;
        double beside = taken.Append(board).Max(area => area.Right) + 1;
        return new BoardPoint(at.X + Math.Ceiling(beside - bounds.X), at.Y + Snap(board.Center.Y - bounds.Center.Y));
    }

    private BoardPoint PartPlace(string id)
    {
        var panel = PartArt.FinishedPanel(design!)!;
        var part = panel.Parts.First(part => id == part.Id);
        var shift = panel.ShiftOf(part);
        return new BoardPoint(part.X + shift.X, part.Y + shift.Y);
    }

    private void MovePart(string id, BoardPoint to) => (design!.Package!.PanelPlaces ??= [])[id] = to;

    /// <summary>Gives what has no place of its own the place it is drawn at. Returns whether a module's row of pins became a board by it.</summary>
    private bool Freeze()
    {
        var info = design!.Package!;
        var definition = PartPackages.Definition(design);
        var panel = PartArt.FinishedPanel(design);
        bool header = PartPackages.IsHeader(definition);
        var size = Board();
        for (int i = 0; info.Pins.Count > i; ++i) info.Pins[i].At ??= new GridPoint(definition.Pins[i].X, definition.Pins[i].Y);
        foreach (var part in panel?.Parts ?? [])
        {
            if (!header && null != info.PanelPlaces && info.PanelPlaces.ContainsKey(part.Id)) continue;
            (info.PanelPlaces ??= [])[part.Id] = new BoardPoint(part.X + Snap(panel!.Offset.X), part.Y + Snap(panel.Offset.Y));
            if (0 != part.Rotation) (info.PanelTurns ??= [])[part.Id] = part.Rotation;
        }
        if (header) info.Board = size;
        return header;
    }

    private static double Snap(double value) => Math.Round(value / Step) * Step;

    /// <summary>The board's outline as a size, whether chosen or drawn around its pins.</summary>
    private PackageBoard Board()
    {
        if (design!.Package!.Board is { } chosen) return chosen;
        var body = Outline;
        double Down(double value) => Math.Floor(value / Step) * Step;
        double Up(double value) => Math.Ceiling(value / Step) * Step;
        return AroundPins(Down(body.Left + 0.1), Down(body.Top + 0.1), Up(body.Right - 0.1), Up(body.Bottom - 0.1));
    }

    private PackageBoard AroundPins(double left, double top, double right, double bottom)
    {
        var pins = PartPackages.Definition(design!).Pins;
        if (0 < pins.Count)
        {
            left = Math.Min(left, pins.Min(place => place.X) - PinMargin);
            top = Math.Min(top, pins.Min(place => place.Y) - PinMargin);
            right = Math.Max(right, pins.Max(place => place.X) + PinMargin);
            bottom = Math.Max(bottom, pins.Max(place => place.Y) + PinMargin);
        }
        return new PackageBoard(left, top, Math.Max(1, right - left), Math.Max(1, bottom - top));
    }

    private void KeepPinsOnBoard()
    {
        if (design!.Package!.Board is { } size) design.Package.Board = AroundPins(size.Left, size.Top, size.Left + size.Width, size.Top + size.Height);
    }

    /// <summary>The board's width and height, in holes.</summary>
    public (double Width, double Height) Size => null == design ? default : (Board().Width, Board().Height);

    /// <summary>Makes the board <paramref name="width"/> by <paramref name="height"/> holes about the middle it has, though never so small that
    /// a pin is off it; null for either makes it fit its pins.</summary>
    public void SetSize(double? width, double? height)
    {
        if (!Editable || null == design) return;
        if (null == width || null == height)
        {
            design.Package!.Board = null;
        }
        else
        {
            var now = Board();
            Freeze();
            double left = Math.Round((now.Left + (now.Width - width.Value) / 2) / 0.05) * 0.05, top = Math.Round((now.Top + (now.Height - height.Value) / 2) / 0.05) * 0.05;
            design.Package!.Board = AroundPins(left, top, left + width.Value, top + height.Value);
        }
        InvalidateVisual();
        Edited?.Invoke();
    }

    /// <summary>A size in inches and millimeters.</summary>
    public static string SizeText(PackageBoard size) => SizeText(size.Width, size.Height);

    public static string SizeText(double width, double height) =>
        string.Create(CultureInfo.InvariantCulture, $"{width / 10:0.##} × {height / 10:0.##} in ({width * 2.54:0.#} × {height * 2.54:0.#} mm)");
}
