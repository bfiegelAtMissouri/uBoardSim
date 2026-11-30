// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp-periph/src/ledc.rs), Copyright (c) 2026 Joakim Eriksson, Alice, and Mattia Fiumara, MIT
// License.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The LED PWM controller: 4 timers and 8 channels. A timer counts at its source clock (APB 80 MHz, RC fast 17.5 MHz,
/// or XTAL 40 MHz, chosen in LEDC_CONF) divided by its 10.8 fixed-point divider, over 2^resolution counts; a channel
/// compares the count with its duty (which has 4 fraction bits). A new duty takes effect at the next timer overflow,
/// or steps there by a hardware fade. <see cref="Output"/> gives the frequency and duty cycle of the wave on a pin,
/// which is what a part on the pin (an LED, a servo, a speaker) responds to; single edges are not produced.
/// </summary>
public sealed class Ledc : IEspDevice
{
    const int Channels = 8, Timers = 4;
    const ulong ApbHz = 80_000_000;
    const ulong TickUnit = ApbHz / 256;
    /// <summary>GPIO matrix output signal of channel 0 (ESP-IDF soc/gpio_sig_map.h: LEDC_LS_SIG_OUT0_IDX).</summary>
    public const uint Signal0 = 73;

    struct Fade
    {
        public bool Loaded;
        public int Steps, Count;
    }

    readonly RegRam registers = new();
    readonly uint[] duty = new uint[Channels];
    readonly bool[] pending = new bool[Channels];
    readonly Fade[] fade = new Fade[Channels];
    readonly ulong[] phase = new ulong[Timers];
    readonly uint[] timerParameters = new uint[Timers];
    int fading, active;
    uint interruptRaw, interruptEnable;

    ulong SourceHz => (registers.Read(0xD0) & 3) switch { 1 => ApbHz, 2 => 17_500_000, 3 => 40_000_000, _ => 0 };

    /// <summary>The counts per period and the divider (in 1/256 units) of timer <paramref name="n"/>, or null if its
    /// settings are not valid.</summary>
    (ulong Period, ulong Divider)? TimerSettings(int n)
    {
        uint conf = timerParameters[n];
        uint resolution = conf & 0xF;
        uint divider = (conf >> 4) & 0x3FFFF;
        if (0 == resolution || 14 < resolution || 256 > divider) return null;
        return (1ul << (int)resolution, divider);
    }

    /// <summary>Timer <paramref name="n"/>'s settings while it runs (neither paused nor held in reset).</summary>
    (ulong Period, ulong Divider)? RunningTimer(int n) =>
        0 != (registers.Read(0xA0 + (uint)n * 8) & (3u << 22)) ? null : TimerSettings(n);

    (ulong Period, ulong Divider)? ChannelTimer(int channel)
    {
        if (Channels <= channel) return null;
        uint conf = registers.Read((uint)channel * 0x14);
        // SIG_OUT_EN (bit 2).
        return 0 == (conf & 4) ? null : RunningTimer((int)(conf & 3));
    }

    /// <summary>
    /// The wave on <paramref name="pin"/>: its frequency in hertz and its duty cycle from 0 to 65535 (inverted if the
    /// GPIO matrix inverts the signal), or null if the pin is not an enabled output of a running LEDC channel.
    /// </summary>
    public (double Hz, int Duty)? Output(Gpio gpio, int pin)
    {
        if (Gpio.Pins <= pin || 0 == (gpio.Enable & (1ul << pin))) return null;
        uint select = gpio.FunctionOutSelect[pin];
        int channel = (int)(select & 0x1FF) - (int)Signal0;
        if (0 > channel || ChannelTimer(channel) is not var (period, divider)) return null;
        ulong hz = SourceHz;
        if (0 == hz) return null;
        ulong full = period * 16;
        ulong high = Math.Min(duty[channel], full);
        int cycle = (int)((high * 65535 + full / 2) / full);
        // OUT_INV_SEL (bit 9).
        if (0 != (select & (1u << 9))) cycle = 65535 - cycle;
        return (hz * 256.0 / divider / period, cycle);
    }

    public ulong InterruptSources => 0 != (interruptRaw & interruptEnable) ? 1ul : 0ul;

    public ClockDomain? Clock => ClockDomain.Apb;

    public void Tick(ulong ticks)
    {
        if (0 == active) return;
        ulong hz = SourceHz;
        if (0 == hz) return;
        for (int n = 0; Timers > n; ++n)
        {
            if (0 == (active & (1 << n)) || RunningTimer(n) is not var (period, divider)) continue;
            ulong modulus = TickUnit * divider * period;
            UInt128 total = (UInt128)phase[n] + (UInt128)ticks * hz;
            if (total < modulus)
            {
                phase[n] = (ulong)total;
                continue;
            }
            phase[n] = (ulong)(total % modulus);
            Wrap(n, (ulong)UInt128.Min(total / modulus, ulong.MaxValue));
        }
    }

    public ulong? NextDeadline
    {
        get
        {
            if (0 == fading) return null;
            ulong hz = SourceHz;
            if (0 == hz) return null;
            ulong? best = null;
            for (int n = 0; Timers > n; ++n)
            {
                bool waiting = false;
                for (int channel = 0; Channels > channel; ++channel)
                    waiting |= 0 != (fading & (1 << channel)) && 0 != (interruptEnable & (1u << (4 + channel)))
                        && n == (int)(registers.Read((uint)channel * 0x14) & 3);
                if (!waiting || RunningTimer(n) is not var (period, divider)) continue;
                ulong left = Math.Max(1, TickUnit * divider * period - phase[n]);
                ulong ticks = (left + hz - 1) / hz;
                if (null == best || ticks < best) best = ticks;
            }
            return best;
        }
    }

    // A timer overflowed (wraps times): its overflow interrupt, the duties waiting for it, and the fades it steps.
    void Wrap(int n, ulong wraps)
    {
        interruptRaw |= 1u << n;
        for (int channel = 0; Channels > channel; ++channel)
        {
            uint at = (uint)channel * 0x14;
            if (!pending[channel] || n != (int)(registers.Read(at) & 3)) continue;
            duty[channel] = registers.Read(at + 8);
            pending[channel] = false;
            registers.Write(at + 12, registers.Read(at + 12) & ~(1u << 31));
            interruptRaw |= 1u << (4 + channel);
        }
        if (0 != fading) StepFades(n, wraps);
    }

    // LEDC_CHn_CONF1: DUTY_START (bit 31), DUTY_INC (bit 30), DUTY_NUM (bits 20 to 29), DUTY_CYCLE (bits 10 to 19),
    // DUTY_SCALE (bits 0 to 9).
    void StepFades(int n, ulong wraps)
    {
        for (int channel = 0; Channels > channel; ++channel)
        {
            uint at = (uint)channel * 0x14;
            if (0 == (fading & (1 << channel)) || n != (int)(registers.Read(at) & 3)) continue;
            var f = fade[channel];
            ulong w = wraps;
            uint conf1 = registers.Read(at + 12);
            bool increase = 0 != (conf1 & (1u << 30));
            ulong cycle = Math.Max(1, (conf1 >> 10) & 0x3FF);
            ulong scale = conf1 & 0x3FF;
            if (!f.Loaded)
            {
                f.Loaded = true;
                duty[channel] = registers.Read(at + 8);
                f.Steps = (int)((conf1 >> 20) & 0x3FF);
                w = 0 < w ? w - 1 : 0;
            }
            while (true)
            {
                if (0 == f.Steps)
                {
                    fading &= ~(1 << channel);
                    interruptRaw |= 1u << (4 + channel);
                    registers.Write(at + 12, registers.Read(at + 12) & ~(1u << 31));
                    break;
                }
                if (0 == w) break;
                ulong due = Math.Min(((ulong)f.Count + w) / cycle, (ulong)f.Steps);
                if (0 == due)
                {
                    f.Count += (int)w;
                    break;
                }
                ulong delta = (scale << 4) * due;
                ulong current = duty[channel];
                duty[channel] = (uint)(increase ? Math.Min(current + delta, 0x7FFFF) : (current > delta ? current - delta : 0));
                w -= due * cycle - (ulong)f.Count;
                f.Count = 0;
                f.Steps -= (int)due;
            }
            fade[channel] = f;
        }
    }

    public uint Read(uint offset)
    {
        if (Channels * 0x14 > offset && 0x10 == offset % 0x14) return duty[offset / 0x14];
        if (0xA4 <= offset && 0xBC >= offset && 4 == offset % 8)
        {
            int n = (int)((offset - 0xA4) / 8);
            return TimerSettings(n) is var (_, divider) ? (uint)(phase[n] / (TickUnit * divider)) : 0;
        }
        return offset switch
        {
            0xC0 => interruptRaw,
            0xC4 => interruptRaw & interruptEnable,
            0xC8 => interruptEnable,
            0xCC => 0,
            _ => registers.Read(offset),
        };
    }

    public WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0xC0 or 0xC4: break;
            case 0xC8: interruptEnable = value; break;
            case 0xCC: interruptRaw &= ~value; break;
            case < Channels * 0x14:
            {
                int channel = (int)(offset / 0x14);
                switch (offset % 0x14)
                {
                    case 0x10: break;
                    case 0x08: registers.Write(offset, value & 0x7FFFF); break;
                    case 0x04: registers.Write(offset, value & 0x3FFF); break;
                    case 0x00:
                        // PARA_UP (bit 4) loads a duty or fade when DUTY_START is set.
                        registers.Write(offset, value & ~(1u << 4));
                        if (0 != (value & (1u << 4)) && 0 != (registers.Read(offset + 12) & (1u << 31)))
                        {
                            bool plain = 0 == (registers.Read(offset + 12) & 0x3FF);
                            pending[channel] = plain;
                            fading = (fading & ~(1 << channel)) | (plain ? 0 : 1 << channel);
                            fade[channel] = default;
                        }
                        break;
                    default: registers.Write(offset, value); break;
                }
                break;
            }
            case >= 0xA0 and <= 0xB8 when 0 == offset % 8:
            {
                // LEDC_TIMERn_CONF: PAUSE (bit 22), RST (bit 23), PARA_UP (bit 25).
                int n = (int)((offset - 0xA0) / 8);
                registers.Write(offset, value & ~(1u << 25));
                if (0 != (value & (1u << 25))) timerParameters[n] = value;
                if (0 != (value & (1u << 23))) phase[n] = 0;
                active = (active & ~(1 << n)) | (null != RunningTimer(n) ? 1 << n : 0);
                break;
            }
            default: registers.Write(offset, value); break;
        }
        return WriteEffect.None;
    }
}
