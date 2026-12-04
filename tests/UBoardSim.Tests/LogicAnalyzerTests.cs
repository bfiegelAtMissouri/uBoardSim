// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components.Instruments;

namespace UBoardSim.Tests;

/// <summary>The logic analyzer's recordings and its UART, SPI, I2C, and I2S decoders, on waveforms built here.</summary>
public class LogicAnalyzerTests
{
    [Fact(DisplayName = "Logic analyzer: a recording keeps each channel's changes in time order, ignores repeats, and writes a VCD file")]
    public void CaptureKeepsChanges()
    {
        var capture = new LogicCapture(["A", "B"], [false, true], 1.0);
        capture.Add(0, 1.5, true);
        capture.Add(0, 1.2, true);              // out of order: before the change at 1.5
        capture.Add(0, 1.3, true);              // already high there: ignored
        capture.Add(1, 1.1, true);              // already high: ignored
        capture.Add(1, 1.4, false);
        capture.Add(0, 0.5, true);              // before the recording: ignored
        Assert.Equal([(1.2, true), (1.5, true)], capture.EdgesOf(0).Select(e => (e.Seconds, e.Level)));
        Assert.False(capture.LevelAt(0, 1.1));
        Assert.True(capture.LevelAt(0, 1.25));
        Assert.False(capture.LevelAt(1, 1.45));
        Assert.Equal(1.5, capture.EndSeconds);
        Assert.Equal(1, capture.IndexOf("B"));
        string vcd = capture.ToVcd();
        Assert.Contains("$var wire 1 ! A $end", vcd);
        Assert.Contains("#200000000\n1!", vcd);
        Assert.Contains("#400000000\n0\"", vcd);

        var small = new LogicCapture(["A"], [false], 0) { MaxEdges = 1 };
        small.Add(0, 1, true);
        small.Add(0, 2, false);
        Assert.True(small.Truncated);
        Assert.Equal(1, small.EdgeCount);
    }

    /// <summary>Adds a level held from <paramref name="seconds"/> for <paramref name="length"/> seconds; returns the
    /// end.</summary>
    static double Hold(LogicCapture capture, int channel, double seconds, bool level, double length)
    {
        capture.Add(channel, seconds, level);
        return seconds + length;
    }

    [Fact(DisplayName = "Logic analyzer: the UART decoder reads 8N1 bytes at the baud rate and reports a framing error")]
    public void UartDecoder()
    {
        const double Bit = 1 / 9600.0;
        var capture = new LogicCapture(["TX"], [true], 0);
        double t = 0.001;
        void Send(int value, bool stop = true)
        {
            t = Hold(capture, 0, t, false, Bit);
            for (int i = 0; 8 > i; ++i) t = Hold(capture, 0, t, 0 != (value & (1 << i)), Bit);
            t = Hold(capture, 0, t, stop, Bit);
            t = Hold(capture, 0, t, true, 3 * Bit);
        }
        Send('A');
        Send(0x00);
        Send(0x55, stop: false);
        capture.Extend(t);
        var items = LogicDecoders.Uart(capture, 0, 9600, row: "TX");
        Assert.Equal([0x41L, 0x00L, 0x55L], items.Select(i => i.Value!.Value));
        Assert.Equal("0x41 'A'", items[0].Text);
        Assert.Null(items[0].Problem);
        Assert.Equal("framing error", items[2].Problem);
        Assert.Equal(0.001, items[0].Start, 9);
        Assert.Equal(0.001 + 10 * Bit, items[0].End, 9);
    }

    [Fact(DisplayName = "Logic analyzer: the SPI decoder reads mode 0 and mode 3 words while CS is low, MOSI and MISO together")]
    public void SpiDecoder()
    {
        foreach (int mode in new[] { 0, 3 })
        {
            const double Half = 1e-6;
            bool idle = 3 == mode;
            var capture = new LogicCapture(["SCK", "MOSI", "MISO", "CS"], [idle, false, false, true], 0);
            double t = 1e-5;
            t = Hold(capture, 3, t, false, Half);
            foreach (var (mosi, miso) in new[] { (0xA5, 0x3C), (0x01, 0xFF) })
            {
                for (int bit = 7; 0 <= bit; --bit)
                {
                    // Data changes on the edge before the sampling edge.
                    capture.Add(1, t, 0 != (mosi & (1 << bit)));
                    capture.Add(2, t, 0 != (miso & (1 << bit)));
                    if (3 == mode) t = Hold(capture, 0, t, false, Half);
                    t = Hold(capture, 0, t, true, Half);
                    if (0 == mode) t = Hold(capture, 0, t, false, Half);
                }
            }
            t = Hold(capture, 3, t, true, Half);
            // Clocks with CS high are not read.
            for (int i = 0; 8 > i; ++i)
            {
                t = Hold(capture, 0, t, !idle, Half);
                t = Hold(capture, 0, t, idle, Half);
            }
            capture.Extend(t);
            var items = LogicDecoders.Spi(capture, 0, 1, 2, 3, mode);
            Assert.Equal([0xA5L, 0x01L], items.Where(i => "MOSI" == i.Row).Select(i => i.Value!.Value));
            Assert.Equal([0x3CL, 0xFFL], items.Where(i => "MISO" == i.Row).Select(i => i.Value!.Value));
        }
    }

    [Fact(DisplayName = "Logic analyzer: the I2C decoder finds start, address, data, acknowledgments, and stop")]
    public void I2cDecoder()
    {
        const double Quarter = 2.5e-6;
        var capture = new LogicCapture(["SCL", "SDA"], [true, true], 0);
        double t = 1e-5;
        // Start: SDA falls while SCL is high, then SCL falls.
        t = Hold(capture, 1, t, false, Quarter);
        t = Hold(capture, 0, t, false, Quarter);
        void Byte(int value, bool ack)
        {
            for (int bit = 8; 0 <= bit; --bit)
            {
                bool level = 0 == bit ? !ack : 0 != (value & (1 << (bit - 1)));
                t = Hold(capture, 1, t, level, Quarter);
                t = Hold(capture, 0, t, true, 2 * Quarter);
                t = Hold(capture, 0, t, false, Quarter);
            }
        }
        Byte(0x3C << 1, ack: true);
        Byte(0x12, ack: true);
        Byte(0xFE, ack: false);
        // Stop: SDA low, SCL rises, SDA rises.
        t = Hold(capture, 1, t, false, Quarter);
        t = Hold(capture, 0, t, true, Quarter);
        t = Hold(capture, 1, t, true, Quarter);
        capture.Extend(t);
        var items = LogicDecoders.I2c(capture, 0, 1);
        Assert.Equal(["S", "Address 0x3C write ACK", "0x12 ACK", "0xFE NACK", "P"], items.Select(i => i.Text));
    }

    [Fact(DisplayName = "Logic analyzer: the I2S decoder reads left and right words, with the Philips format's one-bit delay")]
    public void I2sDecoder()
    {
        foreach (bool philips in new[] { false, true })
        {
            const double Half = 1e-6;
            var capture = new LogicCapture(["BCK", "WS", "DATA"], [false, false, false], 0);
            double t = 1e-5;
            uint[] words = [0x8001, 0x1234, 0x8001, 0x1234, 0, 0];
            var stream = new List<(bool Ws, bool Data)>();
            foreach (var (word, index) in words.Select((w, i) => (w, i)))
                for (int bit = 15; 0 <= bit; --bit) stream.Add((1 == index % 2, 0 != (word & (1u << bit))));
            for (int k = 0; stream.Count > k; ++k)
            {
                bool data = philips ? 0 < k && stream[k - 1].Data : stream[k].Data;
                capture.Add(1, t, stream[k].Ws);
                capture.Add(2, t, data);
                t = Hold(capture, 0, t, false, Half);
                t = Hold(capture, 0, t, true, Half);
            }
            capture.Extend(t);
            var items = LogicDecoders.I2s(capture, 0, 1, 2, philips);
            var full = items.Where(i => i.Text.EndsWith("(16 bits)")).ToList();
            Assert.Contains(full, i => "Left" == i.Row && 0x8001 == i.Value);
            Assert.Contains(full, i => "Right" == i.Row && 0x1234 == i.Value);
        }
    }
}
