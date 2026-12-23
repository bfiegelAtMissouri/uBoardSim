// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp32/src/soc.rs, esp-soc/src/machine.rs), Copyright (c) 2026 Joakim Eriksson, Alice, and
// Mattia Fiumara, MIT License.

using System.Text;
using UBoardSim.Debug;
using UBoardSim.Xtensa;

namespace UBoardSim.Esp32.Classic;

/// <summary>
/// The classic ESP32 (ESP32-D0WD-V3, revision 3): two Xtensa LX6 cores on the <see cref="Esp32Bus"/>, booting from
/// Espressif's mask ROM (esp32_rev300_rom.elf) into the second-stage bootloader at flash offset 0x1000 and the
/// application, as the chip does. The cores take turns of 64 instructions, one instruction per cycle of the CPU clock
/// the program selects (see <see cref="Esp32Peripherals"/>); while both wait in WAITI, time skips ahead to the next
/// device deadline. The APP CPU runs once DPORT releases it.
/// </summary>
public sealed class Esp32 : IXtensaDebugTarget
{
    public const int Quantum = 64;
    public const int IdleChunk = 512;
    public const uint BootloaderOffset = 0x1000;
    public const uint PartitionTableOffset = 0x8000;

    public Esp32Bus Bus { get; }
    public XtensaCpu[] Cores { get; }

    /// <summary>Time since power-on, in ticks of the 240 MHz reference clock.</summary>
    public ulong Cycles { get; private set; }

    ulong referenceRemainder;

    /// <summary>The reference ticks <paramref name="cpuCycles"/> CPU cycles take at the current CPU clock.</summary>
    ulong ToReference(ulong cpuCycles)
    {
        ulong cpuMHz = Bus.Peripherals.CpuHz / 1_000_000;
        ulong total = cpuCycles * (Esp32Peripherals.ReferenceHz / 1_000_000) + referenceRemainder;
        referenceRemainder = total % cpuMHz;
        return total / cpuMHz;
    }

    /// <summary>Everything UART0 has sent, as text.</summary>
    public StringBuilder Console { get; } = new();

    /// <summary>Called with each byte UART0 sends.</summary>
    public event Action<byte>? ConsoleWritten;

    /// <summary>Raised after a reset of the chip or of the PRO CPU, when the program starts again. After a chip reset the
    /// peripherals are new objects: a board connects to them again.</summary>
    public event Action? Rebooted;

    public int Resets { get; private set; }

    public Dictionary<string, uint> RomSymbols { get; } = [];

    public Esp32(int flashSize = 4 << 20, byte[]? mac = null)
    {
        Bus = new Esp32Bus(flashSize, mac ?? [0x24, 0x0A, 0xC4, 0x00, 0x00, 0x01]);
        Cores = [new XtensaCpu(Bus) { ProcessorId = 0xCDCD, Lx6 = true }, new XtensaCpu(Bus.AppCpu) { ProcessorId = 0xABAB, Lx6 = true }];
        Execution = new CoreExecutionControl(2, address => XtensaDebugSupport.IsBreakInstruction(address, DebugRead));
        foreach (var core in Cores) core.Reset();
        Bus.CodeMapChanged += () =>
        {
            foreach (var core in Cores) core.InvalidateCode();
        };
        ConnectConsoles();
        ConnectAnalogInputs();
    }

    readonly Dictionary<int, double> pinVolts = [];

    /// <summary>Puts <paramref name="volts"/> on GPIO <paramref name="gpio"/> for the ADCs to convert.</summary>
    public void SetVoltage(int gpio, double volts) => pinVolts[gpio] = volts;

    readonly HashSet<int> touched = [];

    /// <summary>A finger is on (or off) the touch pad on GPIO <paramref name="gpio"/>: the pad's count falls from
    /// about 71 to about 10 in Arduino's default window (<see cref="ClassicRtc.TouchHz"/>).</summary>
    public void SetTouched(int gpio, bool isTouched)
    {
        if (isTouched) touched.Add(gpio);
        else touched.Remove(gpio);
    }

    void ConnectAnalogInputs()
    {
        Bus.Peripherals.Rtc.PinVolts = gpio => pinVolts.TryGetValue(gpio, out double volts) ? volts : 0;
        Bus.Peripherals.Rtc.TouchHz = gpio =>
            touched.Contains(gpio) ? ClassicRtc.TouchedTouchHz : ClassicRtc.UntouchedTouchHz;
    }

    void ConnectConsoles()
    {
        Bus.Peripherals.Uart[0].Transmit = b =>
        {
            Console.Append((char)b);
            ConsoleWritten?.Invoke(b);
        };
    }

    /// <summary>Resets the chip with reset cause <paramref name="cause"/> (1 power-on, as a board's reset button
    /// gives): the cores and peripherals reset and the ROM boots again from flash. A power-on loses the memories' contents;
    /// time goes on.</summary>
    public void Reset(uint cause = 1)
    {
        Bus.Reset(cause);
        foreach (var core in Cores)
        {
            core.Reset();
            core.InvalidateCode();
        }
        ConnectConsoles();
        ConnectAnalogInputs();
        ++Resets;
        Rebooted?.Invoke();
    }

    /// <summary>A CPU reset (TRM section 7.1.1): <paramref name="index"/>'s core alone starts again at the ROM's reset
    /// vector, with its cause; the other core runs on, and the peripherals stay as they are.</summary>
    void ResetCore(int index, uint cause)
    {
        Bus.Peripherals.Rtc.SetCoreResetCause(index, cause);
        Cores[index].Reset();
        Cores[index].InvalidateCode();
        Bus.InterruptsDirty = true;
        if (0 != index) return;
        ++Resets;
        Rebooted?.Invoke();
    }

    /// <summary>Loads the mask ROM from Espressif's ROM ELF file (esp32_rev300_rom.elf from espressif/esp-rom-elfs):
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
        // The ELF file's RAM contents are in no silicon: the reset handler makes them.
        Bus.LoseSram();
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
        Cores[0].SetInterruptLines(Bus.Peripherals.CpuLines(0));
        Cores[1].SetInterruptLines(Bus.Peripherals.CpuLines(1));
    }

    const uint ResetByProCpu = 14;

    /// <summary>Runs one turn of each core, or one idle skip, and returns the cycles that passed.</summary>
    public ulong RunRound()
    {
        bool debugging = Execution.Attached;
        if (debugging || Cores[0].Bus is XtensaWatchingBus) XtensaDebugSupport.UpdateWatching(Cores, Execution);
        bool halted = Execution.Halted;
        var dport = Bus.Peripherals.Dport;
        var rtc = Bus.Peripherals.Rtc;
        if (dport.TakeAppCpuReset()) ResetCore(1, ResetByProCpu);
        var (clock, reset, stall) = dport.AppCpuControl;
        bool proRunning = !rtc.Stalled(0), appRunning = !reset && clock && !stall && !rtc.Stalled(1);
        if (Bus.InterruptsDirty) UpdateInterruptLines();
        bool sleeping = rtc.Sleeping;
        bool idle = halted || sleeping || ((!proRunning || (Cores[0].Waiting && !Cores[0].InterruptPending))
            && (!appRunning || (Cores[1].Waiting && !Cores[1].InterruptPending)));
        ulong cycles;
        if (idle)
        {
            // A sleeping chip skips up to a millisecond at a time.
            ulong longest = sleeping ? Esp32Peripherals.ReferenceHz / 1000 : IdleChunk;
            ulong chunk = longest;
            if (Bus.Peripherals.CyclesUntilDeadline() is ulong deadline) chunk = Math.Clamp(deadline, 1, longest);
            if (0 < scheduled.Count && scheduled.Peek().At > Cycles) chunk = Math.Min(chunk, scheduled.Peek().At - Cycles);
            cycles = chunk;
            ulong cpuCycles = Math.Max(1, chunk * (Bus.Peripherals.CpuHz / 1_000_000) / (Esp32Peripherals.ReferenceHz / 1_000_000));
            // Halted cores do not count cycles, nor do sleeping ones, whose clock stops.
            if (!halted && !sleeping)
                foreach (var core in Cores) core.AdvanceWhileWaiting((uint)cpuCycles);
        }
        else
        {
            for (int c = 0; 2 > c && !Execution.Halted; ++c)
            {
                if (!(0 == c ? proRunning : appRunning)) continue;
                var core = Cores[c];
                for (int i = 0; Quantum > i;)
                {
                    if (Bus.InterruptsDirty) UpdateInterruptLines();
                    if (core.Waiting)
                    {
                        int skipped = core.SkipWait(Quantum - i);
                        if (0 < skipped)
                        {
                            i += skipped;
                            continue;
                        }
                    }
                    if (debugging && Execution.HaltBefore(c, core.Pc)) break;
                    core.Step();
                    ++i;
                    if (!debugging) continue;
                    Execution.AfterStep(c);
                    if (Execution.Halted) break;
                }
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
        if (Bus.Peripherals.ResetRequest is uint cause) Reset(cause);
        for (int c = 0; 2 > c; ++c)
            if (Bus.Peripherals.Rtc.TakeCoreReset(c) is uint coreCause) ResetCore(c, coreCause);
        return cycles;
    }

    /// <summary>A debugger's control of the cores: breakpoints, watchpoints, steps, and halts. While the cores are
    /// halted, <see cref="RunRound"/> runs neither core and their cycle counters stand still, while time and the
    /// peripherals go on. A halt ends the turn it happens in, which still counts as a whole turn.</summary>
    public CoreExecutionControl Execution { get; }

    IReadOnlyList<XtensaCpu> IXtensaDebugTarget.DebugCores => Cores;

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
        XtensaDebugSupport.DisableWatchdogs(Bus, (0x3FF5_F064, 0x3FF5_F048), (0x3FF6_0064, 0x3FF6_0048), (0x3FF4_80A4, 0x3FF4_808C));

    readonly record struct ScheduledEvent(ulong At, long Order, Action Action);

    readonly PriorityQueue<ScheduledEvent, (ulong, long)> scheduled = new();
    long scheduledOrder;

    /// <summary>Runs <paramref name="action"/> when the chip's time reaches <paramref name="atCycle"/> (reference ticks), at
    /// the end of the turn in which it does.</summary>
    public void ScheduleAt(ulong atCycle, Action action)
    {
        var e = new ScheduledEvent(atCycle, ++scheduledOrder, action);
        scheduled.Enqueue(e, (atCycle, e.Order));
    }

    /// <summary>Runs for at least <paramref name="cycles"/> CPU cycles.</summary>
    public void Run(ulong cycles)
    {
        ulong stop = Cycles + cycles;
        while (Cycles < stop) RunRound();
    }

    /// <summary>Runs for at least <paramref name="seconds"/> of emulated time.</summary>
    public void RunSeconds(double seconds) => Run((ulong)(seconds * Esp32Peripherals.ReferenceHz));
}
