// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, sections 3.2.1 (non-maskable interrupt) and 3.7.5.1 (Cortex-M33 EPPB registers).

using UBoardSim.Arm;
using UBoardSim.Rp2350;

namespace UBoardSim.Tests;

/// <summary>The Cortex-M33s' EPPB registers. The expected values are the data sheet's, not measured ones.</summary>
public class Rp2350PrivateBusTests
{
    const uint NmiMask0 = 0xE008_0000, NmiMask1 = 0xE008_0004, SleepControl = 0xE008_0008;
    const uint Resets = 0x4002_0000, Timer0 = 0x400B_0000, TimerEnable = Timer0 + 0x40, TimerForce = Timer0 + 0x44, Code = 0x2000_0100, Vectors = 0x2000_1000;

    readonly Rp2350Chip chip = new();

    CoreBus View(int core, bool privileged = true)
    {
        var view = new CoreBus(chip.Bus, core);
        view.SetSecurity(false, privileged);
        return view;
    }

    [Fact(DisplayName = "RP2350 EPPB: each core has its own NMI masks and SLEEPCTRL, for privileged code only, and a reset restores them")]
    public void Registers()
    {
        CoreBus first = View(0), second = View(1);
        first.Write32(NmiMask0, 0x8000_0001);
        first.Write32(NmiMask1, uint.MaxValue);
        first.Write32(SleepControl, uint.MaxValue);
        Assert.Equal((0x8000_0001u, 0xF_FFFFu, 7u), (first.Read32(NmiMask0), first.Read32(NmiMask1), first.Read32(SleepControl)));
        Assert.Equal((0u, 0u), (second.Read32(NmiMask0), second.Read32(NmiMask1)));
        first.Write32(SleepControl, 1);
        Assert.Equal(1u, first.Read32(SleepControl));       // WICENACK follows WICENREQ
        Assert.Throws<ArmBusException>(() => View(0, false).Read32(NmiMask0));
        Assert.Throws<ArmBusException>(() => View(0, false).Write32(NmiMask0, 0));
        chip.Reset();
        Assert.Equal(0u, View(0).Read32(NmiMask0));
    }

    [Fact(DisplayName = "RP2350 EPPB: an interrupt line in the NMI mask raises NMI, whatever PRIMASK says")]
    public void InterruptAsNmi()
    {
        const uint handler = Code + 0x40;
        var bus = View(0);
        bus.Write32(Resets, 0);
        bus.Write32(Vectors + 4 * CortexM33.ExceptionNmi, handler | 1);
        bus.Write16(Code, 0xE7FE);                          // b .
        bus.Write16(handler, 0xE7FE);
        var core = chip.Cores[0];
        core.Vtor = Vectors;
        core.Primask = true;
        core.SetRegister(13, 0x2000_8000);
        core.Pc = Code;
        bus.Write32(TimerEnable, 1);
        bus.Write32(TimerForce, 1);
        chip.RunRound();
        Assert.Equal(0, core.Ipsr);
        bus.Write32(NmiMask0, 1);
        chip.RunRound();
        Assert.Equal(CortexM33.ExceptionNmi, core.Ipsr);
        Assert.Equal(handler, core.Pc);
    }
}
