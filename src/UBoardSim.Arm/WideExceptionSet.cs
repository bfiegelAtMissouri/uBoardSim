// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Numerics;

namespace UBoardSim.Arm;

/// <summary>A set of any number of exceptions as bits, indexed like an array of flags, which finds its members without looking at every
/// one.</summary>
sealed class WideExceptionSet(int count)
{
    readonly ulong[] words = new ulong[(count + 63) / 64];

    /// <summary>How many exceptions there are, in the set or not.</summary>
    public int Count { get; } = count;

    public bool this[int exception]
    {
        get => 0 != (words[exception >> 6] & (1ul << exception));
        set
        {
            if (value) words[exception >> 6] |= 1ul << exception;
            else words[exception >> 6] &= ~(1ul << exception);
        }
    }

    public void Clear() => Array.Clear(words);

    /// <summary>The first member of the set from <paramref name="from"/> on, or -1.</summary>
    public int Next(int from)
    {
        int index = from >> 6;
        if (words.Length <= index) return -1;
        ulong word = words[index] & (ulong.MaxValue << from);
        while (0 == word)
        {
            if (words.Length <= ++index) return -1;
            word = words[index];
        }
        return (index << 6) + BitOperations.TrailingZeroCount(word);
    }
}
