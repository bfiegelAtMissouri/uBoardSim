// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Hc11;

namespace UBoardSim.Mc68hc11;

/// <summary>What a region of the address space is in a processor mode.</summary>
public enum RegionKind { Ram, Registers, Vectors, Unmapped }

/// <summary>One region of the 64 KB address space in a processor mode.</summary>
public sealed record MemoryRegion(int Start, int End, RegionKind Kind, string Name, string Notes)
{
    public int Size => End - Start + 1;
}

/// <summary>A run of consecutive bytes the program puts in memory (code, data, or space reserved with RMB), and whether
/// the current mode has memory there.</summary>
public sealed record ProgramBlock(int Start, int End, bool IsCode, bool Mapped, int FirstLine, bool Reserved = false)
{
    public int Size => End - Start + 1;
}

/// <summary>
/// The memory map of each processor mode, as Wookie uses it (<see cref="MemoryMap.IsMapped"/>), with the regions a
/// program needs to know about: RAM, the control registers, the interrupt vectors, and the addresses with no memory.
/// </summary>
public static class MemoryLayout
{
    public static List<MemoryRegion> Regions(ProcessorMode mode) => mode switch
    {
        ProcessorMode.FullMemory =>
        [
            new(0x0000, 0x0FFF, RegionKind.Ram, "RAM", "All 64 KB is memory in this mode."),
            new(0x1000, 0x103F, RegionKind.Registers, "Control registers", "Ports, timer, and the other I/O registers."),
            new(0x1040, 0xFFBF, RegionKind.Ram, "RAM", "Data and code can go anywhere here."),
            new(0xFFC0, 0xFFFF, RegionKind.Vectors, "Interrupt vectors", "$FFFE holds the program's start address; the program sets the others (ORG $FFF2 / FDB ISR)."),
        ],
        ProcessorMode.Briefcase =>
        [
            new(0x0000, 0x01FF, RegionKind.Ram, "Internal RAM", "$00C4-$00FF hold the interrupt pseudo-vectors (a JMP for each interrupt)."),
            new(0x0200, 0x0FFF, RegionKind.Unmapped, "No memory", "A read or write here stops the program."),
            new(0x1000, 0x103F, RegionKind.Registers, "Control registers", "Ports, timer, and the other I/O registers."),
            new(0x1040, 0xBFFF, RegionKind.Unmapped, "No memory", "For example ORG $B000 cannot be used in this mode."),
            new(0xC000, 0xFFD5, RegionKind.Ram, "External RAM", "Code and data, from $C000."),
            new(0xFFD6, 0xFFFF, RegionKind.Vectors, "Interrupt vectors", "Preset to the pseudo-vectors in RAM ($00CA-$00F4); $FFFE holds the start address."),
        ],
        ProcessorMode.RugWarriorBootstrap =>
        [
            new(0x0000, 0x01FF, RegionKind.Ram, "Internal RAM", "The program starts at $0000, so it must be placed there."),
            new(0x0200, 0x0FFF, RegionKind.Unmapped, "No memory", "A read or write here stops the program."),
            new(0x1000, 0x103F, RegionKind.Registers, "Control registers", "Ports, timer, and the other I/O registers."),
            new(0x1040, 0x7FFF, RegionKind.Unmapped, "No memory", "A read or write here stops the program."),
            new(0x8000, 0xBFBF, RegionKind.Ram, "External RAM", "32 KB on the Rug Warrior board, $8000-$FFFF."),
            new(0xBFC0, 0xBFFF, RegionKind.Vectors, "Bootstrap vectors", "In bootstrap mode the CPU reads its vectors here; $BFDA-$BFF6 point to the pseudo-vectors in RAM."),
            new(0xC000, 0xFFFF, RegionKind.Ram, "External RAM", "$FFFE holds $C000."),
        ],
        _ =>
        [
            new(0x0000, 0x01FF, RegionKind.Ram, "Internal RAM", "Data and code."),
            new(0x0200, 0x0FFF, RegionKind.Unmapped, "No memory", "A read or write here stops the program."),
            new(0x1000, 0x103F, RegionKind.Registers, "Control registers", "Ports, timer, and the other I/O registers."),
            new(0x1040, 0x7FFF, RegionKind.Unmapped, "No memory", "A read or write here stops the program."),
            new(0x8000, 0xFFBF, RegionKind.Ram, "External RAM", "32 KB on the Rug Warrior board, $8000-$FFFF."),
            new(0xFFC0, 0xFFFF, RegionKind.Vectors, "Interrupt vectors", "$FFFE holds the program's start address; the program sets the others."),
        ],
    };

    /// <summary>
    /// The runs of consecutive bytes the program assembles to (code or data, split where one kind turns into the
    /// other), and whether the mode has memory at each. A run with any byte outside memory is not mapped.
    /// </summary>
    public static List<ProgramBlock> Blocks(Hc11AssemblyResult program, ProcessorMode mode)
    {
        var map = new MemoryMap { Mode = mode };
        var blocks = new List<ProgramBlock>();
        foreach (var line in program.Lines.Where(l => l.Address is int && 0 < l.Bytes.Count).OrderBy(l => l.Address))
        {
            int start = line.Address!.Value, end = start + line.Bytes.Count - 1;
            bool mapped = Enumerable.Range(start, line.Bytes.Count).All(a => map.IsMapped(a));
            if (0 < blocks.Count && blocks[^1] is var last && last.End + 1 == start && last.IsCode == line.IsInstruction)
                blocks[^1] = last with { End = end, Mapped = last.Mapped && mapped };
            else
                blocks.Add(new ProgramBlock(start, end, line.IsInstruction, mapped, line.LineNumber));
        }
        // RMB reserves bytes without assembling any; its labeled rows are in the variable list.
        foreach (var v in program.Variables.Where(v => "RMB" == v.Directive).OrderBy(v => v.Address))
        {
            int start = v.Address, end = v.Address + Math.Max(v.Size, 1) - 1;
            bool mapped = Enumerable.Range(start, end - start + 1).All(a => map.IsMapped(a));
            int line = program.Lines.FirstOrDefault(l => l.Label == v.Name)?.LineNumber ?? 0;
            var previous = blocks.LastOrDefault(b => b.Reserved);
            if (null != previous && previous.End + 1 == start)
                blocks[blocks.IndexOf(previous)] = previous with { End = end, Mapped = previous.Mapped && mapped };
            else
                blocks.Add(new ProgramBlock(start, end, IsCode: false, mapped, line, Reserved: true));
        }
        blocks.Sort((a, b) => a.Start.CompareTo(b.Start));
        return blocks;
    }
}
