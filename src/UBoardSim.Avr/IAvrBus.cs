// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Avr;

/// <summary>
/// The data space as the core reaches it, by data address: the I/O registers, SRAM, and external memory. The core keeps R0
/// to R31, SREG, the stack pointer, and, where the chip has them, RAMPZ and EIND to itself, and does not ask the bus for
/// them. An access that takes longer than one to internal SRAM adds its extra cycles to the core's count.
/// </summary>
public interface IAvrBus
{
    /// <summary>The data addresses from 0 to the end of internal SRAM.</summary>
    int Size { get; }

    /// <summary>The address that <paramref name="address"/> reaches, on a chip whose data space repeats past its end.
    /// </summary>
    int Decode(int address);

    /// <summary>A byte an instruction loads, with what reading it does.</summary>
    byte Read8(int address, ref long cycles);

    /// <summary>A byte an instruction stores. <paramref name="mask"/> has the bits it means to change: 0xFF, or one bit for
    /// SBI and CBI.</summary>
    void Write8(int address, byte value, byte mask, ref long cycles);

    /// <summary>A byte PUSH, POP, or a return address moves, which reaches memory without what an I/O register does. A
    /// return address adds its cycles once, with <see cref="ReturnAddressCycles"/>, and not here.</summary>
    byte ReadStack8(int address, bool oneByte, ref long cycles);

    void WriteStack8(int address, byte value, bool oneByte, ref long cycles);

    /// <summary>The extra cycles of a three-byte return address at <paramref name="address"/>, its lowest byte.</summary>
    int ReturnAddressCycles(int address);

    /// <summary>The byte at an address, without what reading it does; 0 where nothing is.</summary>
    byte Peek(int address);

    /// <summary>Stores a byte without what writing it does.</summary>
    void Poke(int address, byte value);

    /// <summary>Calls <paramref name="changed"/> whenever the I/O register at an address gets another value, however it
    /// does.</summary>
    void Watch(int address, Action changed);
}
