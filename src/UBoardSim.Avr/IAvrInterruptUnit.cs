// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Avr;

/// <summary>What chooses the interrupt a core takes next, and what the core does as it enters and leaves one.</summary>
public interface IAvrInterruptUnit
{
    /// <summary>The vector to take now, as this unit names it, or -1 for none. <paramref name="enabled"/> is SREG's I bit.
    /// </summary>
    int Waiting(bool enabled);

    /// <summary>The core takes the interrupt that <see cref="Waiting"/> gave.</summary>
    void Enter(AvrCpu cpu, int vector);

    /// <summary>RETI has popped its return address.</summary>
    void Leave(AvrCpu cpu);
}
