// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;
using UBoardSim.Core.Assembler;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Debugging;

namespace UBoardSim.Tests;

/// <summary>
/// The USART and SPI signals on the Uno's pins, recorded as a logic analyzer would record them, and the VCD file of a
/// recording. References: ATmega328P datasheet sections "USART0" (frame formats, TXEN and RXEN pin overrides) and
/// "SPI" (SPI Pin Overrides, data modes, SS pin functionality).
/// </summary>
public class PinSignalTests
{
    private static ArduinoUno Run(string source, double milliseconds, Action<ArduinoUno>? beforeRun = null)
    {
        var uno = new ArduinoUno();
        var result = AvrAssembler.Assemble(source);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        uno.LoadProgram(result.ToBinary());
        beforeRun?.Invoke(uno);
        uno.RunMilliseconds(milliseconds);
        return uno;
    }

    /// <summary>The level of recorded pin <paramref name="pin"/> at <paramref name="cycle"/>, from the recording.</summary>
    private static bool LevelAt(PinRecorder recorder, int pin, long cycle)
    {
        bool level = recorder.StartLevels[pin];
        foreach (var transition in recorder.Transitions)
        {
            if (transition.Cycle > cycle)
            {
                break;
            }
            if (pin == transition.Pin)
            {
                level = transition.High;
            }
        }
        return level;
    }

    private static string SerialProgram(int ucsrc) => $"""
              sbi 0x0A, 0         ; DDRD0: D0 an output, which RXEN overrides
              ldi r16, 103        ; 9600 baud at 16 MHz
              sts 0xC4, r16       ; UBRR0L
              ldi r16, {ucsrc}
              sts 0xC2, r16       ; UCSR0C
              ldi r16, 0x18       ; RXEN0 | TXEN0
              sts 0xC1, r16       ; UCSR0B
              ldi r16, 0x55
              sts 0xC6, r16       ; UDR0 = 'U'
        idle:
              rjmp idle
        """;

    [Fact(DisplayName = "USART pins: TXEN makes TxD (D1) an output that idles high, and RXEN makes RxD (D0) an input")]
    public void UsartPinDirections()
    {
        var uno = Run(SerialProgram(0x06), 0.1);
        Assert.Equal(0x01, uno.Cpu.Data[0x2A] & 0x01); // DDRD0 is set
        Assert.Equal(PinDrive.Input, uno.Pin("D0").Drive);
        uno.RunMilliseconds(2);
        Assert.Equal(PinDrive.High, uno.Pin("D1").Drive); // DDRD is still 0
    }

    [Fact(DisplayName = "USART pins: 'U' at 9600 baud, 8N1, is a start bit, 1 0 1 0 1 0 1 0, and a stop bit, 1,664 cycles each")]
    public void UsartFrame8N1()
    {
        var uno = new ArduinoUno();
        var recorder = uno.RecordPins("D1");
        var result = AvrAssembler.Assemble(SerialProgram(0x06));
        uno.LoadProgram(result.ToBinary());
        uno.RunMilliseconds(2);

        // The first transition low is the start bit.
        long start = recorder.Transitions.First(transition => !transition.High).Cycle;
        const long BitCycles = 104 * 16;
        bool[] expected = [false, true, false, true, false, true, false, true, false, true];
        for (int bit = 0; expected.Length > bit; ++bit)
        {
            Assert.Equal(expected[bit], LevelAt(recorder, 0, start + bit * BitCycles + BitCycles / 2));
        }
        Assert.True(LevelAt(recorder, 0, start + 10 * BitCycles + 10)); // idle after the frame
        Assert.Equal(10, recorder.Transitions.Count(transition => transition.Cycle >= start));
    }

    [Fact(DisplayName = "USART pins: 7 data bits, even parity, and 2 stop bits")]
    public void UsartFrame7E2()
    {
        var uno = new ArduinoUno();
        var recorder = uno.RecordPins("D1");
        // UCSZ = 2 (7 bits), UPM = 2 (even parity), USBS = 1 (2 stop bits)
        var result = AvrAssembler.Assemble(SerialProgram(0x20 | 0x08 | 0x04));
        uno.LoadProgram(result.ToBinary());
        uno.RunMilliseconds(3);

        long start = recorder.Transitions.First(transition => !transition.High).Cycle;
        const long BitCycles = 104 * 16;
        // 0x55 in 7 bits is 1010101 (four ones), so even parity is 0.
        bool[] expected = [false, true, false, true, false, true, false, true, false, true, true];
        for (int bit = 0; expected.Length > bit; ++bit)
        {
            Assert.Equal(expected[bit], LevelAt(recorder, 0, start + bit * BitCycles + BitCycles / 2));
        }
    }

    [Fact(DisplayName = "USART pins: clearing TXEN gives TxD back to the port after the frame in progress")]
    public void UsartReleaseAfterFrame()
    {
        var uno = Run("""
              ldi r16, 103
              sts 0xC4, r16
              ldi r16, 0x08       ; TXEN0
              sts 0xC1, r16
              ldi r16, 0x55
              sts 0xC6, r16
              ldi r16, 0
              sts 0xC1, r16       ; TXEN0 = 0 during the frame
        idle:
              rjmp idle
        """, 0.05);
        Assert.Equal(PinDrive.Low, uno.Pin("D1").Drive); // still sending: the start bit at 0.05 ms
        uno.RunMilliseconds(2);
        Assert.Equal(PinDrive.Input, uno.Pin("D1").Drive);
    }

    private static string SpiProgram(int spcr, int ddrb = 0x2C) => $"""
              ldi r16, {ddrb}
              out 0x04, r16       ; DDRB: SS, MOSI, and SCK outputs
              sbi 0x05, 2         ; SS high
              ldi r16, {spcr}
              out 0x2C, r16       ; SPCR
              ldi r16, 0xB1       ; 1011 0001, not the same backward
              out 0x2E, r16       ; SPDR
        wait:
              in r16, 0x2D
              sbrs r16, 7
              rjmp wait
        idle:
              rjmp idle
        """;

    [Theory(DisplayName = "SPI pins: SCK idles at CPOL and gives 8 clocks, and MOSI holds each bit at its sampling edge")]
    [InlineData(0x00, false, false, false)] // mode 0
    [InlineData(0x04, false, true, false)] // mode 1: CPHA
    [InlineData(0x08, true, false, false)] // mode 2: CPOL
    [InlineData(0x0C, true, true, false)] // mode 3
    [InlineData(0x20, false, false, true)] // mode 0, LSB first
    public void SpiWaveform(int modeBits, bool cpol, bool cpha, bool lsbFirst)
    {
        var uno = new ArduinoUno();
        var recorder = uno.RecordPins("D11", "D13");
        var result = AvrAssembler.Assemble(SpiProgram(0x50 | 0x01 | modeBits)); // SPE | MSTR | SPR0: clock / 16
        uno.LoadProgram(result.ToBinary());
        uno.RunMilliseconds(1);

        // With CPOL = 1, enabling the SPI raises SCK to its idle level first; the transfer is the last 16 edges.
        var clockEdges = recorder.Transitions.Where(transition => 1 == transition.Pin).ToList();
        Assert.Equal(cpol ? 17 : 16, clockEdges.Count);
        clockEdges = clockEdges.TakeLast(16).ToList();
        Assert.Equal(cpol, LevelAt(recorder, 1, uno.Cpu.Cycles)); // idle level after the transfer
        Assert.Equal(!cpol, clockEdges[0].High); // the first edge leaves the idle level

        // Data is sampled on the leading edge (CPHA = 0) or the trailing edge (CPHA = 1).
        var samplingEdges = clockEdges.Where((_, index) => (0 == index % 2) != cpha).ToList();
        Assert.Equal(8, samplingEdges.Count);
        int received = 0;
        for (int bit = 0; 8 > bit; ++bit)
        {
            if (LevelAt(recorder, 0, samplingEdges[bit].Cycle))
            {
                received |= 1 << (lsbFirst ? bit : 7 - bit);
            }
        }
        Assert.Equal(0xB1, received);

        // Clock / 16: a bit every 16 cycles, so the 16 edges are 8 cycles apart.
        Assert.Equal(8, clockEdges[1].Cycle - clockEdges[0].Cycle);
    }

    [Fact(DisplayName = "SPI pins: in master mode MISO (D12) is an input even when DDRB makes it an output")]
    public void SpiMisoInput()
    {
        var uno = Run(SpiProgram(0x51, 0x3C), 0.1); // DDRB4 set too
        Assert.Equal(PinDrive.Input, uno.Pin("D12").Drive);
    }

    [Fact(DisplayName = "SPI pins: with SS (D10) an input, a low level on it clears MSTR and sets SPIF")]
    public void SpiSlaveSelectModeFault()
    {
        // SS left as an input with its pull-up, then pulled low from outside.
        var uno = Run(SpiProgram(0x51, 0x28), 0.1, board => board.SetPin(10, true));
        Assert.Equal(0x10, uno.Cpu.Data[0x4C] & 0x10); // still master
        uno.SetPin(10, false);
        Assert.Equal(0, uno.Cpu.Data[0x4C] & 0x10); // MSTR cleared
        Assert.Equal(0x80, uno.Cpu.Data[0x4D] & 0x80); // SPIF set
        Assert.Equal(PinDrive.Input, uno.Pin("D13").Drive); // SCK is an input in slave mode
    }

    [Fact(DisplayName = "SPI pins: with SS an output, a low level on it does not affect the SPI")]
    public void SpiSlaveSelectOutput()
    {
        var uno = Run(SpiProgram(0x51), 0.1);
        uno.SetPin(10, false);
        Assert.Equal(0x10, uno.Cpu.Data[0x4C] & 0x10);
    }

    [Fact(DisplayName = "Pin recorder: the VCD file names each pin and lists its changes in picoseconds")]
    public void VcdFile()
    {
        var uno = new ArduinoUno();
        var recorder = uno.RecordPins("D13");
        var result = AvrAssembler.Assemble("""
              sbi 0x04, 5         ; DDRB5: D13 output
              sbi 0x05, 5         ; cycle 2: D13 high
              nop
              cbi 0x05, 5         ; cycle 5: D13 low
        idle:
              rjmp idle
        """);
        uno.LoadProgram(result.ToBinary());
        uno.RunCycles(20);
        var writer = new StringWriter();
        recorder.WriteVcd(writer);
        string vcd = writer.ToString();
        Assert.Contains("$timescale 1 ps $end\n", vcd);
        Assert.Contains("$var wire 1 ! D13 $end\n", vcd);
        Assert.Contains("$dumpvars\n0!\n$end\n", vcd);
        long high = recorder.Transitions[0].Cycle;
        long low = recorder.Transitions[1].Cycle;
        Assert.Equal(3, low - high);
        Assert.EndsWith($"#{high * 62500}\n1!\n#{low * 62500}\n0!\n", vcd);
    }
}
