// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Ucsim.Processors;

/// <summary>An assembler error or warning about one source line.</summary>
public sealed record AssemblerMessage(int LineNumber, bool IsWarning, string Text);

/// <summary>What a part of a source line is, as the assembler read it, for coloring the Source editor.</summary>
public enum SourceFieldKind
{
    /// <summary>A label.</summary>
    Label,

    /// <summary>An instruction mnemonic (or an accepted alias).</summary>
    Instruction,

    /// <summary>An assembler directive.</summary>
    Directive,

    /// <summary>A word where a mnemonic belongs that is neither an instruction nor a directive.</summary>
    Unknown,

    Operand,

    /// <summary>A comment after the instruction.</summary>
    Comment,

    /// <summary>A whole line that is a comment.</summary>
    CommentLine,
}

/// <summary>One part of a source line: where it starts, how long it is, what it is, and the message about it.</summary>
public readonly record struct SourceField(int Start, int Length, SourceFieldKind Kind, AssemblerMessage? Problem = null);

/// <summary>How an instruction's operand gives a data address as a number rather than a label.</summary>
public enum NumericAddress
{
    /// <summary>It does not (or it takes no address).</summary>
    None,

    /// <summary>The operand is an address written as a number (LDAA $B000).</summary>
    Operand,

    /// <summary>A pointer register is loaded with a number large enough to be a table's address (LDX #$B000).</summary>
    Pointer,
}

/// <summary>
/// One source line and what the assembler made of it. The instruction's facts that the exercise checker needs are
/// worked out by the processor, so the checker reads no processor's own types.
/// </summary>
public sealed class ProgramLine
{
    /// <summary>The line number, from 1.</summary>
    public required int LineNumber { get; init; }

    public required string Source { get; init; }

    /// <summary>The address (or an EQU's value) the listing shows, if any.</summary>
    public int? Address { get; init; }

    public required IReadOnlyList<byte> Bytes { get; init; }

    public bool IsInstruction { get; init; }

    /// <summary>The label, if any.</summary>
    public string? Label { get; init; }

    /// <summary>The mnemonic or directive as written, if any.</summary>
    public string? Mnemonic { get; init; }

    /// <summary>The operand field as written ("" for none).</summary>
    public string OperandText { get; init; } = "";

    /// <summary>The comment after the operand, trimmed ("" for none).</summary>
    public string Comment { get; init; } = "";

    /// <summary>For an instruction line, the instruction's official mnemonic in capitals (CMPD written for CPD gives
    /// "CPD"); null otherwise.</summary>
    public string? Instruction { get; init; }

    /// <summary>The label a branch or jump goes to, as written, or null when the instruction does not branch or its
    /// target is not a label.</summary>
    public string? JumpTarget { get; init; }

    /// <summary>True for a subroutine call (the 68HC11's JSR and BSR).</summary>
    public bool IsCall { get; init; }

    /// <summary>Whether the instruction returns from a subroutine.</summary>
    public bool IsReturn { get; init; }

    /// <summary>Whether the operand gives a data address as a number.</summary>
    public NumericAddress NumericAddress { get; init; }

    /// <summary>The instruction's cycles, for the List View's Cycles; null for other lines.</summary>
    public int? Cycles { get; init; }

    public required IReadOnlyList<AssemblerMessage> Messages { get; init; }

    /// <summary>The line's parts as the assembler read them.</summary>
    public required IReadOnlyList<SourceField> Fields { get; init; }
}

/// <summary>One row of the List View. <see cref="LineNumber"/> is null for message and summary rows;
/// <see cref="MessageLine"/> is the source line a message row is about. From <see cref="CycleColumn"/> on, an instruction's
/// row has room for its cycles after its bytes.</summary>
public sealed record ListingRow(string Text, int? LineNumber, int? Address, bool IsMessage, int? MessageLine, int? Cycles, int CycleColumn = 25);

/// <summary>A data label (from the 68HC11's RMB, FCB, FDB, or FCC), shown in Variable Watch. <see cref="Size"/> is 1,
/// 2, or 4 bytes.</summary>
public sealed record WatchVariable(string Name, int Address, int Size, string Directive);

/// <summary>An assembled program, as the processor that assembled it gives it to the app and the checker.</summary>
public sealed class AssembledProgram
{
    public required IReadOnlyList<ProgramLine> Lines { get; init; }

    /// <summary>Symbol values, case-sensitive.</summary>
    public required IReadOnlyDictionary<string, int> Symbols { get; init; }

    /// <summary>The variables, in the order Variable Watch lists them.</summary>
    public required IReadOnlyList<WatchVariable> Variables { get; init; }

    /// <summary>The bytes of each data label, when the processor knows them all; else null, and they are worked out from
    /// the lines.</summary>
    public IReadOnlyDictionary<string, int>? DataSizes { get; init; }

    /// <summary>The assembled bytes by address.</summary>
    public required IReadOnlyDictionary<int, byte> Image { get; init; }

    /// <summary>The address of the first instruction, if any.</summary>
    public int? StartAddress { get; init; }

    /// <summary>The line number of the instruction at each address.</summary>
    public required IReadOnlyDictionary<int, int> LineOfAddress { get; init; }

    /// <summary>The line number of each byte of data among the instructions, which must not run.</summary>
    public IReadOnlyDictionary<int, int> DataInCode { get; init; } = new Dictionary<int, int>();

    /// <summary>What macros, repeated blocks, and included files put in the program: each statement as a line with the number of the
    /// source line that brings it in.</summary>
    public IReadOnlyList<ProgramLine> Expansions { get; init; } = [];

    /// <summary>The source's lines, and then <see cref="Expansions"/>.</summary>
    public IEnumerable<ProgramLine> AllLines => Lines.Concat(Expansions);

    /// <summary>The line with the instruction at an address, which can be a macro's, or null.</summary>
    public ProgramLine? LineHolding(int address) =>
        !LineOfAddress.TryGetValue(address, out int number) ? null
        : Expansions.FirstOrDefault(line => line.LineNumber == number && line.IsInstruction && line.Address is int at && at <= address && at + line.Bytes.Count > address) ?? Line(number);

    public IEnumerable<AssemblerMessage> Messages => Lines.SelectMany(l => l.Messages);

    public int ErrorCount => Messages.Count(m => !m.IsWarning);

    public int WarningCount => Messages.Count(m => m.IsWarning);

    public bool Success => 0 == ErrorCount;

    /// <summary>The line with this number, or null (a long line the assembler split gives its first part).</summary>
    public ProgramLine? Line(int lineNumber) => Lines.FirstOrDefault(l => l.LineNumber == lineNumber);

    /// <summary>The assembler's own result, for the processor that made it.</summary>
    internal object Native { get; init; } = new();
}
