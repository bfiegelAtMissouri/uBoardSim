// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Rp2040;

namespace UBoardSim.Tests;

/// <summary>The RP2040's SYSCFG and VREG_AND_CHIP_RESET, by its data sheet (sections 2.4.2, 2.10, and 2.21).</summary>
public class Rp2040SystemTests
{
    [Fact(DisplayName = "RP2040: PROC0_NMI_MASK has a line taken as core 0's NMI though PRIMASK masks interrupts, once each time it rises")]
    public void NonMaskableInterrupt()
    {
        const uint nmiMask = 0x4000_4000, timerEnable = 0x4005_4000 + 0x38,
            timerForceSet = 0x4005_4000 + 0x2000 + 0x3C, timerForceClear = 0x4005_4000 + 0x3000 + 0x3C;
        const uint resetsClear = 0x4000_C000 + 0x3000, timerReset = 1 << 21, sysconfigReset = 1 << 18;
        const uint vectors = 0x2000_0000, counter = 0x2000_1000;
        // main: cpsid i; b . ; handler: ldr r0, =counter; ldr r1, [r0]; adds r1, #1; str r1, [r0]; bx lr
        const string main = "72b6fee7", handler = "024801680131016070470000" + "00100020";
        var chip = new Rp2040Chip();
        var bus = chip.Bus;
        bus.Write32(0, resetsClear, timerReset | sysconfigReset);
        bus.Write32(0, timerEnable, 1);
        bus.Write32(0, vectors, 0x2000_8000);
        bus.Write32(0, vectors + 4, 0x2000_0101);
        bus.Write32(0, vectors + 8, 0x2000_0111);
        Load(vectors + 0x100, main);
        Load(vectors + 0x110, handler);
        chip.Cores[0].Reset(vectors);
        chip.RunSeconds(0.001);

        bus.Write32(0, timerForceSet, 1);
        chip.RunSeconds(0.001);
        Assert.Equal(0u, bus.Read32(0, counter));
        bus.Write32(0, nmiMask, 1);
        chip.RunSeconds(0.001);
        Assert.Equal(1u, bus.Read32(0, counter));
        bus.Write32(0, timerForceClear, 1);
        chip.RunSeconds(0.001);
        bus.Write32(0, timerForceSet, 1);
        chip.RunSeconds(0.001);
        Assert.Equal(2u, bus.Read32(0, counter));

        void Load(uint address, string code)
        {
            foreach (byte value in Convert.FromHexString(code)) bus.Write8(0, address++, value);
        }
    }

    [Fact(DisplayName = "RP2040: VREG's ROK reads 1, whatever is written")]
    public void RegulatorInRegulation()
    {
        const uint regulator = 0x4006_4000;
        var bus = new Rp2040Chip().Bus;
        Assert.Equal(0x10B1u, bus.Read32(0, regulator));
        bus.Write32(0, regulator, 0xB1);
        Assert.Equal(0x10B1u, bus.Read32(0, regulator));
    }
}
