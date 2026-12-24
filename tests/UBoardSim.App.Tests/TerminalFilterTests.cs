// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.App.Tests;

public class TerminalFilterTests
{
    [Theory(DisplayName = "Serial Monitor: a terminal's titles, colors, and cursor moves are left out, and the text around them stays")]
    [InlineData("\x1B]0;🐍Wi-Fi: off | code.py | 10.3.2\x1B\\hello\n", "hello\n")]
    [InlineData("a\x1B]0;title\ab", "ab")]
    [InlineData("\x1B[1;31mred\x1B[0m plain", "red plain")]
    [InlineData("22 °C]\\[\n", "22 °C]\\[\n")]
    [InlineData("noise\x1B]no end\nnext line\n", "noise\nnext line\n")]
    public void Sequences(string received, string shown) => Assert.Equal(shown, new TerminalFilter().Text(received));

    [Fact(DisplayName = "Serial Monitor: a sequence may arrive in pieces")]
    public void Pieces()
    {
        var filter = new TerminalFilter();
        Assert.Equal("xy", string.Concat(new[] { "x\x1B", "]0;ti", "tle\x1B", "\\y" }.Select(filter.Text)));
    }
}
