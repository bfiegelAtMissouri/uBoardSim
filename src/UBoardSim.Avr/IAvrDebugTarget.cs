// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: avr-gdb's address spaces (flash from 0, data from 0x800000, EEPROM from 0x810000).

using UBoardSim.Debug;

namespace UBoardSim.Avr;

/// <summary>
/// What a debugger sees of a chip with an AVR core: the core, its memories in avr-gdb's one address space without the side
/// effects of an instruction's access, and the chip's reset. <see cref="Execution"/>'s breakpoints are flash byte
/// addresses, and its watchpoints data addresses from <see cref="DataBase"/>.
/// </summary>
public interface IAvrDebugTarget
{
    /// <summary>Where a debugger finds the data space (registers, I/O, and SRAM). The flash is below it.</summary>
    const uint DataBase = 0x800000;

    /// <summary>Where a debugger finds the EEPROM.</summary>
    const uint EepromBase = 0x810000;

    /// <summary>The BREAK instruction.</summary>
    const ushort BreakOpcode = 0x9598;

    /// <summary>The chip's breakpoints, watchpoints, steps, and halts.</summary>
    CoreExecutionControl Execution { get; }

    /// <summary>The core.</summary>
    AvrCpu DebugCpu { get; }

    /// <summary>The byte at <paramref name="address"/>, or null if nothing answers there.</summary>
    byte? DebugRead(uint address);

    /// <summary>Writes the byte at <paramref name="address"/>; false if nothing takes it.</summary>
    bool DebugWrite(uint address, byte value);

    /// <summary>Resets the chip as power-on does.</summary>
    void DebugReset();
}
