// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.C3;

/// <summary>
/// The time an ESP32-C3's RTC fast memory takes, as measured on a XIAO ESP32C3 (tools/measurements/c3_cycles, RtcTimes). It gives a
/// 32-bit word every 2 cycles. The core asks for each word of its code as soon as it has the one before, so a jump waits for one
/// that it does not need. A load takes 1 cycle more than one from SRAM and a store 2, and the core's next words come later by as
/// long as the memory is busy with it, and 1 cycle more unless another load or store follows.
/// </summary>
sealed class RtcMemoryPort
{
    const int WordTime = 2, LoadTime = 2, StoreTime = 3;

    // The word the core had last, when it came, and the instructions since the last load or store.
    uint word = uint.MaxValue;
    ulong cameAt;
    uint asked;
    int sinceAccess = 2;

    /// <summary>The cycles until the core has the word at <paramref name="address"/>.</summary>
    public int Fetch(uint address, ulong now, bool jumped)
    {
        uint wanted = address >> 2;
        // The second half of an instruction that goes on in the next word is asked for by itself.
        if (jumped || 0 == (asked & 2) || address != asked + 2) ++sinceAccess;
        asked = address;
        if (!jumped && word == wanted) return 0;
        ulong next = cameAt + WordTime;
        cameAt = Math.Max(now, jumped || word + 1 != wanted ? next + WordTime : next);
        word = wanted;
        return (int)(cameAt - now);
    }

    /// <summary>The cycles that a load holds the core beyond its own.</summary>
    public int Load() => Access(LoadTime);

    public int Store() => Access(StoreTime);

    int Access(int time)
    {
        // The one before had a cycle for what follows it, which this one does not need.
        cameAt += (ulong)(1 < sinceAccess ? time + 1 : time);
        sinceAccess = 0;
        return time - 1;
    }
}
