// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Runtime.CompilerServices;
using UBoardSim.Arm;
using UBoardSim.Rp2040;

namespace UBoardSim.Ucsim.Processors;

/// <summary>What <see cref="ArmProcessor"/> needs of the core and the chip that they do not offer other projects. A name that no
/// longer exists there fails when it is first used, which every program does.</summary>
internal static class Rp2040Internals
{
    /// <summary>Reads a register of the System Control Space (0xE000E000 to 0xE000EFFF) as the program does.</summary>
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ReadScs")]
    public static extern uint ReadSystemRegister(CortexM0Plus core, uint address);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "WriteScs")]
    public static extern void WriteSystemRegister(CortexM0Plus core, uint address, uint value);

    /// <summary>SYST_CSR, whose COUNTFLAG a read as the program's would clear.</summary>
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "sysTickControl")]
    public static extern ref uint SysTickControl(CortexM0Plus core);

    /// <summary>The interrupt lines of the peripherals that both cores see alike.</summary>
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SharedInterruptLines")]
    public static extern uint PeripheralInterruptLines(Rp2040Chip chip);
}
