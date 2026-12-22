// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Ucsim.Processors;

/// <summary>A named bit of an I/O register and what it does ("" when the register's own meaning says it).</summary>
public sealed record PeripheralBit(string Name, int Position, string Meaning);

/// <summary>One I/O register as the I/O Registers panel shows it: its name, its address in the data space, its width in
/// bits, what it is for, and its named bits, none for a register that holds a number (a count, a data byte).
/// <paramref name="Flags"/> has the bits that a 1 written clears.</summary>
public sealed record PeripheralRegister(string Name, int Address, int Width, string Meaning, IReadOnlyList<PeripheralBit> Bits, int Flags = 0)
{
    /// <summary>What to write to invert bit <paramref name="position"/> and leave the others: a set flag is cleared by a 1,
    /// and a 0 keeps the other flags.</summary>
    public int Inverted(int value, int position)
    {
        int mask = 1 << position;
        return 0 != (Flags & mask) ? (value & ~Flags) | mask : (value ^ mask) & ~Flags;
    }
}

/// <summary>A peripheral of a processor: its registers, in the panel's order, and whether the panel shows them when the
/// processor is first chosen. <paramref name="Note"/> says what to know about it, such as what is not simulated.</summary>
public sealed record Peripheral(string Name, bool OpenAtFirst, IReadOnlyList<PeripheralRegister> Registers, string Note = "");
