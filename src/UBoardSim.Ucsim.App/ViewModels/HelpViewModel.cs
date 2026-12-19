// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using UBoardSim.Hc11;
using UBoardSim.Ucsim;

namespace UBoardSim.Ucsim.App.ViewModels;

/// <summary>One addressing mode of the selected instruction.</summary>
public sealed record ModeRow(string Mode, string Example, string Opcode, string Bytes, string Cycles);

/// <summary>One condition-code bit and how the selected instruction affects it.</summary>
public sealed record FlagEffect(string Name, string Symbol, string Meaning);

/// <summary>The searchable instruction reference on the Help tab.</summary>
public sealed partial class HelpViewModel : ObservableObject
{
    private static readonly string[] AllMnemonics = Hc11OpcodeTable.ByMnemonic.Keys
        .Where(m => !m.Equals("TEST", StringComparison.OrdinalIgnoreCase))
        .Select(m => m.ToUpperInvariant()).OrderBy(m => m, StringComparer.Ordinal).ToArray();

    public HelpViewModel()
    {
        Filter();
        ShowGuide(0);                                   // "Using uCSim: Getting started", at the top of the list
    }

    [ObservableProperty] private string query = "";
    [ObservableProperty] private int selectedIndex = -1;

    [ObservableProperty] private string title = "";
    [ObservableProperty] private string operation = "";
    [ObservableProperty] private string notes = "";
    [ObservableProperty] private string aliasText = "";

    /// <summary>False when a directive is shown; the addressing-mode and condition-code sections are then hidden.</summary>
    [ObservableProperty] private bool isInstruction = true;

    public ObservableCollection<string> Results { get; } = new();
    public ObservableCollection<ModeRow> Modes { get; } = new();
    public ObservableCollection<FlagEffect> Flags { get; } = new();

    public IEnumerable<SyntaxEntry> SyntaxEntries => Hc11InstructionHelp.Syntax.Select(s => new SyntaxEntry(s.Topic, s.Text));

    public IEnumerable<SyntaxEntry> ModeEntries =>
        Hc11InstructionHelp.AddressingModes.Select(m => new SyntaxEntry($"{m.Mode}   {m.Example}", m.Meaning));

    private readonly List<string> resultMnemonics = new();

    partial void OnQueryChanged(string value) => Filter();

    partial void OnSelectedIndexChanged(int value)
    {
        if (0 <= value && value < resultMnemonics.Count) Show(resultMnemonics[value], updateSelection: false);
    }

    private void Filter()
    {
        string q = Query.Trim();
        Results.Clear();
        resultMnemonics.Clear();
        // "Using uCSim" first, then the directives, then the instructions.
        for (int k = 0; k < AppGuide.Topics.Length; ++k)
        {
            var t = AppGuide.Topics[k];
            bool match = 0 == q.Length
                || t.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                || (3 <= q.Length && t.Text.Contains(q, StringComparison.OrdinalIgnoreCase))
                || "guide".StartsWith(q, StringComparison.OrdinalIgnoreCase) && 3 <= q.Length;
            if (!match) continue;
            resultMnemonics.Add(GuideKey(k));
            Results.Add($"{"Guide",-6} {t.Title}");
        }
        foreach (var d in Hc11InstructionHelp.Directives)
        {
            bool match = 0 == q.Length
                || d.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase)
                || d.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                || "directive".StartsWith(q, StringComparison.OrdinalIgnoreCase) && 3 <= q.Length;
            if (!match) continue;
            resultMnemonics.Add(d.Name);
            Results.Add($"{d.Name,-6} {d.Title}");
        }
        foreach (var mn in AllMnemonics)
        {
            var doc = Hc11InstructionHelp.Docs[mn];
            bool match = 0 == q.Length
                || mn.StartsWith(q, StringComparison.OrdinalIgnoreCase)
                || doc.Name.Contains(q, StringComparison.OrdinalIgnoreCase);
            if (!match) continue;
            resultMnemonics.Add(mn);
            Results.Add($"{mn,-6} {doc.Name}");
        }
        // A typed alias (CMPD) or a typo (STAZ) still finds the instruction.
        if (0 == resultMnemonics.Count && 2 <= q.Length)
        {
            string? target = Hc11OpcodeTable.Aliases.TryGetValue(q, out var official) ? official : Hc11InstructionHelp.Suggest(q);
            if (null != target && Hc11OpcodeTable.Aliases.TryGetValue(target, out var off2)) target = off2;
            if (null != target && Hc11InstructionHelp.Docs.TryGetValue(target, out var doc))
            {
                resultMnemonics.Add(target.ToUpperInvariant());
                Results.Add($"{target.ToUpperInvariant(),-6} {doc.Name}  (closest match for \"{q}\")");
            }
        }
    }

    /// <summary>Shows the reference entry for a mnemonic (an alias shows its official instruction).</summary>
    private static string GuideKey(int index) => $"guide:{index}";

    /// <summary>Shows a "Using uCSim" topic.</summary>
    public void ShowGuide(int index, bool updateSelection = true)
    {
        var t = AppGuide.Topics[Math.Clamp(index, 0, AppGuide.Topics.Length - 1)];
        IsInstruction = false;
        Title = $"Using uCSim: {t.Title}";
        Operation = "";
        Notes = t.Text;
        AliasText = "";
        Modes.Clear();
        Flags.Clear();
        if (updateSelection)
        {
            string key = GuideKey(index);
            int idx = resultMnemonics.IndexOf(key);
            if (0 > idx && 0 < Query.Length) { Query = ""; idx = resultMnemonics.IndexOf(key); }
            SelectedIndex = idx;
        }
    }

    public void Show(string mnemonic, bool updateSelection = true)
    {
        if (mnemonic.StartsWith("guide:", StringComparison.Ordinal) && int.TryParse(mnemonic[6..], out int topic))
        {
            ShowGuide(topic, updateSelection);
            return;
        }
        if (Hc11InstructionHelp.Directive(mnemonic) is { } directive)
        {
            ShowDirective(directive, updateSelection);
            return;
        }
        string mn = mnemonic.ToUpperInvariant();
        if (Hc11OpcodeTable.Aliases.TryGetValue(mn, out var official)) mn = official.ToUpperInvariant();
        var variants = Hc11OpcodeTable.Lookup(mn);
        if (null == variants || !Hc11InstructionHelp.Docs.TryGetValue(mn, out var doc)) return;

        IsInstruction = true;
        Title = $"{mn}: {doc.Name}";
        Operation = doc.Operation;
        Notes = doc.Notes;
        var aliases = Hc11OpcodeTable.Aliases.Where(kv => kv.Value.Equals(mn, StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Key.ToUpperInvariant()).ToList();
        AliasText = 0 == aliases.Count ? "" : $"Also written {string.Join(", ", aliases)} (not an official Motorola mnemonic).";

        Modes.Clear();
        foreach (var v in variants)
        {
            string opcode = v.HasPrebyte ? $"{v.Prebyte:X2} {v.Opcode:X2}" : $"{v.Opcode:X2}";
            Modes.Add(new ModeRow(ModeName(v.Mode), Example(mn, v), opcode, v.Bytes.ToString(),
                UBoardSim.Hc11.Hc11Cpu.WookieCycles(v) is int w && w != v.Cycles ? $"{v.Cycles} (Wookie {w})" : v.Cycles.ToString()));
        }

        Flags.Clear();
        string names = "SXHINZVC";
        for (int i = 0; i < 8; ++i)
        {
            (string sym, string meaning) = variants[0].Flags[i] switch
            {
                '*' => ("↕", "set or cleared by the result"),
                '0' => ("0", "always cleared"),
                '1' => ("1", "always set"),
                'v' => ("↓", "can be cleared, cannot be set"),
                _ => ("–", "not changed"),
            };
            Flags.Add(new FlagEffect(names[i].ToString(), sym, meaning));
        }

        if (updateSelection)
        {
            int idx = resultMnemonics.IndexOf(mn);
            if (0 > idx && 0 < Query.Length) { Query = ""; idx = resultMnemonics.IndexOf(mn); }
            SelectedIndex = idx;
        }
    }

    private void ShowDirective(Hc11InstructionHelp.DirectiveDoc d, bool updateSelection)
    {
        IsInstruction = false;
        Title = $"{d.Name}: {d.Title} (directive)";
        Operation = d.Syntax;
        Notes = d.Notes + " A directive tells the assembler what to do; it is not a processor instruction.";
        AliasText = "";
        Modes.Clear();
        Flags.Clear();
        if (updateSelection)
        {
            int idx = resultMnemonics.IndexOf(d.Name);
            if (0 > idx && 0 < Query.Length) { Query = ""; idx = resultMnemonics.IndexOf(d.Name); }
            SelectedIndex = idx;
        }
    }

    /// <summary>One-line description used by the strip under the List View.</summary>
    public static string Describe(Hc11Opcode info)
    {
        string mn = info.Mnemonic.ToUpperInvariant();
        return Hc11InstructionHelp.Docs.TryGetValue(mn, out var doc) ? $"{mn}: {doc.Name}.  {doc.Operation}" : mn;
    }

    private static string ModeName(Hc11AddressingMode m) => m switch
    {
        Hc11AddressingMode.Inherent => "Inherent",
        Hc11AddressingMode.Immediate => "Immediate",
        Hc11AddressingMode.Direct => "Direct",
        Hc11AddressingMode.Extended => "Extended",
        Hc11AddressingMode.IndexedX => "Indexed X",
        Hc11AddressingMode.IndexedY => "Indexed Y",
        Hc11AddressingMode.Relative => "Relative",
        _ => m.ToString(),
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

public sealed record SyntaxEntry(string Topic, string Text);
