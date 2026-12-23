// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Arm;

namespace UBoardSim.Tests;

/// <summary>What wakes the Cortex-M0+ and the Cortex-M33 from WFE.</summary>
public class RpWaitForEventTests
{
    const uint SevOnPend = 0x10;

    /// <summary>Enables interrupt 0, writes <paramref name="systemControl"/> to SCR and <paramref name="primask"/> to
    /// PRIMASK, runs WFE, raises interrupt 0's line, and returns whether the core sleeps on.</summary>
    static bool SleepsThroughInterrupt(bool m33, uint systemControl, uint primask)
    {
        // ldr r0, =0xE000E100; movs r1, #1; str r1, [r0]; ldr r0, =0xE000ED10; str r2, [r0]; msr primask, r3; wfe; nop;
        // b .
        const string code = "0448012101600448026083f3108820bfc046fee700e100e010ed00e0";
        const int instructionsThroughWfe = 7;
        var bus = new ArmTestBus();
        bus.Write32(0x2000_0000, 0x2000_8000);
        bus.Write32(0x2000_0004, 0x2000_0101);
        bus.Write32(0x2000_0040, 0x2000_0111);
        Convert.FromHexString(code).CopyTo(bus.Ram, 0x100);
        if (m33)
        {
            var core = new CortexM33(bus);
            core.Reset(ArmTestBus.RamBase);
            core.SetRegister(2, systemControl);
            core.SetRegister(3, primask);
            for (int i = 0; instructionsThroughWfe > i; ++i) core.Step();
            Assert.True(core.Sleeping);
            core.SetInterruptLines([1, 0]);
            core.Step();
            return core.Sleeping;
        }
        else
        {
            var core = new CortexM0Plus(bus);
            core.Reset(ArmTestBus.RamBase);
            core.SetRegister(2, systemControl);
            core.SetRegister(3, primask);
            for (int i = 0; instructionsThroughWfe > i; ++i) core.Step();
            Assert.True(core.Sleeping);
            core.SetInterruptLines(1);
            core.Step();
            return core.Sleeping;
        }
    }

    [Theory(DisplayName = "WFE wakes for an interrupt the core can take, sleeps through one PRIMASK holds back, and wakes for it with SEVONPEND")]
    [InlineData(false)]
    [InlineData(true)]
    public void MaskedInterrupt(bool m33)
    {
        Assert.False(SleepsThroughInterrupt(m33, 0, 0));
        Assert.True(SleepsThroughInterrupt(m33, 0, 1));
        Assert.False(SleepsThroughInterrupt(m33, SevOnPend, 1));
    }
}
