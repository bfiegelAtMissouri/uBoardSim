// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>
/// The RP2040's real-time clock (datasheet section 4.8, registers at 0x4005C000), counting on clk_rtc, with the
/// synchronization a Raspberry Pi Pico showed (tools/measurements/rp_rtc). A write to CTRL.RTC_ENABLE reaches the clock
/// <see cref="EnableSyncCycles"/> clk_rtc cycles later, when RTC_ACTIVE follows it; IRQ_SETUP_0's MATCH_ENA reaches
/// MATCH_ACTIVE after the same; CTRL.LOAD copies SETUP_0 and SETUP_1 into the time after <see cref="LoadSyncCycles"/>.
/// Once active, the time advances one second on the next clk_rtc cycle and then each CLKDIV_M1 + 1 cycles, carrying
/// into the minutes, hours, day of the week, day, month, and year, with February 29 in years divisible by 4 unless
/// CTRL.FORCE_NOTLEAPYEAR is set (2100 included, as the Pico counted it). RTC_1 and RTC_0 read the time; a read of
/// RTC_0 latches the date that RTC_1 then reads, as pico-sdk's rtc_get_datetime expects. While MATCH_ACTIVE is set, a
/// time at which every field whose enable is set matches latches INTR.RTC, which stays raised (RTC_IRQ, 25) until
/// MATCH_ENA is cleared; INTF forces it too.
/// </summary>
public sealed class Rtc : IRpDevice, IRpReadEffects
{
    const uint ClockDivider = 0x00, Setup0 = 0x04, Setup1 = 0x08, Control = 0x0C, IrqSetup0 = 0x10, IrqSetup1 = 0x14;
    const uint Rtc1 = 0x18, Rtc0 = 0x1C, InterruptRaw = 0x20, InterruptEnable = 0x24, InterruptForce = 0x28,
        InterruptStatus = 0x2C;
    const uint Enable = 1u << 0, Active = 1u << 1, Load = 1u << 4, ForceNotLeapYear = 1u << 8;
    const uint MatchEnable = 1u << 28, MatchActive = 1u << 29;

    /// <summary>clk_rtc cycles from a write of RTC_ENABLE or MATCH_ENA to its effect: the Pico took 1.2 to 1.9 cycles
    /// (3229 to 5010 cycles of a 125 MHz clk_sys at 46875 Hz), as from a write at any phase to the second edge.
    /// </summary>
    public const int EnableSyncCycles = 2;

    /// <summary>clk_rtc cycles from CTRL.LOAD to the loaded time: the Pico read the time in RTC_0 2.5 cycles after it
    /// (6603 cycles of clk_sys), and the load came before the first second of an RTC_ENABLE written just after it.
    /// </summary>
    public const int LoadSyncCycles = 2;

    uint clockDivider, setup0, setup1, control, irqSetup0, irqSetup1, interruptEnable, interruptForce;
    int year, month = 1, day = 1, dayOfWeek, hour, minute, second;
    uint latchedDate;
    ulong cyclesIntoSecond;
    bool active, matchActive, matched;
    int enableCountdown = -1, matchCountdown = -1, loadCountdown = -1;
    uint loadDate, loadTime;

    static readonly int[] DaysInMonth = [31, 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31];

    /// <summary>The time as RTC_1 gives it: YEAR (bits 12 to 23), MONTH (8 to 11), DAY (0 to 4).</summary>
    uint Date => (uint)year << 12 | (uint)month << 8 | (uint)day;

    /// <summary>The time as RTC_0 gives it: DOTW (bits 24 to 26), HOUR (16 to 20), MIN (8 to 13), SEC (0 to 5).</summary>
    uint TimeOfDay => (uint)dayOfWeek << 24 | (uint)hour << 16 | (uint)minute << 8 | (uint)second;

    bool Matches
    {
        get
        {
            if (0 != (irqSetup0 & (1u << 26)) && year != (int)((irqSetup0 >> 12) & 0xFFF)) return false;
            if (0 != (irqSetup0 & (1u << 25)) && month != (int)((irqSetup0 >> 8) & 0xF)) return false;
            if (0 != (irqSetup0 & (1u << 24)) && day != (int)(irqSetup0 & 0x1F)) return false;
            if (0 != (irqSetup1 & (1u << 31)) && dayOfWeek != (int)((irqSetup1 >> 24) & 7)) return false;
            if (0 != (irqSetup1 & (1u << 30)) && hour != (int)((irqSetup1 >> 16) & 0x1F)) return false;
            if (0 != (irqSetup1 & (1u << 29)) && minute != (int)((irqSetup1 >> 8) & 0x3F)) return false;
            if (0 != (irqSetup1 & (1u << 28)) && second != (int)(irqSetup1 & 0x3F)) return false;
            return true;
        }
    }

    uint Raw => matched ? 1u : 0;

    /// <summary>INTE's RTC bit.</summary>
    public bool InterruptEnabled => 0 != interruptEnable;

    /// <summary>RTC_IRQ.</summary>
    public bool Interrupt => 0 != ((Raw | interruptForce) & interruptEnable & 1);

    bool Pending => 0 <= enableCountdown || 0 <= matchCountdown || 0 <= loadCountdown;

    /// <summary>Runs <paramref name="cycles"/> cycles of clk_rtc.</summary>
    public void Count(ulong cycles)
    {
        // Cycle by cycle while a synchronization is under way, then in one step.
        while (0 < cycles && Pending)
        {
            Cycle(1);
            --cycles;
        }
        if (0 < cycles) Cycle(cycles);
    }

    void Cycle(ulong cycles)
    {
        if (0 <= loadCountdown && 0 == --loadCountdown)
        {
            loadCountdown = -1;
            year = (int)((loadDate >> 12) & 0xFFF);
            month = (int)((loadDate >> 8) & 0xF);
            day = (int)(loadDate & 0x1F);
            dayOfWeek = (int)((loadTime >> 24) & 7);
            hour = (int)((loadTime >> 16) & 0x1F);
            minute = (int)((loadTime >> 8) & 0x3F);
            second = (int)(loadTime & 0x3F);
        }
        bool started = false;
        if (0 <= enableCountdown && 0 == --enableCountdown)
        {
            enableCountdown = -1;
            bool wasActive = active;
            active = 0 != (control & Enable);
            // The first second follows on the next cycle.
            started = active && !wasActive;
            if (started) cyclesIntoSecond = (ulong)(clockDivider & 0xFFFF);
        }
        if (0 <= matchCountdown && 0 == --matchCountdown)
        {
            matchCountdown = -1;
            matchActive = 0 != (irqSetup0 & MatchEnable);
            if (!matchActive) matched = false;
            else if (Matches) matched = true;
        }
        if (!active || started) return;
        ulong perSecond = (ulong)(clockDivider & 0xFFFF) + 1;
        cyclesIntoSecond += cycles;
        while (cyclesIntoSecond >= perSecond)
        {
            cyclesIntoSecond -= perSecond;
            NextSecond();
            if (matchActive && Matches) matched = true;
        }
    }

    /// <summary>clk_rtc cycles until the time next changes or a synchronization completes, or null while nothing
    /// will.</summary>
    public ulong? CyclesToNextSecond => Pending ? 1 : !active ? null
        : (ulong)(clockDivider & 0xFFFF) + 1 - cyclesIntoSecond;

    int MonthLength(int m)
    {
        if (2 != m) return DaysInMonth[(m - 1) % 12];
        bool leap = 0 == year % 4 && 0 == (control & ForceNotLeapYear);
        return leap ? 29 : 28;
    }

    void NextSecond()
    {
        if (60 > ++second) return;
        second = 0;
        if (60 > ++minute) return;
        minute = 0;
        if (24 > ++hour) return;
        hour = 0;
        dayOfWeek = (dayOfWeek + 1) % 7;
        if (MonthLength(Math.Clamp(month, 1, 12)) >= ++day) return;
        day = 1;
        if (12 >= ++month) return;
        month = 1;
        year = (year + 1) & 0xFFF;
    }

    /// <summary>RESETS's RTC bit: every register and the time return to 0 (the date to day 1 of month 1). A Pico read
    /// RTC_0 0x01090000 just after a reset of the block, so the hardware's counters may not reset.</summary>
    public void Reset()
    {
        (clockDivider, setup0, setup1, control, irqSetup0, irqSetup1, interruptEnable, interruptForce) =
            (0, 0, 0, 0, 0, 0, 0, 0);
        (year, month, day, dayOfWeek, hour, minute, second, latchedDate, cyclesIntoSecond) = (0, 1, 1, 0, 0, 0, 0, 0, 0);
        (active, matchActive, matched) = (false, false, false);
        (enableCountdown, matchCountdown, loadCountdown) = (-1, -1, -1);
    }

    public bool ReadHasEffects(uint offset) => Rtc0 == offset;

    public uint Read(uint offset)
    {
        switch (offset)
        {
            case ClockDivider: return clockDivider;
            case Setup0: return setup0;
            case Setup1: return setup1;
            case Control: return control | (active ? Active : 0);
            case IrqSetup0: return irqSetup0 | (matchActive ? MatchActive : 0);
            case IrqSetup1: return irqSetup1;
            case Rtc1: return latchedDate;
            case Rtc0:
                latchedDate = Date;
                return TimeOfDay;
            case InterruptRaw: return Raw;
            case InterruptEnable: return interruptEnable;
            case InterruptForce: return interruptForce;
            case InterruptStatus: return (Raw | interruptForce) & interruptEnable;
            default: return 0;
        }
    }

    public void Write(uint offset, uint value)
    {
        switch (offset)
        {
            case ClockDivider: clockDivider = value & 0xFFFF; break;
            case Setup0: setup0 = value & 0xFF_FF1F; break;
            case Setup1: setup1 = value & 0x71F_3F3F; break;
            case Control:
                if ((0 != (value & Enable)) != (0 != (control & Enable))) enableCountdown = EnableSyncCycles;
                control = value & (Enable | ForceNotLeapYear);
                if (0 != (value & Load)) (loadCountdown, loadDate, loadTime) = (LoadSyncCycles, setup0, setup1);
                break;
            case IrqSetup0:
                if ((0 != (value & MatchEnable)) != (0 != (irqSetup0 & MatchEnable))) matchCountdown = EnableSyncCycles;
                irqSetup0 = value & 0x17FF_FF1F;
                break;
            case IrqSetup1: irqSetup1 = value & 0xF71F_3F3F; break;
            case InterruptEnable: interruptEnable = value & 1; break;
            case InterruptForce: interruptForce = value & 1; break;
        }
    }
}
