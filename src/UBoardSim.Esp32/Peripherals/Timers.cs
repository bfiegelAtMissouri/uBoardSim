// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp-periph/src/systimer.rs, timg.rs, rtc_cntl.rs), Copyright (c) 2026 Joakim Eriksson, Alice,
// and Mattia Fiumara, MIT License.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The system timer: two 52-bit units counting at 16 MHz and three comparators, each a one-shot alarm armed by its LOAD
/// register (it fires once the unit reaches the target, also when armed behind it) or periodic.
/// </summary>
public sealed class Systimer : IEspDevice
{
    const ulong UnitMask = (1ul << 52) - 1;
    uint conf = 0x4600_0000;
    readonly ulong[] unit = new ulong[2];
    readonly ulong[] unitLatch = new ulong[2];
    readonly ulong[] load = new ulong[2];
    readonly ulong[] target = new ulong[3];
    readonly uint[] targetConf = new uint[3];
    readonly ulong[] periodStart = new ulong[3];
    readonly bool[] armed = new bool[3];
    uint interruptEnable;
    uint interruptRaw;

    public ClockDomain? Clock => ClockDomain.Systimer;

    public void Tick(ulong ticks)
    {
        for (int u = 0; 2 > u; ++u)
            if (0 != (conf & (1u << (30 - u)))) unit[u] = (unit[u] + ticks) & UnitMask;
        for (int t = 0; 3 > t; ++t)
        {
            if (0 == (conf & (1u << (24 - t)))) continue;
            ulong now = unit[(int)(targetConf[t] >> 31)];
            if (0 != (targetConf[t] & (1u << 30)))
            {
                ulong period = targetConf[t] & 0x03FF_FFFF;
                ulong elapsed = now - periodStart[t];
                if (0 < period && elapsed >= period)
                {
                    periodStart[t] = now - elapsed % period;
                    interruptRaw |= 1u << t;
                }
            }
            else if (armed[t] && now >= target[t])
            {
                armed[t] = false;
                interruptRaw |= 1u << t;
            }
        }
    }

    public ulong? NextDeadline
    {
        get
        {
            ulong? best = null;
            for (int t = 0; 3 > t; ++t)
            {
                if (0 == (conf & (1u << (24 - t)))) continue;
                int u = (int)(targetConf[t] >> 31);
                if (0 == (conf & (1u << (30 - u)))) continue;
                ulong now = unit[u];
                ulong ticks;
                if (0 != (targetConf[t] & (1u << 30)))
                {
                    ulong period = targetConf[t] & 0x03FF_FFFF;
                    if (0 == period) continue;
                    ulong elapsed = now - periodStart[t];
                    ticks = elapsed >= period ? 0 : period - elapsed;
                }
                else if (armed[t]) ticks = target[t] > now ? target[t] - now : 0;
                else continue;
                best = null == best ? ticks : Math.Min(best.Value, ticks);
            }
            return best;
        }
    }

    static uint High(ulong v) => (uint)(v >> 32);

    static ulong WithHigh(ulong v, uint high) => (v & 0xFFFF_FFFF) | ((ulong)(high & 0xFFFFF) << 32);

    static ulong WithLow(ulong v, uint low) => (v & ~0xFFFF_FFFFul) | low;

    public uint Read(uint offset) => offset switch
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
        0x74 => (uint)target[0], 0x78 => High(target[0]),
        0x7C => (uint)target[1], 0x80 => High(target[1]),
        0x84 => (uint)target[2], 0x88 => High(target[2]),
        0xFC => 0x0200_6171,
        _ => 0,
    };

    public WriteEffect Write(uint offset, uint value)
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
            case 0x34: case 0x38: case 0x3C: targetConf[(offset - 0x34) / 4] = value; break;
            case 0x50: case 0x54: case 0x58:
            {
                int t = (int)((offset - 0x50) / 4);
                periodStart[t] = unit[(int)(targetConf[t] >> 31)];
                armed[t] = true;
                break;
            }
            case 0x5C: unit[0] = load[0]; break;
            case 0x60: unit[1] = load[1]; break;
            case 0x64: interruptEnable = value & 7; break;
            case 0x6C: interruptRaw &= ~value; break;
        }
        return WriteEffect.None;
    }

    public ulong InterruptSources => interruptRaw & interruptEnable & 7;
}

/// <summary>A timer group: two 54-bit timers on the APB clock with a prescaler and an alarm, and the RTC slow clock
/// calibration register (always ready). The watchdog is not modeled.</summary>
public sealed class TimerGroup : IEspDevice
{
    const ulong WidthMask = (1ul << 54) - 1;
    const ulong XtalHz = 40_000_000;
    const ulong RtcSlowHz = 150_000;

    sealed class Timer
    {
        public uint Config = 0x6000_2000;
        public ulong Count, Latch, Alarm, Load, PrescaleTicks;

        static ulong Divisor(uint config) => ((config >> 13) & 0xFFFF) switch { 0 => 65536, 1 => 2, var d => d };

        public void Step(ulong apbTicks, Action onAlarm)
        {
            if (0 == (Config & (1u << 31))) return;
            ulong divisor = Divisor(Config);
            PrescaleTicks += apbTicks;
            bool increase = 0 != (Config & (1u << 30));
            ulong alarm = Alarm;
            bool reached = increase ? Count >= alarm : Count <= alarm;
            if (0 != (Config & (1u << 10)) && 0 == (Config & (1u << 29)) && reached)
            {
                onAlarm();
                Config &= ~(1u << 10);
            }
            if (PrescaleTicks < divisor) return;
            ulong steps = PrescaleTicks / divisor;
            PrescaleTicks %= divisor;
            ulong? Gap(ulong c)
            {
                ulong? d = increase ? (alarm >= c ? alarm - c : null) : (c >= alarm ? c - alarm : null);
                return 0 < d ? d : null;
            }
            if (0 != (Config & (1u << 10)) && Gap(Count) is ulong distance && distance <= steps)
            {
                onAlarm();
                steps -= distance;
                if (0 != (Config & (1u << 29)))
                {
                    Count = Load;
                    if (Gap(Load) is ulong period) steps %= period;
                }
                else
                {
                    Count = Alarm;
                    Config &= ~(1u << 10);
                }
            }
            Count = (increase ? Count + steps : Count - steps) & WidthMask;
        }

        public ulong? Deadline
        {
            get
            {
                if (0 == (Config & (1u << 31)) || 0 == (Config & (1u << 10))) return null;
                ulong divisor = Divisor(Config);
                bool oneShot = 0 == (Config & (1u << 29));
                ulong steps;
                if (0 != (Config & (1u << 30)))
                {
                    if (Count >= Alarm) return oneShot ? 0 : null;
                    steps = Alarm - Count;
                }
                else
                {
                    if (Count <= Alarm) return oneShot ? 0 : null;
                    steps = Count - Alarm;
                }
                ulong ticks = steps * divisor;
                return ticks > PrescaleTicks ? ticks - PrescaleTicks : 0;
            }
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
                case 0x0: Config = v; break;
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
    uint interruptRaw;
    uint interruptEnable;

    public ClockDomain? Clock => ClockDomain.Apb;

    public void Tick(ulong apbTicks)
    {
        for (int i = 0; 2 > i; ++i)
        {
            int bit = i;
            timers[i].Step(apbTicks, () => interruptRaw |= 1u << bit);
        }
    }

    public ulong? NextDeadline
    {
        get
        {
            ulong? a = timers[0].Deadline, b = timers[1].Deadline;
            if (null == a) return b;
            return null == b ? a : Math.Min(a.Value, b.Value);
        }
    }

    public uint Read(uint offset)
    {
        if (0x24 > offset) return timers[0].Read(offset);
        if (0x48 > offset) return timers[1].Read(offset - 0x24);
        return offset switch
        {
            0x68 => ram.Read(offset) | (1u << 15),
            0x6C => (uint)(((ram.Read(0x68) >> 16) & 0x7FFF) * XtalHz / RtcSlowHz) << 7,
            0x70 => interruptEnable,
            0x74 => interruptRaw,
            0x78 => interruptRaw & interruptEnable,
            0xF8 => 0x0200_6191,
            _ => ram.Read(offset),
        };
    }

    public WriteEffect Write(uint offset, uint value)
    {
        if (0x24 > offset) timers[0].Write(offset, value);
        else if (0x48 > offset) timers[1].Write(offset - 0x24, value);
        else if (0x70 == offset) interruptEnable = value;
        else if (0x7C == offset) interruptRaw &= ~value;
        else ram.Set(offset, value);
        return WriteEffect.None;
    }

    public ulong InterruptSources => interruptRaw & interruptEnable & 3;
}

/// <summary>
/// RTC_CNTL: the reset cause, the RTC slow clock time (latched by TIME_UPDATE), software resets, and the RTC watchdog
/// (WDTCONFIG0 to WDTWPROTECT at 0x98 to 0xB0), which ESP-IDF's esp_restart() arms before it waits to be reset. In the
/// SENS block at +0x800, the ADCs convert the voltages <see cref="PinVolts"/> gives (see <see cref="SarAdc"/>) and the
/// temperature sensor reads <see cref="DieTemperature"/>.
/// </summary>
public sealed class RtcControl : IEspDevice
{
    public const uint ResetPowerOn = 1, ResetSoftwareSystem = 3, ResetRtcWatchdogSystem = 9, ResetSoftwareCpu = 12,
        ResetRtcWatchdogCpu = 13, ResetRtcWatchdogRtc = 16;
    const uint WatchdogBase = 0x98;

    public readonly RegRam Ram = new();
    ulong slowTicks;
    ulong timeLatch;
    ulong watchdogCount;
    int watchdogStage;
    bool watchdogUnlocked;

    /// <summary>The voltage on a GPIO, for the ADCs. Pins nothing drives read 0 V.</summary>
    public Func<int, double> PinVolts { get; set; } = _ => 0;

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

    public RtcControl()
    {
        Ram.Set(0x38, 1 | (1u << 6));
        Ram.Set(0x74, 0);
    }

    void RequestReset(uint cause) => ResetRequest ??= cause;

    public ClockDomain? Clock => ClockDomain.RtcSlow;

    public void Tick(ulong ticks)
    {
        slowTicks += ticks;
        uint conf0 = Ram.Read(WatchdogBase);
        if (0 == (conf0 & (1u << 31))) return;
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

    public uint Read(uint offset) => offset switch
    {
        0x10 => (uint)timeLatch,
        0x14 => (uint)(timeLatch >> 32),
        0xC => Ram.Read(offset) | (1u << 30),
        0x1FC => 0x0200_7270,
        0x850 => (Ram.Read(offset) & ~0x1FFu) | (1u << 8) | TemperatureCode,
        _ => Ram.Read(offset),
    };

    public WriteEffect Write(uint offset, uint value)
    {
        if (0 == offset)
        {
            if (0 != (value & (1u << 31))) RequestReset(ResetSoftwareSystem);
            else if (0 != (value & (1u << 5))) RequestReset(ResetSoftwareCpu);
            Ram.Set(offset, value & ~((1u << 31) | (1u << 5)));
        }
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
        else if (0x80C == offset) Ram.Set(offset, SarAdc.Measure(Ram.Read(offset), value, Ram.Read(0x814), false, PinVolts));
        else if (0x830 == offset) Ram.Set(offset, SarAdc.Measure(Ram.Read(offset), value, Ram.Read(0x838), true, PinVolts));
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
