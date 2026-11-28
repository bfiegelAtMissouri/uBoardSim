// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel

using ATMegaSim.Core.Assembler;
using ATMegaSim.Core.Cpu;
using ATMegaSim.Core.Loading;
using ATMegaSim.Core.Peripherals;

namespace ATMegaSim.Tests;

/// <summary>
/// The assembler's errors, listing, and symbols, and a program it assembles running in the simulator. The bytes for
/// valid programs are compared with GNU as in <see cref="AssemblerGoldenTests"/>.
/// </summary>
public class AssemblerTests
{
    [Theory(DisplayName = "Assembler reports the error and its line")]
    [InlineData("ldi r15, 1", 1, "ldi needs a register in r16-r31 as operand 1, not r15")]
    [InlineData("nop\nldi r16, 256", 2, "ldi constant 256 is out of range (-128 to 255)")]
    [InlineData("ldi r16, -129", 1, "ldi constant -129 is out of range (-128 to 255)")]
    [InlineData("cbr r16, -1", 1, "cbr constant -1 is out of range (0 to 255)")]
    [InlineData("std Z+64, r1", 1, "std displacement 64 is out of range (0 to 63)")]
    [InlineData("in r16, 64", 1, "in I/O address 64 is out of range (0 to 63)")]
    [InlineData("sbi 32, 1", 1, "sbi I/O address 32 is out of range (0 to 31)")]
    [InlineData("sbi 0, 8", 1, "sbi bit number 8 is out of range (0 to 7)")]
    [InlineData("adiw r25, 1", 1, "adiw needs r24, r26, r28, or r30, not r25")]
    [InlineData("adiw r24, 64", 1, "adiw constant 64 is out of range (0 to 63)")]
    [InlineData("movw r1, r2", 1, "movw needs an even register (the low register of a pair), not r1")]
    [InlineData("mulsu r24, r16", 1, "mulsu needs a register in r16-r23 as operand 1, not r24")]
    [InlineData("lds r1, 0x10000", 1, "lds data address 65536 is out of range (0 to 65535)")]
    [InlineData("ld r1, Y+1", 1, "use ldd for a displacement")]
    [InlineData("ld r1, W", 1, "ld needs a pointer register (X, X+, -X, Y, Y+, -Y, Z, Z+, or -Z), not \"W\"")]
    [InlineData("lpm r1, Y", 1, "lpm reads through Z or Z+, not \"Y\"")]
    [InlineData("add r1", 1, "add takes 2 operands, not 1")]
    [InlineData("ret r1", 1, "ret takes no operands")]
    [InlineData("add r1, 5", 1, "add needs a register (r0-r31) as operand 2, not \"5\"")]
    [InlineData("brne far\n.org 0x100\nfar: nop", 1, "brne target is 127 words away; brne reaches -64 to +63 words")]
    [InlineData("rjmp .+4096", 1, "rjmp target is 2048 words away; rjmp reaches -2048 to +2047 words")]
    [InlineData("jmp 1", 1, "jmp target 0x1 is an odd address")]
    [InlineData("call 0x8000", 1, "call target 0x8000 is outside the 32 KB flash")]
    [InlineData("rjmp .+1", 1, "is an odd address")]
    [InlineData("elpm", 1, "the ATmega328P does not have the ELPM instruction")]
    [InlineData("xch Z, r1", 1, "the ATmega328P does not have the XCH instruction")]
    [InlineData("foo r1", 1, "unknown instruction \"foo\"")]
    [InlineData(".bogus 1", 1, "unknown directive .bogus")]
    [InlineData("here: nop\nhere: nop", 2, "symbol \"here\" is already defined")]
    [InlineData("ldi r16, MISSING", 1, "\"MISSING\" uses a symbol that is not defined")]
    [InlineData(".org 0x10\n.org 0x8", 2, ".org 0x8 would move backward from 0x10")]
    [InlineData(".space COUNT\n.equ COUNT, 2", 1, "must use only symbols defined above it")]
    [InlineData("nop\n.byte 1\nnop", 3, "instruction at odd address 0x3")]
    [InlineData(".byte 256", 1, "byte value 256 is out of range (-128 to 255)")]
    [InlineData("ldi r16, 1/0", 1, "division by zero")]
    [InlineData("ldi r16, (1+2", 1, "missing ')' in expression")]
    [InlineData("ldi r16, 0x1G", 1, "bad number \"0x1G\"")]
    [InlineData(".data\n.byte 1", 2, "only the .text section is supported")]
    [InlineData(".include \"m328pdef.inc\"", 1, ".include is not supported")]
    [InlineData(".org 0x7FFE\nnop\nnop", 3, "address 0x8000 is outside the 32 KB flash")]
    [InlineData(".equ LABEL, 1\nLABEL: nop", 2, "symbol \"LABEL\" is already defined")]
    public void ReportsErrors(string source, int line, string message)
    {
        var result = AvrAssembler.Assemble(source);
        Assert.False(result.Succeeded);
        Assert.Empty(result.Blocks);
        Assert.Contains(result.Errors, e => e.Line == line && e.Text.Contains(message, StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Assembler reports every error, each with its line, in line order")]
    public void ReportsAllErrors()
    {
        var result = AvrAssembler.Assemble("ldi r1, 1\nnop\nfoo\nin r0, 99");
        Assert.Equal([1, 3, 4], result.Errors.Select(e => e.Line));
    }

    [Fact(DisplayName = "Assembler warns about LD with the pointer's own register and post-increment")]
    public void WarnsAboutUndefinedPointerUse()
    {
        var result = AvrAssembler.Assemble("ld r26, X\nld r26, X+");
        Assert.True(result.Succeeded);
        var warning = Assert.Single(result.Warnings);
        Assert.Equal(2, warning.Line);
        Assert.Contains("undefined", warning.Text, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Assembler listing gives each source line its address and bytes")]
    public void Listing()
    {
        var result = AvrAssembler.Assemble("""
            ; comment
            start:  ldi r16, 0x10
                    jmp start
            .byte 1, 2
            """);
        Assert.True(result.Succeeded);
        Assert.Equal(4, result.Listing.Count);
        Assert.Equal((1, 0, 0), (result.Listing[0].Line, result.Listing[0].Address, result.Listing[0].Bytes.Length));
        Assert.Equal(0, result.Listing[1].Address);
        Assert.Equal([0x00, 0xE1], result.Listing[1].Bytes);
        Assert.Equal(2, result.Listing[2].Address);
        Assert.Equal([0x0C, 0x94, 0x00, 0x00], result.Listing[2].Bytes);
        Assert.Equal(6, result.Listing[3].Address);
        Assert.Equal([1, 2], result.Listing[3].Bytes);
        Assert.Equal("start:  ldi r16, 0x10", result.Listing[1].Source);
    }

    [Fact(DisplayName = "Assembler symbols hold labels as byte addresses and .equ values")]
    public void Symbols()
    {
        var result = AvrAssembler.Assemble("nop\nloop: rjmp loop\n.equ LED, 5\nvalue = LED * 2");
        Assert.True(result.Succeeded);
        Assert.Equal(2, result.Symbols["loop"]);
        Assert.Equal(5, result.Symbols["LED"]);
        Assert.Equal(10, result.Symbols["value"]);
    }

    [Fact(DisplayName = "Intel HEX written by the assembler reads back as the same bytes")]
    public void IntelHexRoundTrip()
    {
        var result = AvrAssembler.Assemble("nop\n.org 0x20\n.byte 1, 2, 3\n.balign 2\nrjmp .-2");
        Assert.True(result.Succeeded);
        var blocks = IntelHex.Parse(result.ToIntelHex());
        Assert.Equal(result.ToBinary(), blocks.SelectMany(b => b.Bytes));
    }

    /// <summary>
    /// tests/AssemblerGolden/blink.s, assembled by ATMegaSim, toggles PB5 through PINB. One pass of its loop is
    /// SBI (2) + RCALL (3) + the delay routine + RJMP (2). The delay routine is 3 PUSH (6) + 3 LDI (3) +
    /// 1,600,000 passes of SUBI/SBCI/SBCI/BRNE at 5 cycles less 1 for the last BRNE (7,999,999) + 3 POP (6) + RET
    /// (4). Together: 8,000,025 cycles.
    /// </summary>
    [Fact(DisplayName = "blink.s assembled by ATMegaSim runs: PB5 toggles every 8,000,025 cycles")]
    public void AssembledBlinkRuns()
    {
        string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "AssemblerGolden", "blink.s"));
        var result = AvrAssembler.Assemble(source);
        Assert.True(result.Succeeded);
        var cpu = new AvrCpu(new ushort[0x4000], 0x800);
        foreach (var block in result.Blocks)
        {
            cpu.LoadProgramBytes(block.Bytes, block.Address);
        }
        var portB = new AvrIoPort(cpu, AvrPortConfigs.PortB);
        var toggles = new List<long>();
        portB.AddListener((value, oldValue) =>
        {
            if (0 != ((value ^ oldValue) & (1 << 5)))
            {
                toggles.Add(cpu.Cycles);
            }
        });
        while (toggles.Count < 3)
        {
            AvrInstruction.Execute(cpu);
            cpu.Tick();
            Assert.True(cpu.Cycles < 30_000_000, "PB5 did not toggle three times.");
        }
        Assert.Equal(8_000_025, toggles[1] - toggles[0]);
        Assert.Equal(8_000_025, toggles[2] - toggles[1]);
        Assert.Equal(0x08FF, cpu.SP);
    }
}
