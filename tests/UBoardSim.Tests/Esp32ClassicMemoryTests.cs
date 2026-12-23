// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32.Classic;

namespace UBoardSim.Tests;

/// <summary>
/// The classic ESP32's memory as each CPU sees it (ESP32 Technical Reference Manual sections 3.3.2.4 and 4.3): the flash through its
/// own MMU table, its own ROM data, and SRAM1 on both buses.
/// </summary>
public class Esp32ClassicMemoryTests
{
    static Esp32Bus New() => new(4 << 20, [0x24, 0x0A, 0xC4, 0, 0, 1]);

    [Fact(DisplayName = "ESP32: each CPU reads the flash through its own MMU table")]
    public void MmuTables()
    {
        var bus = New();
        bus.Flash[0x2_0000] = 2;
        bus.Flash[0x3_0000] = 3;
        bus.Write32(Esp32Bus.MmuPro, 2);
        bus.Write32(Esp32Bus.MmuApp, 3);
        Assert.Equal(2, bus.Read8(Esp32Bus.DbusLow));
        Assert.Equal(3, bus.AppCpu.Read8(Esp32Bus.DbusLow));
        // The instruction bus's first page, table entry 77.
        bus.Write32(Esp32Bus.MmuApp + 4 * 77, 2);
        Assert.Throws<UBoardSim.Xtensa.XtensaBusException>(() => bus.Fetch(Esp32Bus.IbusLow));
        Assert.True(bus.AppCpu.TryMapCode(Esp32Bus.IbusLow, out byte[] memory, out int offset, out _, out _));
        Assert.Equal(2, memory[offset]);
    }

    [Fact(DisplayName = "ESP32: SRAM1 is on the instruction bus too, its words in the reverse order and the bytes of each in the same")]
    public void Sram1()
    {
        var bus = New();
        bus.Write32(0x3FFE_0000, 0x4433_2211);
        bus.Write32(0x3FFF_FFFC, 0xDDCC_BBAA);
        bus.Write32(0x3FFF_FFF8, 0x8877_6655);
        Assert.Equal(0x4433_2211u, bus.Read32(0x400B_FFFC));
        Assert.Equal(0x22, bus.Read8(0x400B_FFFD));
        Assert.Equal(0xDDCC_BBAAu, bus.Fetch(0x400A_0000));
        Assert.Equal(0x6655_DDCCu, bus.Fetch(0x400A_0002));                    // an instruction across two words
        bus.Write32(0x400A_0008, 0x1234_5678);
        Assert.Equal(0x1234_5678u, bus.Read32(0x3FFF_FFF4));
    }

    [Fact(DisplayName = "ESP32: the APP CPU's ROM code has its own data, 0x3F10 past the PRO CPU's, and is otherwise the same")]
    public void AppRom()
    {
        var bus = New();
        // Literals: g_ticks_per_us_pro, the stack's top, and one outside the ROM's data.
        foreach (var (at, value) in new[] { (0x4000_8530u, 0x3FFE_01E0u), (0x4000_0560u, 0x3FFE_3F20u), (0x4000_0564u, 0x4_0020u) })
            bus.Load(at, BitConverter.GetBytes(value));
        Assert.Equal((0x3FFE_01E0u, 0x3FFE_40F0u), (bus.Read32(0x4000_8530), bus.AppCpu.Read32(0x4000_8530)));
        Assert.Equal(0x3FFE_7E30u, bus.AppCpu.Read32(0x4000_0560));
        Assert.Equal(0x4_0020u, bus.AppCpu.Read32(0x4000_0564));
    }
}
