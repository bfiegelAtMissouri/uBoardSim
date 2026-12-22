// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Ucsim.Processors;

/// <summary>An entry of the Help tab's list: a directive or an instruction, with its name.</summary>
public sealed record ReferenceItem(string Key, string Title);

/// <summary>A topic of the syntax or the addressing modes, with its text.</summary>
public sealed record ReferenceTopic(string Topic, string Text);

/// <summary>One form of an instruction: its addressing mode, an example, the opcode, the bytes, and the cycles.</summary>
public sealed record InstructionForm(string Mode, string Example, string Opcode, string Bytes, string Cycles);

/// <summary>One flag and how an instruction affects it: its name, a symbol (↕ 0 1 ↓ –), and the meaning.</summary>
public sealed record FlagEffect(string Name, string Symbol, string Meaning);

/// <summary>An instruction's Help entry.</summary>
/// <param name="Mnemonic">The official mnemonic.</param>
/// <param name="Name">What it does in a few words, such as "Load Accumulator A".</param>
/// <param name="Operation">The operation, such as "A ← (M)".</param>
/// <param name="AliasText">The other ways to write it, or "".</param>
public sealed record InstructionEntry(string Mnemonic, string Name, string Operation, string Notes, string AliasText,
    IReadOnlyList<InstructionForm> Forms, IReadOnlyList<FlagEffect> Flags);

/// <summary>A directive's Help entry.</summary>
public sealed record DirectiveEntry(string Name, string Title, string Syntax, string Notes);

/// <summary>
/// A processor's instruction reference for the Help tab, the Source editor's tips, and the line under the List View:
/// its directives, instructions, syntax, and addressing modes, written for this project from the processor's own
/// documents.
/// </summary>
public interface IInstructionReference
{
    /// <summary>"Using uCSim" with this processor, which the Help tab lists first.</summary>
    IReadOnlyList<GuideTopic> Guide { get; }

    /// <summary>The assembler's directives, in the Help list's order.</summary>
    IReadOnlyList<ReferenceItem> Directives { get; }

    /// <summary>The instructions, in the Help list's order (<see cref="ReferenceItem.Key"/> is the mnemonic).</summary>
    IReadOnlyList<ReferenceItem> Instructions { get; }

    /// <summary>The assembler's syntax, by topic.</summary>
    IReadOnlyList<ReferenceTopic> Syntax { get; }

    /// <summary>The addressing modes, by topic.</summary>
    IReadOnlyList<ReferenceTopic> AddressingModes { get; }

    /// <summary>The title over an instruction's flag effects, such as "Condition codes".</summary>
    string FlagsTitle { get; }

    /// <summary>The search box's hint, such as "Search: LDAA, ORG, branch, stack...".</summary>
    string SearchHint { get; }

    /// <summary>An instruction's entry by its mnemonic or an alias (case ignored), or null.</summary>
    InstructionEntry? Instruction(string mnemonic);

    /// <summary>A directive's entry by its name (case ignored), or null.</summary>
    DirectiveEntry? Directive(string name);

    /// <summary>The official mnemonic a word most likely means: an alias's instruction or the closest spelling; null
    /// when nothing is close.</summary>
    string? Closest(string word);

    /// <summary>One line for the strip under the List View, such as "LDAA: Load Accumulator A.  A ← (M)".</summary>
    string Describe(string mnemonic);

    /// <summary>The Source editor's tip for an instruction as written (an alias names its instruction), or null.</summary>
    string? Tip(string mnemonic);
}
