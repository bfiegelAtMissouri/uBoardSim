// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp-periph/src/ledc.rs), Copyright (c) 2026 Joakim Eriksson, Alice, and Mattia Fiumara, MIT
// License.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// Where a chip's LED PWM controller keeps its registers (ESP-IDF components/soc/&lt;chip&gt;/register/soc/ledc_reg.h
/// and ledc_struct.h): the number of channels, the GPIO matrix output signal of channel 0 (LEDC_LS_SIG_OUT0_IDX), the
/// width of a timer's DUTY_RES field (its CLK_DIV, PAUSE, RST, and PARA_UP bits follow it, 18, 19, and 21 bits up),
/// the largest resolution, the widths of a channel's DUTY and HPOINT fields, the offset of LEDC_CONF, and whether fades
/// come from the gamma RAM (the ESP32-C6) or from LEDC_CHn_CONF1 (the ESP32-S3 and ESP32-C3).
/// </summary>
public sealed record LedcLayout(int Channels, uint Signal0, int ResolutionBits, int MaxResolution, int DutyBits,
    int HpointBits, uint ConfOffset, bool GammaRam, bool RefTick = false)
{
    /// <summary>The ESP32-S2's controller: the S3's registers, with each timer's TICK_SEL (bit 24) choosing the 1 MHz
    /// REF_TICK (ESP-IDF soc/esp32s2/register/soc/ledc_reg.h).</summary>
    public static readonly LedcLayout Esp32S2 = new(8, 79, 4, 14, 19, 14, 0xD0, false, true);

    /// <summary>The ESP32-S3's controller: 8 channels.</summary>
    public static readonly LedcLayout Esp32S3 = new(8, 73, 4, 14, 19, 14, 0xD0, false);

    /// <summary>The ESP32-C3's controller (TRM chapter 32): the S3's registers with 6 channels.</summary>
    public static readonly LedcLayout Esp32C3 = new(6, 45, 4, 14, 19, 14, 0xD0, false);

    /// <summary>The ESP32-C6's controller (TRM chapter 35): 6 channels, 20-bit resolution, gamma RAM fades, and
    /// LEDC_CONF at 0x1F0.</summary>
    public static readonly LedcLayout Esp32C6 = new(6, 0, 5, 20, 25, 20, 0x1F0, true);
}

/// <summary>
/// The LED PWM controller: 4 timers and up to 8 channels (<see cref="LedcLayout"/>). A timer counts at its source
/// clock (APB 80 MHz, RC fast 17.5 MHz, or XTAL 40 MHz, chosen in LEDC_CONF, or on the ESP32-C6 in the PCR's
/// LEDC_SCLK_SEL, which <see cref="SourceSelect"/> reads) divided by its 10.8 fixed-point divider, over 2^resolution
/// counts; a channel compares the count with its duty (which has 4 fraction bits). A new duty takes effect at the next
/// timer overflow, or steps there by a hardware fade; on the ESP32-C6 a fade runs through the ranges the channel's
/// gamma RAM holds (LEDC_CHn_GAMMA_WR and WR_ADDR write an entry; GAMMA_CONF ENTRY_NUM counts them). <see cref="Output"/>
/// gives the frequency and duty cycle of the wave on a pin, which is what a part on the pin (an LED, a servo, a
/// speaker) responds to; Ledc.Lines.cs gives the single edges while something follows them. The model counts in ticks of the APB clock (<see cref="TickHz"/>), an 80 MHz clock on the ESP32-C6.
/// </summary>
public sealed partial class Ledc : EspDevice
{
    const int Timers = 4, GammaEntries = 16;
    const ulong ApbHz = 80_000_000;
    const ulong TickUnit = ApbHz / 256;
    /// <summary>GPIO matrix output signal of channel 0 on the ESP32-S3 (ESP-IDF soc/gpio_sig_map.h:
    /// LEDC_LS_SIG_OUT0_IDX).</summary>
    public const uint Signal0 = 73;

    /// <param name="layout">The chip's register layout; null for the ESP32-S3's.</param>
    public Ledc(LedcLayout? layout = null)
    {
        Layout = layout ?? LedcLayout.Esp32S3;
        channels = Layout.Channels;
        duty = new uint[channels];
        pending = new bool[channels];
        fade = new Fade[channels];
        gamma = new uint[channels, GammaEntries];
    }

    /// <summary>The chip's register layout.</summary>
    public LedcLayout Layout { get; }

    /// <summary>The source clock selection (1 the 80 MHz clock, 2 RC fast, 3 XTAL) when the chip keeps it outside
    /// LEDC_CONF, as the ESP32-C6 does in PCR_LEDC_SCLK_CONF; null to read LEDC_CONF.</summary>
    public Func<uint>? SourceSelect { get; set; }

    readonly int channels;
    readonly uint[,] gamma;

    protected override void Clear()
    {
        registers.ModuleReset();
        foreach (Array state in new Array[] { gamma, duty, pending, fade, phase, timerParameters }) Array.Clear(state);
        fading = active = 0;
        interruptRaw = interruptEnable = 0;
        // The lines go low.
        for (int channel = 0; channels > channel; ++channel) LineChanged?.Invoke(channel, 0);
    }

    struct Fade
    {
        public bool Loaded;
        public int Steps, Count, Range;
    }

    readonly RegRam registers = new();
    readonly uint[] duty;
    readonly bool[] pending;
    readonly Fade[] fade;
    readonly ulong[] phase = new ulong[Timers];
    readonly uint[] timerParameters = new uint[Timers];
    int fading, active;
    uint interruptRaw, interruptEnable;

    ulong SourceHz => (SourceSelect?.Invoke() ?? registers.Read(Layout.ConfOffset) & 3) switch
    {
        1 => TickHz(),
        2 => 17_500_000,
        3 => 40_000_000,
        _ => 0,
    };

    /// <summary>The timers count the fast RC oscillator, which can go on in light sleep.</summary>
    public bool CountsRcFast => 2 == (SourceSelect?.Invoke() ?? registers.Read(Layout.ConfOffset) & 3);

    /// <summary>The clock timer <paramref name="n"/> counts: REF_TICK where the layout has TICK_SEL and the timer
    /// sets it, the source clock otherwise.</summary>
    ulong TimerHz(int n) =>
        Layout.RefTick && 0 != (registers.Read(0xA0 + (uint)n * 8) & (1u << 24)) ? 1_000_000 : SourceHz;

    /// <summary>The clock whose ticks the model counts: 80 MHz, or what the APB clock runs at.</summary>
    public Func<ulong> TickHz { get; set; } = () => ApbHz;

    /// <summary>How far a tick takes the phase of timer <paramref name="n"/>.</summary>
    ulong PhasePerTick(int n) => TimerHz(n) is var hz && TickHz() is var tick && ApbHz == tick ? hz : hz * ApbHz / tick;

    int ChannelTimerIndex(int channel) => (int)(registers.Read((uint)channel * 0x14) & 3);

    uint DutyMask => (1u << Layout.DutyBits) - 1;

    /// <summary>A timer's PAUSE bit; RST is the next, and PARA_UP two above that.</summary>
    int PauseBit => Layout.ResolutionBits + 18;

    /// <summary>
    /// The fade parameters of channel <paramref name="channel"/> in LEDC_CHn_CONF1's layout (DUTY_SCALE in bits 0 to 9,
    /// DUTY_CYCLE 10 to 19, DUTY_NUM 20 to 29, DUTY_INC bit 30): the register itself, or on a chip with gamma RAM the
    /// entry of range <paramref name="range"/> (GAMMA_DUTY_INC bit 0, DUTY_CYCLE 1 to 10, SCALE 11 to 20, DUTY_NUM 21
    /// to 30).
    /// </summary>
    uint FadeParameters(int channel, int range)
    {
        if (!Layout.GammaRam) return registers.Read((uint)channel * 0x14 + 12);
        uint entry = gamma[channel, Math.Clamp(range, 0, GammaEntries - 1)];
        return ((entry >> 11) & 0x3FF) | ((entry >> 1) & 0x3FF) << 10 | ((entry >> 21) & 0x3FF) << 20 | (entry & 1) << 30;
    }

    /// <summary>The number of fade ranges of channel <paramref name="channel"/> (GAMMA_CONF ENTRY_NUM; 1 without gamma
    /// RAM).</summary>
    int FadeRanges(int channel) => Layout.GammaRam ? (int)(registers.Read(0x180 + (uint)channel * 4) & 0x1F) : 1;

    /// <summary>The counts per period and the divider (in 1/256 units) of timer <paramref name="n"/>, or null if its
    /// settings are not valid.</summary>
    (ulong Period, ulong Divider)? TimerSettings(int n)
    {
        uint conf = timerParameters[n];
        uint resolution = conf & ((1u << Layout.ResolutionBits) - 1);
        uint divider = (conf >> Layout.ResolutionBits) & 0x3FFFF;
        if (0 == resolution || Layout.MaxResolution < resolution || 256 > divider) return null;
        return (1ul << (int)resolution, divider);
    }

    /// <summary>Timer <paramref name="n"/>'s settings while it runs (neither paused nor held in reset).</summary>
    (ulong Period, ulong Divider)? RunningTimer(int n) =>
        0 != (registers.Read(0xA0 + (uint)n * 8) & (3u << PauseBit)) ? null : TimerSettings(n);

    (ulong Period, ulong Divider)? ChannelTimer(int channel)
    {
        if (channels <= channel) return null;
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
        int channel = (int)gpio.OutputSignal(pin) - (int)Layout.Signal0;
        if (0 > channel || ChannelTimer(channel) is not var (period, divider)) return null;
        ulong hz = TimerHz(ChannelTimerIndex(channel));
        if (0 == hz) return null;
        ulong full = period * 16;
        ulong high = Math.Min(duty[channel], full);
        int cycle = (int)((high * 65535 + full / 2) / full);
        if (gpio.OutputInverted(pin)) cycle = 65535 - cycle;
        return (hz * 256.0 / divider / period, cycle);
    }

    /// <summary>The level of channel <paramref name="channel"/>'s output signal now: high while its timer's count is
    /// below the duty, from the timer's own phase (HPOINT taken as 0); with SIG_OUT_EN clear, IDLE_LV (bit 3).
    /// </summary>
    public bool ChannelLevel(int channel)
    {
        if (channels <= channel) return false;
        uint conf = registers.Read((uint)channel * 0x14);
        if (ChannelTimer(channel) is not var (period, divider)) return 0 != (conf & 8);
        ulong count = phase[ChannelTimerIndex(channel)] / (TickUnit * divider);
        return count * 16 < Math.Min(duty[channel], period * 16);
    }

    public override ulong InterruptSources => 0 != (interruptRaw & interruptEnable) ? 1ul : 0ul;

    public override ClockDomain? Clock => ClockDomain.Apb;

    public override void Tick(ulong ticks)
    {
        if (0 == active) return;
        uint watched = Watched?.Invoke() ?? 0;
        for (int n = 0; Timers > n; ++n)
        {
            ulong hz = PhasePerTick(n);
            if (0 == hz || 0 == (active & (1 << n)) || RunningTimer(n) is not var (period, divider)) continue;
            uint followed = 0 == watched ? 0 : ChannelsOf(n, watched);
            if (0 != followed)
            {
                TickLines(n, followed, (UInt128)ticks * hz, hz, TickUnit * divider, period);
                continue;
            }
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

    public override ulong? NextDeadline
    {
        get
        {
            ulong? best = NextLineEdge;
            const uint Overflows = (1u << Timers) - 1;
            if (0 == fading && 0 == (interruptEnable & ~interruptRaw & Overflows) && 0 > Array.IndexOf(pending, true)) return best;
            for (int n = 0; Timers > n; ++n)
            {
                ulong hz = PhasePerTick(n);
                if (0 == hz) continue;
                // An overflow gives an interrupt, starts the duty that a channel waits for, or steps a fade to its end.
                bool waiting = 0 != (interruptEnable & ~interruptRaw & (1u << n));
                for (int channel = 0; channels > channel; ++channel)
                    waiting |= (pending[channel] || (0 != (fading & (1 << channel)) && 0 != (interruptEnable & (1u << (4 + channel)))))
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
        for (int channel = 0; channels > channel; ++channel)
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
        for (int channel = 0; channels > channel; ++channel)
        {
            uint at = (uint)channel * 0x14;
            if (0 == (fading & (1 << channel)) || n != (int)(registers.Read(at) & 3)) continue;
            var f = fade[channel];
            ulong w = wraps;
            uint conf1 = FadeParameters(channel, f.Range);
            if (!f.Loaded)
            {
                f.Loaded = true;
                duty[channel] = registers.Read(at + 8);
                f.Steps = (int)((conf1 >> 20) & 0x3FF);
                w = 0 < w ? w - 1 : 0;
            }
            while (true)
            {
                bool increase = 0 != (conf1 & (1u << 30));
                ulong cycle = Math.Max(1, (conf1 >> 10) & 0x3FF);
                ulong scale = conf1 & 0x3FF;
                if (0 == f.Steps && FadeRanges(channel) > f.Range + 1)
                {
                    // The next range of the gamma RAM.
                    conf1 = FadeParameters(channel, ++f.Range);
                    f.Steps = (int)((conf1 >> 20) & 0x3FF);
                    f.Count = 0;
                    continue;
                }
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
                duty[channel] = (uint)(increase ? Math.Min(current + delta, DutyMask) : (current > delta ? current - delta : 0));
                w -= due * cycle - (ulong)f.Count;
                f.Count = 0;
                f.Steps -= (int)due;
            }
            fade[channel] = f;
        }
    }

    public override uint Read(uint offset)
    {
        if (channels * 0x14 > offset && 0x10 == offset % 0x14) return duty[offset / 0x14];
        if (Layout.GammaRam && 0x100 <= offset && 0x100 + channels * 0x10 > offset && 0xC == offset % 0x10)
        {
            // LEDC_CHn_GAMMA_RD_DATA: the entry GAMMA_RD_ADDR selects.
            int channel = (int)((offset - 0x100) / 0x10);
            return gamma[channel, registers.Read(offset - 4) & 0xF];
        }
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

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0xC0 or 0xC4: break;
            case 0xC8: interruptEnable = value; break;
            case 0xCC: interruptRaw &= ~value; break;
            case var _ when channels * 0x14 > offset:
            {
                int channel = (int)(offset / 0x14);
                switch (offset % 0x14)
                {
                    case 0x10: break;
                    case 0x08: registers.Write(offset, value & DutyMask); break;
                    case 0x04: registers.Write(offset, value & ((1u << Layout.HpointBits) - 1)); break;
                    case 0x00:
                        // PARA_UP (bit 4) loads a duty or fade when DUTY_START is set.
                        registers.Write(offset, value & ~(1u << 4));
                        if (0 != (value & (1u << 4)) && 0 != (registers.Read(offset + 12) & (1u << 31)))
                        {
                            bool plain = 0 == (FadeParameters(channel, 0) & 0x3FF) && 2 > FadeRanges(channel);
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
                // LEDC_TIMERn_CONF: PAUSE, RST, and PARA_UP (bits 22, 23, and 25 on the S3).
                int n = (int)((offset - 0xA0) / 8);
                uint update = 1u << (PauseBit + 3);
                registers.Write(offset, value & ~update);
                if (0 != (value & update)) timerParameters[n] = value;
                if (0 != (value & (1u << (PauseBit + 1)))) phase[n] = 0;
                active = (active & ~(1 << n)) | (null != RunningTimer(n) ? 1 << n : 0);
                break;
            }
            case >= 0x100 and < 0x160 when Layout.GammaRam && 4 == offset % 0x10:
            {
                // LEDC_CHn_GAMMA_WR_ADDR: GAMMA_WR's value goes to the entry it names.
                int channel = (int)((offset - 0x100) / 0x10);
                registers.Write(offset, value & 0xF);
                if (channels > channel) gamma[channel, value & 0xF] = registers.Read(offset - 4) & 0x7FFF_FFFF;
                break;
            }
            default: registers.Write(offset, value); break;
        }
        if (0 != (Watched?.Invoke() ?? 0)) ReportLines(Watched!(), 0);
        return WriteEffect.None;
    }
}
