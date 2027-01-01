// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Buffers.Binary;
using UBoardSim.Avr;
using UBoardSim.Hc11;
using UBoardSim.RiscV;
using UBoardSim.Ucsim.Processors;

namespace UBoardSim.Ucsim.ObjectFiles;

/// <summary>An instruction found in an object file.</summary>
/// <param name="Length">Its bytes.</param>
/// <param name="Text">It in the assembler's syntax.</param>
internal sealed record ObjectInstruction(int Length, string Text)
{
    /// <summary>The text with {0} for the label at <see cref="Target"/> or <see cref="Constant"/>, or null.</summary>
    public string? WithLabel { get; init; }

    /// <summary>The address of the instruction it can go to, or null.</summary>
    public int? Target { get; init; }

    /// <summary>The address of the 4 bytes of data it loads from among the instructions, or null.</summary>
    public int? Constant { get; init; }

    /// <summary>An address it makes in a register, which may be a routine's.</summary>
    public int? Pointer { get; init; }

    /// <summary>Whether the next instruction can run after it.</summary>
    public bool GoesOn { get; init; } = true;

    /// <summary>Whether it can skip the next instruction.</summary>
    public bool Skips { get; init; }
}

/// <summary>A part of memory that an object file's bytes can go to.</summary>
/// <param name="Directive">What selects it in the source, or null for a processor whose bytes go anywhere.</param>
/// <param name="Start">The address where the assembler starts it.</param>
/// <param name="End">The address after it.</param>
internal sealed record ObjectSection(string? Directive, int Start, int End, bool IsCode, byte Fill = 0);

/// <summary>What the source made from an object file needs to know about a processor.</summary>
internal abstract class ObjectLanguage
{
    public abstract string Comment { get; }

    /// <summary>What a code address is a multiple of.</summary>
    public virtual int Alignment => 2;

    public virtual bool IsSRecords => false;

    /// <summary>The instruction at the start of <paramref name="bytes"/>, or null for bytes that are none.</summary>
    public abstract ObjectInstruction? Decode(ReadOnlySpan<byte> bytes, int address);

    /// <summary>The sections, in the order in the source. Their starts can depend on what is in those before them.</summary>
    public abstract IReadOnlyList<ObjectSection> Sections(IReadOnlyList<IntelHexBlock> runs);

    /// <summary>How to link a program for the addresses that the sections have.</summary>
    public virtual string LinkAdvice => "";

    /// <summary>The address where the program starts when the file does not say, or null to look for it.</summary>
    public abstract int? UsualStart { get; }

    /// <summary>The places in a run that can hold a routine's address: a table of them, a pointer's first value, or a vector.</summary>
    public virtual IEnumerable<(int At, int Address)> Pointers(IntelHexBlock run) => [];

    /// <summary>The lines before the first section.</summary>
    public virtual IReadOnlyList<string> FirstLines => [];

    /// <summary>The lines before the program's first instruction.</summary>
    public virtual IReadOnlyList<string> StartLines => [];

    /// <summary>The lines after the program.</summary>
    public virtual IReadOnlyList<string> EndLines => [];

    /// <summary>The label of the program's first instruction, or null for none.</summary>
    public virtual string? StartLabel => null;

    public virtual string Label(string name) => name + ":";

    public virtual string Data(IEnumerable<byte> bytes) => "\t.byte " + string.Join(", ", bytes.Select(value => $"0x{value:X2}"));

    public virtual string Word(uint value) => $"\t.word 0x{value:X8}";

    public virtual string MoveTo(ObjectSection section, int address) => 0 == section.Fill ? $"\t.org 0x{address - section.Start:X}" : $"\t.org 0x{address - section.Start:X}, 0x{section.Fill:X2}";

    /// <summary>Lines around an instruction that keep it at its full length, for an assembler that shortens it.</summary>
    public virtual (string Before, string After)? KeepLength => null;

    /// <summary>An instruction by its number, or null when the assembler has no such directive.</summary>
    public abstract string? Number(ReadOnlySpan<byte> bytes);

    protected static int Word(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadInt32LittleEndian(bytes);

    protected static ushort Half(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt16LittleEndian(bytes);

    /// <summary>A text's last word replaced with {0}.</summary>
    protected static string LastReplaced(string text) => text[..(text.LastIndexOfAny([' ', '\t']) + 1)] + "{0}";
}

/// <summary>The 68HC11, whose bytes go wherever ORG says.</summary>
internal sealed class Hc11ObjectLanguage : ObjectLanguage
{
    public override string Comment => "*";
    public override int Alignment => 1;
    public override bool IsSRecords => true;
    public override int? UsualStart => null;
    public override string StartLabel => "START";

    public override IReadOnlyList<ObjectSection> Sections(IReadOnlyList<IntelHexBlock> runs) => [new ObjectSection(null, 0, 0x10000, true)];

    public override ObjectInstruction? Decode(ReadOnlySpan<byte> bytes, int address)
    {
        var decoded = Hc11Disassembler.Disassemble(bytes, address);
        if ("FCB" == decoded.Mnemonic) return null;
        int? target = decoded.TargetAddress;
        string withLabel = LastReplaced(decoded.Text);
        if (decoded.Mnemonic is "JMP" or "JSR" && !decoded.Operands.Contains(','))
        {
            target = decoded.Bytes.Skip(1).Aggregate(0, (value, part) => value << 8 | part);
            if (decoded.Operands.StartsWith('>')) withLabel = withLabel.Replace("{0}", ">{0}");
        }
        return new ObjectInstruction(decoded.Bytes.Count, decoded.Text)
        {
            Target = target,
            WithLabel = null == target ? null : withLabel,
            GoesOn = decoded.Mnemonic is not ("BRA" or "JMP" or "RTS" or "RTI" or "STOP"),
        };
    }

    /// <summary>The interrupt vectors.</summary>
    public override IEnumerable<(int At, int Address)> Pointers(IntelHexBlock run)
    {
        const int FirstVector = 0xFFD6, LastVector = 0xFFFE;
        for (int at = FirstVector; LastVector >= at; at += 2)
        {
            int offset = at - run.Address;
            if (0 <= offset && run.Bytes.Length > offset + 1) yield return (at, run.Bytes[offset] << 8 | run.Bytes[offset + 1]);
        }
    }

    public override string Label(string name) => name;
    public override string Data(IEnumerable<byte> bytes) => "\tFCB " + string.Join(",", bytes.Select(value => $"${value:X2}"));
    public override string MoveTo(ObjectSection section, int address) => $"\tORG ${address:X4}";
    public override string? Number(ReadOnlySpan<byte> bytes) => null;
}

/// <summary>The ATmega328P, whose file holds all of its flash from address 0, with the start-up code.</summary>
internal sealed class AvrObjectLanguage(int flashSize) : ObjectLanguage
{
    public override string Comment => ";";
    public override int? UsualStart => 0;

    public override IReadOnlyList<ObjectSection> Sections(IReadOnlyList<IntelHexBlock> runs) => [new ObjectSection("\t.text", 0, flashSize, true, 0xFF)];

    public override ObjectInstruction? Decode(ReadOnlySpan<byte> bytes, int address)
    {
        if (2 > bytes.Length) return null;
        ushort first = Half(bytes);
        int length = 2 * AvrDisassembler.WordCount(first);
        if (length > bytes.Length) return null;
        var decoded = AvrDisassembler.Disassemble(2 == length ? [first] : [first, Half(bytes[2..])], address);
        if (!decoded.OnAtmega328P) return null;
        string text = 0 == decoded.Operands.Length ? decoded.Mnemonic : $"{decoded.Mnemonic} {decoded.Operands.Trim()}";
        return new ObjectInstruction(length, text)
        {
            Target = decoded.TargetAddress,
            WithLabel = null == decoded.TargetAddress ? null : LastReplaced(text),
            GoesOn = decoded.Mnemonic is not ("rjmp" or "jmp" or "ijmp" or "ret" or "reti"),
            Skips = decoded.Mnemonic is "cpse" or "sbrc" or "sbrs" or "sbic" or "sbis",
        };
    }

    public override string? Number(ReadOnlySpan<byte> bytes) => null;
}

/// <summary>What the 32-bit processors have in common: their sections, and main.</summary>
internal abstract class Gnu32ObjectLanguage(GnuMemoryLayout layout) : ObjectLanguage
{
    public override int? UsualStart => layout.TextStart;
    public override string StartLabel => "main";

    /// <summary>Every word, without the bit that tells the RP2040 that the address is an instruction's.</summary>
    public override IEnumerable<(int At, int Address)> Pointers(IntelHexBlock run)
    {
        for (int at = run.Address + 3 & ~3; run.Address + run.Bytes.Length >= at + 4; at += 4) yield return (at, Word(run.Bytes.AsSpan(at - run.Address)) & ~1);
    }

    public override IReadOnlyList<string> EndLines =>
    [
        "",
        $"{Comment} Variables that start at 0 are not in such a file, nor is their size. This much after .data is set to 0;",
        $"{Comment} make it larger if the program reads uninitialized memory past it.",
        "\t.bss",
        "\t.space 4096",
    ];

    public override string LinkAdvice => $" Link it with ld -Ttext=0x{layout.TextStart:X} -Tdata=0x{layout.DataStart:X} -e main --section-start=.rodata=0x{layout.ReadOnlyStart:X}";

    public override IReadOnlyList<ObjectSection> Sections(IReadOnlyList<IntelHexBlock> runs)
    {
        int End(int start, int end) => runs.Where(run => start <= run.Address && end > run.Address).Select(run => run.Address + run.Bytes.Length).DefaultIfEmpty(start).Max();
        int ramSize = layout.DataEnd + 1 - layout.DataStart;
        var sections = new List<ObjectSection>
        {
            new("\t.text", layout.TextStart, layout.TextEnd + 1, true, 0xFF),
            new("\t.section .rodata", layout.ReadOnlyStart, layout.ReadOnlyEnd + 1, false, 0xFF),
        };
        int dataStart = layout.DataStart;
        if (0 != layout.RamTextStart)
        {
            sections.Add(new("\t.section .iram1, \"ax\"", layout.RamTextStart, layout.RamTextStart + ramSize, true));
            // The variables come after the code in the same memory.
            dataStart += (End(layout.RamTextStart, layout.RamTextStart + ramSize) - layout.RamTextStart + 3) & ~3;
        }
        sections.Add(new("\t.data", dataStart, layout.DataEnd + 1, false));
        if (0 != layout.RtcStart) sections.Add(new("\t.section .rtc.text, \"ax\"", layout.RtcStart, layout.RtcEnd + 1, true));
        return sections;
    }
}

/// <summary>The ESP32-C3.</summary>
internal sealed class RiscVObjectLanguage(GnuMemoryLayout layout) : Gnu32ObjectLanguage(layout)
{
    private const uint JumpAndLink = 0x6F, JumpRegister = 0x67, UpperToProgramCounter = 0x17, LoadUpper = 0x37, AddImmediate = 0x13;

    public override string Comment => "#";
    public override IReadOnlyList<string> StartLines => ["\t.global main"];
    public override (string Before, string After)? KeepLength => ("\t.option norvc", "\t.option rvc");

    public override ObjectInstruction? Decode(ReadOnlySpan<byte> bytes, int address)
    {
        if (2 > bytes.Length) return null;
        int length = RiscVDisassembler.InstructionLength(Half(bytes));
        if (length > bytes.Length) return null;
        uint word = 2 == length ? Half(bytes) : (uint)Word(bytes);
        if (RiscVDisassembler.Disassemble(word, (uint)address, RiscVExtensions.Esp32C3) is not { } text) return null;
        string mnemonic = text.Split(' ')[0];
        bool isBranch = mnemonic is "jal" or "c.j" or "c.jal" or "beq" or "bne" or "blt" or "bge" or "bltu" or "bgeu" or "c.beqz" or "c.bnez";
        int? target = isBranch ? Convert.ToInt32(text[(text.LastIndexOf(' ') + 1)..], 16) : null;
        int? pointer = null;
        uint opcode = word & 0x7F, register = word >> 7 & 31;
        // Two instructions make an address, or go to one far away.
        if (opcode is UpperToProgramCounter or LoadUpper && 8 <= bytes.Length && (uint)Word(bytes[4..]) is var next && register == (next >> 15 & 31)
            && (next & 0x707F) is AddImmediate or JumpRegister)
        {
            pointer = (int)((word & 0xFFFF_F000) + (UpperToProgramCounter == opcode ? (uint)address : 0) + (uint)((int)next >> 20));
        }
        bool isJump = "c.j" == mnemonic || "c.jr" == mnemonic || (opcode is JumpAndLink or JumpRegister && 4 == length && 0 == register);
        return new ObjectInstruction(length, text is "c.jr ra" or "jalr zero, 0x0(ra)" ? "ret" : text)
        {
            Target = target,
            WithLabel = isBranch ? LastReplaced(text) : null,
            Pointer = pointer,
            GoesOn = !isJump && mnemonic is not "mret",
        };
    }

    public override string Number(ReadOnlySpan<byte> bytes) => 2 == bytes.Length ? $".insn 2, 0x{Half(bytes):X4}" : $".insn 4, 0x{Word(bytes):X8}";
}

/// <summary>The RP2040.</summary>
internal sealed class ArmObjectLanguage(GnuMemoryLayout layout) : Gnu32ObjectLanguage(layout)
{
    public override string Comment => "@";
    public override IReadOnlyList<string> FirstLines => ["\t.syntax unified"];
    public override IReadOnlyList<string> StartLines => ["\t.global main", "\t.thumb_func"];

    public override ObjectInstruction? Decode(ReadOnlySpan<byte> bytes, int address)
    {
        if (2 > bytes.Length) return null;
        ushort first = Half(bytes);
        bool isWide = ArmDisassembler.IsWide(first);
        if (isWide && 4 > bytes.Length) return null;
        if (ArmDisassembler.Disassemble(first, isWide ? Half(bytes[2..]) : (ushort)0, (uint)address) is not { } text) return null;
        string mnemonic = text.Split(' ')[0];
        bool isBranch = (0xD000 == (first & 0xF000) && 0xDE00 > first) || 0xE000 == (first & 0xF800) || "bl" == mnemonic;
        bool isLoad = 0x4800 == (first & 0xF800), leavesByPop = 0xBD00 == (first & 0xFF00), setsCounter = text.StartsWith("mov pc,", StringComparison.Ordinal);
        int? constant = isLoad ? (address + 4 & ~3) + 4 * (first & 0xFF) : null;
        return new ObjectInstruction(isWide ? 4 : 2, text)
        {
            Target = isBranch ? Convert.ToInt32(text[(text.LastIndexOf(' ') + 1)..], 16) : null,
            Constant = constant,
            WithLabel = isBranch ? LastReplaced(text) : isLoad ? text[..text.IndexOf('[')] + "{0}" : null,
            GoesOn = !(leavesByPop || setsCounter || mnemonic is "b.n" or "bx" or "udf"),
        };
    }

    public override string Number(ReadOnlySpan<byte> bytes) =>
        2 == bytes.Length ? $".inst.n 0x{Half(bytes):X4}" : $".inst.w 0x{Half(bytes):X4}{Half(bytes[2..]):X4}";
}
