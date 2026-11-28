// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.IO.Compression;
using UBoardSim.Core.Assembler;
using UBoardSim.Core.Loading;

namespace UBoardSim.Tests;

/// <summary>
/// The disassembler against avr-objdump: every 16-bit opcode, and the HEX files of the assembler and program tests
/// (tests/DisassemblerGolden, written by tools/gen_disassembler_golden.py). Also assembles the disassembly again and
/// checks that it gives back the same bytes.
/// </summary>
public class DisassemblerTests
{
    private static string GoldenPath(string name) => Path.Combine(AppContext.BaseDirectory, "DisassemblerGolden", name);

    [Fact(DisplayName = "Disassembler: every 16-bit opcode gives the text avr-objdump gives")]
    public void EveryOpcode()
    {
        using var file = File.OpenRead(GoldenPath("opcodes.txt.gz"));
        using var reader = new StreamReader(new GZipStream(file, CompressionMode.Decompress));
        var mismatches = new List<string>();
        int count = 0;
        while (reader.ReadLine() is { } line)
        {
            string[] fields = line.Split('\t', 3);
            ushort opcode = Convert.ToUInt16(fields[0], 16);
            var instruction = AvrDisassembler.Disassemble([opcode, 0], 4 * opcode);
            if (fields[2] != instruction.Text || int.Parse(fields[1]) != instruction.Words.Count)
            {
                mismatches.Add($"0x{opcode:x4}: avr-objdump \"{fields[2]}\", uBoardSim \"{instruction.Text}\"");
            }
            ++count;
        }
        Assert.Equal(65536, count);
        Assert.Empty(mismatches.Take(20));
    }

    public static TheoryData<string, string> HexFiles => new()
    {
        { "AssemblerGolden", "blink" },
        { "AssemblerGolden", "instructions" },
        { "AssemblerGolden", "syntax" },
        { "Programs", "blink" },
        { "Programs", "board_test" },
        { "Programs", "tft_test" },
        { "Programs", "timer0_blink" },
    };

    /// <summary>The flash words of a HEX file, and the byte ranges its records cover.</summary>
    private static (ushort[] Flash, List<(int Start, int End)> Ranges) LoadHex(string folder, string name)
    {
        var blocks = IntelHex.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, folder, name + ".hex")));
        var flash = new ushort[16 * 1024];
        var ranges = new List<(int Start, int End)>();
        foreach (var block in blocks)
        {
            for (int i = 0; block.Bytes.Length > i; ++i)
            {
                int address = block.Address + i;
                flash[address / 2] |= (ushort)(block.Bytes[i] << (8 * (address & 1)));
            }
            if (0 < ranges.Count && ranges[^1].End == block.Address)
            {
                ranges[^1] = (ranges[^1].Start, block.Address + block.Bytes.Length);
            }
            else
            {
                ranges.Add((block.Address, block.Address + block.Bytes.Length));
            }
        }
        return (flash, ranges);
    }

    [Theory(DisplayName = "Disassembler: a HEX file disassembles as avr-objdump disassembles it")]
    [MemberData(nameof(HexFiles))]
    public void HexFile(string folder, string name)
    {
        // avr-objdump leaves out runs of zero bytes (printing "..."), so every instruction it lists must match, and
        // every other instruction must be a zero word (NOP).
        var (flash, ranges) = LoadHex(folder, name);
        var expected = File.ReadAllLines(GoldenPath($"{folder}.{name}.lst"))
            .Select(line => line.Split('\t', 2))
            .ToDictionary(fields => Convert.ToInt32(fields[0], 16), fields => fields[1]);
        var actual = ranges.SelectMany(range => AvrDisassembler.DisassembleRange(flash, range.Start, range.End)).ToList();
        foreach (var instruction in actual)
        {
            if (expected.TryGetValue(instruction.Address, out string? text))
            {
                Assert.Equal($"{instruction.Address:x}\t{text}", $"{instruction.Address:x}\t{instruction.Text}");
            }
            else
            {
                Assert.Equal($"{instruction.Address:x}\tnop", $"{instruction.Address:x}\t{instruction.Text}");
            }
        }
        Assert.Empty(expected.Keys.Except(actual.Select(instruction => instruction.Address)));
    }

    [Theory(DisplayName = "Disassembler: assembling the disassembly gives back the same bytes")]
    [MemberData(nameof(HexFiles))]
    public void RoundTrip(string folder, string name)
    {
        var (flash, ranges) = LoadHex(folder, name);
        foreach (var (start, end) in ranges)
        {
            var source = string.Join('\n', new[] { $".org 0x{start:x}" }.Concat(
                AvrDisassembler.DisassembleRange(flash, start, end).Select(instruction => instruction.Text)));
            var result = AvrAssembler.Assemble(source);
            Assert.True(result.Succeeded, string.Join('\n', result.Errors));
            byte[] bytes = result.ToBinary();
            for (int address = start; end > address; ++address)
            {
                byte expected = (byte)(flash[address / 2] >> (8 * (address & 1)));
                Assert.True(expected == bytes[address], $"0x{address:x}: 0x{expected:x2} became 0x{bytes[address]:x2}");
            }
        }
    }

    [Fact(DisplayName = "Disassembler: two-word instructions, targets, and instructions the ATmega328P does not have")]
    public void Fields()
    {
        var call = AvrDisassembler.Disassemble([0x940E, 0x0123], 0x10);
        Assert.Equal("call", call.Mnemonic);
        Assert.Equal(4, call.Length);
        Assert.Equal(0x246, call.TargetAddress);
        Assert.True(call.OnAtmega328P);

        var branch = AvrDisassembler.Disassemble([0xF3F9], 0x100); // breq .-2
        Assert.Equal(0x100, branch.TargetAddress);

        Assert.False(AvrDisassembler.Disassemble([0x95D8], 0).OnAtmega328P); // elpm
        Assert.False(AvrDisassembler.Disassemble([0xFFFF], 0).OnAtmega328P); // not an instruction
        Assert.Equal(".word", AvrDisassembler.Disassemble([0xFFFF], 0).Mnemonic);
    }
}
