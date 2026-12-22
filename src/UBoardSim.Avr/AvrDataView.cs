// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Avr;

/// <summary>The whole data space by address, as a debugger sees it: reads and writes without what an instruction's access
/// does. Tools and tests use it; a peripheral uses its own registers.</summary>
public sealed class AvrDataView(AvrCpu cpu)
{
    /// <summary>The addresses from 0 to the end of internal SRAM.</summary>
    public int Length => cpu.Bus.Size;

    public byte this[int address]
    {
        get => cpu.Peek(address);
        set => cpu.Poke(address, value);
    }

    /// <summary>Sets <paramref name="count"/> bytes from <paramref name="start"/> to 0.</summary>
    public void Clear(int start, int count)
    {
        for (int offset = 0; count > offset; ++offset)
        {
            cpu.Poke(start + offset, 0);
        }
    }

    /// <summary>A copy of <paramref name="count"/> bytes from <paramref name="start"/>, as Data[start..end] gives.</summary>
    public byte[] Slice(int start, int count)
    {
        var bytes = new byte[count];
        for (int offset = 0; count > offset; ++offset)
        {
            bytes[offset] = cpu.Peek(start + offset);
        }
        return bytes;
    }
}
