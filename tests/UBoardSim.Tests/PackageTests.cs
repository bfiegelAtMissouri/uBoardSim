// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit;
using UBoardSim.Circuit.Packages;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Avr;

namespace UBoardSim.Tests;

/// <summary>Packaged parts: a design saved as a part, placed in another design, and run as the parts inside it.</summary>
public class PackageTests
{
    private static PartInstance Resistor(string id, (int X, int Y) first, (int X, int Y) second, double ohms) => new()
    {
        Id = id, Type = "resistor", X = first.X, Y = first.Y,
        Legs = new Dictionary<string, GridPoint> { ["1"] = new(first.X, first.Y), ["2"] = new(second.X, second.Y) },
        Params = new() { ["ohms"] = Project.Value(ohms) },
    };

    /// <summary>A divider of two 10 kΩ resistors on a breadboard: IN (a1), OUT (a10), and GND (a20).</summary>
    private static Project Divider()
    {
        var design = new Project
        {
            Package = new PackageInfo
            {
                Type = "part-divider-000001", Title = "Divider", Author = "Test",
                Pins =
                [
                    new PackagePin { Name = "IN", Net = "bb.a1" },
                    new PackagePin { Name = "OUT", Net = "bb.a10" },
                    new PackagePin { Name = "GND", Net = "bb.a20" },
                ],
                Files = [new PackageFile { Name = "notes.txt", Content = Convert.ToBase64String("Two equal resistors."u8.ToArray()) }],
            },
        };
        design.Parts.Add(new PartInstance { Id = "bb", Type = "breadboard-830" });
        design.Parts.Add(Resistor("r1", (0, 2), (9, 2), 10_000));
        design.Parts.Add(Resistor("r2", (9, 3), (19, 3), 10_000));
        return design;
    }

    /// <summary>A design on a bench supply that places <paramref name="design"/> as p1 and wires IN and GND.</summary>
    private static Project Placing(Project design, double volts = 5)
    {
        var project = new Project { Packages = [design] };
        project.Parts.Add(new PartInstance { Id = "vcc", Type = "dc-supply", Params = new() { ["volts"] = Project.Value(volts) } });
        project.Parts.Add(new PartInstance { Id = "p1", Type = design.Package!.Type, X = 0, Y = 20 });
        project.Wires.Add(new Wire { From = "vcc.+", To = $"p1.{design.Package.Pins[0].Name}" });
        project.Wires.Add(new Wire { From = "vcc.-", To = "p1.GND" });
        return project;
    }

    [Fact(DisplayName = "Packages: a packaged divider runs as its resistors, its pins wired to the pins they stand for")]
    public void DividerRuns()
    {
        var project = Placing(Divider());
        var simulation = new CircuitSimulation(project, PartLibrary.Builtin());
        Assert.Empty(simulation.Warnings);
        Assert.Equal(2.5, simulation.Volts(new PinRef("p1", "OUT")), 3);
        Assert.Equal(2.5, simulation.Volts(new PinRef("p1/bb", "a10")), 3);
        // The design placing it is unchanged.
        Assert.Equal(["vcc", "p1"], project.Parts.Select(part => part.Id));
    }

    [Fact(DisplayName = "Packages: a packaged part placed twice, and inside another packaged part, runs each copy on its own")]
    public void PlacedTwiceAndNested()
    {
        var divider = Divider();
        // A quarter: two dividers in a row, packaged with IN, OUT, and GND.
        var quarter = new Project
        {
            Package = new PackageInfo
            {
                Type = "part-quarter-000002", Title = "Quarter",
                Pins =
                [
                    new PackagePin { Name = "IN", Net = "d1.IN" },
                    new PackagePin { Name = "OUT", Net = "d2.OUT" },
                    new PackagePin { Name = "GND", Net = "d1.GND" },
                ],
            },
            Packages = [divider],
        };
        quarter.Parts.Add(new PartInstance { Id = "d1", Type = divider.Package!.Type });
        quarter.Parts.Add(new PartInstance { Id = "d2", Type = divider.Package.Type, X = 10 });
        quarter.Wires.Add(new Wire { From = "d1.OUT", To = "d2.IN" });
        quarter.Wires.Add(new Wire { From = "d1.GND", To = "d2.GND" });
        var project = Placing(quarter, 8);
        var simulation = new CircuitSimulation(project, PartLibrary.Builtin());
        Assert.Empty(simulation.Warnings);
        // The second divider loads the first: 8 V × (10k ∥ 20k) / (10k + 10k ∥ 20k) = 3.2 V, halved again: 1.6 V.
        Assert.Equal(3.2, simulation.Volts(new PinRef("p1/d1", "OUT")), 3);
        Assert.Equal(1.6, simulation.Volts(new PinRef("p1", "OUT")), 3);
    }

    [Fact(DisplayName = "Packages: a packaged ATmega328P runs the firmware the package carries")]
    public void FirmwareRuns()
    {
        var firmware = AvrAssembler.Assemble("""
            sbi 0x04, 5
            sbi 0x05, 5
            loop: rjmp loop
            """, AvrAssembler.FlashBytes);
        Assert.True(firmware.Succeeded);
        // The chip with pin 1 at f11: VCC f17, GND f18, PB5 e20.
        var design = new Project
        {
            Package = new PackageInfo
            {
                Type = "part-blinker-000003", Title = "PB5 high",
                Pins =
                [
                    new PackagePin { Name = "VCC", Net = "bb.j17" },
                    new PackagePin { Name = "OUT", Net = "bb.a20" },
                    new PackagePin { Name = "GND", Net = "bb.j18" },
                ],
            },
            Firmware = new() { ["chip"] = firmware.ToIntelHex() },
        };
        design.Parts.Add(new PartInstance { Id = "bb", Type = "breadboard-830" });
        design.Parts.Add(new PartInstance { Id = "chip", Type = BoardKinds.Atmega328p, X = 10, Y = 4 });
        var project = Placing(design);
        project.Parts.Add(Resistor("r1", (0, 40), (4, 40), 330));
        project.Parts.Add(new PartInstance
        {
            Id = "led1", Type = "led", X = 10, Y = 40,
            Legs = new Dictionary<string, GridPoint> { ["A"] = new(10, 40), ["K"] = new(11, 40) },
        });
        project.Wires.Add(new Wire { From = "p1.OUT", To = "r1.1" });
        project.Wires.Add(new Wire { From = "r1.2", To = "led1.A" });
        project.Wires.Add(new Wire { From = "led1.K", To = "vcc.-" });
        var simulation = new CircuitSimulation(project, PartLibrary.Builtin());
        Assert.Empty(simulation.Warnings);
        Assert.Contains("p1/chip", simulation.Boards.Keys);
        simulation.PowerOn();
        simulation.RunMilliseconds(100);
        Assert.True(simulation.Part<LedState>("led1").IsOn);

        // Without the firmware, the chip does nothing, and a warning says so.
        design.Firmware = null;
        var empty = new CircuitSimulation(Placing(design), PartLibrary.Builtin());
        Assert.Contains(empty.Warnings, warning => warning.Contains("no firmware for chip", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Packages: a part's title, pins, front panel, and files are checked, and survive a save as JSON")]
    public void ProblemsAndJson()
    {
        var library = PartLibrary.Builtin();
        var design = Divider();
        Assert.Empty(PartPackages.Problems(design, library));
        design.Package!.Pins.Add(new PackagePin { Name = "OUT", Net = "bb.z99" });
        var problems = PartPackages.Problems(design, library);
        Assert.Contains("Two pins are named OUT.", problems);
        Assert.Contains(problems, problem => problem.StartsWith("Pin OUT: bb.z99", StringComparison.Ordinal));
        design.Package.Pins.RemoveAt(3);
        design.Package.Panel = ["r1", "led9"];
        Assert.Equal(["The front panel shows led9, which is not a part of the design."], PartPackages.Problems(design, library));

        var copy = Project.FromJson(design.ToJson());
        Assert.Equal("Divider", copy.Package!.Title);
        Assert.Equal(["IN", "OUT", "GND"], copy.Package.Pins.Select(pin => pin.Name));
        Assert.Equal("Two equal resistors.", System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(copy.Package.Files![0].Content)));

        var definition = PartPackages.Definition(copy);
        Assert.Equal(PartPackages.Category, definition.Category);
        Assert.Equal([(0, 0), (1, 0), (2, 0)], definition.Pins.Select(pin => (pin.X, pin.Y)));
        Assert.Matches("^part-my-i2c-board-[0-9a-f]{6}$", PartPackages.NewType("My I2C board!"));
    }

    [Fact(DisplayName = "Packages: pins sit in two rows numbered as a DIP's, or where they are placed; two at one place are a problem")]
    public void PlacedPins()
    {
        var library = PartLibrary.Builtin();
        var design = Divider();
        var info = design.Package!;
        info.Pins.Add(new PackagePin { Name = "GND2", Net = "bb.a20" });
        Assert.True(PartPackages.IsHeader(PartPackages.Definition(design)));
        PartPackages.PlaceInTwoRows(info, 6);
        info.Panel = ["r1"];
        info.PanelPlaces = new() { ["r1"] = new(0.5, 3) };
        info.Board = new PackageBoard(-1, -0.5, 12, 9);
        Assert.Empty(PartPackages.Problems(design, library));

        var copy = Project.FromJson(design.ToJson());
        var definition = PartPackages.Definition(copy);
        Assert.False(PartPackages.IsHeader(definition));
        Assert.Equal([("IN", 0, 6), ("OUT", 1, 6), ("GND", 1, 0), ("GND2", 0, 0)], definition.Pins.Select(pin => (pin.Name, pin.X, pin.Y)));
        Assert.Equal(new BoardPoint(0.5, 3), copy.Package!.PanelPlaces!["r1"]);
        Assert.Equal(info.Board, copy.Package.Board);
        Assert.Equal(info.Board, PartPackages.Definition(copy).Board);
        PartPackages.Rename(copy.Package, "r1", "top");
        Assert.Equal(new BoardPoint(0.5, 3), copy.Package.PanelPlaces["top"]);
        Assert.DoesNotContain(copy.Package.Pins, pin => pin.Net.StartsWith("r1.", StringComparison.Ordinal));

        info.Pins[1].At = info.Pins[0].At;
        Assert.Equal(["Pins IN and OUT are at one place."], PartPackages.Problems(design, library));
        info.Pins[1].At = new(9, 6);
        info.Programmable = "u7";
        Assert.Equal(["Programs go to u7, which is not a part of the design."], PartPackages.Problems(design, library));
    }

    [Fact(DisplayName = "Packages: a program loaded for a placed board, HEX or UF2, goes to the microcontroller inside that takes it")]
    public void Programmable()
    {
        var design = new Project
        {
            Package = new PackageInfo
            {
                Type = "part-board-000004", Title = "Board", Programmable = "chip",
                Pins = [new PackagePin { Name = "VCC", Net = "bb.j17" }, new PackagePin { Name = "GND", Net = "bb.j18" }],
            },
            Firmware = new() { ["chip"] = "the maker's" },
        };
        design.Parts.Add(new PartInstance { Id = "bb", Type = "breadboard-830" });
        design.Parts.Add(new PartInstance { Id = "chip", Type = BoardKinds.Atmega328p, X = 10, Y = 4 });
        var project = Placing(design);
        var binaries = new Dictionary<string, byte[]>();
        PartPackages.Flatten(project, null, out var programs, binaries, []);
        Assert.Equal("the maker's", programs["p1/chip"]);
        Assert.Empty(binaries);
        binaries["p1"] = [1, 2, 3];
        PartPackages.Flatten(project, new Dictionary<string, string> { ["p1"] = "the user's" }, out programs, binaries, []);
        Assert.Equal("the user's", programs["p1/chip"]);
        Assert.Equal([1, 2, 3], binaries["p1/chip"]);
    }
}
