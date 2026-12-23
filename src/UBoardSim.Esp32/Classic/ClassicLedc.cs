// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Register layout from ESP-IDF v4.4.7 components/soc/esp32/include/soc/ledc_reg.h.

using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Esp32.Classic;

/// <summary>
/// The classic ESP32's LED PWM controller (0x3FF59000), modeled by its outputs rather than its waveform: eight
/// high-speed channels at 0x14 * n and eight low-speed channels at 0xA0 + 0x14 * n, each with CONF0 (timer select in
/// bits 0 and 1, SIG_OUT_EN bit 2, IDLE_LV bit 3, the low-speed PARA_UP bit 4), HPOINT, DUTY (duty in 1/16 counts),
/// CONF1 (DUTY_START bit 31), and DUTY_R; four high-speed timers at 0x140 + 8 * n and four low-speed timers at
/// 0x160 + 8 * n, each with a CONF register holding the duty resolution (bits 0 to 4), the divider in 10.8 fixed
/// point (bits 5 to 22), and TICK_SEL (bit 25: the 80 MHz APB clock, else the 1 MHz REF_TICK). A channel takes the
/// duty written to DUTY at once when DUTY_START or PARA_UP is written, and the bit clears. Fades are not modeled.
/// </summary>
public sealed class ClassicLedc : EspDevice
{
    /// <summary>The GPIO matrix output signals of the high-speed channel 0 and the low-speed channel 0.</summary>
    public const int HighSpeedSignal0 = 71, LowSpeedSignal0 = 79;

    /// <summary>The reset values of ESP-IDF's ledc_reg.h: each channel's CONF1 with DUTY_INC set, each timer's CONF with its
    /// RST bit set, and DATE.</summary>
    static readonly (uint, uint)[] LedcResetValues =
    [
        .. Enumerable.Range(0, 16).Select(channel => (0x14 * (uint)channel + 0xC, 1u << 30)),
        .. Enumerable.Range(0, 8).Select(timer => (0x140 + 8 * (uint)timer, 1u << 24)),
        (0x1FC, 0x1603_1700),
    ];

    readonly RegRam ram = new() { ResetValues = LedcResetValues };

    public ClassicLedc() => ram.ModuleReset();

    protected override void Clear()
    {
        ram.ModuleReset();
        Written?.Invoke();
    }

    /// <summary>A channel's output: its PWM frequency in hertz and the fraction of each period it is high, or its idle
    /// level as a duty of 0 or 1 when its output is off.</summary>
    public readonly record struct Output(double Hz, double Duty);

    static uint ChannelBase(bool lowSpeed, int channel) => (lowSpeed ? 0xA0u : 0) + 0x14u * (uint)channel;

    /// <summary>The output of the channel whose GPIO matrix signal is <paramref name="signal"/>, or null if the signal
    /// is not a LEDC channel.</summary>
    public Output? SignalOutput(int signal)
    {
        if (HighSpeedSignal0 > signal || LowSpeedSignal0 + 8 <= signal) return null;
        bool lowSpeed = LowSpeedSignal0 <= signal;
        return ChannelOutput(lowSpeed, signal - (lowSpeed ? LowSpeedSignal0 : HighSpeedSignal0));
    }

    /// <summary>The level of output signal <paramref name="signal"/> at <paramref name="seconds"/>, with each period
    /// starting at a whole multiple of the period from time 0 (HPOINT and the timer's own start are not modeled).
    /// </summary>
    public bool SignalLevel(int signal, double seconds)
    {
        if (SignalOutput(signal) is not Output output || 0 >= output.Duty) return false;
        if (1 <= output.Duty || 0 >= output.Hz) return 1 <= output.Duty;
        double phase = seconds * output.Hz;
        return phase - Math.Floor(phase) < output.Duty;
    }

    public Output ChannelOutput(bool lowSpeed, int channel)
    {
        uint channelBase = ChannelBase(lowSpeed, channel);
        uint conf0 = ram.Read(channelBase);
        uint timer = ram.Read((lowSpeed ? 0x160u : 0x140u) + 8 * (conf0 & 3));
        int bits = (int)(timer & 0x1F);
        double divider = ((timer >> 5) & 0x3FFFF) / 256.0;
        double clock = 0 != (timer & (1u << 25)) ? 80e6 : 1e6;
        double hz = 0 < divider ? clock / divider / (1L << bits) : 0;
        if (0 == (conf0 & (1u << 2))) return new(hz, 0 != (conf0 & (1u << 3)) ? 1 : 0);
        double duty = (ram.Read(channelBase + 0x10) & 0x1FFFFFF) / 16.0 / (1L << bits);
        return new(hz, Math.Clamp(duty, 0, 1));
    }

    /// <summary>Called after each register write, when a channel's output may have changed.</summary>
    public Action? Written;

    public override uint Read(uint offset) => ram.Read(offset);

    public override WriteEffect Write(uint offset, uint value)
    {
        Apply(offset, value);
        Written?.Invoke();
        return WriteEffect.None;
    }

    void Apply(uint offset, uint value)
    {
        ram.Set(offset, value);
        if (0x140 <= offset) return;
        bool lowSpeed = 0xA0 <= offset;
        uint relative = offset - (lowSpeed ? 0xA0u : 0);
        uint channelBase = offset - relative % 0x14;
        bool update = (0xC == relative % 0x14 && 0 != (value & (1u << 31)))
            || (lowSpeed && 0 == relative % 0x14 && 0 != (value & (1u << 4)));
        if (update)
        {
            // DUTY holds the duty in 1/16 counts in bits 0 to 24; DUTY_R reports the duty in effect.
            ram.Set(channelBase + 0x10, ram.Read(channelBase + 0x8) & 0x1FFFFFF);
            // DUTY_START and PARA_UP clear once the channel takes the duty, which here is at once; FluidNC waits for
            // DUTY_START to clear before setting it again.
            ram.Set(offset, value & ~(0 == relative % 0x14 ? 1u << 4 : 1u << 31));
        }
    }
}
