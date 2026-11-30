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
}

/// <summary>A pin of a part: its name, its position from the part's origin in tenths of an inch, and how it makes
/// contact.</summary>
public sealed record PinDefinition(string Name, int X, int Y, PinContact Contact);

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
