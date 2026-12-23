// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;

namespace UBoardSim.Ucsim.Processors;

/// <summary>The RISC-V instruction reference (<see cref="RiscVInstructionHelp"/>) for the Help tab, the Source editor's tips,
/// and the line under the List View. RISC-V has no flags.</summary>
public sealed class RiscVReference : IInstructionReference
{
    public static RiscVReference Instance { get; } = new();

    private RiscVReference()
    {
        Instructions = RiscVInstructionHelp.Docs.OrderBy(doc => doc.Key, StringComparer.Ordinal).Select(doc => new ReferenceItem(doc.Key, doc.Value.Name)).ToArray();
        Directives = RiscVInstructionHelp.Directives.Select(directive => new ReferenceItem(directive.Name, directive.Title)).ToArray();
    }

    public IReadOnlyList<GuideTopic> Guide => RiscVGuide.Topics;

    public IReadOnlyList<ReferenceItem> Directives { get; }

    public IReadOnlyList<ReferenceItem> Instructions { get; }

    public IReadOnlyList<ReferenceTopic> Syntax => RiscVInstructionHelp.Syntax;

    public IReadOnlyList<ReferenceTopic> AddressingModes => RiscVInstructionHelp.AddressingModes;

    public string FlagsTitle => "";

    public string SearchHint => "Search: LW, .data, branch, stack...";

    public InstructionEntry? Instruction(string mnemonic)
    {
        if (RiscVInstructionHelp.KeyOf(mnemonic) is not { } name)
        {
            return null;
        }
        var doc = RiscVInstructionHelp.Docs[name];
        // The example's own opcode and length, as the assembler makes them, with the label it names defined.
        string label = doc.Example.Split(' ', ',')[^1];
        bool defines = 1 < label.Length && doc.Example != label && label.All(char.IsAsciiLetterLower) && null == RiscVAssembler.CsrNumber(label);
        var result = RiscVAssembler.Assemble($" {doc.Example}\n{(defines ? label + ":" : "")}\n", RiscVProcessor.Layout);
        byte[] code = result.Succeeded ? result.Listing[0].Bytes : [];
        string alias = name switch { "LA" => "LLA", "MV" => "MOVE", _ => "" };
        return new InstructionEntry(name, doc.Name, doc.Operation, doc.Notes, alias,
            [new InstructionForm("", doc.Example, RiscVProcessor.OpcodeText(code), code.Length.ToString(CultureInfo.InvariantCulture), doc.Cycles)], []);
    }

    public DirectiveEntry? Directive(string name)
    {
        string wanted = name.TrimStart('.', '#').ToLowerInvariant() switch
        {
            "globl" => "global", "short" or "2byte" or "hword" => "half", "long" or "int" or "4byte" => "word", "quad" or "8byte" => "dword",
            "string" => "asciz", "skip" or "zero" => "space", "p2align" => "align", "set" or "equiv" => "equ", "lcomm" => "comm", var other => other,
        };
        return RiscVInstructionHelp.Directives.FirstOrDefault(directive => wanted == directive.Name.TrimStart('.', '#'));
    }

    public string? Closest(string word)
    {
        if (RiscVInstructionHelp.KeyOf(word) is { } known)
        {
            return known;
        }
        return Spelling.Nearest(word.ToUpperInvariant(), RiscVInstructionHelp.Docs.Keys);
    }

    public string Describe(string mnemonic) =>
        RiscVInstructionHelp.KeyOf(mnemonic) is { } name && RiscVInstructionHelp.Docs[name] is var doc ? $"{name}: {doc.Name}.  {doc.Operation}" : mnemonic.ToUpperInvariant();

    public string? Tip(string mnemonic)
    {
        if (RiscVInstructionHelp.KeyOf(mnemonic) is not { } name)
        {
            return Directive(mnemonic) is { } directive ? $"{directive.Name}: {directive.Title}\n{directive.Syntax}\n{directive.Notes}" : null;
        }
        var doc = RiscVInstructionHelp.Docs[name];
        return string.Join("\n", new[] { $"{name}: {doc.Name}", doc.Operation, doc.Notes, doc.Example, "The Help tab has its cycles." }.Where(line => 0 < line.Length));
    }
}
