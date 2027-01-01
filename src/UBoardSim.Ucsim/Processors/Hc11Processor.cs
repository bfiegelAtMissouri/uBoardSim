// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Debug;
using UBoardSim.Hc11;
using UBoardSim.Mc68hc11;

namespace UBoardSim.Ucsim.Processors;

/// <summary>
/// The 68HC11 behind <see cref="IProcessor"/>: <see cref="Hc11Assembler"/> and the MC68HC11 <see cref="Simulator"/>
/// with Wookie's processor modes, run-time checks, and Step Back. The app's I/O Ports, Control Registers, and Pin
/// Scope panels reach the chip's ports through <see cref="Simulator"/>.
/// </summary>
public sealed partial class Hc11Processor : IProcessor
{
    public const string Id = "hc11";

    /// <summary>The option for strict Motorola syntax: official mnemonics only, and no spaces inside an operand.</summary>
    public const string StrictSyntaxOption = "strict";

    /// <summary>The option for STOP ending the program whatever the S bit (on by default, as in Wookie).</summary>
    public const string StopEndsProgramOption = "stopEndsProgram";

    /// <summary>The option for Wookie 2.3.6's results where Wookie and the Motorola documents disagree.</summary>
    public const string WookieBehaviorOption = "wookie";

    public static ProcessorInfo Description { get; } = new(Id, "68HC11", "M68HC11 CPU",
        "The Motorola 68HC11, an 8-bit microcontroller.", Available: true);

    private static readonly RegisterBit[] CcrBits =
    [
        new("S", 7, "Stop disable"), new("X", 6, "XIRQ mask"), new("H", 5, "Half carry"), new("I", 4, "IRQ mask"),
        new("N", 3, "Negative"), new("Z", 2, "Zero"), new("V", 1, "Overflow"), new("C", 0, "Carry"),
    ];

    private static readonly ProcessorRegister[] RegisterList =
    [
        new("ACCA", "A", 8, RegisterRole.Data, []),
        new("ACCB", "B", 8, RegisterRole.Data, []),
        new("ACCD", "D", 16, RegisterRole.Data, []),
        new("IX", "X", 16, RegisterRole.Index, []),
        new("IY", "Y", 16, RegisterRole.Index, []),
        new("SP", "SP", 16, RegisterRole.StackPointer, []),
        new("PC", "PC", 16, RegisterRole.ProgramCounter, []),
        new("CCR", "CCR", 8, RegisterRole.Flags, CcrBits),
    ];

    private static readonly ProcessorModeChoice[] ModeList =
    [
        new(nameof(ProcessorMode.FullMemory), "Full Memory", "Full Memory mode."),
        new(nameof(ProcessorMode.Briefcase), "Briefcase", "Briefcase mode: no memory is mapped from $0200 to $BFFF. Put code and data at $C000-$FF00."),
        new(nameof(ProcessorMode.RugWarriorBootstrap), "Rug Warrior Bootstrap", "Rug Warrior Bootstrap mode: memory at $0000-$01FF and $8000-$FFFF. The program starts at $0000."),
        new(nameof(ProcessorMode.RugWarriorExpanded), "Rug Warrior Expanded", "Rug Warrior Expanded mode: memory at $0000-$01FF and $8000-$FFFF."),
    ];

    private static readonly ProcessorOption[] OptionList =
    [
        new(StrictSyntaxOption, "Strict Motorola syntax", false),
        new(StopEndsProgramOption, "STOP ends the program", true),
        new(WookieBehaviorOption, "Wookie behavior", false),
    ];

    private static readonly MemorySpace[] Spaces = [new("memory", "Memory", 0x10000)];

    private static readonly (PortId Port, int Bit)[] PinList = Enum.GetValues<PortId>()
        .SelectMany(port => Enumerable.Range(0, PortId.D == port ? 6 : 8).Select(bit => (port, bit))).Append((IoPorts.StrobePort, 0)).ToArray();

    private readonly HashSetOfInt breakpoints;
    private AssembledProgram? program;
    private bool strict;

    public Hc11Processor()
    {
        Simulator = new Simulator { Mode = ProcessorMode.RugWarriorExpanded };
        breakpoints = new HashSetOfInt(Simulator.Breakpoints);
    }

    /// <summary>The chip, for the ports' LEDs, the keypad, and the display.</summary>
    public Simulator Simulator { get; }

    public ProcessorInfo Info => Description;

    public string AboutText =>
        "A 68HC11 assembler and simulator that follows the Motorola M68HC11 Reference Manual.\n\n" +
        "Which 68HC11: no single part. The instruction set is the M68HC11 CPU's, the same on every 68HC11 part. The " +
        "control registers ($1000-$103F) follow the MC68HC11A8 layout in the M68HC11 Reference Manual (Rev. 6.1). The " +
        "memory map comes from the processor mode, not from a part. The E clock is 2 MHz.";

    public double ClockHz => PinScope.EClockHz;

    public string ClockText => "an E clock of 2 MHz";

    public IReadOnlyList<string> ScopePins { get; } = PinList.Select(pin => IoPorts.StrobePort == pin.Port ? "STRB" : $"P{pin.Port}{pin.Bit}").ToArray();

    public IReadOnlyList<Edge> PinEdges(int pin, long sinceCycle) =>
        PinScope.RecentEdges(Simulator.Ports.PinLog, PinList[pin].Port, PinList[pin].Bit, sinceCycle);

    public ISerialPort? Serial => Hc11Behavior.Wookie == Simulator.Behavior ? null : serial ??= new SerialPort(this);

    public bool PeripheralsRunOn { get => false; set { } }

    public string HexPrefix => "$";

    public bool LittleEndian => false;

    public string VariablesNote => "Variables declared with RMB, FCB, or FDB. An FCB or FDB table shows one row per element (up to 8). Edit a value in place; Add watches any address.";

    public string EndedText => "STOP instruction reached.";

    public string SampleProgram =>
        "* Example: find the largest byte in a table\n" +
        "* Press Assemble (F7), then Run (F10), and look at BIGGEST.\n" +
        "\n" +
        "\tORG\t$B000\n" +
        "TABLE\tFCB\t23,7,91,42,64\tthe values\n" +
        "COUNT\tEQU\t5\t\tnumber of values\n" +
        "BIGGEST\tRMB\t1\t\tthe result\n" +
        "\n" +
        "\tORG\t$C000\n" +
        "\tLDX\t#TABLE\t\tX points at the first value\n" +
        "\tLDAB\t#COUNT\t\tB counts the values left\n" +
        "\tCLRA\t\t\tA holds the largest so far\n" +
        "NEXT\tCMPA\t0,X\t\tis this value larger?\n" +
        "\tBHS\tKEEP\n" +
        "\tLDAA\t0,X\t\tyes: keep it\n" +
        "KEEP\tINX\n" +
        "\tDECB\n" +
        "\tBNE\tNEXT\n" +
        "\tSTAA\tBIGGEST\n" +
        "\tSTOP\n" +
        "\tEND\n";

    // ------------------------------------------------------------------ choices

    public IReadOnlyList<ProcessorModeChoice> Modes => ModeList;

    public int ModeIndex
    {
        get => (int)Simulator.Mode;
        set => Simulator.Mode = (ProcessorMode)Math.Clamp(value, 0, ModeList.Length - 1);
    }

    public IReadOnlyList<ProcessorOption> Options => OptionList;

    public bool GetOption(string id) => id switch
    {
        StrictSyntaxOption => strict,
        StopEndsProgramOption => Simulator.StopEndsProgram,
        WookieBehaviorOption => Hc11Behavior.Wookie == Simulator.Behavior,
        _ => false,
    };

    public void SetOption(string id, bool on)
    {
        switch (id)
        {
            case StrictSyntaxOption: strict = on; break;
            case StopEndsProgramOption: Simulator.StopEndsProgram = on; break;
            case WookieBehaviorOption: Simulator.Behavior = on ? Hc11Behavior.Wookie : Hc11Behavior.Specification; break;
        }
    }

    // ------------------------------------------------------------------ assembler

    public AssembledProgram Assemble(string source) =>
        Wrap(new Hc11Assembler { Strict = strict, Behavior = Simulator.Behavior }.Assemble(source));

    /// <summary>The 68HC11 assembler's result for a program this processor assembled.</summary>
    public static Hc11AssemblyResult Native(AssembledProgram program) => (Hc11AssemblyResult)program.Native;

    private AssembledProgram Wrap(Hc11AssemblyResult result)
    {
        var lines = new List<ProgramLine>(result.Lines.Count);
        foreach (var line in result.Lines)
        {
            var messages = line.Messages.Select(m => new AssemblerMessage(m.LineNumber, Hc11MessageKind.Warning == m.Kind, m.Text)).ToArray();
            AssemblerMessage? Generic(Hc11AssemblerMessage? problem) =>
                null == problem ? null : messages[line.Messages.FindIndex(m => ReferenceEquals(m, problem))];
            var info = line.Instruction;
            lines.Add(new ProgramLine
            {
                LineNumber = line.LineNumber,
                Source = line.Source,
                Address = line.Address,
                Bytes = line.Bytes.ToArray(),
                IsInstruction = line.IsInstruction,
                Label = line.Label,
                Mnemonic = line.Mnemonic,
                OperandText = line.OperandText,
                Comment = line.Comment,
                Instruction = info?.Mnemonic.ToUpperInvariant(),
                JumpTarget = JumpTarget(line),
                IsCall = info?.Mnemonic.ToUpperInvariant() is "JSR" or "BSR",
                IsReturn = "RTS" == info?.Mnemonic.ToUpperInvariant(),
                NumericAddress = AddressAsNumber(line),
                Cycles = line.IsInstruction && null != info ? Simulator.Cpu.CyclesOf(info) : null,
                Messages = messages,
                Fields = Hc11SourceFields.Of(line).Select(f => new SourceField(f.Start, f.Length, (SourceFieldKind)f.Kind,
                    Generic(f.Problem))).ToArray(),
            });
        }
        return new AssembledProgram
        {
            Lines = lines,
            Symbols = result.Symbols,
            Variables = result.Variables.Select(v => new WatchVariable(v.Name, v.Address, v.Size, v.Directive)).ToArray(),
            Image = result.Image,
            StartAddress = result.StartAddress,
            LineOfAddress = result.LineOfAddress,
            Native = result,
        };
    }

    private static readonly char[] OperandSeparators = [' ', '\t', ','];

    /// <summary>The label a branch, a bit branch, or JMP goes to, when the operand is a label.</summary>
    private static string? JumpTarget(Hc11ListingLine line)
    {
        if (null == line.Instruction) return null;
        string operand = line.OperandText.Trim();
        if (Hc11BitOperand.BitBranch == line.Instruction.Bit)
        {
            var parts = operand.Split(OperandSeparators, StringSplitOptions.RemoveEmptyEntries);
            operand = 0 < parts.Length ? parts[^1] : "";
        }
        else if (Hc11AddressingMode.Relative != line.Instruction.Mode && !line.Instruction.Mnemonic.Equals("JMP", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        return System.Text.RegularExpressions.Regex.IsMatch(operand, @"^[A-Za-z_.][A-Za-z0-9_.$]*$") ? operand : null;
    }

    private static readonly System.Text.RegularExpressions.Regex Numeric =
        new(@"^[<>]?(\$[0-9A-Fa-f]+|%[01]+|@[0-7]+|\d+)$", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// Whether a direct or extended operand is an address written as a number, or LDX, LDY, CPX, or CPY loads a
    /// number of $0100 or more (most likely a table's address).
    /// </summary>
    private static NumericAddress AddressAsNumber(Hc11ListingLine line)
    {
        if (line.Instruction is not { } info) return NumericAddress.None;
        if (Hc11AddressingMode.Immediate == info.Mode && info.Mnemonic is "LDX" or "LDY" or "CPX" or "CPY")
        {
            string value = line.OperandText.Trim().TrimStart('#');
            return Numeric.IsMatch(value) && 0x100 <= NumberOrZero(value) ? NumericAddress.Pointer : NumericAddress.None;
        }
        if (info.Mode is not (Hc11AddressingMode.Direct or Hc11AddressingMode.Extended)) return NumericAddress.None;
        string operand = line.OperandText.Trim();
        if (Hc11BitOperand.None != info.Bit)
            operand = operand.Split(OperandSeparators, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        return Numeric.IsMatch(operand) ? NumericAddress.Operand : NumericAddress.None;
    }

    private static int NumberOrZero(string text)
    {
        text = text.TrimStart('<', '>');
        try
        {
            if (text.StartsWith('$')) return Convert.ToInt32(text[1..], 16);
            if (text.StartsWith('%')) return Convert.ToInt32(text[1..], 2);
            if (text.StartsWith('@')) return Convert.ToInt32(text[1..], 8);
            return int.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (FormatException) { return 0; }
        catch (OverflowException) { return 0; }
    }

    public IReadOnlyList<ListingRow> Listing(AssembledProgram program, string fileName, int tabWidth)
    {
        var native = Native(program);
        var instructionOfLine = native.Lines.Where(l => l.IsInstruction && null != l.Instruction)
            .GroupBy(l => l.LineNumber).ToDictionary(g => g.Key, g => g.First().Instruction!);
        return Hc11ListingWriter.BuildRows(native, expandTabs: true, fileName: fileName, tabWidth: tabWidth)
            .Select(r => new ListingRow(r.Text, r.LineNumber, r.Address, r.IsMessage, r.MessageLine,
                r.LineNumber is int n && null != r.Address && instructionOfLine.TryGetValue(n, out var info) ? Simulator.Cpu.CyclesOf(info) : null))
            .ToArray();
    }

    public string ListingText(AssembledProgram program, string fileName) => Hc11ListingWriter.Write(Native(program), fileName);

    public string? ObjectText(AssembledProgram program) => program.Success ? Hc11S19Writer.Write(Native(program)) : null;

    public string ObjectExtension => ".s19";

    public ObjectFiles.ObjectSource SourceFromObject(string text, string fileName) =>
        ObjectFiles.ObjectFileSource.Make(new ObjectFiles.Hc11ObjectLanguage(), text, fileName, Assemble);

    public IReadOnlyList<MapRegion> MemoryRegions() =>
        MemoryLayout.Regions(Simulator.Mode).Select(r => new MapRegion(r.Start, r.End, (MapRegionKind)r.Kind, r.Name, r.Notes)).ToArray();

    public IReadOnlyList<MapBlock> ProgramBlocks(AssembledProgram program) =>
        MemoryLayout.Blocks(Native(program), Simulator.Mode)
            .Select(b => new MapBlock(b.Start, b.End, b.IsCode, b.Mapped, b.FirstLine, b.Reserved)).ToArray();

    // ------------------------------------------------------------------ running

    public AssembledProgram? Program => program;

    public void Load(AssembledProgram program, bool isReset = false)
    {
        this.program = program;
        Simulator.Load(Native(program), isReset);
    }

    public IReadOnlyList<int> UnmappedProgramBytes => Simulator.UnmappedProgramBytes;

    public string? UnmappedProgramWarning
    {
        get
        {
            var missing = Simulator.UnmappedProgramBytes;
            if (0 == missing.Count) return null;
            return $"{missing.Count} program byte{(1 == missing.Count ? "" : "s")} not loaded: no memory is mapped at " +
                   $"${missing.Min():X4}-${missing.Max():X4} in Briefcase mode. Put code and data at $C000-$FF00.";
        }
    }

    public RunOutcome Step() => Outcome(Simulator.Step());

    public RunOutcome Run(int maxInstructions) => Outcome(Simulator.Run(maxInstructions));

    private static RunOutcome Outcome(StopReason reason) => reason switch
    {
        StopReason.None => RunOutcome.Running,
        StopReason.Stopped => RunOutcome.Stopped,
        StopReason.Breakpoint => RunOutcome.Breakpoint,
        StopReason.DataBreakpoint => RunOutcome.DataBreakpoint,
        StopReason.Error => RunOutcome.Error,
        StopReason.Waiting => RunOutcome.Waiting,
        StopReason.Halted => RunOutcome.Halted,
        _ => RunOutcome.NotLoaded,
    };

    public int HistoryLimit => Simulator.HistoryLimit;

    public bool CanStepBack => Simulator.CanStepBack;

    public bool StepBack() => Simulator.StepBack();

    public void ClearHistory() => Simulator.ClearHistory();

    public string? LastError
    {
        get
        {
            if (Simulator.LastError is not { } error) return null;
            string explanation = ErrorExplainer.Explain(Simulator);
            return 0 == explanation.Length ? error : $"{error.TrimEnd('.')}. {explanation}";
        }
    }

    public int? LastInstructionAddress => Simulator.LastInstructionAddress;

    public long InstructionCount => Simulator.InstructionCount;

    public long Cycles => (long)Simulator.Cpu.Cycles;

    public string RunNote => (ErrorExplainer.StackNote(Simulator) is { Length: > 0 } note ? " " + note : "") + SkippedStopNote;

    private string SkippedStopNote => Simulator.SkippedStopAddress is ushort address
        ? $" The STOP at ${address:X4} did nothing because the S bit is set (a 68HC11 sets S at reset). To stop there, clear S first: TPA, ANDA #$7F, TAP."
        : "";

    public ISet<int> Breakpoints => breakpoints;

    private DataBreak? dataBreakpoint;

    public DataBreak? DataBreakpoint
    {
        get => dataBreakpoint;
        set
        {
            dataBreakpoint = value;
            var condition = (DataBreakCondition)(int)(value?.Condition ?? BreakCondition.Equal);
            Simulator.DataBreakpoint = value switch
            {
                null => null,
                { IsVariable: true } => new DataBreakpoint(DataBreakSource.Variable, condition, value.Value, value.Source),
                _ => value.Source.ToUpperInvariant() switch
                {
                    "A" => new DataBreakpoint(DataBreakSource.RegisterA, condition, value.Value),
                    "B" => new DataBreakpoint(DataBreakSource.RegisterB, condition, value.Value),
                    "D" => new DataBreakpoint(DataBreakSource.RegisterD, condition, value.Value),
                    "X" => new DataBreakpoint(DataBreakSource.RegisterX, condition, value.Value),
                    "Y" => new DataBreakpoint(DataBreakSource.RegisterY, condition, value.Value),
                    "SP" => new DataBreakpoint(DataBreakSource.RegisterSP, condition, value.Value),
                    _ => null,
                },
            };
        }
    }

    public IReadOnlyList<string> InterruptLines { get; } = ["IRQ", "XIRQ"];

    public void SetInterruptLine(string name, bool active)
    {
        if ("IRQ" == name) Simulator.Cpu.IrqAsserted = active;
        else if ("XIRQ" == name) Simulator.Cpu.XirqAsserted = active;
    }

    public Action<int, int, bool>? AccessObserver
    {
        get => observer;
        set
        {
            observer = value;
            Simulator.AccessObserver = null == value ? null : (pc, address, write) => value(pc, address, write);
        }
    }

    private Action<int, int, bool>? observer;

    // ------------------------------------------------------------------ registers

    public IReadOnlyList<ProcessorRegister> Registers => RegisterList;

    public long ReadRegister(int index)
    {
        var cpu = Simulator.Cpu;
        return index switch
        {
            0 => cpu.A,
            1 => cpu.B,
            2 => cpu.D,
            3 => cpu.X,
            4 => cpu.Y,
            5 => cpu.SP,
            6 => cpu.PC,
            7 => cpu.CCR,
            _ => throw new ArgumentOutOfRangeException(nameof(index)),
        };
    }

    public void WriteRegister(int index, long value)
    {
        var cpu = Simulator.Cpu;
        Simulator.ClearHistory();
        switch (index)
        {
            case 0: cpu.A = (byte)value; break;
            case 1: cpu.B = (byte)value; break;
            case 2: cpu.D = (ushort)value; break;
            case 3: cpu.X = (ushort)value; break;
            case 4: cpu.Y = (ushort)value; break;
            case 5: Simulator.SetStackPointer((ushort)value); break;     // defines the stack, as LDS does
            case 6: cpu.PC = (ushort)value; break;
            case 7: cpu.CCR = (byte)value; break;
            default: throw new ArgumentOutOfRangeException(nameof(index));
        }
        Simulator.RegisterSet(index);
    }

    public int ProgramCounter => Simulator.Cpu.PC;

    // ------------------------------------------------------------------ I/O registers

    /// <summary>None: the 68HC11 has the I/O Ports, Control Registers, and Pin Scope panels.</summary>
    public IReadOnlyList<Peripheral> Peripherals => Hc11Peripherals.List;

    public int ReadPeripheral(PeripheralRegister register)
    {
        int offset = register.Address - IoPorts.Base;
        return 16 == register.Width ? Simulator.Ports.Peek(offset) << 8 | Simulator.Ports.Peek(offset + 1) : Simulator.Ports.Peek(offset);
    }

    public void WritePeripheral(PeripheralRegister register, int value)
    {
        if (16 == register.Width)
        {
            Poke(register.Address, (byte)(value >> 8));
            Poke(register.Address + 1, (byte)value);
            return;
        }
        PortId? pins = (register.Address - IoPorts.Base) switch
        {
            IoPorts.PORTA => PortId.A, IoPorts.PORTC => PortId.C, IoPorts.PORTD => PortId.D, IoPorts.PORTE => PortId.E, _ => null,
        };
        if (pins is { } port)
        {
            // Input pins are driven from outside, as the port's LEDs do.
            int inputs = (ReadPeripheral(register) ^ value) & ~Simulator.Ports.OutputMask(port) & IoPorts.PinMask(port);
            for (int bit = 0; 8 > bit; ++bit)
            {
                if (0 != (inputs >> bit & 1)) Simulator.Ports.SetInput(port, bit, 0 != (value >> bit & 1), (long)Simulator.Cpu.Cycles);
            }
        }
        Poke(register.Address, (byte)value);
    }

    // ------------------------------------------------------------------ memory and the stack

    public IReadOnlyList<MemorySpace> MemorySpaces => Spaces;

    public int CodeSpace => 0;

    public bool IsMapped(int address, int space = 0) => Simulator.Memory.IsMapped(address);

    public byte Peek(int address, out bool initialized, int space = 0) => Simulator.Peek(address & 0xFFFF, out initialized);

    public void Poke(int address, byte value, int space = 0) => Simulator.Poke(address & 0xFFFF, value);

    public void ClearMemory() => Simulator.ClearMemory();

    /// <summary>As in Wookie, Variable Watch shows a variable's value even when the program never wrote it.</summary>
    public int ReadVariable(WatchVariable v)
    {
        var memory = Simulator.Memory;
        return 2 == v.Size ? (memory[v.Address] << 8) | memory[(v.Address + 1) & 0xFFFF] : memory[v.Address];
    }

    public void WriteVariable(WatchVariable v, int value) =>
        Simulator.WriteVariable(new Hc11Variable(v.Name, v.Address, v.Size, v.Directive), value);

    public bool StackDefined => Simulator.StackDefined;

    public int StackPointer => Simulator.Cpu.SP;

    public int StackBase => Simulator.StackBase;

    public IReadOnlyList<StackSlot> StackContents() =>
        Simulator.StackContents().Select(e => new StackSlot(e.Index, e.Address, e.Value, e.Tag)).ToArray();

    // ------------------------------------------------------------------ saved states

    public ProcessorState SaveState() => new(Id, (Simulator.SaveState(), program));

    public void RestoreState(ProcessorState state)
    {
        if (Id != state.ProcessorId || state.Snapshot is not ValueTuple<SimulatorState, AssembledProgram?>(var saved, var savedProgram))
            throw new ArgumentException("The state is not a 68HC11's.", nameof(state));
        Simulator.RestoreState(saved);
        program = savedProgram;
    }

    // ------------------------------------------------------------------ explaining

    public IInstructionReference Reference => Hc11Reference.Instance;

    public NextInstruction? Next()
    {
        ushort pc = Simulator.Cpu.PC;
        byte first = Simulator.Peek(pc, out bool firstWritten);
        byte second = Simulator.Peek((pc + 1) & 0xFFFF, out bool secondWritten);
        var info = !firstWritten ? null
            : Hc11OpcodeTable.IsPrebyte(first) ? (secondWritten ? Hc11OpcodeTable.Decode(first, second) : null)
            : Hc11OpcodeTable.Decode(0, first);
        return null == info ? null : new NextInstruction(pc, info.Mnemonic);
    }

    public StepExplanation? ExplainLastStep()
    {
        if (Simulator.Last is not { } last) return null;
        var c = Simulator.Cpu;
        var native = Simulator.Program;
        var line = null != native && native.LineOfAddress.TryGetValue(last.Address, out int number)
            ? native.Lines.FirstOrDefault(l => l.LineNumber == number) : null;
        string? text = StepExplainer.Explain(last, new CpuState(c.A, c.B, c.X, c.Y, c.SP, c.PC, c.CCR),
            a => Simulator.Peek(a, out _), line?.Mnemonic);
        return null == text ? null : new StepExplanation(last.Address, text);
    }

    // ------------------------------------------------------------------ debugging

    public CoreExecutionControl Execution => Simulator.Execution;

    public object DebugTarget => Simulator;

    /// <summary>The simulator's breakpoint set (16-bit addresses) seen as a set of int addresses.</summary>
    private sealed class HashSetOfInt(HashSet<ushort> inner) : ISet<int>
    {
        private static bool Fits(int address) => 0 <= address && 0xFFFF >= address;

        public int Count => inner.Count;
        public bool IsReadOnly => false;
        public bool Add(int item) => Fits(item) && inner.Add((ushort)item);
        void ICollection<int>.Add(int item) => Add(item);
        public void Clear() => inner.Clear();
        public bool Contains(int item) => Fits(item) && inner.Contains((ushort)item);
        public void CopyTo(int[] array, int arrayIndex) { foreach (var a in inner) array[arrayIndex++] = a; }
        public bool Remove(int item) => Fits(item) && inner.Remove((ushort)item);
        public IEnumerator<int> GetEnumerator() => inner.Select(a => (int)a).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        private HashSet<int> Copy() => inner.Select(a => (int)a).ToHashSet();
        public void ExceptWith(IEnumerable<int> other) { foreach (var a in other) Remove(a); }
        public void IntersectWith(IEnumerable<int> other) { var keep = other.ToHashSet(); inner.RemoveWhere(a => !keep.Contains(a)); }
        public bool IsProperSubsetOf(IEnumerable<int> other) => Copy().IsProperSubsetOf(other);
        public bool IsProperSupersetOf(IEnumerable<int> other) => Copy().IsProperSupersetOf(other);
        public bool IsSubsetOf(IEnumerable<int> other) => Copy().IsSubsetOf(other);
        public bool IsSupersetOf(IEnumerable<int> other) => Copy().IsSupersetOf(other);
        public bool Overlaps(IEnumerable<int> other) => other.Any(Contains);
        public bool SetEquals(IEnumerable<int> other) => Copy().SetEquals(other);
        public void SymmetricExceptWith(IEnumerable<int> other) { foreach (var a in other.Distinct()) if (!Remove(a)) Add(a); }
        public void UnionWith(IEnumerable<int> other) { foreach (var a in other) Add(a); }
    }
}
