// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Buffers.Binary;
using System.Text;

namespace UBoardSim.Esp32;

/// <summary>The parts of a 32-bit little-endian ELF file that loading a ROM or converting a program needs: the entry
/// point, the loadable segments, the sections of program data and of allocated zero-filled data, the allocated sections
/// a program image is made of, and the symbols.</summary>
public sealed class ElfImage
{
    public sealed record Segment(uint VirtualAddress, uint PhysicalAddress, byte[] Data);

    public sealed record Section(string Name, uint Address, byte[] Data, bool Bss);

    public List<Segment> Segments { get; } = [];
    public List<Section> Sections { get; } = [];

    /// <summary>The allocated sections with contents (program data, and the init, fini, and preinit arrays), the ones
    /// Espressif's esptool puts in a program image.</summary>
    public List<Section> ProgramSections { get; } = [];

    public uint Entry { get; private set; }
    public Dictionary<string, uint> Symbols { get; } = [];

    /// <summary>The address and size of each function symbol (STT_FUNC) with a size.</summary>
    public List<(uint Address, uint Size)> Functions { get; } = [];

    public static ElfImage Parse(byte[] file)
    {
        if (52 > file.Length || 0x7F != file[0] || 'E' != file[1] || 'L' != file[2] || 'F' != file[3])
            throw new InvalidDataException("Not an ELF file");
        if (1 != file[4] || 1 != file[5]) throw new InvalidDataException("Not a 32-bit little-endian ELF file");
        var elf = new ElfImage();
        elf.Entry = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(24));
        uint U32(int at) => BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(at));
        ushort U16(int at) => BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(at));
        byte[] Bytes(uint offset, uint size) => file.AsSpan((int)offset, (int)size).ToArray();

        int programHeaders = (int)U32(28), sectionHeaders = (int)U32(32);
        int programSize = U16(42), programCount = U16(44), sectionSize = U16(46), sectionCount = U16(48);
        int sectionNames = U16(50);
        for (int i = 0; programCount > i; ++i)
        {
            int at = programHeaders + i * programSize;
            if (1 != U32(at)) continue;
            uint offset = U32(at + 4), vaddr = U32(at + 8), paddr = U32(at + 12), fileSize = U32(at + 16);
            elf.Segments.Add(new Segment(vaddr, paddr, Bytes(offset, fileSize)));
        }
        if (0 == sectionHeaders || 0 == sectionCount) return elf;
        int Header(int i) => sectionHeaders + i * sectionSize;
        uint namesOffset = U32(Header(sectionNames) + 16);
        string Name(uint table, uint index)
        {
            int start = (int)(table + index), end = start;
            while (file.Length > end && 0 != file[end]) ++end;
            return Encoding.ASCII.GetString(file, start, end - start);
        }
        for (int i = 0; sectionCount > i; ++i)
        {
            int at = Header(i);
            uint type = U32(at + 4), flags = U32(at + 8), address = U32(at + 12), offset = U32(at + 16), size = U32(at + 20);
            if (2 == type)
            {
                uint link = U32(at + 24);
                uint strings = U32(Header((int)link) + 16);
                uint entrySize = Math.Max(16, U32(at + 36));
                for (uint e = 0; size > e; e += entrySize)
                {
                    int symbol = (int)(offset + e);
                    string name = Name(strings, U32(symbol));
                    if (0 != name.Length) elf.Symbols.TryAdd(name, U32(symbol + 4));
                    // st_info's low nibble is the symbol's type; 2 is STT_FUNC.
                    uint symbolSize = U32(symbol + 8);
                    if (2 == (file[symbol + 12] & 15) && 0 != symbolSize) elf.Functions.Add((U32(symbol + 4), symbolSize));
                }
                continue;
            }
            if ((1 == type || 14 == type || 15 == type || 16 == type) && 0 != (flags & 2) && 0 != size && 0 != address)
                elf.ProgramSections.Add(new Section(Name(namesOffset, U32(at)), address, Bytes(offset, size), false));
            // Program data, and zero-filled data that is allocated. The ROM ELF files mark their RAM initializers
            // writable but not allocated, so allocation is not required of program data.
            bool bss = 8 == type;
            if (0 == size || 0 == address || !(1 == type || (bss && 0 != (flags & 2)))) continue;
            elf.Sections.Add(new Section(Name(namesOffset, U32(at)), address, bss ? [] : Bytes(offset, size), bss));
        }
        return elf;
    }
}
