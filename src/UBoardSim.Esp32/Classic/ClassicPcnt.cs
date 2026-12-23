// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Register layout from ESP-IDF soc/esp32/register/soc/pcnt_reg.h; ESP32 Technical Reference Manual chapter 23.

using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Esp32.Classic;

/// <summary>
/// The classic ESP32's pulse counter (0x3FF57000): 8 units of 16-bit counters, each with 2 channels that count the edges of a
/// pulse signal, up or down as their modes say, while the level of a control signal reverses the direction or holds the count.
/// Each unit's glitch filter passes an input's new level after it has lasted FILTER_THRES APB cycles. The high and low limits
/// set the count back to 0; the limits, the two thresholds, and zero raise the unit's interrupt, with STATUS holding which it
/// was. PCNT_CTRL's CNT_RST bits hold the counters at 0 from reset on, and its CNT_PAUSE bits stop them.
/// </summary>
public sealed class ClassicPcnt : EspDevice
{
    const int Units = 8, UnitInputs = 4;
    const uint UnitStride = 12, Count0 = 0x60, IntRaw = 0x80, IntStatus = 0x84, IntEnable = 0x88, IntClear = 0x8C, Status0 = 0x90,
        Control = 0xB0, Date = 0xFC;
    const uint FilterEnable = 1u << 10, ZeroEnable = 1u << 11, HighLimitEnable = 1u << 12, LowLimitEnable = 1u << 13,
        Threshold0Enable = 1u << 14, Threshold1Enable = 1u << 15;
    const uint ZeroEvent = 1u << 6, HighLimitEvent = 1u << 5, LowLimitEvent = 1u << 4, Threshold0Event = 1u << 3, Threshold1Event = 1u << 2;

    static readonly (uint, uint)[] RegisterResetValues =
    [
        .. Enumerable.Range(0, Units).Select(unit => ((uint)unit * UnitStride, 0x3C10u)), (Control, 0x5555), (Date, 0x1412_2600),
    ];

    readonly RegRam registers = new() { ResetValues = RegisterResetValues };
    readonly short[] count = new short[Units];
    readonly uint[] events = new uint[Units];
    readonly bool[] zeroFromBelow = new bool[Units];
    uint interruptRaw;

    /// <summary>One input signal: its level in the GPIO matrix, the level the filter passes, and the APB cycles until the filter
    /// passes a new one, or null.</summary>
    struct Input
    {
        public bool Level, Passed;
        public ulong? PassesIn;
    }

    // Four a unit: the pulse signals of channels 0 and 1, and their control signals.
    readonly Input[] inputs = new Input[Units * UnitInputs];

    /// <summary>Whether a filter has a new level that it has not passed.</summary>
    bool filtering;

    public ClassicPcnt() => ModuleReset();

    protected override void Clear()
    {
        registers.ModuleReset();
        foreach (Array state in new Array[] { count, events, zeroFromBelow }) Array.Clear(state);
        for (int i = 0; inputs.Length > i; ++i) inputs[i] = inputs[i] with { Passed = inputs[i].Level, PassesIn = null };
        interruptRaw = 0;
        filtering = false;
    }

    /// <summary>The GPIO matrix input signals in the order of the inputs (gpio_sig_map.h PCNT_SIG_CH0_IN0_IDX and so on): units
    /// 0 to 4 have signals 39 to 58, and units 5 to 7 have 71 to 82.</summary>
    public static readonly int[] Signals = [.. Enumerable.Range(39, 5 * UnitInputs), .. Enumerable.Range(71, 3 * UnitInputs)];

    /// <summary>Follows the input signals in the GPIO matrix.</summary>
    public void Connect(ClassicGpio gpio)
    {
        for (int i = 0; Signals.Length > i; ++i)
        {
            int input = i;
            gpio.ListenOn(Signals[i], level => InputChanged(input, level));
        }
    }

    uint Unit(int unit, uint offset) => registers.Read((uint)unit * UnitStride + offset);

    void InputChanged(int input, bool level)
    {
        ref var state = ref inputs[input];
        state.Level = level;
        uint config = Unit(input / UnitInputs, 0), threshold = config & 0x3FF;
        if (level == state.Passed) state.PassesIn = null;
        else if (0 == (config & FilterEnable) || 0 == threshold) Pass(input);
        else (state.PassesIn, filtering) = (threshold, true);
    }

    /// <summary>An input's new level comes through its filter: an edge of a pulse signal counts.</summary>
    void Pass(int input)
    {
        ref var state = ref inputs[input];
        (state.Passed, state.PassesIn) = (state.Level, null);
        int unit = input / UnitInputs, channel = input % UnitInputs;
        if (2 <= channel || 0 != (registers.Read(Control) & (3u << (2 * unit)))) return;
        // A channel's modes, 2 bits each: NEG_MODE, POS_MODE (1 counts up, 2 down), HCTRL_MODE, and LCTRL_MODE (1 reverses the
        // direction, 2 holds the count).
        uint modes = Unit(unit, 0) >> (16 + 8 * channel);
        int change = ((modes >> (state.Passed ? 2 : 0)) & 3) switch { 1 => 1, 2 => -1, _ => 0 };
        uint control = (modes >> (inputs[input + 2].Passed ? 4 : 6)) & 3;
        if (0 == change || 2 <= control) return;
        CountBy(unit, 1 == control ? -change : change);
    }

    void CountBy(int unit, int change)
    {
        uint config = Unit(unit, 0), thresholds = Unit(unit, 4), limits = Unit(unit, 8);
        int value = count[unit] + change;
        uint raised = 0;
        void Check(uint enable, bool reached, uint raises)
        {
            if (0 != (config & enable) && reached) raised |= raises;
        }
        Check(ZeroEnable, 0 == value, ZeroEvent);
        Check(HighLimitEnable, value >= (short)limits, HighLimitEvent);
        Check(LowLimitEnable, value <= (short)(limits >> 16), LowLimitEvent);
        Check(Threshold0Enable, value == (short)thresholds, Threshold0Event);
        Check(Threshold1Enable, value == (short)(thresholds >> 16), Threshold1Event);
        if (0 != (raised & (HighLimitEvent | LowLimitEvent))) value = 0;
        if (0 == value) zeroFromBelow[unit] = 0 < change;
        count[unit] = (short)value;
        if (0 == raised) return;
        events[unit] = raised;
        interruptRaw |= 1u << unit;
    }

    public override ClockDomain? Clock => ClockDomain.Apb;

    public override ulong? NextDeadline => filtering ? inputs.Min(input => input.PassesIn) : null;

    public override void Tick(ulong ticks)
    {
        if (!filtering) return;
        while (true)
        {
            // The inputs' levels pass in the order of their times.
            int first = -1;
            for (int i = 0; inputs.Length > i; ++i)
                if (inputs[i].PassesIn <= ticks && (0 > first || inputs[i].PassesIn < inputs[first].PassesIn)) first = i;
            if (0 > first) break;
            Pass(first);
        }
        for (int i = 0; inputs.Length > i; ++i) inputs[i].PassesIn -= ticks;
        filtering = inputs.Any(input => null != input.PassesIn);
    }

    public override ulong InterruptSources => 0 != (interruptRaw & registers.Read(IntEnable)) ? 1ul : 0ul;

    /// <summary>PCNT_Un_STATUS: the last events, and in bits 0 and 1 whether the count is 0 and came from above (0) or below (1),
    /// or is negative (2) or positive (3).</summary>
    uint StatusOf(int unit) => events[unit] | Math.Sign(count[unit]) switch { 0 => zeroFromBelow[unit] ? 1u : 0u, < 0 => 2, _ => 3 };

    public override uint Read(uint offset) => offset switch
    {
        >= Count0 and < IntRaw => (ushort)count[(offset - Count0) / 4],
        IntRaw => interruptRaw,
        IntStatus => interruptRaw & registers.Read(IntEnable),
        >= Status0 and < Control => StatusOf((int)(offset - Status0) / 4),
        _ => registers.Read(offset),
    };

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case >= Count0 and < IntEnable or >= Status0 and < Control: break;
            case IntClear: interruptRaw &= ~value; break;
            default: registers.Write(offset, value); break;
        }
        if (Control == offset)
            for (int unit = 0; Units > unit; ++unit)
                if (0 != (value & (1u << (2 * unit)))) count[unit] = 0;
        return WriteEffect.None;
    }
}
