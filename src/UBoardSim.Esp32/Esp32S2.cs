// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using UBoardSim.Esp32.Peripherals;
using UBoardSim.Debug;
using UBoardSim.Esp32.Usb;
using UBoardSim.Xtensa;

namespace UBoardSim.Esp32;

/// <summary>
/// An ESP32-S2: one Xtensa LX7 core on an <see cref="Esp32S2Bus"/>, booting from the mask ROM's reset vector the way
/// the chip does (ROM, then the second-stage bootloader from flash at 0x1000, then the application). The core runs in
/// turns of 64 instructions, one instruction per cycle of the CPU clock the program selects (see
/// <see cref="Esp32S2Peripherals"/>); while it waits in WAITI, time skips ahead to the next device deadline (at most 512
/// reference ticks at a time).
/// </summary>
public sealed class Esp32S2 : IXtensaDebugTarget
{
    public const int Quantum = 64;
    public const int IdleChunk = 512;
    public const uint BootloaderOffset = 0x1000;
    public const uint PartitionTableOffset = 0x8000;
    public const uint ApplicationOffset = 0x10000;

    public Esp32S2Bus Bus { get; }
    public XtensaCpu Core { get; }

    /// <summary>Time since power-on, in ticks of the 240 MHz reference clock.</summary>
    public ulong Cycles { get; private set; }

    ulong referenceRemainder;

    /// <summary>The reference ticks <paramref name="cpuCycles"/> CPU cycles take at the current CPU clock.</summary>
    ulong ToReference(ulong cpuCycles)
    {
        ulong cpuMHz = Bus.Peripherals.CpuHz / 1_000_000;
        ulong total = cpuCycles * (Esp32S2Peripherals.ReferenceHz / 1_000_000) + referenceRemainder;
        referenceRemainder = total % cpuMHz;
        return total / cpuMHz;
    }

    /// <summary>Everything UART0 has sent, as text.</summary>
    public StringBuilder Console { get; } = new();

    /// <summary>Symbols of the mask ROM, from its ELF file.</summary>
    public Dictionary<string, uint> RomSymbols { get; } = [];

    public Esp32S2(int flashSize = 4 << 20, int psramSize = 2 << 20, byte[]? mac = null)
    {
        Bus = new Esp32S2Bus(flashSize, psramSize, mac ?? [0x7C, 0xDF, 0xA1, 0x00, 0x00, 0x02]);
        Core = new XtensaCpu(Bus)
        {
            ProcessorId = 0xCDCD,
            // The S2's core-isa.h: no zero-overhead loops, MAC16, booleans, floating point, or S32C1I.
            Missing = XtensaMissingOptions.Loops | XtensaMissingOptions.Mac16 | XtensaMissingOptions.Booleans
                | XtensaMissingOptions.FloatingPoint | XtensaMissingOptions.S32C1I,
        };
        debugCores = [Core];
        Execution = new CoreExecutionControl(1, address => XtensaDebugSupport.IsBreakInstruction(address, DebugRead));
        Core.Reset();
        Bus.CodeMapChanged += Core.InvalidateCode;
        ConnectConsole();
        ConnectAnalogInputs();
    }

    readonly Dictionary<int, double> pinVolts = [];

    /// <summary>Puts <paramref name="volts"/> on GPIO <paramref name="gpio"/> for the ADCs to convert (ADC1 channels 0
    /// to 9 are GPIO1 to GPIO10, ADC2 channels 0 to 9 GPIO11 to GPIO20).</summary>
    public void SetVoltage(int gpio, double volts) => pinVolts[gpio] = volts;

    void ConnectAnalogInputs() =>
        Bus.Peripherals.Rtc.PinVolts = gpio => pinVolts.TryGetValue(gpio, out double volts) ? volts : 0;

    /// <summary>Called with each byte UART0 sends.</summary>
    public event Action<byte>? ConsoleWritten;

    void ConnectConsole()
    {
        Bus.Peripherals.Uart[0].Transmit = b =>
        {
            Console.Append((char)b);
            ConsoleWritten?.Invoke(b);
        };
    }

    /// <summary>Raised after a chip reset, when the peripherals are new objects: a board connects to them again.
    /// </summary>
    public event Action? Rebooted;

    /// <summary>The number of chip resets since the chip was made.</summary>
    public int Resets { get; private set; }

    /// <summary>
    /// Resets the chip with reset cause <paramref name="cause"/> (an <see cref="RtcControl"/> Reset value; a board's
    /// reset button gives power-on): the core and peripherals reset and the ROM boots again from flash. Memory and time
    /// are kept. A software or watchdog reset the program requests runs through here at the end of the round.
    /// </summary>
    public void Reset(uint cause = RtcControl.ResetPowerOn)
    {
        Bus.Reset(cause);
        Core.Reset();
        Core.InvalidateCode();
        ConnectConsole();
        ConnectAnalogInputs();
        ++Resets;
        Rebooted?.Invoke();
    }

    /// <summary>Connects a USB host to the chip's USB pins (GPIO 19 and 20), as a board's USB connector does: the host
    /// supplies VBUS and talks to the USB-OTG controller.</summary>
    public void PlugIn(UsbHostPort host) => Bus.Peripherals.UsbOtg.Attach(host);

    /// <summary>Loads the mask ROM from Espressif's ROM ELF file (esp32s2_rev0_rom.elf from espressif/esp-rom-elfs):
    /// its segments, its allocated sections, and the copies of its RAM initializers that the reset handler reads.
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
        foreach (var (name, address) in elf.Symbols) RomSymbols.TryAdd(name, address);
    }

    /// <summary>Writes <paramref name="data"/> into the flash at <paramref name="offset"/>.</summary>
    public void LoadFlash(uint offset, byte[] data)
    {
        if (Bus.Flash.Length < offset + data.Length) throw new ArgumentException("The image does not fit in the flash");
        data.CopyTo(Bus.Flash, offset);
    }

    void UpdateInterruptLines()
    {
        Bus.InterruptsDirty = false;
        Core.SetInterruptLines(Bus.Peripherals.CpuLines());
    }

    /// <summary>Runs one turn of the core, or one idle skip, and returns the reference ticks that passed.</summary>
    public ulong RunRound()
    {
        bool debugging = Execution.Attached;
        if (debugging || Core.Bus is XtensaWatchingBus) XtensaDebugSupport.UpdateWatching(debugCores, Execution);
        bool halted = Execution.Halted;
        if (Bus.InterruptsDirty) UpdateInterruptLines();
        bool idle = halted || Bus.Peripherals.Rtc.Sleeping || (Core.Waiting && !Core.InterruptPending);
        ulong cycles;
        if (idle)
        {
            ulong chunk = IdleChunk;
            if (Bus.Peripherals.CyclesUntilDeadline() is ulong deadline) chunk = Math.Clamp(deadline, 1, IdleChunk);
            if (0 < scheduled.Count && scheduled.Peek().At > Cycles) chunk = Math.Min(chunk, scheduled.Peek().At - Cycles);
            cycles = chunk;
            // A sleeping chip's core, and a halted core, do not count cycles.
            if (!Bus.Peripherals.Rtc.Sleeping && !halted)
                Core.AdvanceWhileWaiting((uint)Math.Max(1, chunk * (Bus.Peripherals.CpuHz / 1_000_000) / (Esp32S2Peripherals.ReferenceHz / 1_000_000)));
        }
        else
        {
            for (int i = 0; Quantum > i;)
            {
                if (Bus.InterruptsDirty) UpdateInterruptLines();
                if (Core.Waiting)
                {
                    int skipped = Core.SkipWait(Quantum - i);
                    if (0 < skipped)
                    {
                        i += skipped;
                        continue;
                    }
                }
                if (debugging && Execution.HaltBefore(0, Core.Pc)) break;
                Core.Step();
                ++i;
                if (!debugging) continue;
                Execution.AfterStep(0);
                if (Execution.Halted) break;
            }
            cycles = ToReference(Quantum);
        }
        Cycles += cycles;
        Bus.AddCycles(cycles);
        Bus.FlushTicks();
        while (0 < scheduled.Count && scheduled.Peek().At <= Cycles)
        {
            scheduled.Dequeue().Action();
            Bus.InterruptsDirty = true;
        }
        if (Bus.Peripherals.Rtc.ResetRequest is uint cause) Reset(cause);
        return cycles;
    }

    /// <summary>A debugger's control of the cores: breakpoints, watchpoints, steps, and halts. While the cores are
    /// halted, <see cref="RunRound"/> runs neither core and their cycle counters stand still, while time and the
    /// peripherals go on. A halt ends the turn it happens in, which still counts as a whole turn.</summary>
    public CoreExecutionControl Execution { get; }

    IReadOnlyList<XtensaCpu> IXtensaDebugTarget.DebugCores => debugCores;

    readonly XtensaCpu[] debugCores;

    byte? IXtensaDebugTarget.DebugRead(uint address) => DebugRead(address);

    byte? DebugRead(uint address)
    {
        try
        {
            return Bus.Read8(address);
        }
        catch (XtensaBusException)
        {
            return null;
        }
    }

    bool IXtensaDebugTarget.DebugWrite(uint address, byte value)
    {
        try
        {
            Bus.Write8(address, value);
            return true;
        }
        catch (XtensaBusException)
        {
            return false;
        }
    }

    void IXtensaDebugTarget.DebugReset() => Reset();

    /// <summary>The write-protect and first configuration registers of the TIMG0, TIMG1, and RTC watchdogs.</summary>
    void IXtensaDebugTarget.DisableWatchdogs() =>
        XtensaDebugSupport.DisableWatchdogs(Bus, (0x3F41_F064, 0x3F41_F048), (0x3F42_0064, 0x3F42_0048), (0x3F40_80AC, 0x3F40_8094));

    readonly record struct ScheduledEvent(ulong At, long Order, Action Action);

    readonly PriorityQueue<ScheduledEvent, (ulong, long)> scheduled = new();
    long scheduledOrder;

    /// <summary>
    /// Runs <paramref name="action"/> when the chip's time reaches <paramref name="atCycle"/> (reference ticks), at the end
    /// of the turn in which it does (within 64 CPU cycles). Events at the same time run in the order scheduled.
    /// </summary>
    public void ScheduleAt(ulong atCycle, Action action)
    {
        var e = new ScheduledEvent(atCycle, ++scheduledOrder, action);
        scheduled.Enqueue(e, (atCycle, e.Order));
    }

    /// <summary>Runs <paramref name="action"/> <paramref name="seconds"/> from now (see <see cref="ScheduleAt"/>).
    /// </summary>
    public void ScheduleIn(double seconds, Action action) =>
        ScheduleAt(Cycles + (ulong)Math.Round(seconds * Esp32S2Peripherals.ReferenceHz), action);

    /// <summary>Runs for at least <paramref name="cycles"/> reference ticks.</summary>
    public void Run(ulong cycles)
    {
        ulong stop = Cycles + cycles;
        while (Cycles < stop) RunRound();
    }

    /// <summary>Runs for at least <paramref name="seconds"/> of emulated time.</summary>
    public void RunSeconds(double seconds) => Run((ulong)(seconds * Esp32S2Peripherals.ReferenceHz));
}
