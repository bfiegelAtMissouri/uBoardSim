// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, sections 2.2 (address map), 2.3 (processor subsystem), and 2.4 (Cortex-M0+).

using System.Globalization;
using UBoardSim.Arm;
using UBoardSim.Rp2040;
using XipCache = UBoardSim.Rp2040.Peripherals.XipCache;

namespace UBoardSim.Ucsim.Processors;

/// <summary>
/// The RP2040's core 0 behind <see cref="IProcessor"/>: <see cref="ArmAssembler"/> and uBoardSim's core and peripherals
/// (<see cref="Rp2040Chip"/>) at 125 MHz, with the chip set as the pico-sdk's start-up code leaves it for main: the clocks,
/// the timer's tick, every peripheral out of reset, and the vector table at the start of SRAM.
/// <para>
/// The processor runs a core of its own on the chip's bus, one instruction at a time, while the chip's own two cores sleep. The
/// peripherals get their time when the program reaches one and when one has something to do.
/// </para>
/// Run-time checks stop a program at what a real chip would do silently or answer with a HardFault that the program does not
/// handle: reading SRAM that nothing has written, an address without memory or on the wrong multiple, a peripheral held in reset,
/// an instruction the core does not have, an interrupt without a routine, running past the program, and a stack that grows into the
/// variables or is empty.
/// </summary>
public sealed partial class ArmProcessor : Gnu32Processor<ArmProcessor>, IProcessor, IArmDebugTarget
{
    public const string Id = "cortex-m0plus";

    /// <summary>The option to start with the peripherals in reset, as the chip does.</summary>
    public const string ResetsOption = "peripherals-in-reset";

    /// <summary>How many instructions Step Back runs again at most: about a second's work.</summary>
    public const long ReplayLimit = 10_000_000;

    public const long FrequencyHz = 125_000_000;

    private const ulong PicosecondsPerSecond = 1_000_000_000_000, PicosecondsPerCycle = PicosecondsPerSecond / FrequencyHz;

    private const int FlashSize = 2 << 20;
    private const int ProgramStart = (int)Rp2040Chip.FlashBase, ProgramSize = 1 << 20;
    private const int ConstantsStart = ProgramStart + ProgramSize, ConstantsSize = FlashSize - ProgramSize;
    private const int SramStart = 0x2000_0000, SramEnd = SramStart + (int)Rp2040Bus.SramSize, VectorTableSize = 4 * 48;

    /// <summary>Two loops of one instruction in flash before the program: where main returns to, and where an exception goes
    /// for which the program has no routine.</summary>
    private const uint EndLoop = ProgramStart + 0x1C0, NoHandler = EndLoop + 4;
    private const ushort EndlessLoop = 0xE7FE; // b .

    private const int StackPointerNumber = 13, LinkNumber = 14, PcIndex = 15, MaskIndex = 16, FlagsIndex = 17;
    private const int HardFault = 3, SupervisorCall = 11;

    /// <summary>The most cycles a waiting processor passes in one step, and the most before the peripherals count the time that
    /// has passed.</summary>
    private const ulong IdleChunk = 8000, LongestUnflushed = 8000;

    /// <summary>The program, the constants, and the variables after the vector table.</summary>
    internal static readonly GnuMemoryLayout Layout = new(ProgramStart + 0x200, ProgramStart + ProgramSize - 1,
        ConstantsStart, ConstantsStart + ConstantsSize - 1, SramStart + VectorTableSize, SramEnd - 1);

    public static ProcessorInfo Description { get; } = new(Id, "RP2040 (Cortex-M0+)", "Cortex-M0+ CPU",
        "The 32-bit Arm Cortex-M0+ core of the RP2040.", Available: true);

    private static readonly RegisterBit[] FlagBits =
    [
        new("N", 31, "Negative: bit 31 of the result"), new("Z", 30, "Zero: the result was 0"),
        new("C", 29, "Carry: an addition carried out of bit 31, a subtraction did not borrow, or the last bit shifted out"),
        new("V", 28, "Overflow: the signed result did not fit in 32 bits"),
    ];

    private static readonly ProcessorRegister[] RegisterList =
    [
        .. Enumerable.Range(0, 13).Select(n => new ProcessorRegister($"r{n}", $"r{n}", 32, RegisterRole.Data, [])),
        new("sp", "sp", 32, RegisterRole.StackPointer, []),
        new("lr", "lr", 32, RegisterRole.Data, []),
        new("PC", "PC", 32, RegisterRole.ProgramCounter, []),
        new("PRIMASK", "PRIMASK", 1, RegisterRole.Data, []),
        new("xPSR", "xPSR", 32, RegisterRole.Flags, FlagBits),
    ];

    private static readonly ProcessorModeChoice[] ModeList =
        [new("RP2040", "RP2040", "RP2040: 264 KB of SRAM for variables and the stack, and a program and constants of up to 1 MB each in flash, at 125 MHz.")];

    private static readonly MemorySpace[] Spaces =
    [
        new("data", "Data (SRAM)", SramEnd - SramStart, Start: SramStart),
        new("program", "Program (flash)", ProgramSize, Start: ProgramStart),
        new("constants", "Constants (flash)", ConstantsSize, Start: ConstantsStart),
    ];

    private static readonly ProcessorOption[] OptionList = [new(ResetsOption, "Peripherals start in reset", false)];

    /// <summary>The code of the chip's own two cores: a vector table, and at 8 a loop that waits with interrupts off.</summary>
    private static readonly byte[] SleepingRom = [0, 0x10, 0, 0x20, 9, 0, 0, 0, 0x72, 0xB6, 0x30, 0xBF, 0xFD, 0xE7];

    private readonly uint[] registersBefore = new uint[PcIndex];
    private readonly HashSet<int> literals = [];

    private Rp2040Chip chip = null!; // Restart makes it
    private CortexM0Plus core = null!; // and StartUp this
    private bool startsInReset;
    private int resets;
    private bool coreResetRequested;
    private LastInstruction? last;

    // Time in picoseconds since the start: all of it, what the peripherals have not been given of it, and how long until they next
    // have something to do. Then the CPU's clock, and the remainder of the conversion from its cycles.
    private ulong now, pending, untilDeadline, systemHz, cycleRemainder;

    // What the instruction that runs has done: whether it was fetched, whether it reached a peripheral, the cycles the peripherals have already
    // counted of it, the address that the bus has not answered, and an opcode that the core does not have.
    private bool fetched, registerReached, undefined;
    private ulong countedCycles;
    private uint? unanswered;

    /// <summary>The instruction that ran last, or, with no length, the exception taken.</summary>
    private readonly record struct LastInstruction(int Address, ushort Opcode, int Length, uint Next, int Exception, uint Flags, long Cycles);

    public ArmProcessor() : base(ProgramStart, SramStart, SramEnd, SramStart + VectorTableSize) => StartAgain();

    public ProcessorInfo Info => Description;

    public string AboutText =>
        "An assembler that follows the GNU assembler and the pico-sdk, and a simulator of the RP2040's core 0 at 125 MHz: the Cortex-M0+ with " +
        "its cycles, 264 KB of SRAM, flash through its cache, and the chip's pins, timer, PWM, serial ports, and other peripherals, from uBoardSim. " +
        "The names of the registers come from the pico-sdk (Copyright (c) Raspberry Pi (Trading) Ltd., BSD 3-Clause License).";

    public string SampleProgram => """
        @ Adds the numbers in a table, and sets GPIO15 high if the sum is more than 50.
        #include "hardware/regs/addressmap.h"
        #include "hardware/regs/io_bank0.h"
        #include "hardware/regs/sio.h"

                .syntax unified

                .data
        table:  .byte   3, 14, 15, 9, 26        @ the numbers
                .balign 4
        sum:    .word   0                       @ their sum

                .text
                .global main
                .thumb_func
        main:   ldr     r0, =table              @ r0 points to the table
                movs    r1, #5                  @ how many are left
                movs    r2, #0                  @ the sum so far
        next:   ldrb    r3, [r0]                @ take a number
                adds    r0, #1                  @ and point to the next
                adds    r2, r2, r3
                subs    r1, #1
                bne     next                    @ until none are left
                ldr     r0, =sum
                str     r2, [r0]

                ldr     r0, =IO_BANK0_BASE + IO_BANK0_GPIO15_CTRL_OFFSET
                movs    r1, #5                  @ function 5, SIO: the program sets
                str     r1, [r0]                @ the pin
                ldr     r0, =SIO_BASE
                ldr     r1, =1 << 15            @ GPIO15's bit
                str     r1, [r0, #SIO_GPIO_OE_SET_OFFSET]       @ an output
                cmp     r2, #50
                bls     done
                str     r1, [r0, #SIO_GPIO_OUT_SET_OFFSET]      @ and high
        done:   bx      lr                      @ the program ends

        """;

    // ------------------------------------------------------------------ choices

    public IReadOnlyList<ProcessorModeChoice> Modes => ModeList;

    public override IReadOnlyList<ProcessorOption> Options => OptionList;

    public override bool GetOption(string id) => ResetsOption == id && startsInReset;

    /// <summary>Sets an option. The program starts again, for Step Back runs it from its start as it began.</summary>
    public override void SetOption(string id, bool on)
    {
        if (ResetsOption != id || on == startsInReset) return;
        startsInReset = on;
        ReloadForDebugger();
    }

    // ------------------------------------------------------------------ assembler

    internal static readonly GnuDialect Dialect = new(word => null != ArmInstructionHelp.KeyOf(word), CommentStart: '@');

    private protected override GnuDialect SourceDialect => Dialect;

    private protected override ObjectFiles.ObjectLanguage ObjectLanguage { get; } = new ObjectFiles.ArmObjectLanguage(Layout);

    protected override GnuAssemblyResult AssembleSource(string source) => ArmAssembler.Assemble(source, Layout, ReadFile);

    protected override string? KeyOf(string mnemonic) => ArmInstructionHelp.KeyOf(mnemonic);

    protected override int LengthOf(IReadOnlyList<byte> bytes, int at) => LengthOf((ushort)(bytes[at] | bytes[at + 1] << 8));

    private static int LengthOf(ushort first) => ArmDisassembler.IsWide(first) ? 4 : 2;

    protected override InstructionFacts FactsOf(string instruction, string[] operands, byte[] bytes) => new(
        instruction.StartsWith('B') && instruction is not ("BL" or "BLX" or "BX" or "BICS" or "BKPT") ? LabelIn(operands[^1]) : null,
        instruction is "BL" or "BLX",
        ("BX" == instruction && operands[0].ToLowerInvariant() is "lr" or "r14") || ("POP" == instruction && 0 != (bytes[1] & 1)),
        "LDR" == instruction && LoadsSramAddress(operands[^1]) ? NumericAddress.Pointer : NumericAddress.None,
        ArmInstructionHelp.Docs[instruction].LeastCycles);

    /// <summary>Whether an operand is =number with the number of an address in SRAM.</summary>
    private static bool LoadsSramAddress(string operand) =>
        operand.StartsWith("=0x2", StringComparison.OrdinalIgnoreCase) && uint.TryParse(operand.AsSpan(3), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint address)
        && SramStart <= address && SramEnd > address;

    /// <summary>An instruction's opcode, as the reference shows it: one halfword, or two.</summary>
    internal static string OpcodeText(byte[] code) =>
        string.Join(" ", code.Chunk(2).Select(half => string.Concat(half.Reverse().Select(value => value.ToString("X2", CultureInfo.InvariantCulture)))));

    public IReadOnlyList<MapRegion> MemoryRegions() =>
    [
        new(ProgramStart, ProgramStart + ProgramSize - 1, MapRegionKind.Ram, "Flash, the program", "The program (.text), after the 512 bytes where the pico-sdk has its start-up code. A program can only read flash."),
        new(ConstantsStart, ConstantsStart + ConstantsSize - 1, MapRegionKind.Ram, "Flash, the constants", "Constants (.section .rodata)."),
        new(SramStart, SramStart + VectorTableSize - 1, MapRegionKind.Vectors, "Vector table", "The address of each interrupt's routine, which the start-up code puts there."),
        new(SramStart + VectorTableSize, SramEnd - 1, MapRegionKind.Ram, "SRAM", "Variables from the start, and the stack from the end down."),
        new(0x4000_0000, 0x4006_FFFF, MapRegionKind.Registers, "I/O registers (APB)", "The pins' functions, the timer, PWM, serial ports, and other peripherals."),
        new(0x5000_0000, 0x503F_FFFF, MapRegionKind.Registers, "I/O registers (AHB)", "DMA, USB, and PIO."),
        new(unchecked((int)Rp2040Peripherals.Sio), unchecked((int)Rp2040Peripherals.Sio) + 0xFFF, MapRegionKind.Registers, "SIO", "The pins' levels, and the divider. The core reaches it in 1 cycle."),
        new(unchecked((int)Rp2040Peripherals.SystemControlLow), unchecked((int)Rp2040Peripherals.SystemControlHigh) - 1, MapRegionKind.Registers, "The core's registers", "SysTick and the interrupt controller."),
    ];

    // ------------------------------------------------------------------ starting

    private const uint FlashStart = 0x1000_0000;

    public ProcessorCache Cache { get; private set; } = null!; // Restart makes it

    /// <summary>What a way of a set of the flash cache holds, for <see cref="Cache"/>: a line's two words come one at a time.</summary>
    private (uint Address, string Note)? LineInCache(int set, int way) => chip.Bus.XipCache.LineAt(set, way) is { } line
        ? (FlashStart + line.Offset, line is { First: true, Second: true } ? "" : line.First ? "first word" : "second word") : null;

    /// <summary>A new chip with the program in flash, at the end of its start-up code.</summary>
    protected override void Restart()
    {
        chip = new Rp2040Chip(FlashSize);
        chip.Connections.SerialTerminals[0] = Rp2040.Peripherals.SerialTerminal.InsteadOfPin;
        last = null;
        now = pending = cycleRemainder = 0;
        Cache = new ProcessorCache("the program and its constants", XipCache.Sets, XipCache.Ways, XipCache.LineSize, LineInCache);
        PutInMemory((int)EndLoop, BitConverter.GetBytes(EndlessLoop));
        PutInMemory((int)NoHandler, BitConverter.GetBytes(EndlessLoop));
        PlaceProgram();
        literals.Clear();
        if (null != Program) literals.UnionWith(Native(Program).Literals.Select(literal => literal.Address));
        chip.LoadRom(SleepingRom);
        chip.ConsoleWritten += SerialByteSent;
        StartUp();
        ClearReceiveLines();
        arrivals.Clear();
        StartRecording(PinNumbers.Select(chip.Gpio.Level));
    }

    /// <summary>The registers that the pico-sdk's start-up code sets before main.</summary>
    private static readonly (uint Address, uint Value)[] StartUpSettings =
    [
        (0x4002_4000, 0x00FA_BAA0), // XOSC: on
        (0x4002_8008, 125), (0x4002_800C, 6 << 16 | 2 << 12), (0x4002_8004, 0), // PLL_SYS: 12 MHz × 125 / (6 × 2)
        (0x4002_C008, 100), (0x4002_C00C, 5 << 16 | 5 << 12), (0x4002_C004, 0), // PLL_USB: 12 MHz × 100 / (5 × 5)
        (0x4000_8030, 2), (0x4000_803C, 1), // clk_ref from the crystal, and clk_sys from PLL_SYS
        (0x4000_8048, 1 << 11), (0x4000_8054, 1 << 11), (0x4000_8060, 1 << 11), // clk_peri from clk_sys, clk_usb and clk_adc from PLL_USB
        (0x4000_8070, 1024 << 8), (0x4000_806C, 1 << 11), // clk_rtc
        (Rp2040Peripherals.Watchdog + 0x2C, 1 << 9 | 12), // the tick of 1 MHz
    ];

    /// <summary>The blocks that are out of reset without the pico-sdk's start-up code: the clocks, the flash, and SYSCFG.</summary>
    private const uint NeededBlocks = 1 << 6 | 1 << 9 | 1 << 12 | 1 << 13 | 1 << 18;

    /// <summary>The chip as the pico-sdk's start-up code leaves it for main, and the core at the program's first instruction.
    /// Interrupts are on, and none is enabled.</summary>
    private void StartUp()
    {
        while (!chip.Cores[0].Sleeping || !chip.Cores[1].Sleeping) chip.RunRound();
        resets = chip.ResetCount;
        chip.Bus.XipCache.Looked = (address, hit) => Cache.Note(FlashStart | (address & 0xFF_FFFF), hit);
        coreResetRequested = false;
        // The chip's own core 0 counts the ticks of SysTick's reference clock for this one.
        chip.Cores[0].WriteSystemRegister(Rp2040Peripherals.SysTickReload, TickCounterMask);
        chip.Cores[0].WriteSystemRegister(Rp2040Peripherals.SysTickControl, 1);
        chip.Bus.Write32(0, Rp2040Peripherals.Resets, startsInReset ? ~NeededBlocks : 0);
        foreach (var (address, value) in StartUpSettings) chip.Bus.Write32(0, address, value);
        const uint InputEnable = 1 << 6, Clear = 0x3000;
        for (uint pin = 26; Rp2040Peripherals.PinCount > pin && !startsInReset; ++pin) chip.Bus.Write32(0, Rp2040Peripherals.PadsBank0 + Clear + 4 + 4 * pin, InputEnable);

        StartVariables();
        for (int number = 0; VectorTableSize / 4 > number; ++number)
        {
            long handler = 0 == number ? SramEnd
                : ArmAssembler.HandlerNames.TryGetValue(number, out string? name) && null != Program && Native(Program).Functions.TryGetValue(name, out long routine) ? routine : NoHandler | 1;
            chip.Bus.Write32(0, SramStart + 4 * (uint)number, (uint)handler);
        }
        // The core's own count of cycles times its fetches from flash, since the chip's follows it only where the program or the
        // user looks at a register.
        core = new CortexM0Plus(new ObservingBus(this, new CoreBus(chip.Bus, 0) { Cycle = () => core.Cycles }))
        {
            SysTickCalibration = 0x270F, IoPortMask = 0xF000_0000, IoPortBase = Rp2040Peripherals.Sio, Vtor = SramStart, Sp = SramEnd, Pc = (uint)(Program?.StartAddress ?? ProgramStart),
            SystemResetRequested = () => coreResetRequested = true, UndefinedInstruction = (_, _) => undefined = true,
        };
        core.SetRegister(LinkNumber, EndLoop | 1);
        chip.Bus.Sio.CoreCycles = _ => core.Cycles;
        chip.Gpio.PinChanged = PinChanged;
        MarkTime();
        Flush();
    }

    protected override void PutInMemory(int address, byte[] bytes)
    {
        if (IsFlash((uint)address))
        {
            bytes.CopyTo(chip.Flash.Data, address - ProgramStart);
            return;
        }
        for (int k = 0; bytes.Length > k; ++k) chip.Bus.Write8(0, (uint)(address + k), bytes[k]);
    }

    protected override bool IsFlash(uint address) => ProgramStart <= address && ProgramStart + 0x400_0000 > address;

    // ------------------------------------------------------------------ data accesses

    /// <summary>The core's accesses on their way to the chip's bus.</summary>
    private sealed class ObservingBus(ArmProcessor processor, CoreBus bus) : IArmBus
    {
        public byte Read8(uint address)
        {
            processor.Reading(address, 1);
            byte value = bus.Read8(address);
            processor.Accessed(address, 1, false, value);
            processor.Answered(address);
            return value;
        }

        public ushort Read16(uint address)
        {
            processor.Reading(address, 2);
            ushort value = bus.Read16(address);
            processor.Accessed(address, 2, false, value);
            processor.Answered(address);
            return value;
        }

        public uint Read32(uint address)
        {
            processor.Reading(address, 4);
            uint value = bus.Read32(address);
            processor.Accessed(address, 4, false, value);
            processor.Answered(address);
            return value;
        }

        public void Write8(uint address, byte value)
        {
            processor.Writing(address, 1);
            bus.Write8(address, value);
            processor.Accessed(address, 1, true, value);
            processor.Answered(address);
        }

        public void Write16(uint address, ushort value)
        {
            processor.Writing(address, 2);
            bus.Write16(address, value);
            processor.Accessed(address, 2, true, value);
            processor.Answered(address);
        }

        public void Write32(uint address, uint value)
        {
            processor.Writing(address, 4);
            bus.Write32(address, value);
            processor.Accessed(address, 4, true, value);
            processor.Answered(address);
        }

        public ushort Fetch16(uint address)
        {
            processor.fetched = true;
            return bus.Fetch16(address);
        }

        public int TakeWaitCycles() => bus.TakeWaitCycles();
    }

    protected override bool IsRegister(uint address) => Rp2040Peripherals.IsRegister(address);

    protected override string? RegisterAt(uint address) => Rp2040Peripherals.NameAt(address);

    /// <summary>The address in SRAM's own range of one in it or in the second view of its banks, or null for another.</summary>
    private static uint? InSram(uint address)
    {
        if (SramStart <= address && SramEnd > address) return address;
        const uint Banks = 0x2100_0000, Striped = 0x4_0000, BankSize = 0x1_0000;
        uint offset = address - Banks;
        return Rp2040Bus.SramSize <= offset ? null
            : SramStart + (Striped <= offset ? offset : (offset % BankSize & ~3u) * 4 + offset / BankSize * 4 + (offset & 3));
    }

    private void Reading(uint address, int size)
    {
        unanswered ??= address;
        if (InSram(address) is uint place)
        {
            CheckWritten(address, size, address - place);
        }
        else if (IsRegister(address))
        {
            RegisterReached(address, false);
        }
        else if (Rp2040Bus.RomSize > address)
        {
            PendingError ??= $"Reading {Hex(address)}, in the chip's boot ROM, whose contents uCSim does not have: is an address missing from a register?";
        }
    }

    private void Writing(uint address, int size)
    {
        unanswered ??= address;
        if (InSram(address) is uint place)
        {
            SetWritten((int)place, size);
        }
        else if (IsRegister(address))
        {
            RegisterReached(address, true);
            if (4 > size && !Rp2040Peripherals.TakesPart(address))
            {
                PendingError ??= $"{(1 == size ? "STRB" : "STRH")} writes the {(1 == size ? "byte to all 4 bytes" : "halfword to both halves")} of the I/O register at {Hex(address & ~3u)}{Named((int)address)}: write the whole word with STR";
            }
        }
        else if (IsFlash(address))
        {
            PendingError ??= $"The program cannot write to {Hex(address)}{Named((int)address)}, which is in flash: put a variable in .data or .bss";
        }
        else if (Rp2040Bus.RomSize > address)
        {
            PendingError ??= $"The program cannot write to {Hex(address)}, which is in the chip's boot ROM: is an address missing from a register?";
        }
    }

    /// <summary>Notes that the bus has carried out an access. A fault's own accesses, to the stack, leave the address that
    /// caused it.</summary>
    private void Answered(uint address)
    {
        if (address == unanswered) unanswered = null;
    }

    /// <summary>Gives the peripherals the time up to the cycle in which the access to one of them takes effect: a read of SIO in the
    /// instruction's first cycle, a write there after it, and an access to another after two.</summary>
    private void RegisterReached(uint address, bool write)
    {
        const uint BlockMask = 0xFFFF_C000;
        registerReached = true;
        ulong cycles = Rp2040Peripherals.Sio == (address & BlockMask) ? write ? 1UL : 0 : 2;
        if (countedCycles < cycles)
        {
            Pass(cycles - countedCycles);
            countedCycles = cycles;
        }
        Flush();
        if (Rp2040Peripherals.ResetBits.TryGetValue(address & BlockMask, out var block) && 0 != (chip.Resets.InReset >> block.Bit & 1))
        {
            PendingError ??= $"{block.Name} is still in reset, so {Hex(address)}{Named((int)address)} does not answer: clear RESETS_RESET_{block.Name}_BITS in RESETS_RESET, and wait until RESETS_RESET_DONE has the bit";
        }
    }

    /// <summary>A load or store of one register, whose address an instruction makes from registers.</summary>
    private readonly record struct Operand(uint Address, int Size, bool Write, int Register);

    /// <summary>The load or store that an opcode is, with the address it has now, for one that finds its data by a register
    /// other than sp and pc. Null for another instruction.</summary>
    private Operand? OperandOf(ushort opcode)
    {
        int kind = opcode >> 12, register = opcode & 7, offset = opcode >> 6 & 31;
        uint address = core.GetRegister(opcode >> 3 & 7);
        bool load = 0 != (opcode & 0x800);
        switch (kind)
        {
            case 5: // STR, STRH, STRB, LDRSB, LDR, LDRH, LDRB, and LDRSH with a register for the offset
                int operation = opcode >> 9 & 7;
                return new Operand(address + core.GetRegister(opcode >> 6 & 7), operation switch { 0 or 4 => 4, 1 or 5 or 7 => 2, _ => 1 }, 3 > operation, register);
            case 6: return new Operand(address + (uint)(4 * offset), 4, !load, register);
            case 7: return new Operand(address + (uint)offset, 1, !load, register);
            case 8: return new Operand(address + (uint)(2 * offset), 2, !load, register);
            default: return null;
        }
    }

    protected override bool UsesStackPointer
    {
        get
        {
            if (!fetched) return true; // An exception puts registers on the stack.
            ushort opcode = HalfwordAt((uint)CurrentInstruction);
            return 0x9 == opcode >> 12 || 0xB400 == (opcode & 0xF600);
        }
    }

    // ------------------------------------------------------------------ running

    protected override long MostReplayed => ReplayLimit;

    private const uint TickCounterMask = 0xFF_FFFF;

    private ushort HalfwordAt(uint address)
    {
        try
        {
            return chip.Bus.Read16(0, address);
        }
        catch (ArmBusException)
        {
            return 0;
        }
    }

    protected override bool IsBreakInstruction(uint address) => 0xBE == HalfwordAt(address) >> 8;

    /// <summary>Whether the instruction at an address is the program's, or one that the program wrote into SRAM.</summary>
    private bool IsProgram(uint address) => EndLoop == address || IsProgramText((int)address) || (InSram(address) is uint place && IsWritten((int)place));

    protected override string? Astray()
    {
        uint address = core.Pc;
        if (0 == InstructionCount && null != Program && Native(Program) is { HasMain: true } native && 0 == (native.Functions["main"] & 1))
        {
            return "main has no .thumb_func before it: the start-up code's call to it is a HardFault on the chip";
        }
        if (core.Sleeping) return null;
        if (literals.Contains((int)address))
        {
            return $"The program ran past its end, into the values that ldr = loads, at {Hex(address)}: end it with bx lr, or with a loop, such as here: b here";
        }
        if (IsProgram(address)) return null;
        return LastInstructionAddress is int from && 0 < address - from && 4 >= address - from
            ? $"The program ran past its end, to {Hex(address)}: end it with bx lr, or with a loop, such as here: b here"
            : $"The program went to {Hex(address)}, where it has no instructions";
    }

    protected override StepResult RunOne()
    {
        Accesses.Clear();
        if (core.Sleeping && Wait())
        {
            fetched = false;
            last = null;
            RestartAfterReset();
            return new StepResult(false, !CanBeInterrupted);
        }
        uint address = core.Pc, flags = core.Xpsr;
        int exceptionBefore = core.Ipsr;
        ushort opcode = HalfwordAt(address);
        fetched = registerReached = undefined = false;
        countedCycles = 0;
        unanswered = null;
        if (!Replaying)
        {
            for (int n = 0; PcIndex > n; ++n) registersBefore[n] = core.GetRegister(n);
        }
        // The core answers accesses to its own registers itself.
        var operand = OperandOf(opcode);
        bool ownRegister = operand is { } reached && Rp2040Peripherals.SystemControlLow <= reached.Address && Rp2040Peripherals.SystemControlHigh > reached.Address;
        uint stored = null == operand ? 0 : core.GetRegister(operand.Value.Register);
        if (ownRegister) Flush();

        Cache.Begin();
        ulong cycles = (ulong)core.Step();
        if (cycles > countedCycles) Pass(cycles - countedCycles);

        bool faulted = core.LockedUp || (fetched && HardFault == core.Ipsr && HardFault != exceptionBefore);
        bool called = fetched && SupervisorCall == core.Ipsr && 0xDF == opcode >> 8;
        bool interrupted = !fetched;
        if (ownRegister && fetched && !faulted)
        {
            var access = operand!.Value;
            registerReached = true;
            Accessed(access.Address, access.Size, access.Write, access.Write ? stored : core.GetRegister(access.Register));
        }
        if (registerReached || pending >= untilDeadline) Flush();
        DriveReceiveLines();
        ReceiveBytes();
        if (!interrupted) LastInstructionAddress = (int)address;
        int exception = faulted || called || interrupted ? core.Ipsr : 0;
        returnedFromException = 0 != exceptionBefore && 0 == exception && exceptionBefore != core.Ipsr;
        if (exceptionBefore != core.Ipsr) FollowException(0 != exception);
        if (!Replaying) last = new LastInstruction((int)address, opcode, interrupted ? 0 : LengthOf(opcode), core.Pc, exception, flags, (long)cycles);
        if (0 != exception && WhyNotHandled(exception) is { } reason)
        {
            // The registers as they were at the instruction, not as the chip would go on with them.
            core.Pc = address;
            core.SetRegister(StackPointerNumber, registersBefore[StackPointerNumber]);
            core.SetRegister(LinkNumber, registersBefore[LinkNumber]);
            PendingError ??= faulted ? FaultText(address, opcode) + reason : $"{Rp2040Peripherals.ExceptionName(exception)} came{reason}";
        }
        else if (faulted) fetched = false; // what it accessed is the exception's frame, and its registers are as before
        AfterAccesses();
        RestartAfterReset();
        return new StepResult(!interrupted, 0 == exception && AtRest(address));
    }

    /// <summary>Why the program does not handle the exception just taken, to follow what caused it, or null when it does.</summary>
    private string? WhyNotHandled(int exception)
    {
        if (core.LockedUp) return ", in the routine of a HardFault or on the way to it, so the core has stopped";
        uint routine = chip.Bus.Read32(0, core.Vtor + 4 * (uint)exception);
        string name = ArmAssembler.HandlerNames.GetValueOrDefault(exception, "");
        if ((NoHandler | 1) == routine) return HardFault == exception ? "" : $", but the program has no routine for it: add one with .global {name}, .thumb_func, and the label {name}";
        return 0 == (routine & 1) ? $", but its routine's address in the vector table, {Hex(routine)}, has bit 0 clear: put .thumb_func before {(0 < name.Length ? name : "the routine")}" : null;
    }

    /// <summary>What caused a HardFault.</summary>
    private string FaultText(uint address, ushort opcode)
    {
        if (unanswered is uint place)
        {
            return StackFault(place) ?? $"There is nothing at {Hex(place)}: no memory or I/O register has this address";
        }
        if (0xBE == opcode >> 8) return $"BKPT at {Hex(address)}: it stops a program under a debugger, and without one it is a HardFault that the program does not handle";
        if (0xDF == opcode >> 8) return $"SVC at {Hex(address)} with interrupts off (PRIMASK), or in the routine of an interrupt that comes before it: that is a HardFault";
        if (undefined) return 0xDE == opcode >> 8 ? $"UDF at {Hex(address)}: it is a HardFault that the program does not handle" : $"The Cortex-M0+ does not have the instruction at {Hex(address)}";
        if (OperandOf(opcode) is { } operand && 0 != (operand.Address & (uint)(operand.Size - 1)))
        {
            return $"{Hex(operand.Address)} is not a multiple of {operand.Size}, the size of the data there: on this core that is a HardFault";
        }
        if (0xC == opcode >> 12 && 0 != (core.GetRegister(opcode >> 8 & 7) & 3))
        {
            return $"{Hex(core.GetRegister(opcode >> 8 & 7))} is not a multiple of 4, the size of the data there: on this core that is a HardFault";
        }
        uint? target = 0x47 == opcode >> 8 ? core.GetRegister(opcode >> 3 & 15) : 0xBD == opcode >> 8 && 0 < Accesses.Count ? PoppedPc : null;
        return target is uint even
            ? $"The program branched to {Hex(even)}, whose bit 0 is 0: that is a HardFault. Put .thumb_func before the label the address comes from, or see what changed the return address"
            : $"HardFault at {Hex(address)}";
    }

    /// <summary>The value that a POP has read for PC: the last before the exception put 8 registers on the stack.</summary>
    private uint? PoppedPc => Accesses.FindLast(access => !access.Write && SramStart + VectorTableSize <= access.Address) is { Size: 4 } access ? access.Value : null;

    /// <summary>Whether an interrupt can still come: one is enabled, SysTick's or a peripheral's.</summary>
    private bool CanBeInterrupted =>
        0 != core.ReadSystemRegister(Rp2040Peripherals.InterruptEnable) || 3 == (core.SysTickControl & 3);

    /// <summary>Whether the program does nothing more: it is in a loop of one instruction, or waits, and no interrupt can come.
    /// After main returns none can.</summary>
    private bool AtRest(uint address)
    {
        if (EndLoop == core.Pc)
        {
            core.Primask = true;
            return true;
        }
        return core.Sleeping ? !CanBeInterrupted : address == core.Pc && (core.Primask || !CanBeInterrupted);
    }

    /// <summary>Runs the start-up code again after the program or the watchdog has reset the chip.</summary>
    private void RestartAfterReset()
    {
        if (coreResetRequested) chip.Reset();
        if (chip.ResetCount == resets) return;
        StartUp();
        StartFollowing();
        fetched = false;
    }

    /// <summary>The cycles of 125 MHz since the program started. A program that sets another speed for the CPU takes more or fewer
    /// of them for an instruction.</summary>
    public long Cycles => (long)(now / PicosecondsPerCycle);

    // ------------------------------------------------------------------ registers

    public IReadOnlyList<ProcessorRegister> Registers => RegisterList;

    public long ReadRegister(int index) => index switch
    {
        >= 0 and <= PcIndex => core.GetRegister(index),
        MaskIndex => core.Primask ? 1 : 0,
        FlagsIndex => core.Xpsr,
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
            switch (index)
            {
                case PcIndex:
                    processor.core.Pc = (uint)value;
                    processor.Revive();
                    break;
                case MaskIndex: processor.core.Primask = 0 != (value & 1); break;
                case FlagsIndex: processor.core.SetXpsrFlags((uint)value); break;
                default:
                    processor.core.SetRegister(index, (uint)value);
                    processor.registersBefore[index] = processor.core.GetRegister(index); // not a change of the last instruction
                    break;
            }
        });
        ClearHistory();
    }

    public int ProgramCounter => (int)core.Pc;

    // ------------------------------------------------------------------ I/O registers

    public IReadOnlyList<Peripheral> Peripherals => Rp2040Peripherals.List;

    /// <summary>The register's value; 0 for one whose reading changes something, such as the serial port's data
    /// register.</summary>
    public int ReadPeripheral(PeripheralRegister register)
    {
        if (0 < pending) Flush();
        return (int)ReadQuietly((uint)register.Address);
    }

    private uint ReadQuietly(uint address)
    {
        if (Rp2040Peripherals.SysTickControl == address) return core.SysTickControl;
        if (Rp2040Peripherals.SystemControlLow <= address && Rp2040Peripherals.SystemControlHigh > address) return core.ReadSystemRegister(address);
        return Rp2040Peripherals.ReadingChanges(address) ? 0 : chip.Bus.Read32(0, address);
    }

    public void WritePeripheral(PeripheralRegister register, int value)
    {
        uint address = (uint)register.Address;
        int changed = Rp2040Peripherals.GpioIn == address ? ReadPeripheral(register) ^ value : 0;
        Change(processor =>
        {
            processor.Flush();
            if (Rp2040Peripherals.GpioIn == address)
            {
                foreach (int pin in PinNumbers.Where(pin => 0 != (changed >> pin & 1))) processor.DrivePin(pin, 0 != (value >> pin & 1));
            }
            else
            {
                processor.WriteWord(address, (uint)value);
            }
            processor.Flush();
        });
        ClearHistory();
    }

    private void WriteWord(uint address, uint value)
    {
        if (Rp2040Peripherals.SystemControlLow <= address && Rp2040Peripherals.SystemControlHigh > address) core.WriteSystemRegister(address, value);
        else chip.Bus.Write32(0, address, value);
    }

    // ------------------------------------------------------------------ memory and the stack

    public IReadOnlyList<MemorySpace> MemorySpaces => Spaces;

    public int CodeSpace => 1;

    protected override byte? ReadMemory(int address)
    {
        try
        {
            return chip.Bus.Read8(0, (uint)address);
        }
        catch (ArmBusException)
        {
            return null;
        }
    }

    public int StackPointer => (int)core.Sp;

    // ------------------------------------------------------------------ explaining

    public IInstructionReference Reference => ArmReference.Instance;

    public NextInstruction? Next()
    {
        uint address = core.Pc;
        if (null == Program || EndLoop == address || !IsProgram(address))
        {
            return null;
        }
        return WrittenMnemonic((int)address, HalfwordAt(address)) is { } mnemonic ? new NextInstruction((int)address, mnemonic) : null;
    }

    /// <summary>The mnemonic of the instruction at an address, as the source has it if a line of its own does, else the core's
    /// own.</summary>
    private string? WrittenMnemonic(int address, ushort opcode)
    {
        if (null != Program && Program.LineHolding(address) is { Instruction: { } written } line && LengthOf(opcode) == line.Bytes.Count) return written;
        return ArmDisassembler.Disassemble(opcode, HalfwordAt((uint)address + 2), (uint)address) is { } text ? ArmInstructionHelp.KeyOf(text.Split(' ', '\t')[0]) : null;
    }

    public StepExplanation? ExplainLastStep()
    {
        if (last is not { } step || null != LastError)
        {
            return null;
        }
        string went = 0 == step.Exception ? "" : $"r0 to r3, r12, lr, the address to go back to, and xPSR go on the stack; PC goes to {Hex(step.Next)}, the address of {ArmAssembler.HandlerNames.GetValueOrDefault(step.Exception, "the routine")} in the vector table; " +
            $"and lr is {Hex(core.Lr)}, with which bx lr goes back.";
        if (0 == step.Length)
        {
            return new StepExplanation(step.Address, $"{Rp2040Peripherals.ExceptionName(step.Exception)} came before the instruction at {Hex((uint)step.Address)}. {went}");
        }
        if (WrittenMnemonic(step.Address, step.Opcode) is not { } mnemonic)
        {
            return null;
        }
        var doc = ArmInstructionHelp.Docs[mnemonic];
        var text = Explanation(mnemonic, null, doc);
        if (0 != step.Exception)
        {
            return new StepExplanation(step.Address, text.Append($" It caused {Rp2040Peripherals.ExceptionName(step.Exception)}: {went}").ToString());
        }
        text.Append(Going(doc, (uint)(step.Address + step.Length), step.Next));
        text.Append(Changed(Enumerable.Range(0, PcIndex).Select(n => (ArmDisassembler.RegisterName(n), registersBefore[n], core.GetRegister(n)))));
        text.Append(AccessTexts());
        uint now = core.Xpsr;
        if (doc.Flags.Any(flag => '-' != flag)) text.Append($" Flags: {string.Join(", ", FlagBits.Select(bit => $"{bit.Name} {now >> bit.Position & 1}"))}.");
        else if (0 != ((step.Flags ^ now) & 0xF000_0000)) text.Append(" The flags came back from the stack, or were written.");
        text.Append(PipelineText(step.Cycles, step.Next != (uint)(step.Address + step.Length), flashWaitFrom: 30));
        return new StepExplanation(step.Address, text.ToString());
    }

    // ------------------------------------------------------------------ debugging

    uint IArmDebugTarget.GetRegister(int core, int index) => this.core.GetRegister(index);

    void IArmDebugTarget.SetRegister(int core, int index, uint value) => this.core.SetRegister(index, value);

    uint IArmDebugTarget.GetXpsr(int core) => this.core.Xpsr;

    void IArmDebugTarget.SetXpsrFlags(int core, uint value) => this.core.SetXpsrFlags(value);

    byte? IArmDebugTarget.DebugRead(uint address) =>
        IsRegister(address) ? (byte)(ReadQuietly(address & ~3u) >> (int)(8 * (address & 3))) : ReadMemory((int)address);

    bool IArmDebugTarget.DebugWrite(uint address, byte value)
    {
        if (IsRegister(address)) return ((IArmDebugTarget)chip).DebugWrite(address, value);
        if (null == ReadMemory((int)address)) return false;
        PutInMemory((int)address, [value]);
        if (InSram(address) is uint place) SetWritten((int)place, 1);
        return true;
    }

    void IArmDebugTarget.DebugReset() => ReloadForDebugger();
}
