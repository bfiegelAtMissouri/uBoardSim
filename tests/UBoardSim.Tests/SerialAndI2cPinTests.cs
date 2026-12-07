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

    /// <summary>Counts the characters it receives (r22), keeping the last (r21) and its flags (r20), with MPCM set.</summary>
    private static string MultiprocessorProgram(int ucsrc, int ucszb) => $"""
              ldi r16, 103
              sts 0xC4, r16       ; UBRR0L: 9600 baud
              ldi r16, {ucsrc}
              sts 0xC2, r16       ; UCSR0C
              ldi r16, {0x10 | ucszb}
              sts 0xC1, r16       ; UCSR0B: RXEN0 (and UCSZ02)
              ldi r16, 0x01
              sts 0xC0, r16       ; UCSR0A: MPCM0
              clr r22
        receive:
              lds r16, 0xC0
              sbrs r16, 7         ; RXC0
              rjmp receive
              mov r20, r16
              lds r21, 0xC6       ; UDR0
              inc r22
              rjmp receive
        """;

    /// <summary>Drives one frame on RxD: a start bit, <paramref name="dataBits"/> bits of <paramref name="data"/> least
    /// significant first, and a stop bit of <paramref name="stopBit"/>, then idle.</summary>
    private static void SendFrame(ArduinoUno uno, int data, int dataBits, bool stopBit)
    {
        IBoard board = uno;
        var rx = board.Pin("D0");
        const double bit = 16.0 * 104 / 16e6; // UBRR0 103 at 16 MHz: 16 × 104 cycles, 104 µs
        rx.Apply(false);
        for (int index = 0; dataBits > index; ++index)
        {
            bool level = 0 != (data & (1 << index));
            board.Schedule((1 + index) * bit, () => rx.Apply(level));
        }
        board.Schedule((1 + dataBits) * bit, () => rx.Apply(stopBit));
        board.Schedule((2 + dataBits) * bit, () => rx.Apply(true));
        uno.RunMilliseconds(2 + dataBits * 0.104 + 0.5);
    }

    [Fact(DisplayName = "USART RxD: with MPCM and 8 data bits, a frame whose stop bit is 0 is a data frame and is ignored; one with a stop bit of 1 is an address and is received")]
    public void MultiprocessorEightBits()
    {
        var uno = Load(MultiprocessorProgram(0x06, 0));
        IBoard board = uno;
        board.Pin("D0").Apply(true);
        uno.RunMilliseconds(1);
        SendFrame(uno, 0x41, 8, false);
        Assert.Equal(0, uno.Cpu.Data[22]); // ignored: no RXC, and no FE either
        SendFrame(uno, 0x42, 8, true);
        Assert.Equal(1, uno.Cpu.Data[22]);
        Assert.Equal(0x42, uno.Cpu.Data[21]);
        Assert.Equal(0, uno.Cpu.Data[20] & 0x10); // no FE
    }

    [Fact(DisplayName = "USART RxD: with MPCM and 9 data bits, the ninth bit marks an address frame; data frames are ignored")]
    public void MultiprocessorNineBits()
    {
        var uno = Load(MultiprocessorProgram(0x06, 0x04)); // UCSZ02:0 = 111
        IBoard board = uno;
        board.Pin("D0").Apply(true);
        uno.RunMilliseconds(1);
        SendFrame(uno, 0x041, 9, true);
        Assert.Equal(0, uno.Cpu.Data[22]);
        SendFrame(uno, 0x143, 9, true);
        Assert.Equal(1, uno.Cpu.Data[22]);
        Assert.Equal(0x43, uno.Cpu.Data[21]);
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

    /// <summary>Enables the receiver with the frame format in <paramref name="ucsrc"/> and <paramref name="ucsrb"/>, then idles.</summary>
    private static string ReceiveOnlyProgram(int ucsrc = 0x06, int ucsrb = 0x10) => $"""
              ldi r16, 103
              sts 0xC4, r16       ; UBRR0L: 9600 baud
              ldi r16, {ucsrc}
              sts 0xC2, r16       ; UCSR0C
              ldi r16, {ucsrb}
              sts 0xC1, r16       ; UCSR0B
        idle:
              rjmp idle
        """;

    /// <summary>Schedules one frame on <paramref name="rx"/> at 9600 baud, starting <paramref name="delayBits"/> bit times from now.</summary>
    private static void SendFrame(IBoard board, IDigitalPin rx, double delayBits, int data, int dataBits, bool stopBit = true)
    {
        var levels = new List<bool> { false };
        for (int bit = 0; dataBits > bit; ++bit)
        {
            levels.Add(0 != ((data >> bit) & 1));
        }
        levels.Add(stopBit);
        levels.Add(true);
        for (int index = 0; levels.Count > index; ++index)
        {
            bool level = levels[index];
            board.Schedule((delayBits + index) / 9600, () => rx.Apply(level));
        }
    }

    [Fact(DisplayName = "USART RxD: FE belongs to the character at the head of the receive buffer")]
    public void FrameErrorPerCharacter()
    {
        var uno = Load(ReceiveOnlyProgram());
        IBoard board = uno;
        var rx = board.Pin("D0");
        rx.Apply(true);
        uno.RunMilliseconds(1);
        SendFrame(board, rx, 0, 'A', 8);
        SendFrame(board, rx, 11, 'B', 8, stopBit: false);
        uno.RunMilliseconds(4);
        var cpu = uno.Cpu;
        Assert.Equal(0x80, cpu.Data[0xC0] & 0x90); // RXC0, no FE0
        Assert.Equal((byte)'A', cpu.ReadData(0xC6));
        Assert.Equal(0x90, cpu.Data[0xC0] & 0x90); // RXC0 and FE0
        Assert.Equal((byte)'B', cpu.ReadData(0xC6));
        Assert.Equal(0, cpu.Data[0xC0] & 0x90);
    }

    [Fact(DisplayName = "USART RxD: RXB8 belongs to the character at the head of the receive buffer")]
    public void NinthBitPerCharacter()
    {
        var uno = Load(ReceiveOnlyProgram(0x06, 0x14)); // UCSZ0 = 7: 9 data bits
        IBoard board = uno;
        var rx = board.Pin("D0");
        rx.Apply(true);
        uno.RunMilliseconds(1);
        SendFrame(board, rx, 0, 0x155, 9);
        SendFrame(board, rx, 12, 0x0AA, 9);
        uno.RunMilliseconds(4);
        var cpu = uno.Cpu;
        Assert.Equal(0x02, cpu.Data[0xC1] & 0x02); // RXB80
        Assert.Equal(0x55, cpu.ReadData(0xC6));
        Assert.Equal(0, cpu.Data[0xC1] & 0x02);
        Assert.Equal(0xAA, cpu.ReadData(0xC6));
    }

    [Fact(DisplayName = "USART RxD: a fourth character sent before UDR is read sets DOR, and the third character is lost")]
    public void OverrunOnPin()
    {
        var uno = Load(ReceiveOnlyProgram());
        IBoard board = uno;
        var terminal = new SerialTerminal(board, board.Pin("D1"), board.Pin("D0"));
        uno.RunMilliseconds(1);
        terminal.Send("ABCD");
        uno.RunMilliseconds(6);
        var cpu = uno.Cpu;
        Assert.Equal((byte)'A', cpu.ReadData(0xC6));
        Assert.Equal(0, cpu.Data[0xC0] & 0x08);
        Assert.Equal((byte)'B', cpu.ReadData(0xC6));
        Assert.Equal(0x08, cpu.Data[0xC0] & 0x08); // DOR0
        Assert.Equal((byte)'D', cpu.ReadData(0xC6));
        Assert.Equal(0, cpu.Data[0xC0] & 0x88);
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

    /// <summary>
    /// The device of <see cref="Device"/>, holding SCL low for <paramref name="stretchSeconds"/> after each byte it takes
    /// part in whose number, counted from 1, is in <paramref name="bytesToStretchAfter"/>.
    /// </summary>
    private sealed class StretchingDevice(double stretchSeconds, params int[] bytesToStretchAfter) : II2cDevice
    {
        private int reads;
        private int bytes;

        public byte Address => 0x22;

        public bool Connect(bool read)
        {
            ++bytes;
            return true;
        }

        public bool Write(byte value)
        {
            ++bytes;
            return true;
        }

        public byte Read(bool ack)
        {
            ++bytes;
            return 0 == reads++ ? (byte)0x5A : (byte)0xA5;
        }

        public void Stop()
        {
        }

        public double ClockStretchSeconds => bytesToStretchAfter.Contains(bytes) ? stretchSeconds : 0;
    }

    /// <summary>
    /// Runs <see cref="ArduinoUnoTests.I2cProgram"/> with <paramref name="device"/>. Returns the board, the recording of
    /// A4 and A5, the cycles taken, and the cycles during which the board had released SCL but the line was low.
    /// </summary>
    private static (ArduinoUno Uno, PinRecorder Recorder, long Cycles, long HeldByDevice) RunI2c(II2cDevice device)
    {
        var (program, _, _, _) = TestUtilities.AsmProgram(ArduinoUnoTests.I2cProgram);
        var uno = new ArduinoUno();
        var bytes = new byte[program.Length * 2];
        Buffer.BlockCopy(program, 0, bytes, 0, bytes.Length);
        uno.LoadProgram(bytes);
        ((IBoard)uno).I2c.AddDevice(device);
        var recorder = uno.RecordPins("A4", "A5");
        var scl = uno.Pin("A5");
        long heldByDevice = 0;
        while (TestUtilities.BreakOpcode != uno.Cpu.ProgramWord(uno.Cpu.PC) && 2_000_000 > uno.Cpu.Cycles)
        {
            bool released = PinDrive.Input == scl.Drive || PinDrive.InputPullUp == scl.Drive;
            // Released by the TWI and pulled up (once the program enables the pull-ups), but low on the wire.
            bool held = released && 0 != (uno.Cpu.Data[0x28] & 0x20) && !uno.PortC.PinLevel(5);
            long before = uno.Cpu.Cycles;
            uno.Step();
            if (held)
            {
                heldByDevice += uno.Cpu.Cycles - before;
            }
        }
        Assert.Equal(TestUtilities.BreakOpcode, uno.Cpu.ProgramWord(uno.Cpu.PC));
        return (uno, recorder, uno.Cpu.Cycles, heldByDevice);
    }

    /// <summary>The SCL low periods of a recording of SDA (pin 0) and SCL (pin 1), in cycles.</summary>
    private static List<long> SclLowPeriods(PinRecorder recorder)
    {
        var periods = new List<long>();
        long? fell = null;
        foreach (var transition in recorder.Transitions.Where(transition => 1 == transition.Pin))
        {
            if (!transition.High)
            {
                fell = transition.Cycle;
            }
            else if (null != fell)
            {
                periods.Add(transition.Cycle - fell.Value);
            }
        }
        return periods;
    }

    [Fact(DisplayName = "I2C clock stretching: a device holding SCL low after its read address delays the transfer by that time")]
    public void ClockStretchAfterReadAddress()
    {
        var (_, plainRecorder, plainCycles, plainHeld) = RunI2c(new Device());
        var (uno, recorder, cycles, held) = RunI2c(new StretchingDevice(50e-6, 3)); // after SLA+R, 800 cycles at 16 MHz

        Assert.Equal(
            ["START", "0x44 ACK", "0x10 ACK", "START", "0x45 ACK", "0x5A ACK", "0xA5 NACK", "STOP"],
            DecodeI2c(recorder));
        Assert.Equal(0x5A, uno.Cpu.Data[20]);
        Assert.Equal(0xA5, uno.Cpu.Data[21]);

        // One SCL low period, the one after the ACK of SLA+R, lasts the 800 cycles of the stretch. Pins change at
        // instruction boundaries, so each edge can come up to one cycle after its scheduled cycle.
        var plain = SclLowPeriods(plainRecorder);
        var stretched = SclLowPeriods(recorder);
        Assert.Equal(plain.Count, stretched.Count);
        Assert.True(300 > plain.Max());
        var longest = stretched.Max();
        Assert.InRange(longest, 799, 801);
        Assert.Single(stretched, period => 300 < period);
        int index = stretched.IndexOf(longest);
        Assert.Equal(3 * 9 + 1, index); // the 9 clocks of each of the 3 bytes up to SLA+R, and the repeated START

        // The board releases SCL when it would without the stretch; the device holds the line low after that.
        Assert.Equal(0, plainHeld);
        Assert.InRange(held, 800 - plain[index] - 2, 800 - plain[index] + 2);

        // The program finishes later, by the stretch less the time the TWI would have waited for the program anyway.
        long added = cycles - plainCycles;
        Assert.InRange(added, 800 - plain[index] - 2, 800 + 2);
    }

    [Fact(DisplayName = "I2C clock stretching: a device stretching after every byte leaves the transfer unchanged")]
    public void ClockStretchAfterEveryByte()
    {
        var (uno, recorder, _, _) = RunI2c(new StretchingDevice(20e-6, 1, 2, 3, 4, 5)); // 320 cycles
        Assert.Equal(
            ["START", "0x44 ACK", "0x10 ACK", "START", "0x45 ACK", "0x5A ACK", "0xA5 NACK", "STOP"],
            DecodeI2c(recorder));
        Assert.Equal(0xA5, uno.Cpu.Data[21]);
        Assert.Equal(5, SclLowPeriods(recorder).Count(period => 319 <= period && 321 >= period));
    }

    /// <summary>The device of <see cref="Device"/>, holding SCL low before each bit of its data bytes.</summary>
    private sealed class BitStretchingDevice(double stretchSeconds) : II2cDevice
    {
        private int reads;

        public byte Address => 0x22;

        public bool Connect(bool read) => true;

        public bool Write(byte value) => true;

        public byte Read(bool ack) => 0 == reads++ ? (byte)0x5A : (byte)0xA5;

        public void Stop()
        {
        }

        public double BitClockStretchSeconds => stretchSeconds;
    }

    [Fact(DisplayName = "I2C clock stretching: a device can hold SCL low before each bit of its data bytes")]
    public void ClockStretchBetweenBits()
    {
        var (uno, recorder, _, held) = RunI2c(new BitStretchingDevice(10e-6)); // 160 cycles
        Assert.Equal(
            ["START", "0x44 ACK", "0x10 ACK", "START", "0x45 ACK", "0x5A ACK", "0xA5 NACK", "STOP"],
            DecodeI2c(recorder));
        Assert.Equal(0xA5, uno.Cpu.Data[21]);
        // Bits 2 to 8 of the three data bytes: the 80-cycle low period and the 160-cycle stretch.
        Assert.Equal(21, SclLowPeriods(recorder).Count(period => 239 <= period && 241 >= period));
        Assert.InRange(held, 24 * 159, 24 * 161 + 2000);
    }

    [Fact(DisplayName = "I2C clock stretching: a repeated START and a STOP wait for the device to release SCL")]
    public void ClockStretchBeforeStartAndStop()
    {
        // The bytes before the repeated START (register 0x10) and before the STOP (the last read).
        var (uno, recorder, _, held) = RunI2c(new StretchingDevice(20e-6, 2, 5));
        Assert.Equal(
            ["START", "0x44 ACK", "0x10 ACK", "START", "0x45 ACK", "0x5A ACK", "0xA5 NACK", "STOP"],
            DecodeI2c(recorder));
        Assert.Equal(0xA5, uno.Cpu.Data[21]);
        Assert.Equal(2, SclLowPeriods(recorder).Count(period => 319 <= period && 321 >= period));
        Assert.True(0 < held);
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

        // With TWEN set, both lines are open-drain: released (inputs, with the pull-ups the program enabled) and high
        // when idle.
        Assert.Equal(PinDrive.InputPullUp, uno.Pin("A4").Drive);
        Assert.Equal(PinDrive.InputPullUp, uno.Pin("A5").Drive);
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
