// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Text;
using UBoardSim.Avr;
using UBoardSim.Core.Boards;
using UBoardSim.Debug;

namespace UBoardSim.Ucsim.Processors;

/// <summary>
/// The ATmega328P behind <see cref="IProcessor"/>: <see cref="AvrAssembler"/> and uBoardSim's chip with its peripherals
/// (<see cref="Atmega328pChip"/>) at 16 MHz. Code addresses are flash byte addresses, as the GNU tools give them.
/// <para>
/// The peripherals' state cannot be saved, so Step Back and <see cref="RestoreState"/> run the program again from its
/// start, with the changes the user made at the same instructions: the simulation gives the same result every time. A
/// run longer than <see cref="ReplayLimit"/> instructions cannot be stepped back.
/// </para>
/// Run-time checks stop a program at what a real chip would do silently: reading SRAM that nothing has written, running
/// past the program into erased flash, a stack that grows into the variables or the registers, and a return with
/// nothing on the stack.
/// </summary>
public sealed partial class AvrProcessor : ReplayedProcessor<AvrProcessor>, IProcessor, IAvrDebugTarget
{
    public const string Id = "avr";

    /// <summary>How many instructions Step Back runs again at most: about a second's work.</summary>
    public const long ReplayLimit = 20_000_000;

    public const long FrequencyHz = 16_000_000;

    private const int XIndex = 32, YIndex = 33, ZIndex = 34, SpIndex = 35, PcIndex = 36, SregIndex = 37;

    private static readonly AvrChipConfig Chip = AvrChipConfigs.Atmega328P;
    private static readonly int SramStart = Chip.RegisterSpace, SramEnd = Chip.RegisterSpace + Chip.SramBytes - 1;

    public static ProcessorInfo Description { get; } = new(Id, "ATmega328P (AVR)", "AVR CPU",
        "The Microchip ATmega328P, an 8-bit AVR microcontroller.", Available: true);

    private static readonly RegisterBit[] StatusBits =
    [
        new("I", 7, "Global interrupt enable"), new("T", 6, "Bit copy storage"), new("H", 5, "Half carry"),
        new("S", 4, "Sign: N exclusive or V"), new("V", 3, "Two's-complement overflow"), new("N", 2, "Negative"),
        new("Z", 1, "Zero"), new("C", 0, "Carry"),
    ];

    private static readonly ProcessorRegister[] RegisterList =
    [
        .. Enumerable.Range(0, 32).Select(n => new ProcessorRegister($"R{n}", $"R{n}", 8, RegisterRole.Data, [])),
        new("X", "X", 16, RegisterRole.Index, []),
        new("Y", "Y", 16, RegisterRole.Index, []),
        new("Z", "Z", 16, RegisterRole.Index, []),
        new("SP", "SP", 16, RegisterRole.StackPointer, []),
        new("PC", "PC", 16, RegisterRole.ProgramCounter, []),
        new("SREG", "SREG", 8, RegisterRole.Flags, StatusBits),
    ];

    private static readonly ProcessorModeChoice[] ModeList =
        [new("ATmega328P", "ATmega328P", "ATmega328P: 32 KB of flash, 2 KB of SRAM, and 1 KB of EEPROM, at 16 MHz.")];

    private static readonly MemorySpace[] Spaces =
    [
        new("data", "Data (registers and SRAM)", Chip.RegisterSpace + Chip.SramBytes),
        new("program", "Program (flash)", Chip.FlashBytes),
        new("eeprom", "EEPROM", Chip.Eeprom.Size),
    ];

    private Atmega328pChip chip = new(FrequencyHz);
    private bool[] written = new bool[SramEnd + 1];
    private bool[] inProgram = [];
    private int variablesEnd = SramStart, stackBase = SramEnd;
    private LastInstruction? last;

    /// <summary>What an instruction changed, for its explanation.</summary>
    private sealed record LastInstruction(int Address, DisassembledInstruction Code, byte[] Before, List<(int Address, bool Write)> Accesses, int Next, long Cycles);

    private readonly List<(int Address, bool Write)> accesses = [];

    public AvrProcessor() : base(resumesPastBreak: true) => StartAgain();

    /// <summary>The chip with its peripherals, for the I/O registers' panel. <see cref="Load"/>, <see cref="StepBack"/>,
    /// and <see cref="RestoreState"/> make a new one.</summary>
    public AvrBoard Board => chip;

    private AvrCpu Cpu => chip.Cpu;

    private static AssemblyResult Native(AssembledProgram program) => (AssemblyResult)program.Native;

    public ProcessorInfo Info => Description;

    public string AboutText =>
        "An assembler that follows the GNU assembler and avr-gcc, and a simulator of the ATmega328P, the microcontroller of " +
        "the Arduino Uno, at 16 MHz: the AVR CPU with the timing of the AVR Instruction Set Manual, 32 KB of flash, 2 KB of " +
        "SRAM, 1 KB of EEPROM, and the chip's ports, timers, serial ports, A/D converter, and other peripherals, from " +
        "uBoardSim. The names of the registers come from avr-libc.";

    public string SampleProgram => """
        ; Adds the numbers in a table and shows the sum on port B.
        #include <avr/io.h>
                .global __do_copy_data          ; put .data's values into SRAM

                .data
        table:  .byte   3, 14, 15, 9, 26        ; the numbers
        sum:    .byte   0                       ; their sum

                .text
                .global main
        main:   ldi     XL, lo8(table)          ; X points to the table
                ldi     XH, hi8(table)
                ldi     r16, 5                  ; how many are left
                clr     r17                     ; the sum so far
        next:   ld      r18, X+                 ; take a number, and point to the next
                add     r17, r18
                dec     r16
                brne    next                    ; until none are left
                sts     sum, r17
                ldi     r18, 0xFF
                out     _SFR_IO_ADDR(DDRB), r18 ; port B's pins are outputs
                out     _SFR_IO_ADDR(PORTB), r17
                ret                             ; the program ends

        """;

    // ------------------------------------------------------------------ choices

    public IReadOnlyList<ProcessorModeChoice> Modes => ModeList;

    // ------------------------------------------------------------------ assembler

    private static readonly GnuDialect Dialect = new(AvrInstructionHelp.Docs.ContainsKey, CommentStart: ';');

    public Func<string, byte[]?>? ReadFile { get; set; }

    private protected override ObjectFiles.ObjectLanguage ObjectLanguage { get; } = new ObjectFiles.AvrObjectLanguage(Chip.FlashBytes);

    public AssembledProgram Assemble(string source)
    {
        var result = Chip.Assemble(source, ReadFile);
        var messagesOf = result.Errors.Select(message => new AssemblerMessage(message.Line, false, message.Text))
            .Concat(result.Warnings.Select(message => new AssemblerMessage(message.Line, true, message.Text)))
            .ToLookup(message => message.LineNumber);
        var dialect = Dialect with { Macros = result.MacroNames };
        var fieldsOf = GnuSourceLine.Split(result.Listing.Select(line => line.Source).ToArray(), dialect);
        var lineOfAddress = new Dictionary<int, int>();
        var dataInCode = new Dictionary<int, int>();
        ProgramLine LineOf(int number, string text, int address, byte[] bytes, AvrSection section, GnuSourceLine fields, AssemblerMessage[] messages)
        {
            bool instruction = null != fields.Mnemonic && AvrInstructionHelp.Docs.ContainsKey(fields.Mnemonic) && 0 < bytes.Length;
            string? mnemonic = instruction ? fields.Mnemonic!.ToUpperInvariant() : null;
            if (instruction)
            {
                lineOfAddress.TryAdd(address, number);
            }
            if (null == mnemonic && section is AvrSection.Text or AvrSection.ProgMem && null != fields.Mnemonic && IsDataDirective(fields.Mnemonic))
            {
                for (int k = 0; bytes.Length > k; ++k) dataInCode.TryAdd(address + k, number);
            }
            return new ProgramLine
            {
                LineNumber = number,
                Source = text,
                Address = 0 < bytes.Length || (null != fields.Label && AvrSection.Fields != section) ? address : null,
                Bytes = bytes,
                IsInstruction = instruction,
                Label = fields.Label,
                Mnemonic = fields.Mnemonic,
                OperandText = fields.Operand,
                Comment = fields.Comment,
                Instruction = mnemonic,
                JumpTarget = instruction ? JumpTarget(mnemonic!, fields.Operand) : null,
                IsCall = mnemonic is "RCALL" or "CALL" or "ICALL",
                IsReturn = "RET" == mnemonic,
                NumericAddress = mnemonic switch
                {
                    "LDS" when IsNumber(fields.Operand.Split(',')[^1]) => NumericAddress.Operand,
                    "STS" when IsNumber(fields.Operand.Split(',')[0]) => NumericAddress.Operand,
                    _ => NumericAddress.None,
                },
                Cycles = instruction ? AvrInstructionHelp.Docs[mnemonic!].LeastCycles : null,
                Messages = messages,
                Fields = fields.Fields(messages),
            };
        }
        var lines = result.Listing.Select((listed, i) =>
            LineOf(listed.Line, listed.Source, listed.Address, listed.Bytes, listed.Section, fieldsOf[i], [.. messagesOf[listed.Line]])).ToList();
        var expansions = result.Expansions.Select(expansion => LineOf(expansion.Line, expansion.Text, expansion.Address, [.. expansion.Bytes],
            (AvrSection)expansion.Section, GnuSourceLine.Split([expansion.Text], dialect)[0], [])).ToList();
        var image = new Dictionary<int, byte>();
        foreach (var block in result.Blocks)
        {
            for (int k = 0; block.Bytes.Length > k; ++k)
            {
                image[block.Address + k] = block.Bytes[k];
            }
        }
        int start = result.HasStartup ? (int)result.Symbols["main"] : lineOfAddress.Keys.DefaultIfEmpty(0).Min();
        return new AssembledProgram
        {
            Lines = lines,
            Expansions = expansions,
            Symbols = result.Symbols.ToDictionary(symbol => symbol.Key, symbol => (int)(symbol.Value & 0x7F_FFFF)),
            Variables = Variables(result, [.. lines, .. expansions]),
            DataSizes = result.Variables.GroupBy(variable => variable.Name).ToDictionary(group => group.Key, group => group.First().Size),
            Image = image,
            StartAddress = start,
            LineOfAddress = lineOfAddress,
            DataInCode = dataInCode,
            Native = result,
        };
    }

    private static bool IsNumber(string operand) => 0 < operand.Trim().Length && char.IsAsciiDigit(operand.Trim()[0]);

    private static string? JumpTarget(string mnemonic, string operand)
    {
        if (mnemonic is not ("RJMP" or "JMP") && !mnemonic.StartsWith("BR", StringComparison.Ordinal) || "BREAK" == mnemonic)
        {
            return null;
        }
        string target = operand.Split(',')[^1].Trim();
        return 0 < target.Length && target.All(ExpressionEvaluator.IsSymbolChar) && ExpressionEvaluator.IsSymbolStart(target[0]) && "." != target
            ? target : null;
    }

    /// <summary>The variables as Variable Watch lists them: each element of a table on a row of its own, in words after
    /// .word and .short (or for two bytes of room), else in bytes.</summary>
    private static List<WatchVariable> Variables(AssemblyResult result, List<ProgramLine> lines)
    {
        var watched = new List<WatchVariable>();
        foreach (var variable in result.Variables)
        {
            int index = lines.FindIndex(line => variable.Name == line.Label);
            string directive = "";
            for (int i = Math.Max(0, index); 0 <= index && lines.Count > i && 0 == directive.Length; ++i)
            {
                directive = lines[i].Mnemonic?.ToLowerInvariant() ?? "";
            }
            int size = directive is ".word" or ".short" or ".2byte" || (2 == variable.Size && directive is not ".byte") ? 2 : 1;
            int count = Math.Min(MostElements, Math.Max(1, variable.Size / size));
            for (int k = 0; count > k && 0 < variable.Size; ++k)
            {
                watched.Add(new WatchVariable(0 == k ? variable.Name : $"{variable.Name}+{k * size}", variable.Address + k * size, size, directive));
            }
        }
        return watched;
    }

    /// <summary>The bytes the List View shows on a row; a longer line goes on in rows below it.</summary>
    private const int BytesPerRow = 4;

    public IReadOnlyList<ListingRow> Listing(AssembledProgram program, string fileName, int tabWidth) => GnuListing.Rows(program, BytesPerRow, 4, tabWidth);

    public string ListingText(AssembledProgram program, string fileName) => GnuListing.Text(Listing(program, fileName, 8));

    public string? ObjectText(AssembledProgram program) => program.Success ? Native(program).ToIntelHex() : null;

    public IReadOnlyList<MapRegion> MemoryRegions() =>
    [
        new(0, 0x1F, MapRegionKind.Registers, "R0 to R31", "The CPU's registers, which are also data addresses."),
        new(0x20, SramStart - 1, MapRegionKind.Registers, "I/O registers", "The ports, timers, and other peripherals. 0x20 to 0x5F are I/O addresses 0 to 0x3F for IN and OUT."),
        new(SramStart, SramEnd, MapRegionKind.Ram, "SRAM", "2 KB: variables from the start, and the stack from the end down."),
    ];

    public IReadOnlyList<MapBlock> ProgramBlocks(AssembledProgram program)
    {
        var native = Native(program);
        return native.Variables.Where(variable => 0 < variable.Size).Select(variable => new MapBlock(variable.Address,
            variable.Address + variable.Size - 1, false, SramEnd >= variable.Address + variable.Size - 1,
            program.AllLines.FirstOrDefault(line => variable.Name == line.Label)?.LineNumber ?? 1, AvrSection.Data != variable.Section)).ToArray();
    }

    // ------------------------------------------------------------------ running

    /// <summary>A new chip with the program in flash, at its start-up code's end: at main, with the stack pointer set and
    /// .data's values in SRAM.</summary>
    protected override void Restart()
    {
        chip = new Atmega328pChip(FrequencyHz);
        written = new bool[SramEnd + 1];
        variablesEnd = SramStart;
        last = null;
        if (null != Program)
        {
            var native = Native(Program);
            byte[] flash = native.ToBinary();
            chip.LoadProgram(flash);
            inProgram = new bool[Chip.FlashBytes];
            foreach (var block in native.Blocks)
            {
                Array.Fill(inProgram, true, block.Address, Math.Min(block.Bytes.Length, inProgram.Length - block.Address));
            }
            variablesEnd = native.Variables.Select(variable => variable.Address + variable.Size).DefaultIfEmpty(SramStart).Max();
        }
        Attach();
        stackBase = Cpu.SP;
        if (Program is { StartAddress: int main } && Native(Program).HasStartup)
        {
            // The start-up code runs before the first step: the student's program starts at main.
            for (int guard = 0; 1_000_000 > guard && main != ProgramCounter; ++guard)
            {
                stackBase = Math.Max(stackBase, Cpu.SP);
                chip.Step();
            }
            PendingError = null;
            foreach (int address in Padding(SramStart, SramEnd + 1, 2)) written[address] = false;
        }
        startCycles = Cpu.Cycles;
        Record();
        Cpu.Execution = Execution; // after the start-up code, whose accesses no watchpoint sees
    }

    private long startCycles;

    private void Attach()
    {
        Cpu.DataAccessed = Accessed;
        Cpu.UnsupportedInstruction += stop => PendingError ??= $"The ATmega328P does not have the instruction {stop.Mnemonic} (at {Hex(stop.ByteAddress)})";
    }

    private void Accessed(int address, bool write)
    {
        accesses.Add((address, write));
        if (SramStart <= address && SramEnd >= address)
        {
            if (write)
            {
                written[address] = true;
            }
            else if (!written[address])
            {
                if (null == PendingError) MistakenAddress = address;
                PendingError ??= $"Reading from uninitialized memory at {Hex(address)}{Named(address)}";
            }
        }
        if (!Replaying)
        {
            AccessObserver?.Invoke(CurrentInstruction, address, write);
        }
    }

    private string Named(int address) =>
        null != Program && Native(Program).Variables.FirstOrDefault(variable => variable.Address <= address && variable.Address + variable.Size > address) is { } found
            ? $" ({found.Name}{(address == found.Address ? "" : $"+{address - found.Address}")})" : "";

    private static string Hex(int value, int digits = 4) => "0x" + value.ToString("X" + digits, CultureInfo.InvariantCulture);

    protected override long MostReplayed => ReplayLimit;

    protected override bool IsBreakInstruction(uint address) => IAvrDebugTarget.BreakOpcode == Cpu.ProgramWord((int)(address >> 1));

    /// <summary>Watchpoints do not see the accesses of a replay.</summary>
    protected override void ReplayingChanged(bool replaying) => Cpu.Execution = replaying ? null : Execution;

    protected override string? Astray()
    {
        int address = ProgramCounter;
        bool ranOn = LastInstructionAddress is int from && null != Program && Program.LineOfAddress.ContainsKey(from) && from + LengthAt(from) == address
            && !IsOfSource(address);
        return !Cpu.Sleeping && (inProgram.Length <= address || !inProgram[address])
            ? $"The program ran past its end, to {Hex(address)}, where flash is erased: end it with a loop, such as here: rjmp here"
            : CheckMistakes && ranOn ? $"The program ran past its end, to {Hex(address)}, into the C library's code: end it with ret, or with a loop, such as here: rjmp here" : null;
    }

    protected override StepResult RunOne()
    {
        int address = CurrentInstruction;
        accesses.Clear();
        bool slept = Cpu.Sleeping;
        byte[]? before = Replaying ? null : Cpu.Data[..0x60];
        var code = Replaying ? null : AvrDisassembler.Disassemble(Cpu.ProgramMemory.AsSpan(Cpu.PC, Math.Min(2, Cpu.ProgramMemory.Length - Cpu.PC)), address);
        long cycles = Cpu.Cycles;
        chip.Step();
        if (null != code && !slept)
        {
            last = new LastInstruction(address, code, before!, [.. accesses], ProgramCounter, Cpu.Cycles - cycles);
        }
        else if (slept)
        {
            last = null;
        }
        ranInstruction = !slept;
        LastInstructionAddress = address;
        CheckStack();
        // An endless loop with nothing to interrupt it, as after main returns, or a sleep nothing ends.
        return new StepResult(true, address == ProgramCounter && 0 == (Cpu.Data[AvrCpu.StatusRegisterAddress] & 0x80) && (slept || IsJumpToItself(address)));
    }

    private bool ranInstruction;

    /// <summary>Whether the instruction that ran finds its data by the stack pointer: a push, a pop, a call, or a return.</summary>
    private bool ByStack() => IsPush() || 0x900F == (Cpu.ProgramWord(CurrentInstruction / 2) & 0xFE0F) || 0x9508 == (Cpu.ProgramWord(CurrentInstruction / 2) & 0xFFEF);

    private bool IsJumpToItself(int address)
    {
        ushort opcode = Cpu.ProgramWord(address / 2);
        return 0xCFFF == opcode || (0x940C == opcode && address / 2 == Cpu.ProgramWord(address / 2 + 1));
    }

    private void CheckStack()
    {
        int pointer = Cpu.SP;
        if (stackBase < pointer && SramEnd >= pointer)
        {
            stackBase = pointer; // the program set it
        }
        foreach (var (address, write) in accesses)
        {
            if (SramEnd < address && !ByStack())
            {
                PendingError ??= $"There is nothing at {Hex(address)}: the ATmega328P's SRAM ends at {Hex(SramEnd)}";
            }
            else if (SramEnd < address)
            {
                PendingError ??= $"Stack underflow: the instruction took {Hex(address)}, past the end of SRAM, from an empty stack";
            }
            else if (write && pointer < address && pointer + 3 > address && variablesEnd > address && SramStart < variablesEnd)
            {
                if (IsPush())
                {
                    PendingError ??= $"Stack overflow: the stack has grown down into the variables, at {Hex(address)}{Named(address)}";
                }
            }
            else if (write && SramStart > address && IsPush())
            {
                PendingError ??= $"Stack overflow: the stack has grown out of SRAM, into the registers at {Hex(address)}";
            }
        }
    }

    /// <summary>Whether the instruction that ran pushes on the stack.</summary>
    private bool IsPush()
    {
        ushort opcode = Cpu.ProgramWord(CurrentInstruction / 2);
        return 0x920F == (opcode & 0xFE0F) || 0xD000 == (opcode & 0xF000) || 0x940E == (opcode & 0xFE0E) || 0x9509 == opcode;
    }

    /// <summary>The clock cycles since the program's main (or its first instruction) started, without the start-up
    /// code's.</summary>
    public long Cycles => Cpu.Cycles - startCycles;

    public IReadOnlyList<string> InterruptLines { get; } = ["INT0", "INT1"];

    /// <summary>Holds PD2 (INT0) or PD3 (INT1) low, as a button to ground does, or lets it go high.</summary>
    public void SetInterruptLine(string name, bool active)
    {
        int bit = name switch { "INT0" => 2, "INT1" => 3, _ => -1 };
        if (0 <= bit)
        {
            Change(processor => processor.chip.Port('D').SetPin(bit, !active));
        }
    }

    // ------------------------------------------------------------------ registers

    public IReadOnlyList<ProcessorRegister> Registers => RegisterList;

    public long ReadRegister(int index) => index switch
    {
        >= 0 and < 32 => Cpu.Data[index],
        XIndex => Cpu.PeekWord(AvrCpu.XAddress),
        YIndex => Cpu.PeekWord(AvrCpu.YAddress),
        ZIndex => Cpu.PeekWord(AvrCpu.ZAddress),
        SpIndex => Cpu.SP,
        PcIndex => ProgramCounter,
        SregIndex => Cpu.Data[AvrCpu.StatusRegisterAddress],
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
            var cpu = processor.Cpu;
            switch (index)
            {
                case XIndex: cpu.PokeWord(AvrCpu.XAddress, (int)value); break;
                case YIndex: cpu.PokeWord(AvrCpu.YAddress, (int)value); break;
                case ZIndex: cpu.PokeWord(AvrCpu.ZAddress, (int)value); break;
                case SpIndex: cpu.PokeWord(AvrCpu.StackPointerAddress, (int)value); break;
                case PcIndex:
                    cpu.PC = (int)(value / 2) % (Chip.FlashBytes / 2);
                    processor.Revive();
                    break;
                case SregIndex: cpu.Data[AvrCpu.StatusRegisterAddress] = (byte)value; break;
                default: cpu.Data[index] = (byte)value; break;
            }
        });
        ClearHistory();
    }

    public int ProgramCounter => 2 * Cpu.PC;

    // ------------------------------------------------------------------ I/O registers

    private static readonly IReadOnlyList<Peripheral> PeripheralList = AvrPeripherals.Build(Chip.DeviceNames!);

    public IReadOnlyList<Peripheral> Peripherals => PeripheralList;

    public int ReadPeripheral(PeripheralRegister register) =>
        16 == register.Width ? PeekRegister(register.Address) | PeekRegister(register.Address + 1) << 8 : PeekRegister(register.Address);

    public void WritePeripheral(PeripheralRegister register, int value)
    {
        int port = Array.FindIndex(Chip.Ports.ToArray(), port => register.Address == port.PIN);
        if (0 <= port)
        {
            int changed = ReadPeripheral(register) ^ value;
            Change(processor =>
            {
                for (int bit = 0; 8 > bit; ++bit)
                {
                    if (0 != (changed >> bit & 1))
                    {
                        processor.DrivePin(Chip.Ports[port].PIN, bit, 0 != (value >> bit & 1));
                    }
                }
            });
            ClearHistory();
            return;
        }
        if (16 == register.Width)
        {
            Poke(register.Address + 1, (byte)(value >> 8)); // the high byte first: the low one takes it along
        }
        Poke(register.Address, (byte)value);
    }

    // ------------------------------------------------------------------ memory and the stack

    public IReadOnlyList<MemorySpace> MemorySpaces => Spaces;

    public int CodeSpace => 1;

    public bool IsMapped(int address, int space = 0) => 0 <= address && Spaces[space].Size > address;

    public byte Peek(int address, out bool initialized, int space = 0)
    {
        initialized = true;
        if (!IsMapped(address, space))
        {
            initialized = false;
            return 0;
        }
        switch (space)
        {
            case 1:
            {
                initialized = inProgram.Length > address && inProgram[address];
                ushort word = Cpu.ProgramWord(address / 2);
                return initialized ? (byte)(0 == (address & 1) ? word : word >> 8) : (byte)0xFF;
            }
            case 2:
                return chip.EepromBackend.ReadMemory(address);
        }
        if (SramStart <= address)
        {
            initialized = written[address];
            return Cpu.Data[address];
        }
        return PeekRegister(address);
    }

    // The registers whose value the peripheral works out when it is read, with no other effect than on the bytes that
    // hold the count and its high byte, which are put back.
    private static readonly HashSet<int> LiveRegisters = [.. Chip.Ports.Select(port => (int)port.PIN), .. Chip.Timers.Select(timer => timer.TCNT)];

    /// <summary>An I/O register as it is now, without what reading it does in the chip (UDR0 would take a byte).</summary>
    private byte PeekRegister(int address)
    {
        int low = LiveRegisters.Contains(address - 1) && 0x85 == address ? address - 1 : address;
        if (!LiveRegisters.Contains(low) )
        {
            return Cpu.Data[address];
        }
        byte first = Cpu.Data[low], second = Cpu.Data[low + 1];
        byte live = chip.Io[low].Read();
        byte value = low == address ? live : Cpu.Data[address];
        Cpu.Data[low] = first;
        Cpu.Data[low + 1] = second;
        return value;
    }

    public void Poke(int address, byte value, int space = 0)
    {
        if (!IsMapped(address, space))
        {
            return;
        }
        Change(processor =>
        {
            switch (space)
            {
                case 1:
                {
                    ref ushort word = ref processor.Cpu.ProgramMemory[address / 2];
                    word = 0 == (address & 1) ? (ushort)((word & 0xFF00) | value) : (ushort)((word & 0xFF) | value << 8);
                    processor.inProgram[address] = true;
                    break;
                }
                case 2:
                    processor.chip.EepromBackend.EraseMemory(address);
                    processor.chip.EepromBackend.WriteMemory(address, value);
                    break;
                default:
                    if (32 <= address && SramStart > address)
                    {
                        processor.Cpu.WriteData(address, value); // as the program's write: the peripheral sees it
                        processor.accesses.Clear();
                        break;
                    }
                    processor.Cpu.Data[address] = value;
                    processor.written[address] = true;
                    break;
            }
        });
        ClearHistory();
    }

    public void ClearMemory()
    {
        Change(processor =>
        {
            processor.Cpu.Data.Clear(SramStart, SramEnd - SramStart + 1);
            Array.Fill(processor.written, true, SramStart, SramEnd - SramStart + 1);
        });
        ClearHistory();
    }

    /// <summary>The AVR keeps a word's low byte first.</summary>
    public int ReadVariable(WatchVariable variable) =>
        2 == variable.Size ? Cpu.PeekWord(variable.Address) : Cpu.Peek(variable.Address);

    public int StackPointer => Cpu.SP;

    public int StackBase => stackBase;

    public IReadOnlyList<StackSlot> StackContents()
    {
        // SP points at the free byte below the last one pushed.
        var slots = new List<StackSlot>();
        for (int address = StackPointer + 1; stackBase >= address && SramEnd >= address && 256 > slots.Count; ++address)
        {
            slots.Add(new StackSlot(slots.Count, address, Cpu.Data[address], ""));
        }
        return slots;
    }

    // ------------------------------------------------------------------ explaining

    public IInstructionReference Reference => AvrReference.Instance;

    public NextInstruction? Next()
    {
        int address = ProgramCounter;
        if (inProgram.Length <= address || !inProgram[address])
        {
            return null;
        }
        string mnemonic = Disassembled(address).Mnemonic;
        return AvrInstructionHelp.Docs.ContainsKey(mnemonic) ? new NextInstruction(address, WrittenMnemonic(address) ?? mnemonic.ToUpperInvariant()) : null;
    }

    private DisassembledInstruction Disassembled(int address) =>
        AvrDisassembler.Disassemble(Cpu.ProgramMemory.AsSpan(address / 2, Math.Min(2, Cpu.ProgramMemory.Length - address / 2)), address);

    /// <summary>The mnemonic in the source, which can be another name of the opcode (LSL for ADD).</summary>
    private string? WrittenMnemonic(int address) =>
        Program?.LineHolding(address)?.Instruction;

    public StepExplanation? ExplainLastStep()
    {
        if (last is not { } step || null != LastError)
        {
            return null;
        }
        string mnemonic = WrittenMnemonic(step.Address) ?? step.Code.Mnemonic.ToUpperInvariant();
        if (!AvrInstructionHelp.Docs.TryGetValue(mnemonic, out var doc))
        {
            return null;
        }
        var text = new StringBuilder(mnemonic).Append(": ").Append(doc.Name).Append('.');
        if (0 < doc.Operation.Length)
        {
            text.Append(' ').Append(doc.Operation).Append('.');
        }
        int after = step.Address + step.Code.Length;
        if (doc.Operation.StartsWith("if ", StringComparison.Ordinal))
        {
            bool skip = doc.Operation.Contains("skip", StringComparison.Ordinal);
            text.Append(step.Next == after ? skip ? " The condition was false: nothing is skipped." : " The condition was false: no branch."
                : skip ? $" The condition was true: the next instruction is skipped, to {Hex(step.Next)}." : $" The condition was true: it branches to {Hex(step.Next)}.");
        }
        else if (step.Next != after)
        {
            text.Append($" PC goes to {Hex(step.Next)}.");
        }
        var registers = Enumerable.Range(0, 32).Where(n => step.Before[n] != Cpu.Data[n])
            .Select(n => $"r{n} was {Hex(step.Before[n], 2)}, now {Hex(Cpu.Data[n], 2)} ({Cpu.Data[n]})").ToArray();
        if (0 < registers.Length)
        {
            text.Append(' ').Append(string.Join("; ", registers)).Append('.');
        }
        foreach (var (address, write) in step.Accesses.Where(access => 32 <= access.Address).Distinct().Take(4))
        {
            text.Append($" {(write ? "Wrote" : "Read")} {Hex(PeekQuietly(address), 2)} {(write ? "to" : "from")} {Hex(address)}{PlaceName(address)}.");
        }
        byte was = step.Before[AvrCpu.StatusRegisterAddress], now = Cpu.Data[AvrCpu.StatusRegisterAddress];
        var set = StatusBits.Where(bit => 0 != ((was ^ now) >> bit.Position & 1)).Select(bit => $"{bit.Name} is now {now >> bit.Position & 1}").ToArray();
        if (0 < set.Length)
        {
            text.Append(" Flags: ").Append(string.Join(", ", set)).Append('.');
        }
        else if (doc.Flags.Any(flag => '-' != flag))
        {
            text.Append(" The flags stay as they were.");
        }
        text.Append(PipelineText(step.Cycles, step.Next != after));
        return new StepExplanation(step.Address, text.ToString());
    }

    private byte PeekQuietly(int address) => Peek(address, out _);

    private static readonly Dictionary<int, string> RegisterNames = Chip.DeviceNames!.Registers
        .SelectMany(register => 1 == register.Size ? new[] { (register.Address, register.Name) } : [])
        .GroupBy(register => register.Address).ToDictionary(group => group.Key, group => group.First().Name);

    private string PlaceName(int address) =>
        RegisterNames.TryGetValue(address, out string? name) ? $" ({name})" : SramStart <= address && StackPointer < address && stackBase >= address && 0 == Named(address).Length
            ? " (the stack)" : Named(address);

    // ------------------------------------------------------------------ debugging

    AvrCpu IAvrDebugTarget.DebugCpu => Cpu;

    byte? IAvrDebugTarget.DebugRead(uint address) => ((IAvrDebugTarget)chip).DebugRead(address);

    bool IAvrDebugTarget.DebugWrite(uint address, byte value) => ((IAvrDebugTarget)chip).DebugWrite(address, value);

    void IAvrDebugTarget.DebugReset() => ReloadForDebugger();
}
