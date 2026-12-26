// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Circuit;

/// <summary>A pin of a placed part: "uno1.D13", "bb1.a12".</summary>
public readonly record struct PinRef(string Part, string Pin)
{
    public override string ToString() => $"{Part}.{Pin}";

    public static PinRef Parse(string text)
    {
        int dot = text.IndexOf('.');
        return 0 < dot && dot < text.Length - 1
            ? new PinRef(text[..dot], text[(dot + 1)..])
            : throw new FormatException($"\"{text}\" is not a part and a pin, such as uno1.D13.");
    }
}

/// <summary>Pins that are connected: by a part's own connections (a breadboard strip), by a wire, or by a leg in a
/// hole.</summary>
public sealed class Net(int index, IReadOnlyList<PinRef> pins)
{
    public int Index { get; } = index;

    public IReadOnlyList<PinRef> Pins { get; } = pins;

    public bool Contains(PinRef pin) => Pins.Contains(pin);
}

/// <summary>
/// The nets of a project. Pins connect through a part's internal connections (a breadboard's strips), through wires,
/// and by position: a leg at the same grid point as a hole or socket goes into it. Two legs at one point, or two
/// holes, do not connect to each other.
/// </summary>
public sealed class Netlist
{
    private readonly Dictionary<PinRef, Net> netOf = [];

    public IReadOnlyList<Net> Nets { get; }

    /// <summary>Legs that are in no hole and have no wire: a part not yet plugged in.</summary>
    public IReadOnlyList<PinRef> UnconnectedLegs { get; }

    private Netlist(IReadOnlyList<Net> nets, IReadOnlyList<PinRef> unconnectedLegs)
    {
        Nets = nets;
        UnconnectedLegs = unconnectedLegs;
        foreach (var net in nets)
        {
            foreach (var pin in net.Pins)
            {
                netOf[pin] = net;
            }
        }
    }

    /// <summary>The net of <paramref name="pin"/>; every pin of every part has one, alone if nothing touches it.</summary>
    public Net NetOf(PinRef pin) => netOf.TryGetValue(pin, out var net)
        ? net
        : throw new ArgumentException($"{pin} is not a pin of the project.", nameof(pin));

    /// <summary>The net of <paramref name="pin"/>, or null when the project has no such pin (its part was removed).</summary>
    public Net? FindNet(PinRef pin) => netOf.GetValueOrDefault(pin);

    public bool Connected(PinRef a, PinRef b) => NetOf(a) == NetOf(b);

    /// <summary>Where <paramref name="pin"/> of <paramref name="part"/> is on the grid.</summary>
    public static GridPoint PinPosition(PartInstance part, PinDefinition pin)
    {
        if (null != part.Legs && part.Legs.TryGetValue(pin.Name, out var leg))
        {
            return leg;
        }
        var (x, y) = (part.Rotation % 360) switch
        {
            90 or -270 => (-pin.Y, pin.X),
            180 or -180 => (-pin.X, -pin.Y),
            270 or -90 => (pin.Y, -pin.X),
            _ => (pin.X, pin.Y),
        };
        return new GridPoint(part.X + x, part.Y + y);
    }

    /// <summary>Where a placed part's cable socket is.</summary>
    public static BoardPoint SocketPosition(PartInstance part, CableSocket socket) => SocketPosition(new BoardPoint(part.X, part.Y), part.Rotation, socket);

    /// <summary>Where a socket is on a part at <paramref name="at"/>, turned <paramref name="rotation"/> degrees clockwise.</summary>
    public static BoardPoint SocketPosition(BoardPoint at, int rotation, CableSocket socket)
    {
        var (x, y) = ((rotation % 360 + 360) % 360) switch
        {
            90 => (-socket.Y, socket.X),
            180 => (-socket.X, -socket.Y),
            270 => (socket.Y, -socket.X),
            _ => (socket.X, socket.Y),
        };
        return new BoardPoint(at.X + x, at.Y + y);
    }

    /// <summary>The pins a wire joins: its two ends, or for a cable between two sockets each of its conductors' ends.</summary>
    private static IEnumerable<(PinRef One, PinRef Other)> Conductors(Dictionary<string, PartDefinition> definitions, PinRef from, PinRef to)
    {
        var one = definitions.GetValueOrDefault(from.Part)?.Socket(from.Pin);
        var other = definitions.GetValueOrDefault(to.Part)?.Socket(to.Pin);
        if (null == one && null == other)
        {
            return [(from, to)];
        }
        if (null == one || null == other || one.Conductors.Count != other.Conductors.Count)
        {
            throw new FormatException($"A cable from {from} to {to} does not end at two sockets of one kind.");
        }
        return one.Conductors.Zip(other.Conductors, (a, b) => (new PinRef(from.Part, a), new PinRef(to.Part, b)));
    }

    public static Netlist Build(Project project, PartLibrary library)
    {
        var pins = new List<PinRef>();
        var indexOf = new Dictionary<PinRef, int>();
        var definitions = new Dictionary<string, PartDefinition>();
        foreach (var part in project.Parts)
        {
            if (definitions.ContainsKey(part.Id))
            {
                throw new FormatException($"Two parts have the id \"{part.Id}\".");
            }
            var definition = library.Definition(part.Type);
            definitions[part.Id] = definition;
            foreach (string name in definition.Pins.Select(pin => pin.Name).Concat(definition.Sockets.SelectMany(socket => socket.Conductors)).Distinct())
            {
                var reference = new PinRef(part.Id, name);
                indexOf[reference] = pins.Count;
                pins.Add(reference);
            }
        }
        var parent = Enumerable.Range(0, pins.Count).ToArray();
        int Find(int i)
        {
            while (parent[i] != i)
            {
                parent[i] = parent[parent[i]];
                i = parent[i];
            }
            return i;
        }
        void Union(int a, int b) => parent[Find(a)] = Find(b);
        int IndexOf(PinRef pin) => indexOf.TryGetValue(pin, out int i)
            ? i
            : throw new FormatException($"A wire ends at {pin}, which is not a pin of the project.");

        var touched = new bool[pins.Count];
        foreach (var part in project.Parts)
        {
            foreach (var group in definitions[part.Id].InternalConnections)
            {
                int first = IndexOf(new PinRef(part.Id, group[0]));
                foreach (string name in group.Skip(1))
                {
                    Union(first, IndexOf(new PinRef(part.Id, name)));
                }
            }
        }
        foreach (var wire in project.Wires)
        {
            foreach (var (one, other) in Conductors(definitions, PinRef.Parse(wire.From), PinRef.Parse(wire.To)))
            {
                int from = IndexOf(one), to = IndexOf(other);
                Union(from, to);
                touched[from] = true;
                touched[to] = true;
            }
        }

        var holes = new Dictionary<GridPoint, List<int>>();
        var legs = new List<(int Index, GridPoint Point)>();
        foreach (var part in project.Parts)
        {
            foreach (var pin in definitions[part.Id].Pins)
            {
                int index = indexOf[new PinRef(part.Id, pin.Name)];
                var point = PinPosition(part, pin);
                if (PinContact.Hole == pin.Contact)
                {
                    if (!holes.TryGetValue(point, out var list))
                    {
                        holes[point] = list = [];
                    }
                    list.Add(index);
                }
                else
                {
                    legs.Add((index, point));
                }
            }
        }
        foreach (var (index, point) in legs)
        {
            if (holes.TryGetValue(point, out var list))
            {
                foreach (int hole in list)
                {
                    if (pins[hole].Part != pins[index].Part)
                    {
                        Union(index, hole);
                        touched[index] = true;
                    }
                }
            }
        }

        var groups = new Dictionary<int, List<PinRef>>();
        for (int i = 0; pins.Count > i; ++i)
        {
            int root = Find(i);
            if (!groups.TryGetValue(root, out var list))
            {
                groups[root] = list = [];
            }
            list.Add(pins[i]);
        }
        var nets = groups.Values.Select((list, i) => new Net(i, list)).ToList();
        var unconnected = legs.Where(leg => !touched[leg.Index]).Select(leg => pins[leg.Index]).ToList();
        return new Netlist(nets, unconnected);
    }
}
