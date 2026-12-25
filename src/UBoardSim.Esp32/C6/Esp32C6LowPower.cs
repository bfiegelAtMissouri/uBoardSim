// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-C6 Technical Reference Manual, version 1.2: chapter 5 (Table 5.3-2), chapter 7 (Reset and Clock,
// the reset causes), chapter 12 (Power Management, LP_AON and PMU), and chapter 15 (Watchdog Timers, the RTC watchdog).
// Register offsets, fields, and reset values from ESP-IDF components/soc/esp32c6/register/soc (pmu_reg.h,
// lp_clkrst_reg.h, lp_timer_reg.h, lp_aon_reg.h, lp_wdt_reg.h, lp_io_reg.h, lp_i2c_ana_mst_reg.h, lpperi_reg.h,
// lp_analog_peri_reg.h) and components/soc/esp32c6/include/soc/reset_reasons.h.

using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Esp32.C6;

/// <summary>
/// The ESP32-C6's low-power system blocks at 0x600B0000 to 0x600B3FFF, which keep their state through a reset of the
/// HP system (only a power-on or RTC reset starts them anew), given by their offsets from 0x600B0000: PMU (0x0000),
/// LP_CLKRST (0x0400), RTC_TIMER (0x0C00), LP_AON (0x1000),
/// RTC_WDT (0x1C00), LP_IO (0x2000), I2C_ANA_MST's LP copy (0x2400), LPPERI (0x2800), and LP_ANA_PERI (0x2C00). The
/// eFuse controller at 0x0800 is a separate device. The registers start at the reset values of ESP-IDF's headers and
/// hold what is written, except:
/// <list type="bullet">
/// <item>LP_CLKRST_RESET_CAUSE (0x0410) gives the cause of the last reset in bits 0 to 4 (the values of ESP-IDF's
/// reset_reasons.h, which the mask ROM prints) and CORE0_RESET_FLAG in bit 5; CORE0_RESET_FLAG_CLR (bit 31) clears the
/// flag and CORE0_RESET_FLAG_SET (bit 30) sets it.</item>
/// <item>LP_AON_SYS_CFG HPSYS_SW_RESET (0x1034 bit 31) requests a software reset of the HP system (cause 0x03), and
/// LP_AON_CPUCORE0_CFG CPU_CORE0_SW_RESET (0x1038 bit 28) a software reset of the CPU (cause 0x0C); the chip carries
/// them out at the end of the round.</item>
/// <item>The HP and LP cores signal each other through the PMU (TRM section 3.9): PMU_HP_LP_CPU_COMM's HP_TRIGGER_LP
/// (0x0184 bit 31) wakes the LP core when PMU_LP_CPU_PWR1 WAKEUP_EN (0x0180 bits 0 to 15) has bit 0 set, and raises
/// HP_SW_TRIGGER (bit 31) in PMU_LP_INT_RAW (0x016C, cleared through PMU_LP_INT_CLR at 0x0178); PMU_LP_CPU_PWR1
/// SLEEP_REQ (bit 31) puts the LP core to sleep; and LP_TRIGGER_HP (0x0184 bit 30) raises SW_INT (bit 29) in
/// PMU_INT_RAW (0x015C, cleared through PMU_INT_CLR at 0x0168), the HP core's PMU interrupt while PMU_INT_ENA (0x0164)
/// enables it. LPPERI_INTERRUPT_SOURCE (0x2820) shows the LP core's PMU interrupt (PMU_LP_INT_RAW with PMU_LP_INT_ENA
/// at 0x0174) in bit 5 and the LP timer's (LP_TIMER_LP_INT_RAW with LP_INT_ENA) in bit 3; the LP core's other interrupt sources are not
/// modeled.</item>
/// <item>LPPERI_RNG_DATA (0x2808), the random number generator, gives xorshift numbers rather than the analog noise
/// the hardware samples.</item>
/// <item>The RTC timer counts the RTC slow clock; LP_TIMER_UPDATE MAIN_TIMER_UPDATE (0x0C10 bit 28) latches the count
/// into MAIN_BUF0 and MAIN_BUF1 (low word, and the high 16 bits).</item>
/// <item>The RTC watchdog (LP_WDT_CONFIG0 to CONFIG4, FEED, and WPROTECT at 0x1C00 to 0x1C18): with WDT_EN set it
/// counts slow-clock ticks through its four stages (stage n's action in CONFIG0 bits 28 - 3n to 30 - 3n: 1 an
/// interrupt, 2 a CPU reset, 3 an HP system reset, 4 a system and RTC reset), and a write of WDT_FEED (bit 31) to
/// FEED restarts it at stage 0. Writes to its configuration take effect only while WPROTECT holds 0x50D83AA1. Its
/// interrupt is LP_WDT_INT_RAW bit 1 (WDT), which INT_ENA enables and INT_CLR clears. The super watchdog (SWD_CONFIG)
/// holds its configuration and never resets the chip.</item>
/// </list>
/// Sleep and the RTC timer's targets are in Esp32C6LowPower.Sleep.cs. Of the PMU's power states only what a program sees of a sleep is
/// modeled.
/// </summary>
public sealed partial class Esp32C6LowPower : EspDevice
{
    /// <summary>Reset causes (ESP-IDF's reset_reasons.h for the ESP32-C6).</summary>
    public const uint ResetPowerOn = 0x01, ResetSoftwareSystem = 0x03, ResetDeepSleep = 0x05, ResetTimerGroup0System = 0x07,
        ResetTimerGroup1System = 0x08, ResetRtcWatchdogSystem = 0x09, ResetTimerGroup0Cpu = 0x0B, ResetSoftwareCpu = 0x0C,
        ResetRtcWatchdogCpu = 0x0D, ResetRtcWatchdogRtc = 0x10, ResetTimerGroup1Cpu = 0x11;

    const uint ResetCause = 0x0410, SystemConfig = 0x1034, CpuCore0Config = 0x1038;
    const uint TimerUpdate = 0x0C10, TimerBuffer0 = 0x0C14, TimerBuffer1 = 0x0C1C;
    const uint Watchdog = 0x1C00, WatchdogFeed = 0x1C14, WatchdogProtect = 0x1C18, SuperWatchdogConfig = 0x1C1C;
    const uint WatchdogInterruptRaw = 0x1C24, WatchdogInterruptStatus = 0x1C28, WatchdogInterruptEnable = 0x1C2C,
        WatchdogInterruptClear = 0x1C30;
    const uint RandomData = 0x2808, LpInterruptSource = 0x2820;
    const uint PmuInterruptRaw = 0x015C, PmuInterruptStatus = 0x0160, PmuInterruptEnable = 0x0164, PmuInterruptClear = 0x0168;
    const uint PmuLpInterruptRaw = 0x016C, PmuLpInterruptStatus = 0x0170, PmuLpInterruptEnable = 0x0174,
        PmuLpInterruptClear = 0x0178;
    const uint LpCpuPower1 = 0x0180, CpuCommunication = 0x0184;
    const uint SoftwareInterrupt = 1u << 29, HpSoftwareTrigger = 1u << 31;
    const uint WatchdogKey = 0x50D8_3AA1;
    const uint WatchdogInterrupt = 1u << 1;
    const uint ResetFlag = 1u << 5;

    readonly uint[] registers = new uint[0x4000 / 4];
    ulong slowTicks;
    ulong randomState = (ulong)Random.Shared.NextInt64() | 1;
    ulong watchdogCount;
    int watchdogStage;

    public Esp32C6LowPower()
    {
        ConnectBuses();
        // The nonzero reset values of the blocks' fields in ESP-IDF's headers, by offset from 0x600B0000.
        (uint Offset, uint Value)[] resets =
        [
            // PMU
            (0x0004, 0xFFFF_FFFF), (0x0008, 0xFFFF_FFFF), (0x0028, 0xC667_7180), (0x0030, 0x8000_0000), (0x0038, 0xFFFF_FFFF),
            (0x003C, 0xFFFF_FFFF), (0x005C, 0xC667_0000), (0x0064, 0x8000_0000), (0x006C, 0xFFFF_FFFF), (0x0070, 0xFFFF_FFFF),
            (0x0090, 0xC667_0000), (0x0098, 0x8000_0000), (0x009C, 0xC660_0000), (0x00AC, 0x4000_0000), (0x00B4, 0xC660_0000),
            (0x00BC, 0x8000_0000), (0x00C4, 0x4000_0000), (0x00EC, 0x7FBF_DFE0), (0x00F0, 0x7FFF_FE00), (0x00F4, 0x0000_001C),
            (0x00F8, 0x0000_001C), (0x00FC, 0x0000_001C), (0x0104, 0x0000_001C), (0x0108, 0x0000_001C), (0x010C, 0xFF00_0000),
            (0x0118, 0x63FC_0000), (0x011C, 0x0100_0100), (0x0134, 0x0100_0080), (0x0138, 0x0000_0080), (0x013C, 0x0001_0000),
            (0x0148, 0x0000_0032), (0x014C, 0x0000_0A0A), (0x0150, 0x8000_0000), (0x0154, 0x0800_0000), (0x0158, 0x8000_0000),
            (0x017C, 0x1FF0_0000), (0x018C, 0x0810_0800), (0x0190, 0x0080_2000), (0x0194, 0x0000_0003), (0x0198, 0xFFFF_FFFF),
            (0x019C, 0xFFFF_FFFF), (0x03FC, 0x0220_6250),
            // LP_CLKRST
            (0x0400, 0x0000_0004), (0x0404, 0x0000_07FF), (0x0410, 0x0000_0020), (0x0414, 0x0440_0000), (0x0418, 0x2B00_0000),
            (0x041C, 0x2B00_0000), (0x0420, 0xF000_0000), (0x042C, 0x66C0_0000), (0x07FC, 0x0220_6090),
            // RTC_TIMER
            (0x0FFC, 0x0211_1150),
            // LP_AON
            (0x1038, 0x4000_0000), (0x1048, 0xB020_0000), (0x104C, 0x0280_0000), (0x13FC, 0x0220_5280),
            // RTC_WDT
            (0x1C00, 0x0001_3214), (0x1C04, 0x0003_0D40), (0x1C08, 0x0001_3880), (0x1C0C, 0x0000_0FFF), (0x1C10, 0x0000_0FFF),
            (0x1C1C, 0x12C0_0000), (0x1FFC, 0x0211_2080),
            // LP_IO
            (0x2074, 0xC000_0000), (0x23FC, 0x0220_2100),
            // LP_I2C_ANA_MST
            (0x2404, 0x0700_0000), (0x2408, 0x0000_0900), (0x27FC, 0x0200_7301),
            // LPPERI
            (0x2800, 0x7F00_0000), (0x280C, 0x8000_0000), (0x2810, 0xBFFF_C000), (0x281C, 0x8000_0000), (0x2BFC, 0x0220_6130),
            // LP_ANA_PERI
            (0x2C00, 0x0FFC_0100), (0x2C0C, 0xFFFF_FFFF), (0x2FFC, 0x0220_2260),
        ];
        foreach (var (offset, value) in resets) Set(offset, value);
        Set(ResetCause, ResetPowerOn | ResetFlag);
    }

    uint Get(uint offset) => registers[(offset & 0x3FFF) >> 2];

    void Set(uint offset, uint value) => registers[(offset & 0x3FFF) >> 2] = value;

    /// <summary>A reset the program requested (software or watchdog), with its cause, not yet carried out.</summary>
    public uint? ResetRequest { get; private set; }

    /// <summary>Records a reset request; the first one stands until the chip carries it out.</summary>
    public void RequestReset(uint cause) => ResetRequest ??= cause;

    /// <summary>The cause of the last reset (LP_CLKRST_RESET_CAUSE bits 0 to 4).</summary>
    public uint LastResetCause => Get(ResetCause) & 0x1F;

    /// <summary>The RTC slow clock ticks counted since power-on.</summary>
    public ulong SlowTicks => slowTicks;

    /// <summary>
    /// A reset of the HP system that keeps the low-power blocks: they record the new reset cause, and a pending
    /// request ends.
    /// </summary>
    public void ChipReset(uint cause)
    {
        ResetRequest = null;
        Sleeping = DeepSleep = false;
        runsAgainAt = null;
        Set(ResetCause, (Get(ResetCause) & ~0x1Fu) | (cause & 0x1F) | ResetFlag);
    }

    bool WatchdogOn => 0 != (Get(Watchdog) & (1u << 31));

    bool WatchdogUnlocked => WatchdogKey == Get(WatchdogProtect);

    /// <summary>Whether a source that WAKEUP_EN enables wakes the LP core now: HP_TRIGGER_LP, the LP UART's edges, LP_IO, and the LP timer.
    /// Each stays until the program clears it, and starts a core that sleeps before that again (tools/measurements/c6_low_power_buses).</summary>
    public bool LpCoreWakes
    {
        get
        {
            uint sources = Get(LpCpuPower1) & 0xFFFF;
            return 0 != sources && (0 != (sources & 1) && 0 != (Get(PmuLpInterruptRaw) & HpSoftwareTrigger) || 0 != (sources & 1u << 1) && uartWakes
                || 0 != (sources & WakeLpCoreByPin) && PinWakesLpCore || 0 != (sources & 1u << 4) && 0 != (Get(TimerLpInterruptRaw) & TargetReached));
        }
    }

    /// <summary>The LP core starts to run (PMU_LP_CPU_WAKEUP_INT).</summary>
    public void LpCoreWoke() => Set(PmuLpInterruptRaw, Get(PmuLpInterruptRaw) | 1u << 20);

    /// <summary>The LP core asked to sleep (SLEEP_REQ); the LP core clears it when it stops.</summary>
    public bool LpCoreSleepRequested { get; set; }

    /// <summary>The LP core's interrupt line: its PMU interrupt (PMU_LP_INT_RAW and PMU_LP_INT_ENA), the LP timer's, LP_IO's,
    /// the LP UART's, and the LP I2C's.</summary>
    public bool LpCoreInterrupt => PmuLpInterrupt || TimerLpInterrupt || PinLpInterrupt || 0 != (Uart.InterruptSources | I2c.InterruptSources);

    bool PmuLpInterrupt => 0 != (Get(PmuLpInterruptRaw) & Get(PmuLpInterruptEnable));

    /// <summary>The RTC watchdog's interrupt (LP_WDT_INT_ST bit 1, source bit 0), the PMU's interrupt to the HP
    /// core (PMU_INT_ST, source bit 1), and the LP timer's (source bit 2).</summary>
    public override ulong InterruptSources =>
        (0 != (Get(WatchdogInterruptRaw) & Get(WatchdogInterruptEnable) & WatchdogInterrupt) ? 1ul : 0ul)
        | (0 != (Get(PmuInterruptRaw) & Get(PmuInterruptEnable)) ? 2ul : 0ul)
        | (TimerInterrupt ? 4ul : 0ul);

    public override ClockDomain? Clock => ClockDomain.RtcSlow;

    /// <summary>WDT_PAUSE_IN_SLP (bit 9) holds the watchdog in sleep.</summary>
    bool WatchdogPaused => Sleeping && 0 != (Get(Watchdog) & 1u << 9);

    public override ulong? NextDeadline
    {
        get
        {
            ulong? next = SleepDeadline;
            if (!WatchdogOn || WatchdogPaused) return next;
            ulong timeout = Get(Watchdog + 4 + 4 * (uint)watchdogStage);
            return Math.Min(next ?? ulong.MaxValue, timeout > watchdogCount ? timeout - watchdogCount : 1);
        }
    }

    public override void Tick(ulong ticks)
    {
        bool paused = WatchdogPaused;
        ulong before = slowTicks;
        slowTicks += ticks;
        ReachTargets(before);
        CheckWake();
        if (runsAgainAt <= slowTicks) Run();
        if (!WatchdogOn || paused) return;
        uint config = Get(Watchdog);
        watchdogCount += ticks;
        for (int guard = 0; 8 > guard && null == ResetRequest; ++guard)
        {
            uint action = (config >> (28 - 3 * watchdogStage)) & 7;
            ulong timeout = Get(Watchdog + 4 + 4 * (uint)watchdogStage);
            if (0 != action && watchdogCount < timeout) break;
            if (0 != action) watchdogCount -= timeout;
            switch (action)
            {
                case 1: Set(WatchdogInterruptRaw, Get(WatchdogInterruptRaw) | WatchdogInterrupt); break;
                case 2: RequestReset(ResetRtcWatchdogCpu); break;
                case 3: RequestReset(ResetRtcWatchdogSystem); break;
                case 4: RequestReset(ResetRtcWatchdogRtc); break;
            }
            watchdogStage = (watchdogStage + 1) % 4;
        }
    }

    public override uint Read(uint offset) => offset switch
    {
        WatchdogInterruptStatus => Get(WatchdogInterruptRaw) & Get(WatchdogInterruptEnable),
        RandomData => NextRandom(),
        PmuInterruptStatus => Get(PmuInterruptRaw) & Get(PmuInterruptEnable),
        PmuLpInterruptStatus => Get(PmuLpInterruptRaw) & Get(PmuLpInterruptEnable),
        LpInterruptSource => (PmuLpInterrupt ? 1u << 5 : 0) | (TimerLpInterrupt ? 1u << 3 : 0) | (0 != Uart.InterruptSources ? 1u << 2 : 0) | (0 != I2c.InterruptSources ? 1u << 1 : 0) | (PinLpInterrupt ? 1u : 0),
        LowPowerInput => LowPowerLevels,
        LowPowerStatusInterrupt => Get(LowPowerStatus),
        TimerInterruptStatus => Get(TimerInterruptRaw) & Get(TimerInterruptEnable),
        TimerLpInterruptStatus => Get(TimerLpInterruptRaw) & Get(TimerLpInterruptEnable),
        _ => Get(offset),
    };

    uint NextRandom()
    {
        ulong x = randomState;
        x ^= x << 13;
        x ^= x >> 7;
        x ^= x << 17;
        randomState = x;
        return (uint)(x >> 16);
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case ResetCause:
            {
                uint flags = Get(ResetCause);
                if (0 != (value & (1u << 31))) flags &= ~ResetFlag;
                if (0 != (value & (1u << 30))) flags |= ResetFlag;
                Set(ResetCause, flags);
                break;
            }
            case SystemConfig:
                if (0 != (value & (1u << 31))) RequestReset(ResetSoftwareSystem);
                Set(offset, value & ~(1u << 31));
                break;
            case CpuCore0Config:
                if (0 != (value & (1u << 28))) RequestReset(ResetSoftwareCpu);
                Set(offset, value & ~(1u << 28));
                break;
            case TimerUpdate:
                if (0 != (value & (1u << 28)))
                {
                    foreach (uint buffer in (ReadOnlySpan<uint>)[TimerBuffer0, TimerBuffer1])
                    {
                        Set(buffer, (uint)slowTicks);
                        Set(buffer + 4, (uint)(slowTicks >> 32) & 0xFFFF);
                    }
                }
                Set(offset, value & ~(1u << 28));
                break;
            case >= Watchdog and <= Watchdog + 0x10:
                if (!WatchdogUnlocked) break;
                if (Watchdog == offset && 0 != ((value ^ Get(Watchdog)) & (1u << 31)))
                {
                    watchdogCount = 0;
                    watchdogStage = 0;
                }
                Set(offset, value);
                break;
            case WatchdogFeed:
                if (WatchdogUnlocked && 0 != (value & (1u << 31)))
                {
                    watchdogCount = 0;
                    watchdogStage = 0;
                }
                break;
            case CpuCommunication:
                if (0 != (value & (1u << 31))) Set(PmuLpInterruptRaw, Get(PmuLpInterruptRaw) | HpSoftwareTrigger);
                if (0 != (value & (1u << 30)))
                {
                    Set(PmuInterruptRaw, Get(PmuInterruptRaw) | SoftwareInterrupt);
                    WakeFromLpCore();
                }
                break;
            case LpCpuPower1:
                if (0 != (value & (1u << 31))) LpCoreSleepRequested = true;
                Set(offset, value & ~(1u << 31));
                break;
            case PmuInterruptClear: Set(PmuInterruptRaw, Get(PmuInterruptRaw) & ~value); break;
            case PmuLpInterruptClear: Set(PmuLpInterruptRaw, Get(PmuLpInterruptRaw) & ~value); break;
            case PmuInterruptStatus or PmuLpInterruptStatus or LpInterruptSource or TimerInterruptStatus or TimerLpInterruptStatus or WakeCause
                or RefusalCause: break;
            case TimerInterruptClear: Set(TimerInterruptRaw, Get(TimerInterruptRaw) & ~value); break;
            case TimerLpInterruptClear: Set(TimerLpInterruptRaw, Get(TimerLpInterruptRaw) & ~value); break;
            case PeripheralReset: ResetPeripherals(value); break;
            case UartWakeControl: WriteUartWakeControl(value); break;
            case LowPowerPins:
                Set(offset, value);
                ChangePads();
                break;
            case >= LowPowerOutput and < LowPowerOutput + 0x3FC: WriteLowPowerPins(offset, value); break;
            case SleepRequest:
                if (0 != (value & 1u << 31)) StartSleep();
                break;
            case RefusalClear:
                if (0 != (value & 1u << 31)) Set(RefusalCause, 0);
                break;
            case PinWakeups:
                // EXT_WAKEUP_STATUS_CLR (bit 14).
                Set(offset, value & ~(1u << 14 | 0xFFu) | (0 != (value & 1u << 14) ? 0 : Get(offset) & 0xFF));
                break;
            case SuperWatchdogConfig: Set(offset, value & ~(1u << 31 | 1u << 19)); break;
            case WatchdogInterruptStatus: break;
            case WatchdogInterruptClear: Set(WatchdogInterruptRaw, Get(WatchdogInterruptRaw) & ~value); break;
            default: Set(offset, value); break;
        }
        return WriteEffect.None;
    }
}
