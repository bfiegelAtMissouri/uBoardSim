// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Circuit;

/// <summary>How a pin makes contact: a leg or header pin goes into a hole or socket at the same position.</summary>
public enum PinContact
{
    /// <summary>A lead or header pin, which goes into a hole or socket.</summary>
    Leg,

    /// <summary>A breadboard hole or a header socket, which takes a leg.</summary>
    Hole,

    /// <summary>A socket for a cable with several conductors (<see cref="CableSocket"/>).</summary>
    Cable,
}

/// <summary>A pin of a part: its name, its position from the part's origin in tenths of an inch, and how it makes
/// contact.</summary>
public sealed record PinDefinition(string Name, int X, int Y, PinContact Contact);

/// <summary>A socket that takes one end of a cable, such as Adafruit's STEMMA QT for I2C: its name, its position, and the part's
/// own pins that the cable's conductors reach, in the cable's order. A name that is no pin of the part is a contact of the socket alone.
/// A cable is a wire between two sockets.</summary>
public sealed record CableSocket(string Name, double X, double Y, IReadOnlyList<string> Conductors)
{
    /// <summary>The names of the sockets on STEMMA QT boards, whose cable has ground, power, SDA, and SCL.</summary>
    public const string Stemma = "QT", SecondStemma = "QT2";

    /// <summary>The name of the socket for a battery's plug, a JST PH with two contacts, + and -.</summary>
    public const string Battery = "JST";

    /// <summary>Whether it takes a battery's plug and not a STEMMA QT cable. The sockets of a packaged board have the names of its parts' sockets,
    /// with a number after them where there are several.</summary>
    public static bool IsBattery(string name) => name.StartsWith(Battery, StringComparison.Ordinal);

    /// <summary>The power contact of a STEMMA QT socket whose supply the board switches.</summary>
    public const string SwitchedSupply = "QT_3V";

    /// <summary>The socket as a pin, to start or end a wire at. Its place is <see cref="Netlist.SocketPosition"/>'s, which need not be a hole's.</summary>
    public PinDefinition End { get; } = new(Name, (int)Math.Round(X), (int)Math.Round(Y), PinContact.Cable);
}

/// <summary>
/// A kind of part: its pins, and the groups of pins it connects inside itself (a breadboard's strips, a switch's
/// two pins on one side). A part with flexible leads (a resistor, an LED) has each leg placed on its own, so its
/// pins' positions here are only their defaults.
/// </summary>
public sealed class PartDefinition
{
    public required string Type { get; init; }

    public required string Title { get; init; }

    public required IReadOnlyList<PinDefinition> Pins { get; init; }

    /// <summary>The design that a packaged part is made of; null for any other part.</summary>
    public Project? Design { get; init; }

    /// <summary>The outline of a packaged part's board, where its maker set one.</summary>
    public PackageBoard? Board { get; init; }

    /// <summary>The part's sockets for cables; their names are no pins'.</summary>
    public IReadOnlyList<CableSocket> Sockets { get; init; } = [];

    /// <summary>The socket named <paramref name="name"/>, or null.</summary>
    public CableSocket? Socket(string name) => Sockets.FirstOrDefault(socket => name == socket.Name);

    /// <summary>Groups of pins connected inside the part.</summary>
    public IReadOnlyList<IReadOnlyList<string>> InternalConnections { get; init; } = [];

    /// <summary>True when each leg is placed on its own (resistors, capacitors, LEDs, diodes).</summary>
    public bool FlexibleLeads { get; init; }

    /// <summary>The text printed on the part, such as a chip's number.</summary>
    public string? Marking { get; init; }

    /// <summary>The parts list's group for the part.</summary>
    public string Category { get; init; } = "Parts";

    private Dictionary<string, PinDefinition>? pinsByName;

    public PinDefinition Pin(string name)
    {
        pinsByName ??= Pins.ToDictionary(pin => pin.Name);
        return pinsByName.TryGetValue(name, out var pin)
            ? pin
            : throw new ArgumentException($"A {Title} has no pin \"{name}\".", nameof(name));
    }

    public bool HasPin(string name)
    {
        pinsByName ??= Pins.ToDictionary(pin => pin.Name);
        return pinsByName.ContainsKey(name);
    }
}
