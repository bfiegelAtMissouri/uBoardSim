// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Rp2350.Peripherals;

namespace UBoardSim.Tests;

/// <summary>HSTX's outputs, a cycle of clk_hstx at a time, as a Pico 2 W's pins showed them
/// (tools/measurements/rp2350_hstx/measured_rp2350.txt).</summary>
public class Rp2350HstxTests
{
    const uint Csr = 0x00, ExpandShift = 0x24, ExpandTmds = 0x28, FifoStatus = 0x00, FifoWrite = 0x04;
    const uint Enable = 1, Expand = 2;
    const uint RawRepeat = 0x1000, Tmds = 0x2000, TmdsRepeat = 0x3000, Nop = 0xF000;
    const uint OneRawWord = 0x0100_0100, Rgb888 = 0x00F0_E8E0;

    /// <summary>CSR for a byte of the register on the 8 pins each cycle.</summary>
    static uint Bytes(uint shifts, uint flags = Expand) => 0x1000_0800 | shifts << 16 | flags;

    static Hstx Block(uint csr, uint expandShift, uint expandTmds, params uint[] words)
    {
        var hstx = new Hstx();
        for (uint pin = 0; Hstx.Pins > pin; ++pin) hstx.Control.Write(4 + 4 * pin, pin | pin << 8);
        hstx.Control.Write(ExpandShift, expandShift);
        hstx.Control.Write(ExpandTmds, expandTmds);
        foreach (uint word in words) hstx.Fifo.Write(FifoWrite, word);
        hstx.Control.Write(Csr, csr);
        hstx.Control.Write(Csr, csr | Enable);
        return hstx;
    }

    /// <summary>The first halves of the cycles that follow the first word's arrival, in hexadecimal.</summary>
    static string Run(Hstx hstx, int cycles)
    {
        bool started = false;
        hstx.WordShifted = _ => started = true;
        var shown = new List<string>();
        for (int i = 0; cycles + 20 > i && cycles > shown.Count; ++i)
        {
            hstx.Tick(1);
            if (started) shown.Add($"{hstx.Outputs.First:x2}");
        }
        return string.Join(' ', shown);
    }

    [Theory(DisplayName = "RP2350: HSTX's pins show the words, commands, and gaps that a Pico 2 W's do")]
    [InlineData(4u, 0u, OneRawWord, "11 22 33 44 55 66 77 88 55 55", new uint[] { 0x44332211, 0x88776655 })]
    [InlineData(6u, 0u, OneRawWord, "11 22 33 44 11 22 55 66 77 88 55 66 77 77", new uint[] { 0x44332211, 0x88776655 })]
    [InlineData(4u, Expand, OneRawWord, "11 22 33 44 55 66 77 88 55 55", new uint[] { 2, 0x44332211, 0x88776655 })]
    [InlineData(4u, Expand, OneRawWord, "11 22 33 44 11 11", new uint[] { 0xFFFF_0001, 0x44332211 })]
    [InlineData(1u, Expand, OneRawWord, "11 00 22 00 33 00", new uint[] { 1, 0x11, 1, 0x22, 1, 0x33 })]
    [InlineData(2u, Expand, OneRawWord, "11 12 21 22 31 32 00", new uint[] { 1, 0x1211, 1, 0x2221, 1, 0x3231 })]
    [InlineData(1u, Expand, OneRawWord, "11 22 33 44 55 00", new uint[] { 5, 0x11, 0x22, 0x33, 0x44, 0x55 })]
    [InlineData(1u, Expand, OneRawWord, "11 00 00 22 00", new uint[] { 1, 0x11, Nop, 1, 0x22 })]
    [InlineData(1u, Expand, OneRawWord, "11 00 00 00 00 22", new uint[] { 1, 0x11, Nop, Nop | 5, Nop, 1, 0x22 })]
    [InlineData(1u, Expand, 0x0100_0408u, "11 22 33 44 55 66 77 88 55", new uint[] { 8, 0x44332211, 0x88776655 })]
    [InlineData(2u, Expand, 0x0100_0408u, "11 22 22 33 33 44 55 66 66 77 88", new uint[] { 3, 0x44332211, 2, 0x88776655 })]
    [InlineData(1u, Expand, 0x0100_0204u, "21 32 21 32 21 32 54 ee 00", new uint[] { RawRepeat | 6, 0x87654321, 1, 0xEE })]
    [InlineData(1u, Expand, OneRawWord, "11 22 33 f0 f0", new uint[] { 0, 0x11, 0x1022, 0xF033 })]
    [InlineData(1u, Expand, 0x0208_0410u, "11 22 55 66 77", new uint[] { 0x4004, 0x44332211, 0x88776655 })]
    public void Commands(uint shifts, uint flags, uint expandShift, string expected, uint[] words) =>
        Assert.Equal(expected, Run(Block(Bytes(shifts, flags), expandShift, 0, words), expected.Split(' ').Length));

    [Theory(DisplayName = "RP2350: HSTX's TMDS symbols, and what clears their balance, are a Pico 2 W's")]
    [InlineData(OneRawWord, Rgb888, "10 81 07 1f ff fd 0d 20 10 81 07 1f ef 83 07 1f ef",
        new uint[] { Tmds | 4, 0x00102030, 0x00FF8001, 0x00102030, 0x00102030 })]
    [InlineData(OneRawWord, Rgb888, "10 81 07 1f ef 7f 0c 1f 10 81 07 1f ef 83 07 1f 10 7d 0c 1f ef 83 07 1f ef",
        new uint[] { TmdsRepeat | 6, 0x00102030 })]
    [InlineData(OneRawWord, Rgb888, "10 81 07 1f ef 7f 0c 1f 10 81 07 1f 10",
        new uint[] { TmdsRepeat | 1, 0x00102030, Nop, TmdsRepeat | 2, 0x00102030 })]
    [InlineData(OneRawWord, Rgb888, "10 81 07 1f 11 11 11 11 10 81 07 1f ef 7f 0c 1f ef",
        new uint[] { TmdsRepeat | 1, 0x00102030, 1, 0x11111111, TmdsRepeat | 2, 0x00102030 })]
    [InlineData(OneRawWord, Rgb888, "10 81 07 1f 11 11 11 11 10 81 07 1f ef 7f 0c 1f ef",
        new uint[] { TmdsRepeat | 1, 0x00102030, 0x4001, 0x11111111, TmdsRepeat | 2, 0x00102030 })]
    [InlineData(0x0208_0100u, Rgb888, "10 81 07 1f 1f c3 07 10 ef 7f 0c 1f e0 c1 f7 3f 10 81 07 1f 10",
        new uint[] { TmdsRepeat | 5, 0x00102030 })]
    [InlineData(0x0210_0100u, 0x0088_A39Du, "d8 f5 89 19 60 f1 04 1f ff 07 f8 3f 02 fc 2f 00 ff 03 04 10 02 04 d8 2f 02",
        new uint[] { Tmds | 6, 0x1234ABCD, 0xF81F07E0, 0xFFFF0000 })]
    public void TmdsSymbols(uint expandShift, uint expandTmds, string expected, uint[] words) =>
        Assert.Equal(expected, Run(Block(Bytes(4), expandShift, expandTmds, words), expected.Split(' ').Length));

    [Fact(DisplayName = "RP2350: clearing HSTX's EN clears the pins and keeps an endless command")]
    public void Restart()
    {
        var hstx = Block(Bytes(4), OneRawWord, 0, RawRepeat, 0x11111111);
        Assert.Equal("11 11 11 11 11", Run(hstx, 5));
        hstx.Control.Write(Csr, Bytes(4));
        Assert.Equal((0u, 0u), hstx.Outputs);
        hstx.Fifo.Write(FifoWrite, 1);
        hstx.Fifo.Write(FifoWrite, 0x88776655);
        hstx.Control.Write(Csr, Bytes(4) | Enable);
        Assert.Equal("01 00 00 00 01 00 00 00", Run(hstx, 8));
        Assert.Equal(1u, hstx.Fifo.Read(FifoStatus) & 0xFF);
        hstx.Reset();
        Assert.Equal(0x200u, hstx.Fifo.Read(FifoStatus));
    }

    /// <summary>CLKDIV, CLKPHASE, and the generated clock's level in each half of 6 cycles and of the idle ones after.</summary>
    [Theory(DisplayName = "RP2350: HSTX's generated clock keeps a Pico 2 W's phase, and stops while no word shifts")]
    [InlineData(4u, 0u, "00 00 11 11 00 00 11 11")]
    [InlineData(4u, 2u, "00 11 11 00 00 11 11 11")]
    [InlineData(4u, 6u, "11 00 00 11 11 00 00 00")]
    [InlineData(3u, 1u, "00 11 10 00 11 10 00 00")]
    [InlineData(1u, 1u, "10 10 10 10 10 10 11 11")]
    public void GeneratedClock(uint divisor, uint phase, string expected)
    {
        var hstx = new Hstx();
        hstx.Control.Write(4, 1u << 17);
        hstx.Fifo.Write(FifoWrite, 0);
        hstx.Control.Write(Csr, divisor << 28 | phase << 24 | 6u << 16 | Enable);
        bool started = false;
        hstx.WordShifted = _ => started = true;
        while (!started) hstx.Tick(1);
        var shown = new List<string>();
        for (int i = 0; 8 > i; ++i, hstx.Tick(1)) shown.Add($"{hstx.Outputs.First}{hstx.Outputs.Second}");
        Assert.Equal(expected, string.Join(' ', shown));
    }

    [Fact(DisplayName = "RP2350: HSTX's crossbar inverts, and gives SEL_P's bit and then SEL_N's")]
    public void Crossbar()
    {
        var hstx = new Hstx();
        hstx.Control.Write(4, 0u | 1u << 8);
        hstx.Control.Write(8, 0u | 1u << 8 | 1u << 16);
        (uint First, uint Second) TwoPins() => (hstx.Outputs.First & 3, hstx.Outputs.Second & 3);
        Assert.Equal((2u, 2u), TwoPins());
        hstx.Fifo.Write(FifoWrite, 0b1101);
        hstx.Control.Write(Csr, 0x1002_0200 | Enable);
        bool started = false;
        hstx.WordShifted = _ => started = true;
        while (!started) hstx.Tick(1);
        Assert.Equal((1u, 2u), TwoPins());
        hstx.Tick(1);
        Assert.Equal((1u, 1u), TwoPins());
    }
}
