// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-C3 Technical Reference Manual, version 1.4, chapters 1 (ESP-RISC-V CPU) and 3 (System and Memory).

using System.Globalization;
using System.Text;
using UBoardSim.Debug;
using UBoardSim.Esp32.C3;
using UBoardSim.Esp32.Peripherals;
using UBoardSim.RiscV;

namespace UBoardSim.Ucsim.Processors;

/// <summary>
/// The ESP32-C3 behind <see cref="IProcessor"/>: <see cref="RiscVAssembler"/> and uBoardSim's core and peripherals
/// (<see cref="Esp32C3"/>) at 160 MHz, with the chip set as ESP-IDF's start-up code leaves it for a program: the flash's
/// timing, the clocks, UART0 at 115,200 baud, and the watchdogs off.
/// <para>
/// Step Back and <see cref="RestoreState"/> run the program again from its start, with the changes the user made at the same
/// instructions. The processor runs the core itself, one instruction at a time, and
/// gives the peripherals their time when the program reaches one and when one has something to do.
/// </para>
/// Run-time checks stop a program at what a real chip would do silently or answer with a trap that the program does not
/// handle: reading SRAM that nothing has written, an address without memory, an instruction the core does not have, running
/// past the program, a stack that grows into the variables or is empty, and an I/O register whose peripheral has no clock.
/// </summary>
public sealed partial class RiscVProcessor : Gnu32Processor<RiscVProcessor>, IProcessor, IRiscVDebugTarget
{
    public const string Id = "rv32imc";

    /// <summary>How many instructions Step Back runs again at most: about a second's work.</summary>
    public const long ReplayLimit = 10_000_000;

    public const long FrequencyHz = (long)Esp32C3Peripherals.ReferenceHz;

    private const int FlashSize = 2 << 20, PageSize = 0x1_0000;
    private const int ProgramStart = (int)Esp32C3Bus.IbusLow, ProgramSize = 1 << 20;
    private const int ConstantsStart = (int)Esp32C3Bus.DbusLow + ProgramSize, ConstantsSize = 1 << 20;
    private const int SramStart = (int)Esp32C3Bus.DramLow, SramEnd = (int)Esp32C3Bus.DramHigh; // the end is the first address after it
    private const int RtcStart = (int)Esp32C3Bus.RtcFastLow, RtcSize = (int)(Esp32C3Bus.RtcFastHigh - Esp32C3Bus.RtcFastLow);

    /// <summary>Where main returns to: an endless loop that the listing does not show.</summary>
    private const uint Epilogue = (uint)ProgramStart;
    private const ushort EndlessLoop = 0xA001; // c.j to itself

    /// <summary>mtvec before the program sets it, in the ROM, where no program's table can be: a trap to there is one the program does not
    /// handle.</summary>
    private const uint UnsetTrapTable = Esp32C3Bus.IromLow;
    private const uint TrapTableSize = 4 * 32;

    private const int PcIndex = 32, StackPointerNumber = 2;
    private const uint InterruptEnableRegister = 0x600C_2104, UartFifo = 0x6000_0000, ClockEnableRegister = 0x600C_0010;
    private const uint InterruptEnableBit = 1u << 3; // MIE of mstatus

    /// <summary>The most reference cycles a waiting processor passes in one step.</summary>
    private const ulong IdleChunk = 8000;

    /// <summary>The most reference cycles before the peripherals count the time that has passed.</summary>
    private const ulong LongestUnflushed = 8000;

    /// <summary>The address of SRAM's first byte for instructions.</summary>
    private const int SramCodeStart = (int)Esp32C3Bus.IramHigh - (SramEnd - SramStart);

    /// <summary>The program after the hidden loop, the constants on flash pages of their own (one MMU table maps both
    /// windows), the code in SRAM and the variables from the start of SRAM, and what is in RTC memory from its start.</summary>
    internal static readonly GnuMemoryLayout Layout = new(ProgramStart + 0x20, ProgramStart + ProgramSize - 1,
        ConstantsStart, ConstantsStart + ConstantsSize - 1, SramStart, SramEnd - 1, SramCodeStart, RtcStart, RtcStart + RtcSize - 1);

    public static ProcessorInfo Description { get; } = new(Id, "ESP32-C3 (RISC-V)", "RV32IMC CPU",
        "The 32-bit RISC-V core (RV32IMC) of the ESP32-C3.", Available: true);

    private static readonly ProcessorRegister[] RegisterList =
    [
        .. Enumerable.Range(0, 32).Select(n => new ProcessorRegister(RiscVDisassembler.RegisterName(n), RiscVDisassembler.RegisterName(n), 32,
            StackPointerNumber == n ? RegisterRole.StackPointer : RegisterRole.Data, [])),
        new("PC", "PC", 32, RegisterRole.ProgramCounter, []),
    ];

    private static readonly ProcessorModeChoice[] ModeList =
        [new("ESP32-C3", "ESP32-C3", "ESP32-C3: 384 KB of SRAM for variables and the stack, and a program and constants of up to 1 MB each in flash, at 160 MHz.")];

    private static readonly MemorySpace[] Spaces =
    [
        new("data", "Data (SRAM)", SramEnd - SramStart, Start: SramStart),
        new("program", "Program (flash)", ProgramSize, Start: ProgramStart),
        new("constants", "Constants (flash)", ConstantsSize, Start: ConstantsStart),
        new("rtc", "RTC memory", RtcSize, Start: RtcStart),
        new("sram-code", "Code (SRAM)", SramEnd - SramStart, Start: SramCodeStart),
    ];

    /// <summary>The peripherals whose clocks a program turns on, by the upper bits of their addresses, with the bit of
    /// SYSTEM_PERIP_CLK_EN0_REG.</summary>
    private static readonly Dictionary<uint, (int Bit, string Name)> ClockBits = new()
    {
        [0x60000] = (2, "SYSTEM_UART_CLK_EN"), [0x60010] = (5, "SYSTEM_UART1_CLK_EN"), [0x60024] = (6, "SYSTEM_SPI2_CLK_EN"),
        [0x60013] = (7, "SYSTEM_I2C_EXT0_CLK_EN"), [0x60016] = (9, "SYSTEM_RMT_CLK_EN"), [0x60019] = (11, "SYSTEM_LEDC_CLK_EN"),
        [0x6001F] = (13, "SYSTEM_TIMERGROUP_CLK_EN"), [0x60020] = (15, "SYSTEM_TIMERGROUP1_CLK_EN"),
    };

    private readonly uint[] registersBefore = new uint[32];

    private Esp32C3 chip = null!; // Restart makes it
    private bool peripheralReached;
    private LastInstruction? last;

    // Time in reference cycles since the start, what the peripherals have not been given of it, when they next have something
    // to do, the remainder of the conversion from the CPU's cycles, and the CPU's cycles spent waiting.
    private ulong now, pending, untilDeadline, referenceRemainder, idleCycles;

    /// <summary>The instruction that ran last, or, with no bytes, the interrupt taken.</summary>
    private readonly record struct LastInstruction(int Address, uint Word, int Length, uint Next, bool Trapped, long Cycles);

    public RiscVProcessor() : base(ProgramStart, SramStart, SramEnd, SramStart) => StartAgain();

    private RiscVCpu Core => chip.Core;

    private Esp32C3Peripherals Devices => chip.Bus.Peripherals;

    public ProcessorInfo Info => Description;

    public string AboutText =>
        "An assembler that follows the GNU assembler and ESP-IDF, and a simulator of the ESP32-C3 at 160 MHz: the RISC-V core " +
        "with the cycles measured on a real chip, 400 KB of SRAM, flash through its cache, and the chip's pins, timers, LED PWM " +
        "controller, serial ports, and other peripherals, from uBoardSim. The names of the registers come from ESP-IDF " +
        "(Copyright Espressif Systems (Shanghai) CO LTD, Apache License 2.0).";

    public string SampleProgram => """
        # Adds the numbers in a table, and sets GPIO10 high if the sum is more than 50.
        #include "soc/gpio_reg.h"

                .data
        table:  .byte   3, 14, 15, 9, 26        # the numbers
                .balign 4
        sum:    .word   0                       # their sum

                .text
                .global main
        main:   la      a0, table               # a0 points to the table
                li      a1, 5                   # how many are left
                li      a2, 0                   # the sum so far
        next:   lbu     a3, 0(a0)               # take a number
                addi    a0, a0, 1               # and point to the next
                add     a2, a2, a3
                addi    a1, a1, -1
                bnez    a1, next                # until none are left
                la      a0, sum
                sw      a2, 0(a0)

                li      a1, 1 << 10             # GPIO10's bit
                li      a0, GPIO_ENABLE_W1TS_REG
                sw      a1, 0(a0)               # the pin is an output
                li      a3, 50
                ble     a2, a3, done
                li      a0, GPIO_OUT_W1TS_REG
                sw      a1, 0(a0)               # and it is high
        done:   ret                             # the program ends

        """;

    // ------------------------------------------------------------------ choices

    public IReadOnlyList<ProcessorModeChoice> Modes => ModeList;

    // ------------------------------------------------------------------ assembler

    internal static readonly GnuDialect Dialect = new(word => null != RiscVInstructionHelp.KeyOf(word), CommentStart: '#');

    private protected override GnuDialect SourceDialect => Dialect;

    private protected override ObjectFiles.ObjectLanguage ObjectLanguage { get; } = new ObjectFiles.RiscVObjectLanguage(Layout);

    protected override GnuAssemblyResult AssembleSource(string source) => RiscVAssembler.Assemble(source, Layout, ReadFile);

    protected override string? KeyOf(string mnemonic) => RiscVInstructionHelp.KeyOf(mnemonic);

    protected override int LengthOf(IReadOnlyList<byte> bytes, int at) => LengthOf(bytes[at]);

    protected override InstructionFacts FactsOf(string instruction, string[] operands, byte[] bytes) => new(
        "J" == instruction || "TAIL" == instruction || (instruction.StartsWith('B') && 2 < instruction.Length) ? LabelIn(operands[^1]) : null,
        "CALL" == instruction || (instruction is "JAL" or "JALR" && !(1 < operands.Length && operands[0] is "zero" or "x0")),
        "RET" == instruction,
        instruction is "LI" or "LUI" && 0 < operands[^1].Length && char.IsAsciiDigit(operands[^1][0]) && LoadsSramAddress(bytes) ? NumericAddress.Pointer : NumericAddress.None,
        RiscVInstructionHelp.Docs[instruction].LeastCycles);

    /// <summary>The length of the instruction whose first byte is <paramref name="first"/>.</summary>
    private static int LengthOf(byte first) => 3 == (first & 3) ? 4 : 2;

    /// <summary>Whether the first instruction of a line is a LUI of an address in SRAM.</summary>
    private static bool LoadsSramAddress(byte[] bytes) =>
        4 <= bytes.Length && 0x37 == (bytes[0] & 0x7F) && SramStart >> 16 <= (bytes[2] | bytes[3] << 8) && SramEnd >> 16 > (bytes[2] | bytes[3] << 8);

    /// <summary>An instruction's opcode, or two, as the reference shows them.</summary>
    internal static string OpcodeText(byte[] code)
    {
        var opcodes = new List<string>();
        for (int at = 0, length; code.Length > at; at += length)
        {
            length = Math.Min(LengthOf(code[at]), code.Length - at);
            opcodes.Add(string.Concat(code.Skip(at).Take(length).Reverse().Select(value => value.ToString("X2", CultureInfo.InvariantCulture))));
        }
        return string.Join(" ", opcodes);
    }

    public IReadOnlyList<MapRegion> MemoryRegions() =>
    [
        new(ConstantsStart, ConstantsStart + ConstantsSize - 1, MapRegionKind.Ram, "Flash, as data", "Constants (.rodata). A program can only read them."),
        new(SramStart, SramEnd - 1, MapRegionKind.Ram, "SRAM", "384 KB: code from .iram1 and then variables from the start, and the stack from the end down."),
        new((int)Esp32C3Bus.IramLow, (int)Esp32C3Bus.IramHigh - 1, MapRegionKind.Ram, "SRAM, as code", "16 KB more, and the same 384 KB from 0x40380000, where the code from .iram1 runs. A program can run code that it writes there too."),
        new(ProgramStart, ProgramStart + ProgramSize - 1, MapRegionKind.Ram, "Flash, as code", "The program (.text)."),
        new(RtcStart, RtcStart + RtcSize - 1, MapRegionKind.Ram, "RTC memory", "8 KB that keep their values in deep sleep: code from .rtc.text, and then variables from .rtc.data and .rtc.bss."),
        new((int)Esp32C3Peripherals.Base, (int)Esp32C3Peripherals.End - 1, MapRegionKind.Registers, "I/O registers", "The pins, timers, serial ports, and other peripherals. They take whole words."),
    ];

    // ------------------------------------------------------------------ running

    /// <summary>A new chip with the program in flash, at the end of its start-up code.</summary>
    protected override void Restart()
    {
        chip = new Esp32C3(FlashSize);
        Cache = new ProcessorCache("the program and its constants", chip.Cache.Sets, chip.Cache.Ways, chip.Cache.LineSize,
            (set, way) => chip.Cache.LineAt(set, way) is uint line ? (line, "") : null);
        chip.Cache.Filled = filled.Add;
        last = null;
        ConnectAnalogPins();
        now = pending = referenceRemainder = idleCycles = 0;
        chip.Bus.Flash[0] = EndlessLoop & 0xFF;
        chip.Bus.Flash[1] = EndlessLoop >> 8;
        PlaceProgram();
        // At power-on, RTC memory holds no values to rely on.
        byte[] leftover = new byte[Esp32C3Bus.RtcFastHigh - Esp32C3Bus.RtcFastLow];
        new Random(leftover.Length).NextBytes(leftover);
        chip.Bus.Load(Esp32C3Bus.RtcFastLow, leftover);
        Core.Bus = new ObservingBus(this, chip.Bus);
        StartUp();
        Record();
    }

    protected override void PutInMemory(int address, byte[] bytes)
    {
        if (IsFlash((uint)address)) bytes.CopyTo(chip.Bus.Flash, FlashOffset(address));
        else chip.Bus.Load((uint)address, bytes);
    }

    private static int FlashOffset(int address) => address & (int)(Esp32C3Bus.IbusHigh - Esp32C3Bus.IbusLow - 1);

    /// <summary>The chip as ESP-IDF's start-up code leaves it for the program: its registers as read after it on a program that
    /// ESP-IDF built, .data's values in SRAM, .bss cleared, and the CPU at the program's first instruction. Interrupts are off,
    /// and no trap table is set.</summary>
    /// <param name="wakes">Whether the chip wakes from deep sleep, where its RTC memory kept its values.</param>
    private void StartUp(bool wakes = false)
    {
        var bus = chip.Bus;
        for (int page = 0; 2 * ProgramSize / PageSize > page; ++page)
        {
            bus.Write32(Esp32C3Bus.MmuTable + 4 * (uint)page, (uint)page);
        }
        (uint Address, uint Value)[] settings =
        [
            (0x6000_3008, 0x00AC_2008), (0x6000_3014, 0x8000_0000), (0x6000_3018, 0x7000_00C0), (0x6000_301C, 0x5C00_0003), (0x6000_3020, 0x7000_00BB), // SPI0
            (0x600C_0008, 0x0000_0005), (0x600C_0010, 0x6180_E007), (0x600C_001C, 0x0000_01CE), (0x600C_0058, 0x0000_0400), // SYSTEM
            (0x6000_0014, 0x0030_015B), (0x6000_0020, 0x0400_001C), (0x6000_0078, 0x0370_0000), // UART0
        ];
        foreach (var (address, value) in settings)
        {
            bus.Write32(address, value);
        }
        ((IRiscVDebugTarget)chip).DisableWatchdogs();
        StartVariables(wakes);
        Core.CustomCsrs = new Esp32C3CoreCsrs(() => Core.Cycles - idleCycles);
        Core.TryWriteCsr(CycleEvents, 1);
        Core.TryWriteCsr(CycleControl, 1);
        Core.TryWriteCsr(RiscVCpu.Mtvec, UnsetTrapTable);
        Core.SetX(1, Epilogue);
        Core.SetX(StackPointerNumber, SramEnd);
        Core.SetX(3, SramStart + 0x800);
        Core.Pc = (uint)(Program?.StartAddress ?? ProgramStart);
        Flush();
    }

    private const int CycleEvents = 0x7E0, CycleControl = 0x7E1; // mpcer and mpcmr

    /// <summary>The core's data accesses on their way to the chip's bus.</summary>
    private sealed class ObservingBus(RiscVProcessor processor, Esp32C3Bus bus) : IRiscVBus
    {
        public byte Read8(uint address)
        {
            processor.Reading(address, 1);
            byte value = bus.Read8(address);
            processor.Accessed(address, 1, false, value);
            return value;
        }

        public ushort Read16(uint address)
        {
            processor.Reading(address, 2);
            ushort value = bus.Read16(address);
            processor.Accessed(address, 2, false, value);
            return value;
        }

        public uint Read32(uint address)
        {
            processor.Reading(address, 4);
            uint value = bus.Read32(address);
            processor.Accessed(address, 4, false, value);
            return value;
        }

        public void Write8(uint address, byte value)
        {
            processor.Writing(address, 1, value);
            bus.Write8(address, value);
        }

        public void Write16(uint address, ushort value)
        {
            processor.Writing(address, 2, value);
            bus.Write16(address, value);
        }

        public void Write32(uint address, uint value)
        {
            processor.Writing(address, 4, value);
            bus.Write32(address, value);
        }

        public ushort Fetch16(uint address) => bus.Fetch16(address);

        public bool TryMapCode(uint address, out byte[] memory, out int offset, out uint start, out uint end) =>
            bus.TryMapCode(address, out memory, out offset, out start, out end);
    }

    protected override bool IsRegister(uint address) => Esp32C3Peripherals.Base <= address && Esp32C3Peripherals.End > address;

    /// <summary>The offset in SRAM of an address, from either of its buses; -1 for another.</summary>
    private static int SramIndex(uint address)
    {
        if (SramStart <= address && SramEnd > address) return (int)(address - SramStart);
        return SramCodeStart <= address && Esp32C3Bus.IramHigh > address ? (int)(address - SramCodeStart) : -1;
    }

    protected override int SramAddress(int address) => 0 <= SramIndex((uint)address) ? SramStart + SramIndex((uint)address) : address;

    private void Reading(uint address, int size)
    {
        int index = SramIndex(address);
        if (0 <= index)
        {
            CheckWritten(address, size, address - (uint)(SramStart + index));
        }
        else if (IsRegister(address))
        {
            RegisterReached(address);
        }
    }

    private void Writing(uint address, int size, uint value)
    {
        int first = SramIndex(address);
        if (0 <= first)
        {
            SetWritten(SramStart + first, size);
        }
        else if (IsRegister(address))
        {
            RegisterReached(address);
            if (4 > size && UartFifo != (address & ~3u))
            {
                PendingError ??= $"{(1 == size ? "SB" : "SH")} does nothing at {Hex(address)}{Named((int)address)}: an I/O register takes only a whole word (SW)";
            }
        }
        Accessed(address, size, true, value);
    }

    private void RegisterReached(uint address)
    {
        peripheralReached = true;
        if (ClockBits.TryGetValue(address >> 12, out var clock) && 0 == (Devices.Read32(ClockEnableRegister) >> clock.Bit & 1))
        {
            PendingError ??= $"The peripheral at {Hex(address)}{Named((int)address)} has no clock: set {clock.Name} in SYSTEM_PERIP_CLK_EN0_REG first";
        }
    }

    protected override string? RegisterAt(uint address) => RiscVPeripherals.NameAt(address);

    private bool Sleeping => Devices.Rtc.Sleeping;

    /// <summary>Whether the instruction at an address is the program's, or one that the program wrote into SRAM or RTC
    /// memory.</summary>
    private bool IsProgram(uint address)
    {
        if (Epilogue == address) return true;
        if (IsProgramText((int)address)) return true;
        if (Esp32C3Bus.IramLow <= address && Esp32C3Bus.IramHigh > address)
        {
            int index = SramIndex(address);
            return 0 > index || IsWritten(SramStart + index);
        }
        return Esp32C3Bus.RtcFastLow <= address && Esp32C3Bus.RtcFastHigh > address;
    }

    protected override long MostReplayed => ReplayLimit;

    protected override bool IsBreakInstruction(uint address) => RiscVDebugSupport.IsBreakInstruction(address, ReadQuietly);

    private bool Waits => Sleeping || (Core.Waiting && 0 == Core.InterruptLines);

    protected override string? Astray()
    {
        if (chip.Bus.InterruptsDirty)
        {
            chip.Bus.InterruptsDirty = false;
            Core.SetInterruptLines(Devices.CpuLines());
        }
        uint address = Core.Pc;
        if (Waits || Core.InterruptPending || Core.Waiting) return null;
        bool leaves = LastInstructionAddress is int last && LeavesRamCode(last, (int)address);
        if (IsProgram(address) && !leaves) return null;
        return LastInstructionAddress is int from && 0 < address - from && 4 >= address - from
            ? $"The program ran past its end, to {Hex(address)}: end it with ret, or with a loop, such as here: j here"
            : $"The program went to {Hex(address)}, where it has no instructions";
    }

    protected override StepResult RunOne()
    {
        uint address = Core.Pc;
        bool sleeps = Sleeping, waits = Waits, interrupted = !waits && Core.InterruptPending;
        ranInstruction = !waits && !interrupted;
        Accesses.Clear();
        Cache.Begin();
        filled.Clear();
        uint word = 0;
        ulong ticks;
        long cycles = 0;
        if (waits)
        {
            ticks = Wait();
            last = null;
        }
        else
        {
            if (!Replaying)
            {
                for (int n = 0; 32 > n; ++n) registersBefore[n] = Core.GetX(n);
                word = interrupted ? 0 : WordAt(address);
            }
            cycles = Core.Step();
            if (!interrupted) NoteCacheReads(address);
            ticks = ToReference((ulong)cycles);
        }
        now += ticks;
        pending += ticks;
        chip.Bus.AddTicks(ticks);
        bool registersWritten = peripheralReached;
        if (peripheralReached || pending >= untilDeadline)
        {
            Flush();
        }
        DriveReceiveLines();
        if (registersWritten)
        {
            NotePins(0);
        }
        bool trapped = false;
        if (!waits)
        {
            Core.TryReadCsr(RiscVCpu.Mepc, out uint trapAddress);
            trapped = interrupted || (Core.Pc == TrapTable && address == trapAddress && 0 == (Cause & 0x8000_0000));
            if (!interrupted) LastInstructionAddress = (int)address;
            if (!Replaying)
            {
                last = new LastInstruction((int)address, word, interrupted ? 0 : LengthOf((byte)word), Core.Pc, trapped, cycles);
            }
            if (trapped && UnsetTrapTable == TrapTable)
            {
                PendingError ??= TrapText(address, interrupted);
                Core.Pc = address; // where the program is, not where the chip would go
            }
            AfterAccesses();
        }
        if (Devices.Rtc.ResetRequest is uint cause)
        {
            chip.Reset(cause);
            StartUp(RtcControl.ResetDeepSleep == cause);
            StartFollowing();
            ranInstruction = false;
            Connect();
            NotePins(0);
            return new StepResult(!interrupted && !waits, false);
        }
        // A program goes on when it wakes.
        return new StepResult(!interrupted && !waits, !trapped && !sleeps && AtRest(address, waits));
    }

    private uint TrapTable => Csr(RiscVCpu.Mtvec) & ~3u;

    private uint Cause => Csr(RiscVCpu.Mcause);

    private uint Csr(int number) => Core.TryReadCsr(number, out uint value) ? value : 0;

    private uint WordAt(uint address)
    {
        uint word = 0;
        for (uint k = 0; 4 > k; ++k) word |= (uint)(ReadQuietly(address + k) ?? 0) << (int)(8 * k);
        return 3 == (word & 3) ? word : word & 0xFFFF;
    }

    /// <summary>The reference cycles that the CPU's cycles take at the speed the program has set.</summary>
    private ulong ToReference(ulong cycles)
    {
        ulong hz = Devices.CpuHz;
        if (Esp32C3Peripherals.ReferenceHz == hz) return cycles;
        ulong total = cycles * Esp32C3Peripherals.ReferenceHz + referenceRemainder;
        referenceRemainder = total % hz;
        return total / hz;
    }

    /// <summary>Passes the time of a waiting CPU up to the next thing a peripheral or the serial line has to do, and gives the
    /// reference cycles.</summary>
    private ulong Wait()
    {
        ulong chunk = Math.Clamp(untilDeadline > pending ? untilDeadline - pending : 1, 1, IdleChunk);
        if (NextReceiveLevel is long at && at > Cycles) chunk = Math.Min(chunk, (ulong)(at - Cycles));
        if (!Sleeping)
        {
            idleCycles += (ulong)Core.SkipWait((int)Math.Max(1, chunk * Devices.CpuHz / Esp32C3Peripherals.ReferenceHz));
        }
        return chunk;
    }

    /// <summary>Gives the peripherals the time that has passed.</summary>
    private void Flush()
    {
        chip.Bus.FlushTicks();
        pending = 0;
        peripheralReached = false;
        // Not everything has a deadline: an LED PWM channel's first period, for one, has none, though edges follow it.
        untilDeadline = Math.Min(Devices.CyclesUntilDeadline() ?? LongestUnflushed, LongestUnflushed);
    }

    /// <summary>Whether the program does nothing more: it is in a loop of one instruction, or waits, and no interrupt can
    /// come. After main returns none can: the start-up code's loop turns them off.</summary>
    private bool AtRest(uint address, bool waits)
    {
        uint next = Core.Pc;
        if (Epilogue == next)
        {
            Core.TryWriteCsr(RiscVCpu.Mstatus, Csr(RiscVCpu.Mstatus) & ~InterruptEnableBit);
            return true;
        }
        if (Sleeping) return false;
        if (waits || Core.Waiting) return 0 == Devices.Interrupts.Read(InterruptEnableRegister & 0xFFF);
        return address == next && (0 == (Csr(RiscVCpu.Mstatus) & InterruptEnableBit) || 0 == Devices.Interrupts.Read(InterruptEnableRegister & 0xFFF));
    }

    protected override bool IsFlash(uint address) =>
        (Esp32C3Bus.DbusLow <= address && Esp32C3Bus.DbusHigh > address) || (Esp32C3Bus.IbusLow <= address && Esp32C3Bus.IbusHigh > address);

    /// <summary>What went wrong, for a trap that the program does not handle.</summary>
    private string TrapText(uint address, bool interrupted)
    {
        uint cause = Cause, value = Csr(RiscVCpu.Mtval);
        if (interrupted)
        {
            return $"Interrupt {cause & 31} came, but the program has not set mtvec to its table of traps";
        }
        return (int)cause switch
        {
            RiscVCpu.LoadAccessFault or RiscVCpu.StoreAccessFault when StackFault(value) is { } fault => fault,
            RiscVCpu.LoadAccessFault => $"There is nothing to read at {Hex(value)}: no memory or I/O register has this address",
            RiscVCpu.StoreAccessFault when IsFlash(value) =>
                $"The program cannot write to {Hex(value)}{Named((int)value)}, which is in flash: put a variable in .data or .bss",
            RiscVCpu.StoreAccessFault => $"There is nothing to write to at {Hex(value)}: no memory or I/O register has this address",
            RiscVCpu.IllegalInstruction => $"The ESP32-C3's core does not have the instruction at {Hex(address)}, or the CSR it names",
            RiscVCpu.Breakpoint => $"EBREAK at {Hex(address)}: it stops a program under a debugger, and without one it is a trap that the program does not handle",
            RiscVCpu.LoadAddressMisaligned or RiscVCpu.StoreAddressMisaligned => $"{Hex(value)} is not a multiple of the size of the data there",
            8 or 11 => $"ECALL at {Hex(address)}, and the program has not set mtvec to its table of traps",
            _ => $"The program cannot run an instruction at {Hex(value)}",
        };
    }

    protected override bool UsesStackPointer
    {
        get
        {
            uint word = WordAt((uint)CurrentInstruction);
            if (3 != (word & 3)) word = RiscVCompressed.Decode((ushort)word).Expanded;
            return (word & 0x7F) is 0x03 or 0x23 && StackPointerNumber == (word >> 15 & 31);
        }
    }

    /// <summary>The cycles of 160 MHz since the program started. A program that sets a slower CPU speed takes more of them for
    /// an instruction.</summary>
    public long Cycles => (long)now;

    // ------------------------------------------------------------------ the cache

    /// <summary>The lines that the instruction made the cache read from flash.</summary>
    private readonly List<uint> filled = [];

    public ProcessorCache Cache { get; private set; } = null!; // Restart makes it

    /// <summary>Notes the lines that an instruction came from, and the constants it loaded from flash.</summary>
    private void NoteCacheReads(uint address)
    {
        uint size = (uint)Cache.LineSize;
        void Note(uint from, int length)
        {
            for (uint line = from & ~(size - 1); from + length > line; line += size)
            {
                Cache.Note(Math.Max(from, line), !filled.Remove(line));
            }
        }
        if (IsFlash(address)) Note(address, LengthOf((byte)chip.Bus.Fetch16(address)));
        foreach (var access in Accesses)
        {
            if (!access.Write && IsFlash(access.Address)) Note(access.Address, access.Size);
        }
    }

    // ------------------------------------------------------------------ registers

    public IReadOnlyList<ProcessorRegister> Registers => RegisterList;

    public long ReadRegister(int index) => index switch
    {
        >= 0 and < 32 => Core.GetX(index),
        PcIndex => Core.Pc,
        _ => throw new ArgumentOutOfRangeException(nameof(index)),
    };

    public void WriteRegister(int index, long value)
    {
        if (0 > index || RegisterList.Length <= index)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }
        Change(processor =>
        {
            processor.Define(index);
            if (PcIndex != index)
            {
                processor.Core.SetX(index, (uint)value);
                processor.registersBefore[index] = processor.Core.GetX(index); // not a change of the last instruction
                return;
            }
            processor.Core.Pc = (uint)value & ~1u;
            processor.Revive();
        });
        ClearHistory();
    }

    public int ProgramCounter => (int)Core.Pc;

    // ------------------------------------------------------------------ I/O registers

    public IReadOnlyList<Peripheral> Peripherals => RiscVPeripherals.List;

    /// <summary>The register's value; 0 for the serial port's data register, whose reading takes a byte.</summary>
    public int ReadPeripheral(PeripheralRegister register)
    {
        if (RiscVPeripherals.FirstAddress > register.Address) return (int)Csr(register.Address);
        if (UartFifo == register.Address || RiscVPeripherals.ReadingChanges(register.Address)) return 0;
        if (0 < pending) Flush();
        return (int)Devices.Read32((uint)register.Address);
    }

    public void WritePeripheral(PeripheralRegister register, int value)
    {
        const int InputRegister = 0x6000_403C;
        int changed = InputRegister == register.Address ? ReadPeripheral(register) ^ value : 0;
        Change(processor =>
        {
            if (RiscVPeripherals.FirstAddress > register.Address)
            {
                processor.Core.TryWriteCsr(register.Address, (uint)value);
                return;
            }
            processor.Flush();
            if (InputRegister == register.Address)
            {
                foreach (int pin in RiscVPeripherals.Pins.Where(pin => 0 != (changed >> pin & 1)))
                {
                    processor.DrivePin(pin, 0 != (value >> pin & 1));
                }
            }
            else
            {
                processor.chip.Bus.Write32((uint)register.Address, (uint)value);
            }
            processor.chip.Bus.InterruptsDirty = true;
            processor.Flush();
            processor.NotePins(0);
        });
        ClearHistory();
    }

    // ------------------------------------------------------------------ memory and the stack

    public IReadOnlyList<MemorySpace> MemorySpaces => Spaces;

    public int CodeSpace => 1;

    /// <summary>A byte of memory, or of an I/O register, or null where there is none.</summary>
    private byte? ReadQuietly(uint address)
    {
        try
        {
            return chip.Bus.Read8(address);
        }
        catch (RiscVBusException)
        {
            return null;
        }
    }

    protected override byte? ReadMemory(int address) => ReadQuietly((uint)address);

    public int StackPointer => (int)Core.GetX(StackPointerNumber);

    // ------------------------------------------------------------------ explaining

    public IInstructionReference Reference => RiscVReference.Instance;

    public NextInstruction? Next()
    {
        uint address = Core.Pc;
        if (null == Program || Epilogue == address || !IsProgram(address))
        {
            return null;
        }
        return WrittenMnemonic((int)address, out _) is { } mnemonic ? new NextInstruction((int)address, mnemonic) : null;
    }

    /// <summary>The mnemonic of the instruction at an address: as the source has it, when it is the line's only instruction,
    /// else the instruction's own, with <paramref name="partOf"/> the pseudo-instruction it is a part of.</summary>
    private string? WrittenMnemonic(int address, out string? partOf)
    {
        partOf = null;
        uint word = WordAt((uint)address);
        if (null != Program && Program.LineHolding(address) is { Instruction: { } written } line)
        {
            if (LengthOf((byte)word) == line.Bytes.Count) return written;
            if (!line.Source.Contains(';')) partOf = written;
        }
        return RiscVDisassembler.Disassemble(word, (uint)address) is { } text ? RiscVInstructionHelp.KeyOf(text.Split(' ', '\t')[0]) : null;
    }

    public StepExplanation? ExplainLastStep()
    {
        if (last is not { } step || null != LastError)
        {
            return null;
        }
        if (0 == step.Length)
        {
            return new StepExplanation(step.Address, $"Interrupt {Cause & 31} came. PC goes to {Hex(step.Next)}, its place in mtvec's table; mepc keeps {Hex((uint)step.Address)}, " +
                "where mret goes back to; and interrupts are off (MIE is 0) until then.");
        }
        if (WrittenMnemonic(step.Address, out string? partOf) is not { } mnemonic)
        {
            return null;
        }
        var doc = RiscVInstructionHelp.Docs[mnemonic];
        var text = Explanation(mnemonic, partOf, doc);
        text.Append(step.Trapped ? $" It caused a trap (mcause {Cause}): PC goes to {Hex(step.Next)}, mtvec's address." : Going(doc, (uint)(step.Address + step.Length), step.Next));
        text.Append(Changed(Enumerable.Range(1, 31).Select(n => (RiscVDisassembler.RegisterName(n), registersBefore[n], Core.GetX(n)))));
        text.Append(AccessTexts());
        if (0x73 == (step.Word & 0x7F) && 0 != (step.Word >> 12 & 7))
        {
            int number = (int)(step.Word >> 20);
            text.Append($" {RiscVDisassembler.CsrName(number)} is now {Hex(Csr(number))}.");
        }
        if (!step.Trapped) text.Append(PipelineText(step.Cycles, step.Next != (uint)(step.Address + step.Length), severalFetched: true, flashWaitFrom: 60));
        return new StepExplanation(step.Address, text.ToString());
    }

    // ------------------------------------------------------------------ debugging

    IReadOnlyList<RiscVCpu> IRiscVDebugTarget.DebugCores => [Core];

    byte? IRiscVDebugTarget.DebugRead(uint address) => ReadQuietly(address);

    bool IRiscVDebugTarget.DebugWrite(uint address, byte value)
    {
        int index = SramIndex(address);
        if (0 <= index) SetWritten(SramStart + index, 1);
        return ((IRiscVDebugTarget)chip).DebugWrite(address, value);
    }

    void IRiscVDebugTarget.DebugReset() => ReloadForDebugger();

    void IRiscVDebugTarget.DisableWatchdogs() => ((IRiscVDebugTarget)chip).DisableWatchdogs();
}
