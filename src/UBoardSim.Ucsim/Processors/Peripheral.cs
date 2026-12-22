// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Ucsim.Processors;

/// <summary>A named bit of an I/O register and what it does ("" when the register's own meaning says it).</summary>
public sealed record PeripheralBit(string Name, int Position, string Meaning);

/// <summary>One I/O register as the I/O Registers panel shows it: its name, its address in the data space, its width in
/// bits, what it is for, and its named bits, none for a register that holds a number (a count, a data byte).</summary>
public sealed record PeripheralRegister(string Name, int Address, int Width, string Meaning, IReadOnlyList<PeripheralBit> Bits);

/// <summary>A peripheral of a processor: its registers, in the panel's order, and whether the panel shows them when the
/// processor is first chosen.</summary>
public sealed record Peripheral(string Name, bool OpenAtFirst, IReadOnlyList<PeripheralRegister> Registers);
