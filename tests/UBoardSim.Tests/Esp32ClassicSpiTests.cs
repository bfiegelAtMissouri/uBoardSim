// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32.Classic;

namespace UBoardSim.Tests;

/// <summary>
/// The classic ESP32's SPI2 (HSPI) as a master on its pads (ESP32 Technical Reference Manual chapter 20): CLK on GPIO14, Q on GPIO12, D on
/// GPIO13, and CS0 on GPIO15 through IO_MUX, HD on GPIO4 and WP on GPIO2, with the APB clock at 80 MHz.
/// </summary>
public class Esp32ClassicSpiTests
{
    const uint Spi = 0x3FF6_4000, Gpio = 0x3FF4_4000, IoMux = 0x3FF4_9000, ClockConfig = 0x3FF4_8070;
    const uint Command = 0x00, Control = 0x08, Control2 = 0x14, Clock = 0x18, User = 0x1C, User1 = 0x20, MosiLength = 0x28, MisoLength = 0x2C,
        Pins = 0x34, Data = 0x80;
    const uint Go = 1u << 18, FullDuplex = 1, Hold = 1u << 4, Setup = 1u << 5, OutEdge = 1u << 7, Miso = 1u << 28, Mosi = 1u << 27, Dummy = 1u << 29;
    const int Clk = 14, Q = 12, D = 13, Cs = 15, Hd = 4, Wp = 2;

    readonly Esp32Peripherals chip = new([0x24, 0x0A, 0xC4, 0, 0, 1], 4 << 20);
    readonly List<(double At, int Pin, bool? Level)> edges = [];
    double begun;

    public Esp32ClassicSpiTests()
    {
        chip.Write32(ClockConfig, 1u << 27);
        foreach (uint mux in new[] { 0x30u, 0x34u, 0x38u, 0x3Cu, 0x48u, 0x40u }) chip.Write32(IoMux + mux, 1u << 12 | 1u << 9);
        chip.Gpio.FollowedPins = 1ul << Clk | 1ul << Q | 1ul << D | 1ul << Cs | 1ul << Hd | 1ul << Wp;
        chip.Gpio.PadChanged = (pin, level) =>
            edges.Add((Math.Round(chip.Elapsed / 3.0 - chip.Gpio.EdgeAge * 80e6 - begun, 3), pin, level));
        chip.Write32(Spi + Clock, 9u << 12 | 4u << 6 | 9);                     // 8 MHz: the other edge 5 APB cycles into each
    }

    void Set(uint register, uint value) => chip.Write32(Spi + register, value);

    void Send()
    {
        edges.Clear();
        begun = chip.Elapsed / 3.0;
        Set(Command, Go);
        for (int round = 0; 100 > round && 0 != (chip.Read32(Spi + Command) & Go); ++round) chip.Tick(63);
        Assert.Equal(0u, chip.Read32(Spi + Command) & Go);
    }

    double[] Times(int pin) => [.. edges.Where(edge => pin == edge.Pin).Select(edge => edge.At)];

    [Theory(DisplayName = "ESP32: SPI2 drives its chip select, clock, and data on the pads in each of the manual's four modes, every edge at its own time")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void Modes(bool idleHigh, bool outEdge)
    {
        Set(Pins, 6 | (idleHigh ? 1u << 29 : 0));
        Set(Control2, 2u << 4);
        Set(MosiLength, 7);
        Set(Data, 0xA6);
        Set(User, FullDuplex | Mosi | Setup | Hold | (outEdge ? OutEdge : 0));
        Assert.Equal(idleHigh, chip.Gpio.Level(Clk));
        Assert.True(chip.Gpio.Level(Cs));
        Send();
        // One clock of setup, eight cycles, two clocks of hold.
        Assert.Equal([0, 110], Times(Cs));
        bool leads = idleHigh != outEdge;
        var clock = edges.Where(edge => Clk == edge.Pin).ToArray();
        // A clock that leads the cycle changes as each begins, and one that lags at its middle and its end.
        Assert.Equal(Enumerable.Range(0, 16).Select(n => 10 + 5.0 * n + (leads ? 0 : 5)), clock.Select(edge => edge.At));
        Assert.Equal(!idleHigh, clock[0].Level);
        // The data changes as a cycle begins: 1 0 1 0 0 1 1 0, and high between transactions.
        Assert.Equal([20, 30, 40, 60, 80, 90], Times(D));
        // A part that samples at the clock's other edge reads the byte.
        bool Sample(double at) => edges.LastOrDefault(edge => D == edge.Pin && at >= edge.At).Level ?? true;
        int read = Enumerable.Range(0, 8).Aggregate(0, (value, bit) => value << 1 | (Sample(15 + 10 * bit) ? 1 : 0));
        Assert.Equal(0xA6, read);
    }

    [Fact(DisplayName = "ESP32: SPI2 with its D pad routed to Q through the GPIO matrix receives what it sends, and a pad driven outside gives its level")]
    public void InputFromPads()
    {
        Set(MosiLength, 31);
        Set(MisoLength, 31);
        Set(Data, 0x1234_56A7);
        Set(User, FullDuplex | Mosi | Miso);
        chip.Write32(Gpio + 0x130 + 4 * 9, D | 1u << 7);
        Send();
        Assert.Equal(0x1234_56A7u, chip.Read32(Spi + Data));
        // Q from its own pad, which a part holds low.
        chip.Write32(Gpio + 0x130 + 4 * 9, 0);
        chip.Gpio.SetInput(Q, false);
        Send();
        Assert.Equal(0u, chip.Read32(Spi + Data));
        // A device on the controller itself answers in place of the pad.
        chip.Spi[0].Device = mosi => [1, 2, 3, 4];
        Set(Data, 0x1234_56A7);
        Send();
        Assert.Equal(0x0403_0201u, chip.Read32(Spi + Data));
        Assert.NotEmpty(Times(Clk));
    }

    [Fact(DisplayName = "ESP32: a half-duplex quad transfer puts four bits a clock on HD, WP, Q, and D, and lets go of them for the dummy and read phases")]
    public void QuadPhases()
    {
        Set(Control2, 1);
        Set(Control, 1u << 24 | 1u << 21);                                     // FREAD_QIO
        Set(User1, 1);
        Set(MosiLength, 7);
        Set(MisoLength, 7);
        Set(Data, 0x3C);
        Set(User, 1u << 15 | Mosi | Miso | Dummy | Setup);
        // Between transactions the controller drives all but Q, high.
        foreach (int pin in new[] { D, Hd, Wp }) Assert.True(chip.Gpio.Driven(pin));
        Assert.Null(chip.Gpio.Driven(Q));
        Send();
        // SETUP_TIME + 1 clocks, two dummy, two of data, and two of reading.
        Assert.Equal([0, 80], Times(Cs));
        Assert.Equal([(20, Hd, null), (40, Hd, false), (50, Hd, true), (60, Hd, null), (80, Hd, true)], edges.Where(edge => Hd == edge.Pin));
        Assert.Equal([(40, Q, true), (50, Q, false), (60, Q, null)], edges.Where(edge => Q == edge.Pin));
        Assert.Equal(12, Times(Clk).Length);
    }

    [Fact(DisplayName = "ESP32: a hardware chip select is low on its pad when a device on SPI2 is asked for its answer, and high after the transaction")]
    public void SelectBeforeDevice()
    {
        bool? selected = null;
        chip.Spi[0].Device = _ =>
        {
            selected = !chip.Gpio.Level(Cs);
            return [];
        };
        Set(MosiLength, 7);
        Set(User, FullDuplex | Mosi);
        Send();
        Assert.True(selected);
        Assert.True(chip.Gpio.Level(Cs));
        // CS_KEEP_ACTIVE holds it, and CS0_DIS leaves it alone.
        Set(Pins, 6 | 1u << 30);
        Send();
        Assert.False(chip.Gpio.Level(Cs));
        Set(Pins, 7);
        Assert.True(chip.Gpio.Level(Cs));
    }

    [Fact(DisplayName = "ESP32: SPI2 sends and stores a word's highest byte first with WR_BYTE_ORDER and RD_BYTE_ORDER, and uses the buffer's upper half with the HIGHPART bits")]
    public void ByteOrder()
    {
        byte[] sent = [];
        chip.Spi[0].Device = mosi =>
        {
            sent = mosi;
            return [0, 0, 1, 2, 3, 4, 5];
        };
        Set(MosiLength, 39);
        Set(MisoLength, 39);
        Set(Data, 0x1122_3344);
        Set(Data + 4, 0x5566_7788);
        Set(0x24, 15u << 28 | 0xABCD);
        Set(User, 1u << 31 | FullDuplex | Mosi | Miso | 1u << 11 | 1u << 10);
        Send();
        Assert.Equal([0xAB, 0xCD, 0x11, 0x22, 0x33, 0x44, 0x55], sent);
        Assert.Equal(0x0102_0304u, chip.Read32(Spi + Data));
        Assert.Equal(0x0566_7788u, chip.Read32(Spi + Data + 4));

        Set(User, FullDuplex | Mosi | Miso | 1u << 25 | 1u << 24);
        Set(MosiLength, 7);
        Set(MisoLength, 23);
        Set(Data + 0x20, 0x99);
        Send();
        Assert.Equal(0x99, sent[0]);
        Assert.Equal(0x01_0000u, chip.Read32(Spi + Data + 0x20));
        Assert.Equal(0x0102_0304u, chip.Read32(Spi + Data));
    }

    [Fact(DisplayName = "ESP32: CTRL2's MOSI delay moves SPI2's data after its clock's edges, and its MISO delay moves the time Q is sampled")]
    public void Delays()
    {
        Set(Control2, 2u << 4 | 3u << 23);
        Set(MosiLength, 7);
        Set(Data, 0xA6);
        Set(User, FullDuplex | Mosi | Setup | Hold);
        Send();
        Assert.Equal([23, 33, 43, 63, 83, 93], Times(D));
        Assert.Equal(15, Times(Clk)[0]);
        // MOSI_DELAY_MODE 2 without CK_OUT_EDGE: half a cycle.
        Set(Control2, 2u << 4 | 2u << 21);
        Send();
        Assert.Equal([25, 35, 45, 65, 85, 95], Times(D));

        // Q follows D, which comes 6 APB cycles late: read at the cycle's end it is this bit, and half a cycle before still the last one.
        chip.Write32(Gpio + 0x130 + 4 * 9, D | 1u << 7);
        Set(MisoLength, 7);
        Set(User, FullDuplex | Mosi | Miso | Setup | Hold);
        Set(Control2, 2u << 4 | 6u << 23);
        Send();
        Assert.Equal(0xA6u, chip.Read32(Spi + Data) & 0xFF);
        Set(Data, 0xA6);
        Set(Control2, 2u << 4 | 6u << 23 | 2u << 16);
        Send();
        Assert.Equal(0xD3u, chip.Read32(Spi + Data) & 0xFF);
    }
}
