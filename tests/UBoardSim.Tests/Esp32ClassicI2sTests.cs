// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32.Classic;

namespace UBoardSim.Tests;

/// <summary>
/// The classic ESP32's I2S transmitters on their pads (ESP32 Technical Reference Manual chapter 22): BCK on GPIO26, WS on GPIO25, and the
/// data on GPIO27, with BCK at 16 MHz and the APB clock at 80 MHz.
/// </summary>
public class Esp32ClassicI2sTests
{
    const uint Gpio = 0x3FF4_4000, IoMux = 0x3FF4_9000, ClockConfig = 0x3FF4_8070;
    const uint Fifo = 0x00, Conf = 0x08, FifoConf = 0x20, SendConf = 0xA0, ClockDivider = 0xAC, SampleRate = 0xB0;
    const uint Start = 1u << 4, RightInHighHalf = 1u << 16, Philips = 1u << 10;
    const int Bck = 26, Ws = 25, Data = 27;

    readonly Esp32Peripherals chip = new([0x24, 0x0A, 0xC4, 0, 0, 1], 4 << 20);
    readonly List<(double At, int Pin, bool Level)> edges = [];
    double begun;

    void Route(uint i2s, uint bck, uint ws, uint data)
    {
        chip.Write32(ClockConfig, 1u << 27);
        foreach (var (pin, mux, signal) in new[] { (Bck, 0x28u, bck), (Ws, 0x24u, ws), (Data, 0x2Cu, data) })
        {
            chip.Write32(IoMux + mux, 2u << 12 | 1u << 9);
            chip.Write32(Gpio + 0x24, 1u << pin);
            chip.Write32(Gpio + 0x530 + 4 * (uint)pin, signal);
        }
        chip.Gpio.FollowedPins = 1ul << Bck | 1ul << Ws | 1ul << Data;
        chip.Gpio.PadChanged = (pin, level) =>
            edges.Add((Math.Round(chip.Elapsed / 3.0 - chip.Gpio.EdgeAge * 80e6 - begun, 3), pin, level ?? false));
        chip.Write32(i2s + ClockDivider, 5);
        chip.Write32(i2s + SampleRate, 2 | 16u << 12);                         // 5 APB cycles a bit, 16 bits a slot
        chip.Write32(i2s + FifoConf, 2u << 6);
    }

    void Begin(uint i2s, uint conf)
    {
        edges.Clear();
        begun = chip.Elapsed / 3.0;
        chip.Write32(i2s + Conf, conf);
    }

    void Run(double cycles)
    {
        for (; 0 < cycles; cycles -= 21) chip.Tick(63);
    }

    /// <summary>What a receiver on the pads takes: the data at each rise of BCK, with WS.</summary>
    (bool Ws, bool Data)[] Sampled()
    {
        bool ws = false, data = false;
        List<(bool, bool)> bits = [];
        foreach (var (_, pin, level) in edges)
        {
            if (Ws == pin) ws = level;
            else if (Data == pin) data = level;
            else if (level) bits.Add((ws, data));
        }
        return [.. bits];
    }

    static uint Slot(IEnumerable<(bool Ws, bool Data)> bits) => bits.Aggregate(0u, (value, bit) => value << 1 | (bit.Data ? 1u : 0));

    [Theory(DisplayName = "ESP32: I2S0 and I2S1 drive BCK, WS, and the data on their pads, every edge at its own time, from the first bit of the first frame")]
    [InlineData(0x3FF4_F000u, 23u, 25u, 163u)]
    [InlineData(0x3FF6_D000u, 24u, 26u, 189u)]
    public void LinesOnThePads(uint i2s, uint bck, uint ws, uint data)
    {
        Route(i2s, bck, ws, data);
        foreach (uint word in new[] { 0xC001_9234u, 0x0F0F_5555u }) chip.Write32(i2s + Fifo, word);
        Begin(i2s, Start | RightInHighHalf);
        Run(330);
        Assert.Equal(Enumerable.Range(0, 128).Select(n => 2.5 + 2.5 * n),
            edges.Where(edge => Bck == edge.Pin).Select(edge => edge.At).Take(128));
        Assert.Equal([80, 160, 240, 320], edges.Where(edge => Ws == edge.Pin).Select(edge => edge.At));
        var bits = Sampled();
        Assert.All(bits.Take(16), bit => Assert.False(bit.Ws));
        Assert.All(bits.Skip(16).Take(16), bit => Assert.True(bit.Ws));
        Assert.Equal([0x9234u, 0xC001u, 0x5555u, 0x0F0Fu], bits.Take(64).Chunk(16).Select(Slot));
    }

    [Fact(DisplayName = "ESP32: I2S0's data comes a BCK period after WS on the pads with TX_MSB_SHIFT, and with TX_STOP_EN BCK waits for a word")]
    public void PhilipsAndStop()
    {
        const uint I2s = 0x3FF4_F000;
        Route(I2s, 23, 25, 163);
        chip.Write32(I2s + SendConf, 1u << 8);
        Begin(I2s, Start | RightInHighHalf | Philips);
        Run(500);
        Assert.Empty(edges);
        begun = chip.Elapsed / 3.0;
        chip.Write32(I2s + Fifo, 0x0000_8001);
        Run(500);
        Assert.Equal([5, 10, 80, 85], edges.Where(edge => Data == edge.Pin).Select(edge => edge.At));
        Assert.Equal(63, edges.Count(edge => Bck == edge.Pin));                // 32 rises, and BCK stays high after the last
        Assert.Equal(157.5, edges.Last().At);
    }
}
