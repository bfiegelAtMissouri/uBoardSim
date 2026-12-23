// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Arm;
using UBoardSim.Rp2040;
using UBoardSim.Rp2040.Peripherals;

namespace UBoardSim.Tests;

/// <summary>PIO's OUT_STICKY, as measured on a Pico 2 W (tools/measurements/rp2350_shared), and the RP2040's
/// unconnected DBG_PADOUT bits.</summary>
public class RpPioStickyTests
{
    const uint Control = 0x000, PadOut = 0x03C, PadEnable = 0x040, Memory = 0x048, FirstMachine = 0x0C8, MachineSize = 0x18;
    const uint ExecControl = 0x04, Instruction = 0x10, PinControl = 0x14;
    const uint Sticky = 1u << 17, WrapWholeMemory = 0x1F000;
    const ushort SetOne = 0xE001, SetZeroOnce = 0xE000, Loop = 0;

    /// <summary>Machine <paramref name="high"/> sets GPIO 0 once and loops; the other clears it once and loops. Returns
    /// GPIO 0 in the cycles from the clear on.</summary>
    static string AfterClear(uint high, uint execControl, bool restart = false)
    {
        uint low = 1 - high;
        var pio = new Pio(0, new Gpio(), false);
        pio.Write(Memory + 4 * 0, SetOne);
        pio.Write(Memory + 4 * 1, Loop | 1);
        pio.Write(Memory + 4 * 2, SetZeroOnce);
        pio.Write(Memory + 4 * 3, Loop | 3);
        for (uint machine = 0; 2 > machine; ++machine)
        {
            uint registers = FirstMachine + machine * MachineSize;
            pio.Write(registers + ExecControl, WrapWholeMemory | (high == machine ? execControl : 0));
            pio.Write(registers + PinControl, 1u << 26);        // SET_COUNT 1
            pio.Write(registers + Instruction, high == machine ? 0u : 2u);
        }
        pio.Write(Control, 1u << (int)high);
        pio.Tick(20);
        Assert.Equal(1u, pio.Read(PadOut) & 1);
        if (restart) pio.Write(Control, 1u << (int)high | 0x10u << (int)high);
        pio.Write(Control, 3);
        string shown = "";
        for (int i = 0; 6 > i; ++i)
        {
            pio.Tick(1);
            shown += pio.Read(PadOut) & 1;
        }
        return shown;
    }

    [Fact(DisplayName = "PIO: OUT_STICKY asserts a machine's last SET again each cycle, over lower-numbered machines, until SM_RESTART")]
    public void StickySet()
    {
        Assert.Equal("000000", AfterClear(0, 0));
        Assert.Equal("011111", AfterClear(0, Sticky));
        Assert.Equal("111111", AfterClear(1, Sticky));
        Assert.Equal("000000", AfterClear(0, Sticky, restart: true));
    }

    [Theory(DisplayName = "PIO: DBG_PADOUT and DBG_PADOE read bits 30 and 31 as 0 on the RP2040, which has 30 GPIOs")]
    [InlineData(false, 0u)]
    [InlineData(true, 0xC000_0000u)]
    public void UnconnectedPins(bool rp2350, uint expected)
    {
        var pio = new Pio(0, new Gpio(), rp2350);
        pio.Write(FirstMachine + PinControl, 2u << 26 | 30u << 5);  // SET_COUNT 2, SET_BASE 30
        pio.Write(FirstMachine + Instruction, 0xE003);              // set pins, 3
        pio.Write(FirstMachine + Instruction, 0xE083);              // set pindirs, 3
        Assert.Equal((expected, expected), (pio.Read(PadOut), pio.Read(PadEnable)));
    }
}
