// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Debug;

namespace UBoardSim.Arm;

/// <summary>
/// What a debugger sees of a multicore Arm chip: each core's registers, the memory map without the side effects of a
/// core's access (except at peripheral registers, which a debugger reads as the core would), and the chip's reset.
/// </summary>
public interface IArmDebugTarget
{
    /// <summary>The chip's breakpoints, steps, and halts.</summary>
    CoreExecutionControl Execution { get; }

    /// <summary>Register <paramref name="index"/> (r0 to r12, SP, LR, PC) of core <paramref name="core"/>.</summary>
    uint GetRegister(int core, int index);

    void SetRegister(int core, int index, uint value);

    /// <summary>The xPSR of core <paramref name="core"/>.</summary>
    uint GetXpsr(int core);

    /// <summary>Sets the flags of core <paramref name="core"/>'s xPSR; the other bits stay.</summary>
    void SetXpsrFlags(int core, uint value);

    /// <summary>The byte at <paramref name="address"/>, or null if nothing answers there.</summary>
    byte? DebugRead(uint address);

    /// <summary>Writes the byte at <paramref name="address"/>, the flash included; false if nothing takes it.</summary>
    bool DebugWrite(uint address, byte value);

    /// <summary>Resets the chip as its reset pin does.</summary>
    void DebugReset();
}
