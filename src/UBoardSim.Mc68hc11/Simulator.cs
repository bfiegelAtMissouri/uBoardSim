// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Debug;
using UBoardSim.Hc11;

namespace UBoardSim.Mc68hc11;

public enum StopReason
{
    None,              // ran the requested number of instructions; still running
    Stopped,           // STOP instruction executed
    Breakpoint,        // stopped after executing an instruction that has a breakpoint
    DataBreakpoint,    // the register/variable breakpoint condition became true
    Error,             // run-time error (see Simulator.LastError)
    Waiting,           // WAI executed and no interrupt is pending
    NotLoaded,
    Halted,            // a debugger halted it before the next instruction (Simulator.Execution)
}

public enum DataBreakSource { RegisterA, RegisterB, RegisterD, RegisterX, RegisterY, RegisterSP, Variable }

public enum DataBreakCondition { Equal, NotEqual, Greater, Less }

/// <summary>Wookie's single Register/Variable breakpoint.</summary>
public sealed record DataBreakpoint(DataBreakSource Source, DataBreakCondition Condition, int Value, string? VariableName = null, bool Enabled = true);

/// <summary>The CPU registers at one moment.</summary>
public readonly record struct CpuState(byte A, byte B, ushort X, ushort Y, ushort SP, ushort PC, byte CCR)
{
    public ushort D => (ushort)((A << 8) | B);
}

/// <summary>An instruction that just ran: where, what, the registers before it, and the data bytes it read.</summary>
public sealed record LastStep(ushort Address, Hc11Opcode Instruction, CpuState Before, (ushort Address, byte Value)[] Reads);

/// <summary>One labeled byte in the Stack window, from SP+1 up to the stack base.</summary>
public sealed record StackEntry(int Index, ushort Address, byte Value, string Tag);

/// <summary>
/// Everything a <see cref="Simulator"/> holds at one moment except its settings (the processor mode, the behavior,
/// STOP ends the program) and its breakpoints: the registers, memory with each byte's initialized mark, the stack and
/// its labels, the ports, and the counts. <see cref="Simulator.SaveState"/> makes one and
/// <see cref="Simulator.RestoreState"/> puts it back.
/// </summary>
public sealed class SimulatorState
{
    internal (byte A, byte B, ushort X, ushort Y, ushort SP, ushort PC, byte CCR, ulong Cycles, bool Waiting) Regs;
    internal bool IrqAsserted, XirqAsserted;
    internal readonly byte[] Memory = new byte[0x10000];
    internal readonly bool[] Initialized = new bool[0x10000];
    internal readonly string?[] StackTags = new string?[0x10000];
    internal Hc11AssemblyResult? Program;
    internal bool StackDefined, StackTyped;
    internal ushort StackBase;
    internal ushort? WookieStackBase, LastErrorAddress, LastInstructionAddress, SkippedStopAddress;
    internal string? LastError;
    internal long InstructionCount;
    internal LastStep? Last;
    internal readonly List<int> UnmappedProgramBytes = new();
    internal readonly IoPorts.State Ports = new();
    internal readonly List<PinEvent> PinLog = new();
    internal readonly List<byte> Sent = new(), Typed = new();
    internal RegisterValues.State Values;
}

/// <summary>
/// Runs assembled programs on <see cref="Hc11Cpu"/> and reproduces Wookie's run-time checks:
/// "Trying to access memory at xxxx, but no memory mapped there", "Reading from uninitialized memory at xxxx",
/// "Illegal opcode fetched at xxxx", "Stack underflow", and "Stack-related instruction fetched at xxxx, but stack undefined"
/// (Wookie's wording).
/// As in Wookie 2.3.6 (observed by running it), a data error does not undo the instruction: the instruction finishes
/// (an uninitialized byte reads as its memory value, 0 after loading), the simulator stops after it, and running
/// again continues from there. Addresses in messages are hex without leading zeros, as Wookie writes them.
/// An illegal opcode, or a stack instruction before the stack is defined, stops before the instruction.
/// </summary>
public sealed partial class Simulator : IHc11Bus, IHc11ExecutionObserver, IHc11DebugTarget
{
    private readonly string?[] stackTags = new string?[0x10000];
    private readonly List<(int Address, byte Value, bool Init, string? Tag)> journal = new();
    private bool journaling;

    public MemoryMap Memory { get; } = new();

    /// <summary>Control registers and parallel I/O at $1000-$103F, active in Briefcase mode.</summary>
    public IoPorts Ports { get; } = new();

    /// <summary>
    /// $1000-$103F are I/O registers in both modes (Wookie 2.3.6 keeps them in Full Memory mode, where ports B and C
    /// read 0 as in the 68HC11's expanded mode).
    /// </summary>
    public bool IoActive => true;

    private bool IsIo(int address) => IoActive && IoPorts.Contains(address);
    public Hc11Cpu Cpu { get; }
    public Hc11AssemblyResult? Program { get; private set; }

    /// <summary>False until the program loads SP (LDS, TXS, or TYS).</summary>
    public bool StackDefined { get; private set; }

    /// <summary>SP value when the stack was defined; pulling above it is a stack underflow.</summary>
    public ushort StackBase
    {
        get => StackTyped ? WrittenAbove(stackBase) : stackBase;
        private set => stackBase = value;
    }

    private ushort stackBase;

    /// <summary>
    /// True when a person typed SP. The bytes that hold values above it then count as on the stack, so an exercise's starting values can be
    /// typed in and a single PULX or RTS tried on them.
    /// </summary>
    public bool StackTyped { get; private set; }

    private ushort WrittenAbove(ushort address)
    {
        int top = address;
        while (address + 256 > top && 0xFFFF > top && Memory.IsInitialized(top + 1) && true != Program?.LineOfAddress.ContainsKey(top + 1)) ++top;
        return (ushort)top;
    }

    public HashSet<ushort> Breakpoints { get; } = new();
    public DataBreakpoint? DataBreakpoint { get; set; }

    public string? LastError { get; private set; }
    public ushort? LastErrorAddress { get; private set; }
    public long InstructionCount { get; private set; }

    /// <summary>
    /// Called for every data read and write (including stack pushes and pulls) with the address of the instruction
    /// doing it, the data address, and whether it is a write. Used by the exercise checker; null in normal use.
    /// </summary>
    public Action<ushort, ushort, bool>? AccessObserver { get; set; }

    /// <summary>Address of the instruction currently executing (valid inside <see cref="AccessObserver"/>).</summary>
    public ushort CurrentInstructionAddress { get; private set; }

    /// <summary>Address of the most recently executed instruction (or interrupt entry point), if any.</summary>
    public ushort? LastInstructionAddress { get; private set; }

    public Simulator()
    {
        Cpu = new Hc11Cpu(this)
        {
            Observer = this,
            InternalIrq = () => IoActive && Ports.StafInterruptRequest,
            InternalInterrupt = () => Ports.TimerInterrupt,
        };
        Ports.Cycles = () => (long)Cpu.Cycles + Cpu.InstructionCycles + Cpu.ReadCycleAdjust;
        Ports.ExpandedMode = Memory.Mode != ProcessorMode.Briefcase;
        // The 68HC11 has no break instruction (SWI is an ordinary interrupt), so none halts the chip.
        Execution = new CoreExecutionControl(1, _ => false);
    }

    // ------------------------------------------------------------------ debug target

    /// <summary>
    /// A debugger's breakpoints, watchpoints, steps, and halts. They halt before an instruction, as a debugger's do,
    /// unlike <see cref="Breakpoints"/>, Wookie's, which stop after the instruction. <see cref="Step"/> returns
    /// <see cref="StopReason.Halted"/> while the chip is halted.
    /// </summary>
    public CoreExecutionControl Execution { get; }

    Hc11Cpu IHc11DebugTarget.DebugCpu => Cpu;

    byte? IHc11DebugTarget.DebugRead(uint address) =>
        0xFFFF < address || !Memory.IsMapped((int)address) ? null : Peek((int)address, out _);

    bool IHc11DebugTarget.DebugWrite(uint address, byte value)
    {
        if (0xFFFF < address || !Memory.IsMapped((int)address)) return false;
        Poke((int)address, value);
        return true;
    }

    void IHc11DebugTarget.DebugReset()
    {
        Reset();
        int vector = Cpu.VectorAddress(Hc11Cpu.VectorReset);
        Cpu.PC = (ushort)((Memory[vector] << 8) | Memory[vector + 1]);
    }

    /// <summary>True while the debugger has something to do before or after an instruction.</summary>
    private bool Debugging => Execution.Attached || Execution.Halted || Execution.HasWatches || 0 < Execution.Breakpoints.Count;

    // ------------------------------------------------------------------ saving and restoring

    /// <summary>Everything the simulator holds now except its settings and breakpoints (see <see cref="SimulatorState"/>).</summary>
    public SimulatorState SaveState()
    {
        var state = new SimulatorState
        {
            Regs = (Cpu.A, Cpu.B, Cpu.X, Cpu.Y, Cpu.SP, Cpu.PC, Cpu.CCR, Cpu.Cycles, Cpu.Waiting),
            IrqAsserted = Cpu.IrqAsserted,
            XirqAsserted = Cpu.XirqAsserted,
            Program = Program,
            StackDefined = StackDefined,
            StackBase = stackBase,
            StackTyped = StackTyped,
            WookieStackBase = WookieStackBase,
            LastError = LastError,
            LastErrorAddress = LastErrorAddress,
            LastInstructionAddress = LastInstructionAddress,
            SkippedStopAddress = SkippedStopAddress,
            InstructionCount = InstructionCount,
            Last = Last,
            Values = values.Current,
        };
        Memory.Save(state.Memory, state.Initialized);
        Array.Copy(stackTags, state.StackTags, stackTags.Length);
        state.UnmappedProgramBytes.AddRange(UnmappedProgramBytes);
        Ports.Save(state.Ports);
        state.PinLog.AddRange(Ports.PinLog);
        state.Sent.AddRange(Ports.Sent);
        state.Typed.AddRange(Ports.Typed);
        return state;
    }

    /// <summary>Puts back a state from <see cref="SaveState"/>. Step Back's history starts again.</summary>
    public void RestoreState(SimulatorState state)
    {
        (Cpu.A, Cpu.B, Cpu.X, Cpu.Y, Cpu.SP, Cpu.PC, Cpu.CCR, Cpu.Cycles, Cpu.Waiting) = state.Regs;
        Cpu.IrqAsserted = state.IrqAsserted;
        Cpu.XirqAsserted = state.XirqAsserted;
        Program = state.Program;
        StackDefined = state.StackDefined;
        StackBase = state.StackBase;
        StackTyped = state.StackTyped;
        WookieStackBase = state.WookieStackBase;
        LastError = state.LastError;
        LastErrorAddress = state.LastErrorAddress;
        LastInstructionAddress = state.LastInstructionAddress;
        SkippedStopAddress = state.SkippedStopAddress;
        InstructionCount = state.InstructionCount;
        Last = state.Last;
        Memory.Load(state.Memory, state.Initialized);
        Array.Copy(state.StackTags, stackTags, stackTags.Length);
        UnmappedProgramBytes.Clear();
        UnmappedProgramBytes.AddRange(state.UnmappedProgramBytes);
        Ports.Restore(state.Ports);
        Ports.PinLog.Clear();
        Ports.PinLog.AddRange(state.PinLog);
        Ports.Sent.Clear();
        Ports.Sent.AddRange(state.Sent);
        Ports.Typed.Clear();
        Ports.Typed.AddRange(state.Typed);
        pendingError = null;
        values.Changed(Registers);
        values.Current = state.Values;
        ClearHistory();
    }

    /// <summary>Follow the Motorola documents (the default) or Wookie 2.3.6 where they disagree.</summary>
    public Hc11Behavior Behavior
    {
        get => Cpu.Behavior;
        set
        {
            Cpu.Behavior = value;
            Ports.WookieBehavior = Hc11Behavior.Wookie == value;
        }
    }

    /// <summary>
    /// True (the default, as in Wookie): STOP ends the program. False: as on the chip, STOP
    /// does nothing until the program clears S, which reset sets (<see cref="Hc11Cpu.StopEndsProgram"/>). Takes effect at the next
    /// <see cref="Reset"/>.
    /// </summary>
    public bool StopEndsProgram
    {
        get => Cpu.StopEndsProgram;
        set => Cpu.StopEndsProgram = value;
    }

    /// <summary>The address of the first STOP since reset that did nothing because S was set, or null.</summary>
    public ushort? SkippedStopAddress { get; private set; }

    /// <summary>
    /// The stack base Wookie uses: the value in the last "LDS #value" line of the program, or null when there is none.
    /// Wookie takes it from the program text, not from the LDS instructions that run (see tools/measurements/wookie/WookieQuirks.md, "Stack").
    /// </summary>
    public ushort? WookieStackBase { get; private set; }

    public ProcessorMode Mode
    {
        get => Memory.Mode;
        set
        {
            Memory.Mode = value;
            Ports.ExpandedMode = ProcessorMode.Briefcase != value;
            Cpu.BootstrapVectors = ProcessorMode.RugWarriorBootstrap == value;
        }
    }

    /// <summary>
    /// Addresses of program bytes that <see cref="Load"/> could not place because no memory is mapped there
    /// in the current processor mode (for example data at $B000 in Briefcase mode).
    /// </summary>
    public List<int> UnmappedProgramBytes { get; } = new();

    /// <summary>
    /// Clears memory, loads the program image, and resets the CPU. PC starts at the address in the reset vector
    /// $FFFE-$FFFF, as on the 68HC11, except after Assemble with Wookie behavior, where it starts at the first instruction
    /// as in Wookie 2.3.6 (<paramref name="isReset"/> is false for Assemble, true for Reset). The two differ only when the
    /// program sets the reset vector itself (ORG $FFFE / FDB START). In Rug Warrior Bootstrap mode the program starts at
    /// $0000 either way.
    /// Bytes at unmapped addresses are skipped and listed in <see cref="UnmappedProgramBytes"/>.
    /// </summary>
    public void Load(Hc11AssemblyResult program, bool isReset = false)
    {
        Program = program;
        Memory.Clear();
        Array.Clear(stackTags);
        UnmappedProgramBytes.Clear();
        LoadVectors(program);
        foreach (var kv in program.Image)
        {
            if (Memory.IsMapped(kv.Key)) Memory[kv.Key] = kv.Value;
            else UnmappedProgramBytes.Add(kv.Key);
        }
        WookieStackBase = null;
        foreach (var line in program.Lines)
            if (line.Instruction is { Mnemonic: "LDS", Mode: Hc11AddressingMode.Immediate } && 3 <= line.Bytes.Count)
                WookieStackBase = (ushort)((line.Bytes[^2] << 8) | line.Bytes[^1]);
        Reset();
        if ((isReset || Hc11Behavior.Wookie != Behavior) && ProcessorMode.RugWarriorBootstrap != Mode)
            Cpu.PC = (ushort)((Memory[0xFFFE] << 8) | Memory[0xFFFF]);
    }

    /// <summary>
    /// Presets the vectors as Wookie 2.3.6 does when it loads a program (found by reading Wookie's memory and by running
    /// interrupts; tests/Hc11Golden/probes, V_* and P_rwb_swi). A program that sets a vector itself
    /// (ORG $FFF2 / FDB ISR) replaces the preset.
    /// <list type="bullet">
    /// <item>Full Memory and Rug Warrior Expanded: the reset vector ($FFFE) holds the program's start address; the
    ///       interrupt vectors are not set.</item>
    /// <item>Briefcase: each interrupt vector from $FFDA (PAI) to $FFF6 (SWI) points to a 3-byte "pseudo-vector" slot
    ///       in RAM from $00CA to $00F4, where a program puts a JMP to its routine (for example ORG $00EE / JMP ISR for
    ///       IRQ); $FFFE holds the program's start address. The WOOKIE Simulator Guide (Table 1, "Brief Case Interrupt
    ///       Vector Defaults") lists the same values.</item>
    /// <item>Rug Warrior Bootstrap: as in the 68HC11's bootstrap mode, the CPU reads its vectors from $BFC0-$BFFF, and
    ///       $BFDA-$BFF6 point to the same pseudo-vector slots ($00CA-$00F4); $FFFE holds $C000. Wookie's $BFF4 (XIRQ)
    ///       holds $F16C rather than $00F1, which looks like a Wookie error; the simulator uses $00F1.</item>
    /// </list>
    /// </summary>
    private void LoadVectors(Hc11AssemblyResult program)
    {
        int pseudoVectors = Mode switch
        {
            ProcessorMode.Briefcase => 0xFFDA,
            ProcessorMode.RugWarriorBootstrap => 0xBFDA,
            _ => -1,
        };
        if (0 <= pseudoVectors)
        {
            for (int k = 0; 15 > k; ++k)
            {
                int vector = pseudoVectors + 2 * k, slot = 0x00CA + 3 * k;
                Memory[vector] = (byte)(slot >> 8);
                Memory[vector + 1] = (byte)slot;
            }
        }
        int? reset = ProcessorMode.RugWarriorBootstrap == Mode ? 0xC000 : program.StartAddress;
        if (reset is int start)
        {
            Memory[0xFFFE] = (byte)(start >> 8);
            Memory[0xFFFF] = (byte)start;
        }
    }

    /// <summary>
    /// Clears all of memory to $00 and marks every byte uninitialized, without loading the program again. The registers
    /// and the I/O registers ($1000-$103F) keep their values. Back cannot undo it.
    /// </summary>
    public void ClearMemory()
    {
        Memory.Clear();
        Array.Clear(stackTags);
        UnmappedProgramBytes.Clear();
        ClearHistory();
    }

    /// <summary>Resets the CPU and stack tracking without reloading memory.</summary>
    public void Reset()
    {
        Cpu.Reset();
        // In Rug Warrior Bootstrap mode, as in the 68HC11's bootstrap mode, the program starts at $0000.
        Cpu.PC = ProcessorMode.RugWarriorBootstrap == Mode ? (ushort)0 : (ushort)(Program?.StartAddress ?? 0);
        StackDefined = false;
        StackBase = 0;
        StackTyped = false;
        LastError = null;
        LastErrorAddress = null;
        LastInstructionAddress = null;
        SkippedStopAddress = null;
        AtStop = false;
        InstructionCount = 0;
        Array.Clear(stackTags);
        Ports.Reset(0);
        values.Reset(Registers);
        ClearHistory();
    }

    // ------------------------------------------------------------------ execution

    // ------------------------------------------------------------------ stepping back

    /// <summary>How many instructions <see cref="StepBack"/> can undo.</summary>
    public const int HistoryLimit = 10_000;

    private sealed class HistoryEntry
    {
        public (byte A, byte B, ushort X, ushort Y, ushort SP, ushort PC, byte CCR, ulong Cycles, bool Waiting) Regs;
        public bool StackDefined, StackTyped;
        public ushort StackBase;
        public long InstructionCount;
        public ushort? LastInstructionAddress;
        public (int Address, byte Value, bool Init, string? Tag)[] Writes = [];
        public readonly IoPorts.State Ports = new();
        public RegisterValues.State Values;
    }

    private readonly HistoryEntry?[] history = new HistoryEntry?[HistoryLimit];
    private int historyNext, historyCount;

    /// <summary>True when <see cref="StepBack"/> has an instruction to undo.</summary>
    public bool CanStepBack => 0 < historyCount;

    /// <summary>Forgets the instructions that could be undone (after a load, a reset, or a change made by hand).</summary>
    public void ClearHistory() => historyCount = 0;

    /// <summary>
    /// Undoes the last instruction: the registers, the cycle count, the memory and stack bytes it wrote, and the
    /// registers, timer, pins, and input levels of the ports, as they were before it. The IRQ and XIRQ lines are not
    /// changed (they are held from outside the program). False when there is nothing to undo.
    /// </summary>
    public bool StepBack()
    {
        if (0 == historyCount) return false;
        historyNext = (historyNext + HistoryLimit - 1) % HistoryLimit;
        --historyCount;
        var entry = history[historyNext]!;
        for (int i = entry.Writes.Length - 1; 0 <= i; --i)
        {
            var (addr, value, init, tag) = entry.Writes[i];
            Memory.Restore(addr, value, init);
            stackTags[addr] = tag;
        }
        (Cpu.A, Cpu.B, Cpu.X, Cpu.Y, Cpu.SP, Cpu.PC, Cpu.CCR, Cpu.Cycles, Cpu.Waiting) = entry.Regs;
        (StackDefined, StackBase, StackTyped) = (entry.StackDefined, entry.StackBase, entry.StackTyped);
        InstructionCount = entry.InstructionCount;
        LastInstructionAddress = entry.LastInstructionAddress;
        LastError = null;
        LastErrorAddress = null;
        AtStop = false;
        Last = null;
        Ports.Restore(entry.Ports);
        values.Changed(Registers);
        values.Current = entry.Values;
        return true;
    }

    /// <summary>
    /// The last instruction <see cref="Step"/> ran, for explaining it: its address and table entry, the registers before
    /// it, and the data bytes it read (not the opcode and operand bytes, which are in memory at the address).
    /// Null after an interrupt entry, a wait, or a faulting instruction.
    /// </summary>
    public LastStep? Last { get; private set; }

    private readonly List<(ushort Address, byte Value)> reads = new();

    public StopReason Step()
    {
        if (null == Program) return StopReason.NotLoaded;
        if (!Debugging) return StepInstruction();
        if (Execution.HaltBefore(0, Cpu.PC)) return StopReason.Halted;
        var reason = StepInstruction();
        Execution.AfterStep(0);
        return StopReason.None == reason && Execution.Halted ? StopReason.Halted : reason;
    }

    private StopReason StepInstruction()
    {
        Last = null;
        AtStop = false;
        reads.Clear();

        var regs = (Cpu.A, Cpu.B, Cpu.X, Cpu.Y, Cpu.SP, Cpu.PC, Cpu.CCR, Cpu.Cycles, Cpu.Waiting);
        var stackState = (StackDefined, stackBase, StackTyped);
        var entry = history[historyNext] ??= new HistoryEntry();
        entry.Regs = regs;
        (entry.StackDefined, entry.StackBase, entry.StackTyped) = stackState;
        entry.InstructionCount = InstructionCount;
        entry.LastInstructionAddress = LastInstructionAddress;
        Ports.Save(entry.Ports);
        values.Changed(Registers);
        entry.Values = values.Current;
        journal.Clear();
        journaling = true;
        CurrentInstructionAddress = Cpu.PC;
        Hc11StepInfo info;
        try
        {
            Cpu.Step();
            info = Cpu.StepResult;
        }
        catch (Hc11BusException ex)
        {
            Rollback();
            (Cpu.A, Cpu.B, Cpu.X, Cpu.Y, Cpu.SP, Cpu.PC, Cpu.CCR, Cpu.Cycles, Cpu.Waiting) = regs;
            (StackDefined, StackBase, StackTyped) = stackState;
            pendingError = null;
            values.Current = entry.Values;
            LastError = ex.Message;
            LastErrorAddress = ex.Address;
            return StopReason.Error;
        }
        finally
        {
            journaling = false;
        }

        // The instruction ran (a faulting one was rolled back above and is not kept).
        entry.Writes = 0 == journal.Count ? [] : journal.ToArray();
        if (null != info.Instruction && null == info.Interrupt)
            Last = new LastStep(info.Address, info.Instruction, new CpuState(regs.A, regs.B, regs.X, regs.Y, regs.SP, regs.PC, regs.CCR),
                                reads.ToArray());
        CheckUse(info, new CpuState(regs.A, regs.B, regs.X, regs.Y, regs.SP, regs.PC, regs.CCR), regs.Waiting);
        historyNext = (historyNext + 1) % HistoryLimit;
        if (historyCount < HistoryLimit) ++historyCount;

        if (null != pendingError)
        {
            // Wookie finishes the instruction, then reports the first error it met.
            if (IoActive) Ports.Sample((long)Cpu.Cycles);
            ++InstructionCount;
            LastInstructionAddress = info.Address;
            LastError = $"Instruction at {info.Address:x}: {pendingError}";
            LastErrorAddress = info.Address;
            pendingError = null;
            return StopReason.Error;
        }

        if (IoActive) Ports.Sample((long)Cpu.Cycles);
        if (Hc11StepOutcome.Waiting == info.Outcome && null == info.Instruction) return StopReason.Waiting;
        ++InstructionCount;
        LastInstructionAddress = info.Address;
        if (Hc11StepOutcome.Stopped == info.Outcome)
        {
            AtStop = true;
            Cpu.PC = info.Address;           // as in Wookie, PC stays on the STOP instruction
            return StopReason.Stopped;
        }
        if (null == SkippedStopAddress && null == info.Interrupt && "STOP" == info.Instruction?.Mnemonic)
            SkippedStopAddress = info.Address;
        if (null != info.Instruction && Breakpoints.Contains(info.Address)) return StopReason.Breakpoint;
        if (DataBreakpointHit()) return StopReason.DataBreakpoint;
        if (Hc11StepOutcome.Waiting == info.Outcome) return StopReason.Waiting;
        return StopReason.None;
    }

    /// <summary>
    /// Runs up to <paramref name="maxInstructions"/> instructions. A UI calls this repeatedly from a timer,
    /// which keeps the UI responsive and works in a browser, where background threads are not available.
    /// </summary>
    public StopReason Run(int maxInstructions)
    {
        for (int i = 0; i < maxInstructions; ++i)
        {
            var r = Step();
            if (StopReason.Waiting == r && (Cpu.IrqPending || Cpu.XirqAsserted || TimerCanWake)) continue;
            if (StopReason.None != r) return r;
        }
        return StopReason.None;
    }

    /// <summary>True when an enabled timer interrupt can end a WAI (the I bit is clear and TMSK1 or TMSK2 enables one).</summary>
    private bool TimerCanWake => !Cpu.Flag(Hc11Ccr.I) && Ports.TimerInterruptsEnabled;

    private bool DataBreakpointHit()
    {
        var bp = DataBreakpoint;
        if (null == bp || !bp.Enabled) return false;
        int? value = bp.Source switch
        {
            DataBreakSource.RegisterA => Cpu.A,
            DataBreakSource.RegisterB => Cpu.B,
            DataBreakSource.RegisterD => Cpu.D,
            DataBreakSource.RegisterX => Cpu.X,
            DataBreakSource.RegisterY => Cpu.Y,
            DataBreakSource.RegisterSP => Cpu.SP,
            DataBreakSource.Variable => ReadVariable(bp.VariableName),
            _ => null,
        };
        if (null == value) return false;
        return bp.Condition switch
        {
            DataBreakCondition.Equal => value == bp.Value,
            DataBreakCondition.NotEqual => value != bp.Value,
            DataBreakCondition.Greater => value > bp.Value,
            DataBreakCondition.Less => value < bp.Value,
            _ => false,
        };
    }

    /// <summary>
    /// Sets SP from the user interface (editing the SP register). This defines the stack; the bytes that hold values above the new SP
    /// are on it (<see cref="StackTyped"/>).
    /// </summary>
    public void SetStackPointer(ushort sp)
    {
        ClearHistory();
        Cpu.SP = sp;
        StackDefined = true;
        StackBase = sp;
        StackTyped = Hc11Behavior.Wookie != Behavior;
    }

    /// <summary>Value at an address for display: the I/O register value in Briefcase mode, otherwise memory.</summary>
    public byte Peek(int address, out bool initialized)
    {
        if (IsIo(address))
        {
            initialized = true;
            return Ports.Peek(address - IoPorts.Base);
        }
        initialized = Memory.IsInitialized(address);
        return Memory[address];
    }

    /// <summary>Writes one byte from the user interface (memory, or an I/O register in Briefcase mode).</summary>
    public void Poke(int address, byte value)
    {
        ClearHistory();
        if (IsIo(address)) Ports.Write(address, value);
        else Memory[address] = value;
        if (IoActive) Ports.Sample((long)Cpu.Cycles);
    }

    /// <summary>Writes a variable's value (1 or 2 bytes, big-endian) from the user interface.</summary>
    public void WriteVariable(Hc11Variable variable, int value)
    {
        ClearHistory();
        if (2 == variable.Size)
        {
            Memory[variable.Address] = (byte)(value >> 8);
            Memory[variable.Address + 1] = (byte)value;
        }
        else
        {
            Memory[variable.Address] = (byte)value;
        }
    }

    /// <summary>Current value of a variable (1 or 2 bytes, big-endian), or null if unknown.</summary>
    public int? ReadVariable(string? name)
    {
        var v = Program?.Variables.FirstOrDefault(x => x.Name == name);
        if (null == v) return null;
        return 2 == v.Size ? (Memory[v.Address] << 8) | Memory[v.Address + 1] : Memory[v.Address];
    }

    /// <summary>Stack contents from SP+1 to the stack base, labeled by the source of each byte.</summary>
    public List<StackEntry> StackContents()
    {
        var list = new List<StackEntry>();
        if (!StackDefined) return list;
        int i = 0;
        for (int a = Cpu.SP + 1; a <= StackBase && 0xFFFF >= a; ++a)
            list.Add(new StackEntry(i++, (ushort)a, Memory[a], stackTags[a] ?? ""));
        return list;
    }

    private void Rollback()
    {
        for (int i = journal.Count - 1; 0 <= i; --i)
        {
            var (addr, value, init, tag) = journal[i];
            Memory.Restore(addr, value, init);
            stackTags[addr] = tag;
        }
        journal.Clear();
    }

    private string? pendingError;

    /// <summary>Records a data error; the instruction continues, and <see cref="Step"/> reports the first error after it.</summary>
    /// <summary>
    /// Records a run-time error; the simulator stops after the instruction. When an instruction meets several errors,
    /// Wookie 2.3.6 reports "Stack underflow" if it was one of them, and otherwise the last one (LDD of two
    /// uninitialized bytes names the second address); the simulator does the same with Hc11Behavior.Wookie. With
    /// Hc11Behavior.Specification it reports the first.
    /// </summary>
    private void Fault(string message)
    {
        if (Hc11Behavior.Wookie == Behavior && "Stack underflow" != pendingError) pendingError = message;   // underflow wins
        else pendingError ??= message;
    }

    private void Record(ushort address)
    {
        if (journaling) journal.Add((address, Memory[address], Memory.IsInitialized(address), stackTags[address]));
    }

    // ------------------------------------------------------------------ IHc11Bus and IHc11ExecutionObserver

    byte IHc11Bus.Fetch8(ushort address)
    {
        if (IsIo(address) || !Memory.IsMapped(address) || !Memory.IsInitialized(address))
            throw new Hc11BusException($"Illegal opcode fetched at {address:x}", address, illegalOpcode: true);
        return Memory[address];
    }

    bool IHc11ExecutionObserver.TrapVectorSet(ushort vector) =>
        Memory.IsMapped(vector) && Memory.IsInitialized(vector) && Memory.IsMapped(vector + 1) && Memory.IsInitialized(vector + 1);

    /// <summary>The source of the byte the CPU is about to push (set by Pushing, used by the write that follows), or
    /// null when the next write is not a push.</summary>
    private string? pushTag;

    byte IHc11Bus.Read8(ushort address)
    {
        AccessObserver?.Invoke(CurrentInstructionAddress, address, false);
        if (Execution.HasWatches) Execution.Accessed(0, address, 1, false);
        // A pull from $1000-$103F reads the register, as any read there does, on the chip and in Wookie
        // (tests/Hc11Golden/probes/P_stack_in_registers).
        if (IsIo(address))
        {
            byte io = Ports.Read(address);
            reads.Add((address, io));
            return io;
        }
        if (!Memory.IsMapped(address))
        {
            Fault($"Trying to access memory at {address:x}, but no memory mapped there");
            return 0;
        }
        if (!Memory.IsInitialized(address)) Fault($"Reading from uninitialized memory at {address:x}");
        reads.Add((address, Memory[address]));
        return Memory[address];
    }

    void IHc11Bus.Write8(ushort address, byte value)
    {
        AccessObserver?.Invoke(CurrentInstructionAddress, address, true);
        if (Execution.HasWatches) Execution.Accessed(0, address, 1, true);
        string? tag = pushTag;
        pushTag = null;
        // A push to $1000-$103F writes the register, as any write there does, on the chip and in Wookie.
        if (IsIo(address))
        {
            Ports.Write(address, value);
            if (null != tag && Memory.IsMapped(address)) stackTags[address] = tag;
            return;
        }
        if (!Memory.IsMapped(address))
        {
            Fault($"Trying to access memory at {address:x}, but no memory mapped there");
            return;
        }
        Record(address);
        values.Written(address);
        Memory[address] = value;
        stackTags[address] = tag; // a store into the stack replaces whatever was pushed there
    }

    void IHc11ExecutionObserver.Pushing(ushort address, string tag) => pushTag = tag;

    void IHc11ExecutionObserver.Pulling(ushort address)
    {
        // Wookie checks for underflow only once the stack is defined (an RTI with no stack defined reports the
        // uninitialized bytes it pulls instead).
        if (address > StackBase && (StackDefined || Hc11Behavior.Specification == Behavior)) Fault("Stack underflow");
    }

    void IHc11ExecutionObserver.StackInstruction(ushort instructionAddress)
    {
        if (!StackDefined)
            throw new Hc11BusException($"Stack-related instruction fetched at {instructionAddress:x}, but stack undefined", instructionAddress);
    }

    void IHc11ExecutionObserver.StackPointerLoaded(ushort sp, bool setsBase)
    {
        if (Hc11Behavior.Wookie == Behavior)
        {
            // Wookie: the stack base is the value of the last "LDS #value" line in the program. Loading SP (by LDS in
            // any addressing mode, TXS, or TYS) with exactly that value defines the stack; until then every stack
            // instruction is "stack undefined". Once the stack is defined, loading SP above the base is a stack
            // underflow. (Found by running test programs in Wookie 2.3.6; see tools/measurements/wookie/WookieQuirks.md, "Stack".)
            if (!StackDefined)
            {
                if (WookieStackBase is ushort b && sp == b)
                {
                    StackDefined = true;
                    StackBase = b;
                }
            }
            else if (sp > StackBase) Fault("Stack underflow");
            return;
        }
        if (!StackDefined || setsBase)
        {
            StackDefined = true;
            StackBase = sp;
            StackTyped = false;
        }
    }

    void IHc11ExecutionObserver.StackPointerAdjusted(ushort oldSp, ushort newSp)
    {
        if (newSp > StackBase && newSp > oldSp) Fault("Stack underflow");
        if (newSp < oldSp) stackTags[oldSp] = ""; // DES opens an unlabeled hole
    }
}
