// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Register layout from ESP-IDF v4.4.7 components/soc/esp32/include/soc/ledc_reg.h; behavior from the ESP32 Technical
// Reference Manual, chapter 28.

using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Esp32.Classic;

/// <summary>
/// The classic ESP32's LED PWM controller (0x3FF59000): eight high-speed channels at 0x14 * n and eight low-speed channels
/// at 0xA0 + 0x14 * n, each with CONF0 (timer select in bits 0 and 1, SIG_OUT_EN bit 2, IDLE_LV bit 3, the low-speed PARA_UP
/// bit 4), HPOINT, DUTY (in 1/16 counts), CONF1 (DUTY_START bit 31 and the fade), and DUTY_R (the duty in effect); four
/// high-speed timers at 0x140 + 8 * n and four low-speed timers at 0x160 + 8 * n, each with CONF (the duty resolution in bits
/// 0 to 4, the divider in 10.8 fixed point in bits 5 to 22, PAUSE bit 23, RST bit 24, TICK_SEL bit 25, and the low-speed
/// PARA_UP bit 26) and its count.
/// <para>A timer counts REF_TICK (1 MHz), or with TICK_SEL the APB clock, which for the low-speed timers is the 8 MHz RC clock
/// unless LEDC_CONF's APB_CLK_SEL is set. A high-speed timer takes a new resolution and divider at its next overflow, a
/// low-speed one when PARA_UP is written. A channel's output rises when the count reaches HPOINT and falls when it reaches
/// HPOINT plus the duty, so a pulse that would end past the period never falls. A new duty takes effect at the timer's next
/// overflow after DUTY_START (with PARA_UP on a low-speed channel), and then DUTY_NUM steps of DUTY_SCALE, one each DUTY_CYCLE
/// periods, make a fade, which ends in DUTY_CHNG_END. The duty's four fraction bits, which lengthen some of the pulses by one
/// count, count in <see cref="ChannelOutput"/>'s duty and not in the single pulses.</para>
/// </summary>
public sealed class ClassicLedc : EspDevice
{
    /// <summary>The GPIO matrix output signals of the high-speed channel 0 and the low-speed channel 0.</summary>
    public const int HighSpeedSignal0 = 71, LowSpeedSignal0 = 79;

    // The channels and timers in one numbering: the high-speed ones, then the low-speed ones.
    const int Channels = 16, Timers = 8, HighSpeedChannels = 8, HighSpeedTimers = 4;
    const uint ChannelSize = 0x14, TimerBase = 0x140, TimersEnd = 0x180, IntRaw = 0x180, IntStatus = 0x184, IntEnable = 0x188,
        IntClear = 0x18C, Conf = 0x190;
    // The registers of a channel.
    const uint Conf0 = 0x0, HighPoint = 0x4, Duty = 0x8, Conf1 = 0xC, DutyNow = 0x10;
    const uint OutputEnable = 1u << 2, IdleLevel = 1u << 3, ChannelUpdate = 1u << 4, DutyStart = 1u << 31, DutyIncrease = 1u << 30;
    const uint TimerPause = 1u << 23, TimerReset = 1u << 24, TickSelect = 1u << 25, TimerUpdate = 1u << 26;
    const uint TimerParameters = (1u << 23) - 1, DutyMask = 0x1FF_FFFF, HighPointMask = 0xF_FFFF;
    const int DutyEndInterrupt0 = 8;

    /// <summary>The reset values of ESP-IDF's ledc_reg.h: each channel's CONF1 with DUTY_INC set, each timer's CONF with its
    /// RST bit set, and DATE.</summary>
    static readonly (uint, uint)[] LedcResetValues =
    [
        .. Enumerable.Range(0, Channels).Select(channel => (ChannelSize * (uint)channel + Conf1, DutyIncrease)),
        .. Enumerable.Range(0, Timers).Select(timer => (TimerBase + 8 * (uint)timer, TimerReset)),
        (0x1FC, 0x1603_1700),
    ];

    sealed class Timer
    {
        /// <summary>The resolution and divider in effect, as CONF's bits 0 to 22.</summary>
        public uint Parameters;
        /// <summary>How far the timer is into its period: each APB tick adds the source clock's frequency, and a count takes
        /// the APB clock's frequency times the divider.</summary>
        public ulong Phase;

        public ulong Period => 1ul << (int)Math.Min(20, Parameters & 0x1F);
        /// <summary>The divider in 1/256.</summary>
        public ulong Divider => Parameters >> 5;
    }

    sealed class Channel
    {
        public uint HighPoint, Duty;
        /// <summary>DUTY_START waits for the timer's overflow.</summary>
        public bool Pending;
        /// <summary>The steps left of a fade, and the periods since the last one.</summary>
        public uint Steps, Periods;
        public bool Fading;
    }

    readonly RegRam ram = new() { ResetValues = LedcResetValues };
    readonly Timer[] timers = Enumerable.Range(0, Timers).Select(_ => new Timer()).ToArray();
    readonly Channel[] channels = Enumerable.Range(0, Channels).Select(_ => new Channel()).ToArray();
    uint interruptRaw, interruptEnable;

    /// <summary>The APB clock's frequency, whose ticks <see cref="Tick"/> counts.</summary>
    public Func<ulong> ApbHz { get; init; } = () => 80_000_000;

    /// <summary>REF_TICK's frequency.</summary>
    public Func<ulong> ReferenceTickHz { get; init; } = () => 1_000_000;

    const ulong FastRcHz = 8_000_000;

    public ClassicLedc() => ram.ModuleReset();

    protected override void Clear()
    {
        ram.ModuleReset();
        foreach (var timer in timers) (timer.Parameters, timer.Phase) = (0, 0);
        for (int n = 0; Channels > n; ++n) channels[n] = new Channel();
        interruptRaw = interruptEnable = 0;
        Written?.Invoke();
    }

    /// <summary>A channel's output: its PWM frequency in hertz and the fraction of each period it is high; a steady level is a
    /// duty of 0 or 1.</summary>
    public readonly record struct Output(double Hz, double Duty);

    uint ChannelRegister(int channel, uint register) => ram.Read(ChannelSize * (uint)channel + register);

    void SetChannelRegister(int channel, uint register, uint value) => ram.Set(ChannelSize * (uint)channel + register, value);

    uint TimerConf(int timer) => ram.Read(TimerBase + 8 * (uint)timer);

    static bool IsLowSpeed(int channel) => HighSpeedChannels <= channel;

    int TimerOf(int channel) => (int)(ChannelRegister(channel, Conf0) & 3) + (IsLowSpeed(channel) ? HighSpeedTimers : 0);

    ulong SourceHz(int timer)
    {
        if (0 == (TimerConf(timer) & TickSelect)) return ReferenceTickHz();
        return HighSpeedTimers > timer || 0 != (ram.Read(Conf) & 1) ? ApbHz() : FastRcHz;
    }

    static bool Valid(uint parameters) => 0 != (parameters & 0x1F) && 256 <= parameters >> 5;

    bool Running(int timer) => 0 == (TimerConf(timer) & (TimerPause | TimerReset)) && Valid(timers[timer].Parameters);

    /// <summary>The phase one count takes.</summary>
    ulong CountUnits(int timer) => ApbHz() / 256 * timers[timer].Divider;

    static int? ChannelOf(int signal) => HighSpeedSignal0 <= signal && HighSpeedSignal0 + Channels > signal ? signal - HighSpeedSignal0 : null;

    /// <summary>The output of the channel whose GPIO matrix signal is <paramref name="signal"/>, or null if the signal
    /// is not a LEDC channel.</summary>
    public Output? SignalOutput(int signal) =>
        ChannelOf(signal) is int channel ? ChannelOutput(IsLowSpeed(channel), channel % HighSpeedChannels) : null;

    /// <summary>The level of output signal <paramref name="signal"/> now.</summary>
    public bool SignalLevel(int signal) => ChannelOf(signal) is int channel && ChannelLevel(channel);

    /// <summary>The counts at which a channel's output rises and falls.</summary>
    (ulong Rise, ulong Fall) Pulse(int channel) => (channels[channel].HighPoint, channels[channel].HighPoint + (channels[channel].Duty >> 4));

    bool ChannelLevel(int channel)
    {
        uint conf = ChannelRegister(channel, Conf0);
        if (0 == (conf & OutputEnable)) return 0 != (conf & IdleLevel);
        int timer = TimerOf(channel);
        if (!Valid(timers[timer].Parameters)) return false;
        var (rise, fall) = Pulse(channel);
        ulong period = timers[timer].Period, count = timers[timer].Phase / CountUnits(timer);
        if (rise == fall || period <= rise) return false;
        return period <= fall || rise <= count && fall > count;
    }

    public Output ChannelOutput(bool lowSpeed, int channel)
    {
        int n = channel + (lowSpeed ? HighSpeedChannels : 0), timer = TimerOf(n);
        var steady = new Output(0, ChannelLevel(n) ? 1 : 0);
        if (!Running(timer)) return steady;
        var t = timers[timer];
        double hz = SourceHz(timer) * 256.0 / t.Divider / t.Period;
        var (rise, fall) = Pulse(n);
        if (0 == (ChannelRegister(n, Conf0) & OutputEnable) || t.Period <= rise || t.Period <= fall) return steady with { Hz = hz };
        return new(hz, Math.Clamp(channels[n].Duty / 16.0 / t.Period, 0, 1));
    }

    /// <summary>APB ticks until output signal <paramref name="signal"/> next changes its level, or null while it is
    /// steady.</summary>
    public ulong? TicksToEdge(int signal)
    {
        if (ChannelOf(signal) is not int channel || 0 == (ChannelRegister(channel, Conf0) & OutputEnable)) return null;
        int timer = TimerOf(channel);
        if (!Running(timer)) return null;
        var (rise, fall) = Pulse(channel);
        var t = timers[timer];
        // Without edges of its own, the output can change when a new duty comes in at the overflow.
        if (rise == fall || t.Period <= fall) return TicksToCount(timer, t.Period);
        ulong count = t.Phase / CountUnits(timer);
        return TicksToCount(timer, rise > count ? rise : fall > count ? fall : t.Period + rise);
    }

    ulong TicksToCount(int timer, ulong count)
    {
        ulong hz = SourceHz(timer);
        UInt128 left = (UInt128)count * CountUnits(timer) - timers[timer].Phase;
        return (ulong)((left + hz - 1) / hz);
    }

    /// <summary>Called after each register write, and when a timer's overflow changes a channel's output.</summary>
    public Action? Written;

    public override ClockDomain? Clock => ClockDomain.Apb;

    public override void Tick(ulong ticks)
    {
        for (int n = 0; Timers > n; ++n)
        {
            if (!Running(n)) continue;
            var timer = timers[n];
            UInt128 phase = timer.Phase + (UInt128)ticks * SourceHz(n);
            while (true)
            {
                ulong modulus = CountUnits(n) * timer.Period;
                if (phase < modulus) break;
                // Nothing but the overflow interrupt is due: the periods pass together.
                if (!Overflow(n))
                {
                    phase %= modulus;
                    break;
                }
                phase -= modulus;
                if (HighSpeedTimers > n) timer.Parameters = TimerConf(n) & TimerParameters;
                if (!Running(n)) phase = 0;
            }
            timer.Phase = (ulong)phase;
        }
    }

    /// <summary>A timer overflowed: returns whether that changed anything beyond its interrupt.</summary>
    bool Overflow(int n)
    {
        interruptRaw |= 1u << n;
        bool changed = HighSpeedTimers > n && timers[n].Parameters != (TimerConf(n) & TimerParameters);
        for (int channel = 0; Channels > channel; ++channel)
        {
            var c = channels[channel];
            if (!c.Pending && !c.Fading || n != TimerOf(channel)) continue;
            changed = true;
            if (c.Pending) StartDuty(channel);
            else StepFade(channel);
            SetChannelRegister(channel, DutyNow, c.Duty);
        }
        if (changed) Written?.Invoke();
        return changed;
    }

    void StartDuty(int channel)
    {
        var c = channels[channel];
        uint conf1 = ChannelRegister(channel, Conf1);
        c.Pending = false;
        (c.HighPoint, c.Duty) = (ChannelRegister(channel, HighPoint), ChannelRegister(channel, Duty));
        (c.Steps, c.Periods) = ((conf1 >> 20) & 0x3FF, 0);
        c.Fading = 0 != c.Steps && 0 != (conf1 & 0x3FF);
        if (!c.Fading) EndDuty(channel);
    }

    void StepFade(int channel)
    {
        var c = channels[channel];
        uint conf1 = ChannelRegister(channel, Conf1);
        if (++c.Periods < Math.Max(1, (conf1 >> 10) & 0x3FF)) return;
        c.Periods = 0;
        uint step = (conf1 & 0x3FF) << 4;
        c.Duty = 0 != (conf1 & DutyIncrease) ? Math.Min(c.Duty + step, DutyMask) : c.Duty > step ? c.Duty - step : 0;
        if (0 != --c.Steps) return;
        c.Fading = false;
        EndDuty(channel);
    }

    /// <summary>DUTY_START clears and DUTY_CHNG_END rises. FluidNC waits for DUTY_START to clear before it sets it again.
    /// </summary>
    void EndDuty(int channel)
    {
        SetChannelRegister(channel, Conf1, ChannelRegister(channel, Conf1) & ~DutyStart);
        interruptRaw |= 1u << (DutyEndInterrupt0 + channel);
    }

    public override ulong? NextDeadline
    {
        get
        {
            ulong? soonest = null;
            for (int n = 0; Timers > n; ++n)
            {
                if (!Running(n)) continue;
                bool waited = 0 != (interruptEnable & ~interruptRaw & 1u << n)
                    || HighSpeedTimers > n && timers[n].Parameters != (TimerConf(n) & TimerParameters);
                for (int channel = 0; Channels > channel; ++channel)
                    waited |= (channels[channel].Pending || channels[channel].Fading) && n == TimerOf(channel);
                if (waited && TicksToCount(n, timers[n].Period) is var ticks && !(soonest <= ticks)) soonest = ticks;
            }
            return soonest;
        }
    }

    public override ulong InterruptSources => 0 != (interruptRaw & interruptEnable) ? 1ul : 0ul;

    public override uint Read(uint offset) => offset switch
    {
        IntRaw => interruptRaw,
        IntStatus => interruptRaw & interruptEnable,
        IntEnable => interruptEnable,
        IntClear => 0,
        // The low-speed and high-speed timers' counts.
        >= TimerBase and < TimersEnd when 4 == offset % 8 => TimerCount((int)(offset - TimerBase) / 8),
        _ => ram.Read(offset),
    };

    uint TimerCount(int timer) => Valid(timers[timer].Parameters) ? (uint)(timers[timer].Phase / CountUnits(timer)) : 0;

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case IntRaw or IntStatus: break;
            case IntEnable: interruptEnable = value & 0xFF_FFFF; break;
            case IntClear: interruptRaw &= ~value; break;
            case < Channels * ChannelSize: WriteChannel((int)(offset / ChannelSize), offset % ChannelSize, value); break;
            case >= TimerBase and < TimersEnd:
                if (0 == offset % 8) WriteTimer((int)(offset - TimerBase) / 8, value);
                break;
            default: ram.Set(offset, value); break;
        }
        Written?.Invoke();
        return WriteEffect.None;
    }

    void WriteTimer(int n, uint value)
    {
        var timer = timers[n];
        ram.Set(TimerBase + 8 * (uint)n, value & ~TimerUpdate);
        if (0 != (value & TimerReset)) timer.Phase = 0;
        // A high-speed timer that runs keeps its parameters until it overflows.
        if (HighSpeedTimers > n ? Running(n) : 0 == (value & TimerUpdate)) return;
        timer.Parameters = value & TimerParameters;
        if (!Valid(timer.Parameters)) timer.Phase = 0;
        else timer.Phase %= CountUnits(n) * timer.Period;
    }

    void WriteChannel(int channel, uint register, uint value)
    {
        switch (register)
        {
            case Conf0:
                SetChannelRegister(channel, register, value & ~ChannelUpdate);
                if (IsLowSpeed(channel) && 0 != (value & ChannelUpdate)) StartRequested(channel);
                break;
            case HighPoint: SetChannelRegister(channel, register, value & HighPointMask); break;
            case Duty: SetChannelRegister(channel, register, value & DutyMask); break;
            case Conf1:
                SetChannelRegister(channel, register, value);
                if (!IsLowSpeed(channel)) StartRequested(channel);
                break;
        }
    }

    /// <summary>Lets the channel take its duty at the timer's next overflow if DUTY_START is set.</summary>
    void StartRequested(int channel)
    {
        if (0 == (ChannelRegister(channel, Conf1) & DutyStart)) return;
        channels[channel].Pending = true;
        channels[channel].Fading = false;
    }
}
