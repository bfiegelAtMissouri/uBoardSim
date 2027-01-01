// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Debug;
using UBoardSim.Mc68hc11;

namespace UBoardSim.Ucsim.Processors;

/// <summary>
/// The part of an <see cref="IProcessor"/> that does not depend on the processor when it runs a chip of uBoardSim's: Step's order of
/// events, breakpoints, the pins' levels over time, and Step Back.
/// <para>
/// Those chips cannot undo an instruction, so Step Back and <see cref="RestoreState"/> run the program again from its start, with
/// the changes the user made at the same instructions.
/// </para>
/// </summary>
/// <typeparam name="TSelf">The processor itself, which <see cref="Change"/>'s changes are made to.</typeparam>
public abstract partial class ReplayedProcessor<TSelf> where TSelf : ReplayedProcessor<TSelf>, IProcessor
{
    /// <summary>At most this many level changes of a pin, and bytes sent, are kept.</summary>
    private const int MostEdges = 100_000, MostSent = 20_000;

    /// <summary>At most this many elements of a table are listed in Variable Watch.</summary>
    protected const int MostElements = 16;

    private readonly HashSet<int> breakpoints = [];
    private readonly List<(long Before, Action<TSelf> Change)> changes = [];
    private readonly Dictionary<int, List<byte>> sent = [];
    private List<Edge>[] edges = [];
    private long historyStart;
    private bool ended;

    private protected ReplayedProcessor(bool resumesPastBreak = false) => Execution = new CoreExecutionControl(1, IsBreakInstruction, resumesPastBreak);

    private TSelf Self => (TSelf)this;

    // ------------------------------------------------------------------ what the processors have in common

    public string HexPrefix => "0x";

    public bool LittleEndian => true;

    public string VariablesNote => $"The labels in .data and .bss. A table shows one row per element (up to {MostElements}). Edit a value in place; Add watches any address.";

    public string EndedText => "The program ended.";

    public int ModeIndex { get => 0; set { } }

    public virtual IReadOnlyList<ProcessorOption> Options => [];

    public virtual bool GetOption(string id) => false;

    public virtual void SetOption(string id, bool on)
    {
    }

    public string ObjectExtension => ".hex";

    private protected abstract ObjectFiles.ObjectLanguage ObjectLanguage { get; }

    public ObjectFiles.ObjectSource SourceFromObject(string text, string fileName) =>
        ObjectFiles.ObjectFileSource.Make(ObjectLanguage, text, fileName, Self.Assemble);

    public IReadOnlyList<int> UnmappedProgramBytes => [];

    public string? UnmappedProgramWarning => null;


    public bool StackDefined => null != Program;

    // ------------------------------------------------------------------ what a processor gives

    /// <summary>How many instructions Step Back runs again at most: about a second's work.</summary>
    protected abstract long MostReplayed { get; }

    /// <summary>A new chip with <see cref="Program"/> in it, at the program's first instruction.</summary>
    protected abstract void Restart();

    /// <summary>Why the program cannot go on at its counter, or null.</summary>
    protected abstract string? Astray();

    /// <summary>Runs one instruction, takes one interrupt, or waits. It puts a mistake in <see cref="PendingError"/>.</summary>
    protected abstract StepResult RunOne();

    /// <summary>Whether the instruction at an address is the one a debugger's breakpoints are made of.</summary>
    protected abstract bool IsBreakInstruction(uint address);

    /// <summary>Whether the chip still does something on its pins with the CPU at rest.</summary>
    protected abstract bool PeripheralsActive { get; }

    /// <summary>Called when the program starts to run again from its start for Step Back (true), and at the end (false).</summary>
    protected virtual void ReplayingChanged(bool replaying)
    {
    }

    /// <summary>What <see cref="RunOne"/> did.</summary>
    /// <param name="IsInstruction">Whether it was an instruction, which a breakpoint can be on.</param>
    /// <param name="AtRest">Whether the program does nothing more: it is in a loop that nothing interrupts.</param>
    protected readonly record struct StepResult(bool IsInstruction, bool AtRest);

    // ------------------------------------------------------------------ running

    public AssembledProgram? Program { get; private set; }

    public string? LastError { get; private set; }

    public int? LastInstructionAddress { get; protected set; }

    public long InstructionCount { get; private set; }

    /// <summary>The address of the instruction that runs, or that ran last.</summary>
    protected int CurrentInstruction { get; set; }

    /// <summary>The first mistake of the instruction that runs, which stops the program after it.</summary>
    protected string? PendingError { get; set; }

    /// <summary>Whether the program runs again for Step Back, when nobody watches it.</summary>
    protected bool Replaying { get; private set; }

    /// <summary>Whether the program has ended, or has stopped at an error.</summary>
    protected bool HasStopped => ended || null != LastError;

    public ISet<int> Breakpoints => breakpoints;

    public DataBreak? DataBreakpoint { get; set; }

    public bool PeripheralsRunOn { get; set; } = true;

    public Action<int, int, bool>? AccessObserver { get; set; }

    public void Load(AssembledProgram program, bool isReset = false)
    {
        Program = program;
        var outside = AppliedFromOutside().ToArray();
        changes.Clear();
        historyStart = 0;
        StartAgain();
        foreach (var change in outside) Change(change);
    }

    /// <summary>Puts the program at its start. The processor's constructor calls it too, for there is a chip without a program.</summary>
    protected void StartAgain()
    {
        InstructionCount = 0;
        LastError = null;
        LastInstructionAddress = null;
        PendingError = null;
        ended = false;
        volts = new double?[AnalogInputs.Count];
        Restart();
        StartFollowing();
    }

    public RunOutcome Step()
    {
        if (null == Program)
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
        if (!Replaying && Execution.HaltBefore(0, (uint)Self.ProgramCounter))
        {
            RememberAtHalt();
            return RunOutcome.Halted;
        }
        TakeDebuggersChanges();
        if ((Astray() ?? AstrayInProgram()) is { } reason)
        {
            LastError = Explained(reason, LastInstructionAddress);
            return RunOutcome.Error;
        }
        CurrentInstruction = Self.ProgramCounter;
        BeforeInstruction();
        var result = RunOne();
        AfterInstruction();
        ++InstructionCount;
        if (!Replaying)
        {
            Execution.AfterStep(0);
        }
        if (null != PendingError)
        {
            LastError = Explained(PendingError, UseAt(CurrentInstruction) is null ? null : CurrentInstruction); // an interrupt is no line's
            return RunOutcome.Error;
        }
        if (result.AtRest && !(PeripheralsRunOn && PeripheralsActive))
        {
            ended = true;
            return RunOutcome.Stopped;
        }
        if (Replaying)
        {
            return RunOutcome.Running;
        }
        if (result.IsInstruction && breakpoints.Contains(CurrentInstruction))
        {
            return RunOutcome.Breakpoint;
        }
        return DataBreakReached() ? RunOutcome.DataBreakpoint : RunOutcome.Running;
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

    private bool DataBreakReached()
    {
        if (DataBreakpoint is not { } wanted)
        {
            return false;
        }
        uint value;
        if (wanted.IsVariable)
        {
            if (Program?.Variables.FirstOrDefault(variable => wanted.Source == variable.Name) is not { } variable)
            {
                return false;
            }
            value = (uint)Self.ReadVariable(variable);
        }
        else
        {
            var registers = Self.Registers;
            int index = 0;
            while (registers.Count > index && !wanted.Source.Equals(registers[index].ShortName, StringComparison.OrdinalIgnoreCase)) ++index;
            if (registers.Count == index)
            {
                return false;
            }
            value = (uint)Self.ReadRegister(index);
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

    // ------------------------------------------------------------------ going back

    public int HistoryLimit => (int)MostReplayed;

    public bool CanStepBack => null != Program && historyStart < InstructionCount && MostReplayed >= InstructionCount;

    public bool StepBack()
    {
        if (!CanStepBack)
        {
            return false;
        }
        Replay(InstructionCount - 1);
        return true;
    }

    public void ClearHistory() => historyStart = InstructionCount;

    /// <summary>A change the user makes, made again at the same place when the program runs again.</summary>
    protected void Change(Action<TSelf> change)
    {
        changes.Add((InstructionCount, change));
        change(Self);
    }

    public void WriteVariable(WatchVariable variable, int value)
    {
        for (int k = 0; variable.Size > k; ++k)
        {
            Self.Poke(variable.Address + k, (byte)(value >> (8 * k)));
        }
    }

    /// <summary>Lets a program that has ended, or stopped at an error, go on: the user has moved the program counter.</summary>
    protected void Revive()
    {
        ended = false;
        LastError = null;
        PendingError = null;
    }

    /// <summary>Runs the program again from its start to <paramref name="count"/> instructions, with the user's changes.
    /// The last one runs as a step does, so that it can be explained.</summary>
    private void Replay(long count)
    {
        StartAgain();
        int next = 0;
        void Apply()
        {
            for (; changes.Count > next && changes[next].Before <= InstructionCount; ++next)
            {
                changes[next].Change(Self);
            }
        }
        Replaying = true;
        ReplayingChanged(true);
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
            Replaying = false;
            ReplayingChanged(false);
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
        Revive();
    }

    public ProcessorState SaveState() => new(Self.Info.Id, (Program, InstructionCount, changes.ToArray(), historyStart));

    public void RestoreState(ProcessorState state)
    {
        if (Self.Info.Id != state.ProcessorId ||
            state.Snapshot is not ValueTuple<AssembledProgram?, long, (long Before, Action<TSelf> Change)[], long>(var saved, var count, var made, var start))
        {
            throw new ArgumentException($"The state is not one of the processor {Self.Info.Name}.", nameof(state));
        }
        Program = saved;
        changes.Clear();
        changes.AddRange(made);
        Replay(count);
        historyStart = start;
    }

    // ------------------------------------------------------------------ the pins and the serial port over time

    public IReadOnlyList<Edge> PinEdges(int pin, long sinceCycle)
    {
        const int Fewest = 5; // enough to measure a period
        var changed = edges[pin];
        int from = changed.Count;
        while (0 < from && (changed.Count - from < Fewest || changed[from].Cycle > sinceCycle)) --from;
        return changed.GetRange(from, changed.Count - from);
    }

    /// <summary>The bytes the program has sent from its first serial port.</summary>
    protected IReadOnlyList<byte> Sent => SentFrom(0);

    /// <summary>The bytes the program has sent from a serial port, by its number.</summary>
    protected IReadOnlyList<byte> SentFrom(int port) => sent.TryGetValue(port, out var bytes) ? bytes : [];

    /// <summary>Starts to record the pins, from the levels they have at the program's start, and what the serial port
    /// sends.</summary>
    protected void StartRecording(IEnumerable<bool> levels)
    {
        sent.Clear();
        edges = levels.Select(level => new List<Edge> { new(0, level) }).ToArray();
    }

    /// <summary>Records a pin's level (an index into the pins of <see cref="StartRecording"/>) at a cycle, if it is another than
    /// before.</summary>
    protected void NotePin(int pin, bool level, long cycle)
    {
        if (edges.Length <= pin) return;
        var last = edges[pin][^1];
        if (level != last.Level) Append(edges[pin], new Edge(Math.Max(cycle, last.Cycle), level), MostEdges);
    }

    protected void NoteSent(byte value, int port = 0)
    {
        if (!sent.TryGetValue(port, out var bytes)) sent[port] = bytes = [];
        Append(bytes, value, MostSent);
    }

    private static void Append<T>(List<T> list, T item, int most)
    {
        if (most <= list.Count) list.RemoveRange(0, most / 2);
        list.Add(item);
    }

    /// <summary>Has the serial line send these bytes to the program, or says why it cannot.</summary>
    protected string? SendWhileRunning(IReadOnlyList<byte> bytes, Action<TSelf, byte[]> send)
    {
        if (null == Program) return "Assemble the program first.";
        if (HasStopped) return "The program has ended. Reset it to send to it.";
        byte[] copy = [.. bytes];
        Change(changed => send(changed, copy));
        return null;
    }

    /// <summary>The levels of a serial frame, each with its length in bits: the start bit, the data, a parity bit, and the stop
    /// bits.</summary>
    protected static IEnumerable<(bool High, double Bits)> Frame(byte value, int dataBits, bool parity, bool odd, double stopBits)
    {
        yield return (false, 1);
        int ones = 0;
        for (int k = 0; dataBits > k; ++k)
        {
            bool one = 8 > k && 0 != (value >> k & 1); // a ninth bit is 0
            if (one) ++ones;
            yield return (one, 1);
        }
        if (parity) yield return ((1 == (ones & 1)) != odd, 1);
        yield return (true, stopBits);
    }

    // ------------------------------------------------------------------ debugging

    /// <summary>The debugger's control, which outlives the chips that <see cref="Restart"/> makes.</summary>
    public CoreExecutionControl Execution { get; }

    public object DebugTarget => this;

    /// <summary>A debugger's reset.</summary>
    protected void ReloadForDebugger()
    {
        if (null != Program)
        {
            Load(Program, isReset: true);
        }
    }
}
