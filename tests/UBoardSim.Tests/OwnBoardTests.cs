// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit;
using UBoardSim.Circuit.Packages;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Components;

namespace UBoardSim.Tests;

/// <summary>
/// The example of a board of one's own: a Feather-shaped RP2040 board drawn as a design, made into a part, and placed on a breadboard with a
/// battery. The tests that run it need the boot ROM and the PicoCheck sketch that PicoCircuitTests names, and are skipped without them.
/// </summary>
public class OwnBoardTests
{
    private static readonly PartLibrary Library = PartLibrary.Builtin();

    private static Project Example() =>
        Project.FromJson(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Projects", "rp2040-feather-shaped-board.ubsim")));

    private static CircuitSimulation Run(Project project)
    {
        string? rom = Environment.GetEnvironmentVariable("UBOARDSIM_RP2040_ROM"), program = Environment.GetEnvironmentVariable("UBOARDSIM_PICO_SKETCH_UF2");
        Assert.SkipUnless(null != rom && File.Exists(rom), "UBOARDSIM_RP2040_ROM does not name the boot ROM image.");
        Assert.SkipUnless(null != program && File.Exists(program), "UBOARDSIM_PICO_SKETCH_UF2 does not name a built UF2 file.");
        byte[] romImage = File.ReadAllBytes(rom!);
        var simulation = new CircuitSimulation(project, Library, picoRom: _ => romImage,
            binaryPrograms: new Dictionary<string, byte[]> { ["board"] = File.ReadAllBytes(program!) });
        simulation.PowerOn();
        return simulation;
    }

    [Fact(DisplayName = "Own board: the part has no problems, and its pins are a Feather's, two rows 0.8 in apart")]
    public void Part()
    {
        var design = Assert.Single(Example().Packages!);
        Assert.Empty(PartPackages.Problems(design, Library));
        var pins = PartPackages.Definition(design).Pins;
        Assert.Equal(16, pins.Count(pin => 8 == pin.Y));
        Assert.Equal(12, pins.Count(pin => 0 == pin.Y));
        Assert.Equal(4, pins.Where(pin => 0 == pin.Y).Min(pin => pin.X));
    }

    [Fact(DisplayName = "Own board: it runs a Pico's program from USB while its battery charges, and goes on from the battery without a reset")]
    public void Runs()
    {
        var simulation = Run(Example());
        Assert.Empty(simulation.Warnings);
        double Volts(string pin) => simulation.Volts(new PinRef("board", pin));
        simulation.RunMilliseconds(600);
        var chip = simulation.Picos["board/u1"];
        Assert.True(chip.IsOutput(15));
        Assert.Equal(3.3, Volts("3V3"), 0.01);
        Assert.Equal(5, Volts("VBUS"), 0.01);
        Assert.True(chip.Connections.UsbHost.SerialOpen);
        Assert.True(simulation.Part<LedState>("board/charge").IsOn);
        Assert.True(simulation.Part<LedState>("board/power").IsOn);
        Assert.InRange(simulation.CreateAmmeter("bat")!.Instant, -0.51, -0.49);

        simulation.Part<UsbCable>("board/usb").Set(0, 0);
        double before = simulation.Time;
        simulation.RunMilliseconds(100);
        Assert.Equal(0, Volts("VBUS"), 0.01);
        Assert.Equal(3.3, Volts("3V3"), 0.01);
        Assert.True(simulation.Picos["board/u1"].IsOutput(15));
        Assert.False(simulation.Part<LedState>("board/charge").IsOn);
        Assert.True(before < simulation.Time);
    }
}
