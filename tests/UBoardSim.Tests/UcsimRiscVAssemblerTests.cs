// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Ucsim.Processors;

namespace UBoardSim.Tests;

/// <summary>uCSim's RISC-V assembler against riscv32-esp-elf-as and ld (tests/RiscVGolden/Assembler, from
/// tools/gen_riscv_assembler_golden.py), and its messages.</summary>
public class UcsimRiscVAssemblerTests
{
    // Where the golden files' sections were linked.
    private static readonly RiscVMemoryLayout Layout = new(0x4200_0020, 0x423F_FFFF, 0x3C40_0000, 0x3C40_FFFF, 0x3FC8_0000, 0x3FCD_FFFF);

    [Theory(DisplayName = "uCSim RISC-V assembler: every byte is the GNU assembler's and linker's")]
    [InlineData("instructions")]
    [InlineData("registers")]
    public void Golden(string name)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "RiscVGolden", "Assembler", name);
        var result = RiscVAssembler.Assemble(File.ReadAllText(path + ".S"), Layout);
        Assert.True(result.Succeeded, string.Join("; ", result.Messages.Take(5).Select(message => $"{message.LineNumber}: {message.Text}")));
        var expected = new Dictionary<int, byte>();
        var ends = new List<int>();
        foreach (string[] row in File.ReadLines(path + ".bytes").Select(line => line.Split(' ')))
        {
            int address = Convert.ToInt32(row[0], 16);
            if ("end" == row[1])
            {
                ends.Add(address);
                continue;
            }
            byte[] bytes = Convert.FromHexString(row[1]);
            for (int k = 0; bytes.Length > k; ++k) expected[address + k] = bytes[k];
        }
        // Rows of zeros are left out of the file, and the linker fills .text to its alignment.
        var assembled = result.Blocks.SelectMany(block => block.Bytes.Select((value, k) => (Address: block.Address + k, Value: value))).ToDictionary(item => item.Address, item => item.Value);
        Assert.True(300 < assembled.Count || "registers" == name);
        Assert.All(assembled, item => Assert.True(expected.GetValueOrDefault(item.Key) == item.Value, $"0x{item.Key:X8}: 0x{item.Value:X2}, not 0x{expected.GetValueOrDefault(item.Key):X2}"));
        int textEnd = assembled.Keys.Where(address => 0x4000_0000 < address).Max() + 1;
        Assert.InRange(ends.Max() - textEnd, 0, 15);
        Assert.DoesNotContain(expected, item => 0 != item.Value && !assembled.ContainsKey(item.Key) && !(textEnd <= item.Key && ends.Max() > item.Key));
    }

    [Theory(DisplayName = "uCSim RISC-V assembler: a mistake's message says what to write")]
    [InlineData(" addi a0, a0", "addi")]
    [InlineData(" mv a0, 5", "li")]
    [InlineData(" addi A0, a0, 1", "lower case")]
    [InlineData(" addi a0, a0, 5000", "-2048")]
    [InlineData(" slli a0, a0, 32", "0 to 31")]
    [InlineData(" li a0, count\n .data\ncount: .word 1", "use la")]
    [InlineData(" push a0", "unknown instruction")]
    [InlineData(" amoadd.w a0, a1, (a2)", "does not have")]
    [InlineData(" lw a0, 4(5)", "")]
    [InlineData(" j nowhere", "nowhere")]
    [InlineData(" .data\n nop", ".text")]
    [InlineData(" .macro inc", ".macro is not supported")]
    [InlineData("x: nop\nx: nop", "x")]
    [InlineData("#include \"nothing.h\"\n nop", "nothing.h")]
    public void Errors(string source, string part)
    {
        var result = RiscVAssembler.Assemble(source, Layout);
        Assert.False(result.Succeeded);
        Assert.Contains(result.Messages, message => !message.IsWarning && message.Text.Contains(part));
    }

    [Fact(DisplayName = "uCSim RISC-V assembler: the object file is Intel HEX with the addresses' upper halves")]
    public void ObjectFile()
    {
        var processor = new RiscVProcessor();
        string[] lines = processor.ObjectText(processor.Assemble(" li a0, 1\n .data\nx: .byte 7\n"))!.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Contains(":020000044200B8", lines);
        Assert.Contains(":02002000054594", lines);
        Assert.Contains(":0100000007F8", lines);
        Assert.Equal(":00000001FF", lines[^1]);
        Assert.Null(processor.ObjectText(processor.Assemble(" lix a0, 1\n")));
    }
}
