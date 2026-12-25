// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-C6 Technical Reference Manual, version 1.2, chapter 7 (GPIO Matrix and IO MUX), and a XIAO ESP32C3 and an ESP32-C6
// (tools/measurements/c3_c6_fast_gpio).

using System.Numerics;

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The glitch filters between the pads and GPIO_IN, the interrupts, and the matrix: a level reaches those once it has stood for the filter's
/// time, and one that ends sooner never does. Each pin has a filter of about two IO MUX clocks (FILTER_EN, bit 15 of its IO MUX register), and the
/// ESP32-C6 has eight more with a time of their own for any pin (<see cref="SetFlexFilter"/>).
/// </summary>
public sealed partial class Gpio
{
    const int FlexFilters = 8;

    /// <summary>How many of the IO MUX's clocks a level must stand to pass a pin's own filter, at least.</summary>
    public double PinFilterClocks { get; init; } = 2;

    readonly uint[] flexFilters = new uint[FlexFilters];
    // The pins with IO_MUX's filter, those with any, the levels those give, and the pins whose own level has not stood long enough yet.
    ulong pinFilters, filteredPins, filteredLevels, unsettledPins;
    readonly double[] unsettledSince = new double[Pins];

    // The time, in ticks of the chip's reference clock.
    ulong referenceTicks;

    /// <summary>A period of the IO MUX's clock in ticks of the chip's reference clock (infinite when it stands), or null for a chip whose
    /// filters are not modeled.</summary>
    public Func<double>? FilterClockTicks { get; set; }

    /// <summary>The frequency of the chip's reference clock, in Hz.</summary>
    public Func<double> ReferenceHz { get; set; } = () => 160e6;

    /// <summary>Called when a pin's level begins to stand its filter's time, which gives the chip a deadline.</summary>
    public Action? FilterStarted { get; set; }

    /// <summary>Counts the time that the devices are about to count too.</summary>
    public void PassTime(ulong ticks) => referenceTicks += ticks;

    /// <summary>GPIO_EXT_GLITCH_FILTER_CHn: enable (bit 0), pin (bits 1 to 6), and the time a level must stand, in clocks less 1 (bits 7 to
    /// 12). The window's width (bits 13 to 18) changed nothing for single pulses.</summary>
    public void SetFlexFilter(int channel, uint value)
    {
        flexFilters[channel] = value;
        UpdateFilters();
    }

    void SetPinFilter(int pin, bool on)
    {
        if (null == FilterClockTicks || on == (0 != (pinFilters & 1ul << pin))) return;
        pinFilters ^= 1ul << pin;
        UpdateFilters();
    }

    void UpdateFilters()
    {
        ulong pins = pinFilters;
        foreach (uint filter in flexFilters)
            if (0 != (filter & 1)) pins |= 1ul << (int)(filter >> 1 & 0x3F);
        pins &= PinMask;
        if (pins == filteredPins) return;
        ulong added = pins & ~filteredPins;
        filteredLevels = filteredLevels & ~added | InputWithSignals() & added;
        filteredPins = pins;
        unsettledPins &= pins;
        routesChanged = true;
    }

    /// <summary>How long a level must stand to pass a pin's filters, in reference ticks.</summary>
    double FilterTicks(int pin)
    {
        double clocks = 0 != (pinFilters & 1ul << pin) ? PinFilterClocks : 0;
        foreach (uint filter in flexFilters)
            if (0 != (filter & 1) && pin == (int)(filter >> 1 & 0x3F)) clocks = Math.Max(clocks, (filter >> 7 & 0x3F) + 1);
        return 0 == clocks ? 0 : clocks * FilterClockTicks!();
    }

    /// <summary>A pin's level changed <paramref name="age"/> seconds ago: it reaches what follows the pin inside the chip, now or after its
    /// filter's time.</summary>
    void PassEdge(int pin, bool level, double age, bool interrupts = true)
    {
        ulong bit = 1ul << pin;
        if (0 == (filteredPins & bit))
        {
            if (interrupts) NoteEdge(pin, level);
            EdgeAge = age;
            InputChanged?.Invoke(pin, level);
            EdgeAge = 0;
            return;
        }
        double at = referenceTicks - age * ReferenceHz();
        SettleFilter(pin, at);
        if (level == (0 != (filteredLevels & bit))) unsettledPins &= ~bit;
        else if (0 == (unsettledPins & bit))
        {
            unsettledPins |= bit;
            unsettledSince[pin] = at;
            FilterStarted?.Invoke();
        }
    }

    void SettleFilter(int pin, double now)
    {
        ulong bit = 1ul << pin;
        if (0 == (unsettledPins & bit)) return;
        double passes = unsettledSince[pin] + FilterTicks(pin);
        if (now < passes - Rounding) return;
        unsettledPins &= ~bit;
        filteredLevels ^= bit;
        bool level = 0 != (filteredLevels & bit);
        NoteEdge(pin, level);
        EdgeAge = Math.Max(0, referenceTicks - passes) / ReferenceHz();
        InputChanged?.Invoke(pin, level);
        EdgeAge = 0;
    }

    // What an edge's age in seconds may be off by, in reference ticks.
    const double Rounding = 1e-3;

    void SettleFilters()
    {
        for (ulong pins = unsettledPins; 0 != pins; pins &= pins - 1) SettleFilter(BitOperations.TrailingZeroCount(pins), referenceTicks);
    }

    /// <summary>Reference ticks until a level passes a filter, or null.</summary>
    public ulong? FilterDeadline
    {
        get
        {
            ulong? first = null;
            for (ulong pins = unsettledPins; 0 != pins; pins &= pins - 1)
            {
                int pin = BitOperations.TrailingZeroCount(pins);
                double left = unsettledSince[pin] + FilterTicks(pin) - referenceTicks;
                if (double.IsInfinity(left)) continue;
                ulong ticks = (ulong)Math.Ceiling(Math.Max(1, left));
                first = null == first ? ticks : Math.Min(first.Value, ticks);
            }
            return first;
        }
    }

    /// <summary>Replaces the levels of the pins that have a filter with what it gives.</summary>
    ulong Filtered(ulong levels) => levels & ~filteredPins | filteredLevels & filteredPins;
}
