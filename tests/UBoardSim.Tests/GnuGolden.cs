// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Ucsim.Processors;

namespace UBoardSim.Tests;

/// <summary>Compares what a uCSim assembler makes of a source with the bytes the GNU assembler and linker made of it, from the
/// files that tools/gen_*_assembler_golden.py write.</summary>
internal static class GnuGolden
{
    /// <summary>Assembles <paramref name="path"/> with .S, and compares it with the .bytes file beside it. The linker fills
    /// .text, which starts at <paramref name="textStart"/>, up to its alignment.</summary>
    public static void Check(string path, int textStart, Func<string, GnuAssemblyResult> assemble)
    {
        var result = assemble(File.ReadAllText(path + ".S"));
        Assert.True(result.Succeeded, string.Join("; ", result.Messages.Where(message => !message.IsWarning).Take(5).Select(message => $"{message.LineNumber}: {message.Text}")));
        var expected = new Dictionary<int, byte>();
        int textEnd = textStart, expectedEnd = 0;
        foreach (string[] row in File.ReadLines(path + ".bytes").Select(line => line.Split(' ')))
        {
            int address = Convert.ToInt32(row[0], 16);
            if ("end" == row[1])
            {
                // .text is the first section of the file.
                expectedEnd = 0 == expectedEnd ? address : expectedEnd;
                continue;
            }
            byte[] bytes = Convert.FromHexString(row[1]);
            for (int k = 0; bytes.Length > k; ++k) expected[address + k] = bytes[k];
        }
        // Rows of zeros are left out of the file.
        var assembled = result.Blocks.SelectMany(block => block.Bytes.Select((value, k) => (Address: block.Address + k, Value: value))).ToDictionary(item => item.Address, item => item.Value);
        Assert.NotEmpty(assembled);
        foreach (var (address, value) in assembled.OrderBy(item => item.Key))
        {
            var line = result.Listing.LastOrDefault(line => 0 < line.Bytes.Length && line.Address <= address && line.Address + line.Bytes.Length > address);
            Assert.True(expected.GetValueOrDefault(address) == value, $"0x{address:X8}: 0x{value:X2}, not 0x{expected.GetValueOrDefault(address):X2}, on line {line?.Line}: {line?.Source}");
        }
        textEnd += result.Blocks.First(block => textStart == block.Address).Bytes.Length;
        Assert.InRange(expectedEnd - textEnd, 0, 15);
        Assert.DoesNotContain(expected, item => 0 != item.Value && !assembled.ContainsKey(item.Key) && !(textEnd <= item.Key && expectedEnd > item.Key));
    }
}
