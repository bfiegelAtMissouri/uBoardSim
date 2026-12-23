// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Components;

namespace UBoardSim.Tests;

/// <summary>
/// The 2.9 in e-paper module on an Uno's SPI pins (D11 DIN, D13 CLK, D10 CS, D8 DC, D9 RST), with the program waiting for
/// BUSY on D7, as a sketch with Waveshare's library does. Its level shifter gives BUSY the module's supply voltage.
/// </summary>
public class EpaperModuleTests
{
    private static readonly PartLibrary Library = PartLibrary.Builtin();

    /// <summary>Command and data bytes, waits for BUSY, reset pulses, and 4736 bytes of picture: rows of black, then white.</summary>
    private static string Program(string steps) => $"""
              ldi r16, 0x2F         ; DDRB: D8 to D11 and D13 outputs
              out 0x04, r16
              sbi 0x05, 2           ; CS and RST high
              sbi 0x05, 1
              ldi r16, 0x50         ; SPCR: SPI on, master, mode 0, f/4
              out 0x2C, r16
              ldi r20, 20
              rcall wait
        {steps}
        done: rjmp done
        cmd:  cbi 0x05, 0
              rjmp send
        dat:  sbi 0x05, 0
        send: cbi 0x05, 2
              out 0x2E, r16
        spif: in r17, 0x2D
              sbrs r17, 7
              rjmp spif
              sbi 0x05, 2
              ret
        idle: sbic 0x09, 7          ; PIND7: BUSY
              rjmp idle
              ret
        wait: ldi r24, {4000 & 0xFF}    ; r20 ms
              ldi r25, {4000 >> 8}
        w1:   sbiw r24, 1
              brne w1
              dec r20
              brne wait
              ret
        fill: ldi r24, {1600 & 0xFF}    ; 100 rows of r18, then 196 of r19
              ldi r25, {1600 >> 8}
        f1:   mov r16, r18
              rcall dat
              sbiw r24, 1
              brne f1
              ldi r24, {3136 & 0xFF}
              ldi r25, {3136 >> 8}
        f2:   mov r16, r19
              rcall dat
              sbiw r24, 1
              brne f2
              ret
        """;

    private static string Command(int command, params int[] parameters) =>
        $"ldi r16, {command}\nrcall cmd\n" + string.Concat(parameters.Select(value => $"ldi r16, {value}\nrcall dat\n"));

    private static string Pulse(int milliseconds) => $"cbi 0x05, 1\nldi r20, {milliseconds}\nrcall wait\nsbi 0x05, 1\nldi r20, 20\nrcall wait\n";

    private static readonly string Setup = Pulse(5) + Command(0x12) + "rcall idle\n" + Command(0x01, 0x27, 0x01, 0x00) + Command(0x11, 0x03) +
        Command(0x44, 0, 15) + Command(0x45, 0, 0, 0x27, 0x01) + Command(0x21, 0x00, 0x80) + Command(0x18, 0x80);

    private static string Picture(int memory, int first, int then) =>
        Command(0x4E, 0) + Command(0x4F, 0, 0) + Command(memory) + $"ldi r18, {first}\nldi r19, {then}\nrcall fill\n";

    private static CircuitSimulation Bench(string? steps, IReadOnlyDictionary<string, BoardMemory>? memories = null, params string[] unwired)
    {
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "uno", Type = "arduino-uno-r3", X = 0, Y = 40 });
        project.Parts.Add(new PartInstance { Id = "m", Type = "epaper-29", X = 100, Y = 0 });
        (string Part, string Board)[] wires = [("VCC", "5V"), ("GND", "GND1"), ("DIN", "D11"), ("CLK", "D13"), ("CS", "D10"), ("DC", "D8"),
            ("RST", "D9"), ("BUSY", "D7")];
        project.Wires.AddRange(wires.Where(wire => !unwired.Contains(wire.Part))
            .Select(wire => new Wire { From = $"m.{wire.Part}", To = $"uno.{wire.Board}" }));
        var simulation = new CircuitSimulation(project, Library, memories: memories);
        Assert.Empty(simulation.Warnings);
        if (null != steps)
        {
            var assembled = TestAssembler.Assemble(Program(steps));
            Assert.Empty(assembled.Errors);
            simulation.Board!.LoadProgram(assembled.Bytes);
        }
        simulation.PowerOn();
        return simulation;
    }

    private static double BusyVolts(CircuitSimulation simulation) => simulation.Volts(new PinRef("m", "BUSY"));

    /// <summary>Runs until BUSY is at a level, and gives the time to 0.2 ms.</summary>
    private static double RunUntilBusy(CircuitSimulation simulation, bool high)
    {
        double limit = simulation.Time + 5;
        while (high != 2.5 < BusyVolts(simulation))
        {
            Assert.True(limit > simulation.Time);
            simulation.RunMilliseconds(0.2);
        }
        return simulation.Time;
    }

    [Fact(DisplayName = "E-paper module: an Uno's full update holds BUSY at 5 V for 2.2 s; the picture stays to the next run")]
    public void FullUpdate()
    {
        var simulation = Bench(Setup + Picture(0x24, 0x00, 0xFF) + Command(0x22, 0xF7) + Command(0x20) + "rcall idle\nldi r20, 20\nrcall wait\n" + Command(0x10, 0x01));
        var display = simulation.Part<Ssd1680>("m");
        RunUntilBusy(simulation, true); // the software reset
        RunUntilBusy(simulation, false);
        double from = RunUntilBusy(simulation, true);
        Assert.InRange(BusyVolts(simulation), 4.8, 5.05);
        double until = RunUntilBusy(simulation, false);
        Assert.InRange(until - from, 2.176, 2.180);
        Assert.InRange(BusyVolts(simulation), -0.05, 0.1);
        Assert.Equal(1, display.Glass.Blackness(0, 0));
        Assert.Equal(1, display.Glass.Blackness(127, 99));
        Assert.Equal(0, display.Glass.Blackness(0, 100));
        simulation.RunMilliseconds(25); // deep sleep
        Assert.InRange(BusyVolts(simulation), 4.8, 5.05);

        var next = Bench(null, simulation.Memories()).Part<Ssd1680>("m");
        Assert.Equal(1, next.Glass.Blackness(127, 99));
        Assert.Equal(0, next.Glass.Blackness(0, 100));
    }

    [Fact(DisplayName = "E-paper module: a partial update from the panel's memory moves only what changed")]
    public void PartialUpdate()
    {
        var simulation = Bench(Setup + Picture(0x24, 0x00, 0xFF) + Picture(0x26, 0x00, 0xFF) + Command(0x22, 0xF7) + Command(0x20) +
            "rcall idle\n" + Pulse(5) + Command(0x3C, 0x80) + Picture(0x24, 0x00, 0xF0) + Command(0x22, 0xFF) + Command(0x20) + "rcall idle\n");
        var display = simulation.Part<Ssd1680>("m");
        RunUntilBusy(simulation, true);
        RunUntilBusy(simulation, false);
        RunUntilBusy(simulation, true);
        RunUntilBusy(simulation, false);
        double from = RunUntilBusy(simulation, true);
        simulation.RunMilliseconds(200);
        Assert.Equal(1, display.Glass.Blackness(3, 3));
        Assert.Equal(0, display.Glass.Blackness(3, 200));
        Assert.InRange(display.Glass.Blackness(4, 200), 0.3, 0.95);
        Assert.InRange(RunUntilBusy(simulation, false) - from, 0.877, 0.881);
        Assert.Equal(1, display.Glass.Blackness(4, 200));
    }

    [Theory(DisplayName = "E-paper module: a short pulse on RST keeps its memory; a long one takes its power")]
    [InlineData(5, true)]
    [InlineData(100, false)]
    public void ResetPulse(int milliseconds, bool kept)
    {
        var simulation = Bench(Setup + Picture(0x24, 0x00, 0x00) + Pulse(milliseconds) + Command(0x21, 0x00, 0x80) + Command(0x22, 0xF7) + Command(0x20));
        simulation.RunMilliseconds(65 + 100 + milliseconds + 2300);
        var glass = simulation.Part<Ssd1680>("m").Glass;
        Assert.Equal(kept, Enumerable.Range(0, 128).All(x => 1 == glass.Blackness(x, 50)));
    }

    [Fact(DisplayName = "E-paper module: with RST or VCC open it has no power and takes nothing")]
    public void OpenPins()
    {
        foreach (string pin in new[] { "RST", "VCC" })
        {
            var simulation = Bench(null, null, pin);
            simulation.RunMilliseconds(80);
            Assert.False(simulation.Part<Ssd1680>("m").Powered);
        }
    }

    [Fact(DisplayName = "E-paper module: a program reads the status on DIN, with its own pin turned to an input")]
    public void ReadsOnDataLine()
    {
        // SPI off; 0x2F is clocked out on D11 and D13, then D11 is an input and DC high, and eight bits are read before each rising edge.
        string steps = Setup + """
                  ldi r16, 0
                  out 0x2C, r16
                  cbi 0x05, 0
                  cbi 0x05, 5
                  cbi 0x05, 2
                  ldi r16, 0x2F
                  ldi r18, 8
            out1: cbi 0x05, 3
                  sbrc r16, 7
                  sbi 0x05, 3
                  sbi 0x05, 5
                  cbi 0x05, 5
                  lsl r16
                  dec r18
                  brne out1
                  cbi 0x04, 3
                  cbi 0x05, 3
                  sbi 0x05, 0
                  ldi r18, 8
            in1:  lsl r16
                  nop
                  sbic 0x03, 3
                  ori r16, 1
                  sbi 0x05, 5
                  cbi 0x05, 5
                  dec r18
                  brne in1
                  sbi 0x05, 2
                  sts 0x0200, r16

            """;
        var simulation = Bench(steps);
        simulation.RunMilliseconds(130);
        Assert.Equal(0x01, simulation.Board!.Cpu.Data[0x200]);
    }
}
