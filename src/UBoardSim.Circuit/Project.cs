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
    public required string Id { get; set; }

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
    public required string From { get; set; }

    public required string To { get; set; }

    public string Color { get; set; } = "blue";

    /// <summary>Bend points between the two ends, for drawing only.</summary>
    public List<GridPoint>? Bends { get; set; }
}

/// <summary>A note saved with one version of a project file, and when that version was saved.</summary>
public sealed class VersionNote
{
    public DateTimeOffset Saved { get; set; }

    public required string Text { get; set; }
}

/// <summary>A design: parts and wires. Nets are computed from it (<see cref="Netlist"/>), never stored.</summary>
public sealed class Project
{
    public const int CurrentFormat = 1;

    public int Format { get; init; } = CurrentFormat;

    public List<PartInstance> Parts { get; init; } = [];

    public List<Wire> Wires { get; init; } = [];

    /// <summary>How the breadboard view is turned, in degrees clockwise (0, 90, 180, or 270), to match how the
    /// breadboard sits on the bench. It changes only the view.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int ViewRotation { get; set; }

    /// <summary>Where the schematic view shows parts the user moved, by part id; other parts are placed
    /// automatically. Connections are never stored here: the schematic is drawn from the nets.</summary>
    public Dictionary<string, GridPoint>? SchematicPlaces { get; set; }

    /// <summary>The notes saved with earlier versions of the file, oldest first.</summary>
    public List<VersionNote>? Notes { get; set; }

    public string ToJson() => JsonSerializer.Serialize(this, ProjectJson.Default.Project);

    public static Project FromJson(string json)
    {
        var project = JsonSerializer.Deserialize(json, ProjectJson.Default.Project)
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

    /// <summary>The part with <paramref name="id"/>, or null.</summary>
    public PartInstance? TryPart(string id) => Parts.FirstOrDefault(part => id == part.Id);

    /// <summary>A part setting's value: a number.</summary>
    public static JsonElement Value(double number) => JsonSerializer.SerializeToElement(number, ProjectJson.Default.Double);

    /// <summary>A part setting's value: text.</summary>
    public static JsonElement Value(string text) => JsonSerializer.SerializeToElement(text, ProjectJson.Default.String);
}

/// <summary>The project file's JSON form, generated at build time so it works in a trimmed browser build.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, WriteIndented = true)]
[JsonSerializable(typeof(Project))]
[JsonSerializable(typeof(double))]
[JsonSerializable(typeof(string))]
internal sealed partial class ProjectJson : JsonSerializerContext;
