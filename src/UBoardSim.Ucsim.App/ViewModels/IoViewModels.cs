// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Collections.ObjectModel;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UBoardSim.Mc68hc11;

namespace UBoardSim.Ucsim.App.ViewModels;

/// <summary>One pin LED in a port panel.</summary>
public sealed partial class PinViewModel(PortViewModel owner, int bit) : ObservableObject
{
    public int Bit { get; } = bit;
    public string BitText { get; } = bit.ToString();

    /// <summary>"O" for an output, "I" for an input, "" for a bit the port does not have.</summary>
    [ObservableProperty] private string direction = "";
    [ObservableProperty] private bool isLit;
    [ObservableProperty] private bool exists = true;

    [RelayCommand]
    private void Toggle() => owner.TogglePin(Bit);
}

/// <summary>A parallel port panel, like Wookie's Port A-E windows.</summary>
public sealed partial class PortViewModel : ObservableObject
{
    private readonly Simulator sim;
    private readonly Action<string, bool> report;
    private readonly Action refreshAll;

    public PortViewModel(Simulator sim, PortId port, Action<string, bool> report, Action refreshAll)
    {
        this.sim = sim;
        this.report = report;
        this.refreshAll = refreshAll;
        Port = port;
        Name = $"Port {port}";
        for (int bit = 7; bit >= 0; --bit) Pins.Add(new PinViewModel(this, bit));
    }

    public PortId Port { get; }
    public string Name { get; }
    public bool IsPortC => PortId.C == Port;
    public ObservableCollection<PinViewModel> Pins { get; } = new();

    [ObservableProperty] private string valueText = "";
    [ObservableProperty] private bool activeHigh = true;
    [ObservableProperty] private string latchText = "";

    public string PolarityText => ActiveHigh ? "Active High" : "Active Low";

    partial void OnActiveHighChanged(bool value)
    {
        OnPropertyChanged(nameof(PolarityText));
        Refresh();
    }

    [RelayCommand]
    private void TogglePolarity() => ActiveHigh = !ActiveHigh;

    /// <summary>STRA button: one active edge on the strobe A input.</summary>
    [RelayCommand]
    private void Strobe()
    {
        sim.Ports.PulseStra();
        report($"STRA edge: PORTCL = ${sim.Ports.Peek(IoPorts.PORTCL):X2}, STAF set.", false);
        refreshAll();
    }

    public void TogglePin(int bit)
    {
        byte pinMask = IoPorts.PinMask(Port);
        if ((pinMask & (1 << bit)) == 0) return;
        if ((sim.Ports.OutputMask(Port) & (1 << bit)) != 0)
        {
            report($"{Name} bit {bit} is an output; only input bits can be set from outside.", false);
            return;
        }
        if (PortId.C == Port && 4 <= bit && sim.Ports.KeypadActive)
        {
            report("The keypad drives port C bits 7-4; close the keypad to set them here.", false);
            return;
        }
        bool level = (sim.Ports.ExternalInputs[(int)Port] & (1 << bit)) != 0;
        sim.Ports.SetInput(Port, bit, !level, (long)sim.Cpu.Cycles);
        refreshAll();
    }

    public void Refresh()
    {
        byte pins = sim.Ports.Pins(Port);
        byte outMask = sim.Ports.OutputMask(Port);
        byte exists = IoPorts.PinMask(Port);
        foreach (var p in Pins)
        {
            int m = 1 << p.Bit;
            p.Exists = (exists & m) != 0;
            p.Direction = !p.Exists ? "" : (outMask & m) != 0 ? "O" : "I";
            bool level = (pins & m) != 0;
            p.IsLit = p.Exists && (ActiveHigh ? level : !level);
        }
        ValueText = $"0x{pins:X2}";
        if (IsPortC)
        {
            bool staf = (sim.Ports.Peek(IoPorts.PIOC) & IoPorts.STAF) != 0;
            LatchText = $"PORTCL ${sim.Ports.Peek(IoPorts.PORTCL):X2}   STAF {(staf ? 1 : 0)}";
        }
    }
}

/// <summary>One key of the keypad. <see cref="IsDown"/> is true while the pointer holds it.</summary>
public sealed partial class KeypadKeyViewModel(KeypadViewModel owner, int key) : ObservableObject
{
    public int Key { get; } = key;
    public string Label { get; } = key.ToString("X");
    public string Tip { get; } = $"Key {key:X}: joins row PC{key / 4} to column PC{4 + key % 4} while held";

    [ObservableProperty] private bool isDown;

    partial void OnIsDownChanged(bool value) => owner.KeyChanged(this, value);
}

/// <summary>The 16-key keypad on port C, like Wookie's Keypad window.</summary>
public sealed partial class KeypadViewModel : ObservableObject
{
    private readonly Simulator sim;
    private readonly Action refreshAll;

    public KeypadViewModel(Simulator sim, Action refreshAll)
    {
        this.sim = sim;
        this.refreshAll = refreshAll;
        for (int k = 0; k < 16; ++k) Keys.Add(new KeypadKeyViewModel(this, k));
    }

    /// <summary>Keys 0-F, four to a row: 0-3, 4-7, 8-B, C-F.</summary>
    public ObservableCollection<KeypadKeyViewModel> Keys { get; } = new();

    /// <summary>Shows the keypad and attaches it to port C.</summary>
    [ObservableProperty] private bool isAttached;

    /// <summary>True when the keypad is attached but DDRC is not $0F (Wookie: "DDRC is not set properly!").</summary>
    [ObservableProperty] private bool ddrcIncorrect;

    partial void OnIsAttachedChanged(bool value)
    {
        sim.Ports.AttachKeypad(value, (long)sim.Cpu.Cycles);
        if (!value)
            foreach (var k in Keys) k.IsDown = false;
        refreshAll();
    }

    internal void KeyChanged(KeypadKeyViewModel key, bool down)
    {
        if (down) sim.Ports.SetKeypadKey(key.Key, (long)sim.Cpu.Cycles);
        else if (sim.Ports.KeypadKey == key.Key) sim.Ports.SetKeypadKey(-1, (long)sim.Cpu.Cycles);
        refreshAll();
    }

    public void Refresh() => DdrcIncorrect = IsAttached && !sim.Ports.KeypadDdrcCorrect;
}

/// <summary>A row of the control register panel.</summary>
public sealed partial class ControlRegisterViewModel(int offset, Action<int, byte> write, Action<string> report) : ObservableObject
{
    private bool refreshing;

    public string AddressText { get; } = $"${IoPorts.Base + offset:X4}";
    public string Name { get; } = IoPorts.Names[offset] is { Length: > 0 } n ? n : "(reserved)";
    public int Offset { get; } = offset;

    /// <summary>The value in hex; editable, as with Modify in Wookie's Register Watch.</summary>
    [ObservableProperty] private string hexText = "";
    [ObservableProperty] private string binaryText = "";

    public void Show(byte value)
    {
        refreshing = true;
        HexText = $"${value:X2}";
        BinaryText = Convert.ToString(value, 2).PadLeft(8, '0');
        refreshing = false;
    }

    partial void OnHexTextChanged(string value)
    {
        if (refreshing) return;
        if (VariableViewModel.TryParse(value, 1, NumberBase.Hex, out int v)) write(Offset, (byte)v);
        else report($"invalid value for {Name}: \"{value}\"");
    }
}

/// <summary>One Pin Scope channel.</summary>
public sealed partial class ScopeChannelViewModel : ObservableObject
{
    public const double TraceWidth = 360, TraceHeight = 22;

    [ObservableProperty] private int pinIndex;
    [ObservableProperty] private Points trace = new();
    [ObservableProperty] private string measurementText = "";

    /// <summary>The waveform from cycle <paramref name="start"/> for <paramref name="span"/> cycles, drawn up to
    /// <paramref name="now"/>. Changes closer together than half a pixel are drawn as one vertical line.</summary>
    public static Points TraceOf(IReadOnlyList<Edge> edges, long start, long span, long now)
    {
        const double High = 2, Low = TraceHeight - 2;
        static double Y(bool level) => level ? High : Low;
        double X(long cycle) => Math.Clamp((cycle - start) / (double)span, 0, 1) * TraceWidth;
        int next = 0;
        bool level = 0 < edges.Count && edges[0].Level;
        for (; edges.Count > next && start >= edges[next].Cycle; ++next) level = edges[next].Level;
        var points = new Points { new Point(0, Y(level)) };
        while (edges.Count > next)
        {
            double x = X(edges[next].Cycle);
            bool before = level;
            int changes = 0;
            for (; edges.Count > next && (0 == changes || 0.5 > X(edges[next].Cycle) - x); ++next)
            {
                if (level == edges[next].Level) continue;
                level = edges[next].Level;
                ++changes;
            }
            if (0 == changes) continue;
            points.Add(new Point(x, Y(before)));
            points.Add(new Point(x, Y(!before)));
            if (before == level) points.Add(new Point(x, Y(level)));
        }
        points.Add(new Point(X(now), Y(level)));
        return points;
    }
}

/// <summary>A peripheral's registers in the I/O Registers panel, which can be folded away.</summary>
public sealed partial class PeripheralViewModel(string name, bool isOpen, IReadOnlyList<PeripheralRegisterViewModel> registers, Action changed) : ObservableObject
{
    public string Name { get; } = name;

    public IReadOnlyList<PeripheralRegisterViewModel> Registers { get; } = registers;

    [ObservableProperty] private bool isOpen = isOpen;

    partial void OnIsOpenChanged(bool value)
    {
        Refresh();
        changed();
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void Toggle() => IsOpen = !IsOpen;

    /// <summary>Reads the registers again when they show.</summary>
    public void Refresh()
    {
        if (!IsOpen) return;
        foreach (var register in Registers) register.Refresh();
    }
}

/// <summary>An I/O register: its value in hex, and a button for each of its bits (blank where it has none).</summary>
public sealed partial class PeripheralRegisterViewModel : ObservableObject
{
    private readonly UBoardSim.Ucsim.Processors.PeripheralRegister register;
    private readonly Func<int> read;
    private readonly Action<int> write;
    private readonly Action<string> report;
    private readonly string hexPrefix;
    private bool refreshing;

    public PeripheralRegisterViewModel(UBoardSim.Ucsim.Processors.PeripheralRegister register, string hexPrefix, Func<int> read, Action<int> write, Action<string> report)
    {
        (this.register, this.hexPrefix, this.read, this.write, this.report) = (register, hexPrefix, read, write, report);
        Bits = 0 == register.Bits.Count ? [] : Enumerable.Range(0, register.Width).Reverse().Select(position =>
            new PeripheralBitViewModel(register.Bits.FirstOrDefault(bit => position == bit.Position), () => write(read() ^ 1 << position))).ToArray();
    }

    public string Name => register.Name;

    public string Meaning => register.Meaning;

    public string AddressText => hexPrefix + register.Address.ToString("X2");

    public IReadOnlyList<PeripheralBitViewModel> Bits { get; }

    public bool HasBits => 0 < Bits.Count;

    [ObservableProperty] private string text = "";

    public void Refresh()
    {
        refreshing = true;
        int value = read();
        Text = VariableViewModel.Format(value, register.Width / 8, NumberBase.Hex, hexPrefix);
        for (int i = 0; Bits.Count > i; ++i) Bits[i].IsSet = 0 != (value >> (Bits.Count - 1 - i) & 1);
        refreshing = false;
    }

    partial void OnTextChanged(string value)
    {
        if (refreshing) return;
        if (VariableViewModel.TryParse(value, register.Width / 8, NumberBase.Hex, out int number)) write(number);
        else report($"invalid value for {Name}: \"{value}\"");
        Refresh();
    }
}

/// <summary>A bit of an I/O register, a button that inverts it.</summary>
public sealed partial class PeripheralBitViewModel(UBoardSim.Ucsim.Processors.PeripheralBit? bit, Action invert) : ObservableObject
{
    public string Name { get; } = bit?.Name ?? "";

    /// <summary>False where the register has no bit.</summary>
    public bool Exists { get; } = null != bit;

    public string Tip { get; } = null == bit ? "" : 0 == bit.Meaning.Length ? bit.Name : $"{bit.Name}: {bit.Meaning}";

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Digit))] private bool isSet;

    public string Digit => IsSet ? "1" : "0";

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void Invert() => invert();
}
