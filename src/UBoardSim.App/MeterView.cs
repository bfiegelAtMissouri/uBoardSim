// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.App;

/// <summary>
/// A digital multimeter on the running design: DC volts between a red and a black lead on any two part pins, or the DC
/// current through a resistor, an LED or diode, or a transistor's collector (read without opening the circuit, as a
/// clamp meter does). The reading is
/// the average over the simulation's time since the last reading, three readings a second, so a PWM output reads
/// as its average as on a real meter; below it are the value now and the least and greatest values since the leads
/// were placed. Resistance is read as with the design's power off (<see cref="CircuitSimulation.Ohms"/>).
/// </summary>
public sealed class MeterView : UserControl
{
    private readonly Func<CircuitSimulation?> source;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(333) };
    private readonly ComboBox modeBox = new() { ItemsSource = new[] { "DC volts", "DC current", "Resistance" }, SelectedIndex = 0, MinWidth = 120 };
    private readonly AutoCompleteBox redBox = new() { PlaceholderText = "Red lead: a pin, such as uno.D13", MinWidth = 220, FilterMode = AutoCompleteFilterMode.Contains };
    private readonly AutoCompleteBox blackBox = new() { PlaceholderText = "Black lead: a pin, such as uno.GND1", MinWidth = 220, FilterMode = AutoCompleteFilterMode.Contains };
    private readonly ComboBox partBox = new() { MinWidth = 160 };
    private readonly TextBlock readingText = new() { FontSize = 34, FontFamily = new FontFamily("Cascadia Mono,Consolas,Menlo,monospace") };
    private readonly TextBlock detailText = new() { Foreground = Brushes.DimGray };
    private readonly StackPanel voltsLeads, currentLead;
    private CircuitSimulation? simulation;
    private Multimeter? meter;
    private string meterKey = "";

    public MeterView(Func<CircuitSimulation?> source)
    {
        this.source = source;
        timer.Tick += (_, _) => Refresh();
        AttachedToVisualTree += (_, _) => timer.Start();
        DetachedFromVisualTree += (_, _) =>
        {
            timer.Stop();
            Disconnect();
        };
        modeBox.SelectionChanged += (_, _) => Refresh();
        voltsLeads = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6,
            Children = { Label("Red"), redBox, Label("Black"), blackBox },
        };
        currentLead = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { Label("Through"), partBox } };
        Content = new StackPanel
        {
            Margin = new Thickness(6), Spacing = 6,
            Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { modeBox, voltsLeads, currentLead } },
                readingText,
                detailText,
            },
        };
        Refresh();
    }

    private static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>Whether the meter reads current (else volts).</summary>
    public bool Current
    {
        get => 1 == modeBox.SelectedIndex;
        set => modeBox.SelectedIndex = value ? 1 : 0;
    }

    /// <summary>Whether the meter reads resistance.</summary>
    public bool Resistance
    {
        get => 2 == modeBox.SelectedIndex;
        set => modeBox.SelectedIndex = value ? 2 : 0;
    }

    /// <summary>The leads' pins as "part.pin", for volts and resistance.</summary>
    public string Red
    {
        get => redBox.Text ?? "";
        set => redBox.Text = value;
    }

    public string Black
    {
        get => blackBox.Text ?? "";
        set => blackBox.Text = value;
    }

    /// <summary>The part the current is read through.</summary>
    public string? Part
    {
        get => partBox.SelectedItem as string;
        set => partBox.SelectedItem = value;
    }

    /// <summary>The last reading's text.</summary>
    public string Reading => readingText.Text ?? "";

    private void Disconnect()
    {
        meter?.Dispose();
        meter = null;
        meterKey = "";
    }

    private static PinRef? Parse(string text, CircuitSimulation running)
    {
        int dot = text.IndexOf('.');
        if (0 >= dot) return null;
        var pin = new PinRef(text[..dot], text[(dot + 1)..]);
        return running.ProbePoints().Contains(pin) ? pin : null;
    }

    /// <summary>Takes a reading; the view does this three times a second.</summary>
    public void Refresh()
    {
        voltsLeads.IsVisible = !Current;
        currentLead.IsVisible = Current;
        var running = source();
        if (!ReferenceEquals(running, simulation))
        {
            Disconnect();
            simulation = running;
            var points = running?.ProbePoints().Select(p => p.ToString()).ToArray() ?? [];
            redBox.ItemsSource = points;
            blackBox.ItemsSource = points;
            if (0 == Black.Length && points.FirstOrDefault(p => p.Contains(".GND")) is { } ground) Black = ground;
            string? part = Part;
            partBox.ItemsSource = running?.CurrentParts ?? [];
            if (null != running && null != part && running.CurrentParts.Contains(part)) Part = part;
            else if (null != running && 0 < running.CurrentParts.Count) partBox.SelectedIndex = 0;
        }
        if (null == simulation)
        {
            readingText.Text = "----";
            detailText.Text = "Run the design to measure it.";
            return;
        }
        if (Resistance)
        {
            Disconnect();
            bool placed = Parse(Red, simulation) is not null && Parse(Black, simulation) is not null;
            double ohms = placed ? simulation.Ohms(Parse(Red, simulation)!.Value, Parse(Black, simulation)!.Value) : 0;
            readingText.Text = !placed ? "----" : MostOhms < ohms ? "OL" : FormatOhms(ohms);
            detailText.Text = !placed ? "Type or choose a pin for each lead."
                : MostOhms < ohms ? "Open: no resistor, coil, or closed switch joins these pins."
                : "As with the power off: every path through resistors, coils, and closed switches counts, LEDs and chips do not.";
            return;
        }
        string key = Current ? $"A {Part}" : $"V {Red} {Black}";
        if (key != meterKey)
        {
            Disconnect();
            if (Current)
            {
                meter = null == Part ? null : simulation.CreateAmmeter(Part);
            }
            else if (Parse(Red, simulation) is PinRef red && Parse(Black, simulation) is PinRef black)
            {
                meter = simulation.CreateVoltmeter(red, black);
            }
            meterKey = key;
            if (null == meter)
            {
                readingText.Text = "----";
                detailText.Text = Current ? "Choose a resistor, LED, diode, or transistor." : "Type or choose a pin for each lead.";
                return;
            }
        }
        if (null == meter) return;
        if (meter.Unknown)
        {
            readingText.Text = "unknown";
            detailText.Text = "The simulator finds no voltage here that fits all the parts; see Messages.";
            return;
        }
        string unit = Current ? "A" : "V";
        double average = meter.Read();
        var (minimum, maximum) = meter.Range;
        readingText.Text = Format(average, unit);
        detailText.Text = $"Now {Format(meter.Instant, unit)}   least {Format(minimum, unit)}   greatest {Format(maximum, unit)}";
    }

    /// <summary>The most a meter's highest range reads, 40 MΩ; above it the meter shows OL.</summary>
    private const double MostOhms = 40e6;

    /// <summary>A resistance in Ω, kΩ, or MΩ.</summary>
    public static string FormatOhms(double ohms)
    {
        var (scale, unit, decimals) = 999.95 > ohms ? (1.0, " Ω", "0.0") : 999_950 > ohms ? (1e3, " kΩ", "0.000") : (1e6, " MΩ", "0.000");
        return (ohms / scale).ToString(decimals, CultureInfo.InvariantCulture) + unit;
    }

    /// <summary>A reading with three decimals in V or A, or in mV or mA below 1.</summary>
    public static string Format(double value, string unit)
    {
        if (Math.Abs(value) < 1 && 0.0005 <= Math.Abs(value))
            return (value * 1000).ToString("0.000", CultureInfo.InvariantCulture) + " m" + unit;
        return value.ToString("0.000", CultureInfo.InvariantCulture) + " " + unit;
    }
}
