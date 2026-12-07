// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, sections 2.15 (clocks), 2.16 (XOSC), 2.17 (ROSC), 2.18 (PLL), 2.14 (resets), and 2.13
// (power-on state machine); pico-sdk src/rp2040/hardware_regs.

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>The crystal oscillator: stable as soon as it is enabled.</summary>
public sealed class Xosc : IRpDevice
{
    public const ulong CrystalHz = 12_000_000;
    readonly RegisterMemory registers = new((0x00, 0x88A), (0x0C, 0xC4));

    /// <summary>CTRL ENABLE is 0xFAB.</summary>
    public bool Enabled => 0xFAB == ((registers[0x00] >> 12) & 0xFFF);

    public uint Read(uint offset) => offset switch
    {
        // STATUS: STABLE and ENABLED, FREQ_RANGE 1-15 MHz.
        0x04 => Enabled ? 0x8000_1000u : 0,
        _ => registers[offset],
    };

    public void Write(uint offset, uint value) => registers[offset] = value;
}

/// <summary>The ring oscillator, taken to run at its nominal 6.5 MHz whatever its drive settings.</summary>
public sealed class Rosc : IRpDevice
{
    public const ulong NominalHz = 6_500_000;
    readonly RegisterMemory registers = new((0x00, 0xFABAA0), (0x10, 1), (0x20, 0x08));

    public uint Read(uint offset) => offset switch
    {
        // STATUS: STABLE and ENABLED.
        0x18 => 0x8000_1000,
        // RANDOMBIT: a varying bit.
        0x1C => (uint)(++randomCount & 1),
        _ => registers[offset],
    };

    long randomCount;

    public void Write(uint offset, uint value) => registers[offset] = value;
}

/// <summary>A PLL: locked whenever it is powered, with output reference / REFDIV * FBDIV / (POSTDIV1 * POSTDIV2).
/// </summary>
public sealed class Pll : IRpDevice
{
    readonly RegisterMemory registers = new((0x00, 1), (0x04, 0x2D), (0x0C, 0x77000));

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
        0x00 => registers[0x00] | (Powered ? 1u << 31 : 0),
        _ => registers[offset],
    };

    public void Write(uint offset, uint value) => registers[offset] = 0x00 == offset ? value & 0x13F : value;
}

/// <summary>
/// The clock generators: the frequencies of clk_ref, clk_sys, and clk_peri from their selected sources and dividers,
/// the SELECTED registers of the glitchless clk_ref and clk_sys, and the frequency counter (FC0), which finishes at
/// once and also measures clk_usb, clk_adc, and clk_rtc. The GPIN inputs are taken as stopped.
/// </summary>
public sealed class Clocks(Xosc xosc, Pll pllSys, Pll pllUsb) : IRpDevice
{
    readonly RegisterMemory registers = new((0x34, 0x100), (0x40, 0x100), (0x58, 0x100), (0x64, 0x100), (0x70, 0x100),
        (0x80, 0), (0x84, 0), (0x88, 0x1FF_FFFF), (0x8C, 1), (0x90, 8), (0xA0, 0xFFFF_FFFF), (0xA4, 0x7FFF),
        (0xA8, 0xFFFF_FFFF), (0xAC, 0x7FFF));
    uint frequencyResult;

    ulong XoscHz => xosc.Enabled ? Xosc.CrystalHz : 0;

    ulong PllSysHz => pllSys.OutputHz(XoscHz);

    ulong PllUsbHz => pllUsb.OutputHz(XoscHz);

    public ulong RefHz
    {
        get
        {
            uint ctrl = registers[0x30];
            ulong source = (ctrl & 3) switch
            {
                0 => Rosc.NominalHz,
                1 => ((ctrl >> 5) & 3) switch { 0 => PllUsbHz, _ => 0 },
                _ => XoscHz,
            };
            uint divider = (registers[0x34] >> 8) & 3;
            return 0 == divider ? source / 4 : source / divider;
        }
    }

    public ulong SysHz
    {
        get
        {
            uint ctrl = registers[0x3C];
            ulong source = 0 == (ctrl & 1) ? RefHz : ((ctrl >> 5) & 7) switch
            {
                0 => PllSysHz,
                1 => PllUsbHz,
                2 => Rosc.NominalHz,
                3 => XoscHz,
                _ => 0,
            };
            // DIV: INT (bits 8 to 31, 0 meaning 2^24) and FRAC (bits 0 to 7).
            uint div = registers[0x40];
            ulong whole = div >> 8;
            if (0 == whole) whole = 1u << 24;
            return (ulong)((UInt128)source * 256 / (whole * 256 + (div & 0xFF)));
        }
    }

    public ulong PeriHz
    {
        get
        {
            uint ctrl = registers[0x48];
            if (0 == (ctrl & (1u << 11))) return 0;
            return ((ctrl >> 5) & 7) switch
            {
                0 => SysHz,
                1 => PllSysHz,
                2 => PllUsbHz,
                3 => Rosc.NominalHz,
                4 => XoscHz,
                _ => 0,
            };
        }
    }

    public ulong UsbHz => AuxiliaryHz(0x54, 0x58, false);

    public ulong AdcHz => AuxiliaryHz(0x60, 0x64, false);

    /// <summary>clk_usb, clk_adc, or clk_rtc: ENABLE (bit 11), AUXSRC (bits 5 to 7: pll_usb, pll_sys, rosc, xosc),
    /// and the divider (clk_rtc's with a fraction).</summary>
    ulong AuxiliaryHz(uint controlOffset, uint dividerOffset, bool fractional)
    {
        uint ctrl = registers[controlOffset];
        if (0 == (ctrl & (1u << 11))) return 0;
        ulong source = ((ctrl >> 5) & 7) switch { 0 => PllUsbHz, 1 => PllSysHz, 2 => Rosc.NominalHz, 3 => XoscHz, _ => 0 };
        uint div = registers[dividerOffset];
        if (!fractional) return source / Math.Max(1u, (div >> 8) & 3);
        ulong whole = div >> 8;
        if (0 == whole) whole = 1u << 24;
        return (ulong)((UInt128)source * 256 / (whole * 256 + (div & 0xFF)));
    }

    ulong SourceHz(uint source) => source switch
    {
        1 => PllSysHz,
        2 => PllUsbHz,
        3 or 4 => Rosc.NominalHz,
        5 => XoscHz,
        8 => RefHz,
        9 => SysHz,
        10 => PeriHz,
        11 => AuxiliaryHz(0x54, 0x58, false),
        12 => AuxiliaryHz(0x60, 0x64, false),
        13 => AuxiliaryHz(0x6C, 0x70, true),
        _ => 0,
    };

    public uint Read(uint offset) => offset switch
    {
        0x38 => 1u << (int)(registers[0x30] & 3),
        0x44 => 1u << (int)(registers[0x3C] & 1),
        0x08 or 0x14 or 0x20 or 0x2C or 0x50 or 0x5C or 0x68 or 0x74 => 1,
        // FC0_STATUS: DONE.
        0x98 => 0x10,
        0x9C => frequencyResult,
        0xB0 => 0xFFFF_FFFF,
        0xB4 => 0x7FFF,
        _ => registers[offset],
    };

    public void Write(uint offset, uint value)
    {
        registers[offset] = value;
        // FC0_SRC starts a count: RESULT holds kHz in bits 5 to 29 and a fraction in 0 to 4.
        if (0x94 == offset)
        {
            ulong hz = SourceHz(value & 0xFF);
            frequencyResult = (uint)(hz * 32 / 1000) & 0x3FFF_FFFF;
        }
    }
}

/// <summary>The reset controller: a block is out of reset (RESET_DONE) as soon as its RESET bit is cleared.</summary>
public sealed class Resets : IRpDevice
{
    public const uint AllBlocks = 0x01FF_FFFF;
    uint reset = AllBlocks;
    uint watchdogSelect;

    /// <summary>The blocks held in reset (bit n is block n, in the datasheet's order).</summary>
    public uint InReset => reset;

    public uint Read(uint offset) => offset switch
    {
        0x00 => reset,
        0x04 => watchdogSelect,
        0x08 => ~reset & AllBlocks,
        _ => 0,
    };

    /// <summary>Called after RESET is written, with the blocks newly put into reset.</summary>
    public Action<uint>? BlocksReset { get; set; }

    public void Write(uint offset, uint value)
    {
        if (0x00 == offset)
        {
            uint entering = value & AllBlocks & ~reset;
            reset = value & AllBlocks;
            if (0 != entering) BlocksReset?.Invoke(entering);
        }
        else if (0x04 == offset) watchdogSelect = value & AllBlocks;
    }
}

/// <summary>The power-on state machine: every domain is powered (DONE reads all set).</summary>
public sealed class Psm : IRpDevice
{
    readonly RegisterMemory registers = new();

    public uint Read(uint offset) => 0x0C == offset ? 0x1_FFFF : registers[offset];

    public void Write(uint offset, uint value) => registers[offset] = value;
}
