// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, sections 5.2 (boot sequence), 3.2 (interrupts), 3.4 (RISC-V event signals), 3.9 (switching
// between Arm and RISC-V), and 10.2 (IDAU).

using System.Text;
using UBoardSim.Arm;
using IRpDevice = UBoardSim.Rp2040.Peripherals.IRpDevice;
using QspiFlash = UBoardSim.Rp2040.Peripherals.QspiFlash;
using Uart = UBoardSim.Rp2040.Peripherals.Uart;
using UBoardSim.Rp2040.Peripherals;
using UBoardSim.Rp2350.Peripherals;
using Gpio = UBoardSim.Rp2350.Peripherals.Gpio;
using Clocks = UBoardSim.Rp2350.Peripherals.Clocks;
using Resets = UBoardSim.Rp2350.Peripherals.Resets;
using Psm = UBoardSim.Rp2350.Peripherals.Psm;
using Xosc = UBoardSim.Rp2350.Peripherals.Xosc;
using Rosc = UBoardSim.Rp2350.Peripherals.Rosc;
using Pll = UBoardSim.Rp2350.Peripherals.Pll;
using Watchdog = UBoardSim.Rp2350.Peripherals.Watchdog;
using Sio = UBoardSim.Rp2350.Peripherals.Sio;
using Timer = UBoardSim.Rp2350.Peripherals.Timer;
using UBoardSim.Debug;
using UBoardSim.RiscV;

namespace UBoardSim.Rp2350;

/// <summary>
/// An RP2350: two core sockets on an <see cref="Rp2350Bus"/>, each with a Cortex-M33 or a Hazard3 as OTP's ARCHSEL selects
/// when the cores come out of reset, booting from the boot ROM the way the
/// chip does (core 0 runs the boot path, which finds the IMAGE_DEF in flash and enters the program; core 1 waits in
/// the ROM for core 0 to start it through the FIFO). Each core has the GPIO, double-precision, and redundancy
/// coprocessors on the Arm side; the boot ROM changes to the RISC-V cores by itself when the flash holds a RISC-V program.
/// The core that is behind runs next, in rounds of 64 cycles of clk_sys, whose frequency follows the clock registers. Time is
/// kept in picoseconds; the tick generators divide clk_ref into the timers', the watchdog's, and SysTick's ticks.
/// While both cores sleep, time skips to the next timer alarm (at most 1 ms at a time).
/// </summary>
public sealed class Rp2350Chip : IArmDebugTarget, IRiscVDebugTarget
{
    public const int Quantum = 64;
    const ulong PicosecondsPerSecond = 1_000_000_000_000;
    const ulong IdleLimitPicoseconds = 1_000_000_000;
    /// <summary>The longest skip while a peripheral is busy, so its interrupts wake the cores promptly.</summary>
    const ulong ActiveIdleLimitPicoseconds = 10_000_000;

    public const uint FlashBase = 0x1000_0000;
    public const uint Uf2FamilyRp2350ArmSecure = 0xE48B_FF59, Uf2FamilyRp2350RiscV = 0xE48B_FF5A,
        Uf2FamilyAbsolute = 0xE48B_FF57,
        Uf2FamilyData = 0xE48B_FF58;

    // NVIC interrupt numbers.
    /// <summary>The DREQs of SHA-256, HSTX, and the XIP stream (pico-sdk's DREQ_SHA256, DREQ_HSTX, and
    /// DREQ_XIP_STREAM).</summary>
    const int DreqSha256 = 54, DreqHstx = 52, DreqXipStream = 49;

    public const int IrqTimer0 = 0, IrqTimer1 = 4, IrqPwmWrap0 = 8, IrqDma0 = 10, IrqUsbctrl = 14, IrqPowmanTimer = 45, IrqOtp = 38, IrqPio0 = 15,
        IrqIoBank0 = 21, IrqIoBank0NonSecure = 22, IrqIoQspi = 23, IrqIoQspiNonSecure = 24, IrqSioFifo = 25, IrqSioBell = 26, IrqSioFifoNonSecure = 27, IrqSioBellNonSecure = 28,
        IrqSioMtimecmp = 29, IrqSpi0 = 31, IrqSpi1 = 32,
        IrqUart0 = 33, IrqUart1 = 34, IrqAdcFifo = 35, IrqI2c0 = 36, IrqI2c1 = 37;

    /// <summary>The system-level interrupts, on both the NVIC and the Hazard3's controller.</summary>
    const int InterruptCount = 52;

    // RESETS bits.
    const int ResetTimer0 = 23, ResetTimer1 = 24, ResetUart0 = 26;

    public Rp2350Bus Bus { get; private set; } = null!;

    /// <summary>The sockets' Cortex-M33s, whether or not they are selected (<see cref="IsRiscV"/>).</summary>
    public CortexM33[] Cores { get; private set; } = null!;

    /// <summary>The sockets' Hazard3s, whether or not they are selected (<see cref="IsRiscV"/>).</summary>
    public RiscVCpu[] RiscVCores { get; private set; } = null!;

    /// <summary>The interrupt controllers, memory protection, and other CSRs of <see cref="RiscVCores"/>.</summary>
    public Hazard3Csrs[] RiscVCsrs { get; private set; } = null!;

    /// <summary>Whether core <paramref name="core"/> runs as a Hazard3 rather than a Cortex-M33.</summary>
    public bool IsRiscV(int core) => riscV[core];

    readonly bool[] riscV = new bool[2];
    public QspiFlash Flash { get; }
    public Otp Otp { get; } = new();
    public Gpio Gpio { get; private set; } = null!;
    public QspiPins QspiPins { get; } = new();
    public QspiBank QspiBank { get; private set; } = null!;
    public Xosc Xosc { get; private set; } = null!;
    public Rosc Rosc { get; private set; } = null!;
    public Pll PllSys { get; private set; } = null!;
    public Pll PllUsb { get; private set; } = null!;
    public Clocks Clocks { get; private set; } = null!;
    public Resets Resets { get; private set; } = null!;
    public Ticks Ticks { get; private set; } = null!;
    public Powman Powman { get; } = new();
    public Hstx Hstx { get; } = new();
    public Xip Xip { get; private set; } = null!;
    public Watchdog Watchdog { get; } = new();
    public GlitchDetector GlitchDetector { get; }
    public Timer[] Timers { get; private set; } = null!;
    public Uart[] Uart { get; private set; } = null!;
    public Qmi Qmi { get; private set; } = null!;
    public RedundancyCoprocessor[] Redundancy { get; private set; } = null!;

    /// <summary>PWM, ADC, SPI, I2C, DMA, and PIO.</summary>
    public PeripheralSet Peripherals { get; private set; } = null!;

    /// <summary>The devices and voltages connected to the peripherals, which last through resets.</summary>
    public PeripheralConnections Connections { get; }
    readonly byte[] rom = new byte[Rp2350Bus.RomSize];
    readonly bool qfn60;
    byte[]? sram;

    /// <summary>Cycles of clk_sys since power-on.</summary>
    public ulong SystemCycles { get; private set; }

    /// <summary>Time since power-on, in picoseconds.</summary>
    public ulong TimePicoseconds { get; private set; }

    UInt128 cpuRemainder, referenceRemainder, systemRemainder = PicosecondsPerSecond / 2;
    /// <summary>Cycles each core ran past the end of the last round (its last instruction's extra cycles), which its
    /// next round starts with, so the cores' cycles and the chip's time stay equal.</summary>
    readonly int[] overrunCycles = new int[2];

    /// <summary>The cycles into the present turn at which the running core's instruction starts.</summary>
    int turnCycles;

    /// <summary>Everything UART0 has sent, as text.</summary>
    public StringBuilder Console { get; } = new();

    /// <summary>Called with each byte UART0 sends.</summary>
    public event Action<byte>? ConsoleWritten;

    /// <summary>The number of chip resets since the chip was made.</summary>
    public int ResetCount { get; private set; }

    /// <summary>The crystal between XIN and XOUT, in hertz, or 0 for none. Takes effect at the next reset.</summary>
    public ulong CrystalHertz { get; set; } = Xosc.CrystalHz;

    bool resetRequested;
    uint resetReason = 1u << 16;
    const uint WatchdogReset = 1u << 28, GlitchDetectorReset = 1u << 26;
    const uint TrngResetBit = 1u << 25, Sha256ResetBit = 1u << 17, HstxResetBit = 1u << 3,
        IoQspiResetBit = 1u << 7, PadsQspiResetBit = 1u << 10;
    bool systemResetRequested;

    /// <param name="flashSize">The flash size: 4 MB, as the Raspberry Pi Pico 2 carries.</param>
    /// <param name="qfn60">The package: the QFN60 RP2350A (30 GPIOs) or the QFN80 RP2350B (48).</param>
    public Rp2350Chip(int flashSize = 4 << 20, bool qfn60 = true)
    {
        // A sector erase and a page program fitted to a Pico 2 W, whose pico-sdk flash_range_erase of one sector took
        // 1535 us and flash_range_program of one page 650 us, less the simulator's 279 us and 324 us in the boot ROM.
        Flash = new QspiFlash(flashSize)
        {
            TimePicoseconds = () => this.TimePicoseconds,
            SectorErasePicoseconds = 1_256_000_000,
            PageProgramPicoseconds = 326_000_000,
        };
        Execution = new CoreExecutionControl(2, IsBreakInstruction);
        this.qfn60 = qfn60;
        Connections = new PeripheralConnections(qfn60 ? 4 : 8);
        Watchdog.ResetRequested = _ =>
        {
            resetReason = WatchdogReset;
            resetRequested = true;
        };
        GlitchDetector = new GlitchDetector
        {
            EnabledByOtp = () => Otp.ArmsGlitchDetector,
            ResetRequested = () =>
            {
                resetReason = GlitchDetectorReset;
                resetRequested = true;
            },
        };
        Build();
    }

    /// <summary>
    /// The IDAU's map (datasheet section 10.2.2): the boot ROM and the peripherals are exempt; the ROM's last 512 bytes are
    /// Secure and Non-secure callable, as region 2; the ROM repeats every 32 KB up to 0x0FFFFFFF; and everything else is
    /// Non-secure, so that the SAU alone attributes it.
    /// </summary>
    static IdauAttribution Idau(uint address)
    {
        const uint gateways = 0x7E00;
        if (0x1000_0000 > address)
            return gateways <= (address & (Rp2350Bus.RomSize - 1)) ? new IdauAttribution(false, false, true, 2, true)
                : new IdauAttribution(true, false, false, 0, false);
        return new IdauAttribution((address >> 28) is 0x4 or 0x5 or 0xD, true, false, 0, false);
    }

    /// <summary>The IDAU's map for instruction fetches, which has the ROM's USB boot and RISC-V part Non-secure.</summary>
    static IdauAttribution InstructionIdau(uint address)
    {
        const uint nonSecureCode = 0x4300, gateways = 0x7E00;
        return 0x1000_0000 > address && (address & (Rp2350Bus.RomSize - 1)) is >= nonSecureCode and < gateways
            ? new IdauAttribution(false, true, false, 0, false) : Idau(address);
    }

    void Build()
    {
        Gpio = new Gpio(qfn60 ? 30 : 48);
        QspiBank = new QspiBank(Gpio, QspiPins);
        var sio = new Sio(Gpio, QspiBank);
        Qmi = new Qmi(Flash);
        Xip = new Xip(Qmi) { Cycle = () => SystemCycles + (ulong)turnCycles };
        Bus = new Rp2350Bus(Xip, Otp, sio);
        sio.NonSecureGpios = () => Bus.AccessControl.NonSecureGpios;
        Bus.AccessControl.Changed += () =>
        {
            Gpio.ApplySecurity(Bus.AccessControl.NonSecureGpios, Bus.AccessControl.NonSecureMayUse);
            QspiBank.ApplySecurity(Bus.AccessControl.NonSecureGpios, Bus.AccessControl.NonSecureMayUse);
        };
        Bus.AccessControl.Changed += ApplyPermissions;
        rom.CopyTo(Bus.Rom, 0);
        sram?.CopyTo(Bus.Sram, 0);
        Xosc = new Xosc(CrystalHertz);
        Rosc = new Rosc();
        PllSys = new Pll();
        PllUsb = new Pll();
        Clocks = new Clocks(Xosc, Rosc, PllSys, PllUsb);
        Resets = new Resets { NonSecureBlocks = () => Bus.AccessControl.NonSecureResets };
        Ticks = new Ticks();
        Timers = [new Timer(), new Timer()];
        Uart = [new Uart(0, Gpio, true, Connections), new Uart(1, Gpio, true, Connections)];
        Uart[0].Transmit = b =>
        {
            Console.Append((char)b);
            ConsoleWritten?.Invoke(b);
        };
        Bus.Map(0x4000_0000, new Sysinfo(qfn60));
        var syscfg = new RegisterBlock(RegisterTables.Syscfg);
        Bus.Map(0x4000_8000, syscfg);
        const uint inputBypass = 0x4, inputBypassHigh = 0x8;
        Gpio.SynchronizerBypass = () => syscfg.Read(inputBypass) | (ulong)syscfg.Read(inputBypassHigh) << 32;
        Bus.RegisterAccess = SynchronizeRegisters;
        Bus.Map(0x4001_0000, Clocks);
        core1Held = false;
        Bus.Map(0x4001_8000, new Psm { Core1Held = HoldCore1 });
        Bus.Map(0x4002_0000, Resets);
        Bus.Map(0x4002_8000, Gpio.IoBank0);
        Bus.Map(0x4003_0000, QspiBank);
        Bus.Map(0x4003_8000, Gpio.PadsBank0);
        Bus.Map(0x4004_0000, QspiBank.Pads);
        Bus.Map(0x4004_8000, Xosc);
        Bus.Map(0x4005_0000, PllSys);
        Bus.Map(0x4005_8000, PllUsb);
        Bus.Map(0x4006_8000, Bus.Control);
        Bus.Map(0x4007_0000, Uart[0]);
        Bus.Map(0x4007_8000, Uart[1]);
        Peripherals?.Detach();
        Peripherals = new PeripheralSet(true, Gpio,
            new CoreBus(Bus, 0, true) { Clocks = Clocks, Cycle = () => Peripherals.Dma.AccessCycle ?? SystemCycles },
            Uart, Connections, Bus.UsbRam, Bus.Arbiter, qfn60 ? 26 : 40) { CoreCycle = () => SystemCycles + (ulong)turnCycles };
        var hstxPins = new HstxPins(Hstx, Gpio, Clocks, Peripherals) { InReset = () => 0 != (Resets.InReset & HstxResetBit) };
        Peripherals.ChipBlock = hstxPins;
        ApplyPermissions();
        Gpio.FunctionOutput = (pin, function) =>
            Hstx.Function == function ? hstxPins.Output(pin) : Peripherals.FunctionOutput(pin, function);
        var trng = new Trng { SystemCycles = () => SystemCycles };
        var sha256 = new Sha256 { SystemCycles = () => Peripherals.AccessCycle };
        Hstx.Reset();
        Peripherals.ChipDreqLevel = dreq => dreq switch
        {
            DreqSha256 => sha256.DreqReady,
            DreqHstx => Hstx.DreqReady,
            DreqXipStream => Xip.StreamDreqReady,
            _ => false,
        };
        Peripherals.ChipDreqCycle = dreq => DreqSha256 == dreq ? sha256.DreqCycle : 0;
        Resets.BlocksReset = blocks =>
        {
            for (int i = 0; 2 > i; ++i)
                if (0 != (blocks & (1u << (ResetUart0 + i)))) Uart[i].Reset();
            Peripherals.Rebuild(blocks);
            if (0 != (blocks & TrngResetBit)) trng.Reset();
            if (0 != (blocks & Sha256ResetBit)) sha256.Reset();
            if (0 != (blocks & HstxResetBit)) Hstx.Reset();
            if (0 != (blocks & IoQspiResetBit)) QspiBank.ResetControls();
            if (0 != (blocks & PadsQspiResetBit)) QspiBank.ResetPads();
        };
        Bus.Map(0x4008_0000, Peripherals.SpiSlot(0));
        Bus.Map(0x4008_8000, Peripherals.SpiSlot(1));
        Bus.Map(0x4009_0000, Peripherals.I2cSlot(0));
        Bus.Map(0x4009_8000, Peripherals.I2cSlot(1));
        Bus.Map(0x400A_0000, Peripherals.AdcSlot);
        Bus.Map(0x400A_8000, Peripherals.PwmSlot);
        Bus.Map(0x400B_0000, Timers[0]);
        Bus.Map(0x400B_8000, Timers[1]);
        Bus.Map(0x400C_0000, Hstx.Control);
        Bus.Map(0x5060_0000, Hstx.Fifo);
        Bus.Map(0x400C_8000, Xip.Control);
        Bus.Map(0x5050_0000, Xip.Aux);
        Bus.Map(0x400D_0000, Qmi);
        Bus.Map(0x400D_8000, Watchdog);
        Bus.Map(0x400E_0000, new BootRamRegisters());
        Bus.Map(0x400E_8000, Rosc);
        Bus.Map(0x400F_0000, trng);
        Bus.Map(0x400F_8000, sha256);
        Bus.Map(0x4010_0000, Powman);
        Bus.Map(0x4010_8000, Ticks);
        Bus.Map(0x4012_0000, Otp);
        Bus.Map(0x4015_8000, GlitchDetector);
        Bus.Map(0x4016_0000, new RegisterBlock(RegisterTables.Tbman));
        Bus.Map(0x5000_0000, Peripherals.DmaSlot);
        Bus.Map(0x5011_0000, Peripherals.UsbSlot);
        Bus.Map(0x5020_0000, Peripherals.PioSlot(0));
        Bus.Map(0x5030_0000, Peripherals.PioSlot(1));
        Bus.Map(0x5040_0000, Peripherals.PioSlot(2));
        var cores = new CortexM33[2];
        Redundancy = [new RedundancyCoprocessor(0), new RedundancyCoprocessor(1)];
        Redundancy[0].Peer = Redundancy[1];
        Redundancy[1].Peer = Redundancy[0];
        for (int c = 0; 2 > c; ++c)
        {
            // SYST_CALIB as measured on a Pico 2 W: TENMS 10000 (where the RP2040 reads 9999), NOREF and SKEW clear.
            var coreBus = armBuses[c] = new CoreBus(Bus, c) { Watcher = Execution, Clocks = Clocks, Cycle = () => SystemCycles + (ulong)turnCycles };
            var core = new CortexM33(coreBus, InterruptCount) { Idau = Idau,
                InstructionIdau = InstructionIdau, SysTickCalibration = 0x2710 };
            core.SystemResetRequested = () =>
            {
                systemResetRequested = true;
                resetRequested = true;
            };
            core.Coprocessors[0] = new GpioCoprocessor(Gpio, QspiBank) 
            {
                Reachable = () => core.NonSecure ? Bus.AccessControl.NonSecureGpios : ulong.MaxValue,
                Accessing = write => SynchronizeRegisters(SioGpioOutput, write),
            };
            core.Coprocessors[4] = new DoubleCoprocessor();
            core.Coprocessors[5] = new DoubleCoprocessor();
            core.Coprocessors[7] = Redundancy[c];
            coreBus.MemoryIsNonSecure = core.AccessIsNonSecure;
            int number = c;
            core.ExclusiveRead = address => Bus.Exclusives.Read(number, address);
            core.ExclusiveWrite = address => Bus.Exclusives.Write(number, address);
            cores[c] = core;
        }
        BuildRiscVCores();
        Bus.Exclusives.Lost = SignalEvent;
        cores[0].SentEvent = () => cores[1].SignalEvent();
        cores[1].SentEvent = () => cores[0].SignalEvent();
        Cores = cores;
        Gpio.Update();
    }

    void ApplyPermissions() => Peripherals.ApplyPermissions(new PeripheralSet.Permissions(Bus.AccessControl.DreqLevelNeeded,
        Bus.AccessControl.NonSecureMayUsePio, Bus.AccessControl.NonSecureGpios));

    void BuildRiscVCores()
    {
        RiscVCores = new RiscVCpu[2];
        RiscVCsrs = new Hazard3Csrs[2];
        for (int c = 0; 2 > c; ++c)
        {
            int number = c;
            var protection = new Hazard3Pmp();
            riscVBuses[c] = new CoreBus(Bus, c) { Watcher = Execution, Clocks = Clocks, Cycle = () => SystemCycles + (ulong)turnCycles };
            var bus = new Hazard3Bus(riscVBuses[c], protection);
            var core = new RiscVCpu(bus, RiscVCoreConfiguration.Hazard3 with { HartId = (uint)c })
            {
                TakeBusWaits = bus.TakeWaitCycles,
                ExclusiveRead = address => Bus.Exclusives.Read(number, address),
                ExclusiveWrite = address => Bus.Exclusives.Write(number, address),
                // Each core's unblock output reaches both cores, itself included (datasheet section 3.4).
                UnblockSent = () =>
                {
                    RiscVCores[0].SignalUnblock();
                    RiscVCores[1].SignalUnblock();
                },
            };
            bus.Cpu = core;
            RiscVCsrs[c] = new Hazard3Csrs(core, InterruptCount, protection);
            RiscVCores[c] = core;
        }
    }

    /// <summary>An event for core <paramref name="core"/>: what WFE waits for on the Arm side, and H3.BLOCK on the RISC-V
    /// side.</summary>
    void SignalEvent(int core)
    {
        if (riscV[core]) RiscVCores[core].SignalUnblock();
        else Cores[core].SignalEvent();
    }

    /// <summary>Loads the 32 KB boot ROM image and resets the chip.</summary>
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

    /// <summary>Writes the RP2350 Arm and RISC-V blocks of a UF2 file (and its data and absolute blocks that fall in the flash)
    /// into the flash. Returns the number of blocks written.</summary>
    public int LoadUf2(byte[] file)
    {
        int written = 0;
        for (int block = 0; file.Length >= block + 512; block += 512)
        {
            uint Word(int at) => BitConverter.ToUInt32(file, block + at);
            if (0x0A32_4655 != Word(0) || 0x9E5D_5157 != Word(4) || 0x0AB1_6F30 != Word(508)) continue;
            uint flags = Word(8), target = Word(12), size = Word(16);
            if (0 != (flags & 1)) continue;
            if (0 != (flags & 0x2000) && Word(28) is not (Uf2FamilyRp2350ArmSecure or Uf2FamilyRp2350RiscV or Uf2FamilyAbsolute
                or Uf2FamilyData)) continue;
            if (FlashBase > target || 476 < size || FlashBase + (uint)Flash.Data.Length < target + size) continue;
            LoadFlash(target - FlashBase, file.AsSpan(block + 32, (int)size).ToArray());
            ++written;
        }
        return written;
    }

    /// <summary>Resets the chip: the cores and peripherals start again from the boot ROM; SRAM, the flash, the OTP,
    /// and the watchdog's and power manager's scratch registers keep their contents, and time goes on. A reset that
    /// SYSRESETREQ asked for leaves the power manager's registers alone.</summary>
    public void Reset()
    {
        Array.Clear(overrunCycles);
        sram = Bus?.Sram;
        bool glitch = GlitchDetectorReset == resetReason && !systemResetRequested;
        if (glitch) Watchdog.FullReset();
        else Watchdog.ChipReset();
        GlitchDetector.ChipReset(keepStatus: glitch);
        // Measured on a Pico 2 W: SYSRESETREQ left POWMAN.CHIP_RESET as it was (HAD_POR from the power-on before it)
        // and cleared the watchdog's REASON.
        Otp.ChipReset(keepArchitecture: systemResetRequested || glitch
            || (WatchdogReset == resetReason && !Powman.WatchdogResetsSwitchedCore));
        if (systemResetRequested) Watchdog.ClearReason();
        else if (glitch) Powman.RecordReset(resetReason);
        else Powman.ChipReset(resetReason);
        systemResetRequested = false;
        resetReason = 1u << 16;
        Build();
        for (int c = 0; 2 > c; ++c)
        {
            riscV[c] = Otp.IsRiscV(c);
            Cores[c].Reset();
            RiscVCsrs[c].Reset();
            RiscVCores[c].Reset();
        }
        ++ResetCount;
    }

    /// <summary>Core 1 held in reset by PSM FRCE_OFF.PROC1: it runs nothing, and starts again from the boot ROM when
    /// released. Its redundancy coprocessor keeps its salt, without which the boot ROM's wait for core 0 to launch core 1 would
    /// never begin.</summary>
    bool core1Held;

    void HoldCore1(bool held)
    {
        core1Held = held;
        Bus.InterruptsDirty = true;
        if (held) return;
        overrunCycles[1] = 0;
        Otp.SampleArchitecture(1);
        riscV[1] = Otp.IsRiscV(1);
        Bus.PrivateBuses[1].Reset();
        Cores[1].Reset();
        RiscVCsrs[1].Reset();
        RiscVCores[1].Reset();
    }

    readonly uint[] lines = new uint[2];

    void InterruptLines(int core)
    {
        ulong bits = Timers[0].InterruptLines | (ulong)Timers[1].InterruptLines << IrqTimer1;
        if (PinLine(core, 2 * core, Gpio.Interrupt(core, false), riscV[core] || Cores[core].Sleeping)) bits |= 1UL << IrqIoBank0;
        if (PinLine(core, 2 * core + 1, Gpio.Interrupt(core, true), riscV[core] || Cores[core].Sleeping)) bits |= 1UL << IrqIoBank0NonSecure;
        if (QspiBank.Interrupt(core, false)) bits |= 1UL << IrqIoQspi;
        if (QspiBank.Interrupt(core, true)) bits |= 1UL << IrqIoQspiNonSecure;
        if (Bus.Sio.FifoInterrupt(core, false)) bits |= 1UL << IrqSioFifo;
        if (Bus.Sio.FifoInterrupt(core, true)) bits |= 1UL << IrqSioFifoNonSecure;
        if (Bus.Sio.DoorbellInterrupt(core, false)) bits |= 1UL << IrqSioBell;
        if (Bus.Sio.DoorbellInterrupt(core, true)) bits |= 1UL << IrqSioBellNonSecure;
        if (Bus.Sio.TimerInterrupt(core)) bits |= 1UL << IrqSioMtimecmp;
        if (Uart[0].Interrupt) bits |= 1UL << IrqUart0;
        if (Uart[1].Interrupt) bits |= 1UL << IrqUart1;
        var p = Peripherals;
        for (int i = 0; 2 > i; ++i)
        {
            if (p.Pwm.Interrupt(i)) bits |= 1UL << (IrqPwmWrap0 + i);
            for (int block = 0; 3 > block; ++block)
                if (p.Pio[block].Interrupt(i)) bits |= 1UL << (IrqPio0 + 2 * block + i);
        }
        for (int i = 0; 4 > i; ++i)
            if (p.Dma.Interrupt(i)) bits |= 1UL << (IrqDma0 + i);
        if (p.Spi[0].Interrupt) bits |= 1UL << IrqSpi0;
        if (p.Spi[1].Interrupt) bits |= 1UL << IrqSpi1;
        if (p.Adc.Interrupt) bits |= 1UL << IrqAdcFifo;
        if (p.I2c[0].Interrupt) bits |= 1UL << IrqI2c0;
        if (p.I2c[1].Interrupt) bits |= 1UL << IrqI2c1;
        if (p.Usb.Interrupt) bits |= 1UL << IrqUsbctrl;
        if (Otp.Interrupt) bits |= 1UL << IrqOtp;
        if (Powman.TimerInterruptRaised) bits |= 1UL << IrqPowmanTimer;
        lines[0] = (uint)bits;
        lines[1] = (uint)(bits >> 32);
    }

    /// <summary>The cycles from the end of the store that moves a pin until the core takes the pin's interrupt: the input's
    /// synchronizer, and one in which the entry to the handler already overlaps the running instruction (measured on both chips,
    /// tools/measurements/rp_core).</summary>
    const int PinInterruptDelay = 3;

    /// <summary>The end of the last instruction either core ran.</summary>
    ulong lastInstructionEnd;

    /// <summary>For each core's two lines (Secure and Non-secure), whether its pin interrupt's line was high, and the cycle from which it takes the line.</summary>
    readonly bool[] pinLineHigh = new bool[4];
    readonly ulong[] pinLineTaken = new ulong[4];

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
        for (int c = 0; 2 > c; ++c)
        {
            InterruptLines(c);
            if (!riscV[c])
            {
                Cores[c].SetInterruptLines(lines);
                if (Bus.PrivateBuses[c].RaisesNmi(lines[0] | (ulong)lines[1] << 32)) Cores[c].RaiseNmi();
                continue;
            }
            RiscVCsrs[c].Interrupts.SetLines(lines[0] | (ulong)lines[1] << 32);
            RiscVCores[c].SetInterruptLine(RiscVCpu.MachineTimerInterrupt, Bus.Sio.TimerInterrupt(c));
            RiscVCores[c].SetInterruptLine(RiscVCpu.MachineSoftwareInterrupt, Bus.Sio.SoftwareInterrupt(c));
        }
    }

    /// <summary>SIO's GPIO_OUT, at whose place the GPIO coprocessor's transfers are taken to happen.</summary>
    const uint SioGpioOutput = 0xD000_0010;

    /// <summary>A core is running an instruction that started <see cref="turnCycles"/> into its turn.</summary>
    bool stepping;

    readonly CoreBus[] armBuses = new CoreBus[2], riscVBuses = new CoreBus[2];

    /// <summary>The cycles from the start of an instruction that wakes the other core until that core goes on.</summary>
    const int EventCycles = 9;

    /// <summary>Has the GPIOs date what a core's access to SIO or a peripheral register changes, or GPIO_IN's read, with the
    /// cycle the access takes effect in: a read of SIO samples in its cycle, a write takes effect in the next, and a store to
    /// the APB after its 4 cycles (GPIO_IN as measured on a Pico 2 W, tools/measurements/rp_core). For a write that the PIO
    /// blocks can see (to a PIO block, to SIO's GPIO output registers, or to IO_BANK0 or PADS_BANK0) while a state machine
    /// runs, or that can start one, it first runs the peripherals up to that cycle.</summary>
    void SynchronizeRegisters(uint address, bool write)
    {
        if (!stepping) return;
        if (Peripherals.Dma.AccessCycle is ulong dmaCycle)
        {
            if (Gpio.CycleCount < dmaCycle) Gpio.CycleCount = dmaCycle;
            return;
        }
        const uint ioBank0 = 0x4002_8000, padsBank0 = 0x4003_8000, block = 0xFFFF_8000;
        bool sio = 0xD000_0000 == (address & 0xF000_0000);
        ulong cycle = SystemCycles + (ulong)turnCycles + (!write ? 0UL : 0x4 == address >> 28 ? 4UL : 1UL);
        bool pio = 0x5020_0000 <= address && 0x5050_0000 > address;
        bool pins = sio ? 0x10 <= (address & 0xFFF) && 0x4C >= (address & 0xFFF)
            : ioBank0 == (address & block) || padsBank0 == (address & block);
        bool run = write && pio;
        if (write && pins)
            foreach (var machines in Peripherals.Pio)
                if (machines.Active) run = true;
        if (run)
        {
            // The DMA's accesses while the peripherals run are not the core's.
            stepping = false;
            Peripherals.RunTo(SystemCycles, cycle, Math.Max(1, Clocks.SystemHz), Clocks.PeripheralHz, Clocks.AdcHz, Resets.InReset);
            stepping = true;
        }
        if (Gpio.CycleCount < cycle) Gpio.CycleCount = cycle;
    }

    bool fifoEventsConnected;

    /// <summary>The picoseconds for which every core sleeps on, unless a pin's level wakes one; 0 while a core is awake or a
    /// peripheral works.</summary>
    public ulong SleepPicoseconds
    {
        get
        {
            if (Execution.Halted || !Asleep(0) || !Asleep(1) || Peripherals.Active) return 0;
            UpdateInterruptLines();
            if (!Asleep(0) || !Asleep(1)) return 0;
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
            Bus.Sio.FifoWritten = core =>
            {
                if (!riscV[core]) Cores[core].SignalEvent();
            };
            fifoEventsConnected = true;
        }
        ulong sysHz = Math.Max(1, Clocks.SystemHz);
        UpdateInterruptLines();
        bool allAsleep = Asleep(0) && Asleep(1);
        ulong elapsed;
        if (allAsleep)
        {
            ulong limit = Peripherals.Active ? ActiveIdleLimitPicoseconds : IdleLimitPicoseconds;
            elapsed = limit;
            if (TimerDeadlinePicoseconds() is ulong deadline) elapsed = Math.Clamp(deadline, 1, limit);
            ulong cycles = (ulong)((UInt128)elapsed * sysHz / PicosecondsPerSecond);
            int skipped = (int)Math.Min(int.MaxValue, Math.Max(1, cycles));
            for (int c = 0; 2 > c; ++c)
            {
                if (riscV[c]) RiscVCores[c].SkipWait(skipped);
                else Cores[c].SkipSleep(skipped);
            }
        }
        else
        {
            bool debugging = Execution.Attached;
            RunCores(debugging);
            turnCycles = 0;
            UInt128 total = (UInt128)Quantum * PicosecondsPerSecond + cpuRemainder;
            elapsed = (ulong)(total / sysHz);
            cpuRemainder = total % sysHz;
        }
        Advance(elapsed, sysHz, allAsleep ? 0 : (ulong)Quantum);
        if (resetRequested)
        {
            resetRequested = false;
            Reset();
        }
        return elapsed;
    }

    /// <summary>Whether core <paramref name="core"/> sleeps with nothing pending to wake it, or is locked up.</summary>
    bool Asleep(int core) => (1 == core && core1Held) || (riscV[core] ? RiscVCores[core].Asleep
        : (Cores[core].Sleeping || Cores[core].LockedUp) && !Cores[core].InterruptPending);

    bool Sleeps(int core) => (1 == core && core1Held) || (riscV[core] ? RiscVCores[core].Asleep : Cores[core].Asleep || Cores[core].LockedUp);

    int SkipSleep(int core, int cycles)
    {
        if (1 == core && core1Held) return cycles;
        if (riscV[core]) return RiscVCores[core].SkipWait(cycles);
        return Cores[core].LockedUp ? cycles : Cores[core].SkipSleep(cycles);
    }

    int CyclesToSysTick(int core) => (1 == core && core1Held) || riscV[core] || Cores[core].LockedUp ? int.MaxValue : Cores[core].CyclesToSysTick;

    int Stall(int core, int cycles) => riscV[core] ? RiscVCores[core].Stall(cycles) : Cores[core].Stall(cycles);

    /// <summary>Both cores' turn: always the one that is behind runs its next instruction, so that their accesses meet on the bus
    /// (<see cref="CoreContest"/>) and see each other's writes at the right time. A sleeping core stays behind until the other
    /// has passed it, and wakes at the cycle of what wakes it.</summary>
    void RunCores(bool debugging)
    {
        var used = overrunCycles;
        bool sleeps0 = Sleeps(0), sleeps1 = Sleeps(1);
        Bus.CoresCompete = !sleeps0 && !sleeps1;
        int eventCycle = 0;
        for (;;)
        {
            if (Bus.InterruptsDirty) UpdateInterruptLines();
            if (sleeps0 != Sleeps(0)) sleeps0 = Changed(0);
            if (sleeps1 != Sleeps(1)) sleeps1 = Changed(1);
            int c = used[1] < used[0] ? 1 : 0;
            if (Quantum <= used[c]) break;
            if (0 == c ? sleeps0 : sleeps1)
            {
                // The core that is awake goes on past the sleeping one, up to the end of the turn.
                int other = 1 - c;
                bool alone = (0 == c ? sleeps1 : sleeps0) || Quantum <= used[other];
                // It need not catch up before its SysTick could wake it.
                if (alone || CyclesToSysTick(c) <= used[other] - used[c])
                {
                    used[c] += SkipSleep(c, (alone ? Quantum : used[other]) - used[c]);
                    eventCycle = used[c];
                    continue;
                }
                c = other;
            }
            if (Bus.CoresCompete && Bus.Contest.Owing && (riscV[c] ? riscVBuses : armBuses)[c].TakeOwedCycles() is > 0 and int owed)
            {
                used[c] += Stall(c, owed);
                continue;
            }
            if (debugging && Execution.HaltBefore(c, riscV[c] ? RiscVCores[c].Pc : Cores[c].Pc)) break;
            // While the other core sleeps on to the end of the turn, nothing else is to be looked at between instructions.
            bool undisturbed = !debugging && sleeps0 != sleeps1 && CyclesToSysTick(1 - c) > Quantum - used[1 - c];
            do
            {
                eventCycle = turnCycles = used[c];
                stepping = true;
                used[c] += riscV[c] ? RiscVCores[c].Step() : Cores[c].Step();
                stepping = false;
                lastInstructionEnd = SystemCycles + (ulong)used[c];
            }
            while (undisturbed && Quantum > used[c] && !Bus.InterruptsDirty && !Sleeps(c) && Sleeps(1 - c));
            if (!debugging) continue;
            Execution.AfterStep(c);
            if (Execution.Halted) break;
        }
        Bus.CoresCompete = false;
        for (int c = 0; 2 > c; ++c) used[c] = Math.Max(0, used[c] - Quantum);

        // Returns whether the core sleeps now; one that woke did so a little after what woke it.
        bool Changed(int c)
        {
            bool sleeps = Sleeps(c);
            Bus.CoresCompete = !sleeps && !Sleeps(1 - c);
            if (sleeps) return true;
            int wake = eventCycle + EventCycles;
            if (wake > used[c]) used[c] += Stall(c, wake - used[c]);
            return false;
        }
    }

    /// <summary>A round with the cores halted by a debugger: the cores run nothing, while time, the peripherals, and
    /// the clocks go on, up to a timer's next alarm (unless that timer pauses for debug) or the idle limit.</summary>
    ulong RunHalted()
    {
        ulong sysHz = Math.Max(1, Clocks.SystemHz);
        ulong limit = Peripherals.Active ? ActiveIdleLimitPicoseconds : IdleLimitPicoseconds;
        ulong elapsed = limit;
        if (TimerDeadlinePicoseconds() is ulong deadline) elapsed = Math.Clamp(deadline, 1, limit);
        Advance(elapsed, sysHz);
        if (resetRequested)
        {
            resetRequested = false;
            Reset();
        }
        return elapsed;
    }

    ulong XoscHz => Xosc.Hertz;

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

    /// <summary>Picoseconds until a timer's next alarm (the always-on timer's too, with its interrupt enabled), or
    /// null.</summary>
    ulong? ChipDeadlinePicoseconds()
    {
        ulong refHz = Clocks.ReferenceHz;
        if (0 == refHz) return null;
        ulong? best = Powman.PicosecondsToAlarm(XoscHz);
        for (int t = 0; 2 > t; ++t)
        {
            if (Execution.Halted && Timers[t].PausesForDebug) continue;
            if (Timers[t].TicksToNextAlarm is not ulong ticks) continue;
            int generator = 0 == t ? UBoardSim.Rp2350.Peripherals.Ticks.Timer0 : UBoardSim.Rp2350.Peripherals.Ticks.Timer1;
            if (Ticks.CyclesToNextTick(generator) is not ulong first) continue;
            ulong cycles = first + (ticks - 1) * (Ticks.Read((uint)(12 * generator + 4)) & 0x1FF);
            UInt128 picoseconds = (UInt128)cycles * PicosecondsPerSecond / refHz + 1;
            ulong value = picoseconds > ulong.MaxValue ? ulong.MaxValue : (ulong)picoseconds;
            best = null == best ? value : Math.Min(best.Value, value);
        }
        for (int c = 0; 2 > c; ++c)
        {
            if (PicosecondsToTimerInterrupt(c, refHz) is ulong value) best = null == best ? value : Math.Min(best.Value, value);
        }
        return best;
    }

    /// <summary>Picoseconds until the RISC-V platform timer reaches the comparator of core <paramref name="core"/>, or null
    /// when it does not run toward it.</summary>
    ulong? PicosecondsToTimerInterrupt(int core, ulong refHz)
    {
        if ((Execution.Halted && Bus.Sio.TimerPausesForDebug) || Bus.Sio.TicksToTimerInterrupt(core) is not ulong ticks) return null;
        UInt128 picoseconds;
        if (Bus.Sio.TimerFullSpeed) picoseconds = (UInt128)ticks * PicosecondsPerSecond / Math.Max(1, Clocks.SystemHz) + 1;
        else
        {
            const int generator = UBoardSim.Rp2350.Peripherals.Ticks.RiscV;
            if (Ticks.CyclesToNextTick(generator) is not ulong first) return null;
            UInt128 cycles = first + (UInt128)(ticks - 1) * (Ticks.Read((uint)(12 * generator + 4)) & 0x1FF);
            picoseconds = cycles * PicosecondsPerSecond / refHz + 1;
        }
        return picoseconds > ulong.MaxValue ? ulong.MaxValue : (ulong)picoseconds;
    }

    /// <summary>Advances the chip but for its cores. <paramref name="coreCycles"/>: the cycles of clk_sys a turn of the cores took, or
    /// 0 to count them from the time; rounding must not move the peripherals a cycle against the cores.</summary>
    void Advance(ulong picoseconds, ulong sysHz, ulong coreCycles = 0)
    {
        TimePicoseconds += picoseconds;
        UInt128 total = (UInt128)picoseconds * Clocks.ReferenceHz + referenceRemainder;
        ulong referenceCycles = (ulong)(total / PicosecondsPerSecond);
        referenceRemainder = total % PicosecondsPerSecond;
        UInt128 systemTotal = (UInt128)picoseconds * sysHz + systemRemainder;
        ulong systemCycles = coreCycles;
        if (0 == coreCycles)
        {
            systemCycles = (ulong)(systemTotal / PicosecondsPerSecond);
            systemRemainder = systemTotal % PicosecondsPerSecond;
        }
        uint inReset = Resets.InReset;
        bool debugHalted = Execution.Halted;
        for (int t = 0; 2 > t; ++t)
        {
            ulong ticks = Ticks.Count(0 == t ? UBoardSim.Rp2350.Peripherals.Ticks.Timer0 : UBoardSim.Rp2350.Peripherals.Ticks.Timer1, referenceCycles);
            if (0 != (inReset & (1u << (0 == t ? ResetTimer0 : ResetTimer1)))) continue;
            if (debugHalted && Timers[t].PausesForDebug) continue;
            Timers[t].Count(Timers[t].CountsSystemClock ? systemCycles : ticks);
        }
        Watchdog.Count(Ticks.Count(UBoardSim.Rp2350.Peripherals.Ticks.Watchdog, referenceCycles), debugHalted);
        Powman.Count(picoseconds, XoscHz);
        ulong riscvTicks = Ticks.Count(UBoardSim.Rp2350.Peripherals.Ticks.RiscV, referenceCycles);
        if (!(debugHalted && Bus.Sio.TimerPausesForDebug))
            Bus.Sio.CountTimer(Bus.Sio.TimerFullSpeed ? systemCycles : riscvTicks);
        for (int c = 0; 2 > c; ++c)
        {
            ulong sysTickTicks = Ticks.Count(0 == c ? UBoardSim.Rp2350.Peripherals.Ticks.Proc0 : UBoardSim.Rp2350.Peripherals.Ticks.Proc1, referenceCycles);
            // SysTick does not count while its core is halted for debugging.
            if (0 != sysTickTicks && !debugHalted) Cores[c].CountSysTickReference((uint)Math.Min(uint.MaxValue, sysTickTicks));
        }
        Peripherals.Tick(systemCycles, sysHz, Clocks.PeripheralHz, Clocks.AdcHz, inReset, SystemCycles);
        SystemCycles += systemCycles;
    }

    /// <summary>Runs for at least <paramref name="seconds"/> of emulated time.</summary>
    public void RunSeconds(double seconds)
    {
        ulong stop = TimePicoseconds + (ulong)(seconds * PicosecondsPerSecond);
        while (TimePicoseconds < stop) RunRound();
    }

    /// <summary>A debugger's control of the cores: breakpoints, watchpoints, steps, and halts. While the cores are
    /// halted, <see cref="RunRound"/> runs neither core, and time, the clocks, and the peripherals go on; the timers,
    /// the watchdog's countdown, and the RISC-V platform timer pause as their debug-pause bits say, and SysTick stops.
    /// A halt ends the round it happens in, which still counts as a whole turn of 64 cycles.</summary>
    public CoreExecutionControl Execution { get; }

    /// <summary>True when the instruction at <paramref name="address"/> is BKPT (1011 1110 xxxx xxxx), or EBREAK or C.EBREAK
    /// while the cores are RISC-V.</summary>
    bool IsBreakInstruction(uint address)
    {
        if (riscV[0]) return RiscVDebugSupport.IsBreakInstruction(address, ((IRiscVDebugTarget)this).DebugRead);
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
            Xip.Forget(offset);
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

    IReadOnlyList<RiscVCpu> IRiscVDebugTarget.DebugCores => RiscVCores;

    byte? IRiscVDebugTarget.DebugRead(uint address) => ((IArmDebugTarget)this).DebugRead(address);

    bool IRiscVDebugTarget.DebugWrite(uint address, byte value) => ((IArmDebugTarget)this).DebugWrite(address, value);

    /// <summary>A reset of the power-on state machine, as SYSRESETREQ's is, so that the cores stay RISC-V.</summary>
    void IRiscVDebugTarget.DebugReset()
    {
        systemResetRequested = true;
        Reset();
    }

    /// <summary>The watchdog pauses by itself while the cores are halted (CTRL.PAUSE_DBG0 and PAUSE_DBG1).</summary>
    void IRiscVDebugTarget.DisableWatchdogs() { }
}
