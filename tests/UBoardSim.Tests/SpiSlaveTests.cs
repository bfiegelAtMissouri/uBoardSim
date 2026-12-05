// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;
using UBoardSim.Core.Assembler;
using UBoardSim.Core.Boards;

namespace UBoardSim.Tests;

/// <summary>
/// The SPI in slave mode, driven by the <see cref="SpiMaster"/> part. References: ATmega328P datasheet section "SPI -
/// Serial Peripheral Interface" (subsections "SS Pin Functionality" and "Data Modes", table "SPI Pin Overrides").
/// </summary>
public class SpiSlaveTests
{
    private const int SPSR = 0x4D, SPDR = 0x4E;
    private const byte SPIF = 0x80, WCOL = 0x40;

    private static ArduinoUno Load(string source)
    {
        var uno = new ArduinoUno();
        var result = AvrAssembler.Assemble(source);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        uno.LoadProgram(result.ToBinary());
        return uno;
    }

    /// <summary>
    /// A slave that sends 0xB1, stores the byte received in r20, sends 0x3C, stores the next byte received in r21, and
    /// stops. MISO (PB4) is an output.
    /// </summary>
    private static string SlaveProgram(int spcr) => $"""
              ldi r16, 0x10
              out 0x04, r16       ; DDRB: MISO an output
              ldi r16, {spcr}
              out 0x2C, r16       ; SPCR
              ldi r16, 0xB1
              out 0x2E, r16       ; SPDR: the first byte to send
        first:
              in r16, 0x2D        ; SPSR
              sbrs r16, 7         ; SPIF
              rjmp first
              in r20, 0x2E        ; SPDR: the byte received
              ldi r16, 0x3C
              out 0x2E, r16
        second:
              in r16, 0x2D
              sbrs r16, 7
              rjmp second
              in r21, 0x2E
        done:
              rjmp done
        """;

    /// <summary>A slave that never writes SPDR: it stores each byte received in r20, and counts the bytes in r22.</summary>
    private const string PassiveSlaveProgram = """
              ldi r16, 0x10
              out 0x04, r16       ; DDRB: MISO an output
              ldi r16, 0x40
              out 0x2C, r16       ; SPCR: SPE, slave, mode 0
              clr r22
        wait:
              in r16, 0x2D
              sbrs r16, 7
              rjmp wait
              in r20, 0x2E
              inc r22
              rjmp wait
        """;

    private static (ArduinoUno Uno, IDigitalPin Sck, IDigitalPin Mosi, IDigitalPin Ss) Pins(ArduinoUno uno)
    {
        IBoard board = uno;
        return (uno, board.Pin("D13"), board.Pin("D11"), board.Pin("D10"));
    }

    [Theory(DisplayName = "SPI slave: bytes are exchanged with the master in each SPI mode and bit order")]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(0, true)]
    [InlineData(3, true)]
    public void ExchangesBytes(int mode, bool lsbFirst)
    {
        int spcr = 0x40 | (lsbFirst ? 0x20 : 0) | (mode << 2); // SPE, DORD, CPOL and CPHA
        var uno = Load(SlaveProgram(spcr));
        IBoard board = uno;
        var master = new SpiMaster(board, board.Pin("D13"), board.Pin("D11"), board.Pin("D12"), board.Pin("D10"),
            mode, 250_000, lsbFirst);
        uno.RunMilliseconds(0.1);
        byte[]? reply = null;
        master.Transfer([0x9A, 0x6D], bytes => reply = bytes);
        uno.RunMilliseconds(0.2);
        Assert.Equal(0x9A, uno.Cpu.Data[20]);
        Assert.Equal(0x6D, uno.Cpu.Data[21]);
        Assert.Equal([0xB1, 0x3C], reply);
        Assert.False(master.Busy);
    }

    [Fact(DisplayName = "SPI slave: without a new byte in SPDR, the slave sends back the byte it last received")]
    public void SendsBackReceivedByte()
    {
        var uno = Load(PassiveSlaveProgram);
        IBoard board = uno;
        var master = new SpiMaster(board, board.Pin("D13"), board.Pin("D11"), board.Pin("D12"), board.Pin("D10"),
            clockHz: 250_000);
        uno.RunMilliseconds(0.1);
        master.Transfer([0x12, 0x34]);
        uno.RunMilliseconds(0.2);
        Assert.Equal([0x00, 0x12], master.Received);
        Assert.Equal(0x34, uno.Cpu.Data[20]);
        Assert.Equal(2, uno.Cpu.Data[22]);
    }

    [Fact(DisplayName = "SPI slave: SS going high discards a partly received byte")]
    public void SsHighDiscardsPartialByte()
    {
        var (uno, sck, mosi, ss) = Pins(Load(PassiveSlaveProgram));
        sck.Apply(false);
        ss.Apply(true);
        uno.RunMilliseconds(0.1);
        ss.Apply(false);
        mosi.Apply(true);
        for (int pulse = 0; 3 > pulse; ++pulse)
        {
            uno.RunCycles(20);
            sck.Apply(true);
            uno.RunCycles(20);
            sck.Apply(false);
        }
        uno.RunCycles(20);
        ss.Apply(true);
        uno.RunCycles(20);
        var master = new SpiMaster(uno, sck, mosi, ((IBoard)uno).Pin("D12"), ss, clockHz: 250_000);
        master.Transfer([0x5A]);
        uno.RunMilliseconds(0.1);
        Assert.Equal(0x5A, uno.Cpu.Data[20]);
        Assert.Equal(1, uno.Cpu.Data[22]);
    }

    [Fact(DisplayName = "SPI slave: SCK is ignored while SS is high")]
    public void IgnoresClockWhileDeselected()
    {
        var (uno, sck, mosi, ss) = Pins(Load(PassiveSlaveProgram));
        sck.Apply(false);
        ss.Apply(true);
        mosi.Apply(true);
        uno.RunMilliseconds(0.1);
        for (int pulse = 0; 8 > pulse; ++pulse)
        {
            sck.Apply(true);
            uno.RunCycles(20);
            sck.Apply(false);
            uno.RunCycles(20);
        }
        Assert.Equal(0, uno.Cpu.Data[22]);
        Assert.Equal(0, uno.Cpu.Data[SPSR] & SPIF);
    }

    [Fact(DisplayName = "SPI slave: MISO is an input while SS is high, and follows DDRB while SS is low")]
    public void MisoDirection()
    {
        var uno = Load("""
              ldi r16, 0x10
              out 0x04, r16       ; DDRB: MISO an output
              ldi r16, 0x40
              out 0x2C, r16       ; SPCR: SPE, slave, mode 0
              ldi r16, 0x80
              out 0x2E, r16       ; SPDR: the first bit sent is 1
        idle:
              rjmp idle
        """);
        IBoard board = uno;
        var ss = board.Pin("D10");
        var miso = board.Pin("D12");
        ss.Apply(true);
        uno.RunCycles(20);
        Assert.Equal(PinDrive.Input, miso.Drive);
        ss.Apply(false);
        uno.RunCycles(2);
        Assert.Equal(PinDrive.High, miso.Drive);
        uno.Cpu.WriteData(SPDR, 0x7F); // a new byte to send, while selected: its first bit is 0
        Assert.Equal(PinDrive.Low, miso.Drive);
        uno.Cpu.WriteData(SPDR, 0x80);
        uno.Cpu.WriteData(0x24, 0); // DDRB: MISO an input
        Assert.Equal(PinDrive.Input, miso.Drive);
        uno.Cpu.WriteData(0x24, 0x10);
        ss.Apply(true);
        uno.RunCycles(2);
        Assert.Equal(PinDrive.Input, miso.Drive);
    }

    [Fact(DisplayName = "SPI slave: writing SPDR during a transfer sets WCOL and leaves the byte being sent")]
    public void WriteCollision()
    {
        var (uno, sck, mosi, ss) = Pins(Load("""
              ldi r16, 0x10
              out 0x04, r16       ; DDRB: MISO an output
              ldi r16, 0x40
              out 0x2C, r16       ; SPCR: SPE, slave, mode 0
              ldi r16, 0xC3
              out 0x2E, r16       ; SPDR
        idle:
              rjmp idle
        """));
        IBoard board = uno;
        var miso = board.Pin("D12");
        sck.Apply(false);
        ss.Apply(true);
        mosi.Apply(false);
        uno.RunMilliseconds(0.1);
        ss.Apply(false);
        int sent = 0;
        for (int bit = 0; 8 > bit; ++bit)
        {
            uno.RunCycles(20);
            sent = (sent << 1) | (PinDrive.High == miso.Drive ? 1 : 0);
            sck.Apply(true);
            uno.RunCycles(20);
            sck.Apply(false);
            if (2 == bit)
            {
                uno.Cpu.WriteData(SPDR, 0x00);
            }
        }
        Assert.Equal(0xC3, sent);
        Assert.Equal(WCOL | SPIF, uno.Cpu.Data[SPSR] & (WCOL | SPIF));
    }

    [Fact(DisplayName = "SPI slave: SPIF requests the SPI interrupt when SPIE is set")]
    public void Interrupt()
    {
        var uno = Load("""
              rjmp start
              .org 0x44           ; the SPI interrupt vector, word address 0x22
              rjmp spi
        start:
              ldi r16, 0xC0
              out 0x2C, r16       ; SPCR: SPIE, SPE, slave, mode 0
              clr r22
              sei
        idle:
              rjmp idle
        spi:
              in r20, 0x2E        ; SPDR
              inc r22
              reti
        """);
        IBoard board = uno;
        var master = new SpiMaster(board, board.Pin("D13"), board.Pin("D11"), board.Pin("D12"), board.Pin("D10"),
            clockHz: 250_000);
        uno.RunMilliseconds(0.1);
        master.Transfer([0xE7]);
        uno.RunMilliseconds(0.1);
        Assert.Equal(0xE7, uno.Cpu.Data[20]);
        Assert.Equal(1, uno.Cpu.Data[22]);
    }

    /// <summary>A slave as <see cref="PassiveSlaveProgram"/>, whose wait loop is mostly 1-cycle instructions, so pin
    /// changes, which the simulator applies at instruction boundaries, come on time.</summary>
    private const string NopSlaveProgram = """
              ldi r16, 0x10
              out 0x04, r16       ; DDRB: MISO an output
              ldi r16, 0x40
              out 0x2C, r16       ; SPCR: SPE, slave, mode 0
              clr r22
        wait:
              nop
              nop
              nop
              nop
              nop
              nop
              nop
              nop
              in r16, 0x2D
              sbrs r16, 7
              rjmp wait
              in r20, 0x2E
              inc r22
              rjmp wait
        """;

    [Theory(DisplayName = "SPI slave: SCK high and low periods must be longer than 2 cycles; at f/4 edges are missed")]
    [InlineData(16_000_000 / 6, true)] // 3 cycles high, 3 low
    [InlineData(16_000_000 / 4, false)] // 2 and 2: too short
    public void ClockLimit(int clockHz, bool works)
    {
        var uno = Load(NopSlaveProgram);
        IBoard board = uno;
        var master = new SpiMaster(board, board.Pin("D13"), board.Pin("D11"), board.Pin("D12"), board.Pin("D10"),
            clockHz: clockHz);
        uno.RunMilliseconds(0.1);
        master.Transfer([0xA5]);
        uno.RunMilliseconds(0.1);
        Assert.Equal(works, 1 == uno.Cpu.Data[22] && 0xA5 == uno.Cpu.Data[20]);
        Assert.Equal(works, 0 == uno.Spi!.MissedClockEdges);
    }

    [Fact(DisplayName = "SPI slave: a glitch on SCK counts as one rising edge, and the next rising edge after its missed fall is ignored")]
    public void ClockGlitch()
    {
        var (uno, sck, mosi, ss) = Pins(Load(NopSlaveProgram));
        sck.Apply(false);
        mosi.Apply(true);
        ss.Apply(true);
        uno.RunCycles(100);
        ss.Apply(false);
        uno.RunCycles(20);
        sck.Apply(true);
        sck.Apply(false); // in the same cycle: the fall is missed, so the SPI still sees SCK high
        Assert.Equal(1, uno.Spi!.MissedClockEdges);
        for (int pulse = 0; 7 > pulse; ++pulse)
        {
            uno.RunCycles(20);
            sck.Apply(true);
            uno.RunCycles(20);
            sck.Apply(false);
        }
        uno.RunCycles(50);
        Assert.Equal(0, uno.Cpu.Data[22]); // the glitch and 6 of the 7 pulses: 7 bits
        uno.RunCycles(20);
        sck.Apply(true);
        uno.RunCycles(20);
        sck.Apply(false);
        uno.RunCycles(50);
        Assert.Equal(1, uno.Cpu.Data[22]);
        Assert.Equal(0xFF, uno.Cpu.Data[20]);
    }
}
