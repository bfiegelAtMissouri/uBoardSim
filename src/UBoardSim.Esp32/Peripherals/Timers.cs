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

/// <summary>A timer group: two 54-bit timers on the APB clock with a prescaler and an alarm, the main system watchdog
/// with its four stages (interrupt, CPU reset, or system reset; its flash boot mode is not modeled), and the RTC slow
/// clock calibration register (always ready).</summary>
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

    // The main system watchdog: WDTCONFIG0 (0x48) enables it (bit 31) and gives each stage's action (stage 0 in bits
    // 29 and 30 to stage 3 in bits 23 and 24: 1 interrupt, 2 CPU reset, 3 system reset); WDTCONFIG1 (0x4C) the clock
    // prescaler (bits 16 to 31); WDTCONFIG2 to 5 each stage's timeout in prescaled ticks. WDTFEED (0x60) restarts it
    // at stage 0, and WDTWPROTECT (0x64) must hold 0x50D83AA1 for the registers to take writes.
    const uint WatchdogKey = 0x50D8_3AA1;
    uint watchdogConfig0 = 0x0004_C000, watchdogConfig1 = 1u << 16, watchdogProtect;
    readonly uint[] watchdogHold = [26_000_000, 0x7FF_FFFF, 0xF_FFFF, 0xF_FFFF];
    ulong watchdogTicks;
    int watchdogStage;

    /// <summary>The reset causes this group's watchdog gives: (CPU reset, system reset).</summary>
    public (uint Cpu, uint System) WatchdogResetCauses { get; init; } = (11, 7);

    /// <summary>Called with a reset cause when the watchdog resets the chip.</summary>
    public Action<uint>? ResetRequested { get; set; }

    public ClockDomain? Clock => ClockDomain.Apb;

    bool WatchdogOn => 0 != (watchdogConfig0 & (1u << 31));

    ulong WatchdogPrescale => Math.Max(1, watchdogConfig1 >> 16);

    /// <summary>APB ticks per watchdog tick: the prescaler counts the APB clock, or the 40 MHz XTAL clock when
    /// USE_XTAL (WDTCONFIG0 bit 21) is set.</summary>
    ulong WatchdogTickLength => 0 != (watchdogConfig0 & (1u << 21)) ? WatchdogPrescale * 2 : WatchdogPrescale;

    public void Tick(ulong apbTicks)
    {
        for (int i = 0; 2 > i; ++i)
        {
            int bit = i;
            timers[i].Step(apbTicks, () => interruptRaw |= 1u << bit);
        }
        if (WatchdogOn) StepWatchdog(apbTicks);
    }

    void StepWatchdog(ulong apbTicks)
    {
        watchdogTicks += apbTicks;
        for (int guard = 0; 8 > guard; ++guard)
        {
            ulong timeout = Math.Max(1, (ulong)watchdogHold[watchdogStage]) * WatchdogTickLength;
            if (watchdogTicks < timeout) return;
            watchdogTicks -= timeout;
            uint action = (watchdogConfig0 >> (29 - 2 * watchdogStage)) & 3;
            if (1 == action) interruptRaw |= 1u << 2;
            else if (2 == action) ResetRequested?.Invoke(WatchdogResetCauses.Cpu);
            else if (3 == action) ResetRequested?.Invoke(WatchdogResetCauses.System);
            watchdogStage = (watchdogStage + 1) & 3;
        }
    }

    public ulong? NextDeadline
    {
        get
        {
            ulong? a = timers[0].Deadline, b = timers[1].Deadline;
            ulong? best = null == a ? b : null == b ? a : Math.Min(a.Value, b.Value);
            if (WatchdogOn && 0 != ((watchdogConfig0 >> (29 - 2 * watchdogStage)) & 3))
            {
                ulong timeout = Math.Max(1, (ulong)watchdogHold[watchdogStage]) * WatchdogTickLength;
                ulong left = timeout > watchdogTicks ? timeout - watchdogTicks : 0;
                best = null == best ? left : Math.Min(best.Value, left);
            }
            return best;
        }
    }

    public uint Read(uint offset)
    {
        if (0x24 > offset) return timers[0].Read(offset);
        if (0x48 > offset) return timers[1].Read(offset - 0x24);
        return offset switch
        {
            0x48 => watchdogConfig0,
            0x4C => watchdogConfig1,
            >= 0x50 and <= 0x5C => watchdogHold[(offset - 0x50) / 4],
            0x64 => watchdogProtect,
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
        else if (0x64 == offset) watchdogProtect = value;
        else if (0x48 <= offset && 0x60 >= offset)
        {
            if (WatchdogKey != watchdogProtect) return WriteEffect.None;
            if (0x48 == offset)
            {
                // A write that changes the configuration starts again at stage 0.
                if (value != watchdogConfig0) (watchdogStage, watchdogTicks) = (0, 0);
                watchdogConfig0 = value & ~(1u << 22);
            }
            else if (0x4C == offset)
            {
                // WDT_DIVCNT_RST (bit 0) restarts the prescaler.
                watchdogConfig1 = value & ~1u;
                if (0 != (value & 1)) watchdogTicks = 0;
            }
            else if (0x60 == offset) (watchdogStage, watchdogTicks) = (0, 0);
            else watchdogHold[(offset - 0x50) / 4] = value;
        }
        else if (0x70 == offset) interruptEnable = value;
        else if (0x7C == offset) interruptRaw &= ~value;
        else ram.Set(offset, value);
        return WriteEffect.None;
    }

    public ulong InterruptSources => interruptRaw & interruptEnable & 7;
}

/// <summary>
/// RTC_CNTL: the reset cause, the RTC slow clock time (latched by TIME_UPDATE), software resets, and the RTC watchdog
/// (WDTCONFIG0 to WDTWPROTECT at 0x98 to 0xB0), which ESP-IDF's esp_restart() arms before it waits to be reset. In the
/// SENS block at +0x800, the ADCs convert the voltages <see cref="PinVolts"/> gives (see <see cref="SarAdc"/>) and the
/// temperature sensor reads <see cref="DieTemperature"/>, and the touch pads read <see cref="TouchReading"/>.
/// </summary>
public sealed class RtcControl : IEspDevice
{
    public const uint ResetPowerOn = 1, ResetSoftwareSystem = 3, ResetDeepSleep = 5, ResetRtcWatchdogSystem = 9,
        ResetSoftwareCpu = 12, ResetRtcWatchdogCpu = 13, ResetRtcWatchdogRtc = 16;
    // Wakeup sources (WAKEUP_STATE bits 15 and up, and the cause in SLP_WAKEUP_CAUSE; ESP-IDF soc/rtc.h).
    const uint WakeExt0 = 1u << 0, WakeExt1 = 1u << 1, WakeGpio = 1u << 2, WakeTimer = 1u << 3, WakeUlp = 1u << 9;
    const uint WakeCoprocessor = 1u << 11, WakeCoprocessorTrap = 1u << 13;
    const double SlowClockHz = 150_000;
    const uint WatchdogBase = 0x98;

    public readonly RegRam Ram = new();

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
    bool watchdogUnlocked;

    /// <summary>The voltage on a GPIO, for the ADCs. Pins nothing drives read 0 V.</summary>
    public Func<int, double> PinVolts { get; set; } = _ => 0;

    /// <summary>A touch pad's reading (pads 1 to 14 are GPIO1 to GPIO14): larger the more capacitance a finger adds.
    /// </summary>
    public Func<int, uint> TouchReading { get; set; } = _ => TouchUntouched;

    /// <summary>The reading of an untouched pad, which is also the benchmark the sensor reports.</summary>
    public const uint TouchUntouched = 20_000;

    uint TouchActive
    {
        get
        {
            uint active = 0;
            for (int pad = 1; 14 >= pad; ++pad)
                if (TouchReading(pad) > TouchUntouched + 1000) active |= 1u << pad;
            return active;
        }
    }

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
    /// EXT1 (the RTC GPIOs EXT_WAKEUP1 selects: any high, or all low, by EXT_WAKEUP_CONF bit 31), and in light sleep
    /// the GPIOs with wakeup enabled. A source that has already fired wakes the chip at once.
    /// </summary>
    void StartSleep()
    {
        DeepSleep = 0 != (Ram.Read(0x90) & (1u << 31));
        Sleeping = true;
        uint enables = Ram.Read(0x3C) >> 15;
        wakeTime = null;
        if (0 != (enables & WakeTimer) && 0 != (Ram.Read(0x08) & (1u << 16)))
            wakeTime = Ram.Read(0x04) | (ulong)(Ram.Read(0x08) & 0xFFFF) << 32;
        CheckWake();
    }

    void CheckWake()
    {
        if (!Sleeping) return;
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

    void EndSleep(uint cause)
    {
        Sleeping = false;
        wakeTime = null;
        Ram.Set(0x130, cause);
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
    public void PinChanged() => CheckWake();

    /// <summary>
    /// A reset other than power-on: the RTC domain keeps its registers, memory, and time, and records the new reset
    /// cause. Pending requests and sleep end.
    /// </summary>
    public void ChipReset(uint cause)
    {
        ResetRequest = null;
        Sleeping = false;
        DeepSleep = false;
        wakeTime = null;
        Ram.Set(0x38, cause | cause << 6);
    }

    public ulong? NextDeadline
    {
        get
        {
            ulong? best = Sleeping && wakeTime is ulong t ? (t > slowTicks ? t - slowTicks : 0) : null;
            if (Ulp.Running) return 1;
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
        Ram.Set(0x74, 0);
        Ulp.ReadRegister = Read;
        Ulp.WriteRegister = (offset, value) => Write(offset, value);
        Ulp.Wake = () => CoprocessorWake(WakeUlp, 1u << 5);
        Ulp.Trap = () => CoprocessorWake(WakeCoprocessorTrap, 1u << 17);
        Ulp.TemperatureCode = () => TemperatureCode;
        Ulp.I2cDevices = () => I2cDevices();
        // SENS_SAR_ATTEN1 and SENS_SAR_ATTEN2: 2 bits a channel.
        Ulp.AdcCode = (unit, channel) => SarAdc.Code(PinVolts(channel + (0 == unit ? 1 : 11)),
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
        if (Ulp.Running) Ulp.Run(ticks * Ulp.ClockHz / SlowClockHz);
        if (!Ulp.Running && null == ulpNextStart) ulpNextStart = slowTicks + (Ram.Read(0x134) >> 8);
    }

    /// <summary>Records a reset request; the first one stands until the chip carries it out.</summary>
    public void RequestReset(uint cause) => ResetRequest ??= cause;

    public ClockDomain? Clock => ClockDomain.RtcSlow;

    public void Tick(ulong ticks)
    {
        slowTicks += ticks;
        if (Sleeping && null != wakeTime) CheckWake();
        RunCoprocessor(ticks);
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
        0x400 => rtcGpioOutput << 10,
        0x40C => rtcGpioEnable << 10,
        // RTC_GPIO_IN: the pads' levels in bits 10 to 31.
        0x424 => RtcPadLevels() << 10,
        // RTC_I2C_INT_ST, RTC_I2C_INT_RAW, and RTC_I2C_DATA.
        0xC28 => rtcI2cInterrupt,
        0xC2C => rtcI2cInterrupt & Ram.Read(0xC30),
        0xC34 => rtcI2cData,
        0x850 => (Ram.Read(offset) & ~0x1FFu) | (1u << 8) | TemperatureCode,
        // SENS_SAR_TOUCH_CHN_ST: TOUCH_MEAS_DONE (bit 31) and the active pads.
        0x89C => 1u << 31 | TouchActive,
        // SENS_SAR_TOUCH_STATUS1 to 14: the pad's reading, or its benchmark when TOUCH_DATA_SEL (SENS_SAR_TOUCH_CONF
        // bits 16 and 17) is 2.
        >= 0x8A4 and <= 0x8D8 => 2 == ((Ram.Read(0x85C) >> 16) & 3) ? TouchUntouched : TouchReading((int)(offset - 0x8A4) / 4 + 1),
        _ => Ram.Read(offset),
    };

    public WriteEffect Write(uint offset, uint value)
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
