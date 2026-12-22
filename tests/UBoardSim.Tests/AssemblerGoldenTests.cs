// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel

using UBoardSim.Avr;

namespace UBoardSim.Tests;

/// <summary>
/// Compares the assembler with GNU as. Each .s file in tests/AssemblerGolden (a .S file, with preprocessor directives and
/// &lt;avr/io.h&gt;, after avr-gcc's preprocessor) was assembled and linked by avr-as and
/// avr-ld (GNU Binutils 2.26, -mmcu=atmega328p, .text at address 0); tools/gen_assembler_golden.py wrote the bytes as
/// a .hex file and the lines on which avr-as warned as a .warnings file. uBoardSim must give the same bytes, write the same
/// Intel HEX text, and warn on the same lines.
/// </summary>
public class AssemblerGoldenTests
{
    private static string GoldenFolder => Path.Combine(AppContext.BaseDirectory, "AssemblerGolden");

    public static TheoryData<string> SourceFiles()
    {
        var data = new TheoryData<string>();
        foreach (string path in Directory.GetFiles(GoldenFolder).Where(path => ".s" == Path.GetExtension(path).ToLowerInvariant()).Order(StringComparer.Ordinal))
        {
            data.Add(Path.GetFileName(path));
        }
        return data;
    }

    [Theory(DisplayName = "Assembler matches GNU as")]
    [MemberData(nameof(SourceFiles))]
    public void MatchesGnuAs(string fileName)
    {
        string basePath = Path.Combine(GoldenFolder, Path.GetFileNameWithoutExtension(fileName));
        var result = UBoardSim.Core.Boards.AvrChipConfigs.Atmega328P.Assemble(File.ReadAllText(Path.Combine(GoldenFolder, fileName)));
        Assert.Empty(result.Errors);

        byte[] expected = ToBinary(IntelHex.Parse(File.ReadAllText(basePath + ".hex")));
        byte[] actual = result.ToBinary();
        int firstDifference = Enumerable.Range(0, Math.Min(expected.Length, actual.Length))
            .FirstOrDefault(i => expected[i] != actual[i], -1);
        if (0 <= firstDifference)
        {
            var listing = result.Listing.LastOrDefault(l => l.Bytes.Length > 0 && l.Address <= firstDifference);
            Assert.Fail($"First difference at 0x{firstDifference:X4}: GNU as 0x{expected[firstDifference]:X2}, "
                + $"uBoardSim 0x{actual[firstDifference]:X2}, source line {listing?.Line}: {listing?.Source.Trim()}");
        }
        Assert.Equal(expected.Length, actual.Length);

        // The Intel HEX text is the same as avr-objcopy's, record for record.
        Assert.Equal(File.ReadAllText(basePath + ".hex"), result.ToIntelHex());

        int[] expectedWarnings = File.ReadAllLines(basePath + ".warnings").Where(l => 0 < l.Length).Select(int.Parse).ToArray();
        Assert.Equal(expectedWarnings, result.Warnings.Select(w => w.Line).Distinct().Order().ToArray());
    }

    public static TheoryData<string> LinkedFiles()
    {
        var data = new TheoryData<string>();
        foreach (string path in Directory.GetFiles(Path.Combine(GoldenFolder, "linked"), "*.hex").Order(StringComparer.Ordinal))
        {
            data.Add(Path.GetFileNameWithoutExtension(path));
        }
        return data;
    }

    [Theory(DisplayName = "Assembler: a program with a global main has avr-gcc's vectors, start-up code, variables, and exit around it, on every AVR chip")]
    [MemberData(nameof(LinkedFiles))]
    public void MatchesAvrGcc(string name)
    {
        string[] parts = name.Split('.');
        var chip = typeof(UBoardSim.Core.Boards.AvrChipConfigs).GetFields().Select(field => field.GetValue(null))
            .Concat(typeof(UBoardSim.Core.Boards.AvrChipConfigs).GetProperties().Select(property => property.GetValue(null)))
            .OfType<UBoardSim.Core.Boards.AvrChipConfig>().First(chip => parts[1] == chip.Name.ToLowerInvariant());
        var result = chip.Assemble(File.ReadAllText(Path.Combine(GoldenFolder, "linked", parts[0] + ".S")));
        Assert.Empty(result.Errors);
        Assert.Empty(result.Warnings);
        Assert.True(result.HasStartup);
        byte[] expected = ToBinary(IntelHex.Parse(File.ReadAllText(Path.Combine(GoldenFolder, "linked", name + ".hex"))));
        Assert.Equal(Convert.ToHexString(expected), Convert.ToHexString(result.ToBinary()));
    }

    private static byte[] ToBinary(IReadOnlyList<IntelHexBlock> blocks)
    {
        int length = blocks.Count > 0 ? blocks.Max(b => b.Address + b.Bytes.Length) : 0;
        var image = new byte[length];
        foreach (var block in blocks)
        {
            block.Bytes.CopyTo(image, block.Address);
        }
        return image;
    }
}
