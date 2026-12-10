// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit;

namespace UBoardSim.Tests;

/// <summary>Nets computed from a project's parts and wires: breadboard strips, legs in holes, and jumper wires.</summary>
public class NetlistTests
{
    private static readonly PartLibrary Library = PartLibrary.Builtin();

    private static PinRef P(string text) => PinRef.Parse(text);

    /// <summary>An 830-point breadboard at the origin.</summary>
    private static Project WithBreadboard(params PartInstance[] parts)
    {
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "bb1", Type = "breadboard-830" });
        project.Parts.AddRange(parts);
        return project;
    }

    [Fact(DisplayName = "Netlist: a breadboard connects a column's five holes on each side of the gap, not across it")]
    public void BreadboardStrips()
    {
        var nets = Netlist.Build(WithBreadboard(), Library);
        Assert.True(nets.Connected(P("bb1.a5"), P("bb1.e5")));
        Assert.True(nets.Connected(P("bb1.f5"), P("bb1.j5")));
        Assert.False(nets.Connected(P("bb1.e5"), P("bb1.f5")));
        Assert.False(nets.Connected(P("bb1.a5"), P("bb1.a6")));
        Assert.True(nets.Connected(P("bb1.tp1"), P("bb1.tp50")));
        Assert.False(nets.Connected(P("bb1.tp1"), P("bb1.tn1")));
    }

    [Fact(DisplayName = "Netlist: an 830-point board has 63 columns of 10 holes and four rails of 50; a 400-point board 30 columns and rails of 25")]
    public void BreadboardSize()
    {
        var board = Library.Definition("breadboard-830");
        Assert.Equal(63 * 10 + 4 * 50, board.Pins.Count);
        var small = Library.Definition("breadboard-400");
        Assert.Equal(30 * 10 + 4 * 25, small.Pins.Count);
    }

    [Fact(DisplayName = "Netlist: a resistor's legs placed in two columns join each column's strip")]
    public void ResistorLegs()
    {
        var resistor = new PartInstance
        {
            Id = "r1", Type = "resistor",
            Legs = new() { ["1"] = new GridPoint(9, 0), ["2"] = new GridPoint(13, 0) }, // holes a10 and a14
        };
        var nets = Netlist.Build(WithBreadboard(resistor), Library);
        Assert.True(nets.Connected(P("r1.1"), P("bb1.e10")));
        Assert.True(nets.Connected(P("r1.2"), P("bb1.c14")));
        Assert.False(nets.Connected(P("r1.1"), P("r1.2")));
        Assert.Empty(nets.UnconnectedLegs);
    }

    [Fact(DisplayName = "Netlist: a DIP straddling the gap puts each pin in its own column; rotation moves the pins")]
    public void DipAcrossGap()
    {
        var chip = new PartInstance { Id = "u1", Type = "cd4511", X = 20, Y = 4 }; // pins 9 to 16 on row e, 1 to 8 on f
        var nets = Netlist.Build(WithBreadboard(chip), Library);
        Assert.True(nets.Connected(P("u1.B"), P("bb1.j21"))); // pin 1 at column 21, row f
        Assert.True(nets.Connected(P("u1.VSS"), P("bb1.f28"))); // pin 8
        Assert.True(nets.Connected(P("u1.e"), P("bb1.a28"))); // pin 9 above pin 8
        Assert.True(nets.Connected(P("u1.VDD"), P("bb1.a21"))); // pin 16 above pin 1
        Assert.False(nets.Connected(P("u1.B"), P("u1.VDD")));

        var turned = new PartInstance { Id = "u1", Type = "cd4511", X = 27, Y = 7, Rotation = 180 };
        nets = Netlist.Build(WithBreadboard(turned), Library);
        Assert.True(nets.Connected(P("u1.B"), P("bb1.a28"))); // pin 1 now upper right
        Assert.True(nets.Connected(P("u1.VDD"), P("bb1.f28")));
    }

    [Fact(DisplayName = "Netlist: a wire joins an Uno pin to a breadboard hole; the Uno's GND pins and SDA/A4 are joined")]
    public void WiresAndBoardPins()
    {
        var project = WithBreadboard(new PartInstance { Id = "uno1", Type = "arduino-uno-r3", X = 0, Y = 30 });
        project.Wires.Add(new Wire { From = "uno1.D13", To = "bb1.a40" });
        project.Wires.Add(new Wire { From = "uno1.GND1", To = "bb1.tn3" });
        var nets = Netlist.Build(project, Library);
        Assert.True(nets.Connected(P("uno1.D13"), P("bb1.e40")));
        Assert.True(nets.Connected(P("uno1.GND3"), P("bb1.tn40")));
        Assert.True(nets.Connected(P("uno1.SDA"), P("uno1.A4")));
        Assert.False(nets.Connected(P("uno1.D13"), P("uno1.D12")));
    }

    [Fact(DisplayName = "Netlist: a leg in no hole and on no wire is reported unconnected; two legs at one point do not connect")]
    public void UnconnectedLegs()
    {
        var project = new Project();
        project.Parts.Add(new PartInstance
        {
            Id = "r1", Type = "resistor", Legs = new() { ["1"] = new GridPoint(0, 0), ["2"] = new GridPoint(4, 0) },
        });
        project.Parts.Add(new PartInstance
        {
            Id = "r2", Type = "resistor", Legs = new() { ["1"] = new GridPoint(0, 0), ["2"] = new GridPoint(0, 4) },
        });
        var nets = Netlist.Build(project, Library);
        Assert.False(nets.Connected(P("r1.1"), P("r2.1")));
        Assert.Equal(4, nets.UnconnectedLegs.Count);
    }

    [Fact(DisplayName = "Netlist: a wire to a pin that does not exist is an error naming the pin")]
    public void BadWire()
    {
        var project = WithBreadboard();
        project.Wires.Add(new Wire { From = "bb1.a1", To = "uno1.D13" });
        var error = Assert.Throws<FormatException>(() => Netlist.Build(project, Library));
        Assert.Contains("uno1.D13", error.Message);
    }

    [Fact(DisplayName = "Project file: version notes keep their text and their time, offset included")]
    public void VersionNotesRoundTrip()
    {
        var project = WithBreadboard();
        var saved = new DateTimeOffset(2026, 9, 14, 10, 30, 0, TimeSpan.FromHours(-5));
        project.Notes = [new VersionNote { Saved = saved, Text = "Added the keypad" }];
        string json = project.ToJson();
        var note = Assert.Single(Project.FromJson(json).Notes!);
        Assert.Equal("Added the keypad", note.Text);
        Assert.Equal(saved, note.Saved);
        Assert.Equal(saved.Offset, note.Saved.Offset);
        Assert.Contains("\"saved\": \"2026-09-14T10:30:00-05:00\"", json);
        Assert.DoesNotContain("notes", WithBreadboard().ToJson());
    }

    [Fact(DisplayName = "Project file: parts, legs, parameters, and wires survive a save and a load")]
    public void ProjectRoundTrip()
    {
        var project = WithBreadboard(
            new PartInstance { Id = "uno1", Type = "arduino-uno-r3", Y = 30, Program = "TicTacToe.hex" },
            new PartInstance
            {
                Id = "r1", Type = "resistor", Legs = new() { ["1"] = new GridPoint(9, 0), ["2"] = new GridPoint(13, 0) },
                Params = new() { ["ohms"] = System.Text.Json.JsonDocument.Parse("330").RootElement },
            });
        project.Wires.Add(new Wire { From = "uno1.A1", To = "bb1.a10", Color = "orange", Bends = [new GridPoint(5, 20)] });
        string json = project.ToJson();
        var loaded = Project.FromJson(json);
        Assert.Equal(json, loaded.ToJson());
        Assert.Equal(330, loaded.Part("r1").Params!["ohms"].GetInt32());
        Assert.Equal(new GridPoint(13, 0), loaded.Part("r1").Legs!["2"]);
        Assert.Equal("TicTacToe.hex", loaded.Part("uno1").Program);
        Assert.Contains("\"from\": \"uno1.A1\"", json);
    }

    [Fact(DisplayName = "Project file: a newer format is refused with the versions named")]
    public void NewerFormat()
    {
        var error = Assert.Throws<FormatException>(() => Project.FromJson("{\"format\": 2, \"parts\": [], \"wires\": []}"));
        Assert.Contains("format 2", error.Message);
    }

    [Fact(DisplayName = "Library: the screen's header runs BL to GND along the breadboard")]
    public void ScreenHeader()
    {
        var screen = Library.Definition("st7789-240x320");
        Assert.Equal(["BL", "CS", "DC", "RST", "SDA", "SCL", "VCC", "GND"], screen.Pins.Select(pin => pin.Name));
    }

    [Fact(DisplayName = "Library: the KYX-3102AS has the measured pins, with no pin at positions 3, 5, 10, and 11")]
    public void SevenSegmentPins()
    {
        var display = Library.Definition("kyx-3102as");
        Assert.Equal(["f", "g", "COM", "e", "d", "c", "DP", "NC", "b", "a"], display.Pins.Select(pin => pin.Name));
        Assert.Equal(new PinDefinition("COM", 3, 3, PinContact.Leg), display.Pin("COM")); // rows 0.3 in apart
        Assert.Equal(new PinDefinition("a", 0, 0, PinContact.Leg), display.Pin("a")); // pin 14, above pin 1
    }

    [Fact(DisplayName = "Library: the KYX-3101B has the lab's pins, with no pin at positions 4, 5, and 12, and its two common pins joined")]
    public void Kyx3101bPins()
    {
        var display = Library.Definition("kyx-3101b");
        Assert.Equal(["a", "f", "COM", "LDP", "e", "d", "RDP", "c", "g", "b", "COM2"], display.Pins.Select(pin => pin.Name));
        Assert.Equal(new PinDefinition("a", 0, 3, PinContact.Leg), display.Pin("a")); // pin 1
        Assert.Equal(new PinDefinition("COM2", 0, 0, PinContact.Leg), display.Pin("COM2")); // pin 14, above pin 1
        Assert.Contains(display.InternalConnections, group => group.Contains("COM") && group.Contains("COM2"));
    }
}
