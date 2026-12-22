// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Xtensa;

/// <summary>What a chip's memories and buses add to the time of its cores' instructions. Every method returns the cycles an
/// access makes the core wait.</summary>
public interface IXtensaTiming
{
    /// <summary>The size of the cache lines that <see cref="FetchLine"/> and <see cref="DataLine"/> are asked for: a power of
    /// 2.</summary>
    int LineSize { get; }

    /// <summary>The address is of external memory, which the core reaches through a cache.</summary>
    bool IsCached(uint address);

    /// <summary>The core fetches from the line of external memory at <paramref name="address"/>, after another line.</summary>
    int FetchLine(uint address);

    /// <summary>The core loads from or stores to the line of external memory at <paramref name="address"/>.</summary>
    int DataLine(uint address, bool write);

    /// <summary>The core reads an address it does not reach directly: a peripheral's
    /// register, or a memory on their bus.</summary>
    int SlowRead(uint address);

    /// <summary>The core writes such an address. The write goes on after the instruction; <paramref name="busy"/> is how long.
    /// </summary>
    int SlowWrite(uint address, out int busy);

    /// <summary>Changes whenever a line leaves the instruction cache: until then, a line it held is still there.</summary>
    int CodeCacheChanges { get; }
}
