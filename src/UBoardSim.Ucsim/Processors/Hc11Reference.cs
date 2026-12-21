// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Hc11;

namespace UBoardSim.Ucsim.Processors;

/// <summary>The 68HC11's instruction reference (<see cref="Hc11InstructionHelp"/> and the opcode table) for the Help
/// tab, the Source editor's tips, and the line under the List View.</summary>
public sealed class Hc11Reference : IInstructionReference
{
    public static Hc11Reference Instance { get; } = new();

    private Hc11Reference()
    {
        Instructions = Hc11OpcodeTable.ByMnemonic.Keys
            .Where(m => !m.Equals("TEST", StringComparison.OrdinalIgnoreCase))
            .Select(m => m.ToUpperInvariant()).OrderBy(m => m, StringComparer.Ordinal)
            .Select(m => new ReferenceItem(m, Hc11InstructionHelp.Docs[m].Name)).ToArray();
        Directives = Hc11InstructionHelp.Directives.Select(d => new ReferenceItem(d.Name, d.Title)).ToArray();
        Syntax = Hc11InstructionHelp.Syntax.Select(s => new ReferenceTopic(s.Topic, s.Text)).ToArray();
        AddressingModes = Hc11InstructionHelp.AddressingModes.Select(m => new ReferenceTopic($"{m.Mode}   {m.Example}", m.Meaning)).ToArray();
    }

    public IReadOnlyList<ReferenceItem> Directives { get; }

    public IReadOnlyList<ReferenceItem> Instructions { get; }

    public IReadOnlyList<ReferenceTopic> Syntax { get; }

    public IReadOnlyList<ReferenceTopic> AddressingModes { get; }

    public string FlagsTitle => "Condition codes";

    public string SearchHint => "Search: LDAA, ORG, branch, stack...";

    /// <summary>The CCR bits in the order the Help tab shows them, with each one's position in an opcode table's
    /// flag string.</summary>
    private const string FlagNames = "SXHINZVC";

    public InstructionEntry? Instruction(string mnemonic)
    {
        string mn = Official(mnemonic);
        var variants = Hc11OpcodeTable.Lookup(mn);
        if (null == variants || !Hc11InstructionHelp.Docs.TryGetValue(mn, out var doc)) return null;
        var aliases = Hc11OpcodeTable.Aliases.Where(kv => kv.Value.Equals(mn, StringComparison.OrdinalIgnoreCase))
            .Select(kv => kv.Key.ToUpperInvariant()).ToList();
        string aliasText = 0 == aliases.Count ? "" : $"Also written {string.Join(", ", aliases)} (not an official Motorola mnemonic).";
        var forms = variants.Select(v => new InstructionForm(ModeName(v.Mode), Example(mn, v),
            v.HasPrebyte ? $"{v.Prebyte:X2} {v.Opcode:X2}" : $"{v.Opcode:X2}", v.Bytes.ToString(),
            Hc11Cpu.WookieCycles(v) is int w && w != v.Cycles ? $"{v.Cycles} (Wookie {w})" : v.Cycles.ToString())).ToArray();
        var flags = new FlagEffect[FlagNames.Length];
        for (int i = 0; FlagNames.Length > i; ++i)
        {
            (string symbol, string meaning) = variants[0].Flags[i] switch
            {
                '*' => ("↕", "set or cleared by the result"),
                '0' => ("0", "always cleared"),
                '1' => ("1", "always set"),
                'v' => ("↓", "can be cleared, cannot be set"),
                _ => ("–", "not changed"),
            };
            flags[i] = new FlagEffect(FlagNames[i].ToString(), symbol, meaning);
        }
        return new InstructionEntry(mn, doc.Name, doc.Operation, doc.Notes, aliasText, forms, flags);
    }

    public DirectiveEntry? Directive(string name) =>
        Hc11InstructionHelp.Directive(name) is { } d ? new DirectiveEntry(d.Name, d.Title, d.Syntax, d.Notes) : null;

    public string? Closest(string word)
    {
        string? target = Hc11OpcodeTable.Aliases.TryGetValue(word, out var official) ? official : Hc11InstructionHelp.Suggest(word);
        if (null != target && Hc11OpcodeTable.Aliases.TryGetValue(target, out var aliasOf)) target = aliasOf;
        return null != target && Hc11InstructionHelp.Docs.ContainsKey(target) ? target.ToUpperInvariant() : null;
    }

    public string Describe(string mnemonic)
    {
        string mn = mnemonic.ToUpperInvariant();
        return Hc11InstructionHelp.Docs.TryGetValue(mn, out var doc) ? $"{mn}: {doc.Name}.  {doc.Operation}" : mn;
    }

    public string? Tip(string mnemonic)
    {
        string mn = mnemonic.ToUpperInvariant();
        string? alias = null;
        if (Hc11OpcodeTable.Aliases.TryGetValue(mn, out var official)) { alias = mn; mn = official.ToUpperInvariant(); }
        if (!Hc11InstructionHelp.Docs.TryGetValue(mn, out var doc)) return null;
        string text = $"{mn}: {doc.Name}{(null != alias ? $" (written {alias})" : "")}\n{doc.Operation}";
        if (0 < doc.Notes.Length) text += $"\n{doc.Notes}";
        return text + "\nThe Help tab has its addressing modes and cycles.";
    }

    /// <summary>The official mnemonic in capitals for a mnemonic or an alias.</summary>
    private static string Official(string mnemonic)
    {
        string mn = mnemonic.ToUpperInvariant();
        return Hc11OpcodeTable.Aliases.TryGetValue(mn, out var official) ? official.ToUpperInvariant() : mn;
    }

    private static string ModeName(Hc11AddressingMode mode) => mode switch
    {
        Hc11AddressingMode.Inherent => "Inherent",
        Hc11AddressingMode.Immediate => "Immediate",
        Hc11AddressingMode.Direct => "Direct",
        Hc11AddressingMode.Extended => "Extended",
        Hc11AddressingMode.IndexedX => "Indexed X",
        Hc11AddressingMode.IndexedY => "Indexed Y",
        Hc11AddressingMode.Relative => "Relative",
        _ => mode.ToString(),
    };

    private static string Example(string mn, Hc11Opcode v)
    {
        if (Hc11BitOperand.Bit == v.Bit)
            return v.Mode switch { Hc11AddressingMode.Direct => $"{mn} $10 $80", Hc11AddressingMode.IndexedX => $"{mn} 0,X $80", _ => $"{mn} 0,Y $80" };
        if (Hc11BitOperand.BitBranch == v.Bit)
            return v.Mode switch { Hc11AddressingMode.Direct => $"{mn} $10 $80 THEN", Hc11AddressingMode.IndexedX => $"{mn} 0,X $80 THEN", _ => $"{mn} 0,Y $80 THEN" };
        return v.Mode switch
        {
            Hc11AddressingMode.Inherent => mn,
            Hc11AddressingMode.Immediate => v.Immediate16 ? $"{mn} #$1234" : $"{mn} #$12",
            Hc11AddressingMode.Direct => $"{mn} $10",
            Hc11AddressingMode.Extended => $"{mn} $B000",
            Hc11AddressingMode.IndexedX => $"{mn} 2,X",
            Hc11AddressingMode.IndexedY => $"{mn} 2,Y",
            Hc11AddressingMode.Relative => $"{mn} WHILE",
            _ => mn,
        };
    }
}
