// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp-periph/src/pcnt.rs), Copyright (c) 2026 Joakim Eriksson, Alice, and Mattia Fiumara, MIT
// License.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The pulse counter: 4 units of 16-bit counters, each with 2 channels that count the edges of a pulse signal, up or
/// down as their modes say, the direction changed or the count held by the level of a control signal. The signals
/// come through the GPIO matrix (PCNT_SIG_CH0_IN0 is signal 33, PCNT_CTRL_CH0_IN0 35, 4 per unit). The high and low
/// limits reset the count; the limits, the thresholds, and zero raise the unit's interrupt with its status. A unit's glitch
/// filter (FILTER_EN, FILTER_THRES) passes a pulse of at least FILTER_THRES APB cycles, as a Feather ESP32-S3 TFT's did
/// (tools/measurements/s3_rmt_pcnt).
/// </summary>
public sealed class Pcnt : EspDevice
{
    const int Units = 4, UnitInputs = 4;
    const double ApbHz = 80_000_000;
    const uint FilterEnable = 1u << 10;

    /// <summary>PCNT_SIG_CH0_IN0_IDX: each unit has two pulse inputs and then two control inputs.</summary>
    public const int Signal0 = 33;

    /// <summary>The first of the 16 inputs in the GPIO matrix: <see cref="Signal0"/>, or the ESP32-C6's 101.</summary>
    public int FirstSignal { get; init; } = Signal0;

    readonly uint[,] conf = new uint[Units, 3];
    readonly short[] count = new short[Units];
    readonly uint[] status = new uint[Units];
    readonly RegRam other = new();
    uint interruptRaw, interruptEnable, control;

    // The edges that the filters have not passed yet: when each came, in APB cycles, and to what level. Four inputs a unit: the
    // pulse signals of channels 0 and 1, and their control signals.
    readonly (ulong At, bool Level)?[] unfiltered = new (ulong, bool)?[Units * UnitInputs];
    ulong now;

    public override ClockDomain? Clock => ClockDomain.Apb;

    public override void Tick(ulong ticks) => now += ticks;

    public override ulong? NextDeadline
    {
        get
        {
            ulong? best = null;
            for (int input = 0; unfiltered.Length > input; ++input)
                if (unfiltered[input] is var (at, _))
                {
                    ulong passes = Passes(input, at), wait = passes > now ? passes - now : 1;
                    if (best is null || wait < best) best = wait;
                }
            return best;
        }
    }

    /// <summary>The counter's clock period in ticks of 80 MHz: 2 on the ESP32-C6, whose APB clock runs at 40 MHz.</summary>
    public uint ClockTicks { get; init; } = 1;

    /// <summary>The clock edges at which a unit's filter waits to see a level, or 0 without it. A FILTER_THRES of 2 passed a
    /// Feather's pulses of 1 cycle too, and one of 10 passed none under 10; an ESP32-C6's filter wanted 2 edges whatever smaller number
    /// FILTER_THRES had (tools/measurements/c3_c6_rmt_pcnt).</summary>
    uint Filter(int unit)
    {
        uint threshold = conf[unit, 0] & 0x3FF;
        return 0 == (conf[unit, 0] & FilterEnable) ? 0 : 2 < threshold ? threshold : 1 < ClockTicks ? 2u : 0;
    }

    /// <summary>When a level that began at a time has been there at enough clock edges.</summary>
    ulong Passes(int input, ulong at) => ((at + ClockTicks - 1) / ClockTicks + Filter(input / UnitInputs) - 1) * ClockTicks + 1;

    protected override void Clear()
    {
        foreach (Array state in new Array[] { conf, count, status, unfiltered }) Array.Clear(state);
        other.ModuleReset();
        interruptRaw = interruptEnable = control = 0;
    }

    public override ulong InterruptSources => 0 != (interruptRaw & interruptEnable) ? 1ul : 0ul;

    public override uint Read(uint offset) => offset switch
    {
        < 12 * Units => conf[offset / 12, offset % 12 / 4],
        < 16 * Units => (ushort)count[(offset - 12 * Units) / 4],
        16 * Units => interruptRaw,
        16 * Units + 4 => interruptRaw & interruptEnable,
        16 * Units + 8 => interruptEnable,
        >= 16 * Units + 0x10 and < 20 * Units + 0x10 => status[(offset - 16 * Units - 0x10) / 4],
        20 * Units + 0x10 => control,
        0xFC => 0x1807_2600,
        _ => other.Read(offset),
    };

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case < 12 * Units: conf[offset / 12, offset % 12 / 4] = value; break;
            case 16 * Units + 8: interruptEnable = value; break;
            case 16 * Units + 0xC: interruptRaw &= ~value; break;
            case 20 * Units + 0x10:
                // PCNT_CTRL: CNT_RST_Un (bit 2n) clears and holds the count; CNT_PAUSE_Un (bit 2n + 1) pauses it.
                control = value;
                for (int u = 0; Units > u; ++u)
                    if (0 != (value & (1u << (2 * u)))) count[u] = 0;
                break;
            default: other.Write(offset, value); break;
        }
        return WriteEffect.None;
    }

    /// <summary>An input pin changed level: each input whose signal comes from that pin takes the edge, through its unit's filter.
    /// </summary>
    public void Edge(Gpio gpio, int pin)
    {
        ulong at = now - Math.Min(now, (ulong)Math.Round(gpio.EdgeAge * ApbHz));
        PassFiltered(gpio, at);
        for (int input = 0; unfiltered.Length > input; ++input)
        {
            if (gpio.Signal(FirstSignal + input) is not var (inputPin, level) || pin != inputPin) continue;
            if (0 == Filter(input / UnitInputs)) Pass(gpio, input, level);
            // A level that has not lasted long enough when it changes back was a glitch.
            else unfiltered[input] = null == unfiltered[input] ? (at, level) : null;
        }
    }

    /// <summary>Passes the edges whose levels have lasted long enough, once the edges of the time counted have come.</summary>
    public void PassFiltered(Gpio gpio) => PassFiltered(gpio, now);

    void PassFiltered(Gpio gpio, ulong by)
    {
        while (true)
        {
            int first = -1;
            ulong passes = by;
            for (int input = 0; unfiltered.Length > input; ++input)
            {
                if (unfiltered[input] is not var (at, _)) continue;
                ulong own = Passes(input, at);
                if (0 > first ? own <= passes : own < passes) (first, passes) = (input, own);
            }
            if (0 > first) return;
            bool level = unfiltered[first]!.Value.Level;
            unfiltered[first] = null;
            Pass(gpio, first, level);
        }
    }

    // The level that a control signal has behind its filter.
    bool ControlLevel(Gpio gpio, int input) =>
        unfiltered[input] is var (_, coming) ? !coming : gpio.Signal(FirstSignal + input) is not var (_, level) || level;

    void Pass(Gpio gpio, int input, bool level)
    {
        int u = input / UnitInputs, channel = input % UnitInputs;
        if (2 <= channel || 0 != (control & (3u << (2 * u)))) return;
        int shift = 16 + 8 * channel;
        // POS_MODE and NEG_MODE: 1 counts up, 2 down.
        uint conf0 = conf[u, 0], mode = level ? (conf0 >> (shift + 2)) & 3 : (conf0 >> shift) & 3;
        int delta = 1 == mode ? 1 : 2 == mode ? -1 : 0;
        if (0 == delta) return;
        // HCTRL_MODE and LCTRL_MODE: 1 reverses the direction, 2 holds the count.
        uint controlMode = ControlLevel(gpio, input + 2) ? (conf0 >> (shift + 4)) & 3 : (conf0 >> (shift + 6)) & 3;
        if (1 == controlMode) delta = -delta;
        else if (2 == controlMode) return;
        Count(u, delta);
    }

    void Count(int u, int delta)
    {
        uint conf0 = conf[u, 0], conf1 = conf[u, 1], conf2 = conf[u, 2];
        int old = count[u], value = old + delta;
        // Status: zero (bit 6, with bit 0 for a count that came from below), high limit (bit 5), low limit (bit 4),
        // threshold 0 (bit 3), threshold 1 (bit 2).
        uint events = 0 == value && 0 != old && 0 != (conf0 & (1u << 11)) ? 1u << 6 | (0 > old ? 1u : 0) : 0;
        if (0 != (conf0 & (1u << 12)) && value >= (short)(conf2 & 0xFFFF)) { events |= 1u << 5; value = 0; }
        if (0 != (conf0 & (1u << 13)) && value <= (short)(conf2 >> 16)) { events |= 1u << 4; value = 0; }
        if (0 != (conf0 & (1u << 14)) && value == (short)(conf1 & 0xFFFF)) events |= 1u << 3;
        if (0 != (conf0 & (1u << 15)) && value == (short)(conf1 >> 16)) events |= 1u << 2;
        count[u] = (short)value;
        if (0 == events) return;
        status[u] = events;
        interruptRaw |= 1u << u;
    }
}
