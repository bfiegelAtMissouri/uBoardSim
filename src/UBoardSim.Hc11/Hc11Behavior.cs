// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Hc11;

/// <summary>
/// Which reference the simulator follows where Wookie 2.3.6 and the Motorola documentation disagree.
/// </summary>
/// <remarks>
/// Wookie 2.3.6 differs from the M68HC11 Reference Manual (M68HC11RM Rev. 6.1) and the Programming Reference Guide
/// (M68HC11ERG Rev. 2.1) in a number of places, found by running test programs in Wookie (tests/Hc11Golden
/// and tests/Hc11Quirks). <see cref="Wookie"/> reproduces each of them, so a program gives the same results in the
/// simulator as in Wookie. <see cref="Specification"/> follows the Motorola documents instead.
/// tools/measurements/wookie/WookieQuirks.md lists every difference.
/// </remarks>
public enum Hc11Behavior
{
    /// <summary>Same results as Wookie 2.3.6, including where Wookie disagrees with the Motorola documents.</summary>
    Wookie,

    /// <summary>The 68HC11 as the Motorola reference manual and programming reference guide describe it (the default).</summary>
    Specification,
}
