// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Arm;
using UBoardSim.Rp2040;
using UBoardSim.Rp2040.Peripherals;

namespace UBoardSim.Tests;

/// <summary>The SPI's lines in each frame format, and its receive timeout, as measured on a Pico 2 W
/// (tools/measurements/rp2350_shared).</summary>
public class RpSpiFormatTests
{
    const uint Control0 = 0x00, Control1 = 0x04, Data = 0x08, Prescale = 0x10, RawInterrupts = 0x18, ClearInterrupts = 0x20;
    const uint EightBits = 7, Enable = 2, Loopback = 1, ReceiveTimeout = 2;

    static Spi Controller(uint format, uint prescale)
    {
        var spi = new Spi(0, true);
        spi.Write(Control0, EightBits | format);
        spi.Write(Prescale, prescale);
        spi.Write(Control1, Enable | Loopback);
        return spi;
    }

    /// <summary>CSn, SCK, and TX while idle, in each half bit of the frames, and after them, as a digit: 1 for CSn, 2 for SCK, 4 for TX.</summary>
    static string Lines(uint format, params byte[] frames)
    {
        // With prescale 4 a half bit is two cycles of clk_peri; the lines are read in the middle of each.
        var spi = Controller(format, 4);
        var shown = new System.Text.StringBuilder().Append(Digit());
        foreach (byte frame in frames) spi.Write(Data, frame);
        spi.Tick(1);
        for (; spi.Busy; spi.Tick(2)) shown.Append(Digit());
        return shown.Append(Digit()).ToString();

        int Digit()
        {
            int value = 0;
            for (int line = 0; 3 > line; ++line)
                if (spi.Output(17 + line)!.Value.Output) value |= 1 << line;
            return value;
        }
    }

    [Theory(DisplayName = "SPI: CSn, SCK, and TX for A5 and 3C, half a bit at a time, in every format")]
    [InlineData(0x00u, "1" + "0" + "4602460202460246" + "0" + "1" + "0" + "0202464646460202" + "0" + "11")]
    [InlineData(0x80u, "1" + "0" + "6420642020642064" + "2020646464642020" + "0" + "11")]
    [InlineData(0x40u, "3" + "2" + "6420642020642064" + "2" + "3" + "2" + "2020646464642020" + "2" + "33")]
    [InlineData(0xC0u, "3" + "2" + "4602460202460246" + "0202464646460202" + "2" + "33")]
    [InlineData(0x10u, "0" + "31" + "6420642020642075" + "2020646464642020" + "0")]
    [InlineData(0x20u, "1" + "0" + "4602460202460246" + "020202020202020202" + "0202464646460202" + "020202020202020202" + "0" + "11")]
    public void Formats(uint format, string expected) => Assert.Equal(expected, Lines(format, 0xA5, 0x3C));

    [Fact(DisplayName = "SPI: the receive timeout comes 32 bit periods after a frame, and again 32 after it is cleared, until the data is read")]
    public void Timeout()
    {
        const uint prescale = 16, bit = prescale, half = bit / 2;
        var spi = Controller(0, prescale);
        spi.Write(Data, 0x55);
        spi.Tick(half + 8 * bit + 2 * half);
        Assert.False(spi.Busy);
        for (int i = 0; 2 > i; ++i)
        {
            spi.Tick(32 * bit - 1);
            Assert.Equal(0u, spi.Read(RawInterrupts) & ReceiveTimeout);
            spi.Tick(1);
            Assert.Equal(ReceiveTimeout, spi.Read(RawInterrupts) & ReceiveTimeout);
            spi.Write(ClearInterrupts, ReceiveTimeout);
            Assert.Equal(0u, spi.Read(RawInterrupts) & ReceiveTimeout);
        }
        spi.Tick(32 * bit);
        Assert.Equal(0x55u, spi.Read(Data));
        Assert.Equal(0u, spi.Read(RawInterrupts) & ReceiveTimeout);
        spi.Tick(64 * bit);
        Assert.Equal(0u, spi.Read(RawInterrupts) & ReceiveTimeout);
    }

    [Theory(DisplayName = "SPI as a device: TX at each edge as a Pico and a Pico 2 W drive it, with the frames taken by CSn and by SCK alone")]
    [InlineData(false, 0x00u, "1001100001100111" + "1111111111111111" + "0", new uint[] { 0x96 })]
    [InlineData(true, 0x00u, "1001100001100111" + "1111111111111111" + "z", new uint[] { 0x96 })]
    [InlineData(false, 0x80u, "1100110000110011" + "1100111100111100" + "0", new uint[] { 0x96, 0x97 })]
    [InlineData(true, 0x80u, "1100110000110011" + "1100111100111100" + "z", new uint[] { 0x96, 0x97 })]
    public void Device(bool rp2350, uint format, string expected, uint[] received)
    {
        const int input = 4, select = 5, clock = 6, output = 7;
        const uint device = 4;
        var gpio = new Gpio();
        var spi = new Spi(0, rp2350, null, gpio);
        gpio.FunctionOutput = (pin, function) => Spi.Function == function ? spi.Output(pin) : null;
        void Drive(int pin, bool level)
        {
            // INOVER: the input low or high.
            gpio.Control[pin] = Spi.Function | (level ? 3u : 2u) << 16;
            gpio.Update();
        }
        var shown = new System.Text.StringBuilder();
        void Mark()
        {
            var (level, enabled) = spi.Output(output)!.Value;
            shown.Append(!enabled ? 'z' : level ? '1' : '0');
        }
        Drive(input, false);
        Drive(select, true);
        Drive(clock, false);
        gpio.Control[output] = Spi.Function;
        spi.Write(Prescale, 2);
        spi.Write(Control0, EightBits | format);
        spi.Write(Control1, Enable | device);
        spi.Write(Data, 0xA5);
        spi.Write(Data, 0xB6);
        Drive(select, false);
        foreach (uint sent in new uint[] { 0x96, 0x97 })
            for (int bit = 7; 0 <= bit; --bit)
            {
                Drive(input, 0 != (sent >> bit & 1));
                Drive(clock, true);
                Mark();
                Drive(clock, false);
                Mark();
            }
        Drive(select, true);
        Mark();
        Assert.Equal(expected, shown.ToString());
        foreach (uint value in received) Assert.Equal(value, spi.Read(Data));
        Assert.Equal(0u, spi.Read(0x0C) & 4);
    }
}
