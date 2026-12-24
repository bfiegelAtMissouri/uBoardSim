// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C).

using UBoardSim.Avr;
using UBoardSim.Core.Peripherals;
using UBoardSim.Core.Peripherals.Xt;

namespace UBoardSim.Tests;

/// <summary>The ATmega4809's serial interfaces, on its pins: the USARTs, SPI0, and TWI0.</summary>
public class XtSerialTests
{
    private const int Usart0 = 0x800, Usart1 = 0x820, Spi = 0x8C0, Twi = 0x8A0, PortMultiplexer = 0x5E0;
    private const int DirectionA = 0x400, DirectionC = 0x440, PinControlA = 0x410, PinControlC = 0x450;

    private readonly XtTestChip test = new(new XtFuses { Osccfg = 0x01 });
    private readonly List<Action> wires = [];

    public XtSerialTests() => test.RunIdle();

    /// <summary>Joins pins into one wire: low when one of them drives it low, and else high, by a driver or a pull-up.
    /// </summary>
    private void Wire(params string[] names)
    {
        var pins = names.Select(test.Chip.Pin).ToArray();
        void Settle()
        {
            bool level = pins.All(pin => PinState.Low != pin.State);
            foreach (var pin in pins)
            {
                pin.SetExternal(level);
            }
        }
        foreach (var pin in pins)
        {
            pin.StateChanged += Settle;
        }
        Settle();
    }

    private void Until(Func<bool> condition, int limit = 200_000)
    {
        for (int count = 0; !condition(); ++count)
        {
            Assert.True(limit > count, "The condition did not come true.");
            test.Cycles(1);
        }
    }

    private bool Has(int address, int bits) => 0 != (test.Fetch(address) & bits);

    [Theory]
    [InlineData(6667, 0x03, 0, 0x55, 10)] // 9600 baud, 8N1
    [InlineData(556, 0x23, 0, 0xA7, 11)] // 115200 baud, even parity
    [InlineData(556, 0x3B, 0, 0x01, 12)] // odd parity, two stop bits
    [InlineData(1111, 0x03, 2, 0x3C, 10)] // double speed
    [InlineData(556, 0x00, 0, 0x15, 7)] // five bits
    public void UsartSendsToAnother(int baud, byte format, byte mode, byte data, int bits)
    {
        Wire("PA0", "PC1");
        foreach (int usart in (int[])[Usart0, Usart1])
        {
            test.StoreWord(usart + 8, baud);
            test.Store(usart + 7, format);
            test.Store(usart + 6, (byte)(0xC0 | mode));
        }
        test.Store(DirectionA, 0x01);
        test.Store(0x404, 0x01);
        Assert.True(Has(Usart0 + 4, 0x20)); // DREIF
        test.Cycles(10);
        long start = test.Cpu.Cycles;
        test.Store(Usart0 + 2, data);
        Until(() => Has(Usart0 + 4, 0x40)); // TXCIF
        double bit = baud * (2 == mode ? 8 : 16) / 64.0;
        Assert.Equal(bits * bit, test.Cpu.Cycles - start, 4.0);
        Assert.True(Has(Usart1 + 4, 0x80));
        Assert.Equal(0x80, test.Fetch(Usart1 + 1));
        Assert.Equal(data, test.Fetch(Usart1));
        Assert.False(Has(Usart1 + 4, 0x80));
    }

    [Fact]
    public void UsartNineBits()
    {
        Wire("PA0", "PC1");
        foreach (int usart in (int[])[Usart0, Usart1])
        {
            test.StoreWord(usart + 8, 556);
            test.Store(usart + 7, 0x06);
            test.Store(usart + 6, 0xC0);
        }
        test.Store(DirectionA, 0x01);
        test.Store(Usart0 + 2, 0x5A);
        test.Store(Usart0 + 3, 0x01);
        Until(() => Has(Usart1 + 4, 0x80));
        Assert.Equal(0x5A, test.Fetch(Usart1));
        Assert.Equal(0x81, test.Fetch(Usart1 + 1)); // this read empties the buffer
        Assert.False(Has(Usart1 + 4, 0x80));
    }

    [Fact]
    public void UsartBuffersTwoFramesAndReportsTheLoss()
    {
        Wire("PA0", "PC1");
        foreach (int usart in (int[])[Usart0, Usart1])
        {
            test.StoreWord(usart + 8, 556);
            test.Store(usart + 6, 0xC0);
        }
        test.Store(DirectionA, 0x01);
        for (byte value = 1; 4 >= value; ++value)
        {
            Until(() => Has(Usart0 + 4, 0x20));
            test.Store(Usart0 + 2, value);
        }
        Until(() => Has(Usart0 + 4, 0x40));
        Assert.Equal(0xC0, test.Fetch(Usart1 + 1)); // BUFOVF
        Assert.Equal((1, 2, 4), (test.Fetch(Usart1), test.Fetch(Usart1), test.Fetch(Usart1)));
        Assert.False(Has(Usart1 + 4, 0x80));
    }

    [Fact]
    public void UsartReportsAFrameError()
    {
        test.StoreWord(Usart1 + 8, 556);
        test.Store(Usart1 + 6, 0x80);
        var receive = test.Chip.Pin("PC1");
        receive.SetExternal(true);
        test.Cycles(100);
        receive.SetExternal(false);
        test.Cycles(139 * 12);
        Assert.Equal(0x84, test.Fetch(Usart1 + 1));
        receive.SetExternal(true);
    }

    [Fact]
    public void UsartRejectsAFalseStart()
    {
        test.StoreWord(Usart1 + 8, 6667);
        test.Store(Usart1 + 6, 0x80);
        var receive = test.Chip.Pin("PC1");
        receive.SetExternal(true);
        test.Cycles(100);
        receive.SetExternal(false);
        test.Cycles(300);
        receive.SetExternal(true);
        test.Cycles(20_000);
        Assert.False(Has(Usart1 + 4, 0x80));
    }

    [Fact]
    public void UsartOneWireHearsItself()
    {
        test.Store(PinControlA, 0x08);
        test.StoreWord(Usart0 + 8, 556);
        test.Store(Usart0 + 5, 0x08);
        test.Store(Usart0 + 6, 0xC8); // open drain
        test.Store(Usart0 + 2, 0x96);
        Assert.Equal(PinState.InputPullUp, test.Chip.Pin("PA0").State);
        Until(() => Has(Usart0 + 4, 0x40));
        Assert.Equal(0x96, test.Fetch(Usart0));
    }

    [Fact]
    public void UsartMovesWithPortmux()
    {
        test.StoreWord(Usart1 + 8, 556);
        test.Store(PortMultiplexer + 2, 0x04);
        test.Store(DirectionC, 0x10);
        test.Store(Usart1 + 6, 0x40);
        Assert.Equal(PinState.High, test.Chip.Pin("PC4").State);
        test.Store(Usart1 + 2, 0x00);
        test.Cycles(200);
        Assert.Equal(PinState.Low, test.Chip.Pin("PC4").State);
        Assert.Equal(PinState.Input, test.Chip.Pin("PC0").State);
        test.Store(Usart1 + 6, 0x00); // takes effect when the frame is out
        test.Cycles(200);
        Assert.Equal(PinState.Low, test.Chip.Pin("PC4").State);
        Until(() => Has(Usart1 + 4, 0x40));
        Assert.Equal(PinState.Input, test.Chip.Pin("PC4").State);
        Assert.Equal(0, test.Fetch(DirectionC));
    }

    [Fact]
    public void UsartRs485DrivesDirection()
    {
        test.StoreWord(Usart0 + 8, 556);
        test.Store(DirectionA, 0x09);
        test.Store(Usart0 + 5, 0x01);
        test.Store(Usart0 + 6, 0x40);
        test.Store(Usart0 + 2, 0x55);
        long on = test.UntilPin("PA3", true), start = test.UntilPin("PA0", false);
        Assert.Equal(139, start - on, 2.0);
        Assert.Equal(1390, test.UntilPin("PA3", false) - start, 2.0);
    }

    [Fact]
    public void UsartAutoBaud()
    {
        var receive = test.Chip.Pin("PC1");
        receive.SetExternal(true);
        test.StoreWord(Usart1 + 8, 0x100);
        test.Store(Usart1 + 6, 0x84); // generic auto-baud
        test.Store(Usart1 + 4, 0x01); // WFB
        test.Cycles(100);
        receive.SetExternal(false);
        test.Cycles(2000);
        receive.SetExternal(true);
        test.Cycles(300);
        SendBits(0x55);
        test.Cycles(200);
        Assert.InRange(test.FetchWord(Usart1 + 8), 798, 802);
        Assert.Equal(0x22, test.Fetch(Usart1 + 4)); // DREIF, BDF
        SendBits(0xA3);
        Assert.Equal(0x80, test.Fetch(Usart1 + 1));
        Assert.Equal(0xA3, test.Fetch(Usart1));

        void SendBits(int data)
        {
            foreach (int level in Enumerable.Range(0, 10).Select(bit => (data << 1 | 0x200) >> bit & 1))
            {
                receive.SetExternal(1 == level);
                test.Cycles(200);
            }
        }
    }

    [Fact]
    public void UsartInfraredPulses()
    {
        Wire("PA0", "PC1");
        foreach (int usart in (int[])[Usart0, Usart1])
        {
            test.StoreWord(usart + 8, 556);
            test.Store(usart + 7, 0x83);
            test.Store(usart + 0x0E, 5);
            test.Store(usart + 6, 0xC0);
        }
        test.Store(DirectionA, 0x01);
        test.Store(Usart0 + 2, 0xC5);
        long fall = test.UntilPin("PA0", false);
        Assert.Equal(26, test.UntilPin("PA0", true) - fall); // 3/16 of 139 cycles
        Until(() => Has(Usart0 + 4, 0x40));
        Assert.Equal(0x80, test.Fetch(Usart1 + 1));
        Assert.Equal(0xC5, test.Fetch(Usart1));
    }

    [Fact]
    public void UsartSynchronous()
    {
        Wire("PA0", "PC1");
        Wire("PA2", "PC2");
        test.Store(DirectionA, 0x05); // the host's TXD and XCK
        foreach (int usart in (int[])[Usart1, Usart0])
        {
            test.StoreWord(usart + 8, 8 << 6);
            test.Store(usart + 7, 0x43);
            test.Store(usart + 6, 0xC0);
        }
        test.Store(Usart0 + 2, 0x6B);
        Until(() => Has(Usart1 + 4, 0x80));
        Assert.Equal(0x6B, test.Fetch(Usart1));
    }

    [Theory]
    [InlineData(0x00)]
    [InlineData(0x02)] // UCPHA
    [InlineData(0x04)] // UDORD
    public void UsartAsSpiHost(byte settings)
    {
        // TXD to SPI0's MOSI, SPI0's MISO to RXD, and XCK to SCK
        test.Store(PortMultiplexer + 2, 0x00);
        test.Store(PortMultiplexer + 3, 0x02); // SPI0 on PORTE
        Wire("PC0", "PE0");
        Wire("PC1", "PE1");
        Wire("PC2", "PE2");
        test.Chip.Pin("PE3").SetExternal(false);
        test.Store(DirectionC, 0x05);
        test.Store(0x480, 0x02);
        test.StoreWord(Usart1 + 8, 4 << 6);
        test.Store(Usart1 + 7, (byte)(0xC0 | settings));
        test.Store(Usart1 + 6, 0xC0);
        test.Store(Spi + 1, (byte)(0 != (settings & 2) ? 1 : 0));
        test.Store(Spi, (byte)(0 != (settings & 4) ? 0x41 : 0x01));
        test.Store(Spi + 4, 0x3A);
        test.Store(Usart1 + 2, 0xC5);
        Until(() => Has(Usart1 + 4, 0x40));
        Assert.Equal(0xC5, test.Fetch(Spi + 4));
        Assert.Equal(0x3A, test.Fetch(Usart1));
    }

    [Theory]
    [InlineData(0x21, 0, 4)]
    [InlineData(0x31, 1, 2)] // CLK2X
    [InlineData(0x23, 2, 16)]
    [InlineData(0x65, 3, 64)] // the least significant bit first
    public void SpiHostEchoesItsOwnData(byte control, byte mode, int division)
    {
        Wire("PA4", "PA5"); // MOSI to MISO
        test.Store(DirectionA, 0x50);
        test.Store(Spi + 1, (byte)(0x04 | mode));
        test.Store(Spi, control);
        Assert.Equal(1 < mode, test.Chip.Pin("PA6").Level);
        long start = test.Cpu.Cycles;
        test.Store(Spi + 4, 0x1D);
        Until(() => Has(Spi + 3, 0x80));
        Assert.Equal(8 * division, test.Cpu.Cycles - start, 1.0);
        Assert.Equal(0x1D, test.Fetch(Spi + 4));
        Assert.False(Has(Spi + 3, 0x80)); // cleared by the two reads
    }

    [Fact]
    public void SpiCollision()
    {
        test.Store(Spi + 1, 0x04);
        test.Store(Spi, 0x21);
        test.Store(Spi + 4, 1);
        test.Store(Spi + 4, 2);
        Assert.Equal(0x40, test.Fetch(Spi + 3));
    }

    [Fact]
    public void SpiBuffers()
    {
        Wire("PA4", "PA5");
        test.Store(DirectionA, 0x50);
        test.Store(Spi + 1, 0x84);
        test.Store(Spi, 0x21);
        test.Store(Spi + 4, 0x11);
        Assert.Equal(0x20, test.Fetch(Spi + 3));
        test.Store(Spi + 4, 0x22);
        Assert.Equal(0x00, test.Fetch(Spi + 3));
        Until(() => Has(Spi + 3, 0x40));
        Assert.Equal(0xE0, test.Fetch(Spi + 3));
        Assert.Equal((0x11, 0x22), (test.Fetch(Spi + 4), test.Fetch(Spi + 4)));
        Assert.False(Has(Spi + 3, 0x80));
    }

    [Fact]
    public void SpiHostLosesTheBusToALowSelect()
    {
        test.Chip.Pin("PA7").SetExternal(true);
        test.Store(Spi, 0x21);
        test.Chip.Pin("PA7").SetExternal(false);
        Assert.Equal(0x01, test.Fetch(Spi));
        Assert.Equal(0x80, test.Fetch(Spi + 3));
    }

    /// <summary>Puts a host on PC2 and PC3 and a client in the dual mode on PF2 and PF3 with pull-ups on the wires between
    /// them.</summary>
    private void ConnectTwi(byte clientSettings = 0x01)
    {
        Wire("PC2", "PF2");
        Wire("PC3", "PF3");
        test.Store(PortMultiplexer + 3, 0x20);
        test.Store(Twi + 1, 0x01);
        test.Store(Twi + 0x0C, 0x42 << 1);
        test.Store(Twi + 9, clientSettings);
        test.Store(Twi + 6, 75); // 100 kHz at 16 MHz
        test.Store(Twi + 3, 0x01);
        test.Store(Twi + 5, 0x01); // the bus is idle
        test.Store(PinControlC, 0);
    }

    [Fact]
    public void TwiWritesToAClient()
    {
        ConnectTwi(0x21);
        test.Store(Twi + 7, 0x84);
        Assert.Equal(2, test.Fetch(Twi + 5) & 3); // owner
        Until(() => Has(Twi + 0x0B, 0x40));
        Assert.Equal(0x61, test.Fetch(Twi + 0x0B)); // APIF, CLKHOLD, AP; written to
        Assert.Equal(0x84, test.Fetch(Twi + 0x0D));
        Assert.False(Has(Twi + 5, 0x40)); // the client holds SCL
        test.Store(Twi + 0x0A, 0x03);
        Until(() => Has(Twi + 5, 0x40));
        Assert.Equal(0x62, test.Fetch(Twi + 5)); // WIF, CLKHOLD, acknowledged, owner
        long start = test.Cpu.Cycles;
        test.Store(Twi + 8, 0xA6);
        Until(() => Has(Twi + 0x0B, 0x80));
        Assert.Equal(8 * 160, test.Cpu.Cycles - start, 4.0);
        Assert.Equal(0xA6, test.Fetch(Twi + 0x0D));
        test.Store(Twi + 0x0A, 0x07); // a NACK
        Until(() => Has(Twi + 5, 0x40));
        Assert.True(Has(Twi + 5, 0x10));
        test.Store(Twi + 4, 0x03);
        Until(() => 1 == (test.Fetch(Twi + 5) & 3));
        Assert.Equal(0x40, test.Fetch(Twi + 0x0B) & 0x41); // a stop condition
    }

    [Fact]
    public void TwiReadsFromAClient()
    {
        ConnectTwi();
        test.Store(Twi + 7, 0x85);
        Until(() => Has(Twi + 0x0B, 0x40));
        Assert.Equal(0x63, test.Fetch(Twi + 0x0B));
        test.Store(Twi + 0x0A, 0x03);
        foreach (var (value, command) in ((byte, byte)[])[(0x5C, 0x02), (0xE1, 0x07)])
        {
            Until(() => Has(Twi + 0x0B, 0x80));
            test.Store(Twi + 0x0D, value);
            test.Store(Twi + 0x0A, 0x03);
            Until(() => Has(Twi + 5, 0x80));
            Assert.Equal(value, test.Fetch(Twi + 8));
            test.Store(Twi + 4, command);
        }
        Until(() => Has(Twi + 0x0B, 0x80));
        Assert.True(Has(Twi + 0x0B, 0x10)); // the host's NACK
        test.Store(Twi + 0x0A, 0x02);
        Until(() => 1 == (test.Fetch(Twi + 5) & 3));
    }

    [Fact]
    public void TwiAddressThatNoOneHas()
    {
        ConnectTwi();
        test.Store(Twi + 7, 0x20);
        Until(() => Has(Twi + 5, 0x40));
        Assert.Equal(0x72, test.Fetch(Twi + 5));
        Assert.False(Has(Twi + 0x0B, 0x40));
    }

    [Fact]
    public void TwiRepeatedStart()
    {
        ConnectTwi();
        test.Store(Twi + 7, 0x84);
        Until(() => Has(Twi + 0x0B, 0x40));
        test.Store(Twi + 0x0A, 0x03);
        Until(() => Has(Twi + 5, 0x40));
        test.Store(Twi + 7, 0x85);
        Until(() => Has(Twi + 0x0B, 0x40));
        Assert.Equal(0x85, test.Fetch(Twi + 0x0D));
    }

    [Fact]
    public void TwiLosesArbitration()
    {
        ConnectTwi();
        test.Store(Twi + 7, 0xFE);
        test.UntilPin("PC3", false);
        test.Chip.Pin("PC2").SetExternal(false);
        Until(() => Has(Twi + 5, 0x08));
        Assert.Equal(0x4B, test.Fetch(Twi + 5)); // WIF, ARBLOST, busy
    }

    [Fact]
    public void TwiWaitsWhileTheBusIsUnknown()
    {
        ConnectTwi();
        test.Store(Twi + 3, 0x00);
        test.Store(Twi + 3, 0x01);
        test.Store(Twi + 7, 0x20);
        test.Cycles(5000);
        Assert.Equal(0, test.Fetch(Twi + 5));
        test.Store(Twi + 5, 0x01);
        Assert.Equal(2, test.Fetch(Twi + 5) & 3);
    }
}
