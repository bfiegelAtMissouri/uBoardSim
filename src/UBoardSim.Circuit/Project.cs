// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace UBoardSim.Circuit;

/// <summary>A point on the 0.1 in grid.</summary>
public readonly record struct GridPoint(int X, int Y);

/// <summary>
/// A part placed in a project: its kind, its position and rotation (0, 90, 180, or 270 degrees clockwise about its
/// origin), the positions of its legs when it has flexible leads, and its parameters (a resistor's ohms).
/// </summary>
public sealed class PartInstance
{
    public required string Id { get; init; }

    public required string Type { get; init; }

    public int X { get; set; }

    public int Y { get; set; }

    public int Rotation { get; set; }

    /// <summary>Where each leg of a part with flexible leads is, by pin name, in grid units of the project.</summary>
    public Dictionary<string, GridPoint>? Legs { get; set; }

    public Dictionary<string, JsonElement>? Params { get; set; }

    /// <summary>The program a board runs: a HEX file's name, relative to the project file.</summary>
    public string? Program { get; set; }
}

/// <summary>A jumper wire between two pins, each named "part.pin" (a breadboard hole is a pin: "bb1.a12").</summary>
public sealed class Wire
{
    public required string From { get; init; }

    public required string To { get; init; }

    public string Color { get; set; } = "blue";

    /// <summary>Bend points between the two ends, for drawing only.</summary>
    public List<GridPoint>? Bends { get; set; }
}

/// <summary>A design: parts and wires. Nets are computed from it (<see cref="Netlist"/>), never stored.</summary>
public sealed class Project
{
    public const int CurrentFormat = 1;

    public int Format { get; init; } = CurrentFormat;

    public List<PartInstance> Parts { get; init; } = [];

    public List<Wire> Wires { get; init; } = [];

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    public static Project FromJson(string json)
    {
        var project = JsonSerializer.Deserialize<Project>(json, Options)
            ?? throw new FormatException("The project file is empty.");
        if (CurrentFormat < project.Format)
        {
            throw new FormatException(
                $"The project file has format {project.Format}; this version reads up to format {CurrentFormat}.");
        }
        return project;
    }

    public PartInstance Part(string id) => Parts.FirstOrDefault(part => id == part.Id)
        ?? throw new ArgumentException($"The project has no part \"{id}\".", nameof(id));
}
