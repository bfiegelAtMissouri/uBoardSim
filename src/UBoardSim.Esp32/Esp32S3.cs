// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp32s3/src/soc.rs, esp-soc/src/machine.rs), Copyright (c) 2026 Joakim Eriksson, Alice, and
// Mattia Fiumara, MIT License.

using System.Text;
using UBoardSim.Esp32.Peripherals;
using UBoardSim.Debug;
using UBoardSim.Xtensa;

namespace UBoardSim.Esp32;

/// <summary>
/// An ESP32-S3: two Xtensa LX7 cores on one <see cref="Esp32S3Bus"/>, booting from the mask ROM's reset vector the way
/// the chip does (ROM, then the second-stage bootloader from flash, then the application). The cores run in turns of 64
/// instructions, one instruction per cycle at 240 MHz; while both wait in WAITI, time skips ahead to the next device
/// deadline (at most 512 cycles at a time). Core 1 runs when SYSTEM_CORE_1_CONTROL_0 releases it.
/// </summary>
public sealed class Esp32S3 : IXtensaDebugTarget
{
    public const int Quantum = 64;
    /// <summary>The most cycles the peripherals wait for theirs while the cores run and none of them has anything due.
    /// </summary>
    public const int PeripheralChunk = 512;

    /// <summary>The most cycles an idle chip skips at once; a design lowers it to end its turns on time.</summary>
    public ulong IdleChunk { get; set; } = 4096;

    /// <summary>The cycles in which nothing outside the chip needs its state, so that a core can run through several turns of
    /// <see cref="Quantum"/> at once while the other one waits. A design sets it; the results are the same.</summary>
    public ulong BusyChunk { get; set; } = Quantum;

    /// <summary>The cycles after the peripherals' last tick at which one of them has something due, at most
    /// <paramref name="most"/>, or <see cref="BusyChunk"/> while every deadline is known to stand.</summary>
    ulong PeripheralsDue(ulong most)
    {
        if (Bus.QuietCycles is ulong quiet) return Math.Min(quiet, Math.Max(most, BusyChunk));
        ulong due = Bus.Peripherals.CyclesUntilDeadline() ?? ulong.MaxValue;
        if (!Bus.InterruptsDirty && Bus.Peripherals.KeepsDeadlines) Bus.QuietCycles = due;
        return Math.Min(due, most);
    }

    public const uint BootloaderOffset = 0x0;
    public const uint PartitionTableOffset = 0x8000;
    public const uint ApplicationOffset = 0x10000;

    public Esp32S3Bus Bus { get; }
    public XtensaCpu[] Cores { get; }

    /// <summary>CPU cycles since power-on.</summary>
    public ulong Cycles
    {
        get => cyclesBefore + Bus.LongTurnCycles;
        private set => cyclesBefore = value;
    }

    ulong cyclesBefore;

    /// <summary>Everything UART0 has sent, as text.</summary>
    public StringBuilder Console { get; } = new();

    /// <summary>Everything the USB Serial/JTAG port has sent to the host, as text.</summary>
    public StringBuilder UsbConsole { get; } = new();

    /// <summary>Symbols of the mask ROM, from its ELF file.</summary>
    public Dictionary<string, uint> RomSymbols { get; } = [];

    public Esp32S3(int flashSize = 8 << 20, int psramSize = 2 << 20, byte[]? mac = null)
    {
        Bus = new Esp32S3Bus(flashSize, psramSize, mac ?? [0x7C, 0xDF, 0xA1, 0x00, 0x00, 0x01]);
        Cores =
        [
            new XtensaCpu(Bus) { ProcessorId = 0xCDCD, HasPie = true, Timing = Bus.Timing },
            new XtensaCpu(Bus) { ProcessorId = 0xABAB, HasPie = true, Timing = Bus.Timing },
        ];
        Execution = new CoreExecutionControl(2, address => XtensaDebugSupport.IsBreakInstruction(address, DebugRead));
        foreach (var core in Cores) core.Reset();
        Bus.CodeMapChanged += () =>
        {
            foreach (var core in Cores) core.InvalidateCode();
        };
        Bus.Timing.Changed += () =>
        {
            foreach (var core in Cores) core.ForgetLines();
        };
        ConnectConsoles();
        ConnectDedicatedGpio();
        Bus.Peripherals.Rtc.IsTouched = touched.Contains;
    }

    readonly HashSet<int> touched = [];

    /// <summary>The GPIOs that have a touch pad: GPIO1 to GPIO14.</summary>
    public static bool IsTouchPad(int gpio) => gpio is >= 1 and <= 14;

    /// <summary>Touches (true) or lets go of a pin used as a touch pad. A finger stays through a reset.</summary>
    public void SetTouch(int gpio, bool touching)
    {
        if (touching) touched.Add(gpio);
        else touched.Remove(gpio);
    }

    /// <summary>Called with each byte UART0 sends.</summary>
    public event Action<byte>? ConsoleWritten;

    /// <summary>Called with each packet the USB Serial/JTAG port sends to the host.</summary>
    public event Action<byte[]>? UsbConsoleWritten;

    // The matrix's signals of each core's GPIO_OUT and GPIO_IN ports (soc/gpio_sig_map.h: PRO_ALONEGPIO and CORE1_GPIO).
    static readonly uint[][] DedicatedGpioSignals = [[221, 222, 223, 224, 225, 226, 227, 228], [129, 130, 131, 252, 253, 254, 255, 54]];

    /// <summary>Puts each core's GPIO ports on the GPIO matrix. They work whether SYSTEM_CPU_PERI_CLK_EN's and
    /// CPU_PERI_RST_EN's DEDICATED_GPIO bits are set or not, as a Feather's do (tools/measurements/s3_pad_logic).</summary>
    void ConnectDedicatedGpio()
    {
        var gpio = Bus.Peripherals.Gpio;
        for (int n = 0; Cores.Length > n; ++n)
        {
            var core = Cores[n];
            uint[] signals = DedicatedGpioSignals[n];
            for (int bit = 0; signals.Length > bit; ++bit)
            {
                uint mask = 1u << bit;
                gpio.ConnectSignal(signals[bit], () => 0 != (core.ReadUser(XtensaCpu.GPIO_OUT) & mask));
            }
            core.GpioIn = () =>
            {
                uint levels = 0;
                for (int bit = 0; signals.Length > bit; ++bit)
                    if (gpio.MatrixSignal((int)signals[bit])) levels |= 1u << bit;
                return levels;
            };
            core.GpioOutChanged = changed =>
            {
                ++Bus.PadChanges;
                Bus.Attention.Wanted = true;
                for (int bit = 0; signals.Length > bit; ++bit)
                    if (0 != (changed & 1u << bit) && gpio.Watched(signals[bit])) gpio.Report(signals[bit], 0);
            };
        }
    }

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
    /// reset button gives power-on): the cores and peripherals reset and the ROM boots again from flash. Memory and
    /// time are kept, but for the internal SRAM's contents at a power-on and in deep sleep. A software or watchdog reset the
    /// program requests runs through here at the end of the round. A CPU reset, which ESP-IDF's esp_restart ends with after
    /// resetting the peripherals it uses, leaves the peripherals as they are, so that pins keep their levels, as a Feather's do
    /// (tools/measurements/s3_sleep).
    /// </summary>
    public void Reset(uint cause = RtcControl.ResetPowerOn)
    {
        if (RtcControl.IsCpuReset(cause))
        {
            SaveProgramCounter();
            Bus.ResetCores(cause);
        }
        else Bus.Reset(cause);
        Bus.Peripherals.Rtc.ReleaseStalls();
        Array.Clear(ahead);
        foreach (var core in Cores)
        {
            core.Reset();
            core.InvalidateCode();
        }
        ConnectConsoles();
        ConnectDedicatedGpio();
        Bus.Peripherals.Rtc.IsTouched = touched.Contains;
        ++Resets;
        Rebooted?.Invoke();
    }

    // Assist Debug keeps where core 0 was at the reset, once the program (ESP-IDF's bootloader) has it record, and the ROM prints it.
    void SaveProgramCounter()
    {
        const uint Enable = 0x600C_E048, Recording = 0x600C_E04C, RecordedPc = 0x600C_E05C;
        if (0 != (Bus.Peripherals.Read32(Enable) & Bus.Peripherals.Read32(Recording) & 1)) Bus.Peripherals.Write32(RecordedPc, Cores[0].Pc);
    }

    /// <summary>Loads the mask ROM from Espressif's ROM ELF file (esp32s3_rev0_rom.elf from espressif/esp-rom-elfs):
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
        var (core0, core1) = Bus.Peripherals.CpuLines();
        Cores[0].SetInterruptLines(core0);
        Cores[1].SetInterruptLines(core1);
    }

    ulong coreRemainder;

    /// <summary>The cycles the cores count in <paramref name="cycles"/> cycles of the 240 MHz reference, at the CPU clock the
    /// program selected.</summary>
    ulong CoreCycles(ulong cycles)
    {
        ulong hz = Bus.Peripherals.System.CpuHz;
        if (Esp32S3Peripherals.CpuHz == hz) return cycles;
        ulong total = cycles * hz + coreRemainder;
        coreRemainder = total % Esp32S3Peripherals.CpuHz;
        return total / Esp32S3Peripherals.CpuHz;
    }

    // The cycles by which each core's last instruction passed the end of its turn, which its next turn is shorter by.
    readonly int[] ahead = new int[2];

    enum CoreState { Running, Held, Reset }

    CoreState StateOf(int core)
    {
        bool stalled = Bus.Peripherals.Rtc.Stalled(core);
        if (0 == core) return stalled ? CoreState.Held : CoreState.Running;
        var (clock, reset, stall) = Bus.Peripherals.System.Core1Control;
        if (reset) return CoreState.Reset;
        return clock && !stall && !stalled ? CoreState.Running : CoreState.Held;
    }

    /// <summary>Runs one turn of each core, or one idle skip, and returns the cycles that passed.</summary>
    public ulong RunRound()
    {
        ulong began = Cycles;
        bool debugging = Execution.Attached;
        if (debugging || Cores[0].Bus is XtensaWatchingBus) XtensaDebugSupport.UpdateWatching(Cores, Execution);
        bool halted = Execution.Halted;
        // A core the program stalls stops the system timer's units; one a debugger halts does not (tools/measurements/halted_chips).
        uint haltedCores = (Bus.Peripherals.Rtc.Stalled(0) ? 1u : 0) | (Bus.Peripherals.Rtc.Stalled(1) ? 2u : 0);
        if (haltedCores != Bus.Peripherals.Systimer.HaltedCores)
        {
            Bus.Peripherals.Systimer.HaltedCores = haltedCores;
            Bus.InterruptsDirty = true; // the system timer's deadlines moved
        }
        var core1State = StateOf(1);
        if (CoreState.Reset == core1State) Cores[1].Reset();
        if (Bus.InterruptsDirty) UpdateInterruptLines();
        bool core1Running = CoreState.Running == core1State;
        bool core0Running = CoreState.Running == StateOf(0);
        bool idle = halted || Bus.Peripherals.Rtc.Sleeping || ((!core0Running || (Cores[0].Waiting && !Cores[0].InterruptPending))
            && (!core1Running || (Cores[1].Waiting && !Cores[1].InterruptPending)));
        ulong cycles;
        if (idle)
        {
            ulong due = PeripheralsDue(ulong.MaxValue);
            ulong chunk = Math.Clamp(due > Bus.PendingCycles ? due - Bus.PendingCycles : 0, 1, IdleChunk);
            if (0 < scheduled.Count && scheduled.Peek().At > Cycles) chunk = Math.Min(chunk, scheduled.Peek().At - Cycles);
            cycles = chunk;
            // A sleeping chip's cores, and halted cores, do not count cycles.
            if (!Bus.Peripherals.Rtc.Sleeping && !halted)
            {
                uint counted = (uint)CoreCycles(chunk);
                if (0 < counted)
                    foreach (var core in Cores) core.AdvanceWhileWaiting(counted);
            }
        }
        else
        {
            if (!debugging && LongTurn(core0Running, core1Running) is int quanta and > 1) RunLongTurn(quanta);
            else
            {
                int turn = (int)CoreCycles(Quantum);
                for (int c = 0; 2 > c && !Execution.Halted; ++c)
                    if (0 == c ? core0Running : core1Running) RunTurn(c, turn);
            }
            cycles = Quantum;
        }
        Cycles += cycles;
        Bus.AddCycles(cycles);
        if (Bus.PendingCycles >= PeripheralsDue(PeripheralChunk)) Bus.FlushTicks();
        while (0 < scheduled.Count && scheduled.Peek().At <= Cycles)
        {
            Bus.FlushTicks(); // the peripherals see a change from outside at their present time
            scheduled.Dequeue().Action();
            Bus.InterruptsDirty = true;
        }
        if (Bus.Peripherals.Rtc.ResetRequest is uint cause) Reset(cause);
        return Cycles - began;
    }

    /// <summary>The number of quanta that the only core awake can run before the peripherals, a scheduled event, the other core's
    /// timers, or the outside have anything to do; 1 when both are awake.</summary>
    int LongTurn(bool core0Running, bool core1Running)
    {
        if (2 * Quantum > BusyChunk || Esp32S3Peripherals.CpuHz != Bus.Peripherals.System.CpuHz) return 1;
        bool awake0 = core0Running && !(Cores[0].Waiting && !Cores[0].InterruptPending);
        bool awake1 = core1Running && !(Cores[1].Waiting && !Cores[1].InterruptPending);
        if (awake0 == awake1) return 1;
        ulong most = BusyChunk, due = PeripheralsDue(PeripheralChunk);
        most = Math.Min(most, due > Bus.PendingCycles ? due - Bus.PendingCycles : 0);
        if (0 < scheduled.Count) most = Math.Min(most, scheduled.Peek().At > Cycles ? scheduled.Peek().At - Cycles : 0);
        int quanta = (int)((most + Quantum - 1) / Quantum), other = awake0 ? 1 : 0;
        if (awake0 ? core1Running : core0Running) quanta = (int)Math.Min((uint)quanta, (Cores[other].CyclesUntilTimer - 1) / Quantum);
        return quanta;
    }

    /// <summary>Runs a core for a turn of <paramref name="turn"/> cycles, less the cycles by which its last turn went past its end.</summary>
    void RunTurn(int c, int turn)
    {
        var core = Cores[c];
        int i = ahead[c];
        while (turn > i)
        {
            if (Bus.InterruptsDirty) UpdateInterruptLines();
            Bus.Attention.Wanted = false;
            if (core.Waiting)
            {
                int skipped = core.SkipWait(turn - i);
                if (0 < skipped)
                {
                    i += skipped;
                    continue;
                }
            }
            if (!Execution.Attached)
            {
                Bus.RunningCore = c;
                i += core.Run(turn - i, Bus.Attention);
                continue;
            }
            if (Execution.HaltBefore(c, core.Pc)) break;
            long before = core.Cycles;
            Bus.RunningCore = c;
            core.Step();
            Bus.RunningCore = null;
            i += (int)(core.Cycles - before);
            Execution.AfterStep(c);
            if (Execution.Halted) break;
        }
        Bus.RunningCore = null;
        ahead[c] = Math.Max(0, i - turn);
    }

    /// <summary>Runs the only core awake for up to <paramref name="quanta"/> quanta, as many turns would. A register access, or the
    /// core going to sleep, ends it with the quantum in which that instruction began. The last quantum is left to count.</summary>
    void RunLongTurn(int quanta)
    {
        int awake = CoreState.Running != StateOf(0) || (Cores[0].Waiting && !Cores[0].InterruptPending) ? 1 : 0, other = 1 - awake;
        bool otherRunning = CoreState.Running == StateOf(other);
        var core = Cores[awake];
        int turn = quanta * Quantum, i = ahead[awake];
        long start = core.Cycles - i;
        Bus.BeginLongTurn(core, start);
        while (turn > i)
        {
            if (Bus.InterruptsDirty) UpdateInterruptLines();
            Bus.Attention.Wanted = false;
            if (core.Waiting)
            {
                int skipped = core.SkipWait(turn - i);
                if (0 < skipped)
                {
                    i += skipped;
                    continue;
                }
            }
            Bus.RunningCore = awake;
            i += core.Run(turn - i, Bus.Attention);
            if (Bus.Attention.Wanted || core.Waiting) turn = Math.Min(turn, ((int)(core.LastStart - start) / Quantum + 1) * Quantum);
        }
        Bus.RunningCore = null;
        ahead[awake] = i - turn;
        int passed = turn - Quantum;
        Bus.EndLongTurn((ulong)passed);
        cyclesBefore += (ulong)passed;
        if (!otherRunning) return;

        // The other core slept through all of the turn, or, when it is the one that runs second, all but the last quantum, in
        // which what the first did can wake it.
        int slept = 0 == awake ? passed : turn, counted = Math.Max(0, slept - ahead[other]);
        ahead[other] = Math.Max(0, ahead[other] - slept);
        if (0 < counted) Cores[other].CountPastWait(counted);
        if (0 == awake) RunTurn(1, Quantum);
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
        XtensaDebugSupport.DisableWatchdogs(Bus, (0x6001_F064, 0x6001_F048), (0x6002_0064, 0x6002_0048), (0x6000_80B0, 0x6000_8098));

    readonly record struct ScheduledEvent(ulong At, long Order, Action Action);

    readonly PriorityQueue<ScheduledEvent, (ulong, long)> scheduled = new();
    long scheduledOrder;

    /// <summary>
    /// Runs <paramref name="action"/> when the chip's time reaches <paramref name="atCycle"/> (CPU cycles), at the end
    /// of the turn in which it does (within 64 cycles): the way a part outside the chip changes a pin's level at a
    /// set time, such as a sensor answering on a data line. Events at the same time run in the order scheduled.
    /// </summary>
    public void ScheduleAt(ulong atCycle, Action action)
    {
        var e = new ScheduledEvent(atCycle, ++scheduledOrder, action);
        scheduled.Enqueue(e, (atCycle, e.Order));
    }

    /// <summary>Runs <paramref name="action"/> <paramref name="seconds"/> from now (see <see cref="ScheduleAt"/>).
    /// </summary>
    public void ScheduleIn(double seconds, Action action) =>
        ScheduleAt(Cycles + (ulong)Math.Round(seconds * Esp32S3Peripherals.CpuHz), action);

    /// <summary>Runs for at least <paramref name="cycles"/> CPU cycles.</summary>
    public void Run(ulong cycles)
    {
        ulong stop = Cycles + cycles;
        while (Cycles < stop) RunRound();
        Bus.FlushTicks();
    }

    /// <summary>Runs for at least <paramref name="seconds"/> of emulated time.</summary>
    public void RunSeconds(double seconds) => Run((ulong)(seconds * Esp32S3Peripherals.CpuHz));
}
