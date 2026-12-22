// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel

using UBoardSim.Core.Peripherals;
using UBoardSim.Avr;

namespace UBoardSim.Tests;

/// <summary>
/// The Intel HEX reader. The well-formed files here were written by avr-objcopy (GNU Binutils 2.26) from the 16 bytes
/// 01 02 ... 10, at different addresses.
/// </summary>
public class IntelHexTests
{
    private static readonly byte[] Sixteen = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16];

    /// <summary>avr-objcopy -I binary -O ihex: the 16 bytes at address 0.</summary>
    private const string AtZero = """
        :100000000102030405060708090A0B0C0D0E0F1068
        :00000001FF
        """;

    /// <summary>The 16 bytes at 0xFFF8, across the 64 KB boundary: an extended segment address record (02).</summary>
    private const string AcrossSegment = """
        :08FFF8000102030405060708DD
        :020000021000EC
        :08000000090A0B0C0D0E0F1094
        :040000030000FFF802
        :00000001FF
        """;

    /// <summary>The 16 bytes at 0x10FFF8: extended linear address records (04) and a start linear address (05).</summary>
    private const string AcrossLinear = """
        :020000040010EA
        :08FFF8000102030405060708DD
        :020000040011E9
        :08000000090A0B0C0D0E0F1094
        :040000050010FFF8F0
        :00000001FF
        """;

    [Fact(DisplayName = "Intel HEX: reads a data record at address 0")]
    public void DataRecordAtZero()
    {
        var block = Assert.Single(IntelHex.Parse(AtZero));
        Assert.Equal(0, block.Address);
        Assert.Equal(Sixteen, block.Bytes);
    }

    [Fact(DisplayName = "Intel HEX: applies extended segment address records (type 02) and ignores type 03")]
    public void ExtendedSegmentAddress()
    {
        var blocks = IntelHex.Parse(AcrossSegment);
        Assert.Equal([0xFFF8, 0x10000], blocks.Select(b => b.Address));
        Assert.Equal(Sixteen, blocks.SelectMany(b => b.Bytes));
    }

    [Fact(DisplayName = "Intel HEX: applies extended linear address records (type 04) and ignores type 05")]
    public void ExtendedLinearAddress()
    {
        var blocks = IntelHex.Parse(AcrossLinear);
        Assert.Equal([0x10FFF8, 0x110000], blocks.Select(b => b.Address));
        Assert.Equal(Sixteen, blocks.SelectMany(b => b.Bytes));
    }

    [Fact(DisplayName = "Intel HEX: accepts Windows line endings, lowercase digits, and blank lines")]
    public void LineEndingsAndCase()
    {
        string text = "\r\n:100000000102030405060708090a0b0c0d0e0f1068\r\n\r\n:00000001ff\r\n";
        var block = Assert.Single(IntelHex.Parse(text));
        Assert.Equal(Sixteen, block.Bytes);
    }

    [Fact(DisplayName = "Intel HEX: ignores lines after the end-of-file record")]
    public void StopsAtEndOfFile()
    {
        var block = Assert.Single(IntelHex.Parse(AtZero + "\nthis is not a record\n"));
        Assert.Equal(0, block.Address);
    }

    [Fact(DisplayName = "Intel HEX: loads the bytes into program memory, low byte of each word first")]
    public void LoadIntoProgramMemory()
    {
        var cpu = new AvrCpu(new ushort[0x4000], new AvrDataSpace());
        Assert.Equal(16, IntelHex.Load(AtZero, cpu));
        Assert.Equal(0x0201, cpu.ProgramMemory[0]);
        Assert.Equal(0x0A09, cpu.ProgramMemory[4]);
        Assert.Equal(0x100F, cpu.ProgramMemory[7]);
        Assert.Equal(0, cpu.ProgramMemory[8]);
    }

    [Fact(DisplayName = "Intel HEX: rejects data that does not fit in flash, and writes nothing")]
    public void RejectsDataBeyondFlash()
    {
        var cpu = new AvrCpu(new ushort[0x4000], new AvrDataSpace()); // 32 KB, as on the ATmega328P
        var error = Assert.Throws<IntelHexException>(() => IntelHex.Load(AcrossSegment, cpu));
        Assert.Contains("does not fit", error.Message);
        Assert.All(cpu.ProgramMemory, word => Assert.Equal(0, word));
    }

    [Theory(DisplayName = "Intel HEX: reports malformed records with the line number")]
    [InlineData(":100000000102030405060708090A0B0C0D0E0F1069\n:00000001FF", 1, "Checksum error: the record has 69, but its bytes give 68.")]
    [InlineData("100000000102030405060708090A0B0C0D0E0F1068\n:00000001FF", 1, "A record must start with ':'.")]
    [InlineData(":00000001FF0", 1, "odd number")]
    [InlineData(":0F0000000102030405060708090A0B0C0D0E0F1069\n:00000001FF", 1, "byte count says 15 data bytes, but the record has 16")]
    [InlineData(":00000006FA\n:00000001FF", 1, "Unknown record type 06.")]
    [InlineData(":1000000001020304050607G8090A0B0C0D0E0F1068", 1, "\"G8\" is not a hexadecimal byte.")]
    [InlineData(":100000000102030405060708090A0B0C0D0E0F1068\n:0100000002FD\n:0000", 3, "too short")]
    public void MalformedRecords(string text, int lineNumber, string message)
    {
        var error = Assert.Throws<IntelHexException>(() => IntelHex.Parse(text));
        Assert.Equal(lineNumber, error.LineNumber);
        Assert.Contains(message, error.Message);
        Assert.StartsWith($"Line {lineNumber}: ", error.Message);
    }

    [Fact(DisplayName = "Intel HEX: reports a file with no end-of-file record")]
    public void MissingEndOfFile()
    {
        var error = Assert.Throws<IntelHexException>(() =>
            IntelHex.Parse(":100000000102030405060708090A0B0C0D0E0F1068\n"));
        Assert.Equal(0, error.LineNumber);
        Assert.Contains("no end-of-file record", error.Message);
    }
}
