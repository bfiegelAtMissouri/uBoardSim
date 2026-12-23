// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace UBoardSim.Ucsim.App.ViewModels;

/// <summary>One row of the List View (assembler listing).</summary>
public sealed partial class ListingRowViewModel(string text, int? lineNumber, int? address, bool isMessage, int? messageLine = null) : ObservableObject
{
    /// <summary>For an error or warning row, the source line it is about.</summary>
    public int? MessageLine { get; } = messageLine;

    public string Text { get; } = text;
    public int? LineNumber { get; } = lineNumber;

    /// <summary>Instruction address, for rows that hold an instruction; null otherwise.</summary>
    public int? Address { get; } = address;

    /// <summary>Error, warning, or summary row.</summary>
    public bool IsMessage { get; } = isMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Display))]
    private bool isBreakpoint;

    [ObservableProperty]
    private bool isCurrent;

    /// <summary>E-clock cycles of the instruction on this row (null for other rows).</summary>
    public int? Cycles { get; init; }

    /// <summary>Shows <see cref="Cycles"/> after the instruction's bytes, as "4~".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Display))]
    private bool showCycles;

    /// <summary>The column after an instruction's bytes, free on instruction rows.</summary>
    public int CycleColumn { get; init; }

    /// <summary>As in Wookie, "BKPT" replaces the line number on a row that has a breakpoint.</summary>
    public string Display
    {
        get
        {
            string text = IsBreakpoint && 4 <= Text.Length ? "BKPT" + Text[4..] : Text;
            if (ShowCycles && Cycles is int c && text.Length >= CycleColumn + 4
                && text.AsSpan(CycleColumn, 4).IsWhiteSpace())
                text = text[..CycleColumn] + $"{c}~".PadRight(4) + text[(CycleColumn + 4)..];
            return text;
        }
    }
}

/// <summary>An editable register in the MCU panel, shown and entered in hex, decimal, or binary.</summary>
public sealed partial class RegisterViewModel(string name, int digits, Func<int> read, Action<int> write, Action<string> report) : ObservableObject
{
    private bool refreshing;
    private NumberBase numberBase;

    public string Name { get; } = name;
    public int Digits { get; } = digits;

    /// <summary>The register's size in bytes.</summary>
    private int Size => (Digits + 1) / 2;

    /// <summary>What stands before a hexadecimal value.</summary>
    public string HexPrefix { get; init; } = "$";

    [ObservableProperty]
    private string text = "";

    /// <summary>The base the value is shown and entered in (a leading $ or % enters hex or binary in any base).</summary>
    public NumberBase Base
    {
        get => numberBase;
        set
        {
            numberBase = value;
            Refresh();
        }
    }

    public void Refresh()
    {
        refreshing = true;
        Text = VariableViewModel.Format(read(), Size, numberBase, HexPrefix);
        refreshing = false;
    }

    partial void OnTextChanged(string value)
    {
        if (refreshing) return;
        if (VariableViewModel.TryParse(value, Size, numberBase, out int v)) write(v);
        else report($"invalid value for {Name}: \"{value}\"");
        Refresh();
    }
}

/// <summary>One condition-code bit, shown as a toggle so it can be set or cleared.</summary>
public sealed partial class FlagViewModel(string name, int mask, Func<byte> read, Action<byte> write) : ObservableObject
{
    private bool refreshing;

    public string Name { get; } = name;

    [ObservableProperty]
    private bool isSet;

    public void Refresh()
    {
        refreshing = true;
        IsSet = (read() & mask) != 0;
        refreshing = false;
    }

    partial void OnIsSetChanged(bool value)
    {
        if (refreshing) return;
        byte ccr = read();
        write((byte)(value ? ccr | mask : ccr & ~mask));
    }
}

/// <summary>The number base of the Variable Watch values (Wookie's Base button cycles hex, decimal, binary).</summary>
public enum NumberBase
{
    Hex,
    Decimal,
    Binary,
}

/// <summary>A row of the Variable Watch panel.</summary>
public sealed partial class VariableViewModel(string name, int address, int size, Func<int?> read, Action<int> write,
    Action<string> report, Action<VariableViewModel> remove) : ObservableObject
{
    private bool refreshing;
    private NumberBase numberBase;

    public string Name { get; } = name;
    public int Address { get; } = address;
    public string AddressText => HexPrefix + Address.ToString("X4");

    /// <summary>What stands before a hexadecimal value.</summary>
    public string HexPrefix { get; init; } = "$";
    public int Size { get; } = size;

    /// <summary>The value in the current base; editable (a leading $ or % chooses hex or binary for the entry).</summary>
    [ObservableProperty]
    private string valueText = "";

    /// <summary>The base the value is shown and entered in.</summary>
    public NumberBase Base
    {
        get => numberBase;
        set
        {
            numberBase = value;
            Refresh();
        }
    }

    public void Refresh()
    {
        refreshing = true;
        ValueText = read() is int v ? Format(v, Size, numberBase, HexPrefix) : "";
        refreshing = false;
    }

    /// <summary>Formats a value: $12AB, 4779, or %00010010 10101011, or for a GNU assembler ("0x") 0x12AB and
    /// 0b00010010 10101011.</summary>
    public static string Format(int value, int size, NumberBase numberBase, string hexPrefix = "$") => numberBase switch
    {
        NumberBase.Decimal => (4 == size ? (long)(uint)value : value).ToString(CultureInfo.InvariantCulture),
        NumberBase.Binary => ("$" == hexPrefix ? "%" : "0b") + string.Join(" ", Enumerable.Range(0, size).Reverse()
            .Select(b => Convert.ToString((value >> (8 * b)) & 0xFF, 2).PadLeft(8, '0'))),
        _ => hexPrefix + value.ToString("X" + 2 * size),
    };

    /// <summary>Parses an entered value in the given base; a leading $ or 0x means hex, and % or 0b binary
    /// (0b only where the base is not hex, in which it is a number).</summary>
    public static bool TryParse(string? text, int size, NumberBase numberBase, out int value)
    {
        value = 0;
        if (null == text) return false;
        string s = text.Replace(" ", "").Replace("_", "");
        var b = numberBase;
        if (s.StartsWith('$')) { b = NumberBase.Hex; s = s[1..]; }
        else if (s.StartsWith('%')) { b = NumberBase.Binary; s = s[1..]; }
        else if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) { b = NumberBase.Hex; s = s[2..]; }
        else if (NumberBase.Hex != b && s.StartsWith("0b", StringComparison.OrdinalIgnoreCase)) { b = NumberBase.Binary; s = s[2..]; }
        if (0 == s.Length) return false;
        long number;
        try
        {
            number = b switch
            {
                NumberBase.Hex => Convert.ToInt64(s, 16),
                NumberBase.Binary => Convert.ToInt64(s, 2),
                _ => long.Parse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture),
            };
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException)
        {
            return false;
        }
        long max = (1L << (8 * size)) - 1;
        if (NumberBase.Decimal == b && 0 > number && number >= -(max + 1) / 2) number &= max;     // a negative decimal entry as two's complement
        if (0 > number || max < number) return false;
        value = (int)number;
        return true;
    }

    partial void OnValueTextChanged(string value)
    {
        if (refreshing) return;
        if (TryParse(value, Size, numberBase, out int v)) write(v);
        else report($"invalid value for {(0 < Name.Length ? Name : AddressText)}: \"{value}\"");
        Refresh();
    }

    /// <summary>Removes the row (Wookie's Delete). Assembling again restores the rows from the program.</summary>
    [RelayCommand]
    private void Remove() => remove(this);
}

/// <summary>One byte in the Memory panel.</summary>
public sealed partial class MemoryCellViewModel : ObservableObject
{
    [ObservableProperty] private string text = "";
    [ObservableProperty] private bool isUninitialized;
    [ObservableProperty] private bool isUnmapped;
    [ObservableProperty] private bool isChanged;
}

/// <summary>One 16-byte row of the Memory panel.</summary>
public sealed partial class MemoryRowViewModel : ObservableObject
{
    [ObservableProperty] private string addressText = "";

    /// <summary>The 16 bytes as characters: $20-$7E as themselves, anything else (and unmapped bytes) as '.'.</summary>
    [ObservableProperty] private string asciiText = "";

    public ObservableCollection<MemoryCellViewModel> Cells { get; } =
        new(Enumerable.Range(0, 16).Select(_ => new MemoryCellViewModel()));
}

internal static class Hex
{
    /// <summary>Parses hex with or without a leading '$' or "0x"; the value must fit in <paramref name="digits"/> hex digits.</summary>
    public static bool TryParse(string? s, int digits, out int value)
    {
        value = 0;
        if (null == s) return false;
        s = s.Trim();
        if (s.StartsWith('$')) s = s[1..];
        else if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
        if (0 == s.Length || s.Length > digits) return false;
        return int.TryParse(s, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
    }
}

/// <summary>One region of the memory map, with the parts of the program that fall in it.</summary>
public sealed record MemoryMapRowViewModel(string RangeText, string Name, string Notes, string Color, IReadOnlyList<MemoryMapBlockViewModel> Blocks);

/// <summary>A block of the program in a memory-map region; <see cref="Problem"/> when the mode has no memory there.</summary>
public sealed record MemoryMapBlockViewModel(string Text, bool Problem);


/// <summary>One processor in the toolbar's selector: its name, and for one not available yet, when it comes.</summary>
public sealed class ProcessorChoiceViewModel(UBoardSim.Ucsim.Processors.ProcessorInfo info, string note)
{
    public UBoardSim.Ucsim.Processors.ProcessorInfo Info { get; } = info;

    /// <summary>The selector's text, such as "68HC11" or "ATmega328P (AVR), coming next".</summary>
    public string Text { get; } = 0 == note.Length ? info.Name : $"{info.Name}, {note}";

    /// <summary>False for a processor that cannot be chosen yet.</summary>
    public bool IsEnabled => Info.Available;

    public string Tip => Info.Available ? Info.Summary : $"{Info.Summary} Not available yet.";

    public override string ToString() => Text;
}

/// <summary>An interrupt line's button, which holds the line active while it is pressed in.</summary>
public sealed partial class InterruptLineViewModel(string name, Action<bool> set) : ObservableObject
{
    public string Name { get; } = name;

    public string Tip { get; } = $"Pull the {name} pin low until pressed again";

    [ObservableProperty] private bool isActive;

    partial void OnIsActiveChanged(bool value) => set(value);
}
