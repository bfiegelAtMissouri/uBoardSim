// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Hc11;

public enum Hc11MessageKind { Error, Warning }

public sealed record Hc11AssemblerMessage(int LineNumber, Hc11MessageKind Kind, string Text);

/// <summary>One line of source together with what the assembler produced for it.</summary>
public sealed class Hc11ListingLine
{
    public int LineNumber { get; init; }           // 1-based
    public string Source { get; init; } = "";
    public int? Address { get; set; }              // address (or EQU value) shown in the listing
    public List<byte> Bytes { get; } = new();
    public bool IsInstruction { get; set; }

    /// <summary>Label in column 1, if any.</summary>
    public string? Label { get; set; }

    /// <summary>Mnemonic or directive as written, if any.</summary>
    public string? Mnemonic { get; set; }

    /// <summary>The operand field as written ("" for an inherent instruction).</summary>
    public string OperandText { get; set; } = "";

    /// <summary>Text after the operand field (the comment), trimmed; "" if none.</summary>
    public string Comment { get; set; } = "";

    /// <summary>Instruction table entry used, for instruction lines.</summary>
    public Hc11Opcode? Instruction { get; set; }
    public List<Hc11AssemblerMessage> Messages { get; } = new();
}

/// <summary>A data label created by RMB, FCB, FDB, or FCC, shown in the Variable Watch window.</summary>
public sealed record Hc11Variable(string Name, int Address, int Size, string Directive);

public sealed class Hc11AssemblyResult
{
    public List<Hc11ListingLine> Lines { get; } = new();

    /// <summary>Symbol values. Symbols are case-sensitive, as in Wookie.</summary>
    public Dictionary<string, int> Symbols { get; } = new(StringComparer.Ordinal);

    /// <summary>Variables in definition order.</summary>
    public List<Hc11Variable> Variables { get; } = new();

    /// <summary>Assembled bytes by address.</summary>
    public SortedDictionary<int, byte> Image { get; } = new();

    /// <summary>Address of the first instruction in the source; execution starts here.</summary>
    public int? StartAddress { get; set; }

    public IEnumerable<Hc11AssemblerMessage> Messages => Lines.SelectMany(l => l.Messages);
    public int ErrorCount => Messages.Count(m => Hc11MessageKind.Error == m.Kind);
    public int WarningCount => Messages.Count(m => Hc11MessageKind.Warning == m.Kind);
    public bool Success => 0 == ErrorCount;

    /// <summary>Source line number (1-based) of the instruction at each address.</summary>
    public Dictionary<int, int> LineOfAddress { get; } = new();
}
