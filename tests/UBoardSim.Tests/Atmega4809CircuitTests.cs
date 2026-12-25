// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Core.Boards;

namespace UBoardSim.Tests;

/// <summary>The bare ATmega4809 in its 40-pin DIP in a design, with assembly programs.</summary>
public class Atmega4809CircuitTests
{
    private static readonly PartLibrary Library = PartLibrary.Builtin();

    /// <summary>PA0 changes every 100 passes of a counting loop; PD1 follows PD0, whose pull-up is on.</summary>
    private const string Program = """
        #include <avr/io.h>
                ldi r16, PORT_PULLUPEN_bm
                sts PORTD_PIN0CTRL, r16
                sbi VPORTA_DIR, 0
                sbi VPORTD_DIR, 1
        loop:   sbi VPORTA_IN, 0
                ldi r24, lo8(1000)
                ldi r25, hi8(1000)
        wait:   sbic VPORTD_IN, 0
                sbi VPORTD_OUT, 1
                sbis VPORTD_IN, 0
                cbi VPORTD_OUT, 1
                sbiw r24, 1
                brne wait
                rjmp loop
        """;

    private static Project Design(params (string From, string To)[] wires)
    {
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "u1", Type = XtParts.Atmega4809, X = 0, Y = 0 });
        project.Parts.Add(new PartInstance { Id = "supply", Type = "dc-supply", X = 100, Y = 0, Params = new() { ["volts"] = Project.Value(3.3) } });
        project.Parts.Add(new PartInstance { Id = "button", Type = "pushbutton", X = 200, Y = 0 });
        foreach (var (from, to) in wires) project.Wires.Add(new Wire { From = from, To = to });
        return project;
    }

    private static readonly (string, string)[] Powered = [("supply.+", "u1.VDD"), ("supply.+", "u1.AVDD"), ("supply.-", "u1.GND"), ("button.3", "u1.GND2")];

    private static CircuitSimulation Run(Project project, string source = Program)
    {
        var result = Atmega4809.Assemble(source);
        Assert.Empty(result.Errors);
        var simulation = new CircuitSimulation(project, Library, programs: new Dictionary<string, string> { ["u1"] = result.ToIntelHex() });
        simulation.PowerOn();
        return simulation;
    }

    private static int Changes(CircuitSimulation simulation, string pin, int milliseconds)
    {
        var node = simulation.NodeOf(new PinRef("u1", pin));
        bool was = 1.65 < node.Volts;
        int changes = 0;
        for (int step = 0; milliseconds > step; ++step)
        {
            simulation.RunMilliseconds(1);
            bool now = 1.65 < node.Volts;
            if (was != now) ++changes;
            was = now;
        }
        return changes;
    }

    [Fact(DisplayName = "ATmega4809: the 40-pin DIP's pins in the data sheet's order, its VDD pins joined, and its GND pins")]
    public void Pins()
    {
        var definition = Library.Definition(XtParts.Atmega4809);
        Assert.Equal(40, definition.Pins.Count);
        foreach (var (pin, number) in new[] { ("PC0", 1), ("VDD", 5), ("PD0", 9), ("AVDD", 17), ("PE1", 20), ("PE2", 21), ("PF6", 29), ("UPDI", 30), ("VDD2", 31), ("PA0", 33), ("PA7", 40) })
        {
            Assert.Equal(number, 1 + definition.Pins.ToList().FindIndex(other => pin == other.Name));
        }
        Assert.Equal(2, definition.InternalConnections.Count);
    }

    [Fact(DisplayName = "ATmega4809: at 3.3 V it runs at 20 MHz / 6 from the factory's fuses, drives 3.3 V, and reads a button through its pull-up")]
    public void Runs()
    {
        var project = Design([.. Powered, ("u1.PA0", "meter.1"), ("u1.PD0", "button.1"), ("u1.PD1", "light.1"), ("meter.2", "u1.GND"), ("light.2", "u1.GND")]);
        foreach (string id in new[] { "meter", "light" })
        {
            project.Parts.Add(new PartInstance { Id = id, Type = "resistor", X = 300, Y = 0, Params = new() { ["ohms"] = Project.Value(10_000) }, Legs = new() { ["1"] = new(300, 0), ["2"] = new(310, 0) } });
        }
        var simulation = Run(project);
        Assert.Empty(simulation.Warnings);
        simulation.RunMilliseconds(100);
        var follows = simulation.NodeOf(new PinRef("u1", "PD1"));
        Assert.InRange(follows.Volts, 3.2, 3.3);
        // One pass of the wait loop is 8 cycles: 2.4 ms a change at 3.33 MHz.
        Assert.InRange(Changes(simulation, "PA0", 270), 108, 116);
        simulation.Part<PushbuttonState>("button").Press();
        simulation.RunMilliseconds(5);
        Assert.InRange(follows.Volts, 0, 0.1);
    }

    [Fact(DisplayName = "ATmega4809: PF6 low resets it only with the fuse that makes it RESET")]
    public void ResetPin()
    {
        foreach (bool enabled in new[] { false, true })
        {
            var project = Design([.. Powered, ("u1.PF6", "button.1"), ("u1.PA0", "load.1"), ("load.2", "u1.GND")]);
            project.Parts.Add(new PartInstance { Id = "load", Type = "resistor", X = 300, Y = 0, Params = new() { ["ohms"] = Project.Value(10_000) }, Legs = new() { ["1"] = new(300, 0), ["2"] = new(310, 0) } });
            if (enabled) project.Part("u1").Params = new() { [XtParts.SystemFuse0Param] = Project.Value(0xEC) };
            var simulation = Run(project);
            simulation.RunMilliseconds(100);
            Assert.True(0 < Changes(simulation, "PA0", 30));
            simulation.Part<PushbuttonState>("button").Press();
            simulation.RunMilliseconds(5);
            Assert.Equal(enabled, 0 == Changes(simulation, "PA0", 30));
            simulation.Part<PushbuttonState>("button").Release();
            simulation.RunMilliseconds(100);
            Assert.True(0 < Changes(simulation, "PA0", 30));
        }
    }

    [Theory(DisplayName = "ATmega4809: without VDD or GND it does nothing, and a message says so; without AVDD a message names it")]
    [InlineData("u1.VDD", "VDD has no 1.8 to 5.5 V", false)]
    [InlineData("u1.GND", "GND is not connected", false)]
    [InlineData("u1.AVDD", "AVDD (pin 17)", true)]
    public void Missing(string end, string message, bool runs)
    {
        var project = Design([.. Powered.Where(wire => end != wire.Item2 && "button.3" != wire.Item1), ("supply.+", "load.1"), ("load.2", "u1.PA0")]);
        project.Parts.Add(new PartInstance { Id = "load", Type = "resistor", X = 300, Y = 0, Params = new() { ["ohms"] = Project.Value(10_000) }, Legs = new() { ["1"] = new(300, 0), ["2"] = new(310, 0) } });
        var simulation = Run(project);
        Assert.Contains(message, Assert.Single(simulation.Warnings), StringComparison.Ordinal);
        simulation.RunMilliseconds(100);
        Assert.Equal(runs, 0 < Changes(simulation, "PA0", 30));
    }

    [Fact(DisplayName = "ATmega4809: the Serial Monitor is on the pins its properties name")]
    public void Serial()
    {
        // USART0 at 9600 baud from 3.33 MHz: BAUD is 64 x 3333333 / (16 x 9600).
        var project = Design(Powered);
        project.Part("u1").Params = new() { [BoardKinds.SerialTxParam] = Project.Value("PA0"), [BoardKinds.SerialRxParam] = Project.Value("PA1") };
        var simulation = Run(project, """
            #include <avr/io.h>
                    sbi VPORTA_DIR, 0
                    sbi VPORTA_OUT, 0
                    ldi r16, lo8(1389)
                    ldi r17, hi8(1389)
                    sts USART0_BAUDL, r16
                    sts USART0_BAUDH, r17
                    ldi r16, USART_TXEN_bm | USART_RXEN_bm
                    sts USART0_CTRLB, r16
            loop:   lds r16, USART0_STATUS
                    sbrs r16, USART_RXCIF_bp
                    rjmp loop
                    lds r16, USART0_RXDATAL
                    inc r16
                    sts USART0_TXDATAL, r16
                    rjmp loop
            """);
        simulation.RunMilliseconds(100);
        simulation.Terminal!.Send("HAL");
        simulation.RunMilliseconds(20);
        Assert.Equal("IBM", simulation.Terminal.ReceivedText);
    }
}
