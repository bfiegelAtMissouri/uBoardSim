// SPDX-License-Identifier: MIT
// Ported from avr8js, src/peripherals/spi.spec.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Core.Boards;
using UBoardSim.Components;
using UBoardSim.Avr;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Tests;

public class SpiTests
{
    private const long Freq16MHz = 16_000_000;

    // CPU registers
    private const int R17 = 17;
    private const int SREG = 95;

    // SPI registers
    private const int SPCR = 0x4C, SPSR = 0x4D, SPDR = 0x4E;

    // Register bit names (datasheet SPCR and SPSR descriptions)
    private const byte SPR0 = 1;
    private const byte SPR1 = 2;
    private const byte CPHA = 4;
    private const byte CPOL = 8;
    private const byte MSTR = 0x10;
    private const byte DORD = 0x20;
    private const byte SPE = 0x40;
    private const byte SPIE = 0x80;
    private const byte WCOL = 0x40;
    private const byte SPIF = 0x80;
    private const byte SPI2X = 1;

    private static (AvrCpu Cpu, AvrSpi Spi) Create()
    {
        var cpu = new AvrCpu(new ushort[1024], new AvrDataSpace());
        return (cpu, new AvrSpi(cpu, AvrSpiConfigs.Spi0, Freq16MHz));
    }

    [Fact(DisplayName = "SPI: should correctly calculate the frequency based on SPCR/SPST values")]
    public void Frequency()
    {
        var (cpu, spi) = Create();

        // Standard SPI speed:
        cpu.WriteData(SPSR, 0);
        cpu.WriteData(SPCR, 0);
        Assert.Equal(Freq16MHz / 4, spi.SpiFrequency);
        cpu.WriteData(SPCR, SPR0);
        Assert.Equal(Freq16MHz / 16, spi.SpiFrequency);
        cpu.WriteData(SPCR, SPR1);
        Assert.Equal(Freq16MHz / 64, spi.SpiFrequency);
        cpu.WriteData(SPCR, SPR1 | SPR0);
        Assert.Equal(Freq16MHz / 128, spi.SpiFrequency);

        // Double SPI speed:
        cpu.WriteData(SPSR, SPI2X);
        cpu.WriteData(SPCR, 0);
        Assert.Equal(Freq16MHz / 2, spi.SpiFrequency);
        cpu.WriteData(SPCR, SPR0);
        Assert.Equal(Freq16MHz / 8, spi.SpiFrequency);
        cpu.WriteData(SPCR, SPR1);
        Assert.Equal(Freq16MHz / 32, spi.SpiFrequency);
        cpu.WriteData(SPCR, SPR1 | SPR0);
        Assert.Equal(Freq16MHz / 64, spi.SpiFrequency);
    }

    [Fact(DisplayName = "SPI: should correctly report the data order (MSB/LSB first), based on SPCR value")]
    public void DataOrder()
    {
        var (cpu, spi) = Create();
        cpu.WriteData(SPCR, 0);
        Assert.Equal(SpiDataOrder.MsbFirst, spi.DataOrder);
        cpu.WriteData(SPCR, DORD);
        Assert.Equal(SpiDataOrder.LsbFirst, spi.DataOrder);
    }

    // The avr8js test gives CPOL as 4 and CPHA as 8, the reverse of the datasheet, so it passes with a mode formula
    // that is also reversed. With the datasheet bit values, mode 1 is CPHA only and mode 2 is CPOL only.
    [Fact(DisplayName = "SPI: should correctly report the SPI mode, based on SPCR value")]
    public void SpiMode()
    {
        var (cpu, spi) = Create();
        cpu.WriteData(SPCR, 0);
        Assert.Equal(0, spi.SpiMode);
        cpu.WriteData(SPCR, CPHA);
        Assert.Equal(1, spi.SpiMode);
        cpu.WriteData(SPCR, CPOL);
        Assert.Equal(2, spi.SpiMode);
        cpu.WriteData(SPCR, CPOL | CPHA);
        Assert.Equal(3, spi.SpiMode);
    }

    [Fact(DisplayName = "SPI: should indicate slave/master operation, based on SPCR value")]
    public void Master()
    {
        var (cpu, spi) = Create();
        Assert.False(spi.IsMaster);
        cpu.WriteData(SPCR, MSTR);
        Assert.True(spi.IsMaster);
    }

    /// <summary>A device that is always selected, on the pins of an SPI: it answers one byte and keeps what it gets.</summary>
    private sealed class Device : ISpiDevice
    {
        public readonly List<byte> Received = [];

        public byte Answer { get; init; } = 0x5B;

        public bool Selected => true;

        public byte? Outgoing => Answer;

        public void Receive(byte mosi) => Received.Add(mosi);
    }

    /// <summary>Port B with SCK and MOSI as outputs and SS high, and a device on it.</summary>
    private static Device Attach(AvrCpu cpu, Func<AvrSpi> spi, byte answer = 0x5B)
    {
        var port = new AvrIoPort(cpu, AvrPortConfigs.PortB);
        port.SetPin(2, true); // SS high: a master with SS a low input leaves master mode
        cpu.WriteData(0x24, 0x2C); // DDRB
        var device = new Device { Answer = answer };
        new AvrSpiBus(spi()).AddDevice(device);
        return device;
    }

    [Fact(DisplayName = "SPI: writing SPDR sends the byte to a device on the pins and reads the one it answers")]
    public void OnByteCalled()
    {
        var (cpu, spi) = Create();
        var device = Attach(cpu, () => spi);
        cpu.WriteData(SPCR, SPE | MSTR);
        cpu.WriteData(SPDR, 0x8F);
        cpu.Cycles += 32;
        cpu.Tick();
        Assert.Equal([0x8F], device.Received);
        Assert.Equal(0x5B, cpu.ReadData(SPDR));
    }

    [Fact(DisplayName = "SPI: should ignore SPDR writes when the SPE bit in SPCR is clear")]
    public void IgnoredWhenDisabled()
    {
        var (cpu, spi) = Create();
        var device = Attach(cpu, () => spi);
        cpu.WriteData(SPCR, MSTR);
        cpu.WriteData(SPDR, 0x8F);
        cpu.Cycles += 1000;
        cpu.Tick();
        Assert.Empty(device.Received);
    }

    // Based on the code example in the datasheet section "SPI - Serial Peripheral Interface".
    private static readonly string MasterTransmitProgram = $"""
          ; register addresses
          _REPLACE SPCR, {SPCR - 0x20}
          _REPLACE SPDR, {SPDR - 0x20}
          _REPLACE SPSR, {SPSR - 0x20}
          _REPLACE DDR_SPI, 0x4 ; PORTB

          SPI_MasterInit:
            ; Set MOSI and SCK output, all others input
            LDI r17, 0x28
            OUT DDR_SPI, r17

            ; Enable SPI, Master, set clock rate fck/16
            LDI r17, 0x51   ; (1<<SPE)|(1<<MSTR)|(1<<SPR0)
            OUT SPCR, r17

          SPI_MasterTransmit:
            LDI r16, 0xb8 ; byte to transmit
            OUT SPDR, r16

          Wait_Transmit:
            IN r16, SPSR
            SBRS r16, 7
            RJMP Wait_Transmit

          ; Now read the result into r17
            IN r17, SPDR
            BREAK
        """;

    [Fact(DisplayName = "SPI: should transmit a byte successfully (integration)")]
    public void TransmitIntegration()
    {
        var (program, _, _, _) = TestUtilities.AsmProgram(MasterTransmitProgram);
        var cpu = new AvrCpu(program, new AvrDataSpace());
        var spi = new AvrSpi(cpu, AvrSpiConfigs.Spi0, Freq16MHz);

        var device = Attach(cpu, () => spi);

        var runner = new TestProgramRunner(cpu, _ => { });
        runner.RunToBreak();

        // 16 cycles per clock * 8 bits = 128
        Assert.True(cpu.Cycles >= 128);
        Assert.Equal([0xB8], device.Received);
        Assert.Equal(0x5B, cpu.Data[R17]);
    }

    [Fact(DisplayName = "SPI: should set the WCOL bit in SPSR if writing to SPDR while SPI is already transmitting")]
    public void WriteCollision()
    {
        var (cpu, _) = Create();
        cpu.WriteData(SPCR, SPE | MSTR);
        cpu.WriteData(SPDR, 0x50);
        cpu.Tick();
        Assert.Equal(0, cpu.ReadData(SPSR) & WCOL);

        cpu.WriteData(SPDR, 0x51);
        Assert.Equal(WCOL, cpu.ReadData(SPSR) & WCOL);
    }

    [Fact(DisplayName = "SPI: should clear the SPIF bit and fire an interrupt when SPI transfer completes")]
    public void InterruptOnComplete()
    {
        var (cpu, _) = Create();
        cpu.WriteData(SPCR, SPE | SPIE | MSTR);
        cpu.WriteData(SPDR, 0x50);
        cpu.Data[SREG] = 0x80; // SREG: I-------

        // At this point, write shouldn't be complete yet
        cpu.Cycles += 10;
        cpu.Tick();
        Assert.Equal(0, cpu.PC);

        // 100 cycles later, it should (8 bits * 8 cycles per bit = 64).
        cpu.Cycles += 100;
        cpu.Tick();
        Assert.Equal(0, cpu.Data[SPSR] & SPIF);
        Assert.Equal(0x22, cpu.PC); // SPI Ready interrupt
    }

    [Fact(DisplayName = "SPI: should fire a pending SPI interrupt when SPIE flag is set")]
    public void PendingInterrupt()
    {
        var (cpu, _) = Create();
        cpu.WriteData(SPCR, SPE | MSTR);
        cpu.WriteData(SPDR, 0x50);
        cpu.Data[SREG] = 0x80; // SREG: I-------

        // Wait for transfer to complete (8 bits * 8 cycles per bit = 64).
        cpu.Cycles += 64;
        cpu.Tick();

        Assert.Equal(SPIF, cpu.Data[SPSR] & SPIF);
        Assert.Equal(0, cpu.PC); // Interrupt not taken (yet)

        // Enable the interrupt (SPIE)
        cpu.WriteData(SPCR, SPE | MSTR | SPIE);
        cpu.Tick();
        Assert.Equal(0x22, cpu.PC); // SPI Ready interrupt
        Assert.Equal(0, cpu.Data[SPSR] & SPIF);
    }

    [Fact(DisplayName = "SPI: should should only update SPDR when tranfer finishes (double buffering)")]
    public void DoubleBuffering()
    {
        var (cpu, spi) = Create();
        Attach(cpu, () => spi, 0x88);

        cpu.WriteData(SPCR, SPE | MSTR);
        cpu.WriteData(SPDR, 0x8F);

        cpu.Cycles = 10;
        cpu.Tick();
        Assert.Equal(0, cpu.ReadData(SPDR));

        cpu.Cycles = 32; // 4 cycles per bit * 8 bits = 32
        cpu.Tick();
        Assert.Equal(0x88, cpu.ReadData(SPDR));
    }

    // Tests of the datasheet behavior where uBoardSim differs from avr8js.

    [Fact(DisplayName = "SPI (datasheet): SPIF and WCOL are read only; writing SPSR changes only SPI2X")]
    public void StatusFlagsReadOnly()
    {
        var (cpu, _) = Create();
        cpu.WriteData(SPSR, SPIF | WCOL | SPI2X);
        Assert.Equal(SPI2X, cpu.Data[SPSR]);

        cpu.WriteData(SPCR, SPE | MSTR);
        cpu.WriteData(SPDR, 0x50);
        cpu.WriteData(SPDR, 0x51); // collision
        cpu.Cycles += 64;
        cpu.Tick();
        Assert.Equal(SPIF | WCOL | SPI2X, cpu.Data[SPSR]);
        cpu.WriteData(SPSR, 0);
        Assert.Equal(SPIF | WCOL, cpu.Data[SPSR]);
    }

    [Fact(DisplayName = "SPI (datasheet): reading SPSR with SPIF set, then reading SPDR, clears SPIF")]
    public void SpifClearedByStatusReadThenDataRead()
    {
        var (program, _, _, _) = TestUtilities.AsmProgram(MasterTransmitProgram);
        var cpu = new AvrCpu(program, new AvrDataSpace());
        var spi = new AvrSpi(cpu, AvrSpiConfigs.Spi0, Freq16MHz);
        Attach(cpu, () => spi);
        new TestProgramRunner(cpu, _ => { }).RunToBreak();
        Assert.Equal(0x5B, cpu.Data[R17]);
        Assert.Equal(0, cpu.Data[SPSR] & SPIF);
    }

    [Fact(DisplayName = "SPI (datasheet): reading SPDR without first reading SPSR leaves SPIF set")]
    public void SpifKeptWithoutStatusRead()
    {
        var (cpu, spi) = Create();
        Attach(cpu, () => spi);
        cpu.WriteData(SPCR, SPE | MSTR);
        cpu.WriteData(SPDR, 0x50);
        cpu.Cycles += 64;
        cpu.Tick();
        Assert.Equal(0x5B, cpu.ReadData(SPDR));
        Assert.Equal(SPIF, cpu.Data[SPSR] & SPIF);

        Assert.Equal(SPIF, cpu.ReadData(SPSR) & SPIF);
        cpu.ReadData(SPDR);
        Assert.Equal(0, cpu.Data[SPSR] & SPIF);
    }

    [Fact(DisplayName = "SPI (datasheet): reading SPSR with WCOL set, then writing SPDR, clears WCOL and SPIF")]
    public void WcolClearedByStatusReadThenDataWrite()
    {
        var (cpu, spi) = Create();
        var device = Attach(cpu, () => spi);
        cpu.WriteData(SPCR, SPE | MSTR);
        cpu.WriteData(SPDR, 0x50);
        cpu.WriteData(SPDR, 0x51); // collision: ignored, sets WCOL
        cpu.Cycles += 64;
        cpu.Tick();
        Assert.Equal(SPIF | WCOL, cpu.ReadData(SPSR));
        cpu.WriteData(SPDR, 0x52);
        Assert.Equal(0, cpu.Data[SPSR] & (SPIF | WCOL));
        cpu.Cycles += 64;
        cpu.Tick();
        Assert.Equal([0x50, 0x52], device.Received);
    }
}
