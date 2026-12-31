// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using UBoardSim.Mc68hc11;
using UBoardSim.Ucsim.Checking;
using UBoardSim.Ucsim.Processors;

namespace UBoardSim.Tests;

/// <summary>The ATmega328P's serial port in uCSim, and its pins over time for the Pin Scope.</summary>
public class UcsimAvrPinsTests
{
    /// <summary>Sends "Hi", then returns each byte it receives plus 1, at 38400 baud.</summary>
    private const string Echo = """
        #include <avr/io.h>
                .text
                .global main
        main:   ldi  r16, 25
                sts  UBRR0L, r16
                ldi  r16, _BV(RXEN0) | _BV(TXEN0)
                sts  UCSR0B, r16
                ldi  r24, 'H'
                rcall send
                ldi  r24, 'i'
                rcall send
        loop:   lds  r17, UCSR0A
                sbrs r17, RXC0
                rjmp loop
                lds  r24, UDR0
                inc  r24
                rcall send
                rjmp loop
        send:   lds  r17, UCSR0A
                sbrs r17, UDRE0
                rjmp send
                sts  UDR0, r24
                ret
        """;

    /// <summary>A quarter-duty wave on OC0A (PD6) at 16 MHz / 8 / 256, from the timer alone.</summary>
    private const string Pwm = """
        #include <avr/io.h>
                .text
                .global main
        main:   sbi  _SFR_IO_ADDR(DDRD), 6
                ldi  r16, 63
                out  _SFR_IO_ADDR(OCR0A), r16
                ldi  r16, _BV(COM0A1) | _BV(WGM01) | _BV(WGM00)
                out  _SFR_IO_ADDR(TCCR0A), r16
                ldi  r16, _BV(CS01)
                out  _SFR_IO_ADDR(TCCR0B), r16
        done:   rjmp done
        """;

    private static IProcessor Loaded(string source)
    {
        var processor = ProcessorCatalog.Create("avr")!;
        var program = processor.Assemble(source);
        Assert.True(program.Success, string.Join("; ", program.Messages.Select(message => message.Text)));
        processor.Load(program);
        return processor;
    }

    private static string Sent(IProcessor processor) => Encoding.ASCII.GetString(processor.Serial!.Sent.ToArray());

    private static int Pin(IProcessor processor, string name) => processor.ScopePins.ToList().IndexOf(name);

    [Fact(DisplayName = "uCSim ATmega328P: the serial port shows its settings and what the program sends, and what is typed arrives on RXD")]
    public void SerialPort()
    {
        var processor = Loaded(Echo);
        var serial = processor.Serial!;
        Assert.Contains("has not turned the port on", serial.Settings);
        Assert.Contains("RXEN0", serial.Send("x"u8.ToArray()));
        Assert.Equal(RunOutcome.Running, processor.Run(5000));
        Assert.Equal("Hi", Sent(processor));
        Assert.Equal("Transmitter and receiver on, 38,461 baud, 8N1", serial.Settings);
        Assert.Null(serial.Send("ABC"u8.ToArray()));
        Assert.Null(serial.Send("xyz"u8.ToArray()));
        Assert.Equal(RunOutcome.Running, processor.Run(30_000));
        Assert.Equal("HiBCDyz{", Sent(processor));
    }

    [Fact(DisplayName = "uCSim ATmega328P: the serial frames show on PD1 and PD0 in the Pin Scope with bits of 416 cycles")]
    public void Frames()
    {
        var processor = Loaded(Echo);
        processor.Run(5000);
        processor.Serial!.Send("U"u8.ToArray()); // alternating bits
        long from = processor.Cycles;
        processor.Run(5000);
        var received = processor.PinEdges(Pin(processor, "PD0"), from).Where(edge => edge.Cycle > from).ToArray();
        // High at rest, then the start bit, eight alternating bits, and the stop bit.
        Assert.Equal(10, received.Length);
        Assert.All(received.Zip(received.Skip(1)), pair => Assert.InRange(pair.Second.Cycle - pair.First.Cycle, 416 - 4, 416 + 4));
        var transmitted = processor.PinEdges(Pin(processor, "PD1"), 0).Where(edge => 0 < edge.Cycle && from > edge.Cycle).ToArray();
        Assert.True(4 < transmitted.Length);
        Assert.All(transmitted.Skip(1).Zip(transmitted.Skip(2)), pair => Assert.InRange((pair.Second.Cycle - pair.First.Cycle + 8) % 416, 0, 16));
    }

    [Fact(DisplayName = "uCSim ATmega328P: stepping back takes back what was sent and received, and the pins' changes")]
    public void StepsBack()
    {
        var processor = Loaded(Echo);
        processor.Run(5000);
        processor.Serial!.Send("A"u8.ToArray());
        while ("HiB" != Sent(processor)) Assert.Equal(RunOutcome.Running, processor.Step());
        int pin = Pin(processor, "PD0");
        var edges = processor.PinEdges(pin, 0).ToArray();
        Assert.True(processor.StepBack());
        Assert.Equal("Hi", Sent(processor));
        processor.Step();
        Assert.Equal("HiB", Sent(processor));
        Assert.Equal(edges, processor.PinEdges(pin, 0));
    }

    [Fact(DisplayName = "uCSim ATmega328P: a timer's wave goes on in the program's last loop, measured by the Pin Scope, while the checker ends there")]
    public void PwmRunsOn()
    {
        var processor = Loaded(Pwm);
        Assert.Equal(RunOutcome.Running, processor.Run(20_000));
        var measured = PinScope.Measure(processor.PinEdges(Pin(processor, "PD6"), processor.Cycles - 1000), processor.ClockHz);
        Assert.NotNull(measured);
        Assert.Equal((2048, 512), (measured.PeriodCycles, measured.HighCycles));
        Assert.Equal(7812.5, measured.FrequencyHz);

        var spec = ExerciseSpec.LoadFile("""
            { "id": "pwm", "processor": "avr", "outputs": [ { "label": "@R16" } ], "cases": [ { "name": "timer", "expect": { "@R16": "2" } } ] }
            """).Find(null);
        var report = new ExerciseChecker(spec).Check(Pwm, "pwm.S");
        Assert.True(report.Cases.Single().Passed, report.Cases.Single().Detail);
    }

    [Fact(DisplayName = "uCSim ATmega328P: a program that ends after sending a byte ends once the byte is out")]
    public void EndsAfterSending()
    {
        var processor = Loaded(Echo.Replace("loop:   lds  r17, UCSR0A", "        ret\nloop:   lds  r17, UCSR0A"));
        Assert.Equal(RunOutcome.Stopped, processor.Run(100_000));
        Assert.True(2 * 10 * 416 <= processor.Cycles);
        Assert.Contains("ended", processor.Serial!.Send("x"u8.ToArray()));
    }

    [Fact(DisplayName = "uCSim 68HC11: the Pin Scope's pins are PA0 to PE7 and STRB, and the serial port is the SCI")]
    public void Hc11()
    {
        var processor = ProcessorCatalog.Create("hc11")!;
        Assert.Equal(39, processor.ScopePins.Count);
        Assert.Equal("STRB", processor.ScopePins[^1]);
        Assert.Equal("PC0", processor.ScopePins[16]);
        Assert.StartsWith("SCI", processor.Serial!.Name);
    }
}
