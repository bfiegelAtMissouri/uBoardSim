// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Buffers.Binary;
using UBoardSim.Esp32.C3;

namespace UBoardSim.Tests;

/// <summary>An ESP32-C3's cycles against those a XIAO ESP32C3 took (tools/measurements/c3_cycles/measured_xiao_esp32c3.txt).
/// </summary>
public class Esp32C3TimingTests
{
    private const uint Iram = 0x4038_0000, FlashData = 0x3C00_0000, FlashCode = 0x4200_0000, Data = 0x3FC9_0000;

    // The registers: t0, t1, t2, a0, a1.
    private const int T0 = 5, T1 = 6, T2 = 7, A0 = 10, A1 = 11;

    private static uint Lw(int rd, int rs, int offset = 0) => (uint)(offset << 20 | rs << 15 | 2 << 12 | rd << 7 | 0x03);
    private static uint Sw(int value, int rs) => (uint)(value << 20 | rs << 15 | 2 << 12 | 0x23);
    private static uint Add(int rd, int a, int b) => (uint)(b << 20 | a << 15 | rd << 7 | 0x33);
    private static uint MulDiv(int function, int rd, int a, int b) => (uint)(1 << 25 | b << 20 | a << 15 | function << 12 | rd << 7 | 0x33);
    private const uint Nop = 0x13, Fence = 0x0FF0_000F, Mret = 0x3020_0073, Ecall = 0x73;

    /// <summary>A chip at 160 MHz with the flash at 80 MHz, as Arduino's start-up leaves them.</summary>
    private static Esp32C3 Chip(bool quad)
    {
        var chip = new Esp32C3();
        var spi = chip.Bus.Peripherals.Spi0.Registers;
        spi.Set(0x08, quad ? 0x012C_2008u : 0x00AC_2008);
        spi.Set(0x14, 0x8000_0000);
        spi.Set(0x18, 0x2000_00C0);
        spi.Set(0x1C, quad ? 0x5C00_0005u : 0x5C00_0003);
        spi.Set(0x20, 0x7000_00BB);
        chip.Bus.Write32(0x600C_0058, 1u << 10 | 1); // the PLL
        chip.Bus.Write32(0x600C_0008, 5); // 160 MHz of 480
        Assert.Equal(160_000_000ul, chip.Bus.Peripherals.CpuHz);
        chip.Bus.Mmu[0] = 0;
        return chip;
    }

    private static int Run(Esp32C3 chip, uint a0, uint a1, params uint[] program)
    {
        for (int i = 0; program.Length > i; ++i) chip.Bus.Load(Iram + 4 * (uint)i, BitConverter.GetBytes(program[i]));
        chip.Core.InvalidateCode();
        chip.Core.SetX(A0, a0);
        chip.Core.SetX(A1, a1);
        chip.Core.Pc = Iram;
        ulong start = chip.Core.Cycles;
        while (Iram + 4 * (uint)program.Length != chip.Core.Pc) chip.Core.Step();
        return (int)(chip.Core.Cycles - start);
    }

    [Theory(DisplayName = "ESP32-C3 cache: a load waits for its word of the line, the next line for the whole of the one before, and an unused load for nothing")]
    [InlineData(true, 80, 16, 189)]
    [InlineData(false, 104, 32, 325)]
    public void DataLoads(bool quad, int first, int next, int line)
    {
        for (int word = 0; 8 > word; ++word)
        {
            var chip = Chip(quad);
            uint address = FlashData + 4 * (uint)word;
            Assert.Equal(3 + first - 1 + next * word, Run(chip, address, 0, Lw(T0, A0), Add(T1, T0, T0)), 1.0);
            Assert.InRange(Run(chip, address, 0, Lw(T0, A0), Add(T1, T0, T0)), 3, 3 + 7 * next);
        }
        var two = Chip(quad);
        Assert.Equal(line + first + 3, Run(two, FlashData, FlashData + 256, Lw(T0, A0), Add(T1, T0, T0), Lw(T0, A1), Add(T1, T0, T0)), 3.0);
        Assert.Equal(2, Run(Chip(quad), FlashData, 0, Lw(T0, A0), Nop));
    }

    [Fact(DisplayName = "ESP32-C3 cache: eight lines of a set stay, and a ninth takes the place of the first; invalidating it empties it")]
    public void Ways()
    {
        var chip = Chip(true);
        int Read(uint line) => Run(chip, FlashData + line * 0x800, 0, Lw(T0, A0), Add(T1, T0, T0), Fence, Fence, Fence, Fence, Fence, Fence,
            Fence, Fence, Fence, Fence, Fence, Fence, Fence, Fence, Fence, Fence, Fence, Fence, Fence, Fence, Fence, Fence, Fence, Fence, Fence, Fence);
        for (uint line = 0; 8 > line; ++line) Read(line);
        int held = Read(0);
        for (uint line = 0; 8 > line; ++line) Assert.Equal(held, Read(line));
        Read(8);
        Assert.Equal(held, Read(1));
        Assert.True(held + 70 < Read(0));
        Assert.Equal(held, Read(8));
        chip.Bus.Write32(0x600C_4028, 1);
        Assert.True(held + 70 < Read(8));
    }

    [Theory(DisplayName = "ESP32-C3 cache: code in the flash runs as its words come, and without waits once it is in the cache")]
    [InlineData(true, 49342 / 256.0)]
    [InlineData(false, 84294 / 256.0)]
    public void Code(bool quad, double cyclesPerLine)
    {
        var chip = Chip(quad);
        for (int i = 0; 0x2000 > i; i += 4) BinaryPrimitives.WriteUInt32LittleEndian(chip.Bus.Flash.AsSpan(i), Nop);
        int Lines()
        {
            chip.Core.Pc = FlashCode;
            ulong start = chip.Core.Cycles;
            for (int i = 0; 2048 > i; ++i) chip.Core.Step();
            return (int)(chip.Core.Cycles - start);
        }
        Assert.Equal(cyclesPerLine, Lines() / 256.0, 2.0);
        Assert.Equal(2048, Lines(), 200.0);
    }

    [Fact(DisplayName = "ESP32-C3 instructions: a division takes 35 cycles less its divisor's bits, MULH 5, a fence 4, a trap 4 and 5, and a stored load 1 more")]
    public void Instructions()
    {
        var chip = Chip(true);
        foreach (var (a, b, cycles) in new[] { (1000, 1, 34), (0, 3, 33), (int.MaxValue, 3, 33), (1000, 7, 32), (1000, 100, 28), (1000, 1000, 25), (7, 0, 35), (-1, 0xFFFF, 19) })
            Assert.Equal(cycles, Run(chip, (uint)a, (uint)b, MulDiv(5, T0, A0, A1)));
        foreach (var (a, b, cycles) in new[] { (1000, 7, 32), (-1000, 7, 32), (1000, -7, 31), (-1000, -7, 31) })
            Assert.Equal(cycles, Run(chip, (uint)a, (uint)b, MulDiv(4, T0, A0, A1)));
        Assert.Equal(1, Run(chip, 5, 3, MulDiv(0, T0, A0, A1)));
        Assert.Equal(5, Run(chip, 5, 3, MulDiv(1, T0, A0, A1)));
        Assert.Equal(4, Run(chip, 0, 0, Fence));
        Assert.Equal(3, Run(chip, Data, 0, Lw(T0, A0), Sw(T0, A0)));
        Assert.True(chip.Core.TryWriteCsr(0x305, Iram + 0x100));
        chip.Bus.Load(Iram + 0x100, BitConverter.GetBytes(Mret));
        chip.Bus.Load(Iram, BitConverter.GetBytes(Ecall));
        chip.Core.InvalidateCode();
        chip.Core.Pc = Iram;
        Assert.Equal(4, chip.Core.Step());
        Assert.Equal(5, chip.Core.Step());
    }

    [Theory(DisplayName = "ESP32-C3 peripherals: back-to-back reads take a XIAO's cycles, within 5 % or half a cycle")]
    [InlineData(0x6000_403Cu, 187 / 32.0)] // GPIO_IN
    [InlineData(0x600C_0060u, 63 / 32.0)] // SYSTEM
    [InlineData(0x6000_8050u, 1614 / 32.0)] // RTC_CNTL
    public void Reads(uint address, double cycles)
    {
        var program = Enumerable.Repeat(Lw(T0, A0), 33).ToArray();
        var chip = Chip(true);
        Assert.Equal(cycles, (Run(chip, address, 0, program) - Run(chip, Data, 0, Lw(T0, A0))) / 32.0, Math.Max(0.5, 0.05 * cycles));
    }
}
