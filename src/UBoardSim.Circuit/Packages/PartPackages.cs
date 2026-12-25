// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Text;

namespace UBoardSim.Circuit.Packages;

/// <summary>
/// Packaged parts: a design saved with <see cref="Project.Package"/> set, placed in other designs as one part whose
/// header pins are the design's chosen pins. A design that places one keeps a copy of its design in
/// <see cref="Project.Packages"/>. Its pins are one row of header pins, or each where <see cref="PackagePin.At"/> puts it. To run, <see cref="Flatten"/> copies each packaged part's parts and wires into the
/// design under ids that start with the part's id and a slash (pkg1/u1), wires each header pin to the pin it stands for
/// inside, and adds the firmware the package carries.
/// </summary>
public static class PartPackages
{
    /// <summary>The parts list's group for packaged parts.</summary>
    public const string Category = "My parts";

    /// <summary>How far apart, in grid units, the flattened designs are placed, so no pin of one lands on another's
    /// hole.</summary>
    private const int Spacing = 1000;

    public static bool IsPackage(PartDefinition definition) => Category == definition.Category;

    /// <summary>Whether the part's pins are in one row, as a module's header, on a board that no one gave a size.</summary>
    public static bool IsHeader(PartDefinition definition) => null == definition.Board && definition.Pins.All(pin => 0 == pin.Y);

    /// <summary>Puts the pins in two rows <paramref name="width"/> tenths of an inch apart, numbered as a DIP's: the first half along the
    /// lower row from left to right, the rest along the upper row from right to left.</summary>
    public static void PlaceInTwoRows(PackageInfo info, int width)
    {
        int lower = (info.Pins.Count + 1) / 2;
        for (int i = 0; info.Pins.Count > i; ++i)
        {
            info.Pins[i].At = lower > i ? new GridPoint(i, width) : new GridPoint(2 * lower - 1 - i, 0);
        }
    }

    /// <summary>The part a packaged design is placed as: its pins where they are placed, the others in a row of header pins, 0.1 in apart.
    /// </summary>
    public static PartDefinition Definition(Project design)
    {
        var info = design.Package ?? throw new ArgumentException("The design is not a packaged part.", nameof(design));
        return new PartDefinition
        {
            Type = info.Type, Title = info.Title, Category = Category,
            Pins = info.Pins.Select((pin, i) => new PinDefinition(pin.Name, pin.At?.X ?? i, pin.At?.Y ?? 0, PinContact.Leg)).ToList(),
            Board = info.Board, Sockets = Sockets(design).Select(found => found.Socket).ToList(),
        };
    }

    private static readonly Lazy<PartLibrary> Builtin = new(PartLibrary.Builtin);

    /// <summary>The cable sockets on a board whose pins have places: those of its front panel's parts, each with the part and the socket
    /// inside that it is.</summary>
    private static List<(CableSocket Socket, PinRef Inside)> Sockets(Project design)
    {
        var info = design.Package!;
        var found = new List<(CableSocket, PinRef)>();
        foreach (string id in info.Panel ?? [])
        {
            if (design.TryPart(id) is not { } part || !Builtin.Value.Definitions.Any(known => part.Type == known.Type) || null == info.PanelPlaces || !info.PanelPlaces.TryGetValue(id, out var at)) continue;
            var placed = new PartInstance
            {
                Id = id, Type = part.Type, X = at.X, Y = at.Y,
                Rotation = null != info.PanelTurns && info.PanelTurns.TryGetValue(id, out int turn) ? turn : part.Rotation,
            };
            foreach (var socket in Builtin.Value.Definition(part.Type).Sockets)
            {
                string kind = CableSocket.IsBattery(socket.Name) ? CableSocket.Battery : CableSocket.Stemma;
                int number = 1 + found.Count(other => other.Item1.Name.StartsWith(kind, StringComparison.Ordinal));
                string name = 1 == number ? kind : $"{kind}{number}";
                var place = Netlist.PinPosition(placed, socket.Place);
                found.Add((new CableSocket(name, place.X, place.Y, socket.Conductors.Select(conductor => $"{name}_{conductor}").ToList()), new PinRef(id, socket.Name)));
            }
        }
        return found;
    }

    /// <summary>Adds the packaged parts a design places (and those they place) to <paramref name="library"/>.</summary>
    public static void Register(PartLibrary library, Project project)
    {
        foreach (var design in project.Packages ?? [])
        {
            if (null != design.Package)
            {
                library.Add(Definition(design));
                Register(library, design);
            }
        }
    }

    /// <summary>
    /// A part type for a new packaged part: its title in lowercase letters and digits joined by hyphens, after "part-",
    /// with a random suffix so that two people's parts of the same title differ.
    /// </summary>
    public static string NewType(string title)
    {
        var slug = new StringBuilder();
        foreach (char c in title.ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                slug.Append(c);
            }
            else if (0 < slug.Length && '-' != slug[^1])
            {
                slug.Append('-');
            }
        }
        string suffix = Random.Shared.Next(0x100000, 0x1000000).ToString("x6", CultureInfo.InvariantCulture);
        return $"part-{slug.ToString().Trim('-')}-{suffix}";
    }

    /// <summary>Problems that keep a design from being packaged: no title, no pins, a pin without a name or with
    /// another's name, or a pin standing for a pin the design does not have.</summary>
    public static List<string> Problems(Project design, PartLibrary library)
    {
        var problems = new List<string>();
        var info = design.Package;
        if (null == info)
        {
            problems.Add("The design is not a packaged part.");
            return problems;
        }
        if (string.IsNullOrWhiteSpace(info.Title))
        {
            problems.Add("The part needs a title.");
        }
        if (0 == info.Pins.Count)
        {
            problems.Add("The part needs at least one pin.");
        }
        var names = new HashSet<string>();
        foreach (var pin in info.Pins)
        {
            if (string.IsNullOrWhiteSpace(pin.Name) || pin.Name.Contains('.'))
            {
                problems.Add($"Pin \"{pin.Name}\": a pin needs a name without dots.");
            }
            else if (!names.Add(pin.Name))
            {
                problems.Add($"Two pins are named {pin.Name}.");
            }
            if (!HasPin(design, library, pin.Net))
            {
                problems.Add($"Pin {pin.Name}: {pin.Net} is not a pin of the design (name one as part.pin, such as u1.PC4 or bb.j17).");
            }
        }
        foreach (var place in Definition(design).Pins.GroupBy(pin => (pin.X, pin.Y)).Where(place => 1 < place.Count()))
        {
            problems.Add($"Pins {string.Join(" and ", place.Select(pin => pin.Name))} are at one place.");
        }
        if (info.Board is { } board && info.Pins.Any(pin => pin.At is { } at && (at.X < board.Left || at.Y < board.Top || at.X > board.Left + board.Width || at.Y > board.Top + board.Height)))
        {
            problems.Add("A pin is off the board: make the board larger, or move the pin.");
        }
        if (null != info.Programmable && null == design.TryPart(info.Programmable))
        {
            problems.Add($"Programs go to {info.Programmable}, which is not a part of the design.");
        }
        foreach (string id in info.Panel ?? [])
        {
            if (null == design.TryPart(id))
            {
                problems.Add($"The front panel shows {id}, which is not a part of the design.");
            }
        }
        return problems;
    }

    /// <summary>Follows a part of the design to its new id: in the pins, on the front panel, and as the microcontroller that takes programs.</summary>
    public static void Rename(PackageInfo info, string old, string name)
    {
        foreach (var pin in info.Pins.Where(pin => pin.Net.StartsWith(old + ".", StringComparison.Ordinal))) pin.Net = name + pin.Net[old.Length..];
        if (null != info.Panel && 0 <= info.Panel.IndexOf(old)) info.Panel[info.Panel.IndexOf(old)] = name;
        if (null != info.PanelPlaces && info.PanelPlaces.Remove(old, out var place)) info.PanelPlaces[name] = place;
        if (null != info.PanelTurns && info.PanelTurns.Remove(old, out int turn)) info.PanelTurns[name] = turn;
        if (old == info.Programmable) info.Programmable = name;
    }

    private static bool HasPin(Project design, PartLibrary library, string net)
    {
        int dot = net.IndexOf('.');
        if (0 >= dot || net.Length - 1 == dot || design.TryPart(net[..dot]) is not { } part)
        {
            return false;
        }
        Register(library, design);
        try
        {
            return library.Definition(part.Type).Pins.Any(pin => pin.Name == net[(dot + 1)..]);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// The design with each packaged part's insides copied in, and the programs to run: <paramref name="programs"/>,
    /// then the design's own <see cref="Project.Firmware"/>, then each package's firmware under its new ids. The
    /// packaged parts themselves stay, as their header pins. <paramref name="warnings"/> gets a line for each
    /// microcontroller inside a package that has no firmware.
    /// </summary>
    public static Project Flatten(Project project, IReadOnlyDictionary<string, string>? programs,
        out Dictionary<string, string> allPrograms, List<string> warnings)
    {
        var binaries = new Dictionary<string, byte[]>();
        return Flatten(project, programs, out allPrograms, binaries, warnings);
    }

    /// <summary>The same, where <paramref name="binaries"/> are programs in UF2 files, by part id: one for a placed part is added for the
    /// microcontroller inside that takes its programs (<see cref="PackageInfo.Programmable"/>).</summary>
    public static Project Flatten(Project project, IReadOnlyDictionary<string, string>? programs, out Dictionary<string, string> allPrograms,
        Dictionary<string, byte[]> binaries, List<string> warnings)
    {
        allPrograms = new Dictionary<string, string>(programs ?? new Dictionary<string, string>());
        foreach (var (id, hex) in project.Firmware ?? [])
        {
            allPrograms.TryAdd(id, hex);
        }
        var designs = (project.Packages ?? []).Where(design => null != design.Package)
            .ToDictionary(design => design.Package!.Type);
        if (0 == designs.Count || !project.Parts.Any(part => designs.ContainsKey(part.Type)))
        {
            return project;
        }
        var flat = Project.FromJson(project.ToJson());
        flat.Packages = null;
        flat.Firmware = null;
        int cursor = Right(flat.Parts) + Spacing;
        foreach (var outer in flat.Parts.Where(part => designs.ContainsKey(part.Type)).ToList())
        {
            var design = designs[outer.Type];
            var inner = Flatten(design, null, out var innerPrograms, warnings);
            if (ReferenceEquals(inner, design))
            {
                inner = Project.FromJson(design.ToJson());
            }
            string prefix = outer.Id + "/";
            string? programmed = design.Package!.Programmable;
            if (null != programmed && allPrograms.TryGetValue(outer.Id, out string? loaded))
            {
                innerPrograms[programmed] = loaded;
            }
            if (null != programmed && binaries.TryGetValue(outer.Id, out byte[]? binary))
            {
                binaries[prefix + programmed] = binary;
            }
            int dx = cursor - Left(inner.Parts);
            foreach (var part in inner.Parts)
            {
                flat.Parts.Add(new PartInstance
                {
                    Id = prefix + part.Id, Type = part.Type, X = part.X + dx, Y = part.Y, Rotation = part.Rotation,
                    Legs = part.Legs?.ToDictionary(leg => leg.Key, leg => new GridPoint(leg.Value.X + dx, leg.Value.Y)),
                    Params = part.Params, Program = programmed == part.Id ? outer.Program : null,
                });
                if (Simulation.BoardKinds.RunsHex(part.Type) && !innerPrograms.ContainsKey(part.Id))
                {
                    warnings.Add($"{outer.Id}: the packaged part has no firmware for {part.Id}, so it does nothing.");
                }
            }
            foreach (var wire in inner.Wires)
            {
                flat.Wires.Add(new Wire { From = prefix + wire.From, To = prefix + wire.To, Color = wire.Color });
            }
            foreach (var pin in design.Package.Pins)
            {
                flat.Wires.Add(new Wire { From = $"{outer.Id}.{pin.Name}", To = prefix + pin.Net });
            }
            foreach (var (socket, inside) in Sockets(design))
            {
                string outside = $"{outer.Id}.{socket.Name}";
                foreach (var wire in flat.Wires.Where(wire => outside == wire.From)) wire.From = prefix + inside;
                foreach (var wire in flat.Wires.Where(wire => outside == wire.To)) wire.To = prefix + inside;
            }
            foreach (var (id, hex) in innerPrograms)
            {
                allPrograms[prefix + id] = hex;
            }
            cursor = Right(flat.Parts) + Spacing;
        }
        return flat;
    }

    private static int Right(IEnumerable<PartInstance> parts) =>
        parts.SelectMany(Xs).DefaultIfEmpty(0).Max();

    private static int Left(IEnumerable<PartInstance> parts) =>
        parts.SelectMany(Xs).DefaultIfEmpty(0).Min();

    /// <summary>A part's origin and its legs' x, with room for its body (a board is about 40 units wide).</summary>
    private static IEnumerable<int> Xs(PartInstance part)
    {
        yield return part.X - 100;
        yield return part.X + 100;
        foreach (var leg in part.Legs?.Values ?? Enumerable.Empty<GridPoint>())
        {
            yield return leg.X;
        }
    }
}
