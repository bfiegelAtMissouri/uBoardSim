// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-C6 Technical Reference Manual, version 1.2, chapter 1 (High-Performance CPU), chapter 2 (Low-Power
// CPU), and chapter 7 (Chip Boot Control).

using System.Text;
using UBoardSim.Debug;
using UBoardSim.Esp32.Peripherals;
using UBoardSim.RiscV;

namespace UBoardSim.Esp32.C6;

/// <summary>
/// An ESP32-C6: the HP core, an RV32IMAC core (<see cref="RiscVCoreConfiguration.Esp32C6"/>) on an
/// <see cref="Esp32C6Bus"/>, booting from the mask ROM's reset vector the way the chip does (ROM, then the second-stage
/// bootloader from flash at 0x0, then the application), and the LP core (<see cref="LpCore"/>). The HP core runs in
/// turns of 64 steps (an instruction, an interrupt entry, or a cycle of WFI), each taking the cycles the core's
/// estimated timing gives at the CPU clock the program selects (see <see cref="Esp32C6PowerClockReset"/>); while it
/// waits in WFI with no interrupt offered, time skips ahead to the next device deadline (at most 512 reference ticks at
/// a time). The interrupt controller decides which CPU interrupts the core is offered and which it takes
/// (<see cref="Esp32C6InterruptController"/>), and the chip's CSRs come from <see cref="Esp32C6CoreCsrs"/>. After each
/// turn the LP core runs for the time the turn took; while it runs, an idle skip lasts at most 64 reference ticks.
/// </summary>
public sealed class Esp32C6 : IRiscVDebugTarget
{
    public const int Quantum = 64;

    // CPU cycles from a write of the dedicated GPIO's CSR to the first read that sees its own pin follow
    // (tools/measurements/c3_c6_fast_gpio).
    const int DedicatedGpioDelay = 6;

    public const int IdleChunk = 512;
    public const uint BootloaderOffset = 0x0;
    public const uint PartitionTableOffset = 0x8000;
    public const uint ApplicationOffset = 0x10000;

    public Esp32C6Bus Bus { get; }
    public RiscVCpu Core { get; }

    /// <summary>The LP core and its own peripherals.</summary>
    public Esp32C6LpCore LpCore { get; }

    /// <summary>The HP core's CSRs outside the standard ones; new at each reset.</summary>
    public Esp32C6CoreCsrs Csrs { get; private set; }

    /// <summary>Time since power-on, in ticks of the 160 MHz reference clock.</summary>
    public ulong Cycles { get; private set; }

    /// <summary>The core cycles counted while the core waited in WFI with no interrupt to take.</summary>
    ulong idleCycles;

    // The cycles a debugger held the core halted, which mpccr counts, as on the chip (tools/measurements/halted_chips).
    ulong haltedCycles;

    ulong referenceRemainder;

    /// <summary>The reference ticks <paramref name="cpuCycles"/> CPU cycles take at the current CPU clock.</summary>
    ulong ToReference(ulong cpuCycles)
    {
        ulong cpuHz = Bus.Peripherals.CpuHz;
        ulong total = cpuCycles * Esp32C6Peripherals.ReferenceHz + referenceRemainder;
        referenceRemainder = total % cpuHz;
        return total / cpuHz;
    }

    // The CPU cycles of the turn under way that the devices' time does not have yet.
    ulong turnCycles;

    /// <summary>Brings the devices' time to the instruction under way: before each access to a peripheral, and at the end of a turn.
    /// </summary>
    void CatchUp()
    {
        if (0 == turnCycles) return;
        ulong ticks = ToReference(turnCycles);
        turnCycles = 0;
        Cycles += ticks;
        Bus.AddTicks(ticks);
    }

    /// <summary>Everything UART0 has sent, as text.</summary>
    public StringBuilder Console { get; } = new();

    /// <summary>Everything the USB Serial/JTAG port has sent to the host, as text.</summary>
    public StringBuilder UsbConsole { get; } = new();

    /// <summary>Symbols of the mask ROM, from its ELF file.</summary>
    public Dictionary<string, uint> RomSymbols { get; } = [];

    /// <param name="flashSize">The size of the flash chip in bytes.</param>
    /// <param name="mac">The MAC address in eFuse; null for 60:55:F9:00:00:06.</param>
    public Esp32C6(int flashSize = 4 << 20, byte[]? mac = null)
    {
        Bus = new Esp32C6Bus(flashSize, mac ?? [0x60, 0x55, 0xF9, 0x00, 0x00, 0x06]);
        Core = new RiscVCpu(Bus, RiscVCoreConfiguration.Esp32C6);
        Csrs = NewCsrs();
        Core.CustomCsrs = Csrs;
        Core.SelectInterrupt = offered => Bus.Peripherals.Interrupts.Select(offered);
        LpCore = new Esp32C6LpCore(Bus);
        debugCores = [Core];
        Execution = new CoreExecutionControl(1, address => RiscVDebugSupport.IsBreakInstruction(address, DebugRead));
        Bus.CodeMapChanged += Core.InvalidateCode;
        Bus.CatchUp = CatchUp;
        timing = new Esp32C6Timing(Bus);
        timing.Cleared += Core.ForgetLine;
        Core.MemoryTiming = timing;
        ConnectCache();
        DedicatedGpio.Connect(Bus.Peripherals.Gpio, Csrs.Shared, DedicatedGpioDelay, () => Core.Cycles, Bus.FlushTicks, () => Bus.InterruptsDirty = true);
        ConnectConsoles();
    }

    readonly Esp32C6Timing timing;

    void ConnectCache() => Bus.Peripherals.Cache.Invalidated = timing.Clear;

    Esp32C6CoreCsrs NewCsrs() => new(() => Core.Cycles - idleCycles + haltedCycles);

    /// <summary>Called with each byte UART0 sends.</summary>
    public event Action<byte>? ConsoleWritten;

    /// <summary>Called with each packet the USB Serial/JTAG port sends to the host.</summary>
    public event Action<byte[]>? UsbConsoleWritten;

    void ConnectConsoles()
    {
        Bus.Peripherals.Uart[0].Transmit = b =>
        {
            Console.Append((char)b);
            ConsoleWritten?.Invoke(b);
        };
        Bus.Peripherals.UsbSerialJtag.Transmit = packet =>
        {
            UsbConsole.Append(Encoding.Latin1.GetString(packet));
            UsbConsoleWritten?.Invoke(packet);
        };
    }

    /// <summary>Raised after a chip reset, when the peripherals are new objects: a board connects to them again.
    /// </summary>
    public event Action? Rebooted;

    /// <summary>The number of chip resets since the chip was made.</summary>
    public int Resets { get; private set; }

    /// <summary>
    /// Resets the chip with reset cause <paramref name="cause"/> (an <see cref="Esp32C6LowPower"/> Reset value; a
    /// board's reset button gives power-on): the HP core, its CSRs, and the HP peripherals reset and the ROM boots
    /// again from flash. Memory and time are kept, and the low-power blocks are kept unless the cause resets them. The
    /// LP core stops after a power-on reset and keeps running after any other. A CPU reset, which ESP-IDF's esp_restart ends with,
    /// leaves the HP peripherals as they are too, so that pins keep their levels (tools/measurements/c3_c6_sleep).
    /// </summary>
    public void Reset(uint cause = Esp32C6LowPower.ResetPowerOn)
    {
        if (RtcControl.IsCpuReset(cause)) Bus.ResetCore(cause);
        else Bus.Reset(cause);
        Core.Reset();
        Core.InvalidateCode();
        Csrs = NewCsrs();
        Core.CustomCsrs = Csrs;
        if (Esp32C6LowPower.ResetPowerOn == cause) LpCore.Stop();
        ConnectConsoles();
        timing.Clear();
        ConnectCache();
        DedicatedGpio.Connect(Bus.Peripherals.Gpio, Csrs.Shared, DedicatedGpioDelay, () => Core.Cycles, Bus.FlushTicks, () => Bus.InterruptsDirty = true);
        ++Resets;
        Rebooted?.Invoke();
    }

    /// <summary>
    /// Loads the mask ROM from Espressif's ROM ELF file (esp32c6_rev0_rom.elf from espressif/esp-rom-elfs): its
    /// segments, its allocated sections, and the copies of its RAM initializers that the reset handler reads.
    /// Segments outside the ROM and RAM (the file's copy of read-only data at 0x42000000, where the chip has the cache)
    /// are skipped.
    /// </summary>
    public void LoadRom(byte[] romElf)
    {
        var elf = ElfImage.Parse(romElf);
        foreach (var segment in elf.Segments)
        {
            if (0 == segment.Data.Length) continue;
            Bus.Load(segment.VirtualAddress, segment.Data);
            if (segment.PhysicalAddress != segment.VirtualAddress) Bus.Load(segment.PhysicalAddress, segment.Data);
        }
        foreach (var section in elf.Sections)
            if (!section.Bss && 0 != section.Data.Length) Bus.Load(section.Address, section.Data);
        // The reset handler copies RAM initializers from ROM by a table of 12-byte entries (destination start,
        // destination end, ROM source) from _data_table_start to _bss_table_start. The ELF file holds the RAM copies
        // but not the ROM copies, so they are filled in from the RAM contents just loaded.
        if (elf.Symbols.TryGetValue("_data_table_start", out uint start) && elf.Symbols.TryGetValue("_bss_table_start", out uint end))
        {
            for (uint entry = start; end >= entry + 12; entry += 12)
            {
                uint first = Bus.Read32(entry), last = Bus.Read32(entry + 4), source = Bus.Read32(entry + 8);
                if (last <= first || 0x20000 <= last - first) continue;
                var bytes = new byte[last - first];
                for (uint i = 0; bytes.Length > i; ++i) bytes[i] = Bus.Read8(first + i);
                Bus.Load(source, bytes);
            }
        }
        foreach (var (name, address) in elf.Symbols) RomSymbols.TryAdd(name, address);
    }

    /// <summary>Writes <paramref name="data"/> into the flash at <paramref name="offset"/>.</summary>
    public void LoadFlash(uint offset, byte[] data)
    {
        if (Bus.Flash.Length < offset + data.Length) throw new ArgumentException("The image does not fit in the flash");
        data.CopyTo(Bus.Flash, offset);
        Core.InvalidateCode();
    }

    void UpdateInterruptLines()
    {
        Bus.InterruptsDirty = false;
        Core.SetInterruptLines(Bus.Peripherals.CpuLines());
    }

    /// <summary>True while the core waits in WFI and no interrupt it enables is offered to wake it.</summary>
    bool WaitingIdle => Core.Waiting && 0 == (Core.InterruptLines & MieValue);

    uint MieValue => Core.TryReadCsr(RiscVCpu.Mie, out uint mie) ? mie : 0;

    /// <summary>Runs one turn of the core, or one idle skip, and returns the reference ticks that passed.</summary>
    public ulong RunRound()
    {
        bool debugging = Execution.Attached;
        if (debugging || Core.Bus is RiscVWatchingBus) RiscVDebugSupport.UpdateWatching(debugCores, Execution);
        bool halted = Execution.Halted;
        Bus.Peripherals.Systimer.HaltedCores = halted ? 1u : 0;
        if (Bus.InterruptsDirty) UpdateInterruptLines();
        bool sleeping = Bus.Peripherals.LowPower.Sleeping;
        ulong cycles;
        if (halted || sleeping || WaitingIdle)
        {
            ulong chunk = IdleChunk;
            if (Bus.Peripherals.CyclesUntilDeadline() is ulong deadline) chunk = Math.Clamp(deadline, 1, IdleChunk);
            if (0 < scheduled.Count && scheduled.Peek().At > Cycles) chunk = Math.Min(chunk, scheduled.Peek().At - Cycles);
            if (LpCore.Running) chunk = Math.Min(chunk, Quantum);
            cycles = chunk;
            ulong cpuCycles = Math.Max(1, chunk * Bus.Peripherals.CpuHz / Esp32C6Peripherals.ReferenceHz);
            if (halted) haltedCycles += cpuCycles;
            // A sleeping chip's core does not count cycles.
            else if (!sleeping) idleCycles += (ulong)Core.SkipWait((int)cpuCycles);
            Cycles += cycles;
            Bus.AddTicks(cycles);
        }
        else
        {
            ulong before = Cycles;
            for (int i = 0; Quantum > i; ++i)
            {
                if (Bus.InterruptsDirty) UpdateInterruptLines();
                if (WaitingIdle)
                {
                    int skipped = Core.SkipWait(Quantum - i);
                    idleCycles += (ulong)skipped;
                    turnCycles += (ulong)skipped;
                    break;
                }
                if (debugging && Execution.HaltBefore(0, Core.Pc)) break;
                bool waiting = Core.Waiting;
                int stepCycles = Core.Step();
                if (waiting && Core.Waiting) idleCycles += (ulong)stepCycles;
                turnCycles += (ulong)stepCycles;
                if (!debugging) continue;
                Execution.AfterStep(0);
                if (Execution.Halted) break;
            }
            CatchUp();
            cycles = Cycles - before;
        }
        LpCore.Run(cycles);
        Bus.FlushTicks();
        while (0 < scheduled.Count && scheduled.Peek().At <= Cycles)
        {
            scheduled.Dequeue().Action();
            Bus.InterruptsDirty = true;
        }
        if (Bus.Peripherals.LowPower.ResetRequest is uint cause) Reset(cause);
        return cycles;
    }

    /// <summary>A debugger's control of the HP core: breakpoints, watchpoints, steps, and halts. While the core is
    /// halted, <see cref="RunRound"/> does not run it, while time, the peripherals, and the LP core go on, but for the
    /// system timer (<see cref="Systimer.HaltedCores"/>). A halt ends the turn it happens in.</summary>
    public CoreExecutionControl Execution { get; }

    IReadOnlyList<RiscVCpu> IRiscVDebugTarget.DebugCores => debugCores;

    readonly RiscVCpu[] debugCores;

    byte? IRiscVDebugTarget.DebugRead(uint address) => DebugRead(address);

    byte? DebugRead(uint address)
    {
        try
        {
            return Bus.Read8(address);
        }
        catch (RiscVBusException)
        {
            return null;
        }
    }

    bool IRiscVDebugTarget.DebugWrite(uint address, byte value)
    {
        try
        {
            Bus.Write8(address, value);
            return true;
        }
        catch (RiscVBusException)
        {
            return false;
        }
    }

    void IRiscVDebugTarget.DebugReset() => Reset();

    /// <summary>Disables the two timer groups' watchdogs and the RTC watchdog with the writes of esp32c6_wdt_disable in
    /// Espressif's OpenOCD (tcl/target/esp32c6.cfg), which its halted event runs: the write-protect registers
    /// (TIMG_WDTWPROTECT at 0x64, LP_WDT_WPROTECT at 0x600B1C18), then the configuration registers (TIMG_WDTCONFIG0 at
    /// 0x48, LP_WDT_CONFIG0 at 0x600B1C00). That procedure also sets the super watchdog's auto-feed bit; the
    /// simulator's super watchdog never resets the chip. The addresses are from ESP-IDF's register headers; the OpenOCD
    /// script is not checked line by line.</summary>
    void IRiscVDebugTarget.DisableWatchdogs() =>
        RiscVDebugSupport.DisableWatchdogs(Bus, (0x6000_8064, 0x6000_8048), (0x6000_9064, 0x6000_9048), (0x600B_1C18, 0x600B_1C00));

    readonly record struct ScheduledEvent(ulong At, long Order, Action Action);

    readonly PriorityQueue<ScheduledEvent, (ulong, long)> scheduled = new();
    long scheduledOrder;

    /// <summary>
    /// Runs <paramref name="action"/> when the chip's time reaches <paramref name="atCycle"/> (reference ticks), at the
    /// end of the turn in which it does (within 64 steps of the core). Events at the same time run in the order
    /// scheduled.
    /// </summary>
    public void ScheduleAt(ulong atCycle, Action action)
    {
        var e = new ScheduledEvent(atCycle, ++scheduledOrder, action);
        scheduled.Enqueue(e, (atCycle, e.Order));
    }

    /// <summary>Runs <paramref name="action"/> <paramref name="seconds"/> from now (see <see cref="ScheduleAt"/>).
    /// </summary>
    public void ScheduleIn(double seconds, Action action) =>
        ScheduleAt(Cycles + (ulong)Math.Round(seconds * Esp32C6Peripherals.ReferenceHz), action);

    /// <summary>Runs for at least <paramref name="cycles"/> reference ticks.</summary>
    public void Run(ulong cycles)
    {
        ulong stop = Cycles + cycles;
        while (Cycles < stop) RunRound();
    }

    /// <summary>Runs for at least <paramref name="seconds"/> of emulated time.</summary>
    public void RunSeconds(double seconds) => Run((ulong)(seconds * Esp32C6Peripherals.ReferenceHz));
}
