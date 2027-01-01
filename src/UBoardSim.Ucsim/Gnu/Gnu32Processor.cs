// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Text;

namespace UBoardSim.Ucsim.Processors;

/// <summary>
/// The part of a 32-bit processor whose assembler is a <see cref="GnuAssembler"/> that does not depend on its core: the program's
/// lines and variables, which bytes of SRAM were written, the data accesses of each instruction, the stack, and the serial line
/// that sends to the program. Such a chip has its program in flash and its variables and stack in SRAM, all in one address space.
/// </summary>
public abstract class Gnu32Processor<TSelf> : ReplayedProcessor<TSelf> where TSelf : Gnu32Processor<TSelf>, IProcessor
{
    protected const int WordSize = 4;

    /// <summary>The bytes the List View shows on a row; a longer line goes on in rows below it.</summary>
    private const int BytesPerRow = 4;

    private readonly int programStart, sramStart, sramEnd, variablesStart;
    private readonly bool[] written;
    private bool[] inProgram = [];

    /// <param name="programStart">The first address of the flash that holds the program.</param>
    /// <param name="sramStart">The first address of SRAM.</param>
    /// <param name="sramEnd">The first address after it, where the stack starts.</param>
    /// <param name="variablesStart">Where the variables start, after what the start-up code keeps in SRAM.</param>
    private protected Gnu32Processor(int programStart, int sramStart, int sramEnd, int variablesStart)
    {
        (this.programStart, this.sramStart, this.sramEnd, this.variablesStart) = (programStart, sramStart, sramEnd, variablesStart);
        written = new bool[sramEnd - sramStart];
    }

    private TSelf Self => (TSelf)this;

    /// <summary>Gives the text of a file that a program includes by its name, or null when there is none; null when no file can be
    /// had.</summary>
    public Func<string, byte[]?>? ReadFile { get; set; }

    private protected static GnuAssemblyResult Native(AssembledProgram program) => (GnuAssemblyResult)program.Native;

    // ------------------------------------------------------------------ what a processor gives

    /// <summary>Assembles a source.</summary>
    protected abstract GnuAssemblyResult AssembleSource(string source);

    private protected abstract GnuDialect SourceDialect { get; }

    /// <summary>The instruction reference's name of a mnemonic as written, or null.</summary>
    protected abstract string? KeyOf(string mnemonic);

    /// <summary>The length of the instruction at a place of a line's bytes.</summary>
    protected abstract int LengthOf(IReadOnlyList<byte> bytes, int at);

    /// <summary>What the exercise checker and the List View need of a line's instruction.</summary>
    protected abstract InstructionFacts FactsOf(string instruction, string[] operands, byte[] bytes);

    /// <summary>What a line's instruction does with addresses, and the fewest cycles it takes.</summary>
    protected sealed record InstructionFacts(string? JumpTarget, bool IsCall, bool IsReturn, NumericAddress NumericAddress, int Cycles);

    /// <summary>Puts bytes in the chip's flash or SRAM, as no program could.</summary>
    protected abstract void PutInMemory(int address, byte[] bytes);

    /// <summary>A byte of memory, or null where there is none. It must not be an I/O register's.</summary>
    protected abstract byte? ReadMemory(int address);

    /// <summary>The name of the I/O register at an address, or null.</summary>
    protected abstract string? RegisterAt(uint address);

    protected abstract bool IsRegister(uint address);

    /// <summary>Drives the serial port's receive pin.</summary>
    protected abstract void DriveReceivePin(int pin, bool high);

    // ------------------------------------------------------------------ assembler

    public AssembledProgram Assemble(string source)
    {
        var result = AssembleSource(source);
        var messagesOf = result.Messages.ToLookup(message => message.LineNumber);
        var dialect = SourceDialect with { Macros = result.MacroNames };
        var fieldsOf = GnuSourceLine.Split(result.Listing.Select(line => line.Source).ToArray(), dialect);
        var lineOfAddress = new Dictionary<int, int>();
        var dataInCode = new Dictionary<int, int>();
        ProgramLine LineOf(int number, string source, int address, byte[] bytes, GnuSection section, GnuSourceLine fields, AssemblerMessage[] messages)
        {
            string? mnemonic = null != fields.Mnemonic && section.IsCode() && 0 < bytes.Length ? KeyOf(fields.Mnemonic) : null;
            if (null != mnemonic || (section.IsCode() && true == fields.Mnemonic?.StartsWith(".ins", StringComparison.OrdinalIgnoreCase)))
            {
                // One line can be two instructions, and hold several statements.
                for (int k = 0; bytes.Length > k; k += LengthOf(bytes, k)) lineOfAddress.TryAdd(address + k, number);
            }
            var facts = null == mnemonic ? null : FactsOf(mnemonic, fields.Operand.Split(',', StringSplitOptions.TrimEntries), bytes);
            if (null == mnemonic && section.IsCode() && null != fields.Mnemonic && IsDataDirective(fields.Mnemonic))
            {
                for (int k = 0; bytes.Length > k; ++k) dataInCode.TryAdd(address + k, number);
            }
            return new ProgramLine
            {
                LineNumber = number,
                Source = source,
                Address = 0 < bytes.Length || (null != fields.Label && GnuSection.Fields != section) ? address : null,
                Bytes = bytes,
                IsInstruction = null != mnemonic,
                Label = fields.Label,
                Mnemonic = fields.Mnemonic,
                OperandText = fields.Operand,
                Comment = fields.Comment,
                Instruction = mnemonic,
                JumpTarget = facts?.JumpTarget,
                IsCall = facts?.IsCall ?? false,
                IsReturn = facts?.IsReturn ?? false,
                NumericAddress = facts?.NumericAddress ?? NumericAddress.None,
                Cycles = facts?.Cycles,
                Messages = messages,
                Fields = fields.Fields(messages),
            };
        }
        var lines = result.Listing.Select((listed, i) =>
            LineOf(listed.Line, listed.Source, listed.Address, listed.Bytes, listed.Section, fieldsOf[i], [.. messagesOf[listed.Line]])).ToList();
        var expansions = result.Expansions.Select(expansion =>
            LineOf(expansion.Line, expansion.Text, expansion.Address, [.. expansion.Bytes], (GnuSection)expansion.Section, GnuSourceLine.Split([expansion.Text], dialect)[0], [])).ToList();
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
            Expansions = expansions,
            Variables = Variables(result, [.. lines, .. expansions]),
            DataSizes = result.Variables.GroupBy(variable => variable.Name).ToDictionary(group => group.Key, group => group.First().Size),
            Image = image,
            StartAddress = result.Start,
            LineOfAddress = lineOfAddress,
            DataInCode = dataInCode,
            Native = result,
        };
    }

    /// <summary>The label a branch goes to, when its operand is one.</summary>
    protected static string? LabelIn(string target) =>
        0 < target.Length && target.All(Avr.ExpressionEvaluator.IsSymbolChar) && Avr.ExpressionEvaluator.IsSymbolStart(target[0]) && "." != target ? target : null;

    /// <summary>The variables in SRAM as Variable Watch lists them: each element of a table on a row of its own, as large as
    /// its directive makes it.</summary>
    private static List<WatchVariable> Variables(GnuAssemblyResult result, List<ProgramLine> lines)
    {
        var watched = new List<WatchVariable>();
        foreach (var variable in result.Variables.Where(variable => GnuSection.ReadOnly != variable.Section && 0 < variable.Size))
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

    public IReadOnlyList<ListingRow> Listing(AssembledProgram program, string fileName, int tabWidth) =>
        GnuListing.Rows(program, BytesPerRow, 8, tabWidth, Native(program).Literals);

    public string ListingText(AssembledProgram program, string fileName) => GnuListing.Text(Listing(program, fileName, 8));

    public string? ObjectText(AssembledProgram program) => program.Success ? GnuAssembler.ToIntelHex(Native(program).Blocks, program.StartAddress ?? programStart) : null;

    /// <summary>The program's code, and each variable or table of constants. Code in SRAM is there at both of its addresses.</summary>
    public IReadOnlyList<MapBlock> ProgramBlocks(AssembledProgram program)
    {
        var native = Native(program);
        int LineAt(int address) => program.AllLines.FirstOrDefault(line => address == line.Address && 0 < line.Bytes.Count)?.LineNumber ?? 1;
        return native.Blocks.Where(block => IsCode(block) || native.RamCode.Contains(block)).SelectMany(block =>
            new[] { block.Address, SramAddress(block.Address) }.Distinct().Select(start => new MapBlock(start, start + block.Bytes.Length - 1, true, true, LineAt(block.Address), false)))
            .Concat(native.Variables.Where(variable => 0 < variable.Size).Select(variable => new MapBlock(variable.Address, variable.Address + variable.Size - 1, false, true,
                program.AllLines.FirstOrDefault(line => variable.Name == line.Label)?.LineNumber ?? 1, variable.Section.IsWithoutValues()))).ToArray();
    }

    // ------------------------------------------------------------------ the program in memory

    /// <summary>The end of the variables, which the stack must not reach.</summary>
    protected int VariablesEnd { get; private set; }

    /// <summary>The program's code in SRAM and in RTC memory, by its addresses for data, each with the first address after it.</summary>
    private readonly List<(int Start, int End)> ramCode = [];

    /// <summary>The address for data of a place in SRAM that <paramref name="address"/> can name for instructions; another address as it
    /// is.</summary>
    protected virtual int SramAddress(int address) => address;

    private bool InSram(int address) => sramStart <= address && sramEnd > address;

    private bool IsCode(Avr.IntelHexBlock block) => programStart <= block.Address && CodeEnd > block.Address;

    /// <summary>The first address after the flash that holds the program.</summary>
    private int CodeEnd => programStart + Self.MemorySpaces[Self.CodeSpace].Size;

    /// <summary>Puts the program and its constants in a new chip's flash. SRAM has nothing in it yet.</summary>
    protected void PlaceProgram()
    {
        Array.Clear(written);
        inProgram = [];
        VariablesEnd = variablesStart;
        ramCode.Clear();
        if (null == Program) return;
        var native = Native(Program);
        VariablesEnd = native.VariablesEnd;
        ramCode.AddRange(native.RamCode.Select(block => (SramAddress(block.Address), SramAddress(block.Address) + block.Bytes.Length)));
        foreach (var block in native.Blocks.Where(block => IsFlash((uint)block.Address)))
        {
            PutInMemory(block.Address, block.Bytes);
            if (!IsCode(block)) continue;
            Array.Resize(ref inProgram, block.Address - programStart + block.Bytes.Length);
            Array.Fill(inProgram, true, block.Address - programStart, block.Bytes.Length);
        }
    }

    /// <summary>Copies the program's code outside flash to its place and gives the variables their values, as the start-up code does:
    /// .data's from flash, and 0 for .bss. When the chip <paramref name="wakes"/> from deep sleep, SRAM has lost what was in it, and RTC memory
    /// is left as it is.</summary>
    protected void StartVariables(bool wakes = false)
    {
        if (wakes) Array.Clear(written);
        if (null == Program) return;
        var native = Native(Program);
        bool Starts(int address) => !IsFlash((uint)address) && (!wakes || InSram(SramAddress(address)));
        foreach (var block in native.Blocks.Where(block => Starts(block.Address)))
        {
            PutInMemory(block.Address, block.Bytes);
        }
        foreach (var (address, size) in native.Cleared.Where(cleared => Starts(cleared.Address)))
        {
            PutInMemory(address, new byte[size]);
        }
        Array.Fill(written, true, 0, VariablesEnd - sramStart);
        foreach (int address in Padding(sramStart, sramEnd, 4)) written[address - sramStart] = false;
    }

    /// <summary>Whether an instruction at one address and the next at another go past the end of the code in SRAM or RTC memory.</summary>
    protected bool LeavesRamCode(int from, int to)
    {
        (from, to) = (SramAddress(from), SramAddress(to));
        return from + 4 >= to && ramCode.Any(code => code.Start <= from && code.End > from && code.End <= to);
    }

    /// <summary>Whether an address in flash holds an instruction or data of the program's .text.</summary>
    protected bool IsProgramText(int address) => (uint)inProgram.Length > (uint)(address - programStart) && inProgram[address - programStart];

    /// <summary>Whether the byte of SRAM was written, by the program or by hand.</summary>
    protected bool IsWritten(int address) => written[address - sramStart];

    protected void SetWritten(int address, int size) => Array.Fill(written, true, address - sramStart, Math.Min(size, sramEnd - address));

    // ------------------------------------------------------------------ data accesses

    /// <summary>A load or store the program made.</summary>
    protected readonly record struct DataAccess(uint Address, int Size, bool Write, uint Value);

    /// <summary>The loads and stores of the last instruction.</summary>
    protected List<DataAccess> Accesses { get; } = [];

    protected override void CollectAccesses(List<(int Address, int Size, bool Write)> into)
    {
        foreach (var access in Accesses) into.Add(((int)access.Address, access.Size, access.Write));
    }

    protected void Accessed(uint address, int size, bool write, uint value)
    {
        Accesses.Add(new DataAccess(address, size, write, value));
        if (Replaying) return;
        if (Execution.HasWatches) Execution.Accessed(0, address, size, write);
    }

    /// <summary>Whether the instruction that runs, or that ran last, finds its data by sp.</summary>
    protected abstract bool UsesStackPointer { get; }

    /// <summary>Stops the program at a load from a place of SRAM that nothing has written. The place's own address is
    /// <paramref name="alias"/> bytes below the one the program used.</summary>
    protected void CheckWritten(uint address, int size, uint alias = 0)
    {
        for (uint k = 0; size > k; ++k)
        {
            int place = (int)(address - alias + k);
            if (!InSram(place) || IsWritten(place)) continue;
            if (null == PendingError) MistakenAddress = place;
            PendingError ??= UsesStackPointer && address >= (uint)Self.StackPointer
                ? $"Reading from uninitialized memory at {Hex(address)}: nothing has been stored in this place of the stack"
                : $"Reading from uninitialized memory at {Hex(address)}{Named((int)address)}";
            return;
        }
    }

    /// <summary>Tells <see cref="IProcessor.AccessObserver"/> of the instruction's accesses, when sp is where the instruction has
    /// left it, and stops the program when its stack has grown into the variables, or what comes before them.</summary>
    protected void AfterAccesses()
    {
        foreach (var access in Accesses)
        {
            if (!Replaying) AccessObserver?.Invoke(CurrentInstruction, (int)access.Address, access.Write);
            if (access.Write && VariablesEnd > access.Address && sramStart <= access.Address && UsesStackPointer)
            {
                PendingError ??= $"Stack overflow: the stack has grown down into the {(variablesStart > access.Address ? "vector table" : ramCode.Any(code => code.Start <= access.Address && code.End > access.Address) ? "code in SRAM" : "variables")}, at {Hex(access.Address)}{Named((int)access.Address)}";
            }
        }
    }

    /// <summary>What went wrong at an address outside of memory that the instruction found by sp, or null when it is not the
    /// stack's doing.</summary>
    protected string? StackFault(uint address) =>
        !UsesStackPointer ? null
        : sramEnd <= address && sramEnd + 0x1_0000 > address ? $"Stack underflow: the instruction reached {Hex(address)}, past the end of SRAM, from an empty stack"
        : sramStart > address ? $"Stack overflow: the stack has grown out of SRAM, to {Hex(address)}" : null;

    /// <summary>The name of the variable or I/O register at an address, in parentheses, or "".</summary>
    protected string Named(int address)
    {
        if (null != Program && Native(Program).Variables.FirstOrDefault(variable => variable.Address <= address && variable.Address + variable.Size > address) is { } found)
        {
            return $" ({found.Name}{(address == found.Address ? "" : $"+{address - found.Address}")})";
        }
        return RegisterAt((uint)address) is { } name ? $" ({name})" : "";
    }

    protected static string Hex(uint value, int digits = 8) => "0x" + value.ToString("X" + digits, CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------ memory and the stack

    public bool IsMapped(int address, int space = 0)
    {
        var mapped = Self.MemorySpaces[space];
        return mapped.Start <= address && mapped.Start + mapped.Size > address;
    }

    public byte Peek(int address, out bool initialized, int space = 0)
    {
        initialized = false;
        if (!IsMapped(address, space))
        {
            return 0;
        }
        initialized = InSram(SramAddress(address)) ? IsWritten(SramAddress(address)) : Self.CodeSpace == space ? IsProgramText(address)
            : !IsFlash((uint)address) || (null != Program && Program.Image.ContainsKey(address));
        return ReadMemory(address) ?? 0;
    }

    protected abstract bool IsFlash(uint address);

    public void Poke(int address, byte value, int space = 0)
    {
        if (!IsMapped(address, space))
        {
            return;
        }
        Change(processor => processor.PokeNow(address, value, space));
        ClearHistory();
    }

    private void PokeNow(int address, byte value, int space)
    {
        PutInMemory(address, [value]);
        if (InSram(SramAddress(address)))
        {
            SetWritten(SramAddress(address), 1);
        }
        else if (Self.CodeSpace == space)
        {
            if (inProgram.Length <= address - programStart) Array.Resize(ref inProgram, address - programStart + 1);
            inProgram[address - programStart] = true;
        }
    }

    public void ClearMemory()
    {
        Change(processor =>
        {
            processor.PutInMemory(variablesStart, new byte[sramEnd - variablesStart]);
            processor.SetWritten(variablesStart, sramEnd - variablesStart);
        });
        ClearHistory();
    }

    public int ReadVariable(WatchVariable variable)
    {
        uint value = 0;
        for (int k = 0; variable.Size > k; ++k)
        {
            int address = variable.Address + k;
            value |= (uint)(IsRegister((uint)address) ? 0 : ReadMemory(address) ?? 0) << (8 * k);
        }
        return (int)value;
    }

    public int StackBase => sramEnd;

    public IReadOnlyList<StackSlot> StackContents()
    {
        const int Most = 256;
        var slots = new List<StackSlot>();
        for (int address = Self.StackPointer & ~(WordSize - 1); InSram(address) && Most > slots.Count; address += WordSize)
        {
            int value = 0;
            for (int k = 0; WordSize > k; ++k) value |= (ReadMemory(address + k) ?? 0) << (8 * k);
            slots.Add(new StackSlot(slots.Count, address, value, "", WordSize));
        }
        return slots;
    }

    // ------------------------------------------------------------------ explaining

    /// <summary>An instruction's name and operation, as the last step's explanation begins.</summary>
    private protected static StringBuilder Explanation(string mnemonic, string? partOf, GnuInstructionDoc doc)
    {
        var text = new StringBuilder(mnemonic).Append(null == partOf ? "" : $" (a part of {partOf})").Append(": ").Append(doc.Name).Append('.');
        return 0 < doc.Operation.Length ? text.Append(' ').Append(doc.Operation).Append('.') : text;
    }

    /// <summary>Where the program goes after an instruction, if that is not the next one.</summary>
    private protected static string Going(GnuInstructionDoc doc, uint after, uint next) =>
        doc.Operation.StartsWith("if ", StringComparison.Ordinal)
            ? next == after ? " The condition was false: no branch." : $" The condition was true: it branches to {Hex(next)}."
            : next != after ? $" PC goes to {Hex(next)}." : "";

    /// <summary>The registers that an instruction changed, given each with its value before and now.</summary>
    protected static string Changed(IEnumerable<(string Name, uint Before, uint Now)> registers)
    {
        string text = string.Join("; ", registers.Where(register => register.Before != register.Now)
            .Select(register => $"{register.Name} was {Hex(register.Before)}, now {Hex(register.Now)} ({(int)register.Now})"));
        return 0 < text.Length ? $" {text}." : "";
    }

    /// <summary>What the last instruction read and wrote.</summary>
    protected string AccessTexts() => string.Concat(Accesses.Select(access =>
        $" {(access.Write ? "Wrote" : "Read")} {Hex(access.Value & uint.MaxValue >> (32 - 8 * access.Size), 2 * access.Size)} {(access.Write ? "to" : "from")} {Hex(access.Address)}{PlaceName((int)access.Address)}."));

    private string PlaceName(int address)
    {
        string name = Named(address);
        return 0 == name.Length && Self.StackPointer <= address && InSram(address) ? " (the stack)" : name;
    }

    // ------------------------------------------------------------------ the serial line

    /// <summary>What a terminal sends to a receive pin: the levels, each at its cycle of <see cref="IProcessor.Cycles"/>, and the
    /// cycle from which the line is free again.</summary>
    private sealed class ReceiveLine
    {
        public readonly Queue<(long At, bool High)> Levels = new();
        public long FreeAt;
    }

    private readonly Dictionary<int, ReceiveLine> receiveLines = [];

    /// <summary>A serial port's settings: a bit's length in cycles, and the frame.</summary>
    protected sealed record SerialFrame(double BitCycles, int DataBits, bool Parity, bool Odd, double StopBits)
    {
        /// <summary>The settings in words, such as "115,200 baud, 8N1".</summary>
        public string Text(double clockHz) => FormattableString.Invariant($"{clockHz / BitCycles:N0} baud, {DataBits}{(!Parity ? 'N' : Odd ? 'O' : 'E')}{StopBits}");

        /// <summary>The bits of a frame, with the start bit.</summary>
        public double Bits => 1 + DataBits + (Parity ? 1 : 0) + StopBits;
    }

    protected void ClearReceiveLines() => receiveLines.Clear();

    /// <summary>The cycle at which a receive line changes next, or null.</summary>
    protected long? NextReceiveLevel
    {
        get
        {
            long? next = null;
            foreach (var line in receiveLines.Values)
            {
                if (line.Levels.TryPeek(out var level) && (null == next || next > level.At)) next = level.At;
            }
            return next;
        }
    }

    /// <summary>Drives a receive pin with the frames of these bytes, as a terminal at the program's own settings does. The line
    /// rests high from then on. Returns the cycle at which the first frame starts.</summary>
    protected double SendFrames(IReadOnlyList<byte> bytes, SerialFrame frame, int pin)
    {
        if (!receiveLines.TryGetValue(pin, out var line)) receiveLines[pin] = line = new ReceiveLine();
        double start = Math.Max(Self.Cycles + frame.BitCycles, line.FreeAt), at = start;
        DriveReceivePin(pin, true);
        foreach (var (high, bits) in bytes.SelectMany(value => Frame(value, frame.DataBits, frame.Parity, frame.Odd, frame.StopBits)))
        {
            line.Levels.Enqueue(((long)Math.Round(at), high));
            at += bits * frame.BitCycles;
        }
        line.FreeAt = (long)Math.Ceiling(at);
        return start;
    }

    /// <summary>Drives the receive pins with what their lines have come to by now.</summary>
    protected void DriveReceiveLines()
    {
        foreach (var (pin, line) in receiveLines)
        {
            while (line.Levels.TryPeek(out var level) && Self.Cycles >= level.At)
            {
                line.Levels.Dequeue();
                DriveReceivePin(pin, level.High);
            }
        }
    }
}
