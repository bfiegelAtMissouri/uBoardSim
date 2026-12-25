// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, sections 6.4 (power management, POWMAN), 12.9 (watchdog), 10.6 (ACCESSCTRL), 12.15
// (SYSINFO), and 4.3 (boot RAM); pico-sdk src/rp2350/hardware_regs.

using UBoardSim.Rp2040.Peripherals;

namespace UBoardSim.Rp2350.Peripherals;

/// <summary>
/// The power manager's registers: a write must carry the password 0x5AFE in its upper half (an atomic set or clear
/// too), or it is ignored and BADPASSWD is set, except to the 32-bit scratch and boot registers; a power state request (STATE.REQ) takes effect at once; the scratch
/// and boot registers keep their values across a chip reset; CHIP_RESET reports a power-on reset. The voltage
/// regulator and brown-out detector are registers, whose settings a circuit around a bare chip reads. The always-on timer counts milliseconds while TIMER.RUN is set,
/// from the low-power oscillator (<see cref="LposcHz"/>) or, after USE_XOSC, the crystal, at the rate the
/// LPOSC_FREQ_KHZ or XOSC_FREQ_KHZ registers give for that source; setting RUN loads SET_TIME, CLEAR zeroes the time,
/// and with ALARM_ENAB a time at or past ALARM_TIME sets TIMER.ALARM and INTR.TIMER (POWMAN_IRQ_TIMER). The USING bits
/// follow the source at once. The GPIO time references are selected but give no ticks.
/// </summary>
public sealed class Powman : IRpAtomicDevice
{
    const uint Password = 0x5AFE;
    const uint Timer = 0x88, SetTime = 0x60, ReadTimeUpper = 0x70, ReadTimeLower = 0x74, AlarmTime = 0x78;
    const uint InterruptRaw = 0xE0, InterruptEnable = 0xE4, InterruptForce = 0xE8, InterruptStatus = 0xEC;
    const uint Run = 1u << 1, Clear = 1u << 2, AlarmEnable = 1u << 4, Alarm = 1u << 6, UseLposc = 1u << 8,
        UseXosc = 1u << 9, UseGpio1kHz = 1u << 10, UseGpio1Hz = 1u << 13;
    const uint UsingXosc = 1u << 16, UsingLposc = 1u << 17, UsingGpio1kHz = 1u << 18, UsingGpio1Hz = 1u << 19;
    const uint TimerInterrupt = 1u << 1;

    /// <summary>The low-power oscillator's frequency: on a Pico 2 W the always-on timer counted 4646 to 4657 ms in 5 s,
    /// over three runs, with the default LPOSC_FREQ_KHZ of 32.768 kHz (tools/measurements/rp2350_audit3), so 30448 to
    /// 30520 Hz; the model takes about the middle, where that chip's OTP LPOSC_CALIB row gives 30781 Hz.</summary>
    public const double LposcHz = 30_481;

    readonly RegisterBlock registers = new(RegisterTables.Powman);
    ulong timeMs;
    double fractionMs;

    enum TickSource { Lposc, Xosc, Gpio }
    TickSource source;

    bool Running => 0 != (registers[Timer] & Run);

    /// <summary>Whether a watchdog reset resets the whole switched core power domain (WDSEL's RESET_SWCORE, RESET_POWMAN, or
    /// RESET_POWMAN_ASYNC) and not only the power-on state machine.</summary>
    public bool WatchdogResetsSwitchedCore => 0 != (registers[0x30] & 0x111);

    const uint RegulatorControl = 0x04, Regulator = 0x0C, BrownOut = 0x1C;

    /// <summary>The core voltages that VREG.VSEL selects.</summary>
    static readonly double[] RegulatorVolts =
    [
        0.55, 0.60, 0.65, 0.70, 0.75, 0.80, 0.85, 0.90, 0.95, 1.00, 1.05, 1.10, 1.15, 1.20, 1.25, 1.30,
        1.35, 1.40, 1.50, 1.60, 1.65, 1.70, 1.80, 1.90, 2.00, 2.35, 2.50, 2.65, 2.80, 3.00, 3.15, 3.30,
    ];

    /// <summary>The voltage that the regulator holds, 0 while its output is released (VREG.HIZ). VREG has no effect until VREG_CTRL.UNLOCK is set, and
    /// goes no higher than 1.30 V unless VREG_CTRL.DISABLE_VOLTAGE_LIMIT is.</summary>
    public double RegulatorOutputVolts
    {
        get
        {
            const uint unlock = 1u << 13, noLimit = 1u << 8, highImpedance = 1u << 1;
            const double startVolts = 1.10, limitVolts = 1.30;
            if (0 == (registers[RegulatorControl] & unlock)) return startVolts;
            if (0 != (registers[Regulator] & highImpedance)) return 0;
            double volts = RegulatorVolts[(registers[Regulator] >> 4) & 0x1F];
            return 0 != (registers[RegulatorControl] & noLimit) ? volts : Math.Min(limitVolts, volts);
        }
    }

    /// <summary>The core voltage below which the brown-out detector resets the chip; null while it is off.</summary>
    public double? BrownOutVolts => 0 == (registers[BrownOut] & 1) ? null : 0.473 + 0.043 * ((registers[BrownOut] >> 4) & 0x1F);

    /// <summary>POWMAN_IRQ_TIMER.</summary>
    public bool TimerInterruptRaised => 0 != (ReadInterrupts() & registers[InterruptEnable] & TimerInterrupt);

    uint ReadInterrupts() => (0 != (registers[Timer] & Alarm) ? TimerInterrupt : 0) | registers[InterruptForce];

    ulong AlarmMs => (ulong)(registers[AlarmTime] & 0xFFFF) << 48 | (ulong)(registers[AlarmTime + 4] & 0xFFFF) << 32
        | (ulong)(registers[AlarmTime + 8] & 0xFFFF) << 16 | registers[AlarmTime + 12] & 0xFFFF;

    /// <summary>The configured kHz of the selected source: LPOSC_FREQ_KHZ_INT and FRAC, or XOSC's.</summary>
    double ConfiguredKhz(uint integerOffset) =>
        (registers[integerOffset] & 0xFFFF) + (registers[integerOffset + 4] & 0xFFFF) / 65536.0;

    /// <summary>Runs the always-on timer for <paramref name="picoseconds"/>, with the crystal at
    /// <paramref name="xoscHz"/> (0 when it is off).</summary>
    public void Count(ulong picoseconds, ulong xoscHz)
    {
        if (!Running) return;
        double sourceHz, configuredKhz;
        switch (source)
        {
            case TickSource.Xosc: (sourceHz, configuredKhz) = (xoscHz, ConfiguredKhz(0x58)); break;
            case TickSource.Lposc: (sourceHz, configuredKhz) = (LposcHz, ConfiguredKhz(0x50)); break;
            default: return;
        }
        if (0 >= configuredKhz) return;
        fractionMs += picoseconds * 1e-12 * sourceHz / configuredKhz;
        ulong whole = (ulong)fractionMs;
        fractionMs -= whole;
        timeMs += whole;
        CheckAlarm();
    }

    /// <summary>Picoseconds until the alarm, or null when it cannot fire.</summary>
    public ulong? PicosecondsToAlarm(ulong xoscHz)
    {
        if (!Running || 0 == (registers[Timer] & AlarmEnable) || 0 != (registers[Timer] & Alarm)) return null;
        if (0 == (registers[InterruptEnable] & TimerInterrupt)) return null;
        double sourceHz = TickSource.Xosc == source ? xoscHz : TickSource.Lposc == source ? LposcHz : 0;
        double configuredKhz = ConfiguredKhz(TickSource.Xosc == source ? 0x58u : 0x50u);
        if (0 >= sourceHz || 0 >= configuredKhz) return null;
        ulong alarm = AlarmMs;
        double ms = alarm > timeMs ? alarm - timeMs - fractionMs : 0;
        return (ulong)Math.Max(1, Math.Ceiling(ms * configuredKhz / sourceHz * 1e12));
    }

    void CheckAlarm()
    {
        if (0 != (registers[Timer] & AlarmEnable) && timeMs >= AlarmMs) registers[Timer] |= Alarm;
    }

    uint TimerRead()
    {
        uint value = registers[Timer] & ~(UsingXosc | UsingLposc | UsingGpio1kHz | UsingGpio1Hz);
        if (Running)
            value |= source switch
            {
                TickSource.Xosc => UsingXosc,
                TickSource.Lposc => UsingLposc,
                _ => UsingGpio1kHz,
            } | (0 != (value & UseGpio1Hz) ? UsingGpio1Hz : 0);
        return value;
    }

    /// <summary>A write to TIMER (the password already checked): RUN's rise loads SET_TIME; the self-clearing CLEAR
    /// and USE bits act and read 0; ALARM clears where a 1 is written.</summary>
    void WriteTimer(uint before, uint result, uint written)
    {
        uint kept = result & ~(Clear | UseLposc | UseXosc | UseGpio1kHz | Alarm);
        // ALARM is write-one-to-clear: it stays set unless this write carries a 1 there.
        if (0 != (before & Alarm) && 0 == (written & Alarm)) kept |= Alarm;
        if (0 != (result & UseLposc)) source = TickSource.Lposc;
        if (0 != (result & UseXosc)) source = TickSource.Xosc;
        if (0 != (result & UseGpio1kHz)) source = TickSource.Gpio;
        registers[Timer] = kept & 0xF_2777;
        if (0 == (before & Run) && 0 != (kept & Run))
        {
            timeMs = (ulong)(registers[SetTime] & 0xFFFF) << 48 | (ulong)(registers[SetTime + 4] & 0xFFFF) << 32
                | (ulong)(registers[SetTime + 8] & 0xFFFF) << 16 | registers[SetTime + 12] & 0xFFFF;
            fractionMs = 0;
        }
        if (0 != (result & Clear))
        {
            timeMs = 0;
            fractionMs = 0;
        }
        CheckAlarm();
    }

    public Powman()
    {
        registers[0x2C] = 1u << 16;
        registers[0x38] = 0;
    }

    /// <summary>Restores the registers a chip reset restores (not the scratch and boot registers, nor the always-on
    /// timer), and records why.
    /// </summary>
    public void ChipReset(uint reasonBits)
    {
        var kept = new uint[12];
        for (uint i = 0; 12 > i; ++i) kept[i] = registers[0xB0 + 4 * i];
        // The always-on timer runs on through the reset: a Pico 2 W read TIMER 0x00010042 (RUN and ALARM, on the
        // crystal) after picotool rebooted it into a new program. Its time, source, frequency settings, set and alarm
        // times, and interrupt enables are kept with it.
        var timer = new uint[(0x88 - 0x4C) / 4 + 1];
        for (uint i = 0; timer.Length > i; ++i) timer[i] = registers[0x4C + 4 * i];
        uint interruptEnable = registers[InterruptEnable];
        uint doubleTap = registers[0x2C] & 1;
        registers.Reset();
        for (uint i = 0; 12 > i; ++i) registers[0xB0 + 4 * i] = kept[i];
        for (uint i = 0; timer.Length > i; ++i) registers[0x4C + 4 * i] = timer[i];
        registers[InterruptEnable] = interruptEnable;
        registers[0x2C] = reasonBits | doubleTap;
        registers[0x38] = 0;
    }

    /// <summary>Records a reset that leaves the power manager's own registers alone (datasheet table 560), as the glitch
    /// detector's does.</summary>
    public void RecordReset(uint reasonBits) => registers[0x2C] = reasonBits | (registers[0x2C] & 1);

    public uint Read(uint offset) => offset switch
    {
        Timer => TimerRead(),
        ReadTimeUpper => (uint)(timeMs >> 32),
        ReadTimeLower => (uint)timeMs,
        InterruptRaw => (0 != (registers[Timer] & Alarm) ? TimerInterrupt : 0) | (registers[InterruptRaw] & 1),
        InterruptStatus => ReadInterrupts() & registers[InterruptEnable],
        _ => registers.Read(offset),
    };

    public void Write(uint offset, uint value) => WriteAtomic(offset, value, 0);

    public void WriteAtomic(uint offset, uint value, int alias)
    {
        uint current = registers[offset];
        // The scratch and boot registers use all 32 bits and take no password.
        if (0xB0 <= offset && 0xDC >= offset)
        {
            registers.Write(offset, alias switch { 1 => current ^ value, 2 => current | value, 3 => current & ~value, _ => value });
            return;
        }
        if (Password != value >> 16)
        {
            registers[0x00] |= 1;
            return;
        }
        uint low = value & 0xFFFF;
        uint result = alias switch { 1 => current ^ low, 2 => current | low, 3 => current & ~low, _ => low };
        if (0x00 == offset)
        {
            registers.Write(0x00, value);
            return;
        }
        if (Timer == offset)
        {
            // The clear alias of a write-one-to-clear bit clears it: the data names the bits.
            uint written = 3 == alias ? low : 2 == alias ? low : value & 0xFFFF;
            WriteTimer(current, 3 == alias ? (current & ~low) | (low & Alarm) : result, written);
            return;
        }
        registers.Write(offset, result);
        // STATE: the requested power state becomes current at once.
        if (0x38 == offset) registers[0x38] = (registers[0x38] & ~0xFu) | ((registers[0x38] >> 4) & 0xF);
    }
}

/// <summary>
/// The watchdog: the countdown, which loses one a tick of the TICKS block's watchdog generator and requests a reset
/// at zero; the forced reset (CTRL.TRIGGER); and the scratch registers and REASON, which a reset keeps. CTRL's
/// PAUSE_DBG0 and PAUSE_DBG1 pause the countdown while the cores are halted by a debugger.
/// </summary>
public sealed class Watchdog : IRpDevice
{
    readonly RegisterBlock registers = new(RegisterTables.Watchdog);
    uint countdown, reason;

    /// <summary>Called when the watchdog resets the chip, with the REASON value (1 timer, 2 forced).</summary>
    public Action<uint>? ResetRequested { get; set; }

    bool Enabled => 0 != (registers[0x00] & (1u << 30));

    /// <summary>Whether the countdown pauses while the cores are halted by a debugger (CTRL.PAUSE_DBG0 or
    /// PAUSE_DBG1; the cores halt together).</summary>
    public bool PausesForDebug => 0 != (registers[0x00] & 0x0600_0000);

    /// <summary>Counts <paramref name="ticks"/> watchdog ticks; with <paramref name="debugHalted"/>, not while
    /// <see cref="PausesForDebug"/>.</summary>
    public void Count(ulong ticks, bool debugHalted = false)
    {
        if (0 == ticks || !Enabled || (debugHalted && PausesForDebug)) return;
        if (countdown <= ticks)
        {
            countdown = 0;
            reason = 1;
            ResetRequested?.Invoke(1);
        }
        else countdown -= (uint)ticks;
    }

    /// <summary>Clears REASON, as a reset that SYSRESETREQ asked for does.</summary>
    public void ClearReason() => reason = 0;

    /// <summary>Restores every register, the scratch registers included, as the glitch detector's reset does.</summary>
    public void FullReset()
    {
        registers.Reset();
        countdown = 0;
        reason = 0;
    }

    /// <summary>Restores CTRL and the countdown; the scratch registers and REASON stay.</summary>
    public void ChipReset()
    {
        registers.Write(0x00, 0x0700_0000);
        countdown = 0;
    }

    public uint Read(uint offset) => offset switch
    {
        0x00 => (registers[0x00] & ~0xFF_FFFFu) | countdown,
        0x08 => reason,
        _ => registers.Read(offset),
    };

    public void Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x00:
                registers.Write(0x00, value);
                if (0 != (value & (1u << 31)))
                {
                    reason = 2;
                    ResetRequested?.Invoke(2);
                }
                break;
            case 0x04: countdown = value & 0xFF_FFFF; break;
            default: registers.Write(offset, value); break;
        }
    }
}

/// <summary>SYSINFO: the chip ID (an RP2350 at the revision pico-sdk's headers give), the package (QFN60, the
/// RP2350A), and the platform (ASIC).</summary>
public sealed class Sysinfo(bool qfn60 = true) : IRpDevice
{
    public uint Read(uint offset) => offset switch
    {
        0x00 => 0x3000_4927,
        0x04 => qfn60 ? 1u : 0,
        0x08 => 0x2,
        _ => 0,
    };

    public void Write(uint offset, uint value) { }
}

/// <summary>
/// The boot RAM's registers at +0x800: WRITE_ONCE0 and WRITE_ONCE1, whose bits stay set once written, and eight boot
/// locks, which work like SIO spinlocks (a read claims and returns 1 &lt;&lt; n, or 0 if already claimed; a write
/// releases).
/// </summary>
public sealed class BootRamRegisters : IRpDevice
{
    uint writeOnce0, writeOnce1, claimed;

    public void Reset() => writeOnce0 = writeOnce1 = claimed = 0;

    public uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x800: return writeOnce0;
            case 0x804: return writeOnce1;
            case 0x808: return ~claimed & 0xFF;
            case >= 0x80C and <= 0x828:
            {
                uint bit = 1u << (int)((offset - 0x80C) / 4);
                if (0 != (claimed & bit)) return 0;
                claimed |= bit;
                return bit;
            }
            default: return 0;
        }
    }

    public void Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x800: writeOnce0 |= value; break;
            case 0x804: writeOnce1 |= value; break;
            case >= 0x80C and <= 0x828: claimed &= ~(1u << (int)((offset - 0x80C) / 4)); break;
        }
    }
}
