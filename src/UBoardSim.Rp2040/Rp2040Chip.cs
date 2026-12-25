// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, sections 2.8 (boot sequence) and 2.3.2 (interrupts).

using System.Text;
using UBoardSim.Arm;
using UBoardSim.Rp2040.Peripherals;
using Timer = UBoardSim.Rp2040.Peripherals.Timer;
using UBoardSim.Debug;

namespace UBoardSim.Rp2040;

/// <summary>
/// An RP2040: two Cortex-M0+ cores on an <see cref="Rp2040Bus"/>, booting from the boot ROM the way the chip does
/// (core 0 reads the second-stage bootloader from flash through the SSI and runs it; core 1 waits in the ROM for core
/// 0 to start it through the FIFO). The core that is behind runs next, in rounds of 64 cycles of clk_sys, whose frequency follows the clock
/// registers, and the peripherals then run through the same cycles. While a PIO state machine runs, the peripherals run
/// ahead to each core write that the PIO can see (to a PIO block, SIO's GPIO outputs, IO_BANK0, or PADS_BANK0), so
/// that the PIO sees it in the cycle it takes effect. Time is kept in picoseconds; the timer counts the watchdog's ticks of clk_ref. While both cores sleep,
/// time skips to the next timer alarm (at most 1 ms at a time).
/// </summary>
public sealed class Rp2040Chip : IArmDebugTarget
{
    public const int Quantum = 64;
    const ulong PicosecondsPerSecond = 1_000_000_000_000;
    const ulong IdleLimitPicoseconds = 1_000_000_000;
    /// <summary>The longest skip while a peripheral is busy, so its interrupts wake the cores promptly.</summary>
    const ulong ActiveIdleLimitPicoseconds = 10_000_000;

    public const uint FlashBase = 0x1000_0000;
    public const uint Uf2FamilyRp2040 = 0xE48B_FF56;

    // NVIC interrupt numbers.
    public const int IrqTimer0 = 0, IrqPwmWrap = 4, IrqUsbctrl = 5, IrqPio0 = 7, IrqPio1 = 9, IrqDma0 = 11, IrqIoBank0 = 13,
        IrqSioProc0 = 15, IrqSpi0 = 18, IrqSpi1 = 19, IrqUart0 = 20, IrqUart1 = 21, IrqAdcFifo = 22, IrqI2c0 = 23,
        IrqI2c1 = 24, IrqRtc = 25;

    /// <summary>RESETS's RTC bit.</summary>
    const int ResetRtc = 15;
    const int ResetTimer = 21;
    const int ResetUart0 = 22;
    const int DreqXipStream = 37;

    public Rp2040Bus Bus { get; private set; } = null!;
    public CortexM0Plus[] Cores { get; private set; } = null!;
    public QspiFlash Flash { get; }
    public Gpio Gpio { get; private set; } = null!;
    public Xosc Xosc { get; private set; } = null!;
    public Rosc Rosc { get; private set; } = null!;
    public VoltageRegulator Regulator { get; private set; } = null!;
    public Pll PllSys { get; private set; } = null!;
    public Pll PllUsb { get; private set; } = null!;
    public Clocks Clocks { get; private set; } = null!;
    public Resets Resets { get; private set; } = null!;
    public Watchdog Watchdog { get; }
    public Timer Timer { get; private set; } = null!;
    public Rtc Rtc { get; private set; } = null!;
    public Uart[] Uart { get; private set; } = null!;
    public Ssi Ssi { get; private set; } = null!;
    public IoQspi IoQspi { get; private set; } = null!;

    /// <summary>PWM, ADC, SPI, I2C, DMA, and PIO.</summary>
    public PeripheralSet Peripherals { get; private set; } = null!;

    /// <summary>The devices and voltages connected to the peripherals, which last through resets.</summary>
    public PeripheralConnections Connections { get; } = new(4);
    readonly byte[] rom = new byte[Rp2040Bus.RomSize];
    byte[]? sram;

    /// <summary>Cycles of clk_sys since power-on.</summary>
    public ulong SystemCycles { get; private set; }

    /// <summary>Time since power-on, in picoseconds.</summary>
    public ulong TimePicoseconds { get; private set; }

    UInt128 cpuRemainder, referenceRemainder, systemRemainder = PicosecondsPerSecond / 2, rtcRemainder;
    /// <summary>Cycles each core ran past the end of the last round (its last instruction's extra cycles), which its
    /// next round starts with, so the cores' cycles and the chip's time stay equal.</summary>
    readonly int[] overrunCycles = new int[2];

    /// <summary>Everything UART0 has sent, as text.</summary>
    public StringBuilder Console { get; } = new();

    /// <summary>Called with each byte UART0 sends.</summary>
    public event Action<byte>? ConsoleWritten;

    /// <summary>The number of chip resets since the chip was made.</summary>
    public int ResetCount { get; private set; }

    public Rp2040Chip(int flashSize = 2 << 20)
    {
        Flash = new QspiFlash(flashSize) { TimePicoseconds = () => this.TimePicoseconds };
        Execution = new CoreExecutionControl(2, IsBreakInstruction);
        Watchdog = new Watchdog();
        Watchdog.ResetRequested = _ => resetRequested = true;
        Build();
    }

    /// <summary>The frequency of the crystal between XIN and XOUT, from the next reset; 0 for none.</summary>
    public ulong CrystalHertz { get; set; } = Xosc.CrystalHz;

    bool resetRequested;

    /// <summary>The cores whose SYSRESETREQ is pending (bit n for core n): each restarts alone, and the rest of the
    /// chip keeps its state.</summary>
    uint coreResetRequests;

    /// <summary>Core 1 held in reset by PSM FRCE_OFF.PROC1: it runs nothing, and starts again from the boot ROM when
    /// released.</summary>
    bool core1Held;

    void Build()
    {
        Gpio = new Gpio();
        Ssi = new Ssi(Flash);
        IoQspi = new IoQspi(Ssi);
        var sio = new Sio(Gpio, IoQspi);
        syscfg = new RegisterMemory((0x8, 0x1000_0000), (0x14, 0x66));
        sio.InputSyncBypass = () => syscfg.Read(0x0C);
        Bus = new Rp2040Bus(Flash, Ssi, sio);
        rom.CopyTo(Bus.Rom, 0);
        sram?.CopyTo(Bus.Sram, 0);
        Xosc = new Xosc(CrystalHertz);
        Rosc = new Rosc();
        Regulator = new VoltageRegulator();
        PllSys = new Pll();
        PllUsb = new Pll();
        Clocks = new Clocks(Xosc, Rosc, PllSys, PllUsb);
        Resets = new Resets();
        Timer = new Timer();
        Uart = [new Uart(0, Gpio, false, Connections), new Uart(1, Gpio, false, Connections)];
        Uart[0].Transmit = b =>
        {
            Console.Append((char)b);
            ConsoleWritten?.Invoke(b);
        };
        // SYSINFO: CHIP_ID of a B2 (a Pico measured read 0x10002927, a B1), PLATFORM ASIC, and GITREF_RP2040 as
        // measured on that Pico.
        Bus.Map(0x4000_0000, new RegisterMemory((0x0, 0x2000_2927), (0x4, 2), (0x40, 0xE0C9_12E8)));
        Bus.Map(0x4000_4000, syscfg);                                                           // SYSCFG
        Bus.RegisterAccess = SynchronizeRegisters;
        Bus.Map(0x4000_8000, Clocks);
        Bus.Map(0x4000_C000, Resets);
        core1Held = false;
        Bus.Map(0x4001_0000, new Psm { Core1Held = HoldCore1 });
        Bus.Map(0x4001_4000, new IoBank0(Gpio));
        Bus.Map(0x4001_8000, IoQspi);
        Bus.Map(0x4001_C000, new PadsBank0(Gpio));
        Bus.Map(0x4002_0000, new RegisterMemory((0x0, 0), (0x4, 0x56), (0x8, 0x52), (0xC, 0x52), (0x10, 0x52), (0x14, 0x52), (0x18, 0x5A)));
        Bus.Map(0x4002_4000, Xosc);
        Bus.Map(0x4002_8000, PllSys);
        Bus.Map(0x4002_C000, PllUsb);
        Bus.Map(0x4003_0000, Bus.Control);
        Bus.Map(0x4003_4000, Uart[0]);
        Bus.Map(0x4003_8000, Uart[1]);
        Peripherals?.Detach();
        Peripherals = new PeripheralSet(false, Gpio, new CoreBus(Bus, 0) { Clocks = Clocks, Cycle = () => Peripherals.Dma.AccessCycle ?? SystemCycles },
            Uart, Connections, Bus.UsbRam, Bus.Arbiter) { CoreCycle = () => stepping ? instructionStart : SystemCycles };
        Gpio.FunctionOutput = Peripherals.FunctionOutput;
        Rtc = new Rtc();
        Resets.BlocksReset = blocks =>
        {
            for (int i = 0; 2 > i; ++i)
                if (0 != (blocks & (1u << (ResetUart0 + i)))) Uart[i].Reset();
            Peripherals.Rebuild(blocks);
            if (0 != (blocks & (1u << ResetRtc))) Rtc.Reset();
            if (0 != (blocks & (1u << ResetTimer))) Timer.Reset();
        };
        Bus.Map(0x4003_C000, Peripherals.SpiSlot(0));
        Bus.Map(0x4004_0000, Peripherals.SpiSlot(1));
        Bus.Map(0x4004_4000, Peripherals.I2cSlot(0));
        Bus.Map(0x4004_8000, Peripherals.I2cSlot(1));
        Bus.Map(0x4004_C000, Peripherals.AdcSlot);
        Bus.Map(0x4005_0000, Peripherals.PwmSlot);
        Bus.Map(0x4005_4000, Timer);
        Bus.Map(0x4005_8000, Watchdog);
        Bus.Map(0x4005_C000, Rtc);
        Bus.Map(0x4006_0000, Rosc);
        Bus.Map(0x4006_4000, Regulator);
        Bus.Map(0x4006_C000, new RegisterMemory((0x0, 5)));                                     // TBMAN: ASIC
        Bus.Map(0x5000_0000, Peripherals.DmaSlot);
        Bus.Map(0x5011_0000, Peripherals.UsbSlot);
        Bus.Map(0x5020_0000, Peripherals.PioSlot(0));
        Bus.Map(0x5030_0000, Peripherals.PioSlot(1));
        Bus.XipCache.Cycle = () => Peripherals.AccessCycle;
        Bus.Map(0x5040_0000, Bus.XipCache.Aux);
        Peripherals.ChipDreqLevel = dreq => DreqXipStream == dreq && Bus.XipCache.StreamDreqReady;
        Bus.Map(0x1800_0000, Ssi);
        var cores = new CortexM0Plus[2];
        for (int c = 0; 2 > c; ++c)
        {
            // SYST_CALIB as measured on a Pico: TENMS 9999 (10 ms of the 1 MHz reference), NOREF and SKEW clear.
            // SIO is on each core's single-cycle I/O port at 0xD0000000.
            coreBuses[c] = new CoreBus(Bus, c) { Watcher = Execution, IsCore = true, Clocks = Clocks };
            cores[c] = new CortexM0Plus(coreBuses[c])
            {
                SysTickCalibration = 0x270F, IoPortMask = 0xF000_0000, IoPortBase = 0xD000_0000,
            };
            int requester = c;
            cores[c].SystemResetRequested = () => coreResetRequests |= 1u << requester;
        }
        cores[0].SentEvent = () => cores[1].SignalEvent();
        cores[1].SentEvent = () => cores[0].SignalEvent();
        Cores = cores;
        sio.CoreCycles = core => Cores[core].Cycles;
        Gpio.Update();
    }

    /// <summary>Loads the 16 KB boot ROM image and resets the chip.</summary>
    public void LoadRom(byte[] image)
    {
        Array.Clear(rom);
        image.AsSpan(0, Math.Min(image.Length, rom.Length)).CopyTo(rom);
        Reset();
    }

    /// <summary>Writes <paramref name="data"/> into the flash at <paramref name="offset"/>.</summary>
    public void LoadFlash(uint offset, byte[] data)
    {
        if (Flash.Data.Length < offset + data.Length) throw new ArgumentException("The image does not fit in the flash");
        data.CopyTo(Flash.Data, offset);
    }

    /// <summary>Writes the RP2040 blocks of a UF2 file into the flash. Returns the number of blocks written.</summary>
    public int LoadUf2(byte[] file)
    {
        int written = 0;
        for (int block = 0; file.Length >= block + 512; block += 512)
        {
            uint Word(int at) => BitConverter.ToUInt32(file, block + at);
            if (0x0A32_4655 != Word(0) || 0x9E5D_5157 != Word(4) || 0x0AB1_6F30 != Word(508)) continue;
            uint flags = Word(8), target = Word(12), size = Word(16);
            // Not-main-flash blocks, and blocks for another family (flag 0x2000 carries the family ID).
            if (0 != (flags & 1) || (0 != (flags & 0x2000) && Uf2FamilyRp2040 != Word(28))) continue;
            if (FlashBase > target || 476 < size) continue;
            LoadFlash(target - FlashBase, file.AsSpan(block + 32, (int)size).ToArray());
            ++written;
        }
        return written;
    }

    /// <summary>Resets the chip: the cores and peripherals start again from the boot ROM; SRAM, the flash, and the
    /// watchdog's scratch registers keep their contents, and time goes on.</summary>
    public void Reset()
    {
        Array.Clear(overrunCycles);
        sram = Bus?.Sram;
        Watchdog.ChipReset();
        Build();
        foreach (var core in Cores) core.Reset();
        ++ResetCount;
    }

    void HandleResetRequests()
    {
        if (resetRequested)
        {
            resetRequested = false;
            coreResetRequests = 0;
            Reset();
        }
        else if (0 != coreResetRequests)
        {
            uint cores = coreResetRequests;
            coreResetRequests = 0;
            RestartCores(cores);
        }
    }

    /// <summary>
    /// SYSRESETREQ: the cores in <paramref name="cores"/> (bit n for core n) restart from the boot ROM, as at power-on,
    /// with their NVIC settings cleared, and every other block (the other core, SRAM, SIO, the peripherals, the clocks,
    /// the PLLs, RESETS, SYSCFG, the watchdog, and CHIP_RESET) keeps its state. A Pico kept core 1 counting in SRAM
    /// through core 0's SYSRESETREQ and kept the marked registers of every block (tools/measurements/rp_reset); the
    /// timer it found reset was reset by the boot ROM through RESETS.
    /// </summary>
    public void RestartCores(uint cores = 3)
    {
        for (int c = 0; 2 > c; ++c)
        {
            if (0 == (cores & (1u << c))) continue;
            overrunCycles[c] = 0;
            Cores[c].Reset();
        }
        ++ResetCount;
    }

    void HoldCore1(bool held)
    {
        if (core1Held && !held)
        {
            overrunCycles[1] = 0;
            Cores[1].Reset();
        }
        core1Held = held;
    }

    /// <summary>The interrupt lines both cores see.</summary>
    public uint SharedInterruptLines()
    {
        uint lines = Timer.InterruptLines;
        if (Uart[0].Interrupt) lines |= 1u << IrqUart0;
        if (Uart[1].Interrupt) lines |= 1u << IrqUart1;
        var p = Peripherals;
        if (p.Pwm.Interrupt(0)) lines |= 1u << IrqPwmWrap;
        for (int i = 0; 2 > i; ++i)
        {
            if (p.Pio[0].Interrupt(i)) lines |= 1u << (IrqPio0 + i);
            if (p.Pio[1].Interrupt(i)) lines |= 1u << (IrqPio1 + i);
            if (p.Dma.Interrupt(i)) lines |= 1u << (IrqDma0 + i);
        }
        if (p.Spi[0].Interrupt) lines |= 1u << IrqSpi0;
        if (p.Spi[1].Interrupt) lines |= 1u << IrqSpi1;
        if (p.Adc.Interrupt) lines |= 1u << IrqAdcFifo;
        if (p.I2c[0].Interrupt) lines |= 1u << IrqI2c0;
        if (p.I2c[1].Interrupt) lines |= 1u << IrqI2c1;
        if (p.Usb.Interrupt) lines |= 1u << IrqUsbctrl;
        if (Rtc.Interrupt) lines |= 1u << IrqRtc;
        return lines;
    }

    /// <summary>SYSCFG, whose PROCn_NMI_MASK (offsets 0 and 4) select the lines that assert each core's NMI.</summary>
    RegisterMemory syscfg = null!;
    readonly bool[] nonMaskableAsserted = new bool[2];

    /// <summary>The cycles from the end of the store that moves a pin until the core takes the pin's interrupt: the input's
    /// synchronizer, and one in which the entry to the handler already overlaps the running instruction (measured on both chips,
    /// tools/measurements/rp_core).</summary>
    const int PinInterruptDelay = 3;

    /// <summary>The end of the last instruction either core ran.</summary>
    ulong lastInstructionEnd;

    /// <summary>For each core, whether its pin interrupt's line was high, and the cycle from which it takes the line.</summary>
    readonly bool[] pinLineHigh = new bool[2];
    readonly ulong[] pinLineTaken = new ulong[2];

    /// <summary>Whether core <paramref name="core"/> has the pins' interrupt line (<paramref name="line"/>) high now. A core that is awake sees it
    /// rise <see cref="PinInterruptDelay"/> cycles late.</summary>
    bool PinLine(int core, int line, bool high, bool asleep)
    {
        if (!high) return pinLineHigh[line] = false;
        if (!pinLineHigh[line])
        {
            pinLineHigh[line] = true;
            pinLineTaken[line] = asleep ? 0 : Math.Max(lastInstructionEnd, SystemCycles) + PinInterruptDelay;
        }
        if (0 == pinLineTaken[line]) return true;
        if (!asleep && SystemCycles + (ulong)overrunCycles[core] < pinLineTaken[line])
        {
            Bus.InterruptsDirty = true;
            return false;
        }
        pinLineTaken[line] = 0;
        if (!asleep) Cores[core].LineRose();
        return true;
    }

    void UpdateInterruptLines()
    {
        Bus.InterruptsDirty = false;
        uint shared = SharedInterruptLines();
        for (int c = 0; 2 > c; ++c)
        {
            uint lines = shared;
            if (PinLine(c, c, Gpio.Interrupt(c), Cores[c].Sleeping)) lines |= 1u << IrqIoBank0;
            if (Bus.Sio.Interrupt(c)) lines |= 1u << (IrqSioProc0 + c);
            Cores[c].SetInterruptLines(lines);
            bool nonMaskable = 0 != (lines & syscfg[(uint)c * 4]);
            if (nonMaskable && !nonMaskableAsserted[c]) Cores[c].RaiseNmi();
            nonMaskableAsserted[c] = nonMaskable;
        }
    }

    bool fifoEventsConnected;

    /// <summary>A core is running an instruction that started in cycle <see cref="instructionStart"/>.</summary>
    bool stepping;
    ulong instructionStart;
    int runningCore;

    readonly CoreBus[] coreBuses = new CoreBus[2];

    /// <summary>The cycles from the start of an instruction that wakes the other core until that core goes on.</summary>
    const int EventCycles = 5;

    /// <summary>Has the GPIOs date what a core's access to SIO or a peripheral register changes, or GPIO_IN's read,
    /// with the cycle the access takes effect in. For a write that the PIO blocks can see (to a PIO block, to SIO's
    /// GPIO output registers, or to IO_BANK0 or PADS_BANK0) while a state machine runs, or that can start one, it
    /// first runs the peripherals up to that cycle. A load or store of SIO takes one cycle (the core's IOPORT): a read
    /// samples in that cycle, and a write takes effect in the next. A store to another register takes 2 cycles, or 5 on
    /// the APB, and takes effect after them.</summary>
    void SynchronizeRegisters(uint address, bool write)
    {
        if (!stepping) return;
        if (Peripherals.Dma.AccessCycle is ulong dmaCycle)
        {
            if (Gpio.CycleCount < dmaCycle) Gpio.CycleCount = dmaCycle;
            return;
        }
        bool sio = 0xD000_0000 == (address & 0xF000_0000);
        bool slowWrite = write && 0x4 == address >> 28;
        ulong start = instructionStart + (Bus.CoresCompete ? (ulong)coreBuses[runningCore].StalledCycles : 0);
        ulong cycle = start + (sio ? write ? 1UL : 0UL : slowWrite ? 5UL : 2UL);
        bool pio = 0x5020_0000 == (address & 0xFFE0_0000);
        bool pins = sio ? 0x10 <= (address & 0xFFF) && 0x4C >= (address & 0xFFF)
            : 0x4001_4000 == (address & 0xFFFF_C000) || 0x4001_C000 == (address & 0xFFFF_C000);
        bool run = write && pio;
        if (write && pins)
            foreach (var block in Peripherals.Pio)
                if (block.Active) run = true;
        if (run)
        {
            // The DMA's accesses while the peripherals run are not the core's.
            stepping = false;
            Peripherals.RunTo(SystemCycles, cycle, Clocks.SysHz, Clocks.PeriHz, Clocks.AdcHz, Resets.InReset);
            stepping = true;
        }
        if (Gpio.CycleCount < cycle) Gpio.CycleCount = cycle;
    }

    bool AllAsleep
    {
        get
        {
            for (int c = 0; 2 > c; ++c)
                if (!(1 == c && core1Held) && (!Cores[c].Sleeping || Cores[c].InterruptPending)) return false;
            return true;
        }
    }

    /// <summary>The picoseconds for which every core sleeps on, unless a pin's level wakes one; 0 while a core is awake or a
    /// peripheral works.</summary>
    public ulong SleepPicoseconds
    {
        get
        {
            if (Execution.Halted || !AllAsleep || Peripherals.Active) return 0;
            UpdateInterruptLines();
            if (!AllAsleep) return 0;
            return Math.Min(ChipDeadlinePicoseconds() ?? IdleLimitPicoseconds, IdleLimitPicoseconds);
        }
    }

    /// <summary>Runs each core for one turn (or, with both asleep, skips ahead) and advances time. Returns the
    /// picoseconds that passed.</summary>
    public ulong RunRound()
    {
        if (Execution.Halted) return RunHalted();
        if (!fifoEventsConnected || Bus.Sio.FifoWritten is null)
        {
            Bus.Sio.FifoWritten = core => Cores[core].SignalEvent();
            fifoEventsConnected = true;
        }
        ulong sysHz = Math.Max(1, Clocks.SysHz);
        UpdateInterruptLines();
        bool allAsleep = AllAsleep;
        ulong elapsed;
        if (allAsleep)
        {
            ulong limit = Peripherals.Active ? ActiveIdleLimitPicoseconds : IdleLimitPicoseconds;
            elapsed = limit;
            if (TimerDeadlinePicoseconds() is ulong deadline) elapsed = Math.Clamp(deadline, 1, limit);
            ulong cycles = (ulong)((UInt128)elapsed * sysHz / PicosecondsPerSecond);
            foreach (var core in Cores) core.SkipSleep((int)Math.Min(int.MaxValue, Math.Max(1, cycles)));
        }
        else
        {
            bool debugging = Execution.Attached;
            if (core1Held) RunAlone(debugging);
            else RunTogether(debugging);
            UInt128 total = (UInt128)Quantum * PicosecondsPerSecond + cpuRemainder;
            elapsed = (ulong)(total / sysHz);
            cpuRemainder = total % sysHz;
        }
        Advance(elapsed, allAsleep ? 0 : (ulong)Quantum);
        HandleResetRequests();
        return elapsed;
    }

    /// <summary>Core 0's turn while PSM holds core 1 in reset.</summary>
    void RunAlone(bool debugging)
    {
        var core = Cores[0];
        ref int used = ref overrunCycles[0];
        while (Quantum > used)
        {
            if (Bus.InterruptsDirty) UpdateInterruptLines();
            int skipped = core.SkipSleep(Quantum - used);
            if (0 < skipped)
            {
                used += skipped;
                continue;
            }
            if (debugging && Execution.HaltBefore(0, core.Pc)) break;
            instructionStart = SystemCycles + (ulong)used;
            stepping = true;
            used += core.Step();
            stepping = false;
            lastInstructionEnd = SystemCycles + (ulong)used;
            if (!debugging) continue;
            Execution.AfterStep(0);
            if (Execution.Halted) break;
        }
        used = Math.Max(0, used - Quantum);
    }

    /// <summary>Both cores' turn: always the one that is behind runs its next instruction, so that their accesses meet on the bus
    /// (<see cref="CoreContest"/>) and see each other's writes at the right time. A sleeping core stays behind until the other
    /// has passed it, and wakes at the cycle of what wakes it.</summary>
    void RunTogether(bool debugging)
    {
        var used = overrunCycles;
        CortexM0Plus core0 = Cores[0], core1 = Cores[1];
        bool sleeps0 = core0.Asleep, sleeps1 = core1.Asleep;
        Bus.CoresCompete = !sleeps0 && !sleeps1;
        int eventCycle = 0;
        for (;;)
        {
            if (Bus.InterruptsDirty) UpdateInterruptLines();
            if (sleeps0 != core0.Asleep) sleeps0 = Changed(0);
            if (sleeps1 != core1.Asleep) sleeps1 = Changed(1);
            int c = used[1] < used[0] ? 1 : 0;
            if (Quantum <= used[c]) break;
            if (0 == c ? sleeps0 : sleeps1)
            {
                // The core that is awake goes on past the sleeping one, up to the end of the turn.
                int other = 1 - c;
                if ((0 == c ? sleeps1 : sleeps0) || Quantum <= used[other])
                {
                    used[c] += Cores[c].SkipSleep(Quantum - used[c]);
                    eventCycle = used[c];
                    continue;
                }
                // It need not catch up before its SysTick could wake it.
                if (Cores[c].CyclesToSysTick <= used[other] - used[c])
                {
                    used[c] += Cores[c].SkipSleep(used[other] - used[c]);
                    eventCycle = used[c];
                    continue;
                }
                c = other;
            }
            var core = 0 == c ? core0 : core1;
            var bus = coreBuses[c];
            if (Bus.CoresCompete && Bus.Contest.Owing && bus.TakeOwedCycles() is > 0 and int owed)
            {
                used[c] += core.Stall(owed);
                continue;
            }
            if (debugging && Execution.HaltBefore(c, core.Pc)) break;
            // While the other core sleeps on to the end of the turn, nothing else is to be looked at between instructions.
            var otherCore = 0 == c ? core1 : core0;
            bool undisturbed = !debugging && sleeps0 != sleeps1 && otherCore.CyclesToSysTick > Quantum - used[1 - c];
            runningCore = c;
            do
            {
                eventCycle = used[c];
                instructionStart = SystemCycles + (ulong)used[c];
                bus.InstructionCycle = instructionStart;
                stepping = true;
                used[c] += core.Step();
                stepping = false;
                lastInstructionEnd = SystemCycles + (ulong)used[c];
            }
            while (undisturbed && Quantum > used[c] && !Bus.InterruptsDirty && !core.Sleeping && otherCore.Asleep);
            if (!debugging) continue;
            Execution.AfterStep(c);
            if (Execution.Halted) break;
        }
        Bus.CoresCompete = false;
        for (int c = 0; 2 > c; ++c) used[c] = Math.Max(0, used[c] - Quantum);

        // Returns whether the core sleeps now; one that woke did so a little after what woke it.
        bool Changed(int c)
        {
            bool asleep = Cores[c].Asleep;
            Bus.CoresCompete = !asleep && !Cores[1 - c].Asleep;
            if (asleep) return true;
            int wake = eventCycle + EventCycles;
            if (wake > used[c]) used[c] += Cores[c].Stall(wake - used[c]);
            return false;
        }
    }

    /// <summary>A round with the cores halted by a debugger: the cores run nothing, while time, the peripherals, and
    /// the clocks go on, up to the timer's next alarm (unless the timer pauses for debug) or the idle limit.</summary>
    ulong RunHalted()
    {
        ulong limit = Peripherals.Active ? ActiveIdleLimitPicoseconds : IdleLimitPicoseconds;
        ulong elapsed = limit;
        if (TimerDeadlinePicoseconds() is ulong deadline) elapsed = Math.Clamp(deadline, 1, limit);
        Advance(elapsed);
        HandleResetRequests();
        return elapsed;
    }

    /// <summary>The time, in picoseconds since power-on, by which a round in which every core sleeps must end, for
    /// something outside the chip that acts then (a part of the circuit the board is wired into); null for none.
    /// </summary>
    public ulong? OutsideDeadlinePicoseconds { get; set; }

    ulong? TimerDeadlinePicoseconds()
    {
        ulong? chip = ChipDeadlinePicoseconds();
        if (OutsideDeadlinePicoseconds is not ulong outside) return chip;
        ulong after = outside > TimePicoseconds ? outside - TimePicoseconds : 1;
        return chip is ulong c ? Math.Min(c, after) : after;
    }

    /// <summary>Picoseconds until the timer's next alarm or, with RTC_IRQ enabled, the RTC's next second, or null.
    /// </summary>
    ulong? ChipDeadlinePicoseconds()
    {
        ulong? timer = TimerAlarmPicoseconds();
        ulong rtcHz = Clocks.RtcHz;
        if (!Rtc.InterruptEnabled || Rtc.CyclesToNextSecond is not ulong rtcCycles || 0 == rtcHz) return timer;
        UInt128 rtc = (UInt128)rtcCycles * PicosecondsPerSecond / rtcHz + 1;
        ulong rtcPicoseconds = rtc > ulong.MaxValue ? ulong.MaxValue : (ulong)rtc;
        return timer is ulong t ? Math.Min(t, rtcPicoseconds) : rtcPicoseconds;
    }

    ulong? TimerAlarmPicoseconds()
    {
        if (Execution.Halted && Timer.PausesForDebug) return null;
        ulong? ticks = Timer.TicksToNextAlarm;
        // SysTick on its reference clock counts the same ticks while the cores sleep.
        foreach (var core in Cores)
            if (core.SysTickReferenceTicksToInterrupt is ulong sysTickTicks && (ticks is not ulong alarm || sysTickTicks < alarm))
                ticks = sysTickTicks;
        if (ticks is not ulong next || Watchdog.ReferenceCyclesToNextTick is not ulong first) return null;
        ulong refHz = Clocks.RefHz;
        if (0 == refHz) return null;
        ulong cycles = first + (next - 1) * (Watchdog.Read(0x2C) & 0x1FF);
        UInt128 picoseconds = (UInt128)cycles * PicosecondsPerSecond / refHz + 1;
        return picoseconds > ulong.MaxValue ? ulong.MaxValue : (ulong)picoseconds;
    }

    /// <summary>Advances the chip but for its cores. <paramref name="coreCycles"/>: the cycles of clk_sys a turn of the cores took, or
    /// 0 to count them from the time; rounding must not move the peripherals a cycle against the cores.</summary>
    void Advance(ulong picoseconds, ulong coreCycles = 0)
    {
        TimePicoseconds += picoseconds;
        UInt128 total = (UInt128)picoseconds * Clocks.RefHz + referenceRemainder;
        ulong referenceCycles = (ulong)(total / PicosecondsPerSecond);
        referenceRemainder = total % PicosecondsPerSecond;
        bool debugHalted = Execution.Halted;
        ulong ticks = Watchdog.CountReference(referenceCycles, debugHalted);
        if (0 == (Resets.InReset & (1u << 21)) && !(debugHalted && Timer.PausesForDebug)) Timer.Count(ticks);
        // SysTick's reference clock is the watchdog's tick (1 us at the usual setup); it stops while the cores are halted.
        if (0 != ticks && !debugHalted)
            foreach (var core in Cores) core.CountSysTickReference((uint)Math.Min(uint.MaxValue, ticks));
        UInt128 rtcTotal = (UInt128)picoseconds * Clocks.RtcHz + rtcRemainder;
        rtcRemainder = rtcTotal % PicosecondsPerSecond;
        if (0 == (Resets.InReset & (1u << ResetRtc))) Rtc.Count((ulong)(rtcTotal / PicosecondsPerSecond));
        ulong sysHz = Clocks.SysHz;
        UInt128 systemTotal = (UInt128)picoseconds * sysHz + systemRemainder;
        ulong systemCycles = coreCycles;
        if (0 == coreCycles)
        {
            systemCycles = (ulong)(systemTotal / PicosecondsPerSecond);
            systemRemainder = systemTotal % PicosecondsPerSecond;
        }
        Peripherals.Tick(systemCycles, sysHz, Clocks.PeriHz, Clocks.AdcHz, Resets.InReset, SystemCycles);
        SystemCycles += systemCycles;
    }

    /// <summary>Runs for at least <paramref name="seconds"/> of emulated time.</summary>
    public void RunSeconds(double seconds)
    {
        ulong stop = TimePicoseconds + (ulong)(seconds * PicosecondsPerSecond);
        while (TimePicoseconds < stop) RunRound();
    }

    /// <summary>A debugger's control of the cores: breakpoints, watchpoints, steps, and halts. While the cores are
    /// halted, <see cref="RunRound"/> runs neither core, and time, the clocks, and the peripherals go on; the timer and
    /// the watchdog's countdown pause as their debug-pause bits say. A halt ends the round it happens in, which still
    /// counts as a whole turn of 64 cycles.</summary>
    public CoreExecutionControl Execution { get; }

    /// <summary>True when the instruction at <paramref name="address"/> is BKPT (1011 1110 xxxx xxxx).</summary>
    bool IsBreakInstruction(uint address)
    {
        try
        {
            return 0xBE00 == (Bus.Read16(0, address) & 0xFF00);
        }
        catch (ArmBusException)
        {
            return false;
        }
    }

    uint IArmDebugTarget.GetRegister(int core, int index) => Cores[core].GetRegister(index);

    void IArmDebugTarget.SetRegister(int core, int index, uint value) => Cores[core].SetRegister(index, value);

    uint IArmDebugTarget.GetXpsr(int core) => Cores[core].Xpsr;

    void IArmDebugTarget.SetXpsrFlags(int core, uint value) => Cores[core].SetXpsrFlags(value);

    byte? IArmDebugTarget.DebugRead(uint address)
    {
        try
        {
            return Bus.Read8(0, address);
        }
        catch (ArmBusException)
        {
            return null;
        }
    }

    bool IArmDebugTarget.DebugWrite(uint address, byte value)
    {
        uint offset = address - FlashBase;
        if ((uint)Flash.Data.Length > offset)
        {
            Flash.Data[offset] = value;
            return true;
        }
        try
        {
            Bus.Write8(0, address, value);
            return true;
        }
        catch (ArmBusException)
        {
            return false;
        }
    }

    void IArmDebugTarget.DebugReset() => Reset();
}
