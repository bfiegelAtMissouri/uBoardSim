// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ARMv6-M Architecture Reference Manual (DDI 0419E), section C1.5 (halting debug: BKPT halts the core with
// the PC at the BKPT when halting debug is enabled) and ARMv8-M Architecture Reference Manual (DDI 0553), section B12
// (the same for ARMv8-M).

namespace UBoardSim.Arm;

/// <summary>Why a chip halted for a debugger.</summary>
public enum ArmHaltReason
{
    /// <summary>A core's next instruction is at a breakpoint.</summary>
    Breakpoint,

    /// <summary>A core's next instruction is BKPT.</summary>
    BreakInstruction,

    /// <summary>A single step finished.</summary>
    Step,

    /// <summary>The debugger asked the chip to stop (GDB's Ctrl-C).</summary>
    Interrupt,

    /// <summary>A core's instruction read or wrote a watched address.</summary>
    Watchpoint,
}

/// <summary>
/// A debugger's control of a multicore Arm chip's execution: breakpoints, watchpoints, single steps of one core, and
/// halting. A halt stops every core together, as GDB's all-stop mode and OpenOCD's SMP configuration of the RP2040 and
/// RP2350 do; what else stops while the cores are halted is the chip's to say. A chip calls <see cref="HaltBefore"/>
/// before each instruction of each core and <see cref="AfterStep"/> after it, and each core's bus reports its data
/// accesses to <see cref="Accessed"/> while <see cref="HasWatches"/> is true; a watched access halts the cores after
/// the instruction that made it, as the Data Watchpoint and Trace unit does. With a debugger
/// attached (<see cref="Attached"/>), BKPT halts the chip with the PC at the BKPT, as halting debug does, and resuming
/// there halts again; the debugger moves the PC past it. Without a debugger, BKPT runs and faults.
/// </summary>
public sealed class ArmExecutionControl
{
    private readonly Func<uint, ushort?> fetch;
    private readonly HashSet<uint> breakpoints = [];
    private readonly HashSet<uint> watchedReads = [], watchedWrites = [];
    private readonly uint?[] resumeFrom;
    private int? steppingCore;
    private (int Core, uint Address, bool Write)? pendingWatchHit;

    /// <param name="cores">The number of cores.</param>
    /// <param name="fetch">Reads the instruction halfword at an address without side effects, or null if nothing
    /// is there.</param>
    public ArmExecutionControl(int cores, Func<uint, ushort?> fetch)
    {
        this.fetch = fetch;
        resumeFrom = new uint?[cores];
    }

    /// <summary>The number of cores.</summary>
    public int Cores => resumeFrom.Length;

    /// <summary>True while a debugger is attached: BKPT halts the chip.</summary>
    public bool Attached { get; set; }

    /// <summary>True while the chip is halted.</summary>
    public bool Halted { get; private set; }

    /// <summary>Why the chip last halted.</summary>
    public ArmHaltReason Reason { get; private set; }

    /// <summary>The core whose breakpoint, BKPT, or step halted the chip (0 for an interrupt).</summary>
    public int HaltedCore { get; private set; }

    /// <summary>Raised when the chip halts.</summary>
    public event Action? HaltedChanged;

    /// <summary>The breakpoints, as instruction addresses (bit 0 clear).</summary>
    public IReadOnlyCollection<uint> Breakpoints => breakpoints;

    public void AddBreakpoint(uint address) => breakpoints.Add(address & ~1u);

    public void RemoveBreakpoint(uint address) => breakpoints.Remove(address & ~1u);

    /// <summary>True while any address is watched.</summary>
    public bool HasWatches { get; private set; }

    /// <summary>For <see cref="ArmHaltReason.Watchpoint"/>, the watched address and whether the access was a
    /// write.</summary>
    public (uint Address, bool Write)? WatchHit { get; private set; }

    /// <summary>Watches reads (<paramref name="write"/> false) or writes of the <paramref name="length"/> bytes from
    /// <paramref name="address"/>.</summary>
    public void AddWatch(uint address, int length, bool write)
    {
        var set = write ? watchedWrites : watchedReads;
        for (int offset = 0; Math.Max(1, length) > offset; ++offset)
        {
            set.Add(unchecked(address + (uint)offset));
        }
        HasWatches = true;
    }

    public void RemoveWatch(uint address, int length, bool write)
    {
        var set = write ? watchedWrites : watchedReads;
        for (int offset = 0; Math.Max(1, length) > offset; ++offset)
        {
            set.Remove(unchecked(address + (uint)offset));
        }
        HasWatches = 0 < watchedReads.Count || 0 < watchedWrites.Count;
    }

    /// <summary>Called by core <paramref name="core"/>'s bus for a data access of <paramref name="size"/> bytes.</summary>
    public void Accessed(int core, uint address, int size, bool write)
    {
        if (null != pendingWatchHit)
        {
            return;
        }
        var set = write ? watchedWrites : watchedReads;
        for (int offset = 0; size > offset; ++offset)
        {
            uint byteAddress = unchecked(address + (uint)offset);
            if (set.Contains(byteAddress))
            {
                pendingWatchHit = (core, byteAddress, write);
                return;
            }
        }
    }

    /// <summary>Halts the chip at the next instruction boundary: now, since the chip runs between calls.</summary>
    public void Interrupt() => Halt(ArmHaltReason.Interrupt, 0);

    /// <summary>Lets every core run until a breakpoint, a BKPT, or <see cref="Interrupt"/>; <paramref name="pcs"/> are
    /// the cores' PCs, so a core resuming at a breakpoint runs past it.</summary>
    public void Continue(IReadOnlyList<uint> pcs)
    {
        steppingCore = null;
        Resume(pcs);
    }

    /// <summary>Lets the chip run until core <paramref name="core"/> has run one instruction, then halts it. The other
    /// core runs meanwhile, as GDB's all-stop mode allows.</summary>
    public void Step(int core, IReadOnlyList<uint> pcs)
    {
        steppingCore = core;
        Resume(pcs);
    }

    /// <summary>Lets the chip run with no debugger: no breakpoints and no halts.</summary>
    public void Detach()
    {
        breakpoints.Clear();
        watchedReads.Clear();
        watchedWrites.Clear();
        HasWatches = false;
        pendingWatchHit = null;
        Attached = false;
        steppingCore = null;
        Array.Clear(resumeFrom);
        Halted = false;
    }

    private void Resume(IReadOnlyList<uint> pcs)
    {
        for (int core = 0; resumeFrom.Length > core; ++core)
        {
            resumeFrom[core] = core < pcs.Count ? pcs[core] : null;
        }
        pendingWatchHit = null;
        Halted = false;
    }

    /// <summary>Called before core <paramref name="core"/> runs the instruction at <paramref name="pc"/>: true when
    /// the chip halts instead.</summary>
    public bool HaltBefore(int core, uint pc)
    {
        if (Halted)
        {
            return true;
        }
        if (Attached && fetch(pc) is { } halfword && 0xBE00 == (halfword & 0xFF00))
        {
            resumeFrom[core] = null;
            Halt(ArmHaltReason.BreakInstruction, core);
            return true;
        }
        if (resumeFrom[core] == pc)
        {
            resumeFrom[core] = null;
            return false;
        }
        resumeFrom[core] = null;
        if (0 < breakpoints.Count && breakpoints.Contains(pc))
        {
            Halt(ArmHaltReason.Breakpoint, core);
            return true;
        }
        return false;
    }

    /// <summary>Called after core <paramref name="core"/> runs an instruction: halts after a watched access or a
    /// single step.</summary>
    public void AfterStep(int core)
    {
        if (pendingWatchHit is { } hit && hit.Core == core)
        {
            pendingWatchHit = null;
            if (steppingCore == core)
            {
                steppingCore = null;
            }
            WatchHit = (hit.Address, hit.Write);
            Halt(ArmHaltReason.Watchpoint, core);
            return;
        }
        if (steppingCore == core)
        {
            steppingCore = null;
            Halt(ArmHaltReason.Step, core);
        }
    }

    private void Halt(ArmHaltReason reason, int core)
    {
        if (ArmHaltReason.Watchpoint != reason)
        {
            WatchHit = null;
        }
        Reason = reason;
        HaltedCore = core;
        Halted = true;
        HaltedChanged?.Invoke();
    }
}
