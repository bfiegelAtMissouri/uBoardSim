// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Debug;

namespace UBoardSim.Hc11;

/// <summary>
/// What a debugger sees of a chip with a 68HC11 core: the core, the memory map without the side effects of the core's
/// access (except at the I/O registers, which a debugger reads as the core would), and the chip's reset. The 68HC11
/// has no break instruction, so <see cref="Execution"/> halts only at breakpoints, watchpoints, steps, and
/// interrupts from the debugger.
/// </summary>
public interface IHc11DebugTarget
{
    /// <summary>The chip's breakpoints, watchpoints, steps, and halts.</summary>
    CoreExecutionControl Execution { get; }

    /// <summary>The core.</summary>
    Hc11Cpu DebugCpu { get; }

    /// <summary>The byte at <paramref name="address"/>, or null if nothing answers there.</summary>
    byte? DebugRead(uint address);

    /// <summary>Writes the byte at <paramref name="address"/>; false if nothing takes it.</summary>
    bool DebugWrite(uint address, byte value);

    /// <summary>Resets the chip as its reset pin does: the registers, and the PC from the reset vector.</summary>
    void DebugReset();
}
