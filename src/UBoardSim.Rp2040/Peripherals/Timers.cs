// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, sections 4.6 (timer) and 4.7 (watchdog).

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>
/// The watchdog: its tick generator (TICK), which divides clk_ref by CYCLES into the 1 µs tick the timer counts; the
/// countdown, which loses two a tick (erratum RP2040-E1) and requests a reset at zero; the forced reset (CTRL
/// TRIGGER); and the scratch registers, which a reset keeps. CTRL's PAUSE_DBG0 and PAUSE_DBG1 pause the countdown
/// while the cores are halted by a debugger.
/// </summary>
public sealed class Watchdog : IRpDevice
{
    readonly uint[] scratch = new uint[8];
    uint control = 0x0700_0000;
    uint countdown;
    uint tick = 0x200;
    uint reason;
    ulong pendingReferenceCycles;

    /// <summary>Called when the watchdog resets the chip, with the REASON value (1 timer, 2 forced).</summary>
    public Action<uint>? ResetRequested { get; set; }

    bool TickEnabled => 0 != (tick & (1u << 9));

    uint TickCycles => tick & 0x1FF;

    /// <summary>Whether the countdown pauses while the cores are halted by a debugger (CTRL.PAUSE_DBG0 or
    /// PAUSE_DBG1; the cores halt together).</summary>
    public bool PausesForDebug => 0 != (control & 0x0600_0000);

    /// <summary>Counts <paramref name="referenceCycles"/> cycles of clk_ref; returns the ticks generated. With
    /// <paramref name="debugHalted"/>, the countdown pauses as <see cref="PausesForDebug"/> says; the ticks go on.
    /// </summary>
    public ulong CountReference(ulong referenceCycles, bool debugHalted = false)
    {
        if (!TickEnabled || 0 == TickCycles) return 0;
        pendingReferenceCycles += referenceCycles;
        ulong ticks = pendingReferenceCycles / TickCycles;
        pendingReferenceCycles -= ticks * TickCycles;
        if (0 != ticks && 0 != (control & (1u << 30)) && !(debugHalted && PausesForDebug))
        {
            ulong decrement = 2 * ticks;
            if (countdown <= decrement)
            {
                countdown = 0;
                reason = 1;
                ResetRequested?.Invoke(1);
            }
            else countdown -= (uint)decrement;
        }
        return ticks;
    }

    /// <summary>Clock cycles of clk_ref until the next tick, or null when the tick generator is off.</summary>
    public ulong? ReferenceCyclesToNextTick => TickEnabled && 0 != TickCycles ? TickCycles - pendingReferenceCycles : null;

    /// <summary>Keeps the scratch registers and REASON across a chip reset, and restores the rest.</summary>
    public void ChipReset()
    {
        control = 0x0700_0000;
        countdown = 0;
        tick = 0x200;
        pendingReferenceCycles = 0;
    }

    public uint Read(uint offset) => offset switch
    {
        0x00 => (control & ~0xFF_FFFFu) | countdown,
        0x08 => reason,
        >= 0x0C and <= 0x28 => scratch[(offset - 0x0C) / 4],
        0x2C => tick | (TickEnabled ? 1u << 10 : 0),
        _ => 0,
    };

    public void Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x00:
                control = value & 0x4700_0000;
                if (0 != (value & (1u << 31)))
                {
                    reason = 2;
                    ResetRequested?.Invoke(2);
                }
                break;
            case 0x04: countdown = value & 0xFF_FFFF; break;
            case >= 0x0C and <= 0x28: scratch[(offset - 0x0C) / 4] = value; break;
            case 0x2C: tick = value & 0x3FF; break;
        }
    }
}

/// <summary>
/// The 64-bit microsecond timer, which counts the watchdog's ticks, with its four alarms on the low 32 bits, each an
/// interrupt (TIMER_IRQ_0 to 3). Reading TIMELR latches the high half for TIMEHR. DBGPAUSE (DBG0 and DBG1, both set
/// at reset) pauses it while the cores are halted by a debugger.
/// </summary>
public sealed class Timer : IRpDevice
{
    ulong time;
    uint latchedHigh;
    readonly uint[] alarm = new uint[4];
    uint armed, raw, enable, force;
    uint debugPause = 7;
    bool paused;

    public ulong Time => time;

    /// <summary>The block held in reset through RESETS: the count, the alarms, the interrupt registers, and DBGPAUSE
    /// return to their reset values, as a Pico's timer did after the boot ROM reset it (tools/measurements/rp_reset).
    /// </summary>
    public void Reset()
    {
        time = 0;
        latchedHigh = pendingLow = 0;
        Array.Clear(alarm);
        armed = raw = enable = force = 0;
        debugPause = 7;
        paused = false;
    }

    /// <summary>Whether the timer pauses while the cores are halted by a debugger (DBGPAUSE.DBG0 or DBG1; the cores
    /// halt together).</summary>
    public bool PausesForDebug => 0 != (debugPause & 6);

    /// <summary>The interrupt lines TIMER_IRQ_0 to 3.</summary>
    public uint InterruptLines => (raw | force) & enable;

    /// <summary>Counts <paramref name="ticks"/> microsecond ticks, firing each armed alarm the count passes.</summary>
    public void Count(ulong ticks)
    {
        if (paused || 0 == ticks) return;
        for (int i = 0; 4 > i; ++i)
        {
            if (0 == (armed & (1u << i))) continue;
            uint distance = alarm[i] - (uint)time;
            if (0 != distance && distance <= ticks)
            {
                armed &= ~(1u << i);
                raw |= 1u << i;
            }
        }
        time += ticks;
    }

    /// <summary>Ticks until the next armed alarm, or null.</summary>
    public ulong? TicksToNextAlarm
    {
        get
        {
            ulong? best = null;
            for (int i = 0; 4 > i; ++i)
            {
                if (0 == (armed & (1u << i))) continue;
                uint distance = alarm[i] - (uint)time;
                ulong ticks = 0 == distance ? 1ul << 32 : distance;
                best = null == best ? ticks : Math.Min(best.Value, ticks);
            }
            return paused ? null : best;
        }
    }

    public uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x08: return latchedHigh;
            case 0x0C:
                latchedHigh = (uint)(time >> 32);
                return (uint)time;
            case >= 0x10 and <= 0x1C: return alarm[(offset - 0x10) / 4];
            case 0x20: return armed;
            case 0x24: return (uint)(time >> 32);
            case 0x28: return (uint)time;
            case 0x2C: return debugPause;
            case 0x30: return paused ? 1u : 0;
            case 0x34: return raw;
            case 0x38: return enable;
            case 0x3C: return force;
            case 0x40: return InterruptLines;
            default: return 0;
        }
    }

    uint pendingLow;

    public void Write(uint offset, uint value)
    {
        switch (offset)
        {
            // TIMELW then TIMEHW sets the time.
            case 0x04: pendingLow = value; break;
            case 0x00: time = (ulong)value << 32 | pendingLow; break;
            case >= 0x10 and <= 0x1C:
                alarm[(offset - 0x10) / 4] = value;
                armed |= 1u << (int)((offset - 0x10) / 4);
                break;
            case 0x20: armed &= ~(value & 0xF); break;
            case 0x2C: debugPause = 1 | (value & 6); break;
            case 0x30: paused = 0 != (value & 1); break;
            case 0x34: raw &= ~(value & 0xF); break;
            case 0x38: enable = value & 0xF; break;
            case 0x3C: force = value & 0xF; break;
        }
    }
}
