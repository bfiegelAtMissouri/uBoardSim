// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;

namespace UBoardSim.Ucsim.Processors;

/// <summary>
/// Common mistakes that a chip runs through without a word: a register or flag used before it has a value, a lost return address, a
/// program that runs into its data or into a subroutine. They stop the program here, with a message that says what likely caused them.
/// </summary>
public abstract partial class ReplayedProcessor<TSelf>
{
    private readonly RegisterValues values = new();
    private readonly List<(int Address, int Size, bool Write)> instructionAccesses = [];

    /// <summary>The stack pointer at each call that has not returned, for a processor whose calls push the return address.</summary>
    private readonly List<int> callFrames = [];

    /// <summary>The calls not yet returned from, by return address. A return to an address with none left repeats an old one.</summary>
    private readonly Dictionary<int, int> openReturns = [];

    /// <summary>The subroutines called so far, with the line of a call.</summary>
    private readonly Dictionary<int, int> called = [];

    private long[]? atHalt;
    private int depth, stackBefore, stackAtStart, onwardTo;

    /// <summary>Stops at these mistakes (the default). A test of single instructions turns it off.</summary>
    public bool CheckMistakes { get; set; } = true;

    // ------------------------------------------------------------------ what a processor gives

    /// <summary>The registers and flags that have no value at the program's start.</summary>
    protected abstract ulong MissingAtStart { get; }

    /// <summary>What the instruction at an address does with the registers, and its length; null when none ran there.</summary>
    protected abstract (RegisterUse Use, int Length)? UseAt(int address);

    /// <summary>The data accesses of the instruction that ran, in their order.</summary>
    protected abstract void CollectAccesses(List<(int Address, int Size, bool Write)> into);

    /// <summary>The registers and flags of an entry of <see cref="IProcessor.Registers"/>.</summary>
    protected abstract ulong MaskOf(int index);

    /// <summary>The registers whose use an access to the registers' own data addresses is, or 0.</summary>
    protected virtual ulong RegistersAt(int address) => 0;

    /// <summary>The name of the first register or flag in a mask, or of the pointer that two of them make.</summary>
    protected abstract string NameOf(ulong registers);

    protected abstract bool IsFlag(ulong registers);

    /// <summary>An instruction that gives a register a value, as an example.</summary>
    protected abstract string LoadExample(ulong registers);

    /// <summary>Instructions that give a pointer a variable's address, as an example.</summary>
    protected abstract string AddressExample(ulong registers);

    /// <summary>How to load an address and a value, for a pointer that holds no address.</summary>
    protected abstract string PointerAdvice(ulong registers);

    protected abstract string ReturnInstruction { get; }

    /// <summary>The register that a call puts the return address in, or null when calls push it.</summary>
    protected abstract string? LinkRegister { get; }

    /// <summary>How a subroutine that calls another saves and restores the return address.</summary>
    protected virtual string LinkAdvice => "";

    /// <summary>What a routine does before it stores in the stack, or "" when push does all of it.</summary>
    protected virtual string StackAdvice => "";

    /// <summary>Why a variable at an address has no value, or "" when the program must give it one.</summary>
    protected virtual string Unfilled(int address) => "";

    /// <summary>The chip's name, as a sentence starts with it.</summary>
    protected abstract string ChipName { get; }

    /// <summary>Whether a directive among the instructions makes data, and not room or an instruction by its number.</summary>
    protected static bool IsDataDirective(string directive) =>
        directive.TrimStart('.').ToLowerInvariant() is "byte" or "half" or "hword" or "word" or "short" or "long" or "int" or "2byte" or "4byte" or "8byte" or "quad" or "dword"
            or "ascii" or "asciz" or "string" or "space" or "skip" or "zero" or "fill" or "float" or "double" or "db" or "dw";

    /// <summary>
    /// The bytes that only fill .data up to an alignment: between its values, and after them up to the end of a unit of
    /// <paramref name="unit"/> bytes. The start-up code makes them 0, but a program that reads them has left its table.
    /// </summary>
    protected IEnumerable<int> Padding(int low, int high, int unit)
    {
        if (!CheckMistakes || null == Program) yield break;
        int end = low;
        foreach (var line in Program.Lines.Where(line => 0 < line.Bytes.Count && (line.Address & AddressMask) is int at && low <= at && high > at)
            .OrderBy(line => line.Address))
        {
            int start = line.Address!.Value & AddressMask;
            bool aligns = line.Mnemonic?.TrimStart('.').ToLowerInvariant() is "align" or "balign" or "p2align" or "balignw" or "balignl";
            for (int address = start; aligns && start + line.Bytes.Count > address; ++address) yield return address;
            end = Math.Max(end, start + line.Bytes.Count);
        }
        for (; low < end && 0 != end % unit && !Program.DataSizes.Any(of => Program.Symbols.TryGetValue(of.Key, out int at) && at <= end && at + of.Value > end); ++end)
            yield return end;
    }

    /// <summary>The bits of a line's address, without what a linker adds to tell SRAM from flash.</summary>
    protected virtual int AddressMask => -1;

    // ------------------------------------------------------------------ following the program

    private bool HasLinkRegister => null != LinkRegister;

    /// <summary>Forgets what the program has set and called, at its start and after a reset of the chip.</summary>
    protected void StartFollowing()
    {
        values.Reset(MissingAtStart);
        callFrames.Clear();
        openReturns.Clear();
        called.Clear();
        depth = 0;
        onwardTo = -1;
        atHalt = null;
        stackAtStart = Self.StackPointer;
    }

    /// <summary>Takes registers as set after a person gave them values.</summary>
    protected void Define(int index) => values.Define(MaskOf(index));

    /// <summary>What has a value, for hardware that moves registers itself.</summary>
    private protected RegisterValues Values => values;

    private long[] ReadRegisters()
    {
        var now = new long[Self.Registers.Count];
        for (int k = 0; now.Length > k; ++k) now[k] = Self.ReadRegister(k);
        return now;
    }

    private void RememberAtHalt() => atHalt ??= ReadRegisters();

    /// <summary>A debugger may have written registers while the program was halted.</summary>
    private void TakeDebuggersChanges()
    {
        if (null == atHalt) return;
        var now = ReadRegisters();
        for (int k = 0; now.Length > k; ++k)
        {
            if (now[k] != atHalt[k]) Define(k);
        }
        atHalt = null;
    }

    private void BeforeInstruction() => stackBefore = Self.StackPointer;

    private void AfterInstruction()
    {
        int address = CurrentInstruction, next = Self.ProgramCounter;
        onwardTo = -1;
        instructionAccesses.Clear();
        CollectAccesses(instructionAccesses);
        if (UseAt(address) is not var (use, length))
        {
            foreach (var (place, size, write) in instructionAccesses)
            {
                if (write) values.Written(place, size); // an interrupt's saved registers
            }
            return;
        }
        ulong inRegisters = 0;
        foreach (var (place, _, write) in instructionAccesses)
        {
            ulong reached = RegistersAt(place);
            if (0 == reached) continue;
            if (write) values.Define(reached);
            else inRegisters |= reached;
        }
        ulong unset = inRegisters & values.Missing;
        values.Define(inRegisters);
        // A pointer without a value may reach a register: the pointer is the cause.
        if (values.Executed(use, instructionAccesses) is var used and not 0) unset = used;
        if (!CheckMistakes) return;
        if (0 != unset && (null == PendingError || 0 != ((use.Uses | inRegisters) & unset)))
        {
            // What follows from the missing value, such as an address with no memory, is not the cause.
            PendingError = $"{Mnemonic(address)} uses {NameOf(unset)}, which has no value yet";
            missingRegisters = unset;
            return;
        }
        switch (use.Flow)
        {
            case InstructionFlow.Call: Called(address, address + length, next); break;
            case InstructionFlow.Return: Returned(address, next); break;
            default:
                if (address + length == next) onwardTo = next;
                break;
        }
    }

    private ulong missingRegisters;

    private void Called(int address, int returnAddress, int target)
    {
        ++depth;
        if (null != LineAt(target)) called.TryAdd(target, address);
        if (HasLinkRegister) openReturns[returnAddress] = openReturns.GetValueOrDefault(returnAddress) + 1;
        else callFrames.Add(stackBefore);
    }

    private void Returned(int address, int target)
    {
        onwardTo = target; // where the program goes on after the call
        if (HasLinkRegister)
        {
            if (!openReturns.TryGetValue(target, out int open)) return;
            if (0 < open)
            {
                openReturns[target] = open - 1;
                depth = Math.Max(0, depth - 1);
                return;
            }
            PendingError ??= $"{Mnemonic(address)} returns to {Address(target)} again, though that call has returned already";
            return;
        }
        int extra = (0 < callFrames.Count ? callFrames[^1] - 2 : stackAtStart) - stackBefore;
        if (0 != extra && null == LineAt(target))
        {
            PendingError = $"{Mnemonic(address)} went to {Address(target)}, which is no return address";
            unevenBytes = extra;
        }
        // An address that the program pushed itself is a jump, and leaves the calls as they are.
        while (0 < callFrames.Count && callFrames[^1] - 2 <= stackBefore) callFrames.RemoveAt(callFrames.Count - 1);
        depth = callFrames.Count;
    }

    private int unevenBytes;

    /// <summary>Whether the program is about to run data, or has run on into a subroutine.</summary>
    private string? AstrayInProgram()
    {
        if (!CheckMistakes || null == Program) return null;
        int address = Self.ProgramCounter;
        if (0 < Program.DataInCode.Count && Program.DataInCode.TryGetValue(address, out int number) && !Program.LineOfAddress.ContainsKey(address))
        {
            return $"The program ran into its data at {Address(address)} (line {number}), which is not an instruction";
        }
        if (0 < called.Count && 0 == depth && address == onwardTo && called.TryGetValue(address, out int caller))
        {
            return $"The program ran on into the subroutine {LabelAt(address)}, which line {LineAt(caller)?.LineNumber} calls";
        }
        return null;
    }

    /// <summary>What to say after a program's end about its stack.</summary>
    public string RunNote
    {
        get
        {
            int left = stackAtStart - Self.StackPointer;
            return ended && HasLinkRegister && 0 == depth && 0 < left && AfterMain
                ? $" {left} bytes are left on the stack: add to sp before the end what the program took from it." : "";
        }
    }

    /// <summary>Whether main has returned.</summary>
    protected abstract bool AfterMain { get; }

    // ------------------------------------------------------------------ saying what happened

    private string Address(int address) => "0x" + address.ToString("X" + (HasLinkRegister ? 8 : 4), CultureInfo.InvariantCulture);

    private ProgramLine? LineAt(int address) => null != Program && Program.LineOfAddress.TryGetValue(address, out int number) ? Program.Line(number) : null;

    private string Mnemonic(int address) => LineAt(address)?.Instruction ?? "The instruction";

    private string LabelAt(int address)
    {
        if (null == Program) return "";
        int line = LineAt(address)?.LineNumber ?? 0;
        return Program.Lines.LastOrDefault(l => null != l.Label && line >= l.LineNumber && Program.Symbols.TryGetValue(l.Label, out int at) && address == (at & ~1))?.Label ?? Address(address);
    }

    /// <summary>The address of an uninitialized read, for the message's explanation.</summary>
    protected int? MistakenAddress { get; set; }

    /// <summary>A mistake's message with the line it is on, and what most likely caused it.</summary>
    private string Explained(string error, int? address)
    {
        if (null == Program || address is not int at || LineAt(at) is not { } line) return error;
        string text = $"{line.Mnemonic} {line.OperandText}".Trim();
        string cause = Cause(error, at, line);
        MistakenAddress = null;
        return 0 == cause.Length ? $"{error}. Line {line.LineNumber}: {text}" : $"{error}. Line {line.LineNumber} ({text}): {cause}";
    }

    private string Cause(string error, int address, ProgramLine line)
    {
        if (error.Contains("no value yet", StringComparison.Ordinal))
        {
            ulong pointer = UseAt(address) is var (made, _) && 0 != (made.Base & missingRegisters) ? made.Base : 0;
            return IsFlag(missingRegisters)
                ? $"no instruction has set the flags yet. {(LoadExample(missingRegisters) is { Length: > 0 } start ? start : "Compare or test a value first.")}"
                : $"{ChipName} starts with anything in {NameOf(missingRegisters)}, not 0. Give it a value first, for example with {(0 != pointer ? AddressExample(pointer) : LoadExample(missingRegisters))}.";
        }
        if (error.Contains("ran into its data", StringComparison.Ordinal)) return $"put {ReturnInstruction}, or a jump, before the data.";
        if (error.Contains("ran on into", StringComparison.Ordinal))
            return $"the subroutine comes next in memory, so it runs again without a call. End the main program with {ReturnInstruction}, or with a loop, before it.";
        if (error.Contains("again, though", StringComparison.Ordinal)) return $"a call puts its own return address in {LinkRegister}, over the one that was there. {LinkAdvice}";
        if (error.Contains("no return address", StringComparison.Ordinal))
        {
            string amount = $"{Math.Abs(unevenBytes)} byte{(1 == Math.Abs(unevenBytes) ? "" : "s")}";
            return 0 < unevenBytes ? $"{amount} pushed and not popped {(1 == unevenBytes ? "is" : "are")} still on the stack, above the return address. Pop everything before {ReturnInstruction}."
                : $"{amount} of the return address {(-1 == unevenBytes ? "is" : "are")} popped already. Pop only what was pushed.";
        }
        if (error.Contains("Stack underflow", StringComparison.Ordinal) && line.IsReturn)
            return "nothing called this code, so there is no return address. A program starts at main: write .global main, and the label main: before its first instruction.";
        if (error.Contains("uninitialized memory", StringComparison.Ordinal) && MistakenAddress is int place && null != Program?.DataSizes)
        {
            if (Unfilled(place) is { Length: > 0 } unfilled) return unfilled;
            foreach (var (name, size) in Program.DataSizes)
            {
                if (0 < size && Program.Symbols.TryGetValue(name, out int start) && start + size == place)
                    return $"this is just past the end of {name}. Does the loop stop at the last element?";
            }
            if (Program.Lines.Any(line => 0 < line.Bytes.Count && line.Address is int at && (at & AddressMask) <= place && (at & AddressMask) + line.Bytes.Count > place))
                return "this byte only fills the room that .align made after the data before it. Does the loop stop at the last element?";
        }
        if (error.Contains("Stack underflow", StringComparison.Ordinal)) return StackAdvice;
        if (error.Contains("bit 0 is 0", StringComparison.Ordinal) && line.IsReturn && "pop".Equals(line.Mnemonic, StringComparison.OrdinalIgnoreCase))
            return "pop and push must name the same registers, with pc in the place of lr: push {r4, lr} goes with pop {r4, pc}.";
        if ((error.Contains("There is nothing", StringComparison.Ordinal) || error.Contains("not a multiple", StringComparison.Ordinal) || error.Contains("boot ROM", StringComparison.Ordinal))
            && UseAt(address) is var (use, _) && 0 != use.Base)
        {
            return PointerAdvice(use.Base);
        }
        return "";
    }
}
