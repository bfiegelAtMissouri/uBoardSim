// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-C3 Technical Reference Manual, version 1.4, chapter 1 (ESP-RISC-V CPU) and chapter 7 (Chip Boot
// Control). Also ported in part from esp32sim (esp32c3/src/soc.rs, esp-soc/src/machine.rs), Copyright (c) 2026 Joakim
// Eriksson, Alice, and Mattia Fiumara, MIT License.

using System.Text;
using UBoardSim.Debug;
using UBoardSim.Esp32.Peripherals;
using UBoardSim.RiscV;

namespace UBoardSim.Esp32.C3;

/// <summary>
/// An ESP32-C3: one RV32IMC core (<see cref="RiscVCoreConfiguration.Esp32C3"/>) on an <see cref="Esp32C3Bus"/>,
/// booting from the mask ROM's reset vector the way the chip does (ROM, then the second-stage bootloader from flash at
/// 0x0, then the application). The core runs in turns of 64 steps (an instruction, an interrupt entry, or a cycle of
/// WFI), each taking its measured cycles (<see cref="RiscVTiming.Esp32C3"/>, <see cref="Esp32C3Timing"/>) at the CPU clock the program selects (see
/// <see cref="Esp32C3Peripherals"/>); while it waits in WFI with no interrupt offered, time skips ahead to the next
/// device deadline (at most 512 reference ticks at a time). The interrupt controller decides which CPU interrupts the
/// core is offered and which it takes (<see cref="Esp32C3InterruptController"/>), and the chip's CSRs come from
/// <see cref="Esp32C3CoreCsrs"/>.
/// </summary>
public sealed class Esp32C3 : IRiscVDebugTarget
{
    public const int Quantum = 64;

    // CPU cycles from a write of the dedicated GPIO's CSR to the first read that sees its own pin follow
    // (tools/measurements/c3_c6_fast_gpio).
    const int DedicatedGpioDelay = 5;

    public const int IdleChunk = 512;
    public const uint BootloaderOffset = 0x0;
    public const uint PartitionTableOffset = 0x8000;
    public const uint ApplicationOffset = 0x10000;

    public Esp32C3Bus Bus { get; }
    public RiscVCpu Core { get; }

    /// <summary>The chip's CSRs outside the standard ones; new at each reset.</summary>
    public Esp32C3CoreCsrs Csrs { get; private set; }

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
        ulong total = cpuCycles * Esp32C3Peripherals.ReferenceHz + referenceRemainder;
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
    /// <param name="mac">The MAC address in eFuse; null for 7C:DF:A1:00:00:03.</param>
    public Esp32C3(int flashSize = 4 << 20, byte[]? mac = null)
    {
        Bus = new Esp32C3Bus(flashSize, mac ?? [0x7C, 0xDF, 0xA1, 0x00, 0x00, 0x03]);
        Core = new RiscVCpu(Bus, RiscVCoreConfiguration.Esp32C3);
        Csrs = NewCsrs();
        Core.CustomCsrs = Csrs;
        Core.SelectInterrupt = offered => Bus.Peripherals.Interrupts.Select(offered);
        debugCores = [Core];
        Execution = new CoreExecutionControl(1, address => RiscVDebugSupport.IsBreakInstruction(address, DebugRead));
        Bus.CodeMapChanged += Core.InvalidateCode;
        Bus.CatchUp = CatchUp;
        timing = new Esp32C3Timing(Bus);
        timing.Cleared += Core.ForgetLine;
        Core.MemoryTiming = timing;
        ConnectCache();
        DedicatedGpio.Connect(Bus.Peripherals.Gpio, Csrs, DedicatedGpioDelay, () => Core.Cycles, Bus.FlushTicks, () => Bus.InterruptsDirty = true);
        ConnectConsoles();
    }

    readonly Esp32C3Timing timing;

    /// <summary>The cache that the core reads flash through.</summary>
    public EspRiscVTiming Cache => timing;

    void ConnectCache() => Bus.Peripherals.Extmem.Invalidated = timing.Clear;

    Esp32C3CoreCsrs NewCsrs() => new(() => Core.Cycles - idleCycles + haltedCycles);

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
    /// Resets the chip with reset cause <paramref name="cause"/> (an <see cref="RtcControl"/> Reset value; a board's
    /// reset button gives power-on): the core, its CSRs, and the peripherals reset and the ROM boots again from flash.
    /// Memory and time are kept. A software or watchdog reset the program requests runs through here at the end of
    /// the round. A CPU reset, which ESP-IDF's esp_restart ends with, leaves the peripherals as they are, so that pins keep their
    /// levels, as a XIAO ESP32C3's do (tools/measurements/c3_c6_sleep).
    /// </summary>
    public void Reset(uint cause = RtcControl.ResetPowerOn)
    {
        if (RtcControl.IsCpuReset(cause)) Bus.ResetCore(cause);
        else Bus.Reset(cause);
        Core.Reset();
        Core.InvalidateCode();
        Csrs = NewCsrs();
        Core.CustomCsrs = Csrs;
        ConnectConsoles();
        timing.Clear();
        ConnectCache();
        DedicatedGpio.Connect(Bus.Peripherals.Gpio, Csrs, DedicatedGpioDelay, () => Core.Cycles, Bus.FlushTicks, () => Bus.InterruptsDirty = true);
        ++Resets;
        Rebooted?.Invoke();
    }

    /// <summary>
    /// Loads the mask ROM from Espressif's ROM ELF file (esp32c3_rev3_rom.elf from espressif/esp-rom-elfs, for chip
    /// revisions v0.3 and later): its segments, its allocated sections, and the copies of its RAM initializers that the
    /// reset handler and the Bluetooth controller's initialization read.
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
        // The reset handler copies RAM initializers from ROM by a table of 16-byte entries (destination start,
        // destination end, ROM source, 0) between _data_start and _data_end. The ELF file does not hold the ROM copies
        // of some of them, so they are filled in from the RAM contents just loaded.
        if (elf.Symbols.TryGetValue("_data_start", out uint start) && elf.Symbols.TryGetValue("_data_end", out uint end))
        {
            for (uint entry = start; end >= entry + 16; entry += 16)
            {
                uint first = Bus.Read32(entry), last = Bus.Read32(entry + 4), source = Bus.Read32(entry + 8);
                if (last <= first || 0x20000 <= last - first) continue;
                var bytes = new byte[last - first];
                for (uint i = 0; bytes.Length > i; ++i) bytes[i] = Bus.Read8(first + i);
                Bus.Load(source, bytes);
            }
        }
        // The Bluetooth controller's initializer (.data_btdm) is copied from the ROM address that _data_start_btdm_rom
        // holds, outside the table; the ELF file holds only its RAM copy.
        if (elf.Symbols.TryGetValue("_data_start_btdm_rom", out uint pointer)
            && elf.Sections.FirstOrDefault(s => ".data_btdm" == s.Name) is { } btdm)
            Bus.Load(Bus.Read32(pointer), btdm.Data);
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

    /// <summary>True while the core waits in WFI and no interrupt is offered to wake it.</summary>
    bool WaitingIdle => Core.Waiting && 0 == Core.InterruptLines;

    /// <summary>Runs one turn of the core, or one idle skip, and returns the reference ticks that passed.</summary>
    public ulong RunRound()
    {
        bool debugging = Execution.Attached;
        if (debugging || Core.Bus is RiscVWatchingBus) RiscVDebugSupport.UpdateWatching(debugCores, Execution);
        bool halted = Execution.Halted;
        Bus.Peripherals.Systimer.HaltedCores = halted ? 1u : 0;
        if (Bus.InterruptsDirty) UpdateInterruptLines();
        bool sleeping = Bus.Peripherals.Rtc.Sleeping;
        ulong cycles;
        if (halted || sleeping || WaitingIdle)
        {
            ulong chunk = IdleChunk;
            if (Bus.Peripherals.CyclesUntilDeadline() is ulong deadline) chunk = Math.Clamp(deadline, 1, IdleChunk);
            if (0 < scheduled.Count && scheduled.Peek().At > Cycles) chunk = Math.Min(chunk, scheduled.Peek().At - Cycles);
            cycles = chunk;
            // A sleeping chip's core does not count cycles.
            if (!sleeping)
            {
                ulong cpuCycles = Math.Max(1, chunk * Bus.Peripherals.CpuHz / Esp32C3Peripherals.ReferenceHz);
                if (halted) haltedCycles += cpuCycles;
                else idleCycles += (ulong)Core.SkipWait((int)cpuCycles);
            }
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
        Bus.FlushTicks();
        while (0 < scheduled.Count && scheduled.Peek().At <= Cycles)
        {
            scheduled.Dequeue().Action();
            Bus.InterruptsDirty = true;
        }
        if (Bus.Peripherals.Rtc.ResetRequest is uint cause) Reset(cause);
        return cycles;
    }

    /// <summary>A debugger's control of the core: breakpoints, watchpoints, steps, and halts. While the core is halted,
    /// <see cref="RunRound"/> does not run it, while time and the peripherals go on, but for the system timer
    /// (<see cref="Systimer.HaltedCores"/>). A halt ends the turn it happens in.</summary>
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

    /// <summary>Disables the two timer groups' watchdogs and the RTC watchdog with the writes of esp32c3_wdt_disable
    /// in Espressif's OpenOCD (tcl/target/esp32c3.cfg), which its halted event runs. That procedure also sets the super
    /// watchdog's auto-feed bit and clears the watchdogs' interrupts; the simulator has no super watchdog, and the
    /// interrupts are left as they are.</summary>
    void IRiscVDebugTarget.DisableWatchdogs() =>
        RiscVDebugSupport.DisableWatchdogs(Bus, (0x6001_F064, 0x6001_F048), (0x6002_0064, 0x6002_0048), (0x6000_80A8, 0x6000_8090));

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
        ScheduleAt(Cycles + (ulong)Math.Round(seconds * Esp32C3Peripherals.ReferenceHz), action);

    /// <summary>Runs for at least <paramref name="cycles"/> reference ticks.</summary>
    public void Run(ulong cycles)
    {
        ulong stop = Cycles + cycles;
        while (Cycles < stop) RunRound();
    }

    /// <summary>Runs for at least <paramref name="seconds"/> of emulated time.</summary>
    public void RunSeconds(double seconds) => Run((ulong)(seconds * Esp32C3Peripherals.ReferenceHz));
}
