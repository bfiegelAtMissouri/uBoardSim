// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, section 12.8 (timers); pico-sdk src/rp2350/hardware_regs (timer.h).

using UBoardSim.Rp2040.Peripherals;

namespace UBoardSim.Rp2350.Peripherals;

/// <summary>
/// One of the two 64-bit timers (TIMER0 and TIMER1), which counts its tick generator's ticks (or clk_sys cycles when
/// SOURCE.CLK_SYS is set), with four alarms on the low 32 bits, each an interrupt. Reading TIMELR latches the high
/// half for TIMEHR. LOCKED, once set, stops writes to the time.
/// </summary>
public sealed class Timer : IRpDevice
{
    ulong time;
    uint latchedHigh, pendingLow;
    readonly uint[] alarm = new uint[4];
    uint armed, raw, enable, force, source;
    uint debugPause = 7;
    bool paused, locked;

    public ulong Time => time;

    /// <summary>Whether the timer pauses while the cores are halted by a debugger (DBGPAUSE.DBG0 or DBG1, both set at
    /// reset; the cores halt together).</summary>
    public bool PausesForDebug => 0 != (debugPause & 6);

    /// <summary>Whether the timer counts clk_sys cycles instead of ticks.</summary>
    public bool CountsSystemClock => 0 != (source & 1);

    /// <summary>The interrupt lines TIMERn_IRQ_0 to 3.</summary>
    public uint InterruptLines => (raw | force) & enable;

    public void Reset()
    {
        time = 0;
        latchedHigh = pendingLow = 0;
        Array.Clear(alarm);
        armed = raw = enable = force = source = 0;
        debugPause = 7;
        paused = locked = false;
    }

    /// <summary>Counts <paramref name="ticks"/>, firing each armed alarm the count passes.</summary>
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
            if (paused) return null;
            ulong? best = null;
            for (int i = 0; 4 > i; ++i)
            {
                if (0 == (armed & (1u << i))) continue;
                uint distance = alarm[i] - (uint)time;
                ulong ticks = 0 == distance ? 1UL << 32 : distance;
                best = null == best ? ticks : Math.Min(best.Value, ticks);
            }
            return best;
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
            case 0x34: return locked ? 1u : 0;
            case 0x38: return source;
            case 0x3C: return raw;
            case 0x40: return enable;
            case 0x44: return force;
            case 0x48: return InterruptLines;
            default: return 0;
        }
    }

    public void Write(uint offset, uint value)
    {
        switch (offset)
        {
            // TIMELW then TIMEHW sets the time.
            case 0x04: pendingLow = value; break;
            case 0x00:
                if (!locked) time = (ulong)value << 32 | pendingLow;
                break;
            case >= 0x10 and <= 0x1C:
                alarm[(offset - 0x10) / 4] = value;
                armed |= 1u << (int)((offset - 0x10) / 4);
                break;
            case 0x20: armed &= ~(value & 0xF); break;
            case 0x2C: debugPause = 1 | (value & 6); break;
            case 0x30: paused = 0 != (value & 1); break;
            case 0x34: locked |= 0 != (value & 1); break;
            case 0x38: source = value & 1; break;
            case 0x3C: raw &= ~(value & 0xF); break;
            case 0x40: enable = value & 0xF; break;
            case 0x44: force = value & 0xF; break;
        }
    }
}
