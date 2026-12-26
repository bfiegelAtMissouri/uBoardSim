// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace UBoardSim.Circuit;

/// <summary>A point on the 0.1 in grid.</summary>
public readonly record struct GridPoint(int X, int Y);

/// <summary>A place on a packaged part's board, in tenths of an inch, which need not be whole.</summary>
public readonly record struct BoardPoint(double X, double Y);

/// <summary>A packaged part's board: its upper left corner and its size, in tenths of an inch, where its pins have their places.</summary>
public sealed record PackageBoard(double Left, double Top, double Width, double Height);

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

/// <summary>A packaged part's pin: its name, and the pin inside the design it stands for ("u1.PC4", "bb.j17").</summary>
public sealed class PackagePin
{
    public required string Name { get; set; }

    public required string Net { get; set; }

    /// <summary>Where the pin is on the placed part, in tenths of an inch; null for its place in one row, in the list's order.
    /// </summary>
    public GridPoint? At { get; set; }
}

/// <summary>A file that comes with a packaged part (a sketch, a schematic, notes), for others to learn from; its
/// content is Base64.</summary>
public sealed class PackageFile
{
    public required string Name { get; set; }

    public required string Content { get; set; }
}

/// <summary>What makes a design a packaged part: the part type it is placed as, its title and description, who made
/// it, its version, the pins it shows, in order along its header, and the files that come with it.</summary>
public sealed class PackageInfo
{
    public required string Type { get; set; }

    public required string Title { get; set; }

    public string? Description { get; set; }

    public string? Author { get; set; }

    public int Version { get; set; } = 1;

    public List<PackagePin> Pins { get; set; } = [];

    /// <summary>The ids of the design's parts shown on the placed part's front panel (a keypad, a screen, buttons,
    /// LEDs), live while the design runs; the rest stay inside.</summary>
    public List<string>? Panel { get; set; }

    /// <summary>Where front panel parts are on a placed part whose pins are not in one row: each part's origin, by id.</summary>
    public Dictionary<string, BoardPoint>? PanelPlaces { get; set; }

    /// <summary>How front panel parts with a place are turned on the board, in degrees clockwise (0, 90, 180, or 270) about their origins, by
    /// id, where that is not as they are in the design: a connector at the board's edge, say.</summary>
    public Dictionary<string, int>? PanelTurns { get; set; }

    /// <summary>The board's outline as its maker set it; null for one that fits its pins.</summary>
    public PackageBoard? Board { get; set; }

    /// <summary>The id of the design's microcontroller that runs the program a user loads for the placed part, as on a development board;
    /// null for a part whose firmware is its maker's.</summary>
    public string? Programmable { get; set; }

    public List<PackageFile>? Files { get; set; }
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

    /// <summary>The Wi-Fi network around the design's boards; null for one that takes any name and password.</summary>
    public WifiSettings? Wifi { get; set; }

    /// <summary>Where the schematic view shows parts the user moved, by part id; other parts are placed
    /// automatically. Connections are never stored here: the schematic is drawn from the nets.</summary>
    public Dictionary<string, GridPoint>? SchematicPlaces { get; set; }

    /// <summary>The notes saved with earlier versions of the file, oldest first.</summary>
    public List<VersionNote>? Notes { get; set; }

    /// <summary>Present when this design is a packaged part (a .ubpart file): its name, its pins, and the files that
    /// come with it.</summary>
    public PackageInfo? Package { get; set; }

    /// <summary>Programs kept in the file, as Intel HEX by part id: a packaged part carries its microcontrollers'
    /// firmware, so it runs wherever it is placed.</summary>
    public Dictionary<string, string>? Firmware { get; set; }

    /// <summary>The designs of the packaged parts this design places, each a copy, so the file opens anywhere.</summary>
    public List<Project>? Packages { get; set; }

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

/// <summary>The Wi-Fi network of a design: the name its router answers to, and its password (empty to take any). A
/// board that asks for another name does not find it, and one with another password is refused.</summary>
public sealed class WifiSettings
{
    public string Name { get; set; } = "";

    public string Password { get; set; } = "";

    /// <summary>The TCP ports of the boards that are offered on this computer; null for port 80 alone.</summary>
    public List<ushort>? Ports { get; set; }
}
