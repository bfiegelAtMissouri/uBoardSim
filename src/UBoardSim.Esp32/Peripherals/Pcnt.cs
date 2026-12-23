// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp-periph/src/pcnt.rs), Copyright (c) 2026 Joakim Eriksson, Alice, and Mattia Fiumara, MIT
// License.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The pulse counter: 4 units of 16-bit counters, each with 2 channels that count the edges of a pulse signal, up or
/// down as their modes say, the direction changed or the count held by the level of a control signal. The signals
/// come through the GPIO matrix (PCNT_SIG_CH0_IN0 is signal 33, PCNT_CTRL_CH0_IN0 35, 4 per unit). The high and low
/// limits reset the count; the limits, the thresholds, and zero raise the unit's interrupt with its status. The glitch
/// filter is not modeled.
/// </summary>
public sealed class Pcnt : EspDevice
{
    const int Units = 4;

    /// <summary>PCNT_SIG_CH0_IN0_IDX: each unit has two pulse inputs and then two control inputs.</summary>
    public const int Signal0 = 33;

    readonly uint[,] conf = new uint[Units, 3];
    readonly short[] count = new short[Units];
    readonly uint[] status = new uint[Units];
    readonly RegRam other = new();
    uint interruptRaw, interruptEnable, control;

    protected override void Clear()
    {
        foreach (Array state in new Array[] { conf, count, status }) Array.Clear(state);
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
        0xFC => 0x1912_0400,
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

    /// <summary>An input pin changed level: each channel whose pulse signal comes from that pin counts the edge.
    /// </summary>
    public void Edge(Gpio gpio, int pin, bool level)
    {
        for (int u = 0; Units > u; ++u)
        {
            if (0 != (control & (3u << (2 * u)))) continue;
            uint conf0 = conf[u, 0];
            for (int channel = 0; 2 > channel; ++channel)
            {
                if (gpio.Signal(Signal0 + 4 * u + channel) is not var (pulsePin, _) || pin != pulsePin) continue;
                int shift = 16 + 8 * channel;
                // POS_MODE and NEG_MODE: 1 counts up, 2 down.
                uint mode = level ? (conf0 >> (shift + 2)) & 3 : (conf0 >> shift) & 3;
                int delta = 1 == mode ? 1 : 2 == mode ? -1 : 0;
                if (0 == delta) continue;
                bool controlLevel = gpio.Signal(Signal0 + 2 + 4 * u + channel) is not var (_, high) || high;
                // HCTRL_MODE and LCTRL_MODE: 1 reverses the direction, 2 holds the count.
                uint controlMode = controlLevel ? (conf0 >> (shift + 4)) & 3 : (conf0 >> (shift + 6)) & 3;
                if (1 == controlMode) delta = -delta;
                else if (2 == controlMode) continue;
                Count(u, delta);
            }
        }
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
