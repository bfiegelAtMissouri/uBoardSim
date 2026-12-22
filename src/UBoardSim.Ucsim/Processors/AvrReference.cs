// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;

namespace UBoardSim.Ucsim.Processors;

/// <summary>The AVR's instruction reference (<see cref="AvrInstructionHelp"/>) for the Help tab, the Source editor's tips,
/// and the line under the List View.</summary>
public sealed class AvrReference : IInstructionReference
{
    public static AvrReference Instance { get; } = new();

    private const string FlagNames = "ITHSVNZC";

    private AvrReference()
    {
        Instructions = AvrInstructionHelp.Docs.OrderBy(doc => doc.Key, StringComparer.Ordinal).Select(doc => new ReferenceItem(doc.Key, doc.Value.Name)).ToArray();
        Directives = AvrInstructionHelp.Directives.Select(directive => new ReferenceItem(directive.Name, directive.Title)).ToArray();
        Syntax = AvrInstructionHelp.Syntax.Select(topic => new ReferenceTopic(topic.Topic, topic.Text)).ToArray();
        AddressingModes = AvrInstructionHelp.AddressingModes.Select(mode => new ReferenceTopic($"{mode.Mode}   {mode.Example}", mode.Meaning)).ToArray();
    }

    public IReadOnlyList<GuideTopic> Guide => AvrGuide.Topics;

    public IReadOnlyList<ReferenceItem> Directives { get; }

    public IReadOnlyList<ReferenceItem> Instructions { get; }

    public IReadOnlyList<ReferenceTopic> Syntax { get; }

    public IReadOnlyList<ReferenceTopic> AddressingModes { get; }

    public string FlagsTitle => "Status register (SREG)";

    public string SearchHint => "Search: LDI, .data, branch, stack...";

    public InstructionEntry? Instruction(string mnemonic)
    {
        string name = mnemonic.ToUpperInvariant();
        if (!AvrInstructionHelp.Docs.TryGetValue(name, out var doc))
        {
            return null;
        }
        var flags = FlagNames.Select((flag, i) =>
        {
            (string symbol, string meaning) = doc.Flags[i] switch
            {
                '*' => ("↕", "set or cleared by the result"),
                '0' => ("0", "always cleared"),
                '1' => ("1", "always set"),
                _ => ("–", "not changed"),
            };
            return new FlagEffect(flag.ToString(), symbol, meaning);
        }).ToArray();
        // The example's own opcode and length, as the assembler makes them, with the labels it names defined.
        string operand = doc.Example.Contains(' ') ? doc.Example[(doc.Example.IndexOf(' ') + 1)..] : "";
        string label = operand.Split(',')[^1].Trim();
        bool defines = 1 < label.Length && label.All(char.IsAsciiLetter);
        var result = Core.Boards.AvrChipConfigs.Atmega328P.Assemble($"#include <avr/io.h>\n{(defines ? $".equ {label}, 0" : "")}\n .equ count, 0x100\n {doc.Example}\n");
        byte[] code = result.Succeeded ? result.ToBinary() : [];
        string opcode = string.Join(" ", code.Chunk(2).Select(word => $"{word[1]:X2}{word[0]:X2}"));
        return new InstructionEntry(name, doc.Name, doc.Operation, doc.Notes, "",
            [new InstructionForm("", doc.Example, opcode, code.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), doc.Cycles)], flags);
    }

    public DirectiveEntry? Directive(string name) =>
        AvrInstructionHelp.Directives.FirstOrDefault(directive => directive.Name.TrimStart('.', '#').Equals(name.TrimStart('.', '#'), StringComparison.OrdinalIgnoreCase)) is { } found
            ? new DirectiveEntry(found.Name, found.Title, found.Syntax, found.Notes) : null;

    public string? Closest(string word)
    {
        string wanted = word.ToUpperInvariant();
        if (AvrInstructionHelp.Docs.ContainsKey(wanted))
        {
            return wanted;
        }
        var (nearest, distance) = AvrInstructionHelp.Docs.Keys.Select(name => (name, Distance(wanted, name))).MinBy(pair => pair.Item2);
        return 1 >= distance ? nearest : null;
    }

    private static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (int i = 1; a.Length >= i; ++i)
        {
            int diagonal = row[0];
            row[0] = i;
            for (int j = 1; b.Length >= j; ++j)
            {
                int above = row[j];
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), diagonal + (a[i - 1] == b[j - 1] ? 0 : 1));
                diagonal = above;
            }
        }
        return row[b.Length];
    }

    public string Describe(string mnemonic)
    {
        string name = mnemonic.ToUpperInvariant();
        return AvrInstructionHelp.Docs.TryGetValue(name, out var doc) ? $"{name}: {doc.Name}.  {doc.Operation}" : name;
    }

    public string? Tip(string mnemonic)
    {
        string name = mnemonic.ToUpperInvariant();
        if (!AvrInstructionHelp.Docs.TryGetValue(name, out var doc))
        {
            return Directive(mnemonic) is { } directive ? $"{directive.Name}: {directive.Title}\n{directive.Syntax}\n{directive.Notes}" : null;
        }
        return $"{name}: {doc.Name}\n{doc.Operation}{(0 < doc.Notes.Length ? "\n" + doc.Notes : "")}\n{doc.Example}\nThe Help tab has its flags and cycles.";
    }
}
