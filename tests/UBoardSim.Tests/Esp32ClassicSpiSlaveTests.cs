// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using ClassicEsp32 = UBoardSim.Esp32.Classic.Esp32;

namespace UBoardSim.Tests;

/// <summary>
/// The classic ESP32's SPI3 as a slave of its SPI2, on the pads (ESP32 Technical Reference Manual chapter 20), with the registers as
/// ESP-IDF v5.1.4's spi_slave driver sets them. SPI2 has its IO_MUX pads, CLK on GPIO14, D on GPIO13, and CS0 on GPIO15; SPI3 takes them
/// through the GPIO matrix and answers on GPIO4, which SPI2's Q takes through it too.
/// </summary>
public class Esp32ClassicSpiSlaveTests
{
    const uint Master = 0x3FF6_4000, Slave = 0x3FF6_5000, Gpio = 0x3FF4_4000, IoMux = 0x3FF4_9000, ClockConfig = 0x3FF4_8070,
        DmaChannels = 0x3FF0_05A8, Ram = 0x3FFB_0000;
    const uint Command = 0x00, Address = 0x04, Control = 0x08, Control2 = 0x14, Clock = 0x18, User = 0x1C, User1 = 0x20, User2 = 0x24, MosiLength = 0x28,
        MisoLength = 0x2C, Status = 0x30, Pins = 0x34, SlaveControl = 0x38, Slave1 = 0x3C, Slave2 = 0x40, SendLength = 0x48, KeepLength = 0x4C,
        BitCount = 0x64, Data = 0x80, OutLink = 0x104, InLink = 0x108, DmaRaw = 0x114;
    const uint Go = 1u << 18, FullDuplex = 1, Setup = 1u << 5, Hold = 1u << 4, InEdge = 1u << 6, OutEdge = 1u << 7, Miso = 1u << 28, Mosi = 1u << 27;
    const uint Done = 1u << 4, DoneEnable = 1u << 9, IsSlave = 1u << 30;
    const int Clk = 14, D = 13, Cs = 15, Answer = 4;

    readonly ClassicEsp32 chip = new();

    public Esp32ClassicSpiSlaveTests()
    {
        Write(ClockConfig, 1u << 27);
        foreach (uint mux in new[] { 0x30u, 0x38u, 0x3Cu }) Write(IoMux + mux, 1u << 12 | 1u << 9);
        Write(IoMux + 0x48, 2u << 12 | 1u << 9);
        foreach (var (signal, pin) in new[] { (63, Clk), (65, D), (68, Cs), (9, Answer) }) Route(signal, (uint)pin);
        Write(Gpio + 0x530 + 4 * Answer, 64);
        Write(Master + Clock, 1u << 18 | 9u << 12 | 4u << 6 | 9);              // 4 MHz
        Write(Master + MosiLength, 31);
        Write(Master + MisoLength, 31);
    }

    void Write(uint address, uint value) => chip.Bus.Write32(address, value);

    uint Read(uint address) => chip.Bus.Read32(address);

    void Route(int signal, uint pin) => Write(Gpio + 0x130 + 4 * (uint)signal, pin | 1u << 7);

    /// <summary>Lets time pass as the chip does, from one event to the next.</summary>
    void Pass(ulong cycles)
    {
        while (0 < cycles)
        {
            ulong step = Math.Clamp(chip.Bus.Peripherals.CyclesUntilDeadline() ?? cycles, 1, cycles);
            chip.Bus.Peripherals.Tick(step);
            cycles -= step;
        }
    }

    void SendFromMaster()
    {
        Write(Master + Command, Go);
        Pass(100_000);
        Assert.Equal(0u, Read(Master + Command) & Go);
    }

    /// <summary>Table 20.4-1's registers for the master and, as spi_ll_slave_set_mode writes them, Table 20.4-2's for the slave.</summary>
    void SetMode(int mode, bool dma)
    {
        bool idleHigh = 2 <= mode, outEdge = mode is 1 or 2;
        Write(Master + Pins, 6 | (idleHigh ? 1u << 29 : 0));
        Write(Master + User, FullDuplex | Mosi | Miso | Setup | Hold | (outEdge ? OutEdge : 0));
        Write(Master + Control2, 1u << 4 | (outEdge ? 1u : 2u) << 16);
        var (idle, edge, misoMode, misoCount, mosiMode, mosiCount) = (mode, dma) switch
        {
            (0, false) => (1u, 0u, 0u, 0u, 2u, 2u), (0, true) => (0u, 1u, 0u, 2u, 0u, 3u), (1, _) => (1u, 1u, 2u, 0u, 0u, 0u),
            (2, false) => (0u, 1u, 0u, 0u, 1u, 2u), (2, true) => (1u, 0u, 0u, 2u, 0u, 3u), _ => (0u, 0u, 1u, 0u, 0u, 0u),
        };
        Write(Slave + SlaveControl, IsSlave | 1u << 29 | DoneEnable);
        Write(Slave + Clock, 0);
        Write(Slave + Control, 0);
        Write(Slave + Pins, idle << 29);
        Write(Slave + User, FullDuplex | Mosi | Miso | (0 != edge ? InEdge : 0));
        Write(Slave + Control2, misoMode << 16 | misoCount << 18 | mosiMode << 21 | mosiCount << 23);
    }

    void Arm(uint bits)
    {
        Write(Slave + SendLength, bits - 1);
        Write(Slave + KeepLength, bits - 1);
        Write(Slave + SlaveControl, Read(Slave + SlaveControl) & ~Done);
        Write(Slave + Command, Go);
    }

    bool Interrupted => 0 != (chip.Bus.Peripherals.SourceStatus(0)[0] & 1u << 31);

    [Theory(DisplayName = "ESP32: SPI3 as a slave, set as ESP-IDF's driver sets it, exchanges data with SPI2 in each of the four modes, from its buffer or by DMA")]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    public void Modes(int mode, bool dma)
    {
        SetMode(mode, dma);
        Write(Master + Data, 0x8142_3CA5);
        const uint reply = 0x1E77_90C3;
        if (dma)
        {
            Write(DmaChannels, 1u << 4);
            Write(Ram, 4 | 4u << 12 | 3u << 30);
            Write(Ram + 4, Ram + 0x40);
            Write(Ram + 0x20, 4 | 1u << 31);
            Write(Ram + 0x24, Ram + 0x60);
            Write(Ram + 0x40, reply);
            Write(Slave + OutLink, Ram & 0xFFFFF | 1u << 29);
            Write(Slave + InLink, Ram + 0x20 & 0xFFFFF | 1u << 29);
        }
        else Write(Slave + Data, reply);
        Arm(32);
        Assert.False(Interrupted);
        Assert.Null(chip.Bus.Peripherals.Gpio.Driven(Answer));
        SendFromMaster();
        // A master that samples as the clock's edge comes reads a slave that answers half a cycle early, in DMA's modes 0 and 2.
        Assert.Equal(reply, Read(Master + Data));
        Assert.Equal(0x8142_3CA5u, Read(dma ? Ram + 0x60 : Slave + Data));
        Assert.Equal(31u, Read(Slave + BitCount));
        Assert.Equal(0u, Read(Slave + Command) & Go);
        Assert.Equal(Done, Read(Slave + SlaveControl) & 0x1F);
        Assert.True(Interrupted);
        Assert.Null(chip.Bus.Peripherals.Gpio.Driven(Answer));
        if (!dma) return;
        // The descriptor is back with its length and EOF, and the links' interrupts are raised.
        Assert.Equal(4u | 4u << 12 | 1u << 30, Read(Ram + 0x20));
        Assert.Equal(1u << 3 | 1u << 5 | 7u << 6, Read(Slave + DmaRaw));
    }

    [Fact(DisplayName = "ESP32: a slave counts the bits of a short SPI transaction, keeps no more than its length of a long one, and takes none it was not armed for")]
    public void Lengths()
    {
        SetMode(1, false);
        Write(Master + Data, 0x4433_2211);
        Write(Master + MosiLength, 15);
        Write(Master + MisoLength, 15);
        Write(Slave + Data, 0xFFFF_FFFF);
        Arm(32);
        SendFromMaster();
        Assert.Equal(16u, Read(Slave + BitCount));
        Assert.Equal(0xFFFF_2211u, Read(Slave + Data));

        SendFromMaster();
        Assert.Equal(1ul, chip.Bus.Peripherals.Spi[1].Transfers);

        Write(Master + MosiLength, 31);
        Write(Master + Data, 0x4433_2211);
        Arm(8);
        SendFromMaster();
        Assert.Equal(7u, Read(Slave + BitCount));
        Assert.Equal(0xFFFF_2211u, Read(Slave + Data));
        // The counter of operations, and one interrupt a program clears.
        Assert.Equal(2u, Read(Slave + SlaveControl) >> 23 & 0xF);
        Write(Slave + SlaveControl, Read(Slave + SlaveControl) & ~Done);
        Assert.False(Interrupted);
    }

    [Fact(DisplayName = "ESP32: a slave's DMA stores whole words, and keeps the descriptor of an SPI transaction that chip select cuts short until its channel is reset")]
    public void ShortDma()
    {
        SetMode(3, true);
        Write(DmaChannels, 2u << 4);
        Write(Ram + 0x20, 8 | 1u << 31);
        Write(Ram + 0x24, Ram + 0x60);
        Write(Ram + 0x60, 0);
        Write(Ram + 0x64, 0);
        Write(Slave + InLink, Ram + 0x20 & 0xFFFFF | 1u << 29);
        Write(Master + Data, 0x4433_2211);
        Write(Master + Data + 4, 0x8877_6655);
        Write(Master + MosiLength, 47);
        Arm(64);
        SendFromMaster();
        Assert.Equal(48u, Read(Slave + BitCount));
        Assert.Equal(0x4433_2211u, Read(Ram + 0x60));
        Assert.Equal(0u, Read(Ram + 0x64));
        Assert.Equal(1u << 31, Read(Ram + 0x20) & 1u << 31);
        Assert.Equal(0u, Read(Slave + DmaRaw) & 1u << 5);
    }

    [Fact(DisplayName = "ESP32: a half-duplex slave answers Table 20.3-1's commands, with an address, dummy cycles, the status register, and an interrupt for each")]
    public void HalfDuplex()
    {
        SetMode(1, false);
        Write(Master + User, 1u << 31 | 1u << 30 | Mosi | Setup | Hold | OutEdge);
        Write(Slave + User, InEdge | Mosi | Miso);
        Write(Slave + SlaveControl, IsSlave | 3u << 28 | 0xFu << 5);
        Write(Slave + User2, 7u << 28);
        Write(Slave + Slave1, 15u << 27 | 1u << 25 | 7u << 10 | 7u << 4 | 1);
        Write(Slave + Slave2, 3u << 16);
        Write(Master + User1, 7u << 26);
        Write(Master + Address, 0);

        // 2 writes the buffer.
        Write(Master + User2, 7u << 28 | 2);
        Write(Master + Data, 0xCAFE_F00D);
        Arm(32);
        SendFromMaster();
        Assert.Equal(0xCAFE_F00Du, Read(Slave + Data));
        Assert.Equal(Done | 2, Read(Slave + SlaveControl) & 0x1F);
        Assert.Equal(2u, Read(Slave + SlaveControl) >> 17 & 7);
        Assert.True(Interrupted);

        // 3 reads it, after four dummy cycles.
        Write(Master + User, 1u << 31 | 1u << 30 | 1u << 29 | Miso | Setup | Hold | OutEdge);
        Write(Master + User1, 7u << 26 | 3);
        Write(Master + User2, 7u << 28 | 3);
        Write(Master + Data, 0);
        Write(Slave + SlaveControl, Read(Slave + SlaveControl) & ~0x1Fu);
        Arm(32);
        SendFromMaster();
        Assert.Equal(0xCAFE_F00Du, Read(Master + Data));
        Assert.Equal(Done | 1, Read(Slave + SlaveControl) & 0x1F);

        // 1 writes the 16 bits of the status register, and 4 reads them back.
        Write(Master + User, 1u << 31 | Mosi | Setup | Hold | OutEdge);
        Write(Master + User2, 7u << 28 | 1);
        Write(Master + MosiLength, 15);
        Write(Master + Data, 0x5AA5);
        Write(Slave + SlaveControl, Read(Slave + SlaveControl) & ~0x1Fu);
        Arm(32);
        SendFromMaster();
        Assert.Equal(0x5AA5u, Read(Slave + Status));
        Assert.Equal(Done | 8, Read(Slave + SlaveControl) & 0x1F);
        Write(Master + User, 1u << 31 | Miso | Setup | Hold | OutEdge);
        Write(Master + User2, 7u << 28 | 4);
        Write(Master + MisoLength, 15);
        Write(Master + Data, 0);
        Write(Slave + SlaveControl, Read(Slave + SlaveControl) & ~0x1Fu);
        Arm(32);
        SendFromMaster();
        Assert.Equal(0x5AA5u, Read(Master + Data));
        Assert.Equal(Done | 4, Read(Slave + SlaveControl) & 0x1F);
    }
}
