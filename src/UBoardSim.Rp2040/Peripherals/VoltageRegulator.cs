// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, sections 2.10 and 2.12 (VREG_AND_CHIP_RESET).

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>VREG_AND_CHIP_RESET: the regulator's and brown-out detector's settings, held as written, and the cause of the
/// last chip reset. The supply is not modeled, so the regulator is always in regulation (ROK).</summary>
public sealed class VoltageRegulator : IRpDevice
{
    const uint Regulator = 0x0, BrownOut = 0x4, ChipReset = 0x8;
    const uint InRegulation = 0x1000, PowerOnReset = 0x100;
    readonly RegisterMemory registers = new((Regulator, 0xB1), (BrownOut, 0x91), (ChipReset, PowerOnReset));

    /// <summary>The core voltage at VREG_VOUT: VSEL (bits 4 to 7) 5 and below 0.80 V, then 0.05 V a step to 1.30 V; 0 with the
    /// regulator off (EN clear) or its output released (HIZ).</summary>
    public double OutputVolts
    {
        get
        {
            uint settings = registers[Regulator];
            if (1 != (settings & 3)) return 0;
            return 0.80 + 0.05 * Math.Max(0, (int)((settings >> 4) & 0xF) - 5);
        }
    }

    public uint Read(uint offset) => registers[offset] | (Regulator == offset ? InRegulation : 0);

    public void Write(uint offset, uint value) => registers[offset] = value;
}
