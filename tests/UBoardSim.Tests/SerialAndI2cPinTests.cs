// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;
using UBoardSim.Core.Assembler;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Debugging;

namespace UBoardSim.Tests;

/// <summary>
/// Serial characters arriving on the RxD pin, the serial terminal part, and the I2C bus on the SDA and SCL pins.
/// References: ATmega328P datasheet sections "USART0" (receiving frames, FE and UPE) and "TWI" (transfer modes).
/// </summary>
public class SerialAndI2cPinTests
{
    private static ArduinoUno Load(string source)
    {
        var uno = new ArduinoUno();
        var result = AvrAssembler.Assemble(source);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        uno.LoadProgram(result.ToBinary());
        return uno;
    }

    /// <summary>Echoes every character it receives, at 9600 baud with the frame format in <paramref name="ucsrc"/>.</summary>
    private static string EchoProgram(int ucsrc = 0x06) => $"""
              ldi r16, 103
              sts 0xC4, r16       ; UBRR0L: 9600 baud
              ldi r16, {ucsrc}
              sts 0xC2, r16       ; UCSR0C
              ldi r16, 0x18       ; RXEN0 | TXEN0
              sts 0xC1, r16
        receive:
              lds r16, 0xC0       ; UCSR0A
              sbrs r16, 7         ; RXC0
              rjmp receive
              mov r20, r16        ; the flags of the character
              lds r21, 0xC6       ; UDR0
        transmit:
              lds r16, 0xC0
              sbrs r16, 5         ; UDRE0
              rjmp transmit
              sts 0xC6, r21
              rjmp receive
        """;

    [Fact(DisplayName = "Serial terminal: text sent to RxD is received by the program, and its echo on TxD reaches the terminal")]
    public void Echo()
    {
        var uno = Load(EchoProgram());
        IBoard board = uno;
        var terminal = new SerialTerminal(board, board.Pin("D1"), board.Pin("D0"));
        var lines = new List<string>();
        terminal.LineReceived += lines.Add;
        uno.RunMilliseconds(1);
        terminal.Send("Hi there\n");
        uno.RunMilliseconds(15); // 9 characters at about 1.04 ms each, then their echoes
        Assert.Equal("Hi there\n", terminal.ReceivedText);
        Assert.Equal(["Hi there"], lines);
        Assert.Equal(0, terminal.ErrorCount);
        Assert.Equal(0, uno.Cpu.Data[20] & 0x14); // no FE, no UPE
    }

    [Fact(DisplayName = "USART RxD: a stop bit of 0 sets FE for the character")]
    public void FrameError()
    {
        var uno = Load(EchoProgram());
        IBoard board = uno;
        var rx = board.Pin("D0");
        rx.Apply(true);
        uno.RunMilliseconds(1);
        // A start bit, eight 0 data bits, and a 0 stop bit: a break.
        rx.Apply(false);
        board.Schedule(10.5 / 9600, () => rx.Apply(true));
        uno.RunMilliseconds(3);
        Assert.Equal(0x10, uno.Cpu.Data[20] & 0x10); // FE0
        Assert.Equal(0, uno.Cpu.Data[21]);
    }

    [Fact(DisplayName = "USART RxD: a parity bit that does not match sets UPE")]
    public void ParityError()
    {
        var uno = Load(EchoProgram(0x30 | 0x06)); // 8 data bits, odd parity
        IBoard board = uno;
        var terminal = new SerialTerminal(board, board.Pin("D1"), board.Pin("D0"), parity: SerialParity.Even);
        uno.RunMilliseconds(1);
        terminal.Send((byte)'A'); // 0x41 has two ones: the even parity bit is 0, which is wrong for odd parity
        uno.RunMilliseconds(2);
        Assert.Equal(0x04, uno.Cpu.Data[20] & 0x04); // UPE0
        Assert.Equal((byte)'A', uno.Cpu.Data[21]);
    }

    [Theory(DisplayName = "Serial terminal: frames with parity reach the board with no parity error")]
    [InlineData(SerialParity.Even, 0x20, 'A')] // two ones: even parity bit 0
    [InlineData(SerialParity.Even, 0x20, 'C')] // three ones: even parity bit 1
    [InlineData(SerialParity.Odd, 0x30, 'A')]
    [InlineData(SerialParity.Odd, 0x30, 'C')]
    public void ParityMatches(SerialParity parity, int upm, char character)
    {
        var uno = Load(EchoProgram(upm | 0x06));
        IBoard board = uno;
        var terminal = new SerialTerminal(board, board.Pin("D1"), board.Pin("D0"), parity: parity);
        uno.RunMilliseconds(1);
        terminal.Send((byte)character);
        uno.RunMilliseconds(4);
        Assert.Equal(0, uno.Cpu.Data[20] & 0x14);
        Assert.Equal((byte)character, uno.Cpu.Data[21]);
        Assert.Equal(character.ToString(), terminal.ReceivedText); // the echo, with the board's parity bit
        Assert.Equal(0, terminal.ErrorCount);
    }

    [Fact(DisplayName = "I2C pins: setting TWEN makes SDA and SCL open-drain inputs, whatever DDRC holds")]
    public void I2cTakesOverPins()
    {
        var uno = Load("""
              ldi r16, 0x30
              out 0x07, r16       ; DDRC: A4 and A5 outputs
              out 0x08, r16       ; PORTC: both high
              ldi r16, 0x04
              sts 0xBC, r16       ; TWCR: TWEN
        idle:
              rjmp idle
        """);
        uno.RunCycles(4);
        Assert.Equal(PinDrive.High, uno.Pin("A4").Drive);
        uno.RunCycles(10);
        Assert.Equal(PinDrive.InputPullUp, uno.Pin("A4").Drive);
        Assert.Equal(PinDrive.InputPullUp, uno.Pin("A5").Drive);
    }

    [Fact(DisplayName = "USART RxD: a low pulse shorter than half a bit is not a start bit")]
    public void FalseStartBit()
    {
        var uno = Load(EchoProgram());
        IBoard board = uno;
        var rx = board.Pin("D0");
        rx.Apply(true);
        uno.RunMilliseconds(1);
        rx.Apply(false);
        board.Schedule(0.2 / 9600, () => rx.Apply(true));
        uno.RunMilliseconds(3);
        Assert.Equal(0, uno.Cpu.Data[0xC0] & 0x80); // no RXC0
        Assert.Equal(0, uno.Cpu.Data[21]); // the program received nothing
    }

    /// <summary>A device at address 0x22 that acknowledges everything and answers reads with 0x5A, then 0xA5.</summary>
    private sealed class Device : II2cDevice
    {
        private int reads;

        public byte Address => 0x22;

        public bool Connect(bool read) => true;

        public bool Write(byte value) => true;

        public byte Read(bool ack) => 0 == reads++ ? (byte)0x5A : (byte)0xA5;

        public void Stop()
        {
        }
    }

    /// <summary>Decodes a recording of SDA (pin 0) and SCL (pin 1) into START, STOP, and the bits clocked on SCL.</summary>
    private static List<string> DecodeI2c(PinRecorder recorder)
    {
        bool sda = recorder.StartLevels[0], scl = recorder.StartLevels[1];
        var events = new List<string>();
        var bits = new List<bool>();
        void Flush()
        {
            for (int start = 0; bits.Count >= start + 9; start += 9)
            {
                int value = 0;
                for (int bit = 0; 8 > bit; ++bit)
                {
                    value = (value << 1) | (bits[start + bit] ? 1 : 0);
                }
                events.Add($"0x{value:X2} {(bits[start + 8] ? "NACK" : "ACK")}");
            }
            bits.Clear();
        }
        foreach (var transition in recorder.Transitions)
        {
            if (0 == transition.Pin)
            {
                if (scl && sda && !transition.High)
                {
                    Flush();
                    events.Add("START");
                }
                else if (scl && !sda && transition.High)
                {
                    Flush();
                    events.Add("STOP");
                }
                sda = transition.High;
            }
            else
            {
                if (!scl && transition.High)
                {
                    bits.Add(sda); // data is sampled on the rising edge of SCL
                }
                scl = transition.High;
            }
        }
        return events;
    }

    [Fact(DisplayName = "I2C pins: the transfer appears on SDA (A4) and SCL (A5) as START, bytes with ACK bits, and STOP")]
    public void I2cWaveform()
    {
        var (program, _, _, _) = TestUtilities.AsmProgram(ArduinoUnoTests.I2cProgram);
        var uno = new ArduinoUno();
        var bytes = new byte[program.Length * 2];
        Buffer.BlockCopy(program, 0, bytes, 0, bytes.Length);
        uno.LoadProgram(bytes);
        ((IBoard)uno).I2c.AddDevice(new Device());
        var recorder = uno.RecordPins("A4", "A5");
        new UBoardSim.Core.Debugging.AvrDebugger(uno.Cpu, uno.Step).Run(2_000_000);

        Assert.Equal(
            ["START", "0x44 ACK", "0x10 ACK", "START", "0x45 ACK", "0x5A ACK", "0xA5 NACK", "STOP"],
            DecodeI2c(recorder));
        Assert.Equal(0x5A, uno.Cpu.Data[20]);
        Assert.Equal(0xA5, uno.Cpu.Data[21]);

        // With TWEN set, both lines are open-drain: released (inputs) and high when idle.
        Assert.Equal(PinDrive.Input, uno.Pin("A4").Drive);
        Assert.Equal(PinDrive.Input, uno.Pin("A5").Drive);
        Assert.True(uno.PortC.PinLevel(4));
        Assert.True(uno.PortC.PinLevel(5));
    }

    [Fact(DisplayName = "I2C pins: SCL runs at the TWBR rate, 100 kHz for TWBR = 72")]
    public void I2cClockRate()
    {
        var (program, _, _, _) = TestUtilities.AsmProgram(ArduinoUnoTests.I2cProgram);
        var uno = new ArduinoUno();
        var bytes = new byte[program.Length * 2];
        Buffer.BlockCopy(program, 0, bytes, 0, bytes.Length);
        uno.LoadProgram(bytes);
        ((IBoard)uno).I2c.AddDevice(new Device());
        var recorder = uno.RecordPins("A4", "A5");
        new UBoardSim.Core.Debugging.AvrDebugger(uno.Cpu, uno.Step).Run(2_000_000);
        var rising = recorder.Transitions.Where(transition => 1 == transition.Pin && transition.High).ToList();
        Assert.Equal(160, rising[2].Cycle - rising[1].Cycle); // 16 MHz / 100 kHz
    }
}
