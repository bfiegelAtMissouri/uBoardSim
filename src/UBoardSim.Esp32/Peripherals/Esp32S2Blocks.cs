// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP-IDF components/soc/esp32s2/register/soc (systimer_reg.h, system_reg.h, extmem_reg.h) and the ESP32-S2
// Technical Reference Manual.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// A device whose registers sit at other offsets on this chip: <see cref="Translate"/> gives the device's offset for
/// a chip offset, or null for a register the device does not have, which is then memory.
/// </summary>
public sealed class OffsetMappedDevice(EspDevice device, Func<uint, uint?> translate) : EspDevice
{
    readonly RegRam own = new();

    public EspDevice Device => device;

    public Func<uint, uint?> Translate => translate;

    public override uint Read(uint offset) => translate(offset) is uint mapped ? device.Read(mapped) : own.Read(offset);

    public override WriteEffect Write(uint offset, uint value) =>
        translate(offset) is uint mapped ? device.Write(mapped, value) : own.Write(offset, value);

    public override ulong InterruptSources => device.InterruptSources;

    public override ClockDomain? Clock => device.Clock;

    public override void Tick(ulong ticks) => device.Tick(ticks);

    public override ulong? NextDeadline => device.NextDeadline;
}

/// <summary>
/// The ESP32-S2 system timer: one 64-bit counter clocked by the APB clock that gains TIMER_PLL_STEP each clock while
/// the CPU runs from the PLL (80 MHz APB) and TIMER_XTAL_STEP each clock otherwise; ESP-IDF sets the steps so that the
/// counter runs at 80 counts a microsecond. Three comparators, each a one-shot alarm (it fires once the counter
/// reaches the target, also when set behind it) or periodic.
/// </summary>
public sealed class Esp32S2Systimer : EspDevice
{
    ulong counter;
    ulong latch;
    ulong load;
    uint step = 80 | 1u << 10;
    readonly ulong[] target = new ulong[3];
    readonly uint[] targetConf = new uint[3];
    readonly ulong[] periodStart = new ulong[3];
    readonly bool[] armed = new bool[3];
    uint interruptEnable;
    uint interruptRaw;
    uint conf;

    public override ClockDomain? Clock => ClockDomain.Systimer;

    /// <summary>The CPU clock comes from the PLL: the counter gains TIMER_PLL_STEP a clock, else TIMER_XTAL_STEP.</summary>
    public Func<bool> OnPll { get; set; } = () => true;

    ulong Step => Math.Max(1u, OnPll() ? (step >> 10) & 0x3FF : step & 0x3FF);

    bool Working(int t) => 0 != (targetConf[t] & (1u << 31));

    bool Periodic(int t) => 0 != (targetConf[t] & (1u << 30));

    ulong Period(int t) => targetConf[t] & 0x3FFF_FFFF;

    public override void Tick(ulong ticks)
    {
        counter += ticks * Step;
        for (int t = 0; 3 > t; ++t)
        {
            if (!Working(t)) continue;
            if (Periodic(t))
            {
                ulong period = Period(t);
                ulong elapsed = counter - periodStart[t];
                if (0 < period && elapsed >= period)
                {
                    periodStart[t] = counter - elapsed % period;
                    interruptRaw |= 1u << t;
                }
            }
            else if (armed[t] && counter >= target[t])
            {
                armed[t] = false;
                interruptRaw |= 1u << t;
            }
        }
    }

    public override ulong? NextDeadline
    {
        get
        {
            ulong? best = null;
            for (int t = 0; 3 > t; ++t)
            {
                if (!Working(t)) continue;
                ulong counts;
                if (Periodic(t))
                {
                    ulong period = Period(t);
                    if (0 == period) continue;
                    ulong elapsed = counter - periodStart[t];
                    counts = elapsed >= period ? 0 : period - elapsed;
                }
                else if (armed[t]) counts = target[t] > counter ? target[t] - counter : 0;
                else continue;
                ulong ticks = (counts + Step - 1) / Step;
                best = null == best ? ticks : Math.Min(best.Value, ticks);
            }
            return best;
        }
    }

    public override uint Read(uint offset) => offset switch
    {
        0x00 => conf,
        0x08 => (uint)(load >> 32),
        0x0C => (uint)load,
        0x10 => step,
        0x14 => (uint)(target[0] >> 32), 0x18 => (uint)target[0],
        0x1C => (uint)(target[1] >> 32), 0x20 => (uint)target[1],
        0x24 => (uint)(target[2] >> 32), 0x28 => (uint)target[2],
        0x2C => targetConf[0], 0x30 => targetConf[1], 0x34 => targetConf[2],
        // TIMER_VALUE_VALID.
        0x38 => 1u << 30,
        0x3C => (uint)(latch >> 32),
        0x40 => (uint)latch,
        0x44 => interruptEnable,
        0x48 => interruptRaw,
        0xFC => 0x0180_6160,
        _ => 0,
    };

    void Arm(int t)
    {
        periodStart[t] = counter;
        armed[t] = true;
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x00: conf = value; break;
            case 0x04: if (0 != (value & (1u << 31))) counter = load; break;
            case 0x08: load = (load & 0xFFFF_FFFF) | (ulong)value << 32; break;
            case 0x0C: load = (load & ~0xFFFF_FFFFul) | value; break;
            case 0x10: step = value & 0xF_FFFF; break;
            case 0x14: case 0x1C: case 0x24:
            {
                int t = (int)((offset - 0x14) / 8);
                target[t] = (target[t] & 0xFFFF_FFFF) | (ulong)value << 32;
                Arm(t);
                break;
            }
            case 0x18: case 0x20: case 0x28:
            {
                int t = (int)((offset - 0x18) / 8);
                target[t] = (target[t] & ~0xFFFF_FFFFul) | value;
                Arm(t);
                break;
            }
            case 0x2C: case 0x30: case 0x34:
            {
                int t = (int)((offset - 0x2C) / 4);
                if (!Working(t) && 0 != (value & (1u << 31))) Arm(t);
                targetConf[t] = value;
                break;
            }
            case 0x38: if (0 != (value & (1u << 31))) latch = counter; break;
            case 0x44: interruptEnable = value & 7; break;
            case 0x4C: interruptRaw &= ~value; break;
        }
        return WriteEffect.None;
    }

    public override ulong InterruptSources => interruptRaw & interruptEnable & 7;
}

/// <summary>The ESP32-S2 SYSTEM registers (named DPORT in ESP-IDF), with their reset values, including the four
/// CPU-to-CPU software interrupt latches at 0x58 to 0x64, which are interrupt sources.</summary>
public sealed class Esp32S2SystemRegisters : EspDevice
{
    public readonly RegRam Ram = new();
    const uint SoftwareInterruptOffset = 0x58;
    uint softwareInterrupts;

    public Esp32S2SystemRegisters()
    {
        // CPU_PER_CONF: CPU_WAIT_MODE_FORCE_ON and PLL_FREQ_SEL.
        Ram.Set(0x18, 0x0C);
        // PERIP_CLK_EN0 and PERIP_RST_EN1 (the crypto blocks held in reset).
        Ram.Set(0x40, 0x79C1_E06F);
        Ram.Set(0x4C, 0x7E);
        Ram.Set(0x6C, 1);
        // CACHE_CONTROL: both cache clocks on.
        Ram.Set(0x70, 3);
        // SYSCLK_CONF: PRE_DIV_CNT 1.
        Ram.Set(0x8C, 1);
        // The other reset values of ESP-IDF's system_reg.h: ROM_CTRL_1, CPU_PERI_RST_EN (dedicated GPIO and Assist
        // Debug held in reset), MEM_PD_MASK, the Bluetooth low-power clock divider, RSA_PD_CTRL (the RSA memory powered
        // down), RTC_FASTMEM_CONFIG, CLOCK_GATE, and SRAM_CTRL_2.
        Ram.Set(0x04, 0xC);
        Ram.Set(0x14, 0xC0);
        Ram.Set(0x3C, 1);
        Ram.Set(0x50, 0xFF);
        Ram.Set(0x54, 0x0200_1001);
        Ram.Set(0x68, 1);
        Ram.Set(0x78, 0x7FF0_0000);
        Ram.Set(0x84, 1);
        Ram.Set(0x88, 0x3F_FFFF);
    }

    static int? SoftwareBit(uint offset) =>
        SoftwareInterruptOffset <= offset && SoftwareInterruptOffset + 16 > offset ? (int)((offset - SoftwareInterruptOffset) / 4) : null;

    public override uint Read(uint offset)
    {
        if (SoftwareBit(offset) is int bit) return (softwareInterrupts >> bit) & 1;
        return 0xFFC == offset ? 0x0190_8020u : Ram.Read(offset);
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        if (SoftwareBit(offset) is int bit)
        {
            if (0 != (value & 1)) softwareInterrupts |= 1u << bit;
            else softwareInterrupts &= ~(1u << bit);
        }
        Ram.Set(offset, value);
        return WriteEffect.None;
    }

    public override ulong InterruptSources => softwareInterrupts & 0xF;
}

/// <summary>
/// The ESP32-S2 cache controller (EXTMEM): every cache operation reads as done at once, so the DONE bits of
/// PRO_DCACHE_CTRL (0x00) and PRO_ICACHE_CTRL (0x40) always read 1, and both caches report the idle state. (The MMU
/// table is in the bus.)
/// </summary>
public sealed class Esp32S2Extmem : EspDevice
{
    public readonly RegRam Ram = new();

    public Esp32S2Extmem()
    {
        // The reset values of ESP-IDF's extmem_reg.h for both caches: CTRL (INVALIDATE_ENA), CTRL1 (the buses shut),
        // TAG_POWER_CTRL, PRELOAD_SIZE, and the autoload section sizes; then CACHE_DBG_INT_ENA, MMU_POWER_CTRL,
        // ENCRYPT_DECRYPT_CLK_FORCE_ON, CONF_MISC, CLOCK_GATE, and DATE.
        foreach (uint cache in new uint[] { 0x00, 0x40 })
        {
            Ram.Set(cache, 0x100);
            Ram.Set(cache + 0x04, 7);
            Ram.Set(cache + 0x08, 5);
            Ram.Set(cache + 0x28, 0x200);
            Ram.Set(cache + 0x34, 0x8000);
            Ram.Set(cache + 0x3C, 0x8000);
        }
        Ram.Set(0xE8, 1);
        Ram.Set(0x118, 5);
        Ram.Set(0x124, 7);
        Ram.Set(0x134, 3);
        Ram.Set(0x138, 1);
        Ram.Set(0x3FC, 0x0190_4180);
    }

    public override uint Read(uint offset) => offset switch
    {
        0x00 => Ram.Read(offset) | 0x02A8_2A00,
        0x40 => Ram.Read(offset) | 0x02A8_0200,
        // CACHE_STATE: PRO_DCACHE_STATE (bits 12 to 23) and PRO_ICACHE_STATE (bits 0 to 11) read 1, idle.
        0x11C => 0x0000_1001,
        _ => Ram.Read(offset),
    };

    public override WriteEffect Write(uint offset, uint value) => Ram.Write(offset, value);
}
