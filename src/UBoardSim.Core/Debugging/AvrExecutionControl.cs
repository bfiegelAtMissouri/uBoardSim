// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Core.Cpu;

namespace UBoardSim.Core.Debugging;

/// <summary>Why a board halted for a debugger.</summary>
public enum AvrHaltReason
{
    /// <summary>The next instruction is at a breakpoint.</summary>
    Breakpoint,

    /// <summary>The next instruction is BREAK.</summary>
    BreakInstruction,

    /// <summary>A single step finished.</summary>
    Step,

    /// <summary>The debugger asked the board to stop (GDB's Ctrl-C).</summary>
    Interrupt,

    /// <summary>An instruction read or wrote a watched data address.</summary>
    Watchpoint,
}

/// <summary>
/// A debugger's control of a board's execution: breakpoints, single steps, watchpoints on data addresses, and halting.
/// While the board is halted it runs no instructions and its time does not advance, so a circuit around it waits too.
/// A board checks <see cref="HaltBefore"/> before each instruction and calls <see cref="AfterInstruction"/> after it.
/// With a debugger attached (<see cref="Attached"/>), BREAK halts the board, as it does with on-chip debugging
/// enabled; otherwise it runs as NOP.
/// </summary>
public sealed class AvrExecutionControl
{
    private readonly AvrCpu cpu;
    private readonly HashSet<int> breakpoints = [];
    private const ushort BreakOpcode = 0x9598;

    /// <summary>The instruction to run without stopping at its breakpoint, after a continue or step from it.</summary>
    private int? resumeFrom;

    private bool stepping;

    public AvrExecutionControl(AvrCpu cpu) => this.cpu = cpu;

    /// <summary>True while a debugger is attached: BREAK halts the board.</summary>
    public bool Attached { get; set; }

    /// <summary>True while the board is halted.</summary>
    public bool Halted { get; private set; }

    /// <summary>Why the board last halted.</summary>
    public AvrHaltReason Reason { get; private set; }

    /// <summary>For <see cref="AvrHaltReason.Watchpoint"/>, the data address and whether the access was a write.</summary>
    public (int Address, bool Write)? WatchHit { get; private set; }

    /// <summary>Raised when the board halts.</summary>
    public event Action? HaltedChanged;

    /// <summary>The breakpoints, as flash word addresses.</summary>
    public IReadOnlyCollection<int> Breakpoints => breakpoints;

    public void AddBreakpoint(int wordAddress) => breakpoints.Add(wordAddress);

    public void RemoveBreakpoint(int wordAddress) => breakpoints.Remove(wordAddress);

    /// <summary>Watches reads (<paramref name="write"/> false) or writes of data address <paramref name="address"/>.</summary>
    public void AddWatch(int address, bool write)
    {
        var set = write ? cpu.WatchedWrites ??= [] : cpu.WatchedReads ??= [];
        set.Add(address);
    }

    public void RemoveWatch(int address, bool write)
    {
        var set = write ? cpu.WatchedWrites : cpu.WatchedReads;
        set?.Remove(address);
    }

    /// <summary>Removes every breakpoint and watchpoint.</summary>
    public void ClearAll()
    {
        breakpoints.Clear();
        cpu.WatchedReads = null;
        cpu.WatchedWrites = null;
    }

    /// <summary>Halts the board at the next instruction boundary: now, since the board runs between calls.</summary>
    public void Interrupt() => Halt(AvrHaltReason.Interrupt);

    /// <summary>Lets the board run until a breakpoint, a BREAK, a watchpoint, or <see cref="Interrupt"/>.</summary>
    public void Continue()
    {
        stepping = false;
        Resume();
    }

    /// <summary>Lets the board run one instruction and halt again.</summary>
    public void Step()
    {
        stepping = true;
        Resume();
    }

    /// <summary>Lets the board run with no debugger: no halts, BREAK as NOP.</summary>
    public void Detach()
    {
        ClearAll();
        Attached = false;
        stepping = false;
        resumeFrom = null;
        Halted = false;
    }

    private void Resume()
    {
        resumeFrom = cpu.PC;
        cpu.WatchHit = null;
        Halted = false;
    }

    /// <summary>Called before the CPU runs an instruction: true when the board halts instead.</summary>
    public bool HaltBefore()
    {
        if (Halted)
        {
            return true;
        }
        int pc = cpu.PC;
        if (resumeFrom == pc)
        {
            resumeFrom = null;
            return false;
        }
        resumeFrom = null;
        if (0 < breakpoints.Count && breakpoints.Contains(pc))
        {
            Halt(AvrHaltReason.Breakpoint);
            return true;
        }
        if (Attached && BreakOpcode == cpu.ProgramWord(pc))
        {
            Halt(AvrHaltReason.BreakInstruction);
            return true;
        }
        return false;
    }

    /// <summary>Called after the CPU runs an instruction: halts after a single step or a watched access.</summary>
    public void AfterInstruction()
    {
        if (cpu.WatchHit is { } hit)
        {
            cpu.WatchHit = null;
            WatchHit = hit;
            Halt(AvrHaltReason.Watchpoint);
            return;
        }
        if (stepping)
        {
            stepping = false;
            Halt(AvrHaltReason.Step);
        }
    }

    private void Halt(AvrHaltReason reason)
    {
        if (AvrHaltReason.Watchpoint != reason)
        {
            WatchHit = null;
        }
        Reason = reason;
        Halted = true;
        HaltedChanged?.Invoke();
    }
}
