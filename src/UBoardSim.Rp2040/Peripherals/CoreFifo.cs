// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>
/// One of SIO's two FIFOs between the cores. Its words stay in their places after they are read, so a read of the empty FIFO
/// gives the word written as many words ago as the FIFO is deep, as on a Pico and a Pico 2 W (tools/measurements/rp_core).
/// </summary>
public sealed class CoreFifo(int depth)
{
    readonly uint[] words = new uint[depth];
    int first;

    public int Count { get; private set; }

    /// <summary>The word in the place that is read next.</summary>
    public uint Next => words[first];

    public void Enqueue(uint value) => words[(first + Count++) % words.Length] = value;

    public uint Dequeue()
    {
        uint value = Next;
        first = (first + 1) % words.Length;
        --Count;
        return value;
    }
}
