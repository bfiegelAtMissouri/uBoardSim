// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using UBoardSim.Ucsim;
using UBoardSim.Ucsim.Processors;

namespace UBoardSim.Ucsim.App.ViewModels;

/// <summary>The searchable reference on the Help tab: "Using uCSim", then the processor's directives and instructions
/// from its <see cref="IInstructionReference"/>.</summary>
public sealed partial class HelpViewModel : ObservableObject
{
    private IInstructionReference reference;

    public HelpViewModel(IInstructionReference reference)
    {
        this.reference = reference;
        Filter();
        ShowGuide(0);                                   // "Using uCSim: Getting started", at the top of the list
    }

    /// <summary>The chosen processor's reference; setting it lists its directives and instructions.</summary>
    public IInstructionReference Reference
    {
        get => reference;
        set
        {
            reference = value;
            OnPropertyChanged(nameof(SyntaxEntries));
            OnPropertyChanged(nameof(ModeEntries));
            OnPropertyChanged(nameof(FlagsTitle));
            OnPropertyChanged(nameof(HasFlags));
            OnPropertyChanged(nameof(SearchHint));
            Filter();
            ShowGuide(0);
        }
    }

    [ObservableProperty] private string query = "";
    [ObservableProperty] private int selectedIndex = -1;

    [ObservableProperty] private string title = "";
    [ObservableProperty] private string operation = "";
    [ObservableProperty] private string notes = "";
    [ObservableProperty] private string aliasText = "";

    /// <summary>False when a directive is shown; the addressing-mode and flag sections are then hidden.</summary>
    [ObservableProperty] private bool isInstruction = true;

    public ObservableCollection<string> Results { get; } = new();
    public ObservableCollection<InstructionForm> Modes { get; } = new();
    public ObservableCollection<FlagEffect> Flags { get; } = new();

    public IEnumerable<SyntaxEntry> SyntaxEntries => reference.Syntax.Select(s => new SyntaxEntry(s.Topic, s.Text));

    public IEnumerable<SyntaxEntry> ModeEntries => reference.AddressingModes.Select(m => new SyntaxEntry(m.Topic, m.Text));

    /// <summary>The title over an instruction's flags, such as "Condition codes".</summary>
    public string FlagsTitle => reference.FlagsTitle;

    /// <summary>False for a processor without flags, such as a RISC-V.</summary>
    public bool HasFlags => 0 < FlagsTitle.Length;

    /// <summary>The search box's hint.</summary>
    public string SearchHint => reference.SearchHint;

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
        for (int k = 0; k < reference.Guide.Count; ++k)
        {
            var t = reference.Guide[k];
            bool match = 0 == q.Length
                || t.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                || (3 <= q.Length && t.Text.Contains(q, StringComparison.OrdinalIgnoreCase))
                || "guide".StartsWith(q, StringComparison.OrdinalIgnoreCase) && 3 <= q.Length;
            if (!match) continue;
            resultMnemonics.Add(GuideKey(k));
            Results.Add($"{"Guide",-6} {t.Title}");
        }
        foreach (var d in reference.Directives)
        {
            bool match = 0 == q.Length
                || d.Key.StartsWith(q, StringComparison.OrdinalIgnoreCase)
                || d.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                || "directive".StartsWith(q, StringComparison.OrdinalIgnoreCase) && 3 <= q.Length;
            if (!match) continue;
            resultMnemonics.Add(d.Key);
            Results.Add($"{d.Key,-6} {d.Title}");
        }
        foreach (var instruction in reference.Instructions)
        {
            bool match = 0 == q.Length
                || instruction.Key.StartsWith(q, StringComparison.OrdinalIgnoreCase)
                || instruction.Title.Contains(q, StringComparison.OrdinalIgnoreCase);
            if (!match) continue;
            resultMnemonics.Add(instruction.Key);
            Results.Add($"{instruction.Key,-6} {instruction.Title}");
        }
        // A typed alias (CMPD) or a typo (STAZ) still finds the instruction.
        if (0 == resultMnemonics.Count && 2 <= q.Length && reference.Closest(q) is { } target
            && reference.Instruction(target) is { } entry)
        {
            resultMnemonics.Add(entry.Mnemonic);
            Results.Add($"{entry.Mnemonic,-6} {entry.Name}  (closest match for \"{q}\")");
        }
    }

    private static string GuideKey(int index) => $"guide:{index}";

    /// <summary>Shows a "Using uCSim" topic.</summary>
    public void ShowGuide(int index, bool updateSelection = true)
    {
        var t = reference.Guide[Math.Clamp(index, 0, reference.Guide.Count - 1)];
        IsInstruction = false;
        Title = $"Using uCSim: {t.Title}";
        Operation = "";
        Notes = t.Text;
        AliasText = "";
        Modes.Clear();
        Flags.Clear();
        if (updateSelection) Select(GuideKey(index));
    }

    /// <summary>Shows the reference entry for a mnemonic (an alias shows its official instruction), a directive, or a
    /// guide topic.</summary>
    public void Show(string mnemonic, bool updateSelection = true)
    {
        if (mnemonic.StartsWith("guide:", StringComparison.Ordinal) && int.TryParse(mnemonic[6..], out int topic))
        {
            ShowGuide(topic, updateSelection);
            return;
        }
        if (reference.Directive(mnemonic) is { } directive)
        {
            IsInstruction = false;
            Title = $"{directive.Name}: {directive.Title} (directive)";
            Operation = directive.Syntax;
            Notes = directive.Notes + " A directive tells the assembler what to do; it is not a processor instruction.";
            AliasText = "";
            Modes.Clear();
            Flags.Clear();
            if (updateSelection) Select(directive.Name);
            return;
        }
        if (reference.Instruction(mnemonic) is not { } entry) return;
        IsInstruction = true;
        Title = $"{entry.Mnemonic}: {entry.Name}";
        Operation = entry.Operation;
        Notes = entry.Notes;
        AliasText = entry.AliasText;
        Modes.Clear();
        foreach (var form in entry.Forms) Modes.Add(form);
        Flags.Clear();
        foreach (var flag in entry.Flags) Flags.Add(flag);
        if (updateSelection) Select(entry.Mnemonic);
    }

    /// <summary>Selects an entry in the list, clearing the search when it hides the entry.</summary>
    private void Select(string key)
    {
        int idx = resultMnemonics.IndexOf(key);
        if (0 > idx && 0 < Query.Length) { Query = ""; idx = resultMnemonics.IndexOf(key); }
        SelectedIndex = idx;
    }
}

public sealed record SyntaxEntry(string Topic, string Text);
