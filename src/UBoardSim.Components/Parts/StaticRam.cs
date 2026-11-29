// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Components;

/// <summary>
/// A static RAM chip with <see cref="AddressLines"/> address lines (15 for a 32 KB chip such as the 62256, 16 for a
/// 64 KB chip), for a parallel memory bus. Address bits above its address lines are not connected, so addresses that
/// differ only in those bits reach the same byte. Its contents start at 0; a real chip's contents are undefined at
/// power-up. Access times are not modeled.
/// </summary>
public sealed class StaticRam : IParallelMemory
{
    private readonly byte[] bytes;

    /// <param name="addressLines">The number of address lines, 1 to 16.</param>
    public StaticRam(int addressLines = 15)
    {
        if (1 > addressLines || 16 < addressLines)
        {
            throw new ArgumentOutOfRangeException(nameof(addressLines), addressLines, "A static RAM here has 1 to 16 address lines.");
        }
        AddressLines = addressLines;
        bytes = new byte[1 << addressLines];
    }

    public int AddressLines { get; }

    /// <summary>The size in bytes: 2 to the power of <see cref="AddressLines"/>.</summary>
    public int Size => bytes.Length;

    /// <summary>The chip's contents, for a test or a memory view.</summary>
    public Span<byte> Contents => bytes;

    public byte Read(int address) => bytes[address & (bytes.Length - 1)];

    public void Write(int address, byte value) => bytes[address & (bytes.Length - 1)] = value;
}
