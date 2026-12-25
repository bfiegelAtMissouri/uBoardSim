// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.Tests;

/// <summary>
/// A bare RP2040 on the breadboard with the circuit its data sheet asks for: a regulator, a crystal, a flash chip, and USB. The tests
/// that run it need the boot ROM and the PicoCheck sketch that PicoCircuitTests names, and are skipped without them.
/// </summary>
public class Rp2040ChipCircuitTests
{
    private static readonly PartLibrary Library = PartLibrary.Builtin();

    /// <summary>The minimal design's connections.</summary>
    private static readonly (string From, string To)[] Wiring =
    [
        ("usb.VBUS", "reg.IN"), ("usb.GND", "reg.GND"), ("usb.GND", "u1.GND"), ("u1.TESTEN", "u1.GND"),
        ("reg.OUT", "u1.IOVDD"), ("reg.OUT", "u1.IOVDD2"), ("reg.OUT", "u1.IOVDD3"), ("reg.OUT", "u1.IOVDD4"), ("reg.OUT", "u1.IOVDD5"),
        ("reg.OUT", "u1.IOVDD6"), ("reg.OUT", "u1.VREG_VIN"), ("reg.OUT", "u1.USB_VDD"), ("reg.OUT", "u1.ADC_AVDD"),
        ("u1.VREG_VOUT", "u1.DVDD"), ("u1.VREG_VOUT", "u1.DVDD2"),
        ("y1.1", "u1.XIN"), ("y1.2", "rx.1"), ("rx.2", "u1.XOUT"),
        ("flash./CS", "u1.QSPI_SS"), ("flash.CLK", "u1.QSPI_SCLK"), ("flash.DI", "u1.QSPI_SD0"), ("flash.DO", "u1.QSPI_SD1"),
        ("flash./WP", "u1.QSPI_SD2"), ("flash./HOLD", "u1.QSPI_SD3"), ("flash.VCC", "reg.OUT"), ("flash.GND", "u1.GND"),
        ("usb.D+", "rp.1"), ("rp.2", "u1.USB_DP"), ("usb.D-", "rm.1"), ("rm.2", "u1.USB_DM"),
        ("u1.GPIO15", "rl.1"), ("rl.2", "led1.A"), ("led1.K", "u1.GND"),
        ("u1.QSPI_SS", "rb.1"), ("rb.2", "bootsel.1"), ("bootsel.3", "u1.GND"), ("u1.RUN", "reset.1"), ("reset.3", "u1.GND"),
        ("reg.OUT", "high.1"), ("high.2", "u1.GPIO26"), ("u1.GPIO26", "low.1"), ("low.2", "u1.GND"),
    ];

    private static Project Design(Func<(string From, string To), bool>? without = null, double crystal = 12e6)
    {
        var project = new Project();
        int x = 0;
        void Add(string id, string type, string? name = null, double value = 0)
        {
            var part = new PartInstance { Id = id, Type = type, X = x += 100, Y = 0 };
            if (Library.Definition(type).FlexibleLeads)
            {
                var pins = Library.Definition(type).Pins;
                part.Legs = new() { [pins[0].Name] = new(x, 0), [pins[1].Name] = new(x + 10, 0) };
            }
            if (null != name) part.Params = new() { [name] = Project.Value(value) };
            project.Parts.Add(part);
        }
        Add("u1", PicoParts.Rp2040);
        Add("usb", CircuitSimulation.UsbConnector);
        Add("reg", "reg-ld1117v33");
        Add("y1", CircuitSimulation.Crystal, CircuitSimulation.CrystalHertzParam, crystal);
        Add("flash", CircuitSimulation.QspiFlashChip);
        Add("rx", "resistor", "ohms", 1000);
        Add("rp", "resistor", "ohms", 27);
        Add("rm", "resistor", "ohms", 27);
        Add("rl", "resistor", "ohms", 330);
        Add("rb", "resistor", "ohms", 1000);
        Add("high", "resistor", "ohms", 10_000);
        Add("low", "resistor", "ohms", 10_000);
        Add("led1", "led");
        Add("bootsel", "pushbutton");
        Add("reset", "pushbutton");
        foreach (var wire in Wiring.Where(wire => null == without || !without(wire)))
        {
            project.Wires.Add(new Wire { From = wire.From, To = wire.To });
        }
        return project;
    }

    private static CircuitSimulation Run(Project project)
    {
        string? rom = Environment.GetEnvironmentVariable("UBOARDSIM_RP2040_ROM"), program = Environment.GetEnvironmentVariable("UBOARDSIM_PICO_SKETCH_UF2");
        Assert.SkipUnless(null != rom && File.Exists(rom), "UBOARDSIM_RP2040_ROM does not name the boot ROM image.");
        Assert.SkipUnless(null != program && File.Exists(program), "UBOARDSIM_PICO_SKETCH_UF2 does not name a built UF2 file.");
        byte[] romImage = File.ReadAllBytes(rom!);
        var simulation = new CircuitSimulation(project, Library, picoRom: _ => romImage,
            binaryPrograms: new Dictionary<string, byte[]> { ["u1"] = File.ReadAllBytes(program!) });
        simulation.PowerOn();
        return simulation;
    }

    private static int Blinks(CircuitSimulation simulation, int milliseconds)
    {
        var led = simulation.Part<LedState>("led1");
        bool was = led.IsOn;
        int changes = 0;
        for (int step = 0; milliseconds > step; ++step)
        {
            simulation.RunMilliseconds(1);
            if (was != led.IsOn) ++changes;
            was = led.IsOn;
        }
        return changes;
    }

    [Fact(DisplayName = "RP2040 chip: 56 pins in the package's order, and its ground pad at the end of both sides; the title says it is a virtual DIP")]
    public void Pins()
    {
        var definition = Library.Definition(PicoParts.Rp2040);
        Assert.Equal(PartLibrary.MicrocontrollerChips, definition.Category);
        Assert.Contains("virtual DIP", definition.Title, StringComparison.Ordinal);
        Assert.Equal(58, definition.Pins.Count);
        int Number(string pin) => VirtualDips.PackagePinNumber(PicoParts.Rp2040, definition.Pins.ToList().FindIndex(other => pin == other.Name));
        foreach (var (pin, number) in new[]
                 {
                     ("IOVDD", 1), ("GPIO0", 2), ("GPIO8", 11), ("TESTEN", 19), ("XIN", 20), ("DVDD", 23), ("RUN", 26), ("GPIO17", 28), ("GND", 57),
                     ("GND2", 57), ("GPIO18", 29), ("GPIO26", 38), ("ADC_AVDD", 43), ("VREG_VOUT", 45), ("USB_DP", 47), ("DVDD2", 50), ("QSPI_SS", 56),
                 })
        {
            Assert.Equal(number, Number(pin));
        }
    }

    [Fact(DisplayName = "RP2040 chip: with its supplies, crystal, flash, and USB wired, it runs a sketch from the flash and answers over USB")]
    public void Runs()
    {
        var simulation = Run(Design());
        Assert.Empty(simulation.Warnings);
        var lines = new List<string>();
        simulation.Terminal!.LineReceived += lines.Add;
        simulation.RunMilliseconds(600);
        Assert.InRange(Blinks(simulation, 400), 7, 9);
        simulation.Terminal.Send("r");
        simulation.RunMilliseconds(20);
        int reading = int.Parse(Assert.Single(lines).Split(',')[0]);
        Assert.InRange(reading, 2020, 2075); // 1.65 V of 3.3 V, with the ADC's errors
        // The Arduino core raises the core supply for its 200 MHz.
        Assert.Equal(1.15, simulation.NodeOf(new PinRef("u1", "DVDD")).Volts, 2);
    }

    [Fact(DisplayName = "RP2040 chip: the example design runs a Pico's program without a warning")]
    public void Example()
    {
        var project = Project.FromJson(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Projects", "rp2040-chip.ubsim")));
        var simulation = Run(project);
        Assert.Empty(simulation.Warnings);
        simulation.RunMilliseconds(600);
        Assert.True(simulation.Picos["u1"].IsOutput(15));
        Assert.True(simulation.Picos["u1"].Connections.UsbHost.SerialOpen);
    }

    [Theory(DisplayName = "RP2040 chip: it does nothing without a supply its board would give it, and the message names it")]
    [InlineData("u1.IOVDD4", "IOVDD4 is without 3.3 V")]
    [InlineData("u1.VREG_VIN", "VREG_VIN has no 3.3 V")]
    [InlineData("u1.DVDD2", "DVDD2 is without the 1.1 V core supply")]
    [InlineData("usb.GND>u1.GND", "GND (the pad under the chip")]
    public void MissingSupply(string end, string message)
    {
        bool Cut((string From, string To) wire) => end.Contains('>') ? end == $"{wire.From}>{wire.To}" : end == wire.To;
        var simulation = Run(Design(Cut));
        Assert.Contains(simulation.Warnings, warning => warning.Contains(message, StringComparison.Ordinal));
        simulation.RunMilliseconds(600);
        Assert.Equal(0, Blinks(simulation, 200));
        Assert.False(simulation.Picos["u1"].IsOutput(15));
    }

    [Theory(DisplayName = "RP2040 chip: without a crystal, or with a flash wire missing or exchanged, the sketch does not run")]
    [InlineData("crystal", "no crystal")]
    [InlineData("flash", "wire its CLK to QSPI_SCLK")]
    [InlineData("exchanged", "wire its DI to QSPI_SD0, wire its DO to QSPI_SD1")]
    public void MissingPart(string missing, string message)
    {
        var project = Design(wire => "crystal" == missing ? wire.From.StartsWith("y1", StringComparison.Ordinal)
            : "flash" == missing ? "flash.CLK" == wire.From : wire.From is "flash.DI" or "flash.DO");
        if ("exchanged" == missing)
        {
            project.Wires.Add(new Wire { From = "flash.DI", To = "u1.QSPI_SD1" });
            project.Wires.Add(new Wire { From = "flash.DO", To = "u1.QSPI_SD0" });
        }
        var simulation = Run(project);
        Assert.Contains(message, Assert.Single(simulation.Warnings), StringComparison.Ordinal);
        simulation.RunMilliseconds(600);
        Assert.Equal(0, Blinks(simulation, 200));
    }

    [Fact(DisplayName = "RP2040 chip: a button on RUN resets it, and one on QSPI_SS through 1 kΩ held at reset starts the boot ROM's USB drive")]
    public void Buttons()
    {
        var simulation = Run(Design());
        simulation.RunMilliseconds(600);
        Assert.True(0 < Blinks(simulation, 120));
        var reset = simulation.Part<PushbuttonState>("reset");
        var bootsel = simulation.Part<PushbuttonState>("bootsel");
        reset.Press();
        Assert.Equal(0, Blinks(simulation, 120));
        bootsel.Press();
        reset.Release();
        simulation.RunMilliseconds(400);
        bootsel.Release();
        Assert.Equal(0, Blinks(simulation, 200));
        Assert.Equal("RP2 Boot", simulation.Picos["u1"].Connections.UsbHost.Product);
        reset.Press();
        simulation.RunMilliseconds(5);
        reset.Release();
        simulation.RunMilliseconds(600);
        Assert.True(0 < Blinks(simulation, 120));
    }

    [Fact(DisplayName = "RP2040 chip: a crystal of another frequency runs the program at that rate, and the message says so")]
    public void OtherCrystal()
    {
        var simulation = Run(Design(crystal: 6e6));
        Assert.Contains("6 MHz", Assert.Single(simulation.Warnings), StringComparison.Ordinal);
        simulation.RunMilliseconds(1200);
        Assert.InRange(Blinks(simulation, 400), 3, 5); // half of what 12 MHz gives
    }
}
