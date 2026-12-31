// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Ucsim.Processors;

/// <summary>
/// One processor uCSim lists: its short name for the command line and the settings (<see cref="Id"/>), the name the
/// selector, the window title, and About show, the CPU panel's title, and whether uCSim can run it yet.
/// </summary>
/// <param name="Id">The name <c>ucsim --processor</c> takes and the settings keep, such as "hc11".</param>
/// <param name="Name">The name the processor selector and the window title show, such as "68HC11".</param>
/// <param name="CpuTitle">The CPU panel's title, such as "M68HC11 CPU".</param>
/// <param name="Summary">One sentence for the selector's tip and About: the processor and where it is found.</param>
/// <param name="Available">False for a processor listed for what is to come, which cannot be chosen yet.</param>
public sealed record ProcessorInfo(string Id, string Name, string CpuTitle, string Summary, bool Available);

/// <summary>What a register is for, so the app can treat the stack pointer, the program counter, and the flags.</summary>
public enum RegisterRole
{
    /// <summary>An accumulator or other data register.</summary>
    Data,

    /// <summary>An index or pointer register.</summary>
    Index,

    StackPointer,
    ProgramCounter,

    /// <summary>The condition codes or status flags, shown as a row of named bits.</summary>
    Flags,
}

/// <summary>One named bit of a register, such as the 68HC11's C (carry) at bit 0 of CCR.</summary>
public sealed record RegisterBit(string Name, int Position, string Meaning);

/// <summary>
/// One register as the CPU panel shows it: its name, its width in bits, what it is for, and, for the flags, its named
/// bits from the most significant down.
/// </summary>
/// <param name="Name">The CPU panel's name, such as "ACCA" or "CCR".</param>
/// <param name="ShortName">The name in breakpoints and exercise files, such as "A" (an exercise file's "@A").</param>
/// <param name="Width">The width in bits.</param>
public sealed record ProcessorRegister(string Name, string ShortName, int Width, RegisterRole Role, IReadOnlyList<RegisterBit> Bits)
{
    /// <summary>The hex digits of the register's value.</summary>
    public int Digits => (Width + 3) / 4;

    /// <summary>The register's size in bytes.</summary>
    public int Bytes => (Width + 7) / 8;
}

/// <summary>
/// One of a processor's memory spaces: its name for the Memory panel's choice, its size in bytes, and how many bytes
/// one address of it holds (1 for a byte-addressed space; 2 for the AVR's flash, whose addresses count words).
/// </summary>
/// <param name="Id">A short name, such as "data" or "program".</param>
/// <param name="Name">The Memory panel's name, such as "Memory", "Data (SRAM and I/O)", or "Program (flash)".</param>
/// <param name="Start">The first address, for a space that is a part of a larger address space.</param>
public sealed record MemorySpace(string Id, string Name, int Size, int BytesPerAddress = 1, int Start = 0)
{
    /// <summary>The hex digits of an address in this space.</summary>
    public int AddressDigits => Math.Max(4, (int)Math.Ceiling(Math.Log2(Math.Max(2, (Start + Size) / BytesPerAddress)) / 4));
}

/// <summary>A processor mode (a memory map and where a program starts), with the status line shown when it is chosen.
/// <paramref name="Id"/> is the name an exercise file gives.</summary>
public sealed record ProcessorModeChoice(string Id, string Name, string Description);

/// <summary>An on or off choice of a processor that the Settings page offers, with its default.</summary>
public sealed record ProcessorOption(string Id, string Name, bool Default);

/// <summary>Why a step or run ended.</summary>
public enum RunOutcome
{
    /// <summary>The instructions ran; the program is still running.</summary>
    Running,

    /// <summary>The program ended (the 68HC11's STOP).</summary>
    Stopped,

    /// <summary>Stopped after an instruction that has a breakpoint.</summary>
    Breakpoint,

    /// <summary>The register or variable breakpoint's condition became true.</summary>
    DataBreakpoint,

    /// <summary>A run-time error (see <see cref="IProcessor.LastError"/>).</summary>
    Error,

    /// <summary>Waiting for an interrupt (the 68HC11's WAI) and none is pending.</summary>
    Waiting,

    /// <summary>A debugger halted the processor before its next instruction (<see cref="IProcessor.Execution"/>).</summary>
    Halted,

    /// <summary>No program is loaded.</summary>
    NotLoaded,
}

public enum BreakCondition { Equal, NotEqual, Greater, Less }

/// <summary>The register or variable breakpoint: stop when <paramref name="Source"/> (a register's
/// <see cref="ProcessorRegister.ShortName"/>, or a variable's name when <paramref name="IsVariable"/>) meets the
/// condition.</summary>
public sealed record DataBreak(string Source, bool IsVariable, BreakCondition Condition, int Value);

/// <summary>One labeled place of the stack, from the top of the stack to its base: a byte, or a word of
/// <paramref name="Size"/> bytes.</summary>
public sealed record StackSlot(int Index, int Address, int Value, string Tag, int Size = 1);

/// <summary>The instruction at the program counter, for the line under the List View.</summary>
public sealed record NextInstruction(int Address, string Mnemonic);

/// <summary>A pin that takes a voltage from 0 to <paramref name="HighestVolts"/>: its name, and the name of the
/// <see cref="Peripheral"/> that reads it.</summary>
public sealed record AnalogInput(string Name, string Peripheral, double HighestVolts);

/// <summary>What the last instruction did and why its flags (or its branch) came out as they did.</summary>
public sealed record StepExplanation(int Address, string Text);

public enum MapRegionKind { Ram, Registers, Vectors, Unmapped }

/// <summary>One region of the current processor mode's memory map.</summary>
public sealed record MapRegion(int Start, int End, MapRegionKind Kind, string Name, string Notes)
{
    public int Size => End - Start + 1;
}

/// <summary>A block of the program's code, data, or reserved bytes, and whether the mode has memory there.</summary>
public sealed record MapBlock(int Start, int End, bool IsCode, bool Mapped, int FirstLine, bool Reserved)
{
    public int Size => End - Start + 1;
}

/// <summary>A saved moment of a processor (see <see cref="IProcessor.SaveState"/>): opaque to everything but the
/// processor that made it.</summary>
public sealed class ProcessorState(string processorId, object snapshot)
{
    public string ProcessorId { get; } = processorId;

    internal object Snapshot { get; } = snapshot;
}
