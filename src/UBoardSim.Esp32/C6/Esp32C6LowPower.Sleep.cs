// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-C6 Technical Reference Manual, version 1.2, chapter 12 (Low-power Management), and the field names of ESP-IDF's
// pmu_reg.h, lp_timer_reg.h, and lp_aon_reg.h. The times and the refusals are those of an ESP32-C6 (tools/measurements/c3_c6_sleep).

using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Esp32.C6;

/// <summary>
/// The ESP32-C6's sleep: PMU_SLP_WAKEUP_CNTL0 SLEEP_REQ stops the HP system until a source that PMU_SLP_WAKEUP_CNTL2 enables fires. With
/// PD_TOP_PD_EN of the sleep state's PMU_HP_SLEEP_DIG_POWER the sleep loses the HP system and its memory, and ends in a reset with the
/// cause of a deep sleep; without, the core goes on. A source that PMU_SLP_WAKEUP_CNTL1 names and that is there already refuses the
/// sleep. The sources: EXT1, the LP pins that LP_AON_EXT_WAKEUP_CNTL selects, each at its level; the pins with a wakeup level in the
/// GPIO matrix; the LP timer's first target; the UARTs; and the LP core. Its second target wakes the LP core.
/// </summary>
public sealed partial class Esp32C6LowPower
{
    const uint WakeExt1 = 1u << 1, WakeGpio = 1u << 2, WakeTimer = 1u << 4, WakeLpCore = 1u << 11;

    /// <summary>The wakeup sources of UART0 and UART1.</summary>
    public const uint WakeUart0 = 1u << 6, WakeUart1 = 1u << 7;

    const uint SleepPower = 0x68, SleepSystemControl = 0x78, SleepRequest = 0x120, SleepRefusal = 0x124, SleepWakeups = 0x128, RefusalClear = 0x130,
        WakeCause = 0x140, RefusalCause = 0x144;
    const uint TimerTarget0 = 0x0C00, TimerTarget1 = 0x0C08, TimerInterruptRaw = 0x0C28, TimerInterruptStatus = 0x0C2C, TimerInterruptEnable = 0x0C30,
        TimerInterruptClear = 0x0C34, TimerLpInterruptRaw = 0x0C38, TimerLpInterruptStatus = 0x0C3C, TimerLpInterruptEnable = 0x0C40,
        TimerLpInterruptClear = 0x0C44;
    const uint PinWakeups = 0x1040;
    const uint SleepRefused = 1u << 30, Woke = 1u << 31, TargetReached = 1u << 31;

    // The slow clock's cycles from a wakeup until the core runs again.
    const ulong WakeCycles = 80;

    /// <summary>The HP system sleeps: its core and its peripherals' clocks stand.</summary>
    public bool Sleeping { get; private set; }

    /// <summary>The sleep loses the HP system.</summary>
    public bool DeepSleep { get; private set; }

    /// <summary>The fast RC oscillator goes on while the HP system sleeps: PMU_HP_SLEEP_LP_CK_POWER's XPD_FOSC_CLK (bit 30).</summary>
    public bool RcFastInSleep => Sleeping && !DeepSleep && 0 != (Get(0xAC) & 1u << 30);

    /// <summary>The level of a pin.</summary>
    public Func<int, bool> PinLevel { get; set; } = _ => true;

    /// <summary>Whether a pin wakes the chip from light sleep now (<see cref="Gpio.Wakes"/>).</summary>
    public Func<bool> PinWakes { get; set; } = () => false;

    /// <summary>The UARTs' wakeups, by their sources.</summary>
    public IReadOnlyDictionary<uint, UartWakeup> UartWakeups { get; set; } = new Dictionary<uint, UartWakeup>();

    /// <summary>The pads lose what the HP system gives them (<see cref="Gpio.LosePower"/>).</summary>
    public Action PadsLosePower { get; set; } = () => { };

    uint wakeCause;
    ulong? runsAgainAt;

    ulong? Target(uint low) => 0 != (Get(low + 4) & 1u << 31) ? Get(low) | (ulong)(Get(low + 4) & 0xFFFF) << 32 : null;

    uint SourcesThere()
    {
        uint enables = Get(SleepWakeups), cause = 0;
        if (0 != (enables & WakeTimer) && Target(TimerTarget0) <= slowTicks) cause |= WakeTimer;
        if (0 != (enables & WakeExt1))
        {
            // EXT_WAKEUP_SEL (bits 15 to 22) and EXT_WAKEUP_LV (bits 23 to 30).
            uint conf = Get(PinWakeups), woke = 0;
            for (int pin = 0; 8 > pin; ++pin)
                if (0 != (conf >> (15 + pin) & 1) && (0 != (conf >> (23 + pin) & 1)) == PinLevel(pin)) woke |= 1u << pin;
            if (0 != woke)
            {
                cause |= WakeExt1;
                Set(PinWakeups, conf | woke);
            }
        }
        if (0 != (enables & WakeGpio) && !DeepSleep && PinWakes()) cause |= WakeGpio;
        return cause;
    }

    void StartSleep()
    {
        DeepSleep = 0 != (Get(SleepPower) & 1u << 31);
        if (0 != (Get(SleepRefusal) & 1u << 31) && (Get(SleepRefusal) & SourcesThere()) is uint refusal and not 0)
        {
            DeepSleep = false;
            Set(RefusalCause, refusal);
            Set(PmuInterruptRaw, Get(PmuInterruptRaw) | SleepRefused);
            return;
        }
        if (DeepSleep) PadsLosePower();
        Sleeping = true;
        wakeCause = 0;
        runsAgainAt = null;
        // HP_SLEEP_UART_WAKEUP_EN.
        ListenToUarts(!DeepSleep && 0 != (Get(SleepSystemControl) & 1u << 24) ? Get(SleepWakeups) : 0);
        CheckWake();
    }

    void ListenToUarts(uint enables)
    {
        foreach (var (source, wakeup) in UartWakeups) wakeup.SleepChanged(0 != (enables & source));
    }

    void CheckWake()
    {
        if (Sleeping && null == runsAgainAt && SourcesThere() is uint cause and not 0) EndSleep(cause);
    }

    void EndSleep(uint cause)
    {
        wakeCause |= cause;
        runsAgainAt ??= slowTicks + WakeCycles;
    }

    void Run()
    {
        Sleeping = false;
        runsAgainAt = null;
        Set(WakeCause, wakeCause);
        Set(PmuInterruptRaw, Get(PmuInterruptRaw) | Woke);
        ListenToUarts(0);
        // The reset cause reads as deep sleep's after a light sleep too.
        if (DeepSleep) RequestReset(ResetDeepSleep);
        else Set(ResetCause, (Get(ResetCause) & ~0x1Fu) | ResetDeepSleep);
    }

    /// <summary>A pin's level changed: a sleeping chip checks its wakeup sources.</summary>
    public void PinChanged(int pin, bool level)
    {
        uint heard = 0;
        foreach (var wakeup in UartWakeups.Values) heard |= wakeup.PinChanged(pin, level);
        if (0 != heard && Sleeping) EndSleep(heard);
        LookAtPin(pin, level);
        CheckWake();
    }

    /// <summary>The LP core asked for the HP core (LP_TRIGGER_HP).</summary>
    void WakeFromLpCore()
    {
        if (Sleeping && 0 != (Get(SleepWakeups) & WakeLpCore)) EndSleep(WakeLpCore);
    }

    /// <summary>The LP timer's targets between the count before and now.</summary>
    void ReachTargets(ulong before)
    {
        if (Target(TimerTarget0) is ulong first && before < first && slowTicks >= first) Set(TimerInterruptRaw, Get(TimerInterruptRaw) | TargetReached);
        if (Target(TimerTarget1) is ulong second && before < second && slowTicks >= second)
        {
            Set(TimerLpInterruptRaw, Get(TimerLpInterruptRaw) | TargetReached);
            // WAKEUP_EN's bit 4: the LP timer.
            if (0 != (Get(LpCpuPower1) & 1u << 4)) LpCoreWakeRequested = true;
        }
    }

    /// <summary>The slow clock's cycles until the sleep or a target of the LP timer needs the time.</summary>
    ulong? SleepDeadline
    {
        get
        {
            ulong? next = runsAgainAt;
            foreach (uint target in (ReadOnlySpan<uint>)[TimerTarget0, TimerTarget1])
                if (Target(target) is ulong at && at > slowTicks) next = Math.Min(next ?? ulong.MaxValue, at);
            return next is ulong time ? time > slowTicks ? time - slowTicks : 1 : null;
        }
    }

    bool TimerInterrupt => 0 != (Get(TimerInterruptRaw) & Get(TimerInterruptEnable));

    bool TimerLpInterrupt => 0 != (Get(TimerLpInterruptRaw) & Get(TimerLpInterruptEnable));
}
