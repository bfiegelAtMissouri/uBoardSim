// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Core.Cpu;

/// <summary>
/// The data space above internal SRAM, up to 0xFFFF, when an external memory interface maps it: the CPU sends the
/// instructions' accesses there and adds the cycles they take beyond an internal access.
/// </summary>
public interface IExternalDataSpace
{
    /// <summary>True while the interface maps the space (SRE set).</summary>
    bool Enabled { get; }

    byte Read(int address);

    void Write(int address, byte value);

    /// <summary>The cycles a one-byte access to <paramref name="address"/> takes beyond an internal access.</summary>
    int ByteAccessCycles(int address);

    /// <summary>The cycles that pushing or popping a three-byte return address at <paramref name="address"/> takes
    /// beyond an internal stack.</summary>
    int ReturnAddressCycles(int address);
}
