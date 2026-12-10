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
/// regulator, brown-out detector, and always-on timer are registers only.
/// </summary>
public sealed class Powman : IRpAtomicDevice
{
    const uint Password = 0x5AFE;
    readonly RegisterBlock registers = new(RegisterTables.Powman);

    public Powman()
    {
        registers[0x2C] = 1u << 16;
        registers[0x38] = 0;
    }

    /// <summary>Restores the registers a chip reset restores (not the scratch and boot registers), and records why.
    /// </summary>
    public void ChipReset(uint reasonBits)
    {
        var kept = new uint[12];
        for (uint i = 0; 12 > i; ++i) kept[i] = registers[0xB0 + 4 * i];
        uint doubleTap = registers[0x2C] & 1;
        registers.Reset();
        for (uint i = 0; 12 > i; ++i) registers[0xB0 + 4 * i] = kept[i];
        registers[0x2C] = reasonBits | doubleTap;
        registers[0x38] = 0;
    }

    public uint Read(uint offset) => registers.Read(offset);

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

/// <summary>
/// The access control registers: writes need the password 0xACCE in their upper half, except to GPIO_NSMASK0 and
/// GPIO_NSMASK1 (datasheet section 10.6); CFGRESET restores every register but LOCK and FORCE_CORE_NS. The
/// permissions are kept but not enforced.
/// </summary>
public sealed class Accessctrl : IRpAtomicDevice
{
    const uint Password = 0xACCE;
    const uint GpioNsMask0 = 0x0C, GpioNsMask1 = 0x10;
    readonly RegisterBlock registers = new(RegisterTables.Accessctrl);

    public void Reset() => registers.Reset();

    public uint Read(uint offset) => registers.Read(offset);

    public void Write(uint offset, uint value) => WriteAtomic(offset, value, 0);

    public void WriteAtomic(uint offset, uint value, int alias)
    {
        if (GpioNsMask0 == offset || GpioNsMask1 == offset)
        {
            // All 32 bits are the mask, so these take no password.
            uint mask = registers[offset];
            registers.Write(offset, alias switch { 1 => mask ^ value, 2 => mask | value, 3 => mask & ~value, _ => value });
            return;
        }
        if (Password != value >> 16) return;
        uint low = value & 0xFFFF;
        if (0x08 == offset)
        {
            if (0 == (low & 1)) return;
            uint lockValue = registers[0x00], forceNs = registers[0x04];
            registers.Reset();
            registers[0x00] = lockValue;
            registers[0x04] = forceNs;
            return;
        }
        uint current = registers[offset];
        uint result = alias switch { 1 => current ^ low, 2 => current | low, 3 => current & ~low, _ => low };
        registers.Write(offset, (current & 0xFFFF_0000) | result);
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
