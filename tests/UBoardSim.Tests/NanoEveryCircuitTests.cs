// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Electrical;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Components;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Debugging;

namespace UBoardSim.Tests;

/// <summary>The Arduino Nano Every in a design, with assembly programs and with the sketch of <see cref="ArduinoNanoEveryTests"/>.
/// </summary>
public class NanoEveryCircuitTests
{
    private static readonly PartLibrary Library = PartLibrary.Builtin();

    /// <summary>D9 (PB0) follows D2 (PA0, with its pull-up) inverted.</summary>
    private const string FollowButton = """
        #include <avr/io.h>
                ldi r16, PORT_PULLUPEN_bm
                sts PORTA_PIN0CTRL, r16
                sbi VPORTB_DIR, 0
        loop:   sbic VPORTA_IN, 0
                cbi VPORTB_OUT, 0
                sbis VPORTA_IN, 0
                sbi VPORTB_OUT, 0
                rjmp loop
        """;

    private static string Hex(string source)
    {
        var result = Atmega4809.Assemble(source);
        Assert.Empty(result.Errors);
        return result.ToIntelHex();
    }

    private static Project Design((string Id, string Type)[] parts, params (string From, string To)[] wires)
    {
        var project = new Project();
        foreach (var (id, type) in parts)
        {
            var part = new PartInstance { Id = id, Type = type, X = 100 * project.Parts.Count, Y = 0 };
            var definition = Library.Definition(type);
            if (definition.FlexibleLeads)
            {
                part.Legs = new() { [definition.Pins[0].Name] = new(part.X, 0), [definition.Pins[1].Name] = new(part.X + 10, 0) };
            }
            project.Parts.Add(part);
        }
        foreach (var (from, to) in wires) project.Wires.Add(new Wire { From = from, To = to });
        return project;
    }

    private static CircuitSimulation Simulate(Project project, string hex, IReadOnlyDictionary<string, BoardMemory>? memories = null)
    {
        var simulation = new CircuitSimulation(project, Library, serialBaud: 115200,
            programs: new Dictionary<string, string> { ["nano"] = hex }, memories: memories);
        Assert.Empty(simulation.Warnings);
        simulation.PowerOn();
        return simulation;
    }

    private static string SketchHex()
    {
        string? path = Environment.GetEnvironmentVariable(ArduinoNanoEveryTests.HexVariable);
        Assert.SkipUnless(null != path && File.Exists(path), $"{ArduinoNanoEveryTests.HexVariable} does not name a built HEX file.");
        return File.ReadAllText(path!);
    }

    [Fact(DisplayName = "Nano Every part: the classic Nano's 30 legs, in its places, with two joined GND and two joined RESET pins")]
    public void Pins()
    {
        var definition = Library.Definition(XtParts.NanoEvery);
        var classic = Library.Definition("arduino-nano");
        Assert.Equal(PartLibrary.MicrocontrollerBoards, definition.Category);
        Assert.Equal(classic.Pins, definition.Pins);
        Assert.Equal(classic.InternalConnections, definition.InternalConnections);
        Assert.All(ArduinoNanoEvery.PinNames, name => definition.Pin(name));
    }

    [Fact(DisplayName = "Nano Every: a pushbutton lights an LED, 5V and 3V3 supply the design, and the board's LED loads D13")]
    public void ButtonAndLed()
    {
        var project = Design([("nano", XtParts.NanoEvery), ("sw", "pushbutton"), ("r1", "resistor"), ("led1", "led"), ("r2", "resistor")],
            ("nano.D2", "sw.1"), ("sw.3", "nano.GND1"), ("nano.D9", "r1.1"), ("r1.2", "led1.A"), ("led1.K", "nano.GND2"),
            ("nano.D13", "r2.1"), ("r2.2", "nano.D12"));
        var simulation = Simulate(project, Hex(FollowButton.Replace("sbi VPORTB_DIR, 0",
            "sbi VPORTB_DIR, 0\n sbi VPORTE_DIR, 2\n sbi VPORTE_OUT, 2", StringComparison.Ordinal)));
        simulation.RunMilliseconds(100);
        Assert.Equal(0.1, simulation.Time, 6);
        Assert.Equal(5, simulation.Volts(new PinRef("nano", "5V")), 6);
        Assert.Equal(3.3, simulation.Volts(new PinRef("nano", "3V3")), 6);
        // (5 - 2.0) V over the pin's 25 ohms and the LED's 330
        Assert.Equal(5 - 25 * 3.0 / 355, simulation.Volts(new PinRef("nano", "D13")), 3);
        var led = simulation.Part<LedState>("led1");
        Assert.False(led.IsOn);
        simulation.Part<PushbuttonState>("sw").Press();
        simulation.RunMilliseconds(1);
        Assert.True(led.IsOn);
        simulation.Part<PushbuttonState>("sw").Release();
        simulation.RunMilliseconds(1);
        Assert.False(led.IsOn);
    }

    [Fact(DisplayName = "Nano Every: a wire to GND holds RESET low, and the RESET button starts the program again and pulls the line low")]
    public void Reset()
    {
        var project = Design([("nano", XtParts.NanoEvery), ("sw", "pushbutton"), ("r1", "resistor")],
            ("nano.RESET2", "sw.1"), ("sw.3", "nano.GND1"), ("nano.D9", "r1.1"), ("r1.2", "nano.GND2"));
        var simulation = Simulate(project, Hex("#include <avr/io.h>\n sbi VPORTB_DIR, 0\n sbi VPORTB_OUT, 0\n here: rjmp here"));
        double Output() => simulation.Volts(new PinRef("nano", "D9"));
        simulation.RunMilliseconds(100);
        Assert.InRange(Output(), 4.5, 5);
        simulation.Part<PushbuttonState>("sw").Press();
        simulation.RunMilliseconds(1);
        Assert.Equal(0, Output(), 3);
        Assert.Equal(0.101, simulation.Time, 6);
        simulation.Part<PushbuttonState>("sw").Release();
        simulation.RunMilliseconds(1);
        Assert.InRange(Output(), 4.5, 5);
        int falls = 0;
        simulation.NodeOf(new PinRef("nano", "RESET")).Changed += node => falls += 1 > node.Volts ? 1 : 0;
        simulation.NanoEverys["nano"].PressReset();
        Assert.Equal(1, falls);
        Assert.Equal(0, Output(), 3);
        simulation.RunMilliseconds(1);
        Assert.InRange(Output(), 4.5, 5);
    }

    [Fact(DisplayName = "Nano Every: the ATmega4809's EEPROM stays for the next run")]
    public void Eeprom()
    {
        var project = Design([("nano", XtParts.NanoEvery)]);
        string hex = Hex("here: rjmp here");
        var first = Simulate(project, hex);
        first.NanoEverys["nano"].Chip.EepromBackend.WriteMemory(7, 0x42);
        var second = Simulate(project, hex, first.Memories());
        Assert.Equal(0x42, second.NanoEverys["nano"].Chip.EepromBackend.ReadMemory(7));
    }

    [Fact(DisplayName = "Nano Every: a missing program leaves the board with an empty loop and says so")]
    public void MissingProgram()
    {
        var project = Design([("nano", XtParts.NanoEvery)]);
        project.Part("nano").Program = "missing.hex";
        var simulation = new CircuitSimulation(project, Library);
        Assert.Contains("missing.hex was not found", Assert.Single(simulation.Warnings), StringComparison.Ordinal);
        simulation.PowerOn();
        simulation.RunMilliseconds(100);
        Assert.Null(simulation.NanoEverys["nano"].Chip.Cpu.Unsupported);
        Assert.Equal(0, simulation.NanoEverys["nano"].Chip.Cpu.PC);
    }

    [Fact(DisplayName = "Nano Every and Uno: each runs in turn, and an Uno's input follows the Nano's output")]
    public void WithUno()
    {
        var project = Design([("nano", XtParts.NanoEvery), ("uno", "arduino-uno-r3"), ("sw", "pushbutton"), ("r1", "resistor")],
            ("nano.GND1", "uno.GND1"), ("nano.D2", "sw.1"), ("sw.3", "nano.GND1"), ("nano.D9", "uno.D8"), ("uno.D7", "r1.1"), ("r1.2", "uno.GND1"));
        // The Uno copies PB0 (D8) to PD7 (D7).
        var uno = AvrChipConfigs.Atmega328P.Assemble("""
            #include <avr/io.h>
                    sbi _SFR_IO_ADDR(DDRD), 7
            loop:   in r16, _SFR_IO_ADDR(PINB)
                    bst r16, 0
                    bld r17, 7
                    out _SFR_IO_ADDR(PORTD), r17
                    rjmp loop
            """);
        Assert.Empty(uno.Errors);
        var simulation = new CircuitSimulation(project, Library,
            programs: new Dictionary<string, string> { ["nano"] = Hex(FollowButton), ["uno"] = uno.ToIntelHex() });
        simulation.PowerOn();
        simulation.RunMilliseconds(100);
        double Output() => simulation.Volts(new PinRef("uno", "D7"));
        Assert.Equal(0, Output(), 3);
        simulation.Part<PushbuttonState>("sw").Press();
        simulation.RunMilliseconds(1);
        Assert.InRange(Output(), 4.5, 5);
        Assert.Equal(0.101, simulation.Time, 6);
        Assert.InRange(simulation.NanoEverys["nano"].Chip.TimeSeconds - simulation.Boards["uno"].TimeSeconds, -2e-6, 2e-6);
    }

    [Fact(DisplayName = "Nano Every: avr-gdb's stub stops the design at a breakpoint")]
    public void Debugger()
    {
        var project = Design([("nano", XtParts.NanoEvery)]);
        var simulation = Simulate(project, Hex("nop\n nop\n here: rjmp here"));
        var (id, stub) = Assert.Single(simulation.DebugStubs());
        Assert.Equal("nano", id);
        Assert.IsType<AvrGdbStub>(stub);
        simulation.NanoEverys["nano"].Chip.Execution.AddBreakpoint(4);
        simulation.RunMilliseconds(100);
        Assert.True(simulation.Halted);
        Assert.Equal(2, simulation.NanoEverys["nano"].Chip.Cpu.PC);
    }

    [Fact(DisplayName = "Nano Every: a color screen reads its SPI wires")]
    public void Screen()
    {
        var project = Design([("nano", XtParts.NanoEvery), ("tft", "st7789-240x320")],
            ("tft.SDA", "nano.D11"), ("tft.SCL", "nano.D13"), ("tft.CS", "nano.D10"), ("tft.DC", "nano.D9"), ("tft.RST", "nano.D8"),
            ("tft.VCC", "nano.5V"), ("tft.GND", "nano.GND1"));
        var simulation = Simulate(project, Hex("""
            #include <avr/io.h>
                    ldi r16, PORTMUX_SPI00_bm << 1      ; SPI0 on PE0 to PE2
                    sts PORTMUX_TWISPIROUTEA, r16
                    ldi r16, 0x0D
                    sts PORTE_DIR, r16
                    sbi VPORTE_OUT, 3                   ; RST high
                    sbi VPORTB_OUT, 1                   ; CS high
                    sbi VPORTB_DIR, 1
                    sbi VPORTB_DIR, 0                   ; DC low: commands
                    ldi r16, SPI_SSD_bm
                    sts SPI0_CTRLB, r16
                    ldi r16, SPI_MASTER_bm | SPI_ENABLE_bm
                    sts SPI0_CTRLA, r16
                    cbi VPORTB_OUT, 1
                    ldi r16, 0x11                       ; SLPOUT
                    rcall send
                    ldi r16, 0x29                       ; DISPON
                    rcall send
            here:   rjmp here
            send:   sts SPI0_DATA, r16
            wait:   lds r17, SPI0_INTFLAGS
                    sbrs r17, SPI_IF_bp
                    rjmp wait
                    ret
            """));
        simulation.RunMilliseconds(100);
        var display = simulation.Part<St7789Display>("tft");
        Assert.True(display.DisplayOn);
        Assert.False(display.Sleeping);
    }

    [Fact(DisplayName = "Nano Every sketch: the Serial Monitor on its USB port, analogRead of a potentiometer, and a BME280 on A4 and A5")]
    public void Sketch()
    {
        string hex = SketchHex();
        var project = Design([("nano", XtParts.NanoEvery), ("pot", "potentiometer"), ("bme", "bme280")],
            ("pot.1", "nano.GND1"), ("pot.3", "nano.5V"), ("pot.W", "nano.A0"), ("bme.VIN", "nano.5V"), ("bme.GND", "nano.GND2"),
            ("bme.SDA", "nano.A4"), ("bme.SCL", "nano.A5"));
        var simulation = Simulate(project, hex);
        var lines = new List<string>();
        simulation.Terminal!.LineReceived += lines.Add;
        simulation.RunMilliseconds(100);
        Assert.Equal(["NANO EVERY READY"], lines);
        string Ask(string letter)
        {
            lines.Clear();
            simulation.Terminal.Send(letter);
            simulation.RunMilliseconds(60);
            return Assert.Single(lines);
        }
        simulation.Part<PotentiometerState>("pot").Position = 0.25;
        Assert.InRange(int.Parse(Ask("a").Split(',')[0]), 254, 257);
        Assert.Equal("77 SCANNED", Ask("w"));
    }
}
