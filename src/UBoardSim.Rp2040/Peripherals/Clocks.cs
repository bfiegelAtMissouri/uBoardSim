// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, sections 2.15 (clocks), 2.16 (XOSC), 2.17 (ROSC), 2.18 (PLL), 2.14 (resets), and 2.13
// (power-on state machine); pico-sdk src/rp2040/hardware_regs.

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>The crystal oscillator: stable as soon as it is enabled, and never without a crystal.</summary>
/// <param name="crystalHertz">The crystal's frequency; 0 for no crystal between XIN and XOUT.</param>
public sealed class Xosc(ulong crystalHertz = Xosc.CrystalHz) : IRpDevice
{
    /// <summary>The frequency of a Raspberry Pi Pico's crystal, which the boot ROM's USB drive needs.</summary>
    public const ulong CrystalHz = 12_000_000;

    /// <summary>The oscillator's output.</summary>
    public ulong Hertz => Enabled ? crystalHertz : 0;

    readonly RegisterMemory registers = new((0x00, 0x88A), (0x0C, 0xC4));

    /// <summary>Off at power-up; a write to CTRL enables it unless its ENABLE field is DISABLE (0xD1E), since the header
    /// says an invalid setting enables the oscillator.</summary>
    public bool Enabled { get; private set; }

    public uint Read(uint offset) => offset switch
    {
        // STATUS: STABLE and ENABLED, FREQ_RANGE 1-15 MHz.
        0x04 => !Enabled ? 0 : 0 == crystalHertz ? 0x1000u : 0x8000_1000,
        _ => registers[offset],
    };

    /// <summary>Counts the writes, any of which may change the output's frequency.</summary>
    public uint Changes { get; private set; }

    public void Write(uint offset, uint value)
    {
        registers[offset] = value;
        if (0x00 == offset) Enabled = 0xD1E != ((value >> 12) & 0xFFF);
        ++Changes;
    }
}

/// <summary>
/// The ring oscillator: a ring of 8, 6, 4, or 2 delay stages (CTRL.FREQ_RANGE LOW, MEDIUM, HIGH, or TOOHIGH; any other
/// value is taken as LOW), each stage's delay divided by 1 plus the number of its drive-strength bits set in FREQA and
/// FREQB (all taken as 0 unless the register's PASSWD field is 0x9696), and the output divider DIV. The ring frequency
/// with 8 stages at drive strength 0, <see cref="RingHz"/>, is fitted to a Raspberry Pi Pico, whose ROSC_CLKSRC
/// measured 5337 kHz with DIV dividing by 16; the frequencies at other settings, and the drive strengths' effect, are
/// unverified.
/// </summary>
public sealed class Rosc : IRpDevice
{
    /// <summary>The fitted ring frequency with all 8 stages at drive strength 0.</summary>
    public const ulong RingHz = 85_392_000;

    /// <summary>The output at the reset settings (8 stages, DIV 16).</summary>
    public const ulong ResetHz = RingHz / 16;
    const uint Password = 0x9696, Disable = 0xD1E;

    // CTRL: ENABLE 0xFAB, FREQ_RANGE 0xAA0; DIV: 0xAA0 + 16 (the header's "resets to div=16"); PHASE: ENABLE.
    readonly RegisterMemory registers = new((0x00, 0xFABAA0), (0x10, 0xAB0), (0x14, 0x08));

    /// <summary>The oscillator's output (after DIV), or 0 when CTRL.ENABLE is DISABLE.</summary>
    public ulong OutputHz
    {
        get
        {
            uint ctrl = registers[0x00];
            if (Disable == ((ctrl >> 12) & 0xFFF)) return 0;
            int firstStage = (ctrl & 0xFFF) switch { 0xFA5 => 2, 0xFA7 => 4, 0xFA6 => 6, _ => 0 };
            // The ring's period is twice the sum of its stages' delays; a stage at drive strength 0 has delay 1.
            double delay = 0;
            for (int stage = firstStage; 8 > stage; ++stage) delay += 1.0 / (1 + DriveBits(stage));
            double ringHz = RingHz * 8.0 / delay;
            uint divider = registers[0x10] & 0xFFF;
            uint divide = divider - 0xAA0;
            if (0 == divide) divide = 32;
            else if (31 < divide) divide = 31;
            return (ulong)Math.Round(ringHz / divide);
        }
    }

    /// <summary>The number of drive-strength bits set for <paramref name="stage"/>.</summary>
    int DriveBits(int stage)
    {
        uint value = registers[4 > stage ? 0x04u : 0x08u];
        if (Password != value >> 16) return 0;
        return System.Numerics.BitOperations.PopCount((value >> (4 * (stage & 3))) & 7);
    }

    public uint Read(uint offset) => offset switch
    {
        // STATUS: STABLE and ENABLED.
        0x18 => 0x8000_1000,
        // RANDOMBIT: a varying bit.
        0x1C => (uint)(++randomCount & 1),
        _ => registers[offset],
    };

    long randomCount;

    /// <summary>Counts the writes, any of which may change the output's frequency.</summary>
    public uint Changes { get; private set; }

    public void Write(uint offset, uint value)
    {
        registers[offset] = value;
        ++Changes;
    }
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

    /// <summary>Counts the writes, any of which may change the output's frequency.</summary>
    public uint Changes { get; private set; }

    public void Write(uint offset, uint value)
    {
        registers[offset] = 0x00 == offset ? value & 0x13F : value;
        ++Changes;
    }
}

/// <summary>
/// The clock generators: the frequencies of clk_ref, clk_sys, and clk_peri from their selected sources and dividers,
/// the SELECTED registers of the glitchless clk_ref and clk_sys, and the frequency counter (FC0), which finishes at
/// once and also measures clk_usb, clk_adc, and clk_rtc. The GPIN inputs are taken as stopped.
/// </summary>
public sealed class Clocks(Xosc xosc, Rosc rosc, Pll pllSys, Pll pllUsb) : IRpDevice
{
    // The frequencies that every round asks for, worked out again after a write to a clock's register.
    uint changes, computedFor = uint.MaxValue;
    ulong refHz, sysHz, periHz, adcHz, rtcHz;

    void Refresh()
    {
        uint now = changes + xosc.Changes + rosc.Changes + pllSys.Changes + pllUsb.Changes;
        if (now == computedFor) return;
        computedFor = now;
        (refHz, sysHz, periHz, adcHz, rtcHz) = (RefHzNow, SysHzNow, PeriHzNow, AdcHzNow, RtcHzNow);
    }

    /// <summary>clk_ref's frequency.</summary>
    public ulong RefHz
    {
        get
        {
            Refresh();
            return refHz;
        }
    }

    /// <summary>clk_sys's frequency.</summary>
    public ulong SysHz
    {
        get
        {
            Refresh();
            return sysHz;
        }
    }

    /// <summary>clk_peri's frequency.</summary>
    public ulong PeriHz
    {
        get
        {
            Refresh();
            return periHz;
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

    /// <summary>clk_rtc's frequency.</summary>
    public ulong RtcHz
    {
        get
        {
            Refresh();
            return rtcHz;
        }
    }

    readonly RegisterMemory registers = new((0x34, 0x100), (0x40, 0x100), (0x58, 0x100), (0x64, 0x100), (0x70, 0x100),
        (0x80, 0), (0x84, 0), (0x88, 0x1FF_FFFF), (0x8C, 1), (0x90, 8), (0xA0, 0xFFFF_FFFF), (0xA4, 0x7FFF),
        (0xA8, 0xFFFF_FFFF), (0xAC, 0x7FFF));
    uint frequencyResult;

    ulong XoscHz => xosc.Hertz;

    ulong PllSysHz => pllSys.OutputHz(XoscHz);

    ulong PllUsbHz => pllUsb.OutputHz(XoscHz);

    ulong RefHzNow
    {
        get
        {
            uint ctrl = registers[0x30];
            ulong source = (ctrl & 3) switch
            {
                0 => rosc.OutputHz,
                1 => ((ctrl >> 5) & 3) switch { 0 => PllUsbHz, _ => 0 },
                _ => XoscHz,
            };
            uint divider = (registers[0x34] >> 8) & 3;
            return 0 == divider ? source / 4 : source / divider;
        }
    }

    ulong SysHzNow
    {
        get
        {
            uint ctrl = registers[0x3C];
            ulong source = 0 == (ctrl & 1) ? RefHzNow : ((ctrl >> 5) & 7) switch
            {
                0 => PllSysHz,
                1 => PllUsbHz,
                2 => rosc.OutputHz,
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

    ulong PeriHzNow
    {
        get
        {
            uint ctrl = registers[0x48];
            if (0 == (ctrl & (1u << 11))) return 0;
            return ((ctrl >> 5) & 7) switch
            {
                0 => SysHzNow,
                1 => PllSysHz,
                2 => PllUsbHz,
                3 => rosc.OutputHz,
                4 => XoscHz,
                _ => 0,
            };
        }
    }

    public ulong UsbHz => AuxiliaryHz(0x54, 0x58, false);

    ulong AdcHzNow => AuxiliaryHz(0x60, 0x64, false);

    ulong RtcHzNow => AuxiliaryHz(0x6C, 0x70, true);

    /// <summary>clk_usb, clk_adc, or clk_rtc: ENABLE (bit 11), AUXSRC (bits 5 to 7: pll_usb, pll_sys, rosc, xosc),
    /// and the divider (clk_rtc's with a fraction).</summary>
    ulong AuxiliaryHz(uint controlOffset, uint dividerOffset, bool fractional)
    {
        uint ctrl = registers[controlOffset];
        if (0 == (ctrl & (1u << 11))) return 0;
        ulong source = ((ctrl >> 5) & 7) switch { 0 => PllUsbHz, 1 => PllSysHz, 2 => rosc.OutputHz, 3 => XoscHz, _ => 0 };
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
        3 or 4 => rosc.OutputHz,
        5 => XoscHz,
        8 => RefHzNow,
        9 => SysHzNow,
        10 => PeriHzNow,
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
        ++changes;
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

/// <summary>The power-on state machine: every domain is powered (DONE reads all set) except those FRCE_OFF forces
/// off. FRCE_OFF's PROC1 bit (16) holds core 1 in reset (<see cref="Core1Held"/>); FRCE_ON and WDSEL are storage.
/// </summary>
public sealed class Psm : IRpDevice
{
    public const uint Proc1 = 1u << 16;

    readonly RegisterMemory registers = new();

    /// <summary>Called when FRCE_OFF's PROC1 bit changes: true while core 1 is forced off.</summary>
    public Action<bool>? Core1Held { get; set; }

    public uint Read(uint offset) => 0x0C == offset ? 0x1_FFFF & ~registers[0x04] : registers[offset];

    public void Write(uint offset, uint value)
    {
        uint was = registers[offset];
        registers[offset] = value;
        if (0x04 == offset && 0 != ((was ^ value) & Proc1)) Core1Held?.Invoke(0 != (value & Proc1));
    }
}
