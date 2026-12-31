// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.IO.Compression;
using UBoardSim.Ucsim.Processors;

namespace UBoardSim.Tests;

/// <summary>uCSim's Cortex-M0+ assembler and disassembler against arm-none-eabi-as, ld, and objdump (tests/ArmGolden, from
/// tools/gen_arm_assembler_golden.py), and the assembler's messages.</summary>
public class UcsimArmAssemblerTests
{
    // Where the golden files' sections were linked.
    private static readonly GnuMemoryLayout Layout = new(0x1000_0200, 0x100F_FFFF, 0x1010_0000, 0x101F_FFFF, 0x2000_00C0, 0x2004_1FFF);

    [Theory(DisplayName = "uCSim Cortex-M0+ assembler: every byte is the GNU assembler's and linker's")]
    [InlineData("instructions")]
    [InlineData("registers")]
    public void Golden(string name) =>
        GnuGolden.Check(Path.Combine(AppContext.BaseDirectory, "ArmGolden", "Assembler", name), Layout.TextStart, source => ArmAssembler.Assemble(source, Layout));

    [Fact(DisplayName = "uCSim Cortex-M0+ disassembler: every 16-bit opcode, and the 32-bit instructions, as objdump names them")]
    public void Disassembly()
    {
        // What objdump knows and the Cortex-M0+ does not have (some of it is undefined, and some another core's).
        string[] others = ["", "cbz", "cbnz", "hlt", "setend", "setpan", "bxns", "blxns", "sevl"];
        using var file = new StreamReader(new GZipStream(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "ArmGolden", "disassembly.txt.gz")), CompressionMode.Decompress));
        int count = 0;
        while (file.ReadLine() is { } line)
        {
            // objdump names APSR and xPSR after other Arm processors' registers.
            string code = line[..line.IndexOf(' ')], expected = line[(code.Length + 1)..].Replace("CPSR_f", "APSR").Replace("CPSR", "APSR").Replace(" PSR", " XPSR");
            ushort first = Convert.ToUInt16(code[..4], 16), second = 8 == code.Length ? Convert.ToUInt16(code[4..], 16) : (ushort)0;
            string? text = ArmDisassembler.Disassemble(first, second, 0);
            string name = expected.Split(' ')[0];
            if (null == text)
            {
                bool reservedBits = 0x4700 == (first & 0xFF00) && 0 != (first & 7);
                Assert.True(others.Contains(name) || reservedBits || expected.EndsWith("{}") || name.StartsWith("cps") || name.StartsWith("nop"), $"{code} is {expected}");
                continue;
            }
            Assert.Equal((code, expected), (code, text));
            ++count;
        }
        Assert.True(55_000 < count, $"{count} instructions");
    }

    [Theory(DisplayName = "uCSim Cortex-M0+ assembler: a mistake's message says what to write")]
    [InlineData(" adds r0", "adds")]
    [InlineData(" mov r0, #5", "movs")]
    [InlineData(" movs r0, #256", "ldr r0, =1000")]
    [InlineData(" movs r0, count\n .data\ncount: .word 1", "#")]
    [InlineData(" movs r0, #count\n .data\ncount: .word 1", "ldr")]
    [InlineData(" movs r8, r0", "r0 to r7")]
    [InlineData(" and r0, r1", "ands")]
    [InlineData(" ands r0, #1", "register first")]
    [InlineData(" sub r0, r1", "subs")]
    [InlineData(" add r0, #1", "adds")]
    [InlineData(" str r0, count\n .data\ncount: .word 1", "ldr r1, =count")]
    [InlineData(" ldr r0, [r1, #2]", "multiple of 4")]
    [InlineData(" ldr r0, [r1, #128]", "[r1, r2]")]
    [InlineData(" ldrsb r0, [r1, #1]", "register")]
    [InlineData(" ldr r0, [r1], #4", "ldr")]
    [InlineData(" ldmia r0!, {r0, r1}", "leave out the !")]
    [InlineData(" push r0", "braces")]
    [InlineData(" push {r8}", "mov")]
    [InlineData(" pop {lr}", "pc")]
    [InlineData(" udiv r0, r1, r2", "does not have")]
    [InlineData(" cbz r0, x\nx:", "does not have")]
    [InlineData(" it eq", "does not have")]
    [InlineData(" moveq r0, r1", "only a branch")]
    [InlineData(" lda r0", "unknown instruction")]
    [InlineData(" b nowhere", "nowhere")]
    [InlineData(" bx label\nlabel:", "bl")]
    [InlineData(" beq far\n .space 300\nfar: nop", "reach")]
    [InlineData(" ldr r0, =1000\n .space 1100\n nop", ".ltorg")]
    [InlineData(" .data\n nop", ".text")]
    [InlineData(" .syntax divided", ".syntax unified")]
    [InlineData(" .macro inc", "this .macro has no .endm")]
    [InlineData("x: nop\nx: nop", "x")]
    [InlineData("#include \"nothing.h\"\n nop", "nothing.h")]
    [InlineData(" ldr r0, =SIO_BASE", "hardware/regs/addressmap.h")]
    [InlineData("#include \"hardware/regs/sio.h\"\n ldr r0, [r1, #SIO_GPIO_IN_OFFSET]", "hardware/platform_defs.h")]
    public void Errors(string source, string part)
    {
        var result = ArmAssembler.Assemble(" .syntax unified\n" + source, Layout);
        Assert.False(result.Succeeded);
        Assert.True(result.Messages.Any(message => !message.IsWarning && message.Text.Contains(part)), string.Join("; ", result.Messages.Select(message => message.Text)));
    }

    [Theory(DisplayName = "uCSim Cortex-M0+ assembler: what the chip or the pico-sdk would trip over gets a warning")]
    [InlineData(" nop", ".syntax unified")]
    [InlineData(" .syntax unified\n .global main\nmain: nop", ".thumb_func before main")]
    [InlineData(" .syntax unified\n .thumb_func\nmain: nop", ".global main")]
    [InlineData(" .syntax unified\n .global main\n .thumb_func\nmain: nop\n .thumb_func\nisr_systick: bx lr", ".global isr_systick")]
    public void Warnings(string source, string part)
    {
        var result = ArmAssembler.Assemble(source, Layout);
        Assert.True(result.Succeeded);
        Assert.Contains(result.Messages, message => message.IsWarning && message.Text.Contains(part));
    }
}
