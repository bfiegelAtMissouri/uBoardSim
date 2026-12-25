// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-C6 Technical Reference Manual, version 1.2: chapter 1 (High-Performance CPU), sections 1.5 (CSRs),
// 1.6 (interrupt controller), and 1.7 (CLINT); chapter 5 (System and Memory). Register offsets, fields, and reset
// values from ESP-IDF components/soc/esp32c6/register/soc (plic_reg.h, intpri_reg.h, pcr_reg.h, hp_system_reg.h,
// extmem_reg.h, uart_reg.h) and components/esp_hal_clock/esp32c6/include/hal/clk_tree_ll.h.

using System.Numerics;
using UBoardSim.Esp32.Peripherals;
using UBoardSim.RiscV;

namespace UBoardSim.Esp32.C6;

/// <summary>
/// The ESP32-C6's CPU interrupt controller (TRM section 1.6), in the CPU subsystem at 0x20001000 where the mask ROM and
/// ESP-IDF reach it (ESP-IDF's PLIC_MX registers): CPU_INT_ENABLE (0x0), CPU_INT_TYPE (0x4: 0 level, 1 edge),
/// CPU_INT_CLEAR (0x8), CPU_INT_EIP_STATUS (0xC), CPU_INT_PRI_n (0x10 to 0x8C, 0 to 15), and CPU_INT_THRESH (0x90). The
/// interrupt matrix routes the peripheral sources to the CPU interrupts (see <see cref="Esp32C6Peripherals"/>). A level
/// interrupt is pending while a source routed to it is asserted; an edge interrupt latches on a rising edge and stays
/// pending until a 1 is written to its CPU_INT_CLEAR bit (section 1.6.2 describes setting and then clearing the bit;
/// here the write of 1 clears it, as on the ESP32-C3). An interrupt is offered to the core when it is pending, enabled,
/// and its priority is not 0 and is at least the threshold; the core's mie must also enable it (section 1.6.2, item 2).
/// Among those the core takes the highest priority, and of equal priorities the lowest number. The interrupts 0, 3, 4,
/// and 7 belong to the core local interrupts (<see cref="Esp32C6Clint"/>) and have no enable, type, or priority here.
/// Section 1.6.2 names these registers INTPRI_CORE0_CPU_INT_*, in the INTPRI block at 0x600C5000; whether INTPRI's
/// copies are the same registers is not verified, and <see cref="Esp32C6InterruptPriority"/> reaches this controller's
/// state through them. Delegation to user mode (mideleg) is not modeled: every interrupt is taken in machine mode. The
/// four cycles of latency section 1.6.3.1 gives are not modeled either.
/// </summary>
public sealed class Esp32C6InterruptController
{
    /// <summary>The CPU interrupts the core local interrupts use (section 1.7.1), which this controller does not
    /// configure.</summary>
    public const uint LocalInterrupts = 1u << 0 | 1u << 3 | 1u << 4 | 1u << 7;

    const uint External = ~LocalInterrupts;

    readonly uint[] priority = new uint[32];
    uint enable, type, threshold, edgePending, previousRaw;

    /// <summary>The external CPU interrupts that are pending now: level interrupts with an asserted source and latched
    /// edge interrupts.</summary>
    public uint Pending { get; private set; }

    /// <summary>
    /// Derives the CPU interrupt lines from <paramref name="raw"/>, the CPU interrupts the matrix's asserted sources
    /// reach, latching the rising edges of edge interrupts, and returns the interrupts the core may take now (pending,
    /// enabled, and at or above the threshold with a priority other than 0).
    /// </summary>
    public uint Update(uint raw)
    {
        raw &= External;
        edgePending |= raw & ~previousRaw & type;
        previousRaw = raw;
        Pending = (raw & ~type) | edgePending;
        return Offered;
    }

    uint Offered
    {
        get
        {
            uint offered = 0;
            for (uint bits = Pending & enable; 0 != bits; bits &= bits - 1)
            {
                int line = BitOperations.TrailingZeroCount(bits);
                if (0 != priority[line] && threshold <= priority[line]) offered |= 1u << line;
            }
            return offered;
        }
    }

    /// <summary>
    /// Of the interrupts in <paramref name="offered"/> (never 0), the one the core takes: an external interrupt before
    /// any core local interrupt (section 1.7.1); among external interrupts the highest priority, and of equal
    /// priorities the lowest number; among the core local interrupts their static priorities (Table 1.7-1: 3, then 7,
    /// then 0, then 4).
    /// </summary>
    public int Select(uint offered)
    {
        uint external = offered & External;
        if (0 == external)
        {
            foreach (int local in (ReadOnlySpan<int>)[3, 7, 0, 4])
                if (0 != (offered & (1u << local))) return local;
            return BitOperations.TrailingZeroCount(offered);
        }
        int best = BitOperations.TrailingZeroCount(external);
        for (uint bits = external & (external - 1); 0 != bits; bits &= bits - 1)
        {
            int line = BitOperations.TrailingZeroCount(bits);
            if (priority[line] > priority[best]) best = line;
        }
        return best;
    }

    /// <summary>CPU_INT_EIP_STATUS: the pending interrupts whose priority is at least the threshold (section 1.6.2).
    /// </summary>
    public uint PendingStatus
    {
        get
        {
            uint status = 0;
            for (uint bits = Pending; 0 != bits; bits &= bits - 1)
            {
                int line = BitOperations.TrailingZeroCount(bits);
                if (threshold <= priority[line]) status |= 1u << line;
            }
            return status;
        }
    }

    public uint Enable
    {
        get => enable;
        set => enable = value & External;
    }

    public uint Type
    {
        get => type;
        set => type = value & External;
    }

    public uint Threshold
    {
        get => threshold;
        set => threshold = value & 0xFF;
    }

    public uint GetPriority(int line) => priority[line & 31];

    public void SetPriority(int line, uint value)
    {
        if (0 != (External & (1u << line))) priority[line & 31] = value & 0xF;
    }

    /// <summary>A write to CPU_INT_CLEAR: the latched edges of the interrupts in <paramref name="value"/> are cleared.
    /// </summary>
    public void Clear(uint value) => edgePending &= ~value;

    /// <summary>The machine-mode registers (ESP-IDF's PLIC_MX layout, offsets from 0x20001000).</summary>
    public uint Read(uint offset) => offset switch
    {
        0x0 => enable,
        0x4 => type,
        0xC => PendingStatus,
        >= 0x10 and <= 0x8C => priority[(offset - 0x10) / 4],
        0x90 => threshold,
        _ => 0,
    };

    public void Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x0: Enable = value; break;
            case 0x4: Type = value; break;
            case 0x8: Clear(value); break;
            case >= 0x10 and <= 0x8C: SetPriority((int)(offset - 0x10) / 4, value); break;
            case 0x90: Threshold = value; break;
        }
    }
}

/// <summary>
/// The core local interrupts (CLINT, TRM section 1.7): the machine software interrupt (MSIP, interrupt 3) and the
/// machine timer interrupt (interrupt 7), which MTIMECTL's MTIE enables and which is pending while MTIME exceeds
/// MTIMECMP. MTIME counts while MTIMECTL's MTCE is set, here at the CPU clock (the manual does not give its clock,
/// so this is unverified); MTOF records its overflow. The user-mode registers at 0x400 (USIP, UTIMECTL, UTIME, which
/// reads MTIME, and UTIMECMP) hold their values; the user-mode interrupts 0 and 4 are not raised, since delegation to
/// user mode is not modeled.
/// </summary>
public sealed class Esp32C6Clint
{
    const uint TimerCountEnable = 1u << 0, TimerInterruptEnable = 1u << 1, TimerPending = 1u << 2,
        TimerOverflow = 1u << 3;

    uint softwarePending, timerControl, userSoftware, userTimerControl;
    ulong time, compare, userCompare;

    /// <summary>The CPU interrupt lines the CLINT drives: bit 3 (MSIP) and bit 7 (the machine timer).</summary>
    public uint Lines => (0 != softwarePending ? 1u << 3 : 0) | (TimerAsserted ? 1u << 7 : 0);

    bool TimerAsserted => 0 != (timerControl & TimerInterruptEnable) && time > compare;

    /// <summary>Counts <paramref name="cycles"/> CPU cycles on MTIME while MTCE is set.</summary>
    public void Tick(ulong cycles)
    {
        if (0 == (timerControl & TimerCountEnable)) return;
        ulong before = time;
        time += cycles;
        if (time < before) timerControl |= TimerOverflow;
    }

    /// <summary>CPU cycles until the timer interrupt is raised, or null if it is not armed.</summary>
    public ulong? NextDeadline => 0 != (timerControl & TimerCountEnable) && 0 != (timerControl & TimerInterruptEnable)
        ? time > compare ? 0 : compare - time + 1 : null;

    /// <summary>A register, by its offset from 0x20001800.</summary>
    public uint Read(uint offset) => offset switch
    {
        0x000 => softwarePending,
        0x004 => (timerControl & ~TimerPending) | (TimerAsserted ? TimerPending : 0),
        0x008 or 0x408 => (uint)time,
        0x00C or 0x40C => (uint)(time >> 32),
        0x010 => (uint)compare,
        0x014 => (uint)(compare >> 32),
        0x400 => userSoftware,
        0x404 => userTimerControl,
        0x410 => (uint)userCompare,
        0x414 => (uint)(userCompare >> 32),
        _ => 0,
    };

    public void Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x000: softwarePending = value & 1; break;
            case 0x004: timerControl = value & (TimerCountEnable | TimerInterruptEnable | TimerOverflow); break;
            case 0x008: time = (time & 0xFFFF_FFFF_0000_0000) | value; break;
            case 0x00C: time = (time & 0xFFFF_FFFF) | (ulong)value << 32; break;
            case 0x010: compare = (compare & 0xFFFF_FFFF_0000_0000) | value; break;
            case 0x014: compare = (compare & 0xFFFF_FFFF) | (ulong)value << 32; break;
            case 0x400: userSoftware = value & 1; break;
            case 0x404: userTimerControl = value & 0xB; break;
            case 0x410: userCompare = (userCompare & 0xFFFF_FFFF_0000_0000) | value; break;
            case 0x414: userCompare = (userCompare & 0xFFFF_FFFF) | (ulong)value << 32; break;
        }
    }
}

/// <summary>
/// The Interrupt Priority block (INTPRI, 0x600C5000): the four CPU-to-CPU software interrupts
/// INTPRI_CPU_INTR_FROM_CPU_0 to 3 (0x90 to 0x9C, bit 0 of each), which are the interrupt matrix's sources 22 to 25,
/// and the interrupt controller registers section 1.6.2 names (CPU_INT_ENABLE at 0x0, CPU_INT_TYPE 0x4,
/// CPU_INT_EIP_STATUS 0x8, CPU_INT_PRI_0 to 31 at 0xC to 0x88, CPU_INT_THRESH 0x8C, and CPU_INT_CLEAR 0xA8), which
/// reach the state of <see cref="Esp32C6InterruptController"/>; that they are the same registers as those at 0x20001000
/// is assumed, not verified. The other registers hold their values.
/// </summary>
public sealed class Esp32C6InterruptPriority(Esp32C6InterruptController controller) : EspDevice
{
    const uint SoftwareInterruptOffset = 0x90;
    readonly RegRam ram = NewRam();
    uint softwareInterrupts;

    static RegRam NewRam()
    {
        var ram = new RegRam();
        ram.Set(0xA0, 0x0220_1090);
        ram.Set(0xA4, 1);
        return ram;
    }

    static int? SoftwareBit(uint offset) =>
        SoftwareInterruptOffset <= offset && SoftwareInterruptOffset + 16 > offset ? (int)((offset - SoftwareInterruptOffset) / 4) : null;

    public override uint Read(uint offset)
    {
        if (SoftwareBit(offset) is int bit) return (softwareInterrupts >> bit) & 1;
        return offset switch
        {
            0x0 => controller.Enable,
            0x4 => controller.Type,
            0x8 => controller.PendingStatus,
            >= 0xC and <= 0x88 => controller.GetPriority((int)(offset - 0xC) / 4),
            0x8C => controller.Threshold,
            _ => ram.Read(offset),
        };
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        if (SoftwareBit(offset) is int bit)
        {
            if (0 != (value & 1)) softwareInterrupts |= 1u << bit;
            else softwareInterrupts &= ~(1u << bit);
            return WriteEffect.None;
        }
        switch (offset)
        {
            case 0x0: controller.Enable = value; break;
            case 0x4: controller.Type = value; break;
            case >= 0xC and <= 0x88: controller.SetPriority((int)(offset - 0xC) / 4, value); break;
            case 0x8C: controller.Threshold = value; break;
            case 0xA8: controller.Clear(value); break;
            default: ram.Set(offset, value); break;
        }
        return WriteEffect.InterruptMap;
    }

    public override ulong InterruptSources => softwareInterrupts & 0xF;
}

/// <summary>
/// The Power/Clock/Reset registers (PCR, 0x60096000), with the reset values of ESP-IDF's pcr_reg.h, which select the
/// HP domain's clocks (TRM chapter 8, Reset and Clock). PCR_SYSCLK_CONF SOC_CLK_SEL (bits 16 and 17) picks the root
/// clock: 0 the 40 MHz crystal, 1 the 480 MHz PLL, 2 the 17.5 MHz fast RC oscillator. From the crystal or the RC
/// oscillator, the CPU clock is the root divided by (LS_DIV_NUM + 1) x (PCR_CPU_FREQ_CONF CPU_LS_DIV_NUM + 1); from the
/// PLL, divided by (HS_DIV_NUM + 1) x (CPU_HS_DIV_NUM + 1), or 120 MHz when CPU_HS_DIV_NUM is 0 and CPU_HS_120M_FORCE
/// is set. The AHB clock divides the same way by PCR_AHB_FREQ_CONF, and the APB clock is the AHB clock divided by
/// PCR_APB_FREQ_CONF APB_DIV_NUM + 1 (ESP-IDF's clk_tree_ll.h). Every other register holds what is written; the
/// peripherals' registers are read by <see cref="Esp32C6Peripherals"/>.
/// </summary>
public sealed class Esp32C6PowerClockReset : EspDevice
{
    const ulong CrystalHz = 40_000_000, PllHz = 480_000_000, RcFastHz = 17_500_000;
    const uint SysclkConf = 0x110, CpuFreqConf = 0x118, AhbFreqConf = 0x11C, ApbFreqConf = 0x120;

    public readonly RegRam Ram = new();

    public Esp32C6PowerClockReset()
    {
        // The nonzero reset values of pcr_reg.h's fields.
        (uint Offset, uint Value)[] resets =
        [
            (0x000, 0x0000_0001), (0x004, 0x0070_0000), (0x008, 0x0000_0002), (0x00C, 0x0000_0001),
            (0x010, 0x0070_0000), (0x014, 0x0000_0002), (0x018, 0x0000_0005), (0x01C, 0x0000_0300),
            (0x020, 0x0000_0001), (0x024, 0x0040_0000), (0x028, 0x0000_0001), (0x02C, 0x0000_0001),
            (0x030, 0x0050_1000), (0x034, 0x0000_0001), (0x038, 0x0040_0000), (0x03C, 0x0000_0001),
            (0x040, 0x0040_0000), (0x044, 0x0040_0000), (0x048, 0x0000_0001), (0x04C, 0x0040_0000),
            (0x050, 0x0040_0000), (0x054, 0x0000_0001), (0x058, 0x0040_0000), (0x05C, 0x0000_0001),
            (0x060, 0x0040_0000), (0x064, 0x0000_0001), (0x068, 0x0040_0000), (0x06C, 0x0000_0001),
            (0x070, 0x0040_2000), (0x074, 0x0000_0200), (0x078, 0x0040_2000), (0x07C, 0x0000_0200),
            (0x080, 0x0000_0005), (0x084, 0x0040_4000), (0x088, 0x0040_0000), (0x08C, 0x0000_0001),
            (0x090, 0x0000_0001), (0x094, 0x0000_0001), (0x098, 0x0000_0001), (0x09C, 0x0000_0001),
            (0x0A0, 0x0040_4000), (0x0A4, 0x0000_0001), (0x0A8, 0x0004_0000), (0x0AC, 0x0004_0000),
            (0x0B0, 0x0000_0001), (0x0B4, 0x0000_001D), (0x0B8, 0x0040_0000), (0x0BC, 0x0000_0001),
            (0x0C0, 0x0000_0001), (0x0C4, 0x0040_0000), (0x0C8, 0x0000_0001), (0x0CC, 0x0000_0001),
            (0x0D0, 0x0000_0001), (0x0D4, 0x0000_0002), (0x0D8, 0x0000_0001), (0x0DC, 0x0000_0002),
            (0x0E0, 0x0000_0001), (0x0E4, 0x0000_0001), (0x0E8, 0x0000_0001), (0x0EC, 0x0070_0000),
            (0x0F0, 0x0000_0001), (0x0FC, 0x0000_0001), (0x100, 0x0000_0001), (0x104, 0x0000_0001),
            (0x108, 0x0000_0001), (0x110, 0x2800_0200), (0x114, 0x0000_000D), (0x11C, 0x0000_0300),
            (0x124, 0x0001_E014), (0x128, 0x0000_007F), (0x12C, 0x0000_07FF), (0x130, 0x0001_0727),
            (0x138, 0x0000_700F), (0xFF0, 0x0000_0002), (0xFF4, 0xFFFF_FFFF), (0xFFC, 0x0220_6150),
        ];
        foreach (var (offset, value) in resets) Ram.Set(offset, value);
    }

    // The registers of the peripherals' clocks, resets, and memories' power end with PCR_IOMUX_CLK_CONF.
    const uint LastGate = 0xEC, RsaPower = 0xD4;

    /// <summary>Called after a write to a peripheral's clock, reset, or power register.</summary>
    public Action? GatesChanged { get; set; }

    /// <summary>Whether a register's bit is set: bit 0 of a PCR_x_CONF_REG is the peripheral's CLK_EN, bit 1 its RST_EN, and bit 22 of
    /// its function clock's register that clock's enable.</summary>
    public bool On(uint register, int bit) => 0 != (Ram.Read(register) & 1u << bit);

    /// <summary>Whether RSA's memory has no power: PCR_RSA_PD_CTRL_REG's RSA_MEM_PD (bit 0) unless RSA_MEM_FORCE_PU (bit 1, set after a
    /// reset), or RSA_MEM_FORCE_PD (bit 2).</summary>
    public bool RsaPoweredDown => Ram.Read(RsaPower) is var power && (1 == (power & 3) || 0 != (power & 4));

    uint RootSelect => (Ram.Read(SysclkConf) >> 16) & 3;

    ulong Divided(uint freqConf)
    {
        uint sysclk = Ram.Read(SysclkConf), conf = Ram.Read(freqConf);
        if (1 == RootSelect)
        {
            uint high = (conf >> 8) & 0xFF;
            if (CpuFreqConf == freqConf && 0 == high && 0 != (conf & (1u << 16))) return 120_000_000;
            return PllHz / ((((sysclk >> 8) & 0xFF) + 1) * (high + 1));
        }
        ulong root = 2 == RootSelect ? RcFastHz : CrystalHz;
        return root / (((sysclk & 0xFF) + 1) * ((conf & 0xFF) + 1));
    }

    /// <summary>The CPU clock's frequency.</summary>
    public ulong CpuHz => Math.Max(1, Divided(CpuFreqConf));

    /// <summary>The AHB clock's frequency.</summary>
    public ulong AhbHz => Math.Max(1, Divided(AhbFreqConf));

    /// <summary>The APB clock's frequency.</summary>
    public ulong ApbHz => Math.Max(1, AhbHz / ((Ram.Read(ApbFreqConf) & 0xFF) + 1));

    /// <summary>A function clock that a register selects (SEL, bits 20 and 21: 0 the crystal, 1 the PLL's 80 MHz output, 2 the fast RC
    /// oscillator) and enables (EN, bit 22), as its ticks in a number of ticks of an 80 MHz clock.</summary>
    public (ulong Ticks, ulong Per) FunctionClock(uint register) => !On(register, 22) ? (0ul, 1ul)
        : ((Ram.Read(register) >> 20) & 3) switch { 0 => (1ul, 2ul), 1 => (1ul, 1ul), 2 => (7ul, 32ul), _ => (0ul, 1ul) };

    public override uint Read(uint offset) => Ram.Read(offset);

    public override WriteEffect Write(uint offset, uint value)
    {
        // CLK_XTAL_FREQ (PCR_SYSCLK_CONF bits 24 to 30) is read-only.
        if (SysclkConf == offset) value = (value & ~(0x7Fu << 24)) | (Ram.Read(offset) & (0x7Fu << 24));
        Ram.Set(offset, value);
        if (LastGate >= offset) GatesChanged?.Invoke();
        return WriteEffect.None;
    }
}

/// <summary>
/// The ESP32-C6's cache controller (ESP-IDF's EXTMEM, 0x600C8000): every operation reads as done at once, so
/// L1_CACHE_LOCK_CTRL's LOCK_DONE, L1_CACHE_SYNC_CTRL's SYNC_DONE, L1_CACHE_PRELOAD_CTRL's PRELOAD_DONE, and
/// L1_CACHE_AUTOLOAD_CTRL's AUTOLOAD_DONE read 1, and L1_CACHE_FREEZE_CTRL's FREEZE_DONE follows FREEZE_EN. An
/// invalidation reaches <see cref="Esp32C6Timing"/>.
/// </summary>
public sealed class Esp32C6CacheController : EspDevice
{
    public readonly RegRam Ram = new();

    public override uint Read(uint offset)
    {
        uint value = Ram.Read(offset);
        return offset switch
        {
            0x02C => 0 != (value & (1u << 16)) ? value | (1u << 18) : value & ~(1u << 18),
            0x088 => value | (1u << 2),
            0x098 => value | (1u << 4),
            0x0D8 => value | (1u << 1),
            0x134 => value | (1u << 1),
            _ => value,
        };
    }

    /// <summary>Told the address and the size in bytes when L1_CACHE_SYNC_CTRL invalidates part of the cache (its
    /// INVALIDATE_ENA or WRITEBACK_INVALIDATE_ENA bit), by L1_CACHE_SYNC_ADDR and _SIZE.</summary>
    public Action<uint, uint>? Invalidated { get; set; }

    public override WriteEffect Write(uint offset, uint value)
    {
        if (0x098 == offset && 0 != (value & 0x9))
        {
            uint size = Ram.Read(0x0A4) & 0xFF_FFFF;
            // A size of 0 is taken for the whole cache.
            Invalidated?.Invoke(0 == size ? 0 : Ram.Read(0x0A0), 0 == size ? uint.MaxValue : size);
        }
        return Ram.Write(offset, value);
    }
}

/// <summary>
/// The CSRs the ESP32-C6 adds to its core (TRM section 1.5.1), beyond the standard ones <see cref="RiscVCpu"/> has:
/// <list type="bullet">
/// <item>The performance counter (mpcer, mpcmr, and mpccr at 0x7E0 to 0x7E2, Registers 1.22 to 1.24, with the mask
/// ROM's aliases at 0x800 to 0x802), the GPIO CSRs (cpu_gpio_oen, cpu_gpio_in, and cpu_gpio_out at 0x803 to 0x805), and
/// the trigger CSRs (tselect, tdata1, tdata2, and tcontrol), as the ESP32-C3's <see cref="C3.Esp32C3CoreCsrs"/> models
/// them, with the 4 triggers section 1.2 gives.</item>
/// <item>mideleg (0x303, Register 1.7, reset 0x111), which holds its value; delegation is not modeled.</item>
/// <item>The user trap CSRs ustatus (0x000: UIE and UPIE), uie (0x004), utvec (0x005, vectored only with its base
/// aligned to 256 bytes), uscratch (0x040), uepc (0x041), ucause (0x042), and uip (0x044) (Registers 1.15 to 1.21),
/// which hold their values; the core never traps to user mode.</item>
/// <item>The debug CSRs dcsr, dpc, dscratch0, and dscratch1 (0x7B0 to 0x7B3) and the PMA checker's pma_cfg0 to 15
/// (0xBC0 to 0xBCF) and pma_addr0 to 15 (0xBD0 to 0xBDF), which hold their values and check nothing.</item>
/// </list>
/// </summary>
public sealed class Esp32C6CoreCsrs(Func<ulong> activeCycles) : IRiscVCustomCsrs
{
    const int UserStatus = 0x000, UserInterruptEnable = 0x004, UserTrapVector = 0x005, UserScratch = 0x040,
        UserExceptionPc = 0x041, UserCause = 0x042, UserInterruptPending = 0x044;
    const int MachineInterruptDelegation = 0x303;
    const int DebugControl = 0x7B0, DebugScratch1 = 0x7B3;
    const int PmaConfig0 = 0xBC0, PmaAddress15 = 0xBDF;

    readonly C3.Esp32C3CoreCsrs shared = new(activeCycles, 4);
    readonly Dictionary<int, uint> held = new()
    {
        [UserStatus] = 0, [UserInterruptEnable] = 0, [UserTrapVector] = 1, [UserScratch] = 0, [UserExceptionPc] = 0,
        [UserCause] = 0, [UserInterruptPending] = 0, [MachineInterruptDelegation] = 0x111,
    };

    static bool IsHeld(int number) => number is UserStatus or UserInterruptEnable or UserTrapVector or UserScratch
        or UserExceptionPc or UserCause or UserInterruptPending or MachineInterruptDelegation
        or >= DebugControl and <= DebugScratch1 or >= PmaConfig0 and <= PmaAddress15;

    /// <summary>mpccr as the counter stands now.</summary>
    public uint Count => shared.Count;

    /// <summary>The CSRs that the ESP32-C3 has too, the dedicated GPIO's among them.</summary>
    public C3.Esp32C3CoreCsrs Shared => shared;

    public bool Implements(int number) => IsHeld(number) || shared.Implements(number);

    public uint Read(int number, uint operand) =>
        IsHeld(number) ? held.GetValueOrDefault(number) : shared.Read(number, operand);

    public void Write(int number, uint value)
    {
        if (!IsHeld(number))
        {
            shared.Write(number, value);
            return;
        }
        held[number] = number switch
        {
            UserStatus => value & 0x11,
            UserTrapVector => (value & ~0xFFu) | 1,
            UserExceptionPc => value & ~1u,
            _ => value,
        };
    }
}

/// <summary>
/// An SPI memory controller of the ESP32-C6 (SPI0 or SPI1): the ESP32-S3's model (<see cref="SpiMemory"/>), whose
/// command, address, user, data length, and data registers sit at the same offsets, with SPI_MEM_AXI_ERR_ADDR (0x170),
/// whose FIFO-empty flags (bits 26 to 31, reset 1 in ESP-IDF's spi_mem_reg.h) read 1, since accesses complete at once.
/// </summary>
public sealed class Esp32C6SpiMemory(SpiMemory memory) : EspDevice
{
    const uint AxiErrorAddress = 0x170, FifosEmpty = 0xFC00_0000;

    public SpiMemory Memory { get; } = memory;

    public override uint Read(uint offset) => AxiErrorAddress == offset ? FifosEmpty | (Memory.Read(offset) & 0x03FF_FFFF) : Memory.Read(offset);

    public override WriteEffect Write(uint offset, uint value) => Memory.Write(offset, value);

    public override ClockDomain? Clock => Memory.Clock;

    public override void Tick(ulong ticks) => Memory.Tick(ticks);
}

/// <summary>
/// The ESP32-C6's analog I2C master (I2C_ANA_MST, 0x600AF800), through which the ROM and ESP-IDF set the PLL and other
/// analog trim registers: I2C0_CTRL (0x0) and I2C1_CTRL (0x4) each take a command (the analog block in bits 0 to 7,
/// its register in bits 8 to 15, data in bits 16 to 23, and bit 24 for a write), for whose time on the bus BUSY
/// (bit 25) reads 1, and a read returns the byte last written to that block's register (0 before any write). The two
/// masters reach the same analog registers here. ANA_CONF0's BBPLL_CAL_DONE (bit 24) reads 1, since the PLL needs no
/// calibration time. Register offsets and fields from ESP-IDF's i2c_ana_mst_reg.h; the analog registers themselves
/// have no effect.
/// </summary>
public sealed class Esp32C6AnalogMaster : EspDevice
{
    const uint Busy = 1u << 25, WriteBit = 1u << 24, AnalogConf0 = 0x18, BbpllCalibrationDone = 1u << 24;

    // Register 0 of block 0x63, which Espressif's radio code reads, after it sets a frequency, until it is 0x5B.
    const uint SynthesizerState = 0x0063, SynthesizerStable = 0x5B;

    // Register 7 of block 0x62: bit 1 reports the synthesizer's calibration done, which the ROM waits for.
    const uint SynthesizerCalibration = 0x0762, SynthesizerCalibrated = 1u << 1;
    readonly RegRam ram = new();
    readonly Dictionary<uint, byte> analog = [];
    readonly EngineTimer[] transactions = [new(), new()];

    public override ClockDomain? Clock => ClockDomain.Pll80;

    public override void Tick(ulong ticks)
    {
        foreach (var transaction in transactions) transaction.Tick(ticks);
    }

    public override ulong? NextDeadline => EngineTimers.NextOf(transactions);

    public Esp32C6AnalogMaster()
    {
        ram.Set(0x18, 0x00_E408);
        ram.Set(0x1C, 0x00_002D);
        ram.Set(0x20, 0x00_0004);
        ram.Set(0x34, 0x0220_1300);
    }

    /// <summary>The byte last written to register <paramref name="register"/> of analog block
    /// <paramref name="block"/>.</summary>
    public byte AnalogRegister(uint block, uint register) => analog.GetValueOrDefault((register & 0xFF) << 8 | (block & 0xFF));

    public override uint Read(uint offset)
    {
        uint value = ram.Read(offset);
        if (0x0 == offset || 0x4 == offset)
        {
            value = value & ~Busy | (transactions[offset >> 2].Busy ? Busy : 0);
            if (0 != (value & WriteBit)) return value;
            uint data = (value & 0xFFFF) switch
            {
                SynthesizerState => SynthesizerStable,
                SynthesizerCalibration => SynthesizerCalibrated | (uint)analog.GetValueOrDefault(SynthesizerCalibration),
                _ => analog.GetValueOrDefault(value & 0xFFFF),
            };
            return value & ~(0xFFu << 16) | data << 16;
        }
        return AnalogConf0 == offset ? value | BbpllCalibrationDone : value;
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        if ((0x0 == offset || 0x4 == offset) && 0 != (value & WriteBit)) analog[value & 0xFFFF] = (byte)(value >> 16);
        if (0x0 == offset || 0x4 == offset) transactions[offset >> 2].Start(Esp32C6EngineTimes.AnalogBusTransaction, static () => { });
        ram.Set(offset, value);
        return WriteEffect.None;
    }
}

/// <summary>
/// The ESP32-C6's Wi-Fi MAC's timer page (0x600AD000), only as far as starting Espressif's Wi-Fi driver needs it, with no radio:
/// register 0 counts microseconds, which the driver measures its waits by, and the others are memory. Espressif does not document
/// the MAC; the counter is known from the driver's own code.
/// </summary>
public sealed class Esp32C6WifiTimer : EspDevice
{
    const uint TicksPerMicrosecond = 80;
    readonly RegRam ram = new();
    ulong ticks;

    public override ClockDomain? Clock => ClockDomain.Pll80;

    public override void Tick(ulong ticks) => this.ticks += ticks;

    public override uint Read(uint offset) => 0 == offset ? (uint)(ticks / TicksPerMicrosecond) : ram.Read(offset);

    public override WriteEffect Write(uint offset, uint value)
    {
        ram.Set(offset, value);
        return WriteEffect.None;
    }
}

/// <summary>
/// The ESP32-C6's baseband and front-end registers (0x600A0000), only as far as starting Espressif's Wi-Fi driver needs them, with
/// no radio: memory, in which each calibration the driver starts reads as done. Espressif does not document them; the bits are
/// those its code waits for.
/// </summary>
public sealed class Esp32C6Baseband : EspDevice
{
    // The transmitter's DC calibration: a comparison done. The synthesizer: a channel's frequency set. The receiver's estimate of its
    // two paths' balance: done. The transmitted power's detector its state, 7 when it is ready.
    const uint TransmitterOffset = 0x418, ComparisonDone = 1u << 22, Channel = 0xCC, FrequencySet = 1u << 8,
        BalanceEstimate = 0x4A0, EstimateDone = 1u << 16, PowerDetector = 0x814, DetectorReady = 7u << 14;
    readonly RegRam ram = new();

    public override uint Read(uint offset) => offset switch
    {
        TransmitterOffset => ram.Read(offset) | ComparisonDone,
        Channel => ram.Read(offset) | FrequencySet,
        BalanceEstimate => ram.Read(offset) | EstimateDone,
        PowerDetector => ram.Read(offset) | DetectorReady,
        _ => ram.Read(offset),
    };

    public override WriteEffect Write(uint offset, uint value)
    {
        ram.Set(offset, value);
        return WriteEffect.None;
    }
}

/// <summary>The ESP32-C6's Wi-Fi MAC (0x600A4000), only as far as starting Espressif's Wi-Fi driver needs it: memory, whose hardware
/// reads as ready (0xDDC bit 0).</summary>
public sealed class Esp32C6WifiMac : EspDevice
{
    const uint State = 0xDDC, Ready = 1;
    readonly RegRam ram = new();

    public override uint Read(uint offset) => State == offset ? ram.Read(offset) | Ready : ram.Read(offset);

    public override WriteEffect Write(uint offset, uint value)
    {
        ram.Set(offset, value);
        return WriteEffect.None;
    }
}
