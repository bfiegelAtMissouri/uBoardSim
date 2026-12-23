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
/// instructions, as <see cref="AvrProcessor"/> does. The processor runs the core itself, one instruction at a time, and
/// gives the peripherals their time when the program reaches one and when one has something to do.
/// </para>
/// Run-time checks stop a program at what a real chip would do silently or answer with a trap that the program does not
/// handle: reading SRAM that nothing has written, an address without memory, an instruction the core does not have, running
/// past the program, a stack that grows into the variables or is empty, and an I/O register whose peripheral has no clock.
/// </summary>
public sealed partial class RiscVProcessor : IProcessor, IRiscVDebugTarget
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

    /// <summary>mtvec before the program sets it: a trap to there is one the program does not handle.</summary>
    private const uint UnsetTrapTable = (uint)RtcStart;
    private const uint TrapTableSize = 4 * 32;

    private const int PcIndex = 32, StackPointerNumber = 2;
    private const uint InterruptEnableRegister = 0x600C_2104, UartFifo = 0x6000_0000, ClockEnableRegister = 0x600C_0010;
    private const uint InterruptEnableBit = 1u << 3; // MIE of mstatus

    /// <summary>The most reference cycles a waiting processor passes in one step.</summary>
    private const ulong IdleChunk = 8000;

    /// <summary>The most reference cycles before the peripherals count the time that has passed.</summary>
    private const ulong LongestUnflushed = 8000;

    /// <summary>The program after the hidden loop, the constants on flash pages of their own (one MMU table maps both
    /// windows), and the variables from the start of SRAM.</summary>
    internal static readonly RiscVMemoryLayout Layout = new(ProgramStart + 0x20, ProgramStart + ProgramSize - 1,
        ConstantsStart, ConstantsStart + ConstantsSize - 1, SramStart, SramEnd - 1);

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
    ];

    /// <summary>The peripherals whose clocks a program turns on, by the upper bits of their addresses, with the bit of
    /// SYSTEM_PERIP_CLK_EN0_REG.</summary>
    private static readonly Dictionary<uint, (int Bit, string Name)> ClockBits = new()
    {
        [0x60000] = (2, "SYSTEM_UART_CLK_EN"), [0x60010] = (5, "SYSTEM_UART1_CLK_EN"), [0x60024] = (6, "SYSTEM_SPI2_CLK_EN"),
        [0x60013] = (7, "SYSTEM_I2C_EXT0_CLK_EN"), [0x60016] = (9, "SYSTEM_RMT_CLK_EN"), [0x60019] = (11, "SYSTEM_LEDC_CLK_EN"),
        [0x6001F] = (13, "SYSTEM_TIMERGROUP_CLK_EN"), [0x60020] = (15, "SYSTEM_TIMERGROUP1_CLK_EN"),
    };

    private readonly HashSet<int> breakpoints = [];
    private readonly List<(long Before, Action<RiscVProcessor> Change)> changes = [];
    private readonly List<DataAccess> accesses = [];
    private readonly uint[] registersBefore = new uint[32];

    private Esp32C3 chip = null!; // Restart makes it
    private AssembledProgram? program;
    private readonly bool[] written = new bool[SramEnd - SramStart];
    private bool[] inProgram = [];
    private int variablesEnd = SramStart;
    private long historyStart;
    private bool replaying, ended, peripheralReached;
    private string? pendingError;
    private int currentInstruction;
    private LastInstruction? last;

    // Time in reference cycles since the start, what the peripherals have not been given of it, when they next have something
    // to do, the remainder of the conversion from the CPU's cycles, and the CPU's cycles spent waiting.
    private ulong now, pending, untilDeadline, referenceRemainder, idleCycles;

    /// <summary>A load or store the program made.</summary>
    private readonly record struct DataAccess(uint Address, int Size, bool Write, uint Value);

    /// <summary>The instruction that ran last, or, with no bytes, the interrupt taken.</summary>
    private readonly record struct LastInstruction(int Address, uint Word, int Length, uint Next, bool Trapped);

    public RiscVProcessor()
    {
        Execution = new CoreExecutionControl(1, address => RiscVDebugSupport.IsBreakInstruction(address, ReadQuietly));
        Restart();
    }

    private RiscVCpu Core => chip.Core;

    private Esp32C3Peripherals Devices => chip.Bus.Peripherals;

    private static RiscVAssemblyResult Native(AssembledProgram program) => (RiscVAssemblyResult)program.Native;

    public ProcessorInfo Info => Description;

    public string AboutText =>
        "An assembler that follows the GNU assembler and ESP-IDF, and a simulator of the ESP32-C3 at 160 MHz: the RISC-V core " +
        "with the cycles measured on a real chip, 400 KB of SRAM, flash through its cache, and the chip's pins, timers, LED PWM " +
        "controller, serial ports, and other peripherals, from uBoardSim. The names of the registers come from ESP-IDF " +
        "(Copyright Espressif Systems (Shanghai) CO LTD, Apache License 2.0).";

    public string HexPrefix => "0x";

    public bool LittleEndian => true;

    public string VariablesNote => $"The labels in .data and .bss. A table shows one row per element (up to {MostElements}). Edit a value in place; Add watches any address.";

    public string EndedText => "The program ended.";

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

    public int ModeIndex { get => 0; set { } }

    public IReadOnlyList<ProcessorOption> Options => [];

    public bool GetOption(string id) => false;

    public void SetOption(string id, bool on)
    {
    }

    // ------------------------------------------------------------------ assembler

    internal static readonly GnuDialect Dialect = new(word => null != RiscVInstructionHelp.KeyOf(word), SemicolonSeparates: true);

    public AssembledProgram Assemble(string source)
    {
        var result = RiscVAssembler.Assemble(source, Layout);
        var messagesOf = result.Messages.ToLookup(message => message.LineNumber);
        var fieldsOf = GnuSourceLine.Split(result.Listing.Select(line => line.Source).ToArray(), Dialect);
        var lines = new List<ProgramLine>(result.Listing.Count);
        var lineOfAddress = new Dictionary<int, int>();
        for (int i = 0; result.Listing.Count > i; ++i)
        {
            var listed = result.Listing[i];
            var fields = fieldsOf[i];
            var messages = messagesOf[listed.Line].ToArray();
            string? mnemonic = null != fields.Mnemonic && RiscVSection.Text == listed.Section && 0 < listed.Bytes.Length ? RiscVInstructionHelp.KeyOf(fields.Mnemonic) : null;
            if (null != mnemonic)
            {
                // A pseudo-instruction can be two instructions, and a line can hold several statements.
                for (int k = 0; listed.Bytes.Length > k; k += LengthOf(listed.Bytes[k]))
                {
                    lineOfAddress.TryAdd(listed.Address + k, listed.Line);
                }
            }
            string[] operands = fields.Operand.Split(',', StringSplitOptions.TrimEntries);
            lines.Add(new ProgramLine
            {
                LineNumber = listed.Line,
                Source = listed.Source,
                Address = 0 < listed.Bytes.Length || null != fields.Label ? listed.Address : null,
                Bytes = listed.Bytes,
                IsInstruction = null != mnemonic,
                Label = fields.Label,
                Mnemonic = fields.Mnemonic,
                OperandText = fields.Operand,
                Comment = fields.Comment,
                Instruction = mnemonic,
                JumpTarget = JumpTarget(mnemonic, operands[^1]),
                IsCall = mnemonic is "CALL" || (mnemonic is "JAL" or "JALR" && !(1 < operands.Length && operands[0] is "zero" or "x0")),
                NumericAddress = mnemonic is "LI" or "LUI" && 0 < operands[^1].Length && char.IsAsciiDigit(operands[^1][0]) && LoadsSramAddress(listed.Bytes)
                    ? NumericAddress.Pointer : NumericAddress.None,
                Cycles = null != mnemonic ? RiscVInstructionHelp.Docs[mnemonic].LeastCycles : null,
                Messages = messages,
                Fields = fields.Fields(messages),
            });
        }
        var image = new Dictionary<int, byte>();
        foreach (var block in result.Blocks)
        {
            for (int k = 0; block.Bytes.Length > k; ++k)
            {
                image[block.Address + k] = block.Bytes[k];
            }
        }
        return new AssembledProgram
        {
            Lines = lines,
            Symbols = result.Symbols.ToDictionary(symbol => symbol.Key, symbol => (int)symbol.Value),
            Variables = Variables(result, lines),
            DataSizes = result.Variables.GroupBy(variable => variable.Name).ToDictionary(group => group.Key, group => group.First().Size),
            Image = image,
            StartAddress = result.Start,
            LineOfAddress = lineOfAddress,
            Native = result,
        };
    }

    /// <summary>The length of the instruction whose first byte is <paramref name="first"/>.</summary>
    private static int LengthOf(byte first) => 3 == (first & 3) ? 4 : 2;

    /// <summary>Whether the first instruction of a line is a LUI of an address in SRAM.</summary>
    private static bool LoadsSramAddress(byte[] bytes) =>
        4 <= bytes.Length && 0x37 == (bytes[0] & 0x7F) && SramStart >> 16 <= (bytes[2] | bytes[3] << 8) && SramEnd >> 16 > (bytes[2] | bytes[3] << 8);

    private static string? JumpTarget(string? mnemonic, string target) =>
        null != mnemonic && ("J" == mnemonic || "TAIL" == mnemonic || (mnemonic.StartsWith('B') && 2 < mnemonic.Length))
        && 0 < target.Length && target.All(Avr.ExpressionEvaluator.IsSymbolChar) && Avr.ExpressionEvaluator.IsSymbolStart(target[0]) && "." != target ? target : null;

    /// <summary>At most this many elements of a table are listed.</summary>
    private const int MostElements = 16;

    /// <summary>The variables in SRAM as Variable Watch lists them: each element of a table on a row of its own, as large as
    /// its directive makes it.</summary>
    private static List<WatchVariable> Variables(RiscVAssemblyResult result, List<ProgramLine> lines)
    {
        var watched = new List<WatchVariable>();
        foreach (var variable in result.Variables.Where(variable => RiscVSection.ReadOnly != variable.Section && 0 < variable.Size))
        {
            int index = lines.FindIndex(line => variable.Name == line.Label);
            string directive = "";
            for (int i = Math.Max(0, index); 0 <= index && lines.Count > i && 0 == directive.Length; ++i)
            {
                directive = lines[i].Mnemonic?.ToLowerInvariant() ?? "";
            }
            int size = directive switch
            {
                ".word" or ".long" or ".int" or ".4byte" or ".dword" or ".quad" or ".8byte" => 4,
                ".half" or ".short" or ".hword" or ".2byte" => 2,
                ".byte" or ".ascii" or ".asciz" or ".string" => 1,
                _ => variable.Size is 2 or 4 ? variable.Size : 1,
            };
            // What aligns the next variable is not part of this one.
            var padding = 0 > index ? null : lines.Skip(index + 1).TakeWhile(line => string.IsNullOrEmpty(line.Label))
                .FirstOrDefault(line => line.Mnemonic?.ToLowerInvariant() is ".balign" or ".align" or ".p2align" && line.Address > variable.Address);
            int length = padding?.Address - variable.Address ?? variable.Size;
            int count = Math.Min(MostElements, Math.Max(1, Math.Min(length, variable.Size) / size));
            for (int k = 0; count > k; ++k)
            {
                watched.Add(new WatchVariable(0 == k ? variable.Name : $"{variable.Name}+{k * size}", variable.Address + k * size, size, directive));
            }
        }
        return watched;
    }

    /// <summary>The bytes the List View shows on a row; a longer line goes on in rows below it.</summary>
    private const int BytesPerRow = 4;

    public IReadOnlyList<ListingRow> Listing(AssembledProgram program, string fileName, int tabWidth) => GnuListing.Rows(program, BytesPerRow, 8, tabWidth);

    public string ListingText(AssembledProgram program, string fileName) => GnuListing.Text(Listing(program, fileName, 8));

    public string? ObjectText(AssembledProgram program) => program.Success ? RiscVAssembler.ToIntelHex(Native(program).Blocks) : null;

    public string ObjectExtension => ".hex";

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
        new(SramStart, SramEnd - 1, MapRegionKind.Ram, "SRAM", "384 KB: variables from the start, and the stack from the end down."),
        new((int)Esp32C3Bus.IramLow, (int)Esp32C3Bus.IramHigh - 1, MapRegionKind.Ram, "SRAM, as code", "16 KB more, and the same 384 KB from 0x40380000. A program can run code that it writes there."),
        new(ProgramStart, ProgramStart + ProgramSize - 1, MapRegionKind.Ram, "Flash, as code", "The program (.text)."),
        new(RtcStart, RtcStart + RtcSize - 1, MapRegionKind.Ram, "RTC memory", "8 KB that keep their values in deep sleep."),
        new((int)Esp32C3Peripherals.Base, (int)Esp32C3Peripherals.End - 1, MapRegionKind.Registers, "I/O registers", "The pins, timers, serial ports, and other peripherals. They take whole words."),
    ];

    public IReadOnlyList<MapBlock> ProgramBlocks(AssembledProgram program)
    {
        var native = Native(program);
        int LineAt(int address) => program.Lines.FirstOrDefault(line => address == line.Address && 0 < line.Bytes.Count)?.LineNumber ?? 1;
        return native.Blocks.Where(block => ProgramStart <= block.Address && ProgramStart + ProgramSize > block.Address && 0 < block.Bytes.Length)
            .Select(block => new MapBlock(block.Address, block.Address + block.Bytes.Length - 1, true, true, LineAt(block.Address), false))
            .Concat(native.Variables.Where(variable => 0 < variable.Size).Select(variable => new MapBlock(variable.Address, variable.Address + variable.Size - 1, false, true,
                program.Lines.FirstOrDefault(line => variable.Name == line.Label)?.LineNumber ?? 1, RiscVSection.Bss == variable.Section))).ToArray();
    }

    // ------------------------------------------------------------------ running

    public AssembledProgram? Program => program;

    public void Load(AssembledProgram program, bool isReset = false)
    {
        this.program = program;
        changes.Clear();
        historyStart = 0;
        Restart();
    }

    /// <summary>A new chip with the program in flash, at the end of its start-up code.</summary>
    private void Restart()
    {
        chip = new Esp32C3(FlashSize);
        Array.Clear(written);
        InstructionCount = 0;
        LastError = null;
        LastInstructionAddress = null;
        last = null;
        ended = false;
        pendingError = null;
        now = pending = referenceRemainder = idleCycles = 0;
        inProgram = [];
        variablesEnd = SramStart;
        frames.Clear();
        chip.Bus.Flash[0] = EndlessLoop & 0xFF;
        chip.Bus.Flash[1] = EndlessLoop >> 8;
        if (null != program)
        {
            var native = Native(program);
            variablesEnd = native.VariablesEnd;
            foreach (var block in native.Blocks)
            {
                if (SramStart <= block.Address && SramEnd > block.Address) continue; // the start-up code copies them
                block.Bytes.CopyTo(chip.Bus.Flash, FlashOffset(block.Address));
                if (ProgramStart > block.Address) continue;
                int end = block.Address - ProgramStart + block.Bytes.Length;
                if (inProgram.Length < end) Array.Resize(ref inProgram, end);
                Array.Fill(inProgram, true, block.Address - ProgramStart, block.Bytes.Length);
            }
        }
        Core.Bus = new ObservingBus(this, chip.Bus);
        StartUp();
        Record();
    }

    private static int FlashOffset(int address) => address & (int)(Esp32C3Bus.IbusHigh - Esp32C3Bus.IbusLow - 1);

    /// <summary>The chip as ESP-IDF's start-up code leaves it for the program: its registers as read after it on a program that
    /// ESP-IDF built, .data's values in SRAM, .bss cleared, and the CPU at the program's first instruction. Interrupts are off,
    /// and no trap table is set.</summary>
    private void StartUp()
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
        if (null != program)
        {
            var native = Native(program);
            foreach (var block in native.Blocks.Where(block => SramStart <= block.Address && SramEnd > block.Address))
            {
                bus.Load((uint)block.Address, block.Bytes);
            }
            foreach (var variable in native.Variables.Where(variable => RiscVSection.Bss == variable.Section))
            {
                bus.Load((uint)variable.Address, new byte[variable.Size]);
            }
            Array.Fill(written, true, 0, variablesEnd - SramStart);
        }
        Core.CustomCsrs = new Esp32C3CoreCsrs(() => Core.Cycles - idleCycles);
        Core.TryWriteCsr(CycleEvents, 1);
        Core.TryWriteCsr(CycleControl, 1);
        Core.TryWriteCsr(RiscVCpu.Mtvec, UnsetTrapTable);
        Core.SetX(1, Epilogue);
        Core.SetX(StackPointerNumber, SramEnd);
        Core.SetX(3, SramStart + 0x800);
        Core.Pc = (uint)(program?.StartAddress ?? ProgramStart);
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

    private static bool IsRegister(uint address) => Esp32C3Peripherals.Base <= address && Esp32C3Peripherals.End > address;

    /// <summary>The index in <see cref="written"/> of an address of SRAM, from either of its buses; -1 for another.</summary>
    private static int SramIndex(uint address)
    {
        if (SramStart <= address && SramEnd > address) return (int)(address - SramStart);
        const uint CodeStart = Esp32C3Bus.IramHigh - (SramEnd - SramStart);
        return CodeStart <= address && Esp32C3Bus.IramHigh > address ? (int)(address - CodeStart) : -1;
    }

    private void Reading(uint address, int size)
    {
        if (0 <= SramIndex(address))
        {
            for (int k = 0; size > k; ++k)
            {
                int index = SramIndex(address + (uint)k);
                if (0 <= index && !written[index])
                {
                    pendingError ??= UsesStackPointer && address >= Core.GetX(StackPointerNumber)
                        ? $"Reading from uninitialized memory at {Hex(address)}: nothing has been stored in this place of the stack"
                        : $"Reading from uninitialized memory at {Hex(address)}{Named((int)address)}";
                    break;
                }
            }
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
            Array.Fill(written, true, first, Math.Min(size, written.Length - first));
        }
        else if (IsRegister(address))
        {
            RegisterReached(address);
            if (4 > size && UartFifo != (address & ~3u))
            {
                pendingError ??= $"{(1 == size ? "SB" : "SH")} does nothing at {Hex(address)}{Named((int)address)}: an I/O register takes only a whole word (SW)";
            }
        }
        Accessed(address, size, true, value);
    }

    private void RegisterReached(uint address)
    {
        peripheralReached = true;
        if (ClockBits.TryGetValue(address >> 12, out var clock) && 0 == (Devices.Read32(ClockEnableRegister) >> clock.Bit & 1))
        {
            pendingError ??= $"The peripheral at {Hex(address)}{Named((int)address)} has no clock: set {clock.Name} in SYSTEM_PERIP_CLK_EN0_REG first";
        }
    }

    private void Accessed(uint address, int size, bool write, uint value)
    {
        accesses.Add(new DataAccess(address, size, write, value));
        if (replaying) return;
        if (Execution.HasWatches) Execution.Accessed(0, address, size, write);
        AccessObserver?.Invoke(currentInstruction, (int)address, write);
    }

    /// <summary>The name of the variable or I/O register at an address, in parentheses, or "".</summary>
    private string Named(int address)
    {
        if (null != program && Native(program).Variables.FirstOrDefault(variable => variable.Address <= address && variable.Address + variable.Size > address) is { } found)
        {
            return $" ({found.Name}{(address == found.Address ? "" : $"+{address - found.Address}")})";
        }
        return RiscVPeripherals.NameAt((uint)address) is { } name ? $" ({name})" : "";
    }

    private static string Hex(uint value, int digits = 8) => "0x" + value.ToString("X" + digits, CultureInfo.InvariantCulture);

    public IReadOnlyList<int> UnmappedProgramBytes => [];

    public string? UnmappedProgramWarning => null;

    private bool Sleeping => Devices.Rtc.Sleeping;

    /// <summary>Whether the instruction at an address is the program's, or one that the program wrote into SRAM or RTC
    /// memory.</summary>
    private bool IsProgram(uint address)
    {
        if (Epilogue == address) return true;
        uint offset = address - ProgramStart;
        if (inProgram.Length > offset) return inProgram[offset];
        if (Esp32C3Bus.IramLow <= address && Esp32C3Bus.IramHigh > address)
        {
            int index = SramIndex(address);
            return 0 > index || written[index];
        }
        return Esp32C3Bus.RtcFastLow <= address && Esp32C3Bus.RtcFastHigh > address;
    }

    public RunOutcome Step()
    {
        if (null == program)
        {
            return RunOutcome.NotLoaded;
        }
        if (ended)
        {
            return RunOutcome.Stopped;
        }
        if (null != LastError)
        {
            return RunOutcome.Error;
        }
        uint address = Core.Pc;
        if (!replaying && Execution.HaltBefore(0, address))
        {
            return RunOutcome.Halted;
        }
        if (chip.Bus.InterruptsDirty)
        {
            chip.Bus.InterruptsDirty = false;
            Core.SetInterruptLines(Devices.CpuLines());
        }
        bool waits = Sleeping || (Core.Waiting && 0 == Core.InterruptLines);
        bool interrupted = !waits && Core.InterruptPending;
        if (!waits && !interrupted && !Core.Waiting && !IsProgram(address))
        {
            LastError = LastInstructionAddress is int from && 0 < address - from && 4 >= address - from
                ? $"The program ran past its end, to {Hex(address)}: end it with ret, or with a loop, such as here: j here"
                : $"The program went to {Hex(address)}, where it has no instructions";
            return RunOutcome.Error;
        }
        accesses.Clear();
        uint word = 0;
        ulong ticks;
        if (waits)
        {
            ticks = Wait();
            last = null;
        }
        else
        {
            currentInstruction = (int)address;
            if (!replaying)
            {
                for (int n = 0; 32 > n; ++n) registersBefore[n] = Core.GetX(n);
                word = interrupted ? 0 : WordAt(address);
            }
            ticks = ToReference((ulong)Core.Step());
        }
        now += ticks;
        pending += ticks;
        chip.Bus.AddTicks(ticks);
        bool registersWritten = peripheralReached;
        if (peripheralReached || pending >= untilDeadline)
        {
            Flush();
        }
        DriveFrames();
        if (registersWritten)
        {
            NotePins(0);
        }
        ++InstructionCount;
        bool trapped = false;
        if (!waits)
        {
            Core.TryReadCsr(RiscVCpu.Mepc, out uint trapAddress);
            trapped = interrupted || (Core.Pc == TrapTable && address == trapAddress && 0 == (Cause & 0x8000_0000));
            if (!interrupted) LastInstructionAddress = (int)address;
            if (!replaying)
            {
                last = new LastInstruction((int)address, word, interrupted ? 0 : LengthOf((byte)word), Core.Pc, trapped);
            }
            if (trapped && UnsetTrapTable == TrapTable)
            {
                pendingError ??= TrapText(address, interrupted);
                Core.Pc = address; // where the program is, not where the chip would go
            }
            CheckStack();
        }
        if (Devices.Rtc.ResetRequest is uint cause)
        {
            chip.Reset(cause);
            StartUp();
            Connect();
            NotePins(0);
        }
        if (!replaying)
        {
            Execution.AfterStep(0);
        }
        if (null != pendingError)
        {
            LastError = pendingError;
            return RunOutcome.Error;
        }
        if (!trapped && AtRest(address, waits) && !(PeripheralsRunOn && PeripheralsActive))
        {
            ended = true;
            return RunOutcome.Stopped;
        }
        if (replaying)
        {
            return RunOutcome.Running;
        }
        if (!interrupted && !waits && breakpoints.Contains((int)address))
        {
            return RunOutcome.Breakpoint;
        }
        return DataBreakReached() ? RunOutcome.DataBreakpoint : RunOutcome.Running;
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
        if (frames.TryPeek(out var frame) && frame.At > now) chunk = Math.Min(chunk, frame.At - now);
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

    private static bool IsFlash(uint address) =>
        (Esp32C3Bus.DbusLow <= address && Esp32C3Bus.DbusHigh > address) || (Esp32C3Bus.IbusLow <= address && Esp32C3Bus.IbusHigh > address);

    /// <summary>What went wrong, for a trap that the program does not handle.</summary>
    private string TrapText(uint address, bool interrupted)
    {
        uint cause = Cause, value = Csr(RiscVCpu.Mtval);
        if (interrupted)
        {
            return $"Interrupt {cause & 31} came, but the program has not set mtvec to its table of traps";
        }
        bool stack = UsesStackPointer;
        return (int)cause switch
        {
            RiscVCpu.LoadAccessFault or RiscVCpu.StoreAccessFault when stack && SramEnd <= value && SramEnd + 0x1_0000 > value =>
                $"Stack underflow: the instruction reached {Hex(value)}, past the end of SRAM, from an empty stack",
            RiscVCpu.LoadAccessFault or RiscVCpu.StoreAccessFault when stack && SramStart > value =>
                $"Stack overflow: the stack has grown out of SRAM, to {Hex(value)}",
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

    /// <summary>Whether the instruction running, or that ran last, loads or stores at an offset from sp.</summary>
    private bool UsesStackPointer
    {
        get
        {
            uint word = WordAt((uint)currentInstruction);
            if (3 != (word & 3)) word = RiscVCompressed.Decode((ushort)word).Expanded;
            return (word & 0x7F) is 0x03 or 0x23 && StackPointerNumber == (word >> 15 & 31);
        }
    }

    private void CheckStack()
    {
        foreach (var access in accesses)
        {
            if (access.Write && variablesEnd > access.Address && SramStart <= access.Address && UsesStackPointer)
            {
                pendingError ??= $"Stack overflow: the stack has grown down into the variables, at {Hex(access.Address)}{Named((int)access.Address)}";
            }
        }
    }

    public RunOutcome Run(int maxInstructions)
    {
        for (int i = 0; maxInstructions > i; ++i)
        {
            var outcome = Step();
            if (RunOutcome.Running != outcome)
            {
                return outcome;
            }
        }
        return RunOutcome.Running;
    }

    public int HistoryLimit => (int)ReplayLimit;

    public bool CanStepBack => null != program && historyStart < InstructionCount && ReplayLimit >= InstructionCount;

    public bool StepBack()
    {
        if (!CanStepBack)
        {
            return false;
        }
        Replay(InstructionCount - 1);
        return true;
    }

    /// <summary>Runs the program again from its start to <paramref name="count"/> instructions, with the user's changes.
    /// The last one runs as a step does, so that it can be explained.</summary>
    private void Replay(long count)
    {
        Restart();
        int next = 0;
        void Apply()
        {
            for (; changes.Count > next && changes[next].Before <= InstructionCount; ++next)
            {
                changes[next].Change(this);
            }
        }
        replaying = true;
        try
        {
            Apply();
            while (count - 1 > InstructionCount)
            {
                Step();
                Apply();
            }
        }
        finally
        {
            replaying = false;
        }
        if (count > InstructionCount)
        {
            var observer = AccessObserver;
            AccessObserver = null;
            if (!Execution.Halted)
            {
                Step();
            }
            AccessObserver = observer;
            Apply();
        }
        changes.RemoveRange(next, changes.Count - next);
        ended = false;
        LastError = null;
        pendingError = null;
    }

    /// <summary>A change the user makes, made again at the same place when the program runs again.</summary>
    private void Change(Action<RiscVProcessor> change)
    {
        changes.Add((InstructionCount, change));
        change(this);
    }

    public void ClearHistory() => historyStart = InstructionCount;

    public string? LastError { get; private set; }

    public int? LastInstructionAddress { get; private set; }

    public long InstructionCount { get; private set; }

    /// <summary>The cycles of 160 MHz since the program started. A program that sets a slower CPU speed takes more of them for
    /// an instruction.</summary>
    public long Cycles => (long)now;

    public string RunNote => "";

    public ISet<int> Breakpoints => breakpoints;

    public DataBreak? DataBreakpoint { get; set; }

    private bool DataBreakReached()
    {
        if (DataBreakpoint is not { } wanted)
        {
            return false;
        }
        uint value;
        if (wanted.IsVariable)
        {
            if (program?.Variables.FirstOrDefault(variable => wanted.Source == variable.Name) is not { } variable)
            {
                return false;
            }
            value = (uint)ReadVariable(variable);
        }
        else
        {
            int index = Array.FindIndex(RegisterList, register => wanted.Source.Equals(register.ShortName, StringComparison.OrdinalIgnoreCase));
            if (0 > index)
            {
                return false;
            }
            value = (uint)ReadRegister(index);
        }
        uint compared = (uint)wanted.Value;
        return wanted.Condition switch
        {
            BreakCondition.Equal => value == compared,
            BreakCondition.NotEqual => value != compared,
            BreakCondition.Greater => value > compared,
            _ => value < compared,
        };
    }

    public Action<int, int, bool>? AccessObserver { get; set; }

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
            if (PcIndex != index)
            {
                processor.Core.SetX(index, (uint)value);
                processor.registersBefore[index] = processor.Core.GetX(index); // not a change of the last instruction
                return;
            }
            processor.Core.Pc = (uint)value & ~1u;
            processor.ended = false;
            processor.LastError = null;
            processor.pendingError = null;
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
        if (UartFifo == register.Address) return 0;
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
                    processor.Devices.Gpio.SetInput(pin, 0 != (value >> pin & 1));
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

    public bool IsMapped(int address, int space = 0) => Spaces[space].Start <= address && Spaces[space].Start + Spaces[space].Size > address;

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

    public byte Peek(int address, out bool initialized, int space = 0)
    {
        initialized = false;
        if (!IsMapped(address, space))
        {
            return 0;
        }
        initialized = space switch
        {
            0 => written[address - SramStart],
            1 => inProgram.Length > address - ProgramStart && inProgram[address - ProgramStart],
            2 => null != program && program.Image.ContainsKey(address),
            _ => true,
        };
        return ReadQuietly((uint)address) ?? 0;
    }

    public void Poke(int address, byte value, int space = 0)
    {
        if (!IsMapped(address, space))
        {
            return;
        }
        Change(processor =>
        {
            processor.chip.Bus.Load((uint)address, [value]);
            switch (space)
            {
                case 0:
                    processor.written[address - SramStart] = true;
                    break;
                case 1:
                    if (processor.inProgram.Length <= address - ProgramStart) Array.Resize(ref processor.inProgram, address - ProgramStart + 1);
                    processor.inProgram[address - ProgramStart] = true;
                    break;
            }
        });
        ClearHistory();
    }

    public void ClearMemory()
    {
        Change(processor =>
        {
            processor.chip.Bus.Load(SramStart, new byte[SramEnd - SramStart]);
            Array.Fill(processor.written, true);
        });
        ClearHistory();
    }

    public int ReadVariable(WatchVariable variable)
    {
        uint value = 0;
        for (int k = 0; variable.Size > k; ++k)
        {
            uint address = (uint)(variable.Address + k);
            value |= (uint)(IsRegister(address) ? 0 : ReadQuietly(address) ?? 0) << (8 * k);
        }
        return (int)value;
    }

    public void WriteVariable(WatchVariable variable, int value)
    {
        for (int k = 0; variable.Size > k; ++k)
        {
            Poke(variable.Address + k, (byte)(value >> (8 * k)));
        }
    }

    public bool StackDefined => null != program;

    public int StackPointer => (int)Core.GetX(StackPointerNumber);

    public int StackBase => SramEnd;

    public IReadOnlyList<StackSlot> StackContents()
    {
        const int Most = 256, WordSize = 4;
        var slots = new List<StackSlot>();
        for (int address = StackPointer & ~(WordSize - 1); SramStart <= address && SramEnd > address && Most > slots.Count; address += WordSize)
        {
            int value = 0;
            for (int k = 0; WordSize > k; ++k) value |= Peek(address + k, out _) << (8 * k);
            slots.Add(new StackSlot(slots.Count, address, value, "", WordSize));
        }
        return slots;
    }

    // ------------------------------------------------------------------ saved states

    public ProcessorState SaveState() => new(Id, (program, InstructionCount, changes.ToArray(), historyStart));

    public void RestoreState(ProcessorState state)
    {
        if (Id != state.ProcessorId ||
            state.Snapshot is not ValueTuple<AssembledProgram?, long, (long Before, Action<RiscVProcessor> Change)[], long>(var saved, var count, var made, var start))
        {
            throw new ArgumentException("The state is not an ESP32-C3's.", nameof(state));
        }
        program = saved;
        changes.Clear();
        changes.AddRange(made);
        Replay(count);
        historyStart = start;
    }

    // ------------------------------------------------------------------ explaining

    public IInstructionReference Reference => RiscVReference.Instance;

    public NextInstruction? Next()
    {
        uint address = Core.Pc;
        if (null == program || Epilogue == address || !IsProgram(address))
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
        if (null != program && program.LineOfAddress.TryGetValue(address, out int number) && program.Line(number) is { Instruction: { } written } line)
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
        var text = new StringBuilder(mnemonic).Append(null == partOf ? "" : $" (a part of {partOf})").Append(": ").Append(doc.Name).Append('.');
        if (0 < doc.Operation.Length)
        {
            text.Append(' ').Append(doc.Operation).Append('.');
        }
        uint after = (uint)(step.Address + step.Length);
        if (step.Trapped)
        {
            text.Append($" It caused a trap (mcause {Cause}): PC goes to {Hex(step.Next)}, mtvec's address.");
        }
        else if (doc.Operation.StartsWith("if ", StringComparison.Ordinal))
        {
            text.Append(step.Next == after ? " The condition was false: no branch." : $" The condition was true: it branches to {Hex(step.Next)}.");
        }
        else if (step.Next != after)
        {
            text.Append($" PC goes to {Hex(step.Next)}.");
        }
        var changed = Enumerable.Range(1, 31).Where(n => registersBefore[n] != Core.GetX(n))
            .Select(n => $"{RiscVDisassembler.RegisterName(n)} was {Hex(registersBefore[n])}, now {Hex(Core.GetX(n))} ({(int)Core.GetX(n)})").ToArray();
        if (0 < changed.Length)
        {
            text.Append(' ').Append(string.Join("; ", changed)).Append('.');
        }
        foreach (var access in accesses)
        {
            text.Append($" {(access.Write ? "Wrote" : "Read")} {Hex(access.Value & uint.MaxValue >> (32 - 8 * access.Size), 2 * access.Size)} {(access.Write ? "to" : "from")} {Hex(access.Address)}{PlaceName((int)access.Address)}.");
        }
        if (0x73 == (step.Word & 0x7F) && 0 != (step.Word >> 12 & 7))
        {
            int number = (int)(step.Word >> 20);
            text.Append($" {RiscVDisassembler.CsrName(number)} is now {Hex(Csr(number))}.");
        }
        return new StepExplanation(step.Address, text.ToString());
    }

    private string PlaceName(int address)
    {
        string name = Named(address);
        return 0 == name.Length && StackPointer <= address && SramEnd > address ? " (the stack)" : name;
    }

    // ------------------------------------------------------------------ debugging

    /// <summary>The debugger's control, which outlives the chips that <see cref="Restart"/> makes.</summary>
    public CoreExecutionControl Execution { get; }

    public object DebugTarget => this;

    IReadOnlyList<RiscVCpu> IRiscVDebugTarget.DebugCores => [Core];

    byte? IRiscVDebugTarget.DebugRead(uint address) => ReadQuietly(address);

    bool IRiscVDebugTarget.DebugWrite(uint address, byte value)
    {
        int index = SramIndex(address);
        if (0 <= index) written[index] = true;
        return ((IRiscVDebugTarget)chip).DebugWrite(address, value);
    }

    void IRiscVDebugTarget.DebugReset()
    {
        if (null != program)
        {
            Load(program, isReset: true);
        }
    }

    void IRiscVDebugTarget.DisableWatchdogs() => ((IRiscVDebugTarget)chip).DisableWatchdogs();
}
