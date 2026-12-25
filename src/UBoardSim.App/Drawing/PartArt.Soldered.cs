// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Media;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Modules;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.App.Drawing;

/// <summary>
/// Parts as they look soldered on a finished board: a bare connector instead of the module that brings it to a breadboard, and the surface
/// mount version of a chip, a button, or an LED, at its real size to the nearest tenth of an inch or so. A part keeps its origin, so a socket's place
/// is the same as on its module. Parts with no such look, such as screens, are drawn as on a breadboard.
/// </summary>
public static partial class PartArt
{
    /// <summary>The parameter that says a part is on a finished board. It is only in the copies that are drawn there.</summary>
    private const string SolderedParam = "soldered";

    private static readonly IBrush PlasticBlack = new SolidColorBrush(Color.FromRgb(0x28, 0x28, 0x28));

    private static readonly Rect SdSocket = new(-2.35, -2.25, 4.7, 4.5), UsbSocket = new(0, -4.1, 3, 2.2), ButtonBody = new(0, 0.5, 2, 2),
        TwoLeadChip = new(-0.5, -0.3, 1, 0.6);

    private static Dictionary<string, JsonElement> SolderedParams(PartInstance part) => new(part.Params ?? []) { [SolderedParam] = Project.Value(1) };

    private static bool IsSoldered(PartInstance? part) => null != part && 0 != Parameter(part, SolderedParam, 0);

    /// <summary>The outline of a part soldered on a board, in its own coordinates (about the middle of its legs, for one with two leads), or null for
    /// a part that looks the same there.</summary>
    private static Rect? SolderedBody(PartDefinition definition) => definition.Type switch
    {
        "microsd" => SdSocket.Union(SdCardEdge),
        CircuitSimulation.UsbConnector => UsbSocket.Union(new Rect(0, -4.6, 3, 1)),
        CircuitSimulation.JstConnector => new Rect(-1.2, -3.1, 2.4, 2.2),
        StemmaBreakout.Type => new Rect(0.5, -4, 1, 2),
        "pushbutton" => ButtonBody,
        "led" or "resistor" or "capacitor" => TwoLeadChip,
        CircuitSimulation.Crystal => Middle(1, -1, 1.3, 1),
        CircuitSimulation.QspiFlashChip => ChipBody(definition, 2, 2),
        CircuitSimulation.Ap2112 or CircuitSimulation.Mcp73831 => ChipBody(definition, 1.2, 1),
        CircuitSimulation.Lsm6dsr => ChipBody(definition, 1.2, 1),
        var type when VirtualDips.Is(type) => 50 < VirtualDips.PackagePins(type) ? ChipBody(definition, 2.8, 2.8) : ChipBody(definition, 2, 2),
        _ when IsChip(definition) => definition.Pins.Count switch
        {
            <= 8 => ChipBody(definition, 2, 2),
            <= 20 => ChipBody(definition, 3.4, 2.4),
            _ => ChipBody(definition, 3, 3),
        },
        _ => null,
    };

    private static readonly Rect SdCardEdge = new(SdSocket.Right - 1, -1.9, 1.6, 3.8);

    private static Rect Middle(double x, double y, double width, double height) => new(x - width / 2, y - height / 2, width, height);

    private static Rect ChipBody(PartDefinition definition, double width, double height)
    {
        var dip = VirtualDips.Is(definition.Type) ? VirtualDipBody(definition) : DipBody(definition);
        return Middle(Math.Round(dip.Center.X), Math.Round(dip.Center.Y), width, height);
    }

    /// <summary>Draws a part soldered on a board, in the coordinates of <see cref="SolderedBody"/>.</summary>
    private static void DrawSoldered(DrawingContext context, PartInstance part, PartDefinition definition, RunState? run)
    {
        var body = SolderedBody(definition)!.Value;
        switch (definition.Type)
        {
            case "microsd":
                context.DrawRectangle(PlasticBlack, Outline, SdCardEdge, 0.2, 0.2);
                context.DrawRectangle(Brushes.Silver, Outline, SdSocket, 0.15, 0.15);
                for (int contact = 0; 8 > contact; ++contact)
                {
                    context.DrawRectangle(Brushes.Goldenrod, null, new Rect(SdSocket.X + 0.15, -1.75 + 0.45 * contact, 0.5, 0.25));
                }
                Label(context, "microSD", new Point(-1.2, -0.35), 0.6, Brushes.Black);
                return;
            case CircuitSimulation.UsbConnector:
                if (0.5 <= ControlValue(part, ModuleCatalog.Find(definition.Type)!, 0, run))
                {
                    context.DrawRectangle(ModuleBlack, Outline, new Rect(0.3, -4.6, 2.4, 1.2), 0.2, 0.2); // the cable's plug
                }
                context.DrawRectangle(Brushes.Silver, Outline, UsbSocket, 0.3, 0.3);
                Label(context, "USB", new Point(0.8, -3.4), 0.65, Brushes.Black);
                return;
            case CircuitSimulation.JstConnector:
                context.DrawRectangle(Brushes.Ivory, Outline, body, 0.15, 0.15);
                Label(context, "+", new Point(-1.12, -2.45), 0.6, Brushes.Firebrick);
                Label(context, "-", new Point(0.92, -2.45), 0.6, Brushes.Black);
                return;
            case StemmaBreakout.Type:
                return; // the socket itself, which the board draws
            case "pushbutton":
                context.DrawRectangle(Brushes.Silver, Outline, ButtonBody, 0.2, 0.2);
                if (run?.Pushbutton(part.Id)?.IsPressed ?? false) DrawPressed(context, ButtonBody.Center, 0.6);
                else context.DrawEllipse(PlasticBlack, null, ButtonBody.Center, 0.6, 0.6);
                return;
            case "led":
                var color = LedColor(part);
                bool on = run?.Led(part.Id) is { IsOn: true };
                if (on) context.DrawEllipse(new SolidColorBrush(color, 0.4), null, default, 1.1, 1.1);
                DrawEnds(context, body);
                context.DrawRectangle(Brushes.WhiteSmoke, null, body.Deflate(new Thickness(0.2, 0)));
                context.DrawEllipse(new SolidColorBrush(on ? color : Color.FromRgb((byte)(color.R / 2 + 90), (byte)(color.G / 2 + 90), (byte)(color.B / 2 + 90))), null, default, 0.24, 0.24);
                return;
            case "resistor" or "capacitor":
                DrawEnds(context, body);
                context.DrawRectangle("resistor" == definition.Type ? PlasticBlack : Brushes.Tan, null, body.Deflate(new Thickness(0.2, 0)));
                return;
            case CircuitSimulation.Crystal:
                context.DrawRectangle(Brushes.Silver, Outline, body, 0.1, 0.1);
                return;
        }
        context.DrawRectangle(ChipBrush, new Pen(Brushes.Silver, 0.1) { DashStyle = new DashStyle([1, 1], 0) }, body);
        context.DrawEllipse(Brushes.DimGray, null, new Point(body.X + 0.25, body.Bottom - 0.25), 0.1, 0.1);
        string name = definition.Marking ?? definition.Title.Split(' ')[0];
        var text = new FormattedText(name, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Sans, 0.45, Brushes.White);
        double fit = Math.Min(1, (body.Width - 0.2) / text.Width);
        using var scaled = context.PushTransform(Matrix.CreateScale(fit, fit) * Matrix.CreateTranslation(body.Center.X - text.Width * fit / 2, body.Center.Y - text.Height * fit / 2));
        context.DrawText(text, default);
    }

    /// <summary>The soldered ends of a small part.</summary>
    private static void DrawEnds(DrawingContext context, Rect body) => context.DrawRectangle(Brushes.Silver, null, body);
}
