// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Hc11;
namespace UBoardSim.Mc68hc11;

/// <summary>Wookie's processor modes (Mode → Change Processor Mode).</summary>
public enum ProcessorMode
{
    /// <summary>Default mode for programs that do not use I/O. All 64 KB is treated as RAM.</summary>
    FullMemory,

    /// <summary>
    /// Mode for programs that use the I/O ports. As in Wookie, no memory is mapped
    /// from $0200 to $BFFF; programs belong in $C000–$FF00. Internal RAM is $0000–$01FF and the
    /// control registers are at $1000–$103F.
    /// </summary>
    Briefcase,

    /// <summary>
    /// Wookie's "Rug Warrior Bootstrap" mode, for the Rug Warrior robot board (a 68HC11 with 32 KB of external RAM):
    /// RAM at $0000-$01FF, the control registers at $1000-$103F, and external RAM at $8000-$FFFF. As in the 68HC11's
    /// special bootstrap mode, where a program loaded into internal RAM starts at $0000, execution starts at $0000.
    /// Ports B and C are the external bus.
    /// </summary>
    RugWarriorBootstrap,

    /// <summary>
    /// Wookie's "Rug Warrior Expanded" mode: the same memory map as <see cref="RugWarriorBootstrap"/>, with execution
    /// starting at the program's first instruction, as in the 68HC11's expanded mode. Ports B and C are the external bus.
    /// </summary>
    RugWarriorExpanded,
}

/// <summary>64 KB address space with per-byte "mapped" and "initialized" tracking.</summary>
public sealed class MemoryMap
{
    public const int RegisterBase = 0x1000, RegisterCount = 0x40;

    private readonly byte[] data = new byte[0x10000];
    private readonly bool[] initialized = new bool[0x10000];
    private ProcessorMode mode;

    public ProcessorMode Mode
    {
        get => mode;
        set => mode = value;
    }

    public bool IsMapped(int address)
    {
        address &= 0xFFFF;
        if (ProcessorMode.FullMemory == mode) return true;
        int externalStart = ProcessorMode.Briefcase == mode ? 0xC000 : 0x8000;
        return 0x01FF >= address
            || (address >= RegisterBase && address < RegisterBase + RegisterCount)
            || address >= externalStart;
    }

    public bool IsInitialized(int address) => initialized[address & 0xFFFF];

    public byte this[int address]
    {
        get => data[address & 0xFFFF];
        set
        {
            data[address & 0xFFFF] = value;
            initialized[address & 0xFFFF] = true;
        }
    }

    /// <summary>Restores a byte and its initialized flag exactly (used to roll back a faulting instruction).</summary>
    internal void Restore(int address, byte value, bool wasInitialized)
    {
        data[address & 0xFFFF] = value;
        initialized[address & 0xFFFF] = wasInitialized;
    }

    /// <summary>Copies every byte and its initialized mark out, for a saved state.</summary>
    internal void Save(byte[] bytes, bool[] marks)
    {
        Array.Copy(data, bytes, data.Length);
        Array.Copy(initialized, marks, initialized.Length);
    }

    /// <summary>Puts back the bytes and marks from <see cref="Save"/>.</summary>
    internal void Load(byte[] bytes, bool[] marks)
    {
        Array.Copy(bytes, data, data.Length);
        Array.Copy(marks, initialized, initialized.Length);
    }

    /// <summary>Clears all memory to $00 and marks every byte uninitialized.</summary>
    public void Clear()
    {
        Array.Clear(data);
        Array.Clear(initialized);
    }
}
