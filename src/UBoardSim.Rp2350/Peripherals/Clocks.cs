// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, chapter 8 (clocks: the clock generators, XOSC, ROSC, PLL, and the tick generators)
// and sections 7.5 (resets) and 7.4 (power-on state machine); pico-sdk src/rp2350/hardware_regs.

using UBoardSim.Rp2040.Peripherals;

namespace UBoardSim.Rp2350.Peripherals;

/// <summary>The crystal oscillator: stable as soon as it is enabled (CTRL.ENABLE 0xFAB), or never without a crystal.</summary>
public sealed class Xosc(ulong crystalHertz = Xosc.CrystalHz) : IRpDevice
{
    /// <summary>The frequency of a Raspberry Pi Pico 2's crystal, which the boot ROM's USB drive expects.</summary>
    public const ulong CrystalHz = 12_000_000;
    readonly RegisterBlock registers = new(RegisterTables.Xosc);

    public bool Enabled => 0xFAB == ((registers[0x00] >> 12) & 0xFFF);

    /// <summary>The oscillator's output.</summary>
    public ulong Hertz => Enabled ? crystalHertz : 0;

    public void Reset()
    {
        registers.Reset();
        ++Changes;
    }

    public uint Read(uint offset) => offset switch
    {
        // STATUS: STABLE and ENABLED, FREQ_RANGE 1-15 MHz.
        0x04 => !Enabled ? 0 : 0 == crystalHertz ? 0x1000u : 0x8000_1000,
        _ => registers.Read(offset),
    };

    /// <summary>Counts the writes, any of which may change the output's frequency.</summary>
    public uint Changes { get; private set; }

    public void Write(uint offset, uint value)
    {
        registers.Write(offset, value);
        ++Changes;
    }
}

/// <summary>
/// The ring oscillator, taken to run at a nominal 96 MHz before its output divider whatever its drive settings
/// (the boot ROM's ~12 MHz at reset with a divisor of 8, ~48 MHz once it sets 2). CTRL comes out of reset enabled
/// (0xFAB) at the lowest range (0xAA0). DIV is 0xAA00 plus the divisor (0 for 256).
/// </summary>
public sealed class Rosc : IRpDevice
{
    public const ulong OscillatorHz = 96_000_000;
    const uint ResetDivisor = 8;
    readonly RegisterBlock registers = new(RegisterTables.Rosc);
    long randomCount;

    public Rosc() => Reset();

    public void Reset()
    {
        registers.Reset();
        registers[0x00] = 0x00FA_BAA0;
        registers[0x14] = 0xAA00 + ResetDivisor;
        ++Changes;
    }

    public bool Enabled => 0xD1E != ((registers[0x00] >> 12) & 0xFFF);

    /// <summary>The divided output frequency (0 when disabled).</summary>
    public ulong OutputHz
    {
        get
        {
            if (!Enabled) return 0;
            uint div = registers[0x14];
            uint divisor = 0xAA00 == (div & 0xFF00) ? (0 == (div & 0xFF) ? 256u : div & 0xFF) : 256u;
            return OscillatorHz / divisor;
        }
    }

    public uint Read(uint offset) => offset switch
    {
        // STATUS: STABLE, DIV_RUNNING, and ENABLED.
        0x1C => Enabled ? 0x8001_1000u : 0,
        // RANDOMBIT: a varying bit.
        0x20 => (uint)(++randomCount & 1),
        _ => registers.Read(offset),
    };

    /// <summary>Counts the writes, any of which may change the output's frequency.</summary>
    public uint Changes { get; private set; }

    public void Write(uint offset, uint value)
    {
        registers.Write(offset, value);
        ++Changes;
    }
}

/// <summary>A PLL: locked whenever it is powered, with output reference / REFDIV * FBDIV / (POSTDIV1 * POSTDIV2).
/// </summary>
public sealed class Pll : IRpDevice
{
    readonly RegisterBlock registers = new(RegisterTables.Pll);

    public void Reset()
    {
        registers.Reset();
        ++Changes;
    }

    bool Powered => 0 == (registers[0x04] & 0x21);

    /// <summary>The output frequency from a <paramref name="referenceHz"/> reference, or 0 when off.</summary>
    public ulong OutputHz(ulong referenceHz)
    {
        uint cs = registers[0x00];
        if (0 != (cs & (1u << 8))) return referenceHz;
        uint refdiv = Math.Max(1, cs & 0x3F);
        uint fbdiv = registers[0x08] & 0xFFF;
        uint prim = registers[0x0C];
        uint postdiv1 = Math.Max(1, (prim >> 16) & 7), postdiv2 = Math.Max(1, (prim >> 12) & 7);
        if (!Powered || 0 != (registers[0x04] & 8) || 0 == fbdiv) return 0;
        return referenceHz / refdiv * fbdiv / (postdiv1 * postdiv2);
    }

    public uint Read(uint offset) => offset switch
    {
        0x00 => registers.Read(0x00) | (Powered ? 1u << 31 : 0),
        _ => registers.Read(offset),
    };

    /// <summary>Counts the writes, any of which may change the output's frequency.</summary>
    public uint Changes { get; private set; }

    public void Write(uint offset, uint value)
    {
        registers.Write(offset, value);
        ++Changes;
    }
}

/// <summary>
/// The clock generators: the frequencies of clk_ref, clk_sys, clk_peri, clk_usb, clk_adc, and clk_hstx from their
/// selected sources and dividers, the SELECTED registers of the glitchless clk_ref and clk_sys, and the frequency
/// counter (FC0), which finishes at once. The GPIN inputs and the low-power oscillator are taken as stopped and
/// 32.768 kHz.
/// </summary>
public sealed class Clocks(Xosc xosc, Rosc rosc, Pll pllSys, Pll pllUsb) : IRpDevice
{
    // The frequencies that every round asks for, worked out again after a write to a clock's register.
    uint changes, computedFor = uint.MaxValue;
    ulong referenceHz, systemHz, peripheralHz, adcHz, hstxHz;

    void Refresh()
    {
        uint now = changes + xosc.Changes + rosc.Changes + pllSys.Changes + pllUsb.Changes;
        if (now == computedFor) return;
        computedFor = now;
        (referenceHz, systemHz, peripheralHz, adcHz, hstxHz) = (ReferenceHzNow, SystemHzNow, PeripheralHzNow, AdcHzNow, HstxHzNow);
    }

    /// <summary>clk_ref's frequency.</summary>
    public ulong ReferenceHz
    {
        get
        {
            Refresh();
            return referenceHz;
        }
    }

    /// <summary>clk_sys's frequency.</summary>
    public ulong SystemHz
    {
        get
        {
            Refresh();
            return systemHz;
        }
    }

    /// <summary>clk_peri's frequency.</summary>
    public ulong PeripheralHz
    {
        get
        {
            Refresh();
            return peripheralHz;
        }
    }

    /// <summary>clk_adc's frequency.</summary>
    public ulong AdcHz
    {
        get
        {
            Refresh();
            return adcHz;
        }
    }

    /// <summary>clk_hstx's frequency.</summary>
    public ulong HstxHz
    {
        get
        {
            Refresh();
            return hstxHz;
        }
    }

    public const ulong LowPowerOscillatorHz = 32_768;
    readonly RegisterBlock registers = new(RegisterTables.Clocks);

    public void Reset()
    {
        registers.Reset();
        ++changes;
    }

    ulong XoscHz => xosc.Hertz;

    /// <summary>clk_ref: ROSC, the auxiliary source (PLL_USB), XOSC, or the low-power oscillator, over an 8-bit
    /// divisor.</summary>
    ulong ReferenceHzNow
    {
        get
        {
            uint ctrl = registers[0x30];
            ulong source = (ctrl & 3) switch
            {
                0 => rosc.OutputHz,
                1 => 0 == ((ctrl >> 5) & 3) ? pllUsb.OutputHz(XoscHz) : 0,
                2 => XoscHz,
                _ => LowPowerOscillatorHz,
            };
            uint divisor = (registers[0x34] >> 16) & 0xFF;
            return source / (0 == divisor ? 256u : divisor);
        }
    }

    /// <summary>clk_sys: clk_ref or the auxiliary source (PLL_SYS, PLL_USB, ROSC, or XOSC), over a 16.16 divisor.
    /// </summary>
    ulong SystemHzNow
    {
        get
        {
            uint ctrl = registers[0x3C];
            ulong source = 0 == (ctrl & 1) ? ReferenceHzNow : ((ctrl >> 5) & 7) switch
            {
                0 => pllSys.OutputHz(XoscHz),
                1 => pllUsb.OutputHz(XoscHz),
                2 => rosc.OutputHz,
                3 => XoscHz,
                _ => 0,
            };
            uint div = registers[0x40];
            ulong divisor = 0 == div >> 16 ? 1UL << 32 : div;
            return (ulong)((UInt128)source * 65536 / divisor);
        }
    }

    /// <summary>An auxiliary-only generator (clk_peri, clk_hstx, clk_usb, clk_adc) at <paramref name="ctrlOffset"/>,
    /// with its integer divisor of <paramref name="divisorBits"/> bits: 0 when not enabled.</summary>
    ulong AuxiliaryHz(uint ctrlOffset, uint divisorBits, bool peripheral)
    {
        uint ctrl = registers[ctrlOffset];
        if (0 == (ctrl & (1u << 11)) || 0 != (ctrl & (1u << 10))) return 0;
        uint aux = (ctrl >> 5) & 7;
        ulong source = peripheral
            ? aux switch { 0 => SystemHzNow, 1 => pllSys.OutputHz(XoscHz), 2 => pllUsb.OutputHz(XoscHz), 3 => rosc.OutputHz, 4 => XoscHz, _ => 0 }
            : aux switch { 0 => pllUsb.OutputHz(XoscHz), 1 => pllSys.OutputHz(XoscHz), 2 => rosc.OutputHz, 3 => XoscHz, _ => 0 };
        uint divisor = (registers[ctrlOffset + 4] >> 16) & ((1u << (int)divisorBits) - 1);
        return source / (0 == divisor ? 1u << (int)divisorBits : divisor);
    }

    ulong PeripheralHzNow => AuxiliaryHz(0x48, 2, true);

    /// <summary>clk_hstx: CLK_HSTX_CTRL's AUXSRC (clk_sys, pll_sys, pll_usb, or a GPIN input, taken as stopped) and
    /// CLK_HSTX_DIV's 2-bit integer divisor (0 dividing by 4).</summary>
    ulong HstxHzNow
    {
        get
        {
            uint ctrl = registers[0x54];
            if (0 == (ctrl & (1u << 11)) || 0 != (ctrl & (1u << 10))) return 0;
            ulong source = ((ctrl >> 5) & 7) switch
            {
                0 => SystemHzNow, 1 => pllSys.OutputHz(XoscHz), 2 => pllUsb.OutputHz(XoscHz), _ => 0,
            };
            uint divisor = (registers[0x58] >> 16) & 3;
            return source / (0 == divisor ? 4u : divisor);
        }
    }
    public ulong UsbHz => AuxiliaryHz(0x60, 4, false);
    ulong AdcHzNow => AuxiliaryHz(0x6C, 4, false);

    public uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x38: return 1u << (int)(registers[0x30] & 3);
            case 0x44: return 1u << (int)(registers[0x3C] & 1);
            case 0x48 or 0x54 or 0x60 or 0x6C:
            {
                uint ctrl = registers[offset];
                return 0 != (ctrl & (1u << 11)) ? ctrl | (1u << 28) : ctrl & ~(1u << 28);
            }
            // FC0_STATUS: DONE (bit 4) once a source is chosen.
            case 0xA4: return 0 != registers[0xA0] ? 0x10u : 0;
            case 0xA8: return (uint)(Measure(registers[0xA0]) / 1000) << 5;
            default: return registers.Read(offset);
        }
    }

    /// <summary>The frequency counter's measurement of a source (FC0_SRC numbering: 6 and 7 are the GPIN inputs, taken
    /// as stopped).</summary>
    ulong Measure(uint source) => source switch
    {
        1 => pllSys.OutputHz(XoscHz),
        2 => pllUsb.OutputHz(XoscHz),
        3 => rosc.OutputHz,
        4 => rosc.OutputHz,
        5 => XoscHz,
        8 => ReferenceHzNow,
        9 => SystemHzNow,
        10 => PeripheralHzNow,
        11 => UsbHz,
        12 => AdcHzNow,
        13 => AuxiliaryHz(0x54, 2, true),
        14 => LowPowerOscillatorHz,
        _ => 0,
    };

    public void Write(uint offset, uint value)
    {
        registers.Write(offset, value);
        ++changes;
    }
}

/// <summary>The reset controller: a block is out of reset (RESET_DONE) as soon as its RESET bit is cleared.</summary>
public sealed class Resets : IRpDevice, ISecurityFilter
{
    public const uint AllBlocks = 0x1FFF_FFFF;
    readonly RegisterBlock registers = new(RegisterTables.Resets);

    /// <summary>The blocks held in reset (bit n is block n, in the datasheet's order).</summary>
    public uint InReset => registers[0x00];

    public void Reset() => registers.Reset();

    public uint Read(uint offset) => 0x08 == offset ? ~registers[0x00] & AllBlocks : registers.Read(offset);

    /// <summary>Called after RESET is written, with the blocks newly put into reset.</summary>
    public Action<uint>? BlocksReset { get; set; }

    /// <summary>The blocks whose resets the Non-secure state reaches: those that it may use.</summary>
    public Func<uint>? NonSecureBlocks { get; init; }

    public uint NonSecureBits(uint offset) => NonSecureBlocks?.Invoke() ?? 0;

    public void Write(uint offset, uint value)
    {
        uint before = registers[0x00];
        registers.Write(offset, value);
        uint entering = registers[0x00] & ~before;
        if (0x00 == offset && 0 != entering) BlocksReset?.Invoke(entering);
    }
}

/// <summary>The power-on state machine: every domain is powered (DONE reads all set), but core 1 while FRCE_OFF's PROC1 bit holds
/// it in reset. The other FRCE_OFF bits and WDSEL hold their values only, and FRCE_ON does nothing on production chips.</summary>
public sealed class Psm : IRpDevice
{
    readonly RegisterBlock registers = new(RegisterTables.Psm);

    const uint ForceOff = 0x04, Done = 0x0C, Core1 = 1u << 24;

    /// <summary>Called when FRCE_OFF's PROC1 bit changes: true while core 1 is held in reset.</summary>
    public Action<bool>? Core1Held { get; set; }

    public void Reset() => registers.Reset();

    public uint Read(uint offset) => Done == offset ? 0x01FF_FFFF & ~(registers[ForceOff] & Core1) : registers.Read(offset);

    public void Write(uint offset, uint value)
    {
        uint previous = registers[ForceOff];
        registers.Write(offset, value);
        uint forced = registers[ForceOff];
        if (0 != ((previous ^ forced) & Core1)) Core1Held?.Invoke(0 != (forced & Core1));
    }
}

/// <summary>
/// The tick generators: each of the six (core 0 and 1 SysTick, TIMER0, TIMER1, the watchdog, and RISC-V) divides
/// clk_ref by its CYCLES while enabled, and COUNT reports the cycles left to the next tick.
/// </summary>
public sealed class Ticks : IRpDevice
{
    public const int Proc0 = 0, Proc1 = 1, Timer0 = 2, Timer1 = 3, Watchdog = 4, RiscV = 5;
    readonly uint[] control = new uint[6], cycles = new uint[6];
    readonly ulong[] pending = new ulong[6];

    public void Reset()
    {
        Array.Clear(control);
        Array.Clear(cycles);
        Array.Clear(pending);
    }

    bool Running(int tick) => 0 != (control[tick] & 1) && 0 != cycles[tick];

    /// <summary>Counts <paramref name="referenceCycles"/> cycles of clk_ref into tick generator
    /// <paramref name="tick"/>; returns the ticks generated.</summary>
    public ulong Count(int tick, ulong referenceCycles)
    {
        if (!Running(tick)) return 0;
        pending[tick] += referenceCycles;
        ulong ticks = pending[tick] / cycles[tick];
        pending[tick] -= ticks * cycles[tick];
        return ticks;
    }

    /// <summary>Cycles of clk_ref until tick generator <paramref name="tick"/> ticks next, or null when it is off.
    /// </summary>
    public ulong? CyclesToNextTick(int tick) => Running(tick) ? cycles[tick] - pending[tick] : null;

    public uint Read(uint offset)
    {
        int tick = (int)(offset / 12);
        if (6 <= tick) return 0;
        return (offset % 12) switch
        {
            0 => control[tick] | (Running(tick) ? 2u : 0),
            4 => cycles[tick],
            _ => Running(tick) ? (uint)(cycles[tick] - pending[tick]) : 0,
        };
    }

    public void Write(uint offset, uint value)
    {
        int tick = (int)(offset / 12);
        if (6 <= tick) return;
        switch (offset % 12)
        {
            case 0: control[tick] = value & 1; break;
            case 4:
                cycles[tick] = value & 0x1FF;
                pending[tick] = 0;
                break;
        }
    }
}
