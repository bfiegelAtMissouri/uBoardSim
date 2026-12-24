// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Core.Boards;

namespace UBoardSim.Tests;

/// <summary>
/// The bare ATmega328P on the breadboard, alone and as an I2C slave of an Uno. Reference: ATmega328P datasheet,
/// "Pin Configurations" (28-pin PDIP) and "TWI - 2-wire Serial Interface".
/// </summary>
public class MicrocontrollerChipTests
{
    private static readonly PartLibrary Library = PartLibrary.Builtin();

    /// <summary>
    /// The chip straddling the 830-point breadboard's gap with pin 1 (RESET) at f11, so pins 1 to 14 are f11 to f24 and
    /// pins 15 to 28 are e24 to e11: VCC (pin 7) f17, GND (pin 8) f18, PB5 (pin 19) e20. An Uno supplies 5 V and GND;
    /// <paramref name="extraParts"/> and <paramref name="extraWires"/> add the rest.
    /// </summary>
    private static Project Bench(double clockHz, IEnumerable<PartInstance> extraParts, params (string From, string To)[] extraWires)
    {
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "bb", Type = "breadboard-830" });
        project.Parts.Add(new PartInstance { Id = "uno", Type = "arduino-uno-r3", X = 0, Y = 20 });
        project.Parts.Add(new PartInstance
        {
            Id = "chip", Type = BoardKinds.Atmega328p, X = 10, Y = 4,
            Params = new() { [BoardKinds.ClockParam] = Project.Value(clockHz) },
        });
        project.Parts.AddRange(extraParts);
        project.Wires.Add(new Wire { From = "bb.j17", To = "uno.5V" });
        project.Wires.Add(new Wire { From = "bb.j18", To = "uno.GND1" });
        project.Wires.AddRange(extraWires.Select(wire => new Wire { From = wire.From, To = wire.To }));
        return project;
    }

    private static PartInstance Resistor(string id, (int X, int Y) first, (int X, int Y) second, double ohms) => new()
    {
        Id = id, Type = "resistor", X = first.X, Y = first.Y,
        Legs = new Dictionary<string, GridPoint> { ["1"] = new(first.X, first.Y), ["2"] = new(second.X, second.Y) },
        Params = new() { ["ohms"] = Project.Value(ohms) },
    };

    private static void Load(AvrBoard board, string source)
    {
        var assembled = TestAssembler.Assemble(source);
        Assert.Empty(assembled.Errors);
        board.LoadProgram(assembled.Bytes);
    }

    [Fact(DisplayName = "ATmega328P chip: its pins are the 28-pin DIP's, with the datasheet's names")]
    public void Pins()
    {
        var definition = Library.Definition(BoardKinds.Atmega328p);
        Assert.Equal(28, definition.Pins.Count);
        Assert.Equal(PartLibrary.MicrocontrollerChips, definition.Category);
        // Pin 1 (RESET) at the lower left, pin 14 (PB0) at the lower right, pin 15 (PB1) above it, pin 28 (PC5) above pin 1.
        Assert.Equal((0, 3), (definition.Pin("RESET").X, definition.Pin("RESET").Y));
        Assert.Equal((13, 3), (definition.Pin("PB0").X, definition.Pin("PB0").Y));
        Assert.Equal((13, 0), (definition.Pin("PB1").X, definition.Pin("PB1").Y));
        Assert.Equal((0, 0), (definition.Pin("PC5").X, definition.Pin("PC5").Y));
        Assert.Equal("PB5", Atmega328pChip.PortPinName("D13"));
        Assert.Equal("PC4", Atmega328pChip.PortPinName("A4"));
        Assert.Equal("XTAL1", Atmega328pChip.PortPinName("D20"));
        Assert.Equal("XTAL2", Atmega328pChip.PortPinName("D21"));
        Assert.Equal("RESET", Atmega328pChip.PortPinName("PC6"));
    }

    [Fact(DisplayName = "ATmega328P chip: with the internal oscillator and RSTDISBL, XTAL1 (PB6) and RESET (PC6) are port pins on the breadboard")]
    public void FusesFreeOscillatorAndResetPins()
    {
        var project = Bench(16_000_000, []);
        var chipPart = project.Parts.Single(part => "chip" == part.Id);
        chipPart.Params![BoardKinds.LowFuseParam] = Project.Value(0xE2); // the internal 8 MHz RC oscillator
        chipPart.Params![BoardKinds.HighFuseParam] = Project.Value(0x5F); // RSTDISBL programmed
        var simulation = new CircuitSimulation(project, Library);
        Assert.Empty(simulation.Warnings);
        var chip = simulation.Boards["chip"];
        Assert.Equal(8_000_000, chip.CpuFrequencyHz);
        Load(simulation.Board!, "loop: rjmp loop");
        Load(chip, """
                  sbi 0x04, 6        ; DDRB: PB6 (XTAL1) an output
                  sbi 0x07, 6        ; DDRC: PC6 (RESET) an output
            loop: sbi 0x03, 6        ; PINB: toggle PB6
                  sbi 0x06, 6        ; PINC: toggle PC6
                  ldi r16, 200
            wait: dec r16
                  brne wait
                  rjmp loop
            """);
        simulation.PowerOn();
        simulation.RunMilliseconds(70); // past the reset time-out (65 ms)
        foreach (string pin in new[] { "XTAL1", "RESET" })
        {
            var where = new PinRef("chip", pin);
            bool first = 2.5 < simulation.Volts(where);
            bool changed = false;
            for (int step = 0; 200 > step && !changed; ++step)
            {
                simulation.RunMilliseconds(0.001);
                changed = first != 2.5 < simulation.Volts(where);
            }
            Assert.True(changed, pin);
        }
        Assert.False(chip.HeldInReset);
    }

    [Fact(DisplayName = "ATmega328P chip: with CKOUT, a logic analyzer on CLKO (PB0) records the 8 MHz clock, and a voltmeter reads its average, half the supply")]
    public void ClockOutputOnBreadboard()
    {
        var project = Bench(16_000_000, []);
        var chipPart = project.Parts.Single(part => "chip" == part.Id);
        chipPart.Params![BoardKinds.LowFuseParam] = Project.Value(0xA2); // the internal 8 MHz oscillator, CKOUT
        var simulation = new CircuitSimulation(project, Library);
        Assert.Empty(simulation.Warnings);
        Load(simulation.Board!, "loop: rjmp loop");
        Load(simulation.Boards["chip"], "loop: rjmp loop");
        simulation.PowerOn();
        simulation.RunMilliseconds(1);
        var probe = simulation.CreateLogicProbe();
        int channel = probe.ChannelNames.ToList().IndexOf("chip.PB0");
        Assert.True(0 <= channel);
        var capture = probe.Start([channel]);
        simulation.RunMilliseconds(0.01); // 10 µs: 80 periods, 160 edges
        probe.Stop();
        Assert.InRange(capture.EdgeCount, 158, 161);
        var meter = simulation.CreateVoltmeter(new PinRef("chip", "PB0"), new PinRef("chip", "GND"));
        Assert.InRange(meter.Instant, 2.4, 2.6);
    }

    [Fact(DisplayName = "ATmega328P chip: without VCC it does nothing; powered, it runs its program at its own clock, and RESET held low holds it in reset")]
    public void RunsAtItsClock()
    {
        // No supply wires: a warning, and no microcontroller for the chip.
        var unpowered = new Project();
        unpowered.Parts.Add(new PartInstance { Id = "bb", Type = "breadboard-830" });
        unpowered.Parts.Add(new PartInstance { Id = "chip", Type = BoardKinds.Atmega328p, X = 10, Y = 4 });
        var dark = new CircuitSimulation(unpowered, Library);
        Assert.Empty(dark.Boards);
        Assert.Contains(dark.Warnings, warning => warning.StartsWith("chip: VCC", StringComparison.Ordinal));

        // PB5 (pin 19, e20) toggles every 1000 cycles: at 8 MHz, a 4 kHz square wave. A 330 Ω resistor and a red LED
        // from it to GND show it.
        var simulation = new CircuitSimulation(Bench(8_000_000, [], ("bb.a30", "uno.5V")), Library);
        Assert.Empty(simulation.Warnings);
        var chip = simulation.Boards["chip"];
        Assert.Equal(8_000_000, chip.CpuFrequencyHz);
        Load(simulation.Board!, "loop: rjmp loop");
        Load(chip, """
                  sbi 0x04, 5        ; DDRB: PB5 an output
            loop: sbi 0x03, 5        ; PINB: toggle PB5
                  ldi r16, 249
            wait: dec r16
                  nop
                  brne wait          ; 4 cycles a pass: 996 cycles with the sbi and ldi
                  rjmp loop
            """);
        simulation.PowerOn();
        simulation.RunMilliseconds(70); // past the reset time-out (65 ms)
        var pb5 = new PinRef("chip", "PB5");
        int edges = 0;
        bool last = 2.5 < simulation.Volts(pb5);
        for (int step = 0; 1000 > step; ++step) // 1 ms in 1 µs steps: 4 periods, 8 edges
        {
            simulation.RunMilliseconds(0.001);
            bool now = 2.5 < simulation.Volts(pb5);
            if (now != last)
            {
                ++edges;
                last = now;
            }
        }
        Assert.InRange(edges, 7, 9);

        // RESET (pin 1, f11) to GND through a wire: the chip stops toggling.
        var held = new CircuitSimulation(Bench(8_000_000, [], ("bb.j11", "uno.GND2")), Library);
        var heldChip = held.Boards["chip"];
        Load(held.Board!, "loop: rjmp loop");
        Load(heldChip, "sbi 0x04, 5\nloop: sbi 0x03, 5\nrjmp loop");
        held.PowerOn();
        held.RunMilliseconds(80);
        Assert.True(heldChip.HeldInReset);
        Assert.Equal(0, held.Volts(new PinRef("chip", "PB5")), 3);
    }

    /// <summary>
    /// An Uno as the I2C master and the chip, at 8 MHz, as a slave at address 0x42: A4 and A5 to PC4 (pin 27, e12) and
    /// PC5 (pin 28, e11), with 4.7 kΩ pull-up resistors to 5 V. After a pause (the chip starts when the Uno does), the
    /// Uno writes 0x5A, then with a repeated START reads one byte, which the chip answers with what it received plus one.
    /// </summary>
    [Fact(DisplayName = "ATmega328P chip: an I2C slave on the breadboard, wired to an Uno's TWI with pull-up resistors, receives a byte and answers a read")]
    public void I2cSlave()
    {
        var project = Bench(8_000_000,
            [Resistor("r1", (11, 1), (29, 1), 4700), Resistor("r2", (10, 2), (29, 2), 4700)],
            ("bb.a12", "uno.A4"), ("bb.a11", "uno.A5"), ("bb.a30", "uno.5V"));
        var simulation = new CircuitSimulation(project, Library);
        Assert.Empty(simulation.Warnings);
        var uno = simulation.Board!;
        var chip = simulation.Boards["chip"];
        Assert.IsType<ArduinoUno>(uno);
        // The master logs each status (TWSR & 0xF8) at 0x0100, then the byte read.
        Load(uno, """
                  ldi r26, 0x00
                  ldi r27, 0x01       ; X: the log
                  ldi r24, 0
                  ldi r25, 0
            pause: sbiw r24, 1        ; about 16 ms, for the slave to start
                  brne pause
                  ldi r16, 72
                  sts 0xB8, r16       ; TWBR: 100 kHz at 16 MHz
                  ldi r16, 0xA4       ; START
                  rcall go
                  ldi r16, 0x84       ; SLA+W: 0x42 << 1
                  sts 0xBB, r16
                  ldi r16, 0x84
                  rcall go
                  ldi r16, 0x5A
                  sts 0xBB, r16
                  ldi r16, 0x84
                  rcall go
                  ldi r16, 0xA4       ; repeated START
                  rcall go
                  ldi r16, 0x85       ; SLA+R
                  sts 0xBB, r16
                  ldi r16, 0x84
                  rcall go
                  ldi r16, 0x84       ; read one byte, answer NOT ACK
                  rcall go
                  lds r17, 0xBB
                  st X+, r17
                  ldi r16, 0x94       ; STOP
                  sts 0xBC, r16
            done: rjmp done
            go:   sts 0xBC, r16
            wait: lds r16, 0xBC
                  sbrs r16, 7
                  rjmp wait
                  lds r17, 0xB9
                  andi r17, 0xF8
                  st X+, r17
                  ret
            """);
        // The slave keeps the last byte received in r20 and sends r20 + 1 when read; it logs each status at 0x0100.
        Load(chip, """
                  ldi r26, 0x00
                  ldi r27, 0x01
                  ldi r16, 0x84
                  sts 0xBA, r16       ; TWAR: address 0x42
                  ldi r16, 0x44       ; TWEA | TWEN
                  sts 0xBC, r16
            wait: lds r16, 0xBC
                  sbrs r16, 7
                  rjmp wait
                  lds r17, 0xB9
                  andi r17, 0xF8
                  st X+, r17
                  cpi r17, 0x80
                  brne send
                  lds r20, 0xBB
            send: cpi r17, 0xA8
                  brne next
                  mov r21, r20
                  inc r21
                  sts 0xBB, r21
            next: ldi r16, 0xC4       ; TWINT | TWEA | TWEN
                  sts 0xBC, r16
                  rjmp wait
            """);
        simulation.PowerOn();
        simulation.RunMilliseconds(90);
        byte[] master = uno.Cpu.Data[0x100..0x107].ToArray();
        Assert.Equal(new byte[] { 0x08, 0x18, 0x28, 0x10, 0x40, 0x58, 0x5B }, master);
        byte[] slave = chip.Cpu.Data[0x100..0x105].ToArray();
        Assert.Equal(new byte[] { 0x60, 0x80, 0xA0, 0xA8, 0xC0 }, slave);
    }
}
