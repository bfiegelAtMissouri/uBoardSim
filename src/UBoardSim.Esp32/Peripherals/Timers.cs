// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp-periph/src/systimer.rs, timg.rs, rtc_cntl.rs), Copyright (c) 2026 Joakim Eriksson, Alice,
// and Mattia Fiumara, MIT License.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The system timer: two 52-bit units counting at 16 MHz and three comparators. A comparator that is on (TARGETn_WORK_EN) fires when
/// its unit's count comes to be at or past its target: by counting, by a new target, or by being turned on, and not again while
/// that stays so. COMPn_LOAD gives it TARGETn's value and its period. In one-shot mode the first is its target; in period mode,
/// the count when the mode was chosen plus the period, and one period more each time it fires. As measured on an ESP32-S3
/// (tools/measurements/s3_timers).
/// </summary>
public sealed class Systimer : EspDevice
{
    const ulong UnitMask = (1ul << 52) - 1;
    const uint ConfAtReset = 0x4600_0000;
    uint conf = ConfAtReset;
    readonly ulong[] unit = new ulong[2];
    readonly ulong[] unitLatch = new ulong[2];
    readonly ulong[] load = new ulong[2];
    readonly ulong[] target = new ulong[3];
    readonly uint[] targetConf = new uint[3];
    // What COMPn_LOAD last took from the registers, the target each comparator compares with, and whether it is at or past it.
    readonly ulong[] loadedTarget = new ulong[3], realTarget = new ulong[3];
    readonly uint[] loadedPeriod = new uint[3];
    readonly bool[] reached = new bool[3];
    uint interruptEnable;
    uint interruptRaw;

    // The ticks the units have just counted, or 0 while a register changes.
    ulong counted;

    const uint PeriodMode = 1u << 30, PeriodMask = 0x03FF_FFFF;

    protected override void Clear()
    {
        conf = ConfAtReset;
        foreach (Array state in new Array[] { unit, unitLatch, load, target, targetConf, loadedTarget, realTarget, loadedPeriod, reached }) Array.Clear(state);
        interruptEnable = interruptRaw = 0;
    }

    public override ClockDomain? Clock => ClockDomain.Systimer;

    /// <summary>The cores a debugger holds halted or the program stalls, a bit each. A unit whose stall bit for one of them is set stands
    /// still, as on an ESP32-C3 and an ESP32-C6 that a debugger halts (tools/measurements/halted_chips), so time in the program does not
    /// pass at a breakpoint, and as on an ESP32-S3 with core 0 stalled (tools/measurements/s3_clock_gates).</summary>
    public uint HaltedCores { get; set; }

    bool Counts(int u)
    {
        // UNIT0_CORE0_STALL_EN is bit 28, UNIT0_CORE1's 27, UNIT1_CORE0's 26, and UNIT1_CORE1's 25.
        int stallCore0 = 28 - 2 * u;
        return 0 != (conf & (1u << (30 - u))) && !(0 != (HaltedCores & 1) && 0 != (conf & (1u << stallCore0)))
            && !(0 != (HaltedCores & 2) && 0 != (conf & (1u << (stallCore0 - 1))));
    }

    public override void Tick(ulong ticks)
    {
        for (int u = 0; 2 > u; ++u)
            if (Counts(u)) unit[u] = (unit[u] + ticks) & UnitMask;
        counted = ticks;
        Compare();
        counted = 0;
    }

    bool IsOn(int t) => 0 != (conf & (1u << (24 - t)));

    bool IsPeriodic(int t) => 0 != (targetConf[t] & PeriodMode);

    ulong Now(int t) => unit[(int)(targetConf[t] >> 31)];

    /// <summary>Fires each comparator whose unit has come to its target since the last time.</summary>
    void Compare()
    {
        for (int t = 0; 3 > t; ++t)
        {
            if (!IsOn(t))
            {
                reached[t] = false;
                continue;
            }
            ulong now = Now(t);
            while (now >= realTarget[t] && !reached[t])
            {
                interruptRaw |= 1u << t;
                reached[t] = true;
                if (!IsPeriodic(t) || 0 == loadedPeriod[t]) break;
                // The time counted since the last comparison may hold more than one period; a unit set ahead passes them all at once.
                realTarget[t] = realTarget[t] + loadedPeriod[t] & UnitMask;
                reached[t] = now - Math.Min(now, counted) >= realTarget[t];
            }
            if (now < realTarget[t]) reached[t] = false;
        }
    }

    public override ulong? NextDeadline
    {
        get
        {
            ulong? best = null;
            for (int t = 0; 3 > t; ++t)
            {
                if (!IsOn(t) || reached[t] || !Counts((int)(targetConf[t] >> 31))) continue;
                ulong now = Now(t), ticks = realTarget[t] > now ? realTarget[t] - now : 0;
                best = null == best ? ticks : Math.Min(best.Value, ticks);
            }
            return best;
        }
    }

    static uint High(ulong v) => (uint)(v >> 32);

    static ulong WithHigh(ulong v, uint high) => (v & 0xFFFF_FFFF) | ((ulong)(high & 0xFFFFF) << 32);

    static ulong WithLow(ulong v, uint low) => (v & ~0xFFFF_FFFFul) | low;

    public override uint Read(uint offset) => offset switch
    {
        0x0 => conf,
        0x4 or 0x8 => 1u << 29,
        0xC => High(load[0]), 0x10 => (uint)load[0],
        0x14 => High(load[1]), 0x18 => (uint)load[1],
        0x1C => High(target[0]), 0x20 => (uint)target[0],
        0x24 => High(target[1]), 0x28 => (uint)target[1],
        0x2C => High(target[2]), 0x30 => (uint)target[2],
        0x34 => targetConf[0], 0x38 => targetConf[1], 0x3C => targetConf[2],
        0x40 => High(unitLatch[0]), 0x44 => (uint)unitLatch[0],
        0x48 => High(unitLatch[1]), 0x4C => (uint)unitLatch[1],
        0x64 => interruptEnable, 0x68 => interruptRaw, 0x70 => interruptRaw & interruptEnable,
        // A comparator that is off compares with 0.
        >= 0x74 and <= 0x88 when (int)(offset - 0x74) / 8 is var t => !IsOn(t) ? 0 : 0 == (offset - 0x74) % 8 ? (uint)realTarget[t] : High(realTarget[t]),
        0xFC => 0x0200_6171,
        _ => 0,
    };

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x0: conf = value; break;
            case 0x4: if (0 != (value & (1u << 30))) unitLatch[0] = unit[0]; break;
            case 0x8: if (0 != (value & (1u << 30))) unitLatch[1] = unit[1]; break;
            case 0xC: load[0] = WithHigh(load[0], value); break;
            case 0x10: load[0] = WithLow(load[0], value); break;
            case 0x14: load[1] = WithHigh(load[1], value); break;
            case 0x18: load[1] = WithLow(load[1], value); break;
            case 0x1C: target[0] = WithHigh(target[0], value); break;
            case 0x20: target[0] = WithLow(target[0], value); break;
            case 0x24: target[1] = WithHigh(target[1], value); break;
            case 0x28: target[1] = WithLow(target[1], value); break;
            case 0x2C: target[2] = WithHigh(target[2], value); break;
            case 0x30: target[2] = WithLow(target[2], value); break;
            case 0x34: case 0x38: case 0x3C:
            {
                int t = (int)((offset - 0x34) / 4);
                bool wasPeriodic = IsPeriodic(t);
                targetConf[t] = value & (1u << 31 | PeriodMode | PeriodMask);
                if (!IsPeriodic(t)) realTarget[t] = loadedTarget[t];
                else if (!wasPeriodic) realTarget[t] = Now(t) + loadedPeriod[t] & UnitMask;
                break;
            }
            case 0x50: case 0x54: case 0x58:
            {
                int t = (int)((offset - 0x50) / 4);
                (loadedTarget[t], loadedPeriod[t]) = (target[t], targetConf[t] & PeriodMask);
                if (!IsPeriodic(t)) realTarget[t] = loadedTarget[t];
                break;
            }
            case 0x5C: unit[0] = load[0]; break;
            case 0x60: unit[1] = load[1]; break;
            case 0x64: interruptEnable = value & 7; break;
            case 0x6C: interruptRaw &= ~value; break;
        }
        Compare();
        return WriteEffect.None;
    }

    public override ulong InterruptSources => interruptRaw & interruptEnable & 7;
}

/// <summary>A timer group: two 54-bit timers on the APB clock or the crystal with a prescaler and an alarm (one on the ESP32-C3, see
/// <see cref="Timers"/>), the main system watchdog with its four stages (interrupt, CPU reset, or system reset; its
/// flash boot mode is not modeled), and the RTC slow clock calibration register. As measured on an ESP32-S3
/// (tools/measurements/s3_timers), a prescaler counts up to its divider, so one made smaller than the count so far waits for the
/// 16-bit counter to come round.</summary>
public sealed class TimerGroup : EspDevice
{
    const ulong WidthMask = (1ul << 54) - 1;
    const ulong XtalHz = 40_000_000;

    /// <summary>
    /// The number of general-purpose timers in the group: 2 on the ESP32-S3, 1 on the ESP32-C3 (ESP32-C3 Technical
    /// Reference Manual, chapter 11). The watchdog's interrupt is the bit after the timers' in the INT registers (bit
    /// 2 with two timers, bit 1 with one), and with one timer the second timer's registers are plain memory.
    /// </summary>
    public int Timers { get; init; } = 2;

    /// <summary>The RTC slow clock's frequency, which the calibration result (RTCCALICFG1) reports in crystal clock
    /// cycles.</summary>
    public ulong RtcSlowHz { get; init; } = 136_000;

    /// <summary>The frequency of the clock that RTCCALICFG's RTC_CALI_CLK_SEL names: 0 the RTC slow clock, 1 the fast RC
    /// oscillator over 256, 2 the 32 kHz crystal. A clock that does not run, 0, gives no result. Null
    /// calibrates <see cref="RtcSlowHz"/> whatever is selected.</summary>
    public Func<uint, ulong>? CalibratedHz { get; set; }

    /// <summary>RTCCALICFG2's offset: 0x80, and 0xA8 on the ESP32-S2.</summary>
    public uint CalibrationTimeoutOffset
    {
        get;
        init
        {
            ram.Set(field, 0);
            field = value;
            ram.Set(field, CalibrationTimeoutAtReset);
        }
    } = 0x80;

    const uint CalibrationTimeoutAtReset = 0xFFFF_FF98;

    ulong CalibrationHz => CalibratedHz?.Invoke(ram.Read(0x68) >> 13 & 3) ?? RtcSlowHz;

    uint CalibrationValue(ulong hz) => 0 == hz ? 0 : (uint)(((ram.Read(0x68) >> 16) & 0x7FFF) * XtalHz / hz) << 7;

    uint WatchdogInterrupt => 1u << Timers;

    sealed class Timer
    {
        public uint Config = 0x6000_2000;
        public ulong Count, Latch, Alarm, Load;

        /// <summary>The clock's ticks counted toward the divider, each <see cref="per"/> of these; negative while the counter goes on to
        /// its 16-bit end first.</summary>
        long prescaleTicks;
        ulong per = 1;

        /// <summary>The bits of TnCONFIG that read as written.</summary>
        public uint ConfigMask { get; init; } = ~0u;

        /// <summary>TIMG_T0_USE_XTAL: the timer counts the crystal, not the APB clock.</summary>
        public bool OnCrystal => 0 != (Config & (1u << 9));

        static ulong Divisor(uint config) => ((config >> 13) & 0xFFFF) switch { 0 => 65536, 1 => 2, var d => d };

        const uint On = 1u << 31, Increase = 1u << 30, Autoreload = 1u << 29, AlarmOn = 1u << 10;

        bool Reached => 0 != (Config & Increase) ? Count >= Alarm : Count <= Alarm;

        /// <summary>An alarm turns itself off, also with autoreload, which starts the count again from the loaded value.</summary>
        void Ring(Action onAlarm)
        {
            onAlarm();
            Config &= ~AlarmOn;
            Count = 0 != (Config & Autoreload) ? Load : Count;
        }

        /// <summary>Advances by APB ticks, each <paramref name="rate"/> ticks of the clock the timer counts.</summary>
        public void Step(ulong apbTicks, (ulong Ticks, ulong Per) rate, Action onAlarm)
        {
            if (0 == (Config & On)) return;
            if (per != rate.Per) (prescaleTicks, per) = (prescaleTicks * (long)rate.Per / (long)per, rate.Per);
            long divisor = (long)(Divisor(Config) * per);
            if (0 != (Config & AlarmOn) && Reached) Ring(onAlarm);
            prescaleTicks += (long)(apbTicks * rate.Ticks);
            if (prescaleTicks < divisor) return;
            ulong steps = (ulong)(prescaleTicks / divisor);
            prescaleTicks %= divisor;
            bool increase = 0 != (Config & Increase);
            if (0 != (Config & AlarmOn) && (increase ? Alarm - Count : Count - Alarm) is var distance && distance <= steps)
            {
                steps -= distance;
                Count = Alarm;
                Ring(onAlarm);
            }
            Count = (increase ? Count + steps : Count - steps) & WidthMask;
        }

        public ulong? Deadline((ulong Ticks, ulong Per) rate)
        {
            if (0 == (Config & On) || 0 == (Config & AlarmOn)) return null;
            if (Reached) return 0;
            ulong steps = 0 != (Config & Increase) ? Alarm - Count : Count - Alarm;
            // An alarm too far off to count in clock ticks comes in no run.
            if (1ul << 40 < steps) return null;
            long ticks = (long)(steps * Divisor(Config) * rate.Per) - prescaleTicks;
            return 0 < ticks ? ((ulong)ticks + rate.Ticks - 1) / rate.Ticks : 0;
        }

        /// <summary>A timer that is off keeps its prescaler at 0; DIVCNT_RST does no more.</summary>
        void SetConfig(uint value)
        {
            Config = value;
            if (0 == (value & On)) prescaleTicks = 0;
            else if (prescaleTicks >= (long)(Divisor(value) * per)) prescaleTicks -= 0x10000 * (long)per;
        }

        public uint Read(uint o) => o switch
        {
            0x0 => Config, 0x4 => (uint)Latch, 0x8 => (uint)(Latch >> 32), 0x10 => (uint)Alarm,
            0x14 => (uint)(Alarm >> 32), 0x18 => (uint)Load, 0x1C => (uint)(Load >> 32), _ => 0,
        };

        public void Write(uint o, uint v)
        {
            switch (o)
            {
                case 0x0: SetConfig(v & ConfigMask); break;
                case 0xC: Latch = Count; break;
                case 0x10: Alarm = (Alarm & ~0xFFFF_FFFFul) | v; break;
                case 0x14: Alarm = (Alarm & 0xFFFF_FFFF) | ((v & (WidthMask >> 32)) << 32); break;
                case 0x18: Load = (Load & ~0xFFFF_FFFFul) | v; break;
                case 0x1C: Load = (Load & 0xFFFF_FFFF) | ((v & (WidthMask >> 32)) << 32); break;
                case 0x20: Count = Load; break;
            }
        }
    }

    readonly RegRam ram = new();
    readonly Timer[] timers = [new(), new()];

    /// <summary>The bits of TnCONFIG that read as written.</summary>
    public uint TimerConfigMask
    {
        get;
        init
        {
            field = value;
            for (int n = 0; timers.Length > n; ++n) timers[n] = new() { ConfigMask = value };
        }
    } = ~0u;

    /// <summary>Whether WDTCONFIG0's bit 21 has the watchdog count the crystal. An ESP32-S3's counts the APB clock whatever it says.</summary>
    public bool WatchdogCrystalByConfig { get; init; } = true;

    public TimerGroup()
    {
        ram.Set(CalibrationConfig, CalibrationConfigAtReset);
        ram.Set(CalibrationTimeoutOffset, CalibrationTimeoutAtReset);
    }

    protected override void Clear()
    {
        ram.ModuleReset();
        ram.Set(CalibrationConfig, CalibrationConfigAtReset);
        ram.Set(CalibrationTimeoutOffset, CalibrationTimeoutAtReset);
        (calibrates, calibrationStart) = (false, now);
        for (int n = 0; timers.Length > n; ++n) timers[n] = new() { ConfigMask = TimerConfigMask };
        interruptRaw = interruptEnable = 0;
        (watchdogConfig0, watchdogConfig1, watchdogProtect) = (WatchdogConfig0AtReset, WatchdogConfig1AtReset, WatchdogKey);
        WatchdogHoldAtReset.CopyTo(watchdogHold, 0);
        RestartWatchdog();
    }

    // RTCCALICFG, whose reset value has the group calibrate over and over (RTC_CALI_START_CYCLING), a cycle at a time.
    const uint CalibrationConfig = 0x68, CalibrationConfigAtReset = 0x0001_3000;

    // The APB ticks counted, and when the reset or RTC_CALI_START was. RTC_CALI_START's result comes after RTC_CALI_MAX cycles of
    // the clock calibrated; the calibrations that the reset value starts give none (tools/measurements/s3_audit).
    ulong now, calibrationStart;
    bool calibrates;

    /// <summary>Whether the calibrations that RTC_CALI_START_CYCLING repeats give results, as ESP-IDF expects of an ESP32-S2.</summary>
    public bool CyclesGiveResults { get; init; }

    bool IsCalibrated => (calibrates || CyclesGiveResults) && CalibrationHz is var hz and > 0
        && now - calibrationStart >= (ram.Read(CalibrationConfig) >> 16 & 0x7FFF) * ApbHz() / hz;

    // RTC_CALI_TIMEOUT_THRES (bits 7 to 31) counts the crystal.
    bool TimedOut => !IsCalibrated && now - calibrationStart >= (ram.Read(CalibrationTimeoutOffset) >> 7) * ApbHz() / XtalHz;

    /// <summary>The APB clock's frequency, which <see cref="Tick"/> counts.</summary>
    public Func<ulong> ApbHz { get; set; } = () => 80_000_000;

    /// <summary>Whether bit 9 of TnCONFIG chooses the crystal; the ESP32-C6 chooses its timers' clock in PCR.</summary>
    public bool CrystalByConfig { get; init; } = true;

    (ulong Ticks, ulong Per) RateOf(Timer timer)
    {
        if (!CrystalByConfig || !timer.OnCrystal) return (1, 1);
        ulong apb = ApbHz(), common = (ulong)System.Numerics.BigInteger.GreatestCommonDivisor(apb, XtalHz);
        return (XtalHz / common, apb / common);
    }
    uint interruptRaw;
    uint interruptEnable;

    // The main system watchdog: WDTCONFIG0 (0x48) enables it (bit 31) and gives each stage's action (stage 0 in bits
    // 29 and 30 to stage 3 in bits 23 and 24: 1 interrupt, 2 CPU reset, 3 system reset); WDTCONFIG1 (0x4C) the clock
    // prescaler (bits 16 to 31); WDTCONFIG2 to 5 each stage's timeout in prescaled ticks. WDTFEED (0x60) restarts it
    // at stage 0, and WDTWPROTECT (0x64) must hold 0x50D83AA1, its reset value, for the registers to take writes.
    const uint WatchdogKey = 0x50D8_3AA1;
    const uint WatchdogConfig0AtReset = 0x0004_C000, WatchdogConfig1AtReset = 1u << 16;
    static readonly uint[] WatchdogHoldAtReset = [26_000_000, 0x7FF_FFFF, 0xF_FFFF, 0xF_FFFF];
    uint watchdogConfig0 = WatchdogConfig0AtReset, watchdogConfig1 = WatchdogConfig1AtReset, watchdogProtect = WatchdogKey;
    readonly uint[] watchdogHold = [.. WatchdogHoldAtReset];

    // The APB ticks counted toward the prescaler (negative while its counter goes on to its 16-bit end first), the stage, and its
    // prescaled ticks so far.
    long watchdogPrescaleTicks;
    int watchdogStage;
    uint watchdogHeld;

    void RestartWatchdog() => (watchdogPrescaleTicks, watchdogStage, watchdogHeld) = (0, 0, 0);

    /// <summary>The reset causes this group's watchdog gives: (CPU reset, system reset).</summary>
    public (uint Cpu, uint System) WatchdogResetCauses { get; init; } = (11, 7);

    /// <summary>Called with a reset cause when the watchdog resets the chip.</summary>
    public Action<uint>? ResetRequested { get; set; }

    public override ClockDomain? Clock => ClockDomain.Apb;

    bool WatchdogOn => 0 != (watchdogConfig0 & (1u << 31));

    long WatchdogPrescale => 0 == watchdogConfig1 >> 16 ? 0x10000 : watchdogConfig1 >> 16;

    /// <summary>The APB ticks of each tick the prescaler counts: 1, or 2 when it counts the 40 MHz crystal
    /// (USE_XTAL, WDTCONFIG0 bit 21).</summary>
    long WatchdogClockLength => WatchdogCrystalByConfig && 0 != (watchdogConfig0 & (1u << 21)) ? 2 : 1;

    uint WatchdogAction(int stage) => watchdogConfig0 >> (29 - 2 * stage) & 3;

    /// <summary>Whether the watchdog stays in a stage it comes to: one without an action or a time is over at once.</summary>
    bool WatchdogActs(int stage) => 0 != WatchdogAction(stage) && 0 != watchdogHold[stage];

    /// <summary>The prescaled ticks until the stage is over. The count is compared for equality, so a stage made shorter than the
    /// time spent in it goes on until the 32-bit count comes round.</summary>
    ulong WatchdogLeft => Math.Max(1, watchdogHold[watchdogStage]) is var hold && hold > watchdogHeld ? hold - watchdogHeld : (1ul << 32) - watchdogHeld + hold;

    /// <summary>Whether the group has no clock: its timers and its watchdog stand.</summary>
    public bool Stopped { get; set; }

    public override void Tick(ulong apbTicks)
    {
        now += apbTicks;
        if (Stopped) return;
        for (int i = 0; Timers > i; ++i)
        {
            int bit = i;
            timers[i].Step(apbTicks, RateOf(timers[i]), () => interruptRaw |= 1u << bit);
        }
        if (WatchdogOn) StepWatchdog(apbTicks);
    }

    void StepWatchdog(ulong apbTicks)
    {
        watchdogPrescaleTicks += (long)apbTicks;
        long length = WatchdogPrescale * WatchdogClockLength;
        if (watchdogPrescaleTicks < length) return;
        ulong ticks = (ulong)(watchdogPrescaleTicks / length);
        watchdogPrescaleTicks %= length;
        while (0 < ticks)
        {
            // No stage to wait in: the watchdog stands until one has an action.
            if (0 == watchdogHeld && 0 != watchdogStage && !WatchdogActs(watchdogStage) && !NextWatchdogStage()) return;
            ulong left = WatchdogLeft;
            if (ticks < left)
            {
                watchdogHeld += (uint)ticks;
                return;
            }
            ticks -= left;
            uint action = WatchdogAction(watchdogStage);
            if (1 == action) interruptRaw |= WatchdogInterrupt;
            else if (2 == action) ResetRequested?.Invoke(WatchdogResetCauses.Cpu);
            else if (3 == action) ResetRequested?.Invoke(WatchdogResetCauses.System);
            watchdogHeld = 0;
            int ended = watchdogStage;
            watchdogStage = ended + 1 & 3;
            if (!WatchdogActs(watchdogStage)) NextWatchdogStage();
        }
    }

    /// <summary>Goes on to the next stage that has an action and a time. Returns false, staying, if none has.</summary>
    bool NextWatchdogStage()
    {
        for (int ahead = 1; 4 > ahead; ++ahead)
        {
            if (!WatchdogActs(watchdogStage + ahead & 3)) continue;
            watchdogStage = watchdogStage + ahead & 3;
            return true;
        }
        return false;
    }

    public override ulong? NextDeadline
    {
        get
        {
            if (Stopped) return null;
            ulong? a = timers[0].Deadline(RateOf(timers[0])), b = 1 < Timers ? timers[1].Deadline(RateOf(timers[1])) : null;
            ulong? best = null == a ? b : null == b ? a : Math.Min(a.Value, b.Value);
            if (WatchdogOn && WatchdogActs(watchdogStage))
            {
                long left = (long)WatchdogLeft * WatchdogPrescale * WatchdogClockLength - watchdogPrescaleTicks;
                best = Math.Min(best ?? ulong.MaxValue, (ulong)Math.Max(0, left));
            }
            return best;
        }
    }

    public override uint Read(uint offset)
    {
        if (0x24 > offset) return timers[0].Read(offset);
        if (0x48 > offset) return 1 < Timers ? timers[1].Read(offset - 0x24) : ram.Read(offset);
        if (CalibrationTimeoutOffset == offset) return ram.Read(offset) & ~1u | (TimedOut ? 1u : 0);
        return offset switch
        {
            0x48 => watchdogConfig0,
            0x4C => watchdogConfig1,
            >= 0x50 and <= 0x5C => watchdogHold[(offset - 0x50) / 4],
            0x64 => watchdogProtect,
            CalibrationConfig => ram.Read(offset) & ~(1u << 15) | (IsCalibrated ? 1u << 15 : 0),
            0x6C => IsCalibrated ? CalibrationValue(CalibrationHz) : 0,
            0x70 => interruptEnable,
            0x74 => interruptRaw,
            0x78 => interruptRaw & interruptEnable,
            0xF8 => 0x0200_6191,
            _ => ram.Read(offset),
        };
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        if (0x24 > offset) timers[0].Write(offset, value);
        else if (0x48 > offset)
        {
            if (1 < Timers) timers[1].Write(offset - 0x24, value);
            else ram.Set(offset, value);
        }
        else if (0x64 == offset) watchdogProtect = value;
        else if (0x48 <= offset && 0x60 >= offset)
        {
            if (WatchdogKey != watchdogProtect) return WriteEffect.None;
            if (0x48 == offset)
            {
                // WDT_CONF_UPDATE_EN (bit 22) is not needed for a change to take effect. A watchdog turned off starts again when it is on.
                watchdogConfig0 = value & ~(1u << 22);
                if (!WatchdogOn) RestartWatchdog();
            }
            else if (0x4C == offset)
            {
                // WDT_DIVCNT_RST (bit 0) does not restart the prescaler of a watchdog that runs.
                watchdogConfig1 = value & 0xFFFF_0000;
                if (watchdogPrescaleTicks >= WatchdogPrescale * WatchdogClockLength) watchdogPrescaleTicks -= 0x10000 * WatchdogClockLength;
            }
            else if (0x60 == offset) (watchdogStage, watchdogHeld) = (0, 0); // the prescaler goes on
            else watchdogHold[(offset - 0x50) / 4] = value;
        }
        else if (0x70 == offset) interruptEnable = value;
        else if (0x7C == offset) interruptRaw &= ~value;
        else
        {
            ram.Set(offset, value);
            if (CalibrationConfig == offset && 0 != (value & 1u << 31)) (calibrates, calibrationStart) = (true, now);
        }
        return WriteEffect.None;
    }

    /// <summary>The group's interrupt sources in the order of its INT registers: the timers', then the watchdog's.
    /// </summary>
    public override ulong InterruptSources => interruptRaw & interruptEnable & ((WatchdogInterrupt << 1) - 1);
}

/// <summary>
/// RTC_CNTL: the reset cause, the RTC slow clock time (latched by TIME_UPDATE), software resets, and the RTC watchdog
/// (WDTCONFIG0 to WDTWPROTECT at 0x98 to 0xB0), which ESP-IDF's esp_restart() arms before it waits to be reset. In the
/// SENS block at +0x800, the ADCs convert the voltages <see cref="PinVolts"/> gives (see <see cref="SarAdc"/>) and the
/// temperature sensor reads <see cref="DieTemperature"/>, and the touch pads read <see cref="TouchReading"/>.
/// RTC_CNTL_INT_RAW and INT_ENA (with INT_ENA_W1TS and W1TC) make the RTC_CORE interrupt to the main CPU.
/// <para>
/// The touch sensor's scan (RTC_CNTL_TOUCH_CTRL2 TOUCH_SLP_TIMER_EN, every TOUCH_SLEEP_CYCLES slow-clock cycles, or
/// once on TOUCH_START_EN) measures the pads in TOUCH_SCAN_PAD_MAP. A pad is active while its reading exceeds the
/// benchmark (fixed at the untouched reading, <see cref="TouchUntouched"/>) by more than its SENS_SAR_TOUCH_THRESn.
/// A scan raises TOUCH_DONE and TOUCH_SCAN_DONE, and TOUCH_ACTIVE or TOUCH_INACTIVE when a pad's state changed, in
/// RTC_CNTL_INT_RAW and in SENS_SAR_COCPU_INT_RAW, and records the last pad in SENS_SAR_TOUCH_STATUS0 TOUCH_SCAN_CURR.
/// With touch wakeup enabled (RTC_TOUCH_TRIG_EN), a scan wakes a sleeping chip when the sleep pad
/// (RTC_CNTL_TOUCH_SLP_THRES TOUCH_SLP_PAD) exceeds the benchmark by more than TOUCH_SLP_TH, or when a scanned pad is
/// active while the RTC peripheral power domain stays on in sleep (RTC_CNTL_PWC PD_EN clear), as Espressif describes
/// it; TOUCH_SCAN_CURR then names that pad. Measurements take no time.
/// </para>
/// <para>
/// The ULP-RISC-V core's peripheral interrupt is raised while SENS_SAR_COCPU_INT_ST (SENS_SAR_COCPU_INT_RAW with
/// INT_ENA) or RTC_GPIO_STATUS is not 0. SENS_SAR_COCPU_INT_RAW holds the software interrupt (RTC_CNTL_COCPU_CTRL
/// COCPU_SW_INT_TRIGGER), the end of an RTC ADC conversion (SARADC1 and SARADC2), and the touch interrupts above; the
/// other sources there are not modeled. RTC_GPIO_STATUS (pads in bits 10 to 31) records each pad's interrupt as
/// RTC_GPIO_PINn INT_TYPE sets it: 1 rising edge, 2 falling edge, 3 either edge, 4 low level, 5 high level.
/// </para>
/// </summary>
public sealed class RtcControl : EspDevice
{
    public const uint ResetPowerOn = 1, ResetSoftwareSystem = 3, ResetDeepSleep = 5, ResetRtcWatchdogSystem = 9,
        ResetSoftwareCpu = 12, ResetRtcWatchdogCpu = 13, ResetRtcWatchdogRtc = 16;
    /// <summary>Whether <paramref name="cause"/> is a reset of the cores alone: a timer group watchdog's (11 and 17), software's, or
    /// the RTC watchdog's.</summary>
    public static bool IsCpuReset(uint cause) => cause is 11 or 17 or ResetSoftwareCpu or ResetRtcWatchdogCpu;

    // Wakeup sources (WAKEUP_STATE bits 15 and up, and the cause in SLP_WAKEUP_CAUSE; ESP-IDF soc/rtc.h).
    const uint WakeExt0 = 1u << 0, WakeExt1 = 1u << 1, WakeGpio = 1u << 2, WakeTimer = 1u << 3, WakeTouch = 1u << 8,
        WakeUlp = 1u << 9;
    const uint WakeCoprocessor = 1u << 11, WakeCoprocessorTrap = 1u << 13;

    /// <summary>The slow RC oscillator's frequency (RC_SLOW_CLK): 136 kHz, and about 90 kHz on the ESP32-S2.</summary>
    public ulong RcSlowHz { get; init; } = 136_000;

    /// <summary>The fast RC oscillator's frequency (RC_FAST_CLK).</summary>
    public ulong RcFastHz { get; init; } = 17_500_000;

    /// <summary>The 32 kHz crystal's frequency, or 0 on a board without one, whose clock never starts.</summary>
    public ulong Crystal32Hz { get; init; }

    /// <summary>The slow clock's frequency, by RTC_CNTL_CLK_CONF ANA_CLK_RTC_SEL (bits 30 and 31).</summary>
    public ulong SlowClockHz => (Ram.Read(0x74) >> 30) switch { 1 => Crystal32Hz, 2 => RcFastHz / 256, _ => RcSlowHz };

    /// <summary>The frequency a timer group's calibration finds for the clock its RTC_CALI_CLK_SEL names.</summary>
    public ulong CalibratedHz(uint selection) =>
        selection switch { 1 => RcFastHz / 256, 2 => Crystal32Hz, _ => SlowClockHz };

    /// <summary>The slow clock's period in cycles of a reference clock; a stopped clock gives one too long to end in any
    /// run.</summary>
    public ulong SlowClockDivider(ulong referenceHz) => 0 == SlowClockHz ? 1ul << 62 : referenceHz / SlowClockHz;
    const uint WatchdogBase = 0x98;

    /// <summary>What RTC_CNTL_RESET_STATE holds beside the cores' reset causes.</summary>
    public uint ResetStateFlags { get; init; }

    public readonly RegRam Ram = new();

    // RTC_CNTL_INT_RAW bits of the touch sensor.
    const uint IntTouchScanDone = 1u << 4, IntTouchDone = 1u << 6, IntTouchActive = 1u << 7, IntTouchInactive = 1u << 8;
    const uint IntTouchAll = IntTouchScanDone | IntTouchDone | IntTouchActive | IntTouchInactive;

    // SENS_SAR_COCPU_INT_RAW bits.
    const uint CocpuTouchDone = 1u << 0, CocpuTouchInactive = 1u << 1, CocpuTouchActive = 1u << 2,
        CocpuSaradc1 = 1u << 3, CocpuSaradc2 = 1u << 4, CocpuSoftware = 1u << 7, CocpuTouchScanDone = 1u << 11;
    const uint CocpuTouchAll = CocpuTouchDone | CocpuTouchInactive | CocpuTouchActive | CocpuTouchScanDone;
    uint cocpuInterruptRaw;

    uint rtcGpioStatus;
    uint? rtcPadPrevious;

    uint touchActivePrevious;
    uint touchCurrent;
    bool touchMeasured;
    ulong touchElapsed;

    /// <summary>The RTC_CORE interrupt: RTC_CNTL_INT_RAW and INT_ENA.</summary>
    public override ulong InterruptSources => 0 != (Ram.Read(0x44) & Ram.Read(0x40)) ? 1ul : 0ul;

    /// <summary>The ULP coprocessors.</summary>
    public readonly Ulp Ulp = new();
    ulong? ulpNextStart;
    uint rtcGpioOutput, rtcGpioEnable;

    /// <summary>The RTC GPIO controller drives the pins it enables (pads 0 to 21 are GPIO0 to GPIO21): the enable and
    /// output masks.</summary>
    public Action<ulong, ulong>? RtcGpioDrive { get; set; }

    /// <summary>The devices on the RTC I2C bus, for the ULP-FSM's I2C instruction.</summary>
    public Func<IEnumerable<UBoardSim.Components.II2cDevice>> I2cDevices { get; set; } = () => [];
    ulong slowTicks;
    ulong timeLatch;
    ulong watchdogCount;
    int watchdogStage;
    // RTC_CNTL_WDTWPROTECT resets to the key, 0x50D83AA1, so the RTC watchdog takes writes until a program locks it.
    bool watchdogUnlocked = true;

    /// <summary>The voltage on a GPIO, for the ADCs. Pins nothing drives read 0 V.</summary>
    public Func<int, double> PinVolts { get; set; } = _ => 0;

    /// <summary>The ADC code for a voltage at an attenuation, on ADC1 or ADC2: the ESP32-S3's 12-bit
    /// <see cref="SarAdc.Code"/> unless a chip with other ADCs sets it.</summary>
    public Func<double, uint, bool, uint> AdcCode { get; set; } = SarAdc.Code;

    /// <summary>The time in APB ticks of a conversion that the program starts, on ADC1 or ADC2, by SAR_CLK_DIV; none by default.</summary>
    public Func<bool, uint, ulong>? ConversionTime { get; set; }

    /// <summary>The conversions of ADC1 and ADC2 under way.</summary>
    public EngineTimers Conversions { get; } = new(2);

    /// <summary>A touch pad's reading (pads 1 to 14 are GPIO1 to GPIO14): larger the more capacitance a finger adds.
    /// </summary>
    public Func<int, uint> TouchReading { get; set; } = _ => TouchUntouched;

    /// <summary>The reading of an untouched pad, which is also the benchmark the sensor reports.</summary>
    public const uint TouchUntouched = 20_000;

    /// <summary>The pads whose readings exceed the benchmark by more than their thresholds (SENS_SAR_TOUCH_THRES1 to
    /// 14, bits 0 to 21).</summary>
    uint TouchActive
    {
        get
        {
            uint active = 0;
            for (int pad = 1; 14 >= pad; ++pad)
                if (TouchExceeds(pad, Ram.Read(0x864 + 4 * (uint)(pad - 1)) & 0x3F_FFFF)) active |= 1u << pad;
            return active;
        }
    }

    bool TouchExceeds(int pad, uint threshold) => TouchReading(pad) > TouchUntouched + (ulong)threshold;

    /// <summary>RTC_CNTL_TOUCH_SLP_THRES TOUCH_SLP_PAD (bits 27 to 31): the sleep pad, 1 to 14, or another value for
    /// none.</summary>
    int SleepPad => (int)(Ram.Read(0x114) >> 27);

    /// <summary>The touch scan's timer is on (RTC_CNTL_TOUCH_CTRL2 TOUCH_SLP_TIMER_EN).</summary>
    bool TouchTimerOn => 0 != (Ram.Read(0x10C) & (1u << 13));

    /// <summary>Slow-clock cycles between scans (RTC_CNTL_TOUCH_CTRL1 TOUCH_SLEEP_CYCLES), at least 1.</summary>
    ulong TouchPeriod => Math.Max(1u, Ram.Read(0x108) & 0xFFFF);

    /// <summary>A scan's results are wanted now: a touch interrupt is enabled, or a sleeping chip may wake by touch.
    /// </summary>
    bool TouchWatched => 0 != (Ram.Read(0x40) & IntTouchAll) || 0 != (Ram.Read(0x8EC) & CocpuTouchAll)
        || (Sleeping && 0 != ((Ram.Read(0x3C) >> 15) & WakeTouch));

    /// <summary>
    /// One scan of the pads in TOUCH_SCAN_PAD_MAP (bits 10 to 24 of RTC_CNTL_TOUCH_SCAN_CTRL): raises the touch
    /// interrupts, records the last pad measured, and wakes a sleeping chip whose touch wakeup source fired.
    /// </summary>
    void TouchScan()
    {
        touchMeasured = true;
        uint map = (Ram.Read(0x110) >> 10) & 0x7FFE;
        uint active = TouchActive & map;
        uint interrupts = IntTouchDone | IntTouchScanDone, cocpu = CocpuTouchDone | CocpuTouchScanDone;
        if (0 != (active & ~touchActivePrevious))
        {
            interrupts |= IntTouchActive;
            cocpu |= CocpuTouchActive;
        }
        if (0 != (touchActivePrevious & ~active))
        {
            interrupts |= IntTouchInactive;
            cocpu |= CocpuTouchInactive;
        }
        touchActivePrevious = active;
        if (0 != map) touchCurrent = (uint)(31 - System.Numerics.BitOperations.LeadingZeroCount(map));
        Ram.Set(0x44, Ram.Read(0x44) | interrupts);
        cocpuInterruptRaw |= cocpu;
        if (!Sleeping || 0 == ((Ram.Read(0x3C) >> 15) & WakeTouch)) return;
        int sleepPad = SleepPad;
        int waking = 0;
        if (1 <= sleepPad && 14 >= sleepPad && TouchExceeds(sleepPad, Ram.Read(0x114) & 0x3F_FFFF)) waking = sleepPad;
        // RTC_CNTL_PWC PD_EN (bit 20) powers the RTC peripherals down in sleep: then only the sleep pad wakes.
        else if (0 != active && 0 == (Ram.Read(0x88) & (1u << 20)))
            waking = System.Numerics.BitOperations.TrailingZeroCount(active);
        if (0 == waking) return;
        touchCurrent = (uint)waking;
        EndSleep(WakeTouch);
    }

    /// <summary>
    /// Records the RTC GPIO interrupts (RTC_GPIO_PINn INT_TYPE, bits 7 to 9) that the pads' levels raise: edges since
    /// the last call, and levels that hold.
    /// </summary>
    void UpdateRtcGpioInterrupts()
    {
        uint levels = RtcPadLevels();
        uint previous = rtcPadPrevious ?? levels;
        rtcPadPrevious = levels;
        for (int pad = 0; 22 > pad; ++pad)
        {
            uint bit = 1u << pad;
            bool now = 0 != (levels & bit), before = 0 != (previous & bit);
            bool raised = ((Ram.Read(0x428 + 4 * (uint)pad) >> 7) & 7) switch
            {
                1 => now && !before,
                2 => !now && before,
                3 => now != before,
                4 => !now,
                5 => now,
                _ => false,
            };
            if (raised) rtcGpioStatus |= bit;
        }
    }

    /// <summary>The ULP-RISC-V core's peripheral interrupt line.</summary>
    bool CoprocessorInterrupt => 0 != (cocpuInterruptRaw & Ram.Read(0x8EC)) || 0 != rtcGpioStatus;

    /// <summary>The die temperature in °C that the temperature sensor measures.</summary>
    public double DieTemperature { get; set; } = 30;

    /// <summary>
    /// SENS_SAR_TSENS_CTRL's TSENS_OUT for <see cref="DieTemperature"/>: ESP-IDF computes 0.4386 x code - 27.88 x
    /// offset - 20.52 °C (temperature_sensor_ll.h), and the code here assumes the DAC offset 0 of its default range,
    /// -10 to 80 °C. The code is rounded up, so that ESP-IDF's whole degrees match the set temperature.
    /// </summary>
    uint TemperatureCode => (uint)Math.Clamp(Math.Ceiling((DieTemperature + 20.52) / 0.4386), 0, 255);

    /// <summary>A reset the program requested (software or watchdog), with its cause, not yet carried out.</summary>
    public uint? ResetRequest { get; set; }

    /// <summary>The level of a GPIO, for the sleep wakeup sources.</summary>
    public Func<int, bool> PinLevel { get; set; } = _ => true;

    /// <summary>A pin whose GPIO interrupt wakes the chip from light sleep (GPIO_PINn_WAKEUP_ENABLE), and the level
    /// that wakes it; null for a pin that does not.</summary>
    public Func<int, bool?> PinWakeLevel { get; set; } = _ => null;

    /// <summary>The chip sleeps (the program set SLEEP_EN): the cores and the digital peripherals' clocks stop until a
    /// wakeup source fires.</summary>
    public bool Sleeping { get; private set; }

    /// <summary>The chip is in deep sleep: waking resets it with cause DEEPSLEEP_RESET.</summary>
    public bool DeepSleep { get; private set; }

    ulong? wakeTime;

    /// <summary>
    /// SLEEP_EN (RTC_CNTL_STATE0 bit 31) starts a sleep: a deep sleep when DIG_PWC's DG_WRAP_PD_EN (bit 31) powers the
    /// digital domain down, else a light sleep. The wakeup sources modeled are the RTC timer (SLP_TIMER0 and 1, with
    /// MAIN_TIMER_ALARM_EN), EXT0 (the RTC GPIO RTC_IO_EXT_WAKEUP0 selects, at the level EXT_WAKEUP_CONF bit 30 gives),
    /// EXT1 (the RTC GPIOs EXT_WAKEUP1 selects: any high, or all low, by EXT_WAKEUP_CONF bit 31), in light sleep the
    /// GPIOs with wakeup enabled, the touch pads at each scan (see the class summary), and the ULP coprocessors. A
    /// source other than touch that has already fired wakes the chip at once.
    /// </summary>
    void StartSleep()
    {
        DeepSleep = 0 != (Ram.Read(0x90) & (1u << 31));
        Sleeping = true;
        wakeCause = 0;
        runsAgainAt = null;
        uint enables = Ram.Read(0x3C) >> 15;
        wakeTime = null;
        if (0 != (enables & WakeTimer) && 0 != (Ram.Read(0x08) & (1u << 16)))
            wakeTime = Ram.Read(0x04) | (ulong)(Ram.Read(0x08) & 0xFFFF) << 32;
        CheckWake();
    }

    void CheckWake()
    {
        if (!Sleeping || null != runsAgainAt) return;
        uint enables = Ram.Read(0x3C) >> 15;
        uint cause = 0;
        if (wakeTime is ulong t && slowTicks >= t) cause |= WakeTimer;
        if (0 != (enables & WakeExt0))
        {
            int pin = (int)(Ram.Read(0x4DC) >> 27);
            if (PinLevel(pin) == (0 != (Ram.Read(0x64) & (1u << 30)))) cause |= WakeExt0;
        }
        uint pins = Ram.Read(0xE0) & 0x3F_FFFF;
        if (0 != (enables & WakeExt1) && 0 != pins)
        {
            bool anyHigh = 0 != (Ram.Read(0x64) & (1u << 31));
            uint high = 0;
            for (int pin = 0; 22 > pin; ++pin)
                if (0 != (pins & (1u << pin)) && PinLevel(pin)) high |= 1u << pin;
            if (anyHigh ? 0 != high : 0 == high)
            {
                cause |= WakeExt1;
                Ram.Set(0xE4, anyHigh ? high : pins);
            }
        }
        if (!DeepSleep && 0 != (enables & WakeGpio))
            for (int pin = 0; Gpio.Pins > pin; ++pin)
                if (PinWakeLevel(pin) is bool level && level == PinLevel(pin)) cause |= WakeGpio;
        if (0 == cause) return;
        EndSleep(cause);
    }

    // The wakeup under way: its cause, and when the chip runs again.
    uint wakeCause;
    ulong? runsAgainAt;

    /// <summary>The slow clock's cycles from a wakeup until the chip runs, for its clocks (RTC_CNTL_TIMER1's CK8M_WAIT, XTL_BUF_WAIT,
    /// and PLL_BUF_WAIT) and its power domains (the pairs of a wait and a power-up time in TIMER3, TIMER4, and TIMER6). A
    /// Feather ESP32-S3 TFT took their sum (tools/measurements/s3_sleep).</summary>
    ulong WakeCycles
    {
        get
        {
            uint clocks = Ram.Read(0x1C);
            ulong cycles = (clocks >> 6 & 0xFF) + (clocks >> 14 & 0x3FF) + (clocks >> 24);
            foreach (uint domains in new[] { Ram.Read(0x24), Ram.Read(0x28), Ram.Read(0x30) })
                cycles += (domains & 0x1FF) + (domains >> 9 & 0x7F) + (domains >> 16 & 0x1FF) + (domains >> 25);
            return cycles;
        }
    }

    void EndSleep(uint cause)
    {
        wakeTime = null;
        wakeCause |= cause;
        runsAgainAt ??= slowTicks + WakeCycles;
        if (runsAgainAt <= slowTicks) Run();
    }

    void Run()
    {
        Sleeping = false;
        runsAgainAt = null;
        Ram.Set(0x130, wakeCause);
        if (DeepSleep) RequestReset(ResetDeepSleep);
        // SLP_WAKEUP_INT_RAW.
        else Ram.Set(0x44, Ram.Read(0x44) | 1);
    }

    // The RTC I2C controller, as ESP-IDF's ulp_riscv_i2c drives it: a byte at a time.
    uint rtcI2cInterrupt, rtcI2cData;
    UBoardSim.Components.II2cDevice? rtcI2cDevice;
    int rtcI2cBytesLeft;
    bool rtcI2cWriting, rtcI2cWaitingForData;
    const uint RtcI2cRxData = 1u << 6, RtcI2cTxData = 1u << 7, RtcI2cAckError = 1u << 5, RtcI2cComplete = 1u << 3;

    /// <summary>
    /// SENS_SAR_I2C_CTRL: the slave address (bits 0 to 7), the register (bits 11 to 18), the byte to write (bits 19 to
    /// 26), write (bit 27), and START (bit 28). START sends the address and the register; a read then delivers the
    /// bytes the READ commands from RTC_I2C_CMD2 on count, one at a time in RTC_I2C_DATA with RX_DATA; a write sends
    /// the bytes RTC_I2C_CMD0's WRITE counts past the address and register, each when the program has cleared TX_DATA
    /// and written the next one. A device that does not acknowledge raises ACK_ERR.
    /// </summary>
    void WriteRtcI2cControl(uint value)
    {
        bool starting = 0 == (Ram.Read(0x858) & (1u << 28)) && 0 != (value & (1u << 28));
        Ram.Set(0x858, value);
        if (starting)
        {
            rtcI2cDevice?.Stop();
            byte address = (byte)(value & 0x7F);
            rtcI2cDevice = I2cDevices().FirstOrDefault(d => address == d.Address);
            rtcI2cWriting = 0 != (value & (1u << 27));
            if (null == rtcI2cDevice || !rtcI2cDevice.Connect(false) || !rtcI2cDevice.Write((byte)(value >> 11)))
            {
                rtcI2cInterrupt |= RtcI2cAckError;
                rtcI2cDevice = null;
                return;
            }
            if (rtcI2cWriting)
            {
                rtcI2cBytesLeft = (int)(Ram.Read(0xC38) & 0xFF) - 2;
                SendRtcI2cByte((byte)(value >> 19));
            }
            else
            {
                rtcI2cBytesLeft = 0;
                for (uint command = 0xC40; 0xC74 >= command; command += 4)
                {
                    uint word = Ram.Read(command);
                    if (2 == ((word >> 11) & 7)) rtcI2cBytesLeft += (int)(word & 0xFF);
                }
                rtcI2cDevice.Stop();
                if (!rtcI2cDevice.Connect(true))
                {
                    rtcI2cInterrupt |= RtcI2cAckError;
                    rtcI2cDevice = null;
                    return;
                }
                ReceiveRtcI2cByte();
            }
        }
        else if (rtcI2cWaitingForData && null != rtcI2cDevice)
        {
            rtcI2cWaitingForData = false;
            SendRtcI2cByte((byte)(value >> 19));
        }
    }

    void SendRtcI2cByte(byte data)
    {
        if (0 >= rtcI2cBytesLeft || null == rtcI2cDevice) return;
        if (!rtcI2cDevice.Write(data)) rtcI2cInterrupt |= RtcI2cAckError;
        --rtcI2cBytesLeft;
        rtcI2cInterrupt |= RtcI2cTxData;
        if (0 == rtcI2cBytesLeft) FinishRtcI2c();
    }

    void ReceiveRtcI2cByte()
    {
        if (0 >= rtcI2cBytesLeft || null == rtcI2cDevice) return;
        --rtcI2cBytesLeft;
        rtcI2cData = rtcI2cDevice.Read(0 < rtcI2cBytesLeft);
        rtcI2cInterrupt |= RtcI2cRxData;
        if (0 == rtcI2cBytesLeft) FinishRtcI2c();
    }

    void FinishRtcI2c()
    {
        rtcI2cDevice?.Stop();
        rtcI2cDevice = null;
        rtcI2cInterrupt |= RtcI2cComplete;
    }

    void ClearRtcI2c(uint bits)
    {
        rtcI2cInterrupt &= ~bits;
        if (0 != (bits & RtcI2cRxData) && 0 < rtcI2cBytesLeft && !rtcI2cWriting) ReceiveRtcI2cByte();
        if (0 != (bits & RtcI2cTxData) && 0 < rtcI2cBytesLeft && rtcI2cWriting) rtcI2cWaitingForData = true;
    }

    /// <summary>Applies the RTC GPIO controller's drive again, for new GPIO registers after a chip reset.</summary>
    public void ReapplyRtcGpio() => RtcGpioDrive?.Invoke(rtcGpioEnable, rtcGpioOutput);

    uint RtcPadLevels()
    {
        uint levels = 0;
        for (int pad = 0; 22 > pad; ++pad)
            if (PinLevel(pad)) levels |= 1u << pad;
        return levels;
    }

    /// <summary>RTC_GPIO_OUT, its W1TS and W1TC, RTC_GPIO_ENABLE, and its W1TS and W1TC (pads in bits 10 to 31).
    /// </summary>
    void WriteRtcGpio(uint offset, uint pads)
    {
        pads &= 0x3F_FFFF;
        switch (offset)
        {
            case 0x400: rtcGpioOutput = pads; break;
            case 0x404: rtcGpioOutput |= pads; break;
            case 0x408: rtcGpioOutput &= ~pads; break;
            case 0x40C: rtcGpioEnable = pads; break;
            case 0x410: rtcGpioEnable |= pads; break;
            case 0x414: rtcGpioEnable &= ~pads; break;
            default: return;
        }
        RtcGpioDrive?.Invoke(rtcGpioEnable, rtcGpioOutput);
    }

    /// <summary>A pin's level changed: a sleeping chip checks its wakeup sources.</summary>
    public void PinChanged()
    {
        UpdateRtcGpioInterrupts();
        CheckWake();
    }

    /// <summary>
    /// A reset other than power-on: the RTC domain keeps its registers, memory, and time, and records the new reset
    /// cause. Pending requests and sleep end.
    /// </summary>
    public void ChipReset(uint cause)
    {
        ResetRequest = null;
        Sleeping = false;
        DeepSleep = false;
        wakeTime = runsAgainAt = null;
        Ram.Set(0x38, ResetStateFlags | cause | cause << 6);
    }

    public override ulong? NextDeadline
    {
        get
        {
            ulong? best = Sleeping && (runsAgainAt ?? wakeTime) is ulong t ? (t > slowTicks ? t - slowTicks : 0) : null;
            if (Ulp.Running) return 1;
            if (TouchTimerOn && TouchWatched)
            {
                ulong period = TouchPeriod;
                ulong touch = touchElapsed >= period ? 1 : period - touchElapsed;
                best = null == best ? touch : Math.Min(best.Value, touch);
            }
            if (0 != (Ram.Read(0xFC) & (1u << 31)))
            {
                ulong ulp = ulpNextStart is ulong start ? (start > slowTicks ? start - slowTicks : 1) : 1;
                best = null == best ? ulp : Math.Min(best.Value, ulp);
            }
            return best;
        }
    }

    public RtcControl()
    {
        Ram.Set(0x38, 1 | (1u << 6));
        Ram.Set(0x1FC, 0x0200_7270);
        Ram.Set(WatchdogBase + 0x18, 0x50D8_3AA1);
        Ulp.ReadRegister = Read;
        Ulp.WriteRegister = (offset, value) => Write(offset, value);
        Ulp.Wake = () => CoprocessorWake(WakeUlp, 1u << 5);
        Ulp.Trap = () => CoprocessorWake(WakeCoprocessorTrap, 1u << 17);
        Ulp.TemperatureCode = () => TemperatureCode;
        Ulp.I2cDevices = () => I2cDevices();
        Ulp.PeripheralInterrupt = () => CoprocessorInterrupt;
        // RTC_CNTL_TOUCH_SLP_THRES: TOUCH_SLP_PAD resets to 15, no pad.
        Ram.Set(0x114, 15u << 27);
        // SENS_SAR_ATTEN1 and SENS_SAR_ATTEN2: 2 bits a channel.
        Ulp.AdcCode = (unit, channel) => AdcCode(PinVolts(channel + (0 == unit ? 1 : 11)),
            (Ram.Read(0 == unit ? 0x814u : 0x838u) >> (2 * channel)) & 3, 1 == unit);
    }

    /// <summary>
    /// A coprocessor wakes the chip (the ULP-FSM's WAKE, the ULP-RISC-V writing RTC_CNTL_STATE0 SW_CPU_INT, or its
    /// trap): a sleeping chip wakes if that source is enabled (RTC_ULP_TRIG_EN, RTC_COCPU_TRIG_EN, or
    /// RTC_COCPU_TRAP_TRIG_EN); otherwise the interrupt (ULP_CP, COCPU, or COCPU_TRAP) is raised.
    /// </summary>
    void CoprocessorWake(uint source, uint interrupt)
    {
        if (Sleeping && 0 != ((Ram.Read(0x3C) >> 15) & source)) EndSleep(source);
        else Ram.Set(0x44, Ram.Read(0x44) | interrupt);
    }

    /// <summary>
    /// The ULP timer (ULP_CP_TIMER SLP_TIMER_EN) starts the coprocessor COCPU_SEL picks (1 the FSM at ULP_CP_PC_INIT,
    /// 0 the RISC-V core), at once and again ULP_CP_TIMER_SLP_CYCLE slow-clock cycles after each halt: the FSM's HALT,
    /// or the RISC-V core setting COCPU_DONE.
    /// </summary>
    void RunCoprocessor(ulong ticks)
    {
        bool enabled = 0 != (Ram.Read(0xFC) & (1u << 31));
        if (!enabled)
        {
            ulpNextStart = null;
            return;
        }
        ulpNextStart ??= slowTicks;
        if (!Ulp.Running && ulpNextStart <= slowTicks)
        {
            bool riscV = 0 == (Ram.Read(0x104) & (1u << 23));
            if (riscV) Ram.Set(0x104, Ram.Read(0x104) & ~(1u << 25));
            Ulp.Start(riscV, Ram.Read(0xFC) & 0x7FF);
            ulpNextStart = null;
        }
        if (Ulp.Running) Ulp.Run((double)ticks * Ulp.ClockHz / SlowClockHz);
        if (!Ulp.Running && null == ulpNextStart) ulpNextStart = slowTicks + (Ram.Read(0x134) >> 8);
    }

    /// <summary>Whether software stalls a core: RTC_CNTL_OPTIONS0's SW_STALL C0 field holds 2 and RTC_CNTL_SW_CPU_STALL's C1
    /// field 0x21, as ESP-IDF's esp_cpu_stall writes them for the other core at a panic or a restart.</summary>
    public bool Stalled(int core)
    {
        uint first = Ram.Read(0x00) >> (0 == core ? 2 : 0) & 3, second = Ram.Read(0xBC) >> (0 == core ? 26 : 20) & 0x3F;
        return 2 == first && 0x21 == second;
    }

    /// <summary>Lets both cores run, as a reset of the cores does.</summary>
    public void ReleaseStalls()
    {
        Ram.Set(0x00, Ram.Read(0x00) & ~0xFu);
        Ram.Set(0xBC, Ram.Read(0xBC) & 0x000F_FFFF);
    }

    /// <summary>Records a reset request; the first one stands until the chip carries it out.</summary>
    public void RequestReset(uint cause) => ResetRequest ??= cause;

    public override ClockDomain? Clock => ClockDomain.RtcSlow;

    public override void Tick(ulong ticks)
    {
        slowTicks += ticks;
        bool sleeping = Sleeping;
        if (Sleeping && null != wakeTime) CheckWake();
        if (runsAgainAt <= slowTicks) Run();
        if (TouchTimerOn)
        {
            touchElapsed += ticks;
            ulong period = TouchPeriod;
            if (touchElapsed >= period)
            {
                touchElapsed %= period;
                TouchScan();
            }
        }
        else touchElapsed = 0;
        RunCoprocessor(ticks);
        uint conf0 = Ram.Read(WatchdogBase);
        // WDT_EN (bit 31) and WDT_PAUSE_IN_SLP (bit 9).
        if (0 == (conf0 & (1u << 31)) || (sleeping && 0 != (conf0 & 1u << 9))) return;
        watchdogCount += ticks;
        while (4 > watchdogStage)
        {
            ulong timeout = Ram.Read(WatchdogBase + 4 + 4 * (uint)watchdogStage);
            uint action = (conf0 >> (28 - 3 * watchdogStage)) & 7;
            if (0 == action)
            {
                ++watchdogStage;
                continue;
            }
            if (watchdogCount < timeout) break;
            watchdogCount = 0;
            ++watchdogStage;
            switch (action)
            {
                case 1: Ram.Set(0x44, Ram.Read(0x44) | (1u << 3)); break;
                case 2: RequestReset(ResetRtcWatchdogCpu); break;
                case 3: RequestReset(ResetRtcWatchdogSystem); break;
                case 4: RequestReset(ResetRtcWatchdogRtc); break;
            }
            if (null != ResetRequest) break;
        }
        if (4 <= watchdogStage) watchdogStage = 0;
    }

    public override uint Read(uint offset) => offset switch
    {
        0x10 => (uint)timeLatch,
        0x14 => (uint)(timeLatch >> 32),
        // TIME_UPDATE is a command.
        0xC => Ram.Read(offset) & ~(1u << 31),
        // RTC_CNTL_INT_ST.
        0x48 => Ram.Read(0x44) & Ram.Read(0x40),
        0x400 => rtcGpioOutput << 10,
        0x40C => rtcGpioEnable << 10,
        // RTC_GPIO_IN: the pads' levels in bits 10 to 31.
        0x424 => RtcPadLevels() << 10,
        // RTC_GPIO_STATUS: the pads' interrupts in bits 10 to 31.
        0x418 => rtcGpioStatus << 10,
        // SENS_SAR_TOUCH_STATUS0: TOUCH_SCAN_CURR (bits 22 to 25).
        0x8A0 => (Ram.Read(offset) & ~(0xFu << 22)) | touchCurrent << 22,
        // SENS_SAR_TOUCH_SLP_STATUS: the sleep pad's reading, or its benchmark when TOUCH_DATA_SEL is 2.
        0x8DC => 1 <= SleepPad && 14 >= SleepPad
            ? 2 == ((Ram.Read(0x85C) >> 16) & 3) ? TouchUntouched : TouchReading(SleepPad) : 0,
        // SENS_SAR_COCPU_INT_RAW and SENS_SAR_COCPU_INT_ST.
        0x8E8 => cocpuInterruptRaw,
        0x8F0 => cocpuInterruptRaw & Ram.Read(0x8EC),
        // RTC_I2C_INT_ST, RTC_I2C_INT_RAW, and RTC_I2C_DATA.
        0xC28 => rtcI2cInterrupt,
        0xC2C => rtcI2cInterrupt & Ram.Read(0xC30),
        0xC34 => rtcI2cData,
        // SENS_SAR_TSENS_CTRL: the reading, with TSENS_READY (bit 8), while TSENS_POWER_UP (bit 22) is set.
        0x850 => Ram.Read(offset) & ~0x1FFu | (0 != (Ram.Read(offset) & 1u << 22) ? 1u << 8 | TemperatureCode : 0),
        // SENS_SAR_TOUCH_CONF: TOUCH_DENOISE_END (bit 18).
        0x85C => Ram.Read(offset) | 1u << 18,
        // SENS_SAR_TOUCH_CHN_ST: TOUCH_MEAS_DONE (bit 31) and the active pads.
        0x89C => (touchMeasured ? 1u << 31 : 0) | TouchActive,
        // SENS_SAR_TOUCH_STATUS1 to 14: the pad's reading, or its benchmark when TOUCH_DATA_SEL (SENS_SAR_TOUCH_CONF
        // bits 16 and 17) is 2.
        >= 0x8A4 and <= 0x8D8 => 2 == ((Ram.Read(0x85C) >> 16) & 3) ? TouchUntouched : TouchReading((int)(offset - 0x8A4) / 4 + 1),
        _ => Ram.Read(offset),
    };

    public override WriteEffect Write(uint offset, uint value)
    {
        if (0x18 == offset)
        {
            Ram.Set(offset, value & ~(7u << 29 | 1u));
            // SW_CPU_INT (bit 0): the ULP-RISC-V wakes the main CPU.
            if (0 != (value & 1)) CoprocessorWake(WakeCoprocessor, 1u << 13);
            if (0 != (value & (1u << 31))) StartSleep();
        }
        else if (0x104 == offset)
        {
            // COCPU_SW_INT_TRIGGER (bit 26, write-only) raises the software interrupt in SENS_SAR_COCPU_INT_RAW.
            if (0 != (value & (1u << 26))) cocpuInterruptRaw |= CocpuSoftware;
            value &= ~(1u << 26);
            Ram.Set(offset, value);
            // COCPU_DONE (bit 25) set by the ULP-RISC-V halts it.
            if (0 != (value & (1u << 25)) && Ulp.RiscV) Ulp.Halt();
        }
        else if (0xFC == offset)
        {
            bool starting = 0 == (Ram.Read(offset) & (1u << 31)) && 0 != (value & (1u << 31));
            Ram.Set(offset, value);
            if (starting) ulpNextStart = slowTicks;
            if (0 == (value & (1u << 31)) && !Ulp.Running) ulpNextStart = null;
        }
        else if (0x400 <= offset && 0x414 >= offset) WriteRtcGpio(offset, value >> 10);
        // RTC_GPIO_STATUS, its W1TS, and its W1TC; level interrupts that still hold are raised again.
        else if (0x418 <= offset && 0x420 >= offset)
        {
            uint pads = (value >> 10) & 0x3F_FFFF;
            rtcGpioStatus = 0x418 == offset ? pads : 0x41C == offset ? rtcGpioStatus | pads : rtcGpioStatus & ~pads;
            UpdateRtcGpioInterrupts();
        }
        // RTC_GPIO_PIN0 to PIN21.
        else if (0x428 <= offset && 0x47C >= offset)
        {
            Ram.Set(offset, value);
            UpdateRtcGpioInterrupts();
        }
        // RTC_CNTL_INT_ENA_W1TS and W1TC.
        else if (0x138 == offset) Ram.Set(0x40, Ram.Read(0x40) | value);
        else if (0x13C == offset) Ram.Set(0x40, Ram.Read(0x40) & ~value);
        // RTC_CNTL_TOUCH_CTRL2: TOUCH_START_EN (bit 15) set starts one scan.
        else if (0x10C == offset)
        {
            bool start = 0 == (Ram.Read(offset) & (1u << 15)) && 0 != (value & (1u << 15));
            Ram.Set(offset, value);
            if (start) TouchScan();
        }
        // SENS_SAR_COCPU_INT_CLR, INT_ENA_W1TS, and INT_ENA_W1TC.
        else if (0x8F4 == offset) cocpuInterruptRaw &= ~value;
        else if (0x90C == offset) Ram.Set(0x8EC, Ram.Read(0x8EC) | value);
        else if (0x910 == offset) Ram.Set(0x8EC, Ram.Read(0x8EC) & ~value);
        else if (0x858 == offset) WriteRtcI2cControl(value);
        else if (0xC24 == offset) ClearRtcI2c(value);
        // INT_CLR.
        else if (0x4C == offset) Ram.Set(0x44, Ram.Read(0x44) & ~value);
        else if (0 == offset)
        {
            if (0 != (value & (1u << 31))) RequestReset(ResetSoftwareSystem);
            else if (0 != (value & (1u << 5))) RequestReset(ResetSoftwareCpu);
            Ram.Set(offset, value & ~((1u << 31) | (1u << 5)));
        }
        // RTC_CNTL_DIG_ISO: CLR_DG_PAD_AUTOHOLD (bit 10) is a command.
        else if (0x94 == offset) Ram.Set(offset, value & ~(1u << 10));
        else if (0xC == offset)
        {
            if (0 != (value & (1u << 31))) timeLatch = slowTicks;
            Ram.Set(offset, value);
        }
        else if (WatchdogBase + 0x18 == offset)
        {
            watchdogUnlocked = 0x50D8_3AA1 == value;
            Ram.Set(offset, value);
        }
        else if (WatchdogBase <= offset && WatchdogBase + 0x10 >= offset)
        {
            if (watchdogUnlocked)
            {
                if (WatchdogBase == offset && 0 != ((value ^ Ram.Read(WatchdogBase)) & (1u << 31)))
                {
                    watchdogCount = 0;
                    watchdogStage = 0;
                }
                Ram.Set(offset, value);
            }
        }
        else if (WatchdogBase + 0x14 == offset)
        {
            if (watchdogUnlocked && 0 != (value & (1u << 31)))
            {
                watchdogCount = 0;
                watchdogStage = 0;
            }
        }
        // SENS_SAR_MEAS1_CTRL2 and SENS_SAR_MEAS2_CTRL2, with the attenuations in SENS_SAR_ATTEN1 and SENS_SAR_ATTEN2.
        // A conversion that starts raises SARADC1 or SARADC2 in SENS_SAR_COCPU_INT_RAW.
        else if (0x80C == offset || 0x830 == offset)
        {
            bool adc2 = 0x830 == offset;
            uint previous = Ram.Read(offset);
            uint measured = SarAdc.Measure(previous, value, Ram.Read(adc2 ? 0x838u : 0x814u), adc2, PinVolts, AdcCode);
            Ram.Set(offset, measured);
            if (0 == (previous & (1u << 17)) && 0 != (value & (1u << 17)))
            {
                // MEAS_DONE_SAR (bit 16) and the code in bits 0 to 15 come when the conversion is over.
                const uint Result = 0x1_FFFF;
                Ram.Set(offset, measured & ~Result | previous & Result & 0xFFFF);
                Conversions.Timers[adc2 ? 1 : 0].Start(ConversionTime?.Invoke(adc2, Ram.Read(adc2 ? 0x824u : 0x800u) & 0xFF) ?? 0, () =>
                {
                    Ram.Set(offset, Ram.Read(offset) & ~Result | measured & Result);
                    cocpuInterruptRaw |= adc2 ? CocpuSaradc2 : CocpuSaradc1;
                });
            }
        }
        else Ram.Set(offset, value);
        return WriteEffect.None;
    }

    /// <summary>The cause the ROM prints for a reset.</summary>
    public static string ResetCauseName(uint cause) => cause switch
    {
        1 => "POWERON", 3 => "RTC_SW_SYS_RESET", 5 => "DEEPSLEEP", 7 => "TG0WDT_SYS_RESET", 8 => "TG1WDT_SYS_RESET",
        9 => "RTCWDT_SYS_RESET", 11 => "TG0WDT_CPU_RESET", 12 => "RTC_SW_CPU_RESET", 13 => "RTCWDT_CPU_RESET",
        15 => "RTCWDT_BROWN_OUT_RESET", 16 => "RTCWDT_RTC_RESET", 17 => "TG1WDT_CPU_RESET", 18 => "SUPER_WDT_RESET",
        _ => "?",
    };
}
