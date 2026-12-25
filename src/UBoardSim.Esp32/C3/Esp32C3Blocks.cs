// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-C3 Technical Reference Manual, version 1.4: chapter 1 (ESP-RISC-V CPU), sections 1.4 (CSRs), 1.5
// (interrupt controller), and 1.7 (hardware triggers); chapter 8 (interrupt matrix). Register offsets and reset values
// from ESP-IDF components/soc/esp32c3/register/soc (interrupt_core0_reg.h, system_reg.h, extmem_reg.h,
// apb_ctrl_reg.h). Also ported in part from esp32sim (esp32c3/src/periph.rs), Copyright (c) 2026 Joakim Eriksson,
// Alice, and Mattia Fiumara, MIT License.

using System.Numerics;
using UBoardSim.Esp32.Peripherals;
using UBoardSim.RiscV;

namespace UBoardSim.Esp32.C3;

/// <summary>
/// The ESP32-C3's interrupt matrix and the CPU's interrupt controller, which share the INTERRUPT_CORE0 block
/// (0x600C2000). The matrix routes each of the 62 peripheral sources to one of the CPU interrupts 1 to 31 (a map
/// register of 0 routes it nowhere, since interrupt 0 does not exist) and shows the asserted sources in INTR_STATUS_0
/// and INTR_STATUS_1. The controller (TRM section 1.5.2) gives each CPU interrupt an enable bit (CPU_INT_ENABLE), a
/// type (CPU_INT_TYPE: 0 level, 1 edge), a priority from 1 to 15 (CPU_INT_PRI_n), and a threshold (CPU_INT_THRESH). A
/// level interrupt is pending while a source routed to it is asserted; an edge interrupt latches on a rising edge and
/// stays pending until a 1 is written to its CPU_INT_CLEAR bit (the manual describes setting and then clearing the bit;
/// here the write of 1 clears it). An interrupt is offered to the core when it is pending, enabled, and its priority is
/// not 0 and is at least the threshold; among those the core takes the highest priority, and of equal priorities the
/// lowest number. Edges are seen when the chip derives the lines again (after any peripheral access or device tick), so
/// a source that rises and falls between two derivations is not latched.
/// </summary>
public sealed class Esp32C3InterruptController : EspDevice
{
    /// <summary>The number of peripheral interrupt sources (Table 8.3-1; the map registers end at 0x0F4).</summary>
    public const int Sources = 62;

    const uint EnableOffset = 0x104, TypeOffset = 0x108, ClearOffset = 0x10C, PendingOffset = 0x110;
    const uint PriorityOffset = 0x114, ThresholdOffset = 0x194;

    /// <summary>The routes of the sources and their status, in the matrix model the Xtensa chips share: one core, the
    /// status registers at 0x0F8, map registers reset to 0, and the date register at 0x7FC.</summary>
    public readonly InterruptMatrix Matrix = new(Sources, 1, 0x0F8, 0, 0x7FC, 0x0200_7210);

    readonly uint[] priority = new uint[32];
    readonly RegRam ram = new();
    uint enable, type, threshold, edgePending, previousRaw;

    /// <summary>The CPU interrupts that are pending now: level interrupts with an asserted source and latched edge
    /// interrupts (CPU_INT_EIP_STATUS).</summary>
    public uint Pending { get; private set; }

    /// <summary>
    /// Derives the CPU interrupt lines from <paramref name="status"/>, the asserted sources (one bit per source
    /// number), latching the rising edges of edge interrupts, and returns the interrupts the core may take now
    /// (pending, enabled, and at or above the threshold with a priority other than 0).
    /// </summary>
    public uint Update(uint[] status)
    {
        Matrix.Status = [status[0], status[1], 0, 0];
        uint raw = 0;
        for (int word = 0; 2 > word; ++word)
        {
            for (uint bits = status[word]; 0 != bits; bits &= bits - 1)
            {
                int source = word * 32 + BitOperations.TrailingZeroCount(bits);
                if (Sources <= source) break;
                uint line = Matrix.Map[0][source];
                if (0 != line) raw |= 1u << (int)line;
            }
        }
        edgePending |= raw & ~previousRaw & type;
        previousRaw = raw;
        Pending = (raw & ~type) | edgePending;
        uint offered = 0;
        for (uint bits = Pending & enable; 0 != bits; bits &= bits - 1)
        {
            int line = BitOperations.TrailingZeroCount(bits);
            if (0 != priority[line] && threshold <= priority[line]) offered |= 1u << line;
        }
        return offered;
    }

    /// <summary>Of the interrupts in <paramref name="offered"/> (never 0), the one the core takes: the highest
    /// priority, and of equal priorities the lowest number (TRM section 1.5.2).</summary>
    public int Select(uint offered)
    {
        int best = BitOperations.TrailingZeroCount(offered);
        for (uint bits = offered & (offered - 1); 0 != bits; bits &= bits - 1)
        {
            int line = BitOperations.TrailingZeroCount(bits);
            if (priority[line] > priority[best]) best = line;
        }
        return best;
    }

    public override uint Read(uint offset) => offset switch
    {
        < EnableOffset => Matrix.Read(offset),
        EnableOffset => enable,
        TypeOffset => type,
        PendingOffset => Pending,
        >= PriorityOffset and < ThresholdOffset => priority[(offset - PriorityOffset) / 4],
        ThresholdOffset => threshold,
        0x7FC => Matrix.Read(offset),
        _ => ram.Read(offset),
    };

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case < EnableOffset: return Matrix.Write(offset, value);
            case EnableOffset: enable = value & ~1u; break;
            case TypeOffset: type = value & ~1u; break;
            case ClearOffset: edgePending &= ~value; break;
            case >= PriorityOffset and < ThresholdOffset: priority[(offset - PriorityOffset) / 4] = value & 0xF; break;
            case ThresholdOffset: threshold = value & 0xF; break;
            default: ram.Set(offset, value); break;
        }
        return WriteEffect.InterruptMap;
    }
}

/// <summary>
/// The ESP32-C3's SYSTEM registers (0x600C0000) with their reset values, including the four software interrupt latches
/// SYSTEM_CPU_INTR_FROM_CPU_0 to 3 at 0x28 to 0x34, which are interrupt sources (bit 0 of each). SYSCLK_CONF (0x58) and
/// CPU_PER_CONF (0x08) select the CPU clock (see <see cref="Esp32C3Peripherals"/>).
/// </summary>
public sealed class Esp32C3SystemRegisters : EspDevice
{
    public readonly RegRam Ram = new();
    const uint SoftwareInterruptOffset = 0x28;
    uint softwareInterrupts;

    public Esp32C3SystemRegisters()
    {
        // The reset values of system_reg.h's fields.
        (uint Offset, uint Value)[] resets =
        [
            (0x04, 0x0000_00C0), (0x08, 0x0000_000C), (0x0C, 0x0000_0001), (0x10, 0xF9C1_E06F), (0x1C, 0x0000_01FE),
            (0x20, 0x0000_00FF), (0x24, 0x0200_1001), (0x38, 0x0000_0001), (0x3C, 0x0000_0001), (0x40, 0x0000_0005),
            (0x48, 0x7FF0_0000), (0x4C, uint.MaxValue), (0x54, 0x0000_0001), (0x58, 0x0000_0001), (0x5C, 0x0000_0003), (0x60, 0x0000_0003),
            (0x64, 0x0000_0003), (0x68, 0x0000_0003),
        ];
        foreach (var (offset, value) in resets) Ram.Set(offset, value);
    }

    static int? SoftwareBit(uint offset) =>
        SoftwareInterruptOffset <= offset && SoftwareInterruptOffset + 16 > offset ? (int)((offset - SoftwareInterruptOffset) / 4) : null;

    public override uint Read(uint offset)
    {
        if (SoftwareBit(offset) is int bit) return (softwareInterrupts >> bit) & 1;
        return 0xFFC == offset ? 0x0200_7150u : Ram.Read(offset);
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        if (SoftwareBit(offset) is int bit)
        {
            if (0 != (value & 1)) softwareInterrupts |= 1u << bit;
            else softwareInterrupts &= ~(1u << bit);
        }
        if (RtcCrcConfig == offset)
        {
            (uint config, uint? crc) = RtcMemoryCrc.Write(value, Ram.Read(offset), RtcMemory);
            Ram.Set(offset, config);
            if (crc is uint sum) Ram.Set(offset + 4, sum);
            return WriteEffect.None;
        }
        if (RtcCrcConfig + 4 == offset) return WriteEffect.None;
        Ram.Set(offset, value);
        if (offset is >= ClockEnable0 and <= ClockEnable0 + 0xC or RsaPower) GatesChanged?.Invoke();
        return WriteEffect.None;
    }

    /// <summary>The RTC fast memory, for its checksum.</summary>
    public byte[] RtcMemory { get; set; } = new byte[8192];

    // SYSTEM_RTC_FASTMEM_CONFIG, followed by SYSTEM_RTC_FASTMEM_CRC.
    const uint RtcCrcConfig = 0x48;

    // SYSTEM_PERIP_CLK_EN0 and 1, SYSTEM_PERIP_RST_EN0 and 1, and SYSTEM_RSA_PD_CTRL.
    const uint ClockEnable0 = 0x10, RsaPower = 0x38;

    /// <summary>Called after a write to a clock, reset, or power register.</summary>
    public Action? GatesChanged { get; set; }

    /// <summary>A bit of SYSTEM_PERIP_CLK_EN0 (<paramref name="register"/> 0) or 1.</summary>
    public bool ClockOn(int register, int bit) => 0 != (Ram.Read(ClockEnable0 + 4 * (uint)register) & 1u << bit);

    /// <summary>A bit of SYSTEM_PERIP_RST_EN0 or 1.</summary>
    public bool InReset(int register, int bit) => 0 != (Ram.Read(ClockEnable0 + 8 + 4 * (uint)register) & 1u << bit);

    /// <summary>Whether RSA's memory has no power: SYSTEM_RSA_PD_CTRL's RSA_MEM_PD (bit 0, set after a reset) unless RSA_MEM_FORCE_PU
    /// (bit 1), or RSA_MEM_FORCE_PD (bit 2).</summary>
    public bool RsaPoweredDown => Ram.Read(RsaPower) is var power && (1 == (power & 3) || 0 != (power & 4));

    public override ulong InterruptSources => softwareInterrupts & 0xF;
}

/// <summary>
/// The ESP32-C3's cache controller (EXTMEM, 0x600C4000): every operation reads as done at once, so ICACHE_LOCK_CTRL's
/// LOCK_DONE, ICACHE_SYNC_CTRL's SYNC_DONE, ICACHE_PRELOAD_CTRL's PRELOAD_DONE, and ICACHE_AUTOLOAD_CTRL's
/// AUTOLOAD_DONE read 1, CACHE_STATE reads idle, and ICACHE_FREEZE's DONE follows its ENA bit. The MMU table at
/// 0x600C5000 is in the bus, and the cache's timing in <see cref="Esp32C3Timing"/>.
/// </summary>
public sealed class Esp32C3Extmem : EspDevice
{
    public readonly RegRam Ram = new();

    public override uint Read(uint offset)
    {
        uint value = Ram.Read(offset);
        return offset switch
        {
            0x01C => value | (1u << 2),
            0x028 => value | (1u << 1),
            0x034 => value | (1u << 1),
            0x040 => value | (1u << 3),
            0x0B0 => 0x001,
            0x0CC => 0 != (value & 1) ? value | (1u << 2) : value & ~(1u << 2),
            0x3FC => 0x0200_7160,
            _ => value,
        };
    }

    /// <summary>Called when the program invalidates cache lines (ICACHE_SYNC_CTRL's INVALIDATE_ENA): all of them, whichever it
    /// named.</summary>
    public Action? Invalidated { get; set; }

    public override WriteEffect Write(uint offset, uint value)
    {
        if (0x028 == offset && 0 != (value & 1)) Invalidated?.Invoke();
        return Ram.Write(offset, value);
    }
}

/// <summary>
/// SYSCON (named APB_CTRL in older ESP-IDF headers, 0x60026000) with the reset values of apb_ctrl_reg.h, and the random
/// number generator at 0xB0 (WDEV_RND_REG), which gives xorshift numbers rather than the radio's noise.
/// </summary>
public sealed class Esp32C3Syscon : EspDevice
{
    const uint RandomOffset = 0xB0;
    readonly RegRam ram = new();
    ulong state = (ulong)Random.Shared.NextInt64() | 1;

    public Esp32C3Syscon()
    {
        (uint Offset, uint Value)[] resets =
        [
            (0x00, 0x0000_0001), (0x04, 0x0001_0727), (0x08, 0x0000_07FF), (0x14, 0xFFFC_E030), (0x28, 0x0000_0003),
            (0x2C, 0x0000_0003), (0x30, 0x0000_0003), (0x34, 0x0000_0003), (0x3C, 0x0040_0000), (0x40, 0x0080_0000),
            (0x44, 0x00C0_0000), (0x48, 0x0000_0400), (0x4C, 0x0000_0400), (0x50, 0x0000_0400), (0x54, 0x0000_0400),
            (0x9C, 0x0000_0015), (0xB4, 0x0000_6480), (0x3FC, 0x0200_7210),
        ];
        foreach (var (offset, value) in resets) ram.Set(offset, value);
    }

    public override uint Read(uint offset)
    {
        if (RandomOffset != offset) return ram.Read(offset);
        ulong x = state;
        x ^= x << 13;
        x ^= x >> 7;
        x ^= x << 17;
        state = x;
        return (uint)(x >> 16);
    }

    public override WriteEffect Write(uint offset, uint value) => ram.Write(offset, value);
}

/// <summary>
/// The CSRs the ESP32-C3 adds to its core (TRM section 1.4.1):
/// <list type="bullet">
/// <item>The performance counter: mpcer (0x7E0, the events to count, reset 0), mpcmr (0x7E1, COUNT_EN in bit 0 and
/// COUNT_SAT in bit 1, reset 3), and mpccr (0x7E2, the 32-bit count, reset 0). Of the events only CYCLE (bit 0, the
/// cycles outside WFI) is counted; the others are not modeled. With COUNT_SAT the count stops at 0xFFFFFFFF, otherwise
/// it wraps. The manual does not list 0x800 to 0x802; the mask ROM enables counting through 0x800 and 0x801 and reads
/// the count at 0x802, while ESP-IDF reads it at 0x7E2 without enabling it. 0x800 to 0x802 are the same registers: a
/// XIAO ESP32C3 read the same mpcer and mpcmr at both, and an mpccr at 0x802 between two at 0x7E2
/// (tools/measurements/c3_audit).</item>
/// <item>The GPIO CSRs cpu_gpio_oen (0x803), cpu_gpio_in (0x804), and cpu_gpio_out (0x805), bits 0 to 7, which hold
/// what is written; they are not connected to the pins (the dedicated GPIO signals of the GPIO matrix are not
/// modeled), and cpu_gpio_in reads 0.</item>
/// <item>The trigger CSRs tselect (0x7A0), tdata1 (0x7A1), tdata2 (0x7A2), and tcontrol (0x7A5), which hold what is
/// written for each of the triggers tselect can name (<paramref name="triggers"/>: 8 by default, a number not verified
/// against the ESP32-C3's manual); tdata1's type field (bits 28 to 31) always reads 2 (Register 1.23). The triggers
/// never fire.</item>
/// <item>CSR 0x000 (ustatus), which the mask ROM writes at reset although the manual does not list it: writes are
/// ignored and it reads 0 (unverified).</item>
/// </list>
/// </summary>
public sealed class Esp32C3CoreCsrs(Func<ulong> activeCycles, int triggers = 8) : IRiscVCustomCsrs
{
    const int UserStatus = 0x000;
    const int Tselect = 0x7A0, Tdata1 = 0x7A1, Tdata2 = 0x7A2, Tcontrol = 0x7A5;
    const int Mpcer = 0x7E0, Mpcmr = 0x7E1, Mpccr = 0x7E2;
    const int UserAliasOffset = 0x800 - 0x7E0;
    const int GpioEnable = 0x803, GpioIn = 0x804, GpioOut = 0x805;

    uint events, mode = 3, gpioEnable, gpioOut, triggerSelect, triggerControl;
    readonly uint[] triggerData1 = new uint[triggers], triggerData2 = new uint[triggers];

    // The count is kept as its value at the last change of the counter's configuration, and the active cycles the
    // core had then.
    uint countBase;
    ulong cyclesBase = activeCycles();

    /// <summary>The dedicated GPIO's outputs (GPIO_OUT) and their enables (GPIO_OEN), a bit for each signal.</summary>
    public uint GpioOutput => gpioOut;

    /// <inheritdoc cref="GpioOutput"/>
    public uint GpioEnables => gpioEnable;

    /// <summary>The levels of the dedicated GPIO's inputs.</summary>
    public Func<uint> GpioInput { get; set; } = () => 0;

    /// <summary>Called with the dedicated GPIO's signals whose output or enable a write changed.</summary>
    public Action<uint> GpioChanged { get; set; } = _ => { };

    /// <summary>Called just before a write changes the dedicated GPIO's outputs or enables.</summary>
    public Action GpioChanging { get; set; } = () => { };

    public bool Implements(int number) => number is UserStatus or Tselect or Tdata1 or Tdata2 or Tcontrol
        or >= Mpcer and <= Mpccr or >= Mpcer + UserAliasOffset and <= Mpccr + UserAliasOffset
        or >= GpioEnable and <= GpioOut;

    /// <summary>mpccr as the counter stands now.</summary>
    public uint Count
    {
        get
        {
            if (0 == (mode & 1) || 0 == (events & 1)) return countBase;
            ulong total = countBase + (activeCycles() - cyclesBase);
            return 0 != (mode & 2) ? (uint)Math.Min(total, uint.MaxValue) : (uint)total;
        }
    }

    void Rebase(uint count)
    {
        countBase = count;
        cyclesBase = activeCycles();
    }

    void Change(ref uint register, uint value)
    {
        uint changed = register ^ value;
        if (0 == changed) return;
        GpioChanging();
        register = value;
        GpioChanged(changed);
    }

    public uint Read(int number, uint operand)
    {
        if (Mpcer + UserAliasOffset <= number && Mpccr + UserAliasOffset >= number) number -= UserAliasOffset;
        return number switch
        {
            Mpcer => events,
            Mpcmr => mode,
            Mpccr => Count,
            GpioEnable => gpioEnable,
            GpioIn => GpioInput(),
            GpioOut => gpioOut,
            Tselect => triggerSelect,
            Tdata1 => (triggerData1[triggerSelect] & 0x0FFF_FFFF) | (2u << 28),
            Tdata2 => triggerData2[triggerSelect],
            Tcontrol => triggerControl,
            _ => 0,
        };
    }

    public void Write(int number, uint value)
    {
        if (Mpcer + UserAliasOffset <= number && Mpccr + UserAliasOffset >= number) number -= UserAliasOffset;
        switch (number)
        {
            case Mpcer:
                Rebase(Count);
                events = value & 0x7FF;
                break;
            case Mpcmr:
                Rebase(Count);
                mode = value & 3;
                break;
            case Mpccr: Rebase(value); break;
            case GpioEnable: Change(ref gpioEnable, value & 0xFF); break;
            case GpioOut: Change(ref gpioOut, value & 0xFF); break;
            case Tselect: triggerSelect = triggers > value ? value : triggerSelect; break;
            case Tdata1: triggerData1[triggerSelect] = value; break;
            case Tdata2: triggerData2[triggerSelect] = value; break;
            case Tcontrol: triggerControl = value & 0x88; break;
        }
    }
}
