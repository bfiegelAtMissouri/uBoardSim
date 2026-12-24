// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-C3 Technical Reference Manual, version 1.4, chapter 34 (On-Chip Sensor and Analog Signal Processing), and
// ESP-IDF components/soc/<chip>/register/soc/apb_saradc_reg.h.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>Where a chip's APB_SARADC block has the digital controller's registers and fields. A channel in the filters' and monitors'
/// registers and in a result is <see cref="ChannelBits"/> wide, with the unit in the bit above it.</summary>
public sealed record AdcStreamLayout
{
    /// <summary>The pattern table's first register for unit 1 and for unit 2: the same one where the units share a table, whose items then
    /// have the unit in bit 5.</summary>
    public required (uint Unit1, uint Unit2) Patterns { get; init; }

    public bool SharedPattern => Patterns.Unit1 == Patterns.Unit2;

    public required uint FilterControl { get; init; }

    /// <summary>The lowest bits of FILTER_CHANNEL0 and FILTER_CHANNEL1.</summary>
    public required (int Filter0, int Filter1) FilterChannelShifts { get; init; }

    public required int ChannelBits { get; init; }

    /// <summary>Whether CTRL2's SAR1_INV and SAR2_INV invert the 13 bits of a result (they do nothing on an ESP32-C6).</summary>
    public bool Inverts { get; init; } = true;

    /// <summary>The bit of a result that names the unit, or null on a chip with one unit.</summary>
    public int? ResultUnitBit { get; init; }

    public required (uint Unit1, uint Unit2) Data { get; init; }

    public required (uint Monitor0, uint Monitor1) Thresholds { get; init; }

    public required uint ThresholdEnables { get; init; }

    public required uint InterruptRaw { get; init; }

    public required uint DmaConf { get; init; }

    public static readonly AdcStreamLayout Esp32S3 = new()
    {
        Patterns = (0x18, 0x28), FilterControl = 0x3C, FilterChannelShifts = (19, 14), ChannelBits = 4, ResultUnitBit = 17, Data = (0x40, 0x78),
        Thresholds = (0x44, 0x48), ThresholdEnables = 0x58, InterruptRaw = 0x60, DmaConf = 0x6C,
    };

    public static readonly AdcStreamLayout Esp32C3 = new()
    {
        Patterns = (0x18, 0x18), FilterControl = 0x28, FilterChannelShifts = (22, 18), ChannelBits = 3, ResultUnitBit = 16, Data = (0x2C, 0x30),
        Thresholds = (0x34, 0x38), ThresholdEnables = 0x3C, InterruptRaw = 0x44, DmaConf = 0x50,
    };

    public static readonly AdcStreamLayout Esp32C6 = Esp32C3 with { ResultUnitBit = null, Inverts = false };
}

/// <summary>
/// The continuous conversions of the SAR ADCs' digital controller (APB_SARADC), which ESP-IDF's continuous-mode driver uses. While CTRL2
/// TIMER_EN is set, a conversion falls due every 2 TIMER_TARGET cycles of the controller's clock. Each takes the next item of the pattern
/// table (6 bits: the attenuation in bits 0 and 1, the channel from bit 2). The ESP32-S3 has a table for each unit, which
/// CTRL WORK_MODE and SAR_SEL choose between: one unit alone (0), both at once (1), or the two in turn (2). The filters and monitors that name
/// the channel see the result. The unit's DATA_STATUS register has it unfiltered; with DMA_CONF APB_ADC_TRANS set, the filtered one goes to the
/// DMA controller, with an EOF every APB_ADC_EOF_NUM results.
///
/// A XIAO ESP32C3 and an ESP32-C6 measured it (tools/measurements/c3_c6_adc_stream): the first conversion comes half a period and
/// <see cref="StartTicks"/> after TIMER_EN; with MEAS_NUM_LIMIT they end after MAX_MEAS_NUM; a filter starts from the first result after its factor was 0 and
/// gives 0 while FILTER_RESET is set; of two filters that name one channel only one acts; and the monitors compare the filtered result
/// with their limits, where a result equal to a limit raises nothing.
/// </summary>
public sealed class AdcStream(RegRam registers, AdcStreamLayout layout)
{
    const uint Control = 0x00, Control2 = 0x04, FilterFactors = 0x08;
    const uint TimerEnable = 1u << 24, FilterReset = 1u << 31;

    /// <summary>From TIMER_EN to the timer's own start, in ticks of 80 MHz (12.5 us, with the waits that ESP-IDF's driver sets).</summary>
    const double StartTicks = 1000;

    const uint Unit1Done = 1u << 31, High0 = 1u << 29, Low0 = 1u << 27;

    readonly int[] pointer = new int[2];
    readonly double?[] filtered = new double?[2];
    double elapsed;
    int sinceEof, conversions;
    bool running, nextUnit2;

    /// <summary>The code of a unit's (0 or 1) channel at an attenuation (0 to 3).</summary>
    public required Func<int, int, uint, uint> Code { get; init; }

    /// <summary>The controller clock's period in ticks of 80 MHz.</summary>
    public required Func<double> ClockPeriod { get; init; }

    /// <summary>Hands a result to the DMA controller, and whether it ends a frame.</summary>
    public Action<uint, bool>? PushDma { get; set; }

    bool Limited => 0 != (registers.Read(Control2) & 1) && (registers.Read(Control2) >> 1 & 0xFF) <= conversions;

    /// <summary>The ticks of 80 MHz from one conversion to the next, or 0 while none are made.</summary>
    double Period => !running || Limited ? 0 : 2 * (registers.Read(Control2) >> 12 & 0xFFF) * ClockPeriod();

    public ulong? NextDeadline => Period is var period and > 0 ? (ulong)Math.Max(1, Math.Ceiling(period - elapsed)) : null;

    public void Clear()
    {
        Array.Clear(pointer);
        Array.Clear(filtered);
        (elapsed, sinceEof, conversions, running, nextUnit2) = (0, 0, 0, false, false);
    }

    /// <summary>Follows a write to one of the block's registers.</summary>
    public void Written(uint offset, uint value)
    {
        if (Control == offset)
        {
            // SAR_PATT_P_CLEAR restarts the pattern table (the ESP32-S3 has one such bit for each).
            if (0 != (value & 1u << 23)) pointer[0] = 0;
            if (0 != (value & 1u << 24) && !layout.SharedPattern) pointer[1] = 0;
        }
        else if (Control2 == offset && running != (0 != (value & TimerEnable)))
        {
            (running, conversions) = (!running, 0);
            elapsed = Period / 2 - StartTicks;
        }
        else if (FilterFactors == offset)
        {
            for (int n = 0; 2 > n; ++n)
                if (0 == (value >> (0 == n ? 29 : 26) & 7)) filtered[n] = null;
        }
        else if (layout.DmaConf == offset && 0 != (value & 1u << 30)) (pointer[0], pointer[1], sinceEof) = (0, 0, 0);
    }

    public void Tick(ulong ticks)
    {
        if (Period is not (var period and > 0)) return;
        elapsed += ticks;
        while (period <= elapsed && !Limited)
        {
            elapsed -= period;
            ++conversions;
            uint control = registers.Read(Control);
            switch (layout.SharedPattern ? 0 : control >> 3 & 3)
            {
                case 1:
                    Convert(0);
                    Convert(1);
                    break;
                case 2:
                    Convert(nextUnit2 ? 1 : 0);
                    nextUnit2 = !nextUnit2;
                    break;
                default:
                    Convert(!layout.SharedPattern && 0 != (control & 1u << 5) ? 1 : 0);
                    break;
            }
        }
    }

    void Convert(int table)
    {
        int length = (int)(registers.Read(Control) >> (0 == table ? 15 : 19) & (layout.SharedPattern ? 7u : 15u)) + 1;
        int index = pointer[table] % length;
        pointer[table] = (index + 1) % length;
        uint first = 0 == table ? layout.Patterns.Unit1 : layout.Patterns.Unit2;
        uint item = registers.Read(first + (uint)(index / 4) * 4) >> (18 - 6 * (index % 4)) & 0x3F;
        int unit = layout.SharedPattern ? (int)(item >> 5) : table;
        uint channel = item >> 2 & (1u << layout.ChannelBits) - 1;
        uint code = Code(unit, (int)channel, item & 3);
        uint name = channel | (uint)unit << layout.ChannelBits;
        bool inverted = layout.Inverts && 0 != (registers.Read(Control2) & 1u << 9 + unit);
        uint Result(uint value) => (inverted ? value ^ 0x1FFF : value) | channel << 13 | (layout.ResultUnitBit is int bit ? (uint)unit << bit : 0);
        registers.Set(0 == unit ? layout.Data.Unit1 : layout.Data.Unit2, Result(code));
        code = Filter(name, code);
        for (int n = 0; 2 > n; ++n) Monitor(n, name, code);
        Raise(Unit1Done >> unit);
        uint conf = registers.Read(layout.DmaConf);
        if (0 == (conf & 1u << 31)) return;
        bool endOfFrame = (conf & 0xFFFF) <= ++sinceEof;
        if (endOfFrame) sinceEof = 0;
        PushDma?.Invoke(Result(code), endOfFrame);
    }

    void Raise(uint interrupt) => registers.Set(layout.InterruptRaw, registers.Read(layout.InterruptRaw) | interrupt);

    uint Named(uint field) => field & (2u << layout.ChannelBits) - 1;

    /// <summary>The result of the filter that names the channel, or the code: ((k - 1) of the last result + the code) / k.</summary>
    uint Filter(uint name, uint code)
    {
        uint control = registers.Read(layout.FilterControl), factors = registers.Read(FilterFactors);
        for (int n = 0; 2 > n; ++n)
        {
            int factor = (int)(factors >> (0 == n ? 29 : 26) & 7);
            int shift = 0 == n ? layout.FilterChannelShifts.Filter0 : layout.FilterChannelShifts.Filter1;
            if (0 == factor || name != Named(control >> shift)) continue;
            if (0 != (control & FilterReset))
            {
                filtered[n] = null;
                return 0;
            }
            double value = filtered[n] is double last ? last + (code - last) / (1 << factor) : code;
            filtered[n] = value;
            return (uint)Math.Round(value);
        }
        return code;
    }

    void Monitor(int monitor, uint name, uint code)
    {
        uint setting = registers.Read(0 == monitor ? layout.Thresholds.Monitor0 : layout.Thresholds.Monitor1);
        if (0 == (registers.Read(layout.ThresholdEnables) & 1u << 31 - monitor) || name != Named(setting)) return;
        if ((setting >> 5 & 0x1FFF) < code) Raise(High0 >> monitor);
        if ((setting >> 18 & 0x1FFF) > code) Raise(Low0 >> monitor);
    }
}
