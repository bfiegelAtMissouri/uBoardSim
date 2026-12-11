// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.App.Drawing;

/// <summary>A pin as the schematic shows it: the end of its stub, where the net label goes, in symbol coordinates.</summary>
public sealed record SchematicPin(string Name, Point End, Point Edge, bool LeftSide);

/// <summary>
/// A part's schematic symbol: a box with pins on its sides (boards and chips), or a resistor, LED, or capacitor
/// between two pins. Coordinates are in schematic units, from the symbol's top left.
/// </summary>
public sealed record SchematicSymbol(PartInstance Part, PartDefinition Definition, string Kind, Size Size, Rect Body,
    IReadOnlyList<SchematicPin> Pins);

/// <summary>
/// The schematic drawn from the nets: a symbol for each part (breadboards are left out), each pin labeled with its
/// net's name. Nothing in it is edited but where the symbols sit, so it always agrees with the breadboard.
/// </summary>
public sealed class SchematicLayout
{
    /// <summary>Space between pins on a box's side.</summary>
    public const double PinPitch = 2;

    /// <summary>Space between columns of symbols: room for net labels on both sides.</summary>
    public const double LabelRoom = 12;

    /// <summary>How tall a column grows before the next one starts (taller boards set their own).</summary>
    public const double ColumnHeight = 40;

    public IReadOnlyList<SchematicSymbol> Symbols { get; }

    /// <summary>Each symbol's top left, in schematic units.</summary>
    public IReadOnlyDictionary<string, Point> Places { get; }

    private readonly Dictionary<Net, string> netNames = [];
    private readonly Netlist netlist;
    private readonly Project project;

    public SchematicLayout(Project project, PartLibrary library, Netlist netlist)
    {
        this.project = project;
        this.netlist = netlist;
        NameNets(library);
        // A text label and an infrared remote connect to nothing, so they have no symbol.
        Symbols = project.Parts.Where(part => !IsBreadboard(part) && part.Type is not ("text" or "ir-remote"))
            .Select(part => Symbol(part, library.Definition(part.Type))).ToList();
        Places = Arrange(project.SchematicPlaces ?? []);
    }

    private static bool IsBreadboard(PartInstance part) => part.Type.StartsWith("breadboard", StringComparison.Ordinal);

    private bool IsBreadboardPin(PinRef pin) => project.TryPart(pin.Part) is { } part && IsBreadboard(part);

    /// <summary>The pins on a net other than breadboard holes.</summary>
    public IEnumerable<PinRef> PartPins(Net net) => net.Pins.Where(pin => !IsBreadboardPin(pin));

    /// <summary>
    /// Names each net: a supply's name (5V, 3V3, GND), else the board pin on it (D13, A0, RESET), else N1, N2, and so
    /// on in project order. A net with the pins of one part only has no name: nothing else connects there.
    /// </summary>
    private void NameNets(PartLibrary library)
    {
        int next = 1;
        foreach (var net in netlist.Nets)
        {
            var pins = PartPins(net).ToList();
            // A net joining pins of one part only (a board's GND pins) connects nothing.
            if (2 > pins.Select(pin => pin.Part).Distinct().Count())
            {
                continue;
            }
            var boardPins = pins.Where(pin => project.TryPart(pin.Part) is { } part && BoardKinds.IsBoard(part.Type) &&
                    BoardKinds.SuppliesPower(part.Type))
                .Select(pin => pin.Pin).ToList();
            string? name =
                boardPins.Any(pin => pin.StartsWith("GND", StringComparison.Ordinal)) ? "GND"
                : boardPins.Any(pin => pin.StartsWith("5V", StringComparison.Ordinal)) ? "5V"
                : boardPins.Contains("3V3") ? "3V3"
                : boardPins.Any(pin => pin.StartsWith("RESET", StringComparison.Ordinal)) ? "RESET"
                : boardPins.OrderBy(pin => pin.Length).ThenBy(pin => pin, StringComparer.Ordinal).FirstOrDefault();
            name ??= SupplyName(pins);
            netNames[net] = name ?? $"N{next++}";
        }
    }

    /// <summary>
    /// A supply net's name where no board names it: a bench supply's − terminal is GND, its + terminal and a
    /// regulator's output are named by voltage (+9V, +5V, −12V).
    /// </summary>
    private string? SupplyName(IReadOnlyList<PinRef> pins)
    {
        foreach (var pin in pins)
        {
            if (project.TryPart(pin.Part) is not { } part)
            {
                continue;
            }
            if ("dc-supply" == part.Type)
            {
                return "-" == pin.Pin ? "GND" : $"+{PartArt.Parameter(part, "volts", 12):0.##}V";
            }
            if (UBoardSim.Circuit.Analog.AnalogCatalog.IsAnalog(part.Type) && "OUT" == pin.Pin &&
                UBoardSim.Circuit.Analog.AnalogCatalog.Spec(part.Type) is { RegulatorVolts: not 0 } regulator)
            {
                return regulator.RegulatorVolts > 0 ? $"+{regulator.RegulatorVolts:0.##}V" : $"{regulator.RegulatorVolts:0.##}V";
            }
        }
        return null;
    }

    /// <summary>The name of a pin's net, or null when nothing else connects to the pin.</summary>
    public string? NetName(PinRef pin) => netNames.GetValueOrDefault(netlist.NetOf(pin));

    private SchematicSymbol Symbol(PartInstance part, PartDefinition definition)
    {
        switch (part.Type)
        {
            case "resistor" or "led" or "capacitor" or "capacitor-electrolytic" or "dc-supply" or "dc-motor":
            {
                var pins = new List<SchematicPin>
                {
                    new(definition.Pins[0].Name, new Point(0, 1), new Point(2, 1), true),
                    new(definition.Pins[1].Name, new Point(8, 1), new Point(6, 1), false),
                };
                return new SchematicSymbol(part, definition, part.Type, new Size(8, 2), new Rect(2, 0, 4, 2), pins);
            }
        }
        List<string> left, right;
        string kind;
        double width;
        if (BoardKinds.IsBoard(part.Type) && BoardKinds.SuppliesPower(part.Type))
        {
            // A board shows only the pins something connects to: power and analog on the left, digital on the right.
            // Pins joined on the board (its GND pins; A4 and SDA) show once, under the name of the net.
            var seen = new HashSet<Net>();
            var shown = definition.Pins.Select(pin => pin.Name)
                .Where(name => null != NetName(new PinRef(part.Id, name)))
                .OrderBy(name => NetName(new PinRef(part.Id, name)) == name ? 0 : 1)
                .Where(name => seen.Add(netlist.NetOf(new PinRef(part.Id, name)))).ToList();
            left = shown.Where(name => !IsDigital(name)).OrderBy(SupplyOrder).ThenBy(PinNumber).ToList();
            right = shown.Where(IsDigital).OrderBy(PinNumber).ToList();
            kind = "board";
            width = 12;
        }
        else if (part.Type is "keypad-4x4" or "st7789-240x320" || (0 < definition.Pins.Count &&
            (UBoardSim.Circuit.Modules.ModuleCatalog.IsModule(part.Type) ||
                UBoardSim.Circuit.Packages.PartPackages.IsPackage(definition)) &&
            definition.Pins.All(pin => pin.Y == definition.Pins[0].Y)))
        {
            left = definition.Pins.Select(pin => pin.Name).ToList();
            right = [];
            kind = "header";
            width = 10;
        }
        else
        {
            // A chip: pins 1 to n/2 down the left side and the rest up the right, as on the package.
            var names = definition.Pins.Select(pin => pin.Name).ToList();
            int half = (names.Count + 1) / 2;
            left = names.Take(half).ToList();
            right = names.Skip(half).Reverse().ToList();
            kind = "chip";
            width = 10;
        }
        int rows = Math.Max(1, Math.Max(left.Count, right.Count));
        double height = 2 + rows * PinPitch;
        var symbolPins = new List<SchematicPin>();
        for (int i = 0; left.Count > i; ++i)
        {
            double y = 2 + i * PinPitch;
            symbolPins.Add(new SchematicPin(left[i], new Point(0, y), new Point(2, y), true));
        }
        for (int i = 0; right.Count > i; ++i)
        {
            double y = 2 + i * PinPitch;
            symbolPins.Add(new SchematicPin(right[i], new Point(width + 4, y), new Point(width + 2, y), false));
        }
        return new SchematicSymbol(part, definition, kind, new Size(width + 4, height), new Rect(2, 0, width, height),
            symbolPins);
    }

    private static bool IsDigital(string name) => 'D' == name[0] && 1 < name.Length && char.IsDigit(name[1]);

    private static int SupplyOrder(string name) => name switch
    {
        _ when name.StartsWith("5V", StringComparison.Ordinal) => 0,
        "3V3" => 1,
        "VIN" => 2,
        _ when name.StartsWith("GND", StringComparison.Ordinal) => 3,
        _ when name.StartsWith("RESET", StringComparison.Ordinal) => 4,
        "AREF" or "IOREF" => 5,
        _ => 6,
    };

    private static int PinNumber(string name) =>
        int.TryParse(name.AsSpan(1), out int number) ? number : 0;

    /// <summary>
    /// Places the symbols: the board in the first column, then each part one column further than the nearest part it
    /// connects to (supply nets aside, since nearly everything shares them), stacked top to bottom in each column.
    /// Places the user chose are kept.
    /// </summary>
    private Dictionary<string, Point> Arrange(IReadOnlyDictionary<string, GridPoint> chosen)
    {
        var level = new Dictionary<string, int>();
        var queue = new Queue<string>();
        foreach (var symbol in Symbols.Where(symbol => "board" == symbol.Kind))
        {
            level[symbol.Part.Id] = 0;
            queue.Enqueue(symbol.Part.Id);
        }
        while (0 < queue.Count)
        {
            string id = queue.Dequeue();
            foreach (var net in netlist.Nets.Where(net => net.Pins.Any(pin => pin.Part == id)))
            {
                string? name = netNames.GetValueOrDefault(net);
                if (name is null or "GND" or "5V" or "3V3" || name.StartsWith('+') || name.StartsWith('-'))
                {
                    continue;
                }
                foreach (var other in PartPins(net).Select(other => other.Part).Distinct())
                {
                    if (!level.ContainsKey(other))
                    {
                        level[other] = level[id] + 1;
                        queue.Enqueue(other);
                    }
                }
            }
        }
        int last = level.Count > 0 ? level.Values.Max() + 1 : 0;
        // Each level fills columns top to bottom, starting a new column past the tallest of the board and
        // ColumnHeight, so the drawing stays about as wide as it is tall.
        double limit = Math.Max(ColumnHeight, Symbols.Where(symbol => "board" == symbol.Kind)
            .Select(symbol => symbol.Size.Height).DefaultIfEmpty(0).Max());
        var places = new Dictionary<string, Point>();
        double x = 0, y = 0, columnWidth = 0;
        bool boardColumn = false;
        foreach (var symbol in Symbols.OrderBy(symbol => level.GetValueOrDefault(symbol.Part.Id, last))
            .ThenBy(symbol => "chip" == symbol.Kind || "header" == symbol.Kind ? 0 : 1))
        {
            if (chosen.TryGetValue(symbol.Part.Id, out var place))
            {
                places[symbol.Part.Id] = new Point(place.X, place.Y);
                continue;
            }
            // The board keeps its column to itself; the rest flow down and across.
            bool isBoard = "board" == symbol.Kind;
            if (0 < y && (isBoard || boardColumn || limit < y + symbol.Size.Height))
            {
                x += columnWidth + LabelRoom;
                y = 0;
                columnWidth = 0;
            }
            boardColumn = isBoard;
            places[symbol.Part.Id] = new Point(x, y);
            y += symbol.Size.Height + 4;
            columnWidth = Math.Max(columnWidth, symbol.Size.Width);
        }
        return places;
    }

    /// <summary>A pin's stub end at the schematic's coordinates.</summary>
    public Point PinEnd(SchematicSymbol symbol, SchematicPin pin) => Places[symbol.Part.Id] + pin.End;
}
