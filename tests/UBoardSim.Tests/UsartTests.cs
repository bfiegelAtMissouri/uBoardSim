// SPDX-License-Identifier: MIT
// Ported from avr8js, src/peripherals/usart.spec.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Tests;

public class UsartTests
{
    private const long Freq16MHz = 16_000_000;
    private const long Freq11_0592MHz = 11_059_200;

    // CPU registers
    private const int SREG = 95;

    // USART0 registers
    private const int UCSR0A = 0xC0, UCSR0B = 0xC1, UCSR0C = 0xC2, UBRR0L = 0xC4, UBRR0H = 0xC5, UDR0 = 0xC6;

    // Register bit names
    private const byte U2X0 = 2;
    private const byte TXEN = 8;
    private const byte RXEN = 16;
    private const byte UDRIE = 0x20;
    private const byte TXCIE = 0x40;
    private const byte RXC = 0x80;
    private const byte TXC = 0x40;
    private const byte UDRE = 0x20;
    private const byte DOR = 0x08;
    private const byte RXB8 = 0x02;
    private const byte USBS = 0x08;
    private const byte UPM0 = 0x10;
    private const byte UPM1 = 0x20;
    private const byte UCSZ0 = 2;
    private const byte UCSZ1 = 4;
    private const byte UCSZ2 = 4;

    // Interrupt addresses
    private const int PcIntUdre = 0x26;
    private const int PcIntTxc = 0x28;

    private static (AvrCpu Cpu, AvrUsart Usart) Create(long freqHz = Freq16MHz)
    {
        var cpu = new AvrCpu(new ushort[1024], new AvrDataSpace());
        return (cpu, new AvrUsart(cpu, AvrUsartConfigs.Usart0, freqHz));
    }

    [Fact(DisplayName = "USART: should correctly calculate the baudRate from UBRR")]
    public void BaudRate()
    {
        var (cpu, usart) = Create(Freq11_0592MHz);
        cpu.WriteData(UBRR0H, 0);
        cpu.WriteData(UBRR0L, 5);
        Assert.Equal(115200, usart.BaudRate);
    }

    [Fact(DisplayName = "USART: should correctly calculate the baudRate from UBRR in double-speed mode")]
    public void BaudRateDoubleSpeed()
    {
        var (cpu, usart) = Create();
        cpu.WriteData(UBRR0H, 3);
        cpu.WriteData(UBRR0L, 64);
        cpu.WriteData(UCSR0A, U2X0);
        Assert.Equal(2400, usart.BaudRate);
    }

    [Fact(DisplayName = "USART: should call onConfigurationChange when the baudRate changes")]
    public void ConfigurationChangeOnBaudRate()
    {
        var (cpu, usart) = Create();
        int calls = 0;
        usart.OnConfigurationChange = () => ++calls;

        cpu.WriteData(UBRR0H, 0);
        Assert.NotEqual(0, calls);

        calls = 0;
        cpu.WriteData(UBRR0L, 5);
        Assert.NotEqual(0, calls);

        calls = 0;
        cpu.WriteData(UCSR0A, U2X0);
        Assert.NotEqual(0, calls);
    }

    [Theory(DisplayName = "USART bitsPerChar: should return the bits per byte for UCSZ")]
    [InlineData(0, 0, 5)]
    [InlineData(UCSZ0, 0, 6)]
    [InlineData(UCSZ1, 0, 7)]
    [InlineData(UCSZ0 | UCSZ1, 0, 8)]
    [InlineData(UCSZ0 | UCSZ1, UCSZ2, 9)]
    public void BitsPerChar(byte ucsrc, byte ucsrb, int expected)
    {
        var (cpu, usart) = Create();
        cpu.WriteData(UCSR0C, ucsrc);
        if (0 != ucsrb)
        {
            cpu.WriteData(UCSR0B, ucsrb);
        }
        Assert.Equal(expected, usart.BitsPerChar);
    }

    [Fact(DisplayName = "USART bitsPerChar: should call onConfigurationChange when bitsPerChar change")]
    public void ConfigurationChangeOnBitsPerChar()
    {
        var (cpu, usart) = Create();
        int calls = 0;
        usart.OnConfigurationChange = () => ++calls;

        cpu.WriteData(UCSR0C, UCSZ0 | UCSZ1);
        Assert.NotEqual(0, calls);

        calls = 0;
        cpu.WriteData(UCSR0B, UCSZ2);
        Assert.NotEqual(0, calls);

        calls = 0;
        cpu.WriteData(UCSR0B, UCSZ2);
        Assert.Equal(0, calls);
    }

    [Fact(DisplayName = "USART stopBits: should return 1 when USBS = 0")]
    public void OneStopBit() => Assert.Equal(1, Create().Usart.StopBits);

    [Fact(DisplayName = "USART stopBits: should return 2 when USBS = 1")]
    public void TwoStopBits()
    {
        var (cpu, usart) = Create();
        cpu.WriteData(UCSR0C, USBS);
        Assert.Equal(2, usart.StopBits);
    }

    [Fact(DisplayName = "USART parityEnabled: should return false when UPM1 = 0")]
    public void ParityDisabled() => Assert.False(Create().Usart.ParityEnabled);

    [Fact(DisplayName = "USART parityEnabled: should return true when UPM1 = 1")]
    public void ParityEnabled()
    {
        var (cpu, usart) = Create();
        cpu.WriteData(UCSR0C, UPM1);
        Assert.True(usart.ParityEnabled);
    }

    [Fact(DisplayName = "USART parityOdd: should return false when UPM0 = 0")]
    public void ParityEven() => Assert.False(Create().Usart.ParityOdd);

    [Fact(DisplayName = "USART parityOdd: should return true when UPM0 = 1")]
    public void ParityOdd()
    {
        var (cpu, usart) = Create();
        cpu.WriteData(UCSR0C, UPM0);
        Assert.True(usart.ParityOdd);
    }

    [Fact(DisplayName = "USART: should invoke onByteTransmit when UDR0 is written to")]
    public void ByteTransmit()
    {
        var (cpu, usart) = Create();
        var bytes = new List<byte>();
        usart.OnByteTransmit = bytes.Add;
        cpu.WriteData(UCSR0B, TXEN);
        cpu.WriteData(UDR0, 0x61);
        Assert.Equal([0x61], bytes);
    }

    [Fact(DisplayName = "USART txEnable/rxEnable: txEnable should equal true when the transitter is enabled")]
    public void TxEnable()
    {
        var (cpu, usart) = Create();
        Assert.False(usart.TxEnable);
        cpu.WriteData(UCSR0B, TXEN);
        Assert.True(usart.TxEnable);
    }

    [Fact(DisplayName = "USART txEnable/rxEnable: rxEnable should equal true when the transitter is enabled")]
    public void RxEnable()
    {
        var (cpu, usart) = Create();
        Assert.False(usart.RxEnable);
        cpu.WriteData(UCSR0B, RXEN);
        Assert.True(usart.RxEnable);
    }

    [Fact(DisplayName = "USART tick(): should trigger data register empty interrupt if UDRE is set")]
    public void UdreInterrupt()
    {
        var (cpu, _) = Create();
        cpu.WriteData(UCSR0B, UDRIE | TXEN);
        cpu.Data[SREG] = 0x80; // SREG: I-------
        cpu.Tick();
        Assert.Equal(PcIntUdre, cpu.PC);
        Assert.Equal(4, cpu.Cycles);  // avr8js: 2; the datasheet's interrupt response time is 4 cycles
        // avr8js: UDRE cleared. The datasheet: the interrupt runs as long as UDRE is set, and only writing UDR clears it.
        Assert.Equal(UDRE, cpu.Data[UCSR0A] & UDRE);
    }

    [Fact(DisplayName = "USART tick(): should trigger data TX Complete interrupt if TXCIE is set")]
    public void TxcInterrupt()
    {
        var (cpu, _) = Create();
        cpu.WriteData(UCSR0B, TXCIE | TXEN);
        cpu.WriteData(UDR0, 0x61);
        cpu.Data[SREG] = 0x80; // SREG: I-------
        cpu.Cycles = 1_000_000;
        cpu.Tick();
        Assert.Equal(PcIntTxc, cpu.PC);
        Assert.Equal(1_000_000 + 4, cpu.Cycles);  // avr8js: 2; the datasheet's interrupt response time is 4 cycles
        Assert.Equal(0, cpu.Data[UCSR0A] & TXC);
    }

    [Fact(DisplayName = "USART tick(): should not trigger data TX Complete interrupt if UDR was not written to")]
    public void NoTxcWithoutWrite()
    {
        var (cpu, _) = Create();
        cpu.WriteData(UCSR0B, TXCIE | TXEN);
        cpu.Data[SREG] = 0x80; // SREG: I-------
        cpu.Tick();
        Assert.Equal(0, cpu.PC);
        Assert.Equal(0, cpu.Cycles);
    }

    [Fact(DisplayName = "USART tick(): should not trigger any interrupt if interrupts are disabled")]
    public void NoInterruptWhenDisabled()
    {
        var (cpu, _) = Create();
        cpu.WriteData(UCSR0B, UDRIE | TXEN);
        cpu.WriteData(UDR0, 0x61);
        cpu.Data[SREG] = 0; // SREG: 0 (disable interrupts)
        cpu.Cycles = 1_000_000;
        cpu.Tick();
        Assert.Equal(0, cpu.PC);
        Assert.Equal(1_000_000, cpu.Cycles);
        Assert.Equal(TXC | UDRE, cpu.Data[UCSR0A]);
    }

    private static List<string> WriteText(string text)
    {
        var (cpu, usart) = Create();
        var lines = new List<string>();
        usart.OnLineTransmit = lines.Add;
        cpu.WriteData(UCSR0B, TXEN);
        foreach (char c in text)
        {
            // avr8js writes without waiting. The datasheet: a write while UDRE is clear is lost, so wait for it.
            while (0 == (cpu.Data[UCSR0A] & UDRE))
            {
                cpu.Cycles += 100;
                cpu.Tick();
            }
            cpu.WriteData(UDR0, (byte)c);
        }
        return lines;
    }

    [Fact(DisplayName = "USART onLineTransmit: should call onLineTransmit with the current line buffer after every newline")]
    public void LineTransmit() => Assert.Equal(["Hello"], WriteText("Hello\n"));

    [Fact(DisplayName = "USART onLineTransmit: should not call onLineTransmit if no newline was received")]
    public void NoLineWithoutNewline() => Assert.Empty(WriteText("Hi"));

    [Fact(DisplayName = "USART onLineTransmit: should clear the line buffer after each call to onLineTransmit")]
    public void LineBufferCleared() => Assert.Equal(["Hi", "there"], WriteText("Hi\nthere\n"));

    [Fact(DisplayName = "USART writeByte: should return false if called when RX is busy")]
    public void WriteByteBusy()
    {
        var (cpu, usart) = Create();
        cpu.WriteData(UCSR0B, RXEN);
        cpu.WriteData(UBRR0L, 103); // baud: 9600
        Assert.True(usart.WriteByte(10));
        Assert.False(usart.WriteByte(10));
        cpu.Tick();
        Assert.False(usart.WriteByte(10));
    }

    [Fact(DisplayName = "USART Integration tests: should set the TXC bit after ~1.04mS when baud rate set to 9600")]
    public void TxcAfterOneCharacter()
    {
        var (cpu, _) = Create();
        cpu.WriteData(UCSR0B, TXEN);
        cpu.WriteData(UBRR0L, 103); // baud: 9600
        cpu.WriteData(UDR0, 0x48); // 'H'
        cpu.Cycles += 16000; // 1ms
        cpu.Tick();
        Assert.Equal(0, cpu.Data[UCSR0A] & TXC);
        cpu.Cycles += 800; // 0.05ms
        cpu.Tick();
        Assert.Equal(TXC, cpu.Data[UCSR0A] & TXC);
    }

    [Fact(DisplayName = "USART Integration tests: should be ready to recieve the next byte after ~1.04ms when baudrate set to 9600")]
    public void ReceiveAfterOneCharacter()
    {
        var (cpu, usart) = Create();
        int rxCompleteCalls = 0;
        usart.OnRxComplete = () => ++rxCompleteCalls;
        cpu.WriteData(UCSR0B, RXEN);
        cpu.WriteData(UBRR0L, 103); // baud: 9600
        Assert.True(usart.WriteByte(0x42));
        cpu.Cycles += 16000; // 1ms
        cpu.Tick();
        Assert.Equal(0, cpu.Data[UCSR0A] & RXC); // byte not received yet
        Assert.True(usart.RxBusy);
        Assert.Equal(0, rxCompleteCalls);
        cpu.Cycles += 800; // 0.05ms
        cpu.Tick();
        Assert.Equal(RXC, cpu.Data[UCSR0A] & RXC);
        Assert.False(usart.RxBusy);
        Assert.Equal(1, rxCompleteCalls);
        Assert.Equal(0x42, cpu.ReadData(UDR0));
        Assert.Equal(0, cpu.ReadData(UDR0));
    }

    // Tests of the datasheet behavior where uBoardSim differs from avr8js.

    [Fact(DisplayName = "USART (datasheet): writing UCSRA does not clear the read-only flags RXC and UDRE")]
    public void UcsraReadOnlyFlagsKept()
    {
        var (cpu, usart) = Create();
        cpu.WriteData(UCSR0B, RXEN);
        Assert.True(usart.WriteByte(0x42, true));
        Assert.Equal(RXC | UDRE, cpu.Data[UCSR0A]);
        cpu.WriteData(UCSR0A, U2X0);
        Assert.Equal(RXC | UDRE | U2X0, cpu.Data[UCSR0A]);
        cpu.WriteData(UCSR0A, RXC | UDRE);
        Assert.Equal(RXC | UDRE, cpu.Data[UCSR0A]);
    }

    [Fact(DisplayName = "USART (datasheet): writing 1 to TXC clears it, and writing 0 leaves it set")]
    public void TxcWriteOneToClear()
    {
        var (cpu, _) = Create();
        cpu.WriteData(UCSR0B, TXEN);
        cpu.WriteData(UDR0, 0x48);
        cpu.Cycles += 20000;
        cpu.Tick();
        Assert.Equal(TXC | UDRE, cpu.Data[UCSR0A]);
        cpu.WriteData(UCSR0A, 0);
        Assert.Equal(TXC | UDRE, cpu.Data[UCSR0A]);
        cpu.WriteData(UCSR0A, TXC);
        Assert.Equal(UDRE, cpu.Data[UCSR0A]);
    }

    [Fact(DisplayName = "USART: a program sends text through UDR0, waiting for UDRE between bytes")]
    public void ProgramSendsText()
    {
        var (program, _, _, _) = TestUtilities.AsmProgram($"""
              ldi r16, 0
              sts {UBRR0H}, r16
              ldi r16, 103        ; 9600 baud at 16 MHz
              sts {UBRR0L}, r16
              ldi r16, {TXEN}
              sts {UCSR0B}, r16
              ldi r17, 0x4F       ; 'O'
              rcall send
              ldi r17, 0x4B       ; 'K'
              rcall send
              ldi r17, 0x0A       ; line feed
              rcall send
              break
            send:
              lds r16, {UCSR0A}
              sbrs r16, 5         ; UDRE
              rjmp send
              sts {UDR0}, r17
              ret
            """);
        var cpu = new AvrCpu(program, new AvrDataSpace());
        var usart = new AvrUsart(cpu, AvrUsartConfigs.Usart0, Freq16MHz);
        var lines = new List<string>();
        usart.OnLineTransmit = lines.Add;
        new TestProgramRunner(cpu, _ => { }).RunUntil(c => TestUtilities.BreakOpcode == c.ProgramWord(c.PC), 20000);
        Assert.Equal(["OK"], lines);

        // The first byte goes to the shift register at once and the second waits in UDR, so the third waits for the
        // first frame to end (104 * 16 * 10 = 16,640 cycles), but not for the second. avr8js held UDRE clear for a
        // character time after every write, so it waited for both.
        Assert.InRange(cpu.Cycles, 16640, 2 * 16640 - 1);
    }

    [Fact(DisplayName = "USART (datasheet): the receive buffer holds two characters, read in the order received")]
    public void ReceiveBufferHoldsTwo()
    {
        var (cpu, usart) = Create();
        cpu.WriteData(UCSR0B, RXEN);
        Assert.True(usart.WriteByte(0x41, true));
        Assert.True(usart.WriteByte(0x42, true));
        Assert.Equal(RXC, cpu.Data[UCSR0A] & RXC);
        Assert.Equal(0x41, cpu.ReadData(UDR0));
        Assert.Equal(RXC, cpu.Data[UCSR0A] & RXC);
        Assert.Equal(0x42, cpu.ReadData(UDR0));
        Assert.Equal(0, cpu.Data[UCSR0A] & RXC);
    }

    [Fact(DisplayName = "USART (datasheet): a third character waits in the shift register and enters the buffer when UDR is read")]
    public void ThirdCharacterWaits()
    {
        var (cpu, usart) = Create();
        cpu.WriteData(UCSR0B, RXEN);
        Assert.True(usart.WriteByte(0x41, true));
        Assert.True(usart.WriteByte(0x42, true));
        Assert.True(usart.WriteByte(0x43, true));
        Assert.Equal(0x41, cpu.ReadData(UDR0));
        Assert.Equal(0x42, cpu.ReadData(UDR0));
        Assert.Equal(RXC, cpu.Data[UCSR0A] & (RXC | DOR));
        Assert.Equal(0x43, cpu.ReadData(UDR0));
        Assert.Equal(0, cpu.Data[UCSR0A] & (RXC | DOR));
    }

    [Fact(DisplayName = "USART (datasheet): a start bit while the buffer is full and a character waits loses it and sets DOR on the next character")]
    public void Overrun()
    {
        var (cpu, usart) = Create();
        cpu.WriteData(UCSR0B, RXEN);
        foreach (byte value in new byte[] { 0x41, 0x42, 0x43, 0x44 })
        {
            Assert.True(usart.WriteByte(value, true));
        }
        Assert.Equal(0, cpu.Data[UCSR0A] & DOR);
        Assert.Equal(0x41, cpu.ReadData(UDR0));
        Assert.Equal(0, cpu.Data[UCSR0A] & DOR); // 0x42 was not preceded by a lost character
        Assert.Equal(0x42, cpu.ReadData(UDR0));
        Assert.Equal(DOR, cpu.Data[UCSR0A] & DOR); // 0x43 was lost before 0x44
        Assert.Equal(0x44, cpu.ReadData(UDR0));
        Assert.Equal(0, cpu.Data[UCSR0A] & (RXC | DOR));
        Assert.True(usart.WriteByte(0x45, true));
        Assert.Equal(RXC, cpu.Data[UCSR0A] & (RXC | DOR)); // DOR marks only the character after the loss
    }

    [Fact(DisplayName = "USART (datasheet): DOR is read only")]
    public void DorReadOnly()
    {
        var (cpu, usart) = Create();
        cpu.WriteData(UCSR0B, RXEN);
        cpu.WriteData(UCSR0A, DOR);
        Assert.Equal(0, cpu.Data[UCSR0A] & DOR);
        foreach (byte value in new byte[] { 0x41, 0x42, 0x43, 0x44 })
        {
            usart.WriteByte(value, true);
        }
        cpu.ReadData(UDR0);
        cpu.ReadData(UDR0);
        cpu.WriteData(UCSR0A, 0);
        Assert.Equal(DOR, cpu.Data[UCSR0A] & DOR);
    }

    [Fact(DisplayName = "USART (datasheet): disabling the receiver flushes the receive buffer")]
    public void DisablingReceiverFlushes()
    {
        var (cpu, usart) = Create();
        cpu.WriteData(UCSR0B, RXEN);
        foreach (byte value in new byte[] { 0x41, 0x42, 0x43 })
        {
            usart.WriteByte(value, true);
        }
        Assert.True(usart.WriteByte(0x44)); // its start bit loses 0x43, which waits in the shift register
        cpu.WriteData(UCSR0B, 0);
        Assert.Equal(0, cpu.Data[UCSR0A] & (RXC | DOR));
        Assert.False(usart.RxBusy); // 0x44 was abandoned
        cpu.WriteData(UCSR0B, RXEN);
        Assert.Equal(0, cpu.Data[UCSR0A] & RXC);
        Assert.Equal(0, cpu.ReadData(UDR0));
        Assert.True(usart.WriteByte(0x45, true));
        Assert.Equal(0, cpu.Data[UCSR0A] & DOR); // the lost character was flushed too
        Assert.Equal(0x45, cpu.ReadData(UDR0));
        cpu.Cycles += 20000;
        cpu.Tick();
        Assert.Equal(0, cpu.Data[UCSR0A] & RXC); // 0x44 never arrives
    }

    [Fact(DisplayName = "USART (datasheet): writing UCSRB with the receiver still enabled leaves the received character")]
    public void RewritingUcsrbKeepsCharacter()
    {
        var (cpu, usart) = Create();
        cpu.WriteData(UCSR0B, RXEN);
        Assert.True(usart.WriteByte(0x41, true));
        cpu.WriteData(UCSR0B, RXEN | TXEN);
        Assert.Equal(RXC, cpu.Data[UCSR0A] & RXC);
        Assert.Equal(0x41, cpu.ReadData(UDR0));
    }

    [Fact(DisplayName = "USART (datasheet): RXB8 is read only")]
    public void Rxb8ReadOnly()
    {
        var (cpu, _) = Create();
        cpu.WriteData(UCSR0B, RXEN | RXB8);
        Assert.Equal(RXEN, cpu.Data[UCSR0B]);
    }
}
