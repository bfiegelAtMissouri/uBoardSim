// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-C6 Technical Reference Manual, version 1.2, chapter 3 (Low-Power CPU): sections 3.1 (features),
// 3.2 (CSRs), 3.3 (interrupts and exceptions), 3.7 (system access), and 3.9 (sleep and wakeup); ESP-IDF
// components/hal/esp32c6/include/hal/lp_core_ll.h.

using UBoardSim.RiscV;
using static UBoardSim.Esp32.C6.Esp32C6MemoryMap;

namespace UBoardSim.Esp32.C6;

/// <summary>
/// The bus the ESP32-C6's LP core sees (TRM section 3.7): LP SRAM and HP SRAM, where it fetches, reads, and writes,
/// and the peripherals, except the RISC-V Trace Encoder, ASSIST_DEBUG, and INTPRI (Table 5.3-2's note), which answer
/// with a bus error. It shares the memory and peripherals of <paramref name="bus"/>, the HP core's bus; the ROM, the
/// cache, and the HP core's interrupt controller and CLINT are not on it.
/// </summary>
public sealed class Esp32C6LpBus(Esp32C6Bus bus) : IRiscVBus
{
    static bool Reachable(uint address) =>
        (Esp32C6Bus.LpSramLow <= address && Esp32C6Bus.LpSramHigh > address)
        || (Esp32C6Bus.SramLow <= address && Esp32C6Bus.SramHigh > address)
        || (Esp32C6Peripherals.Base <= address && Esp32C6Peripherals.End > address
            && !(Trace <= address && Trace + 0x1000 > address)
            && !(AssistDebug <= address && AssistDebug + 0x1000 > address)
            && !(InterruptPriority <= address && InterruptPriority + 0x1000 > address));

    static uint Check(uint address, bool write = false) =>
        Reachable(address) ? address : throw new RiscVBusException(address, write);

    public byte Read8(uint address) => bus.Read8(Check(address));

    public ushort Read16(uint address) => bus.Read16(Check(address));

    public uint Read32(uint address) => bus.Read32(Check(address));

    public void Write8(uint address, byte value) => bus.Write8(Check(address, true), value);

    public void Write16(uint address, ushort value) => bus.Write16(Check(address, true), value);

    public void Write32(uint address, uint value) => bus.Write32(Check(address, true), value);

    public ushort Fetch16(uint address)
    {
        bool memory = (Esp32C6Bus.LpSramLow <= address && Esp32C6Bus.LpSramHigh > address)
            || (Esp32C6Bus.SramLow <= address && Esp32C6Bus.SramHigh > address);
        return memory ? bus.Read16(address) : throw new RiscVBusException(address);
    }

    public bool TryMapCode(uint address, out byte[] memory, out int offset, out uint start, out uint end)
    {
        bool memoryAddress = (Esp32C6Bus.LpSramLow <= address && Esp32C6Bus.LpSramHigh > address)
            || (Esp32C6Bus.SramLow <= address && Esp32C6Bus.SramHigh > address);
        if (memoryAddress) return bus.TryMapCode(address, out memory, out offset, out start, out end);
        memory = [];
        offset = 0;
        start = end = 0;
        return false;
    }
}

/// <summary>
/// The ESP32-C6's LP core (TRM chapter 3): an RV32IMAC core (<see cref="RiscVCoreConfiguration.Esp32C6Lp"/>) on an
/// <see cref="Esp32C6LpBus"/>, clocked by LP_FAST_CLK, which LP_CLKRST_LP_CLK_CONF FAST_CLK_SEL (bit 2) picks: the
/// crystal divided by 2 (20 MHz, the reset value) or the 17.5 MHz fast RC oscillator. It sleeps from power-on until the
/// HP core wakes it (section 3.9.2: PMU_LP_CPU_PWR1 WAKEUP_EN bit 0, then PMU_HP_TRIGGER_LP; see
/// <see cref="Esp32C6LowPower"/>); the first wakeup starts it at its reset vector, 0x50000080, with mtvec at
/// 0x50000000 (section 3.3). PMU_LP_CPU_SLEEP_REQ stops it, and with PMU_LP_CPU_SLP_RESET_EN (PMU_LP_CPU_PWR0 bit 30)
/// it resets as it sleeps, so its next wakeup starts again at the reset vector; otherwise it resumes where it stopped.
/// Its one interrupt (30) is its PMU interrupt (LPPERI_INTERRUPT_SOURCE bit 5); the LP timer, LP UART, LP I2C, and LP
/// IO interrupts, the LP timer and other wakeup sources, and the stall and clock gating of the sleep flow are not
/// modeled. Its instruction timing is the HP core's estimate.
/// </summary>
public sealed class Esp32C6LpCore
{
    /// <summary>The address the LP core starts at after a reset (section 3.3).</summary>
    public const uint ResetVector = 0x5000_0080;

    /// <summary>The LP core's one interrupt (section 3.3.1).</summary>
    public const int InterruptLine = 30;

    const uint ResetAtSleep = 1u << 30;
    const ulong CrystalHalfHz = 20_000_000, RcFastHz = 17_500_000;

    readonly Esp32C6Bus bus;
    ulong referenceRemainder;
    bool started;

    public Esp32C6LpCore(Esp32C6Bus bus)
    {
        this.bus = bus;
        Core = new RiscVCpu(new Esp32C6LpBus(bus), RiscVCoreConfiguration.Esp32C6Lp);
        bus.CodeMapChanged += Core.InvalidateCode;
    }

    /// <summary>The core.</summary>
    public RiscVCpu Core { get; }

    /// <summary>True while the core runs (it has been woken and has not asked to sleep).</summary>
    public bool Running { get; private set; }

    /// <summary>The number of times the core has been woken.</summary>
    public int Wakeups { get; private set; }

    /// <summary>LP_FAST_CLK, the core's clock.</summary>
    public ulong ClockHz => 0 != (bus.Peripherals.LowPower.Read(0x0400) & (1u << 2)) ? CrystalHalfHz : RcFastHz;

    /// <summary>Stops the core and puts it in its reset state, as a power-on reset does.</summary>
    public void Stop()
    {
        Running = false;
        started = false;
        Core.Reset();
        Core.InvalidateCode();
    }

    /// <summary>Runs the core for <paramref name="referenceTicks"/> ticks of the 160 MHz reference clock, after
    /// handling the PMU's wake and sleep requests.</summary>
    public void Run(ulong referenceTicks)
    {
        var lowPower = bus.Peripherals.LowPower;
        if (lowPower.LpCoreWakeRequested)
        {
            lowPower.LpCoreWakeRequested = false;
            lowPower.LpCoreSleepRequested = false;
            if (!Running)
            {
                if (!started) Core.Reset();
                started = true;
                Running = true;
                ++Wakeups;
            }
        }
        if (!Running) return;
        ulong total = referenceTicks * ClockHz + referenceRemainder;
        referenceRemainder = total % Esp32C6Peripherals.ReferenceHz;
        long cycles = (long)(total / Esp32C6Peripherals.ReferenceHz);
        while (0 < cycles && Running)
        {
            Core.SetInterruptLine(InterruptLine, lowPower.LpCoreInterrupt);
            cycles -= Core.Step();
            if (!lowPower.LpCoreSleepRequested) continue;
            lowPower.LpCoreSleepRequested = false;
            Running = false;
            if (0 != (lowPower.Read(0x017C) & ResetAtSleep)) started = false;
        }
    }
}
