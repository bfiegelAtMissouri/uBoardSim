// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.RiscV;

/// <summary>
/// What a chip's memories and buses add to the time of its core's instructions. The core asks when it reaches an address that
/// is not in its internal memory, with the cycle it does so (<see cref="RiscVCpu.Cycles"/>), and waits as told: at once for
/// an instruction or a store, and for a load only when an instruction uses the value or makes the next access.
/// </summary>
public interface IRiscVMemoryTiming
{
    /// <summary>The size of a line of the cache that external memory is reached through: a power of 2.</summary>
    int LineSize { get; }

    /// <summary>Whether instructions at <paramref name="address"/> come through the cache.</summary>
    bool IsCachedCode(uint address);

    /// <summary>The cycles until the instruction at <paramref name="address"/>, in the cached memory, is there. While
    /// <paramref name="arriving"/>, later parts of its line may still be on their way: the core asks again for each.</summary>
    int Fetch(uint address, ulong now, out bool arriving);

    /// <summary>The cycles beyond an internal memory's until a loaded value can be used; and in <paramref name="busy"/>, until the
    /// next load or store can begin.</summary>
    int Load(uint address, ulong now, out int busy);

    /// <summary>The cycles that a store makes the core wait.</summary>
    int Store(uint address);
}
