// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Core.Assembler;
using UBoardSim.Core.Cpu;

namespace UBoardSim.Core.Debugging;

/// <summary>Why <see cref="AvrDebugger"/> stopped running.</summary>
public enum StopReason
{
    /// <summary>The next instruction is at a breakpoint.</summary>
    Breakpoint,

    /// <summary>The next instruction is BREAK. (With on-chip debugging off, as here, the ATmega328P runs BREAK as NOP.)</summary>
    BreakInstruction,

    /// <summary>A watched data address changed value.</summary>
    DataChanged,

    /// <summary>The step finished.</summary>
    StepComplete,

    /// <summary>The cycle limit passed to <see cref="AvrDebugger.Run"/> was reached.</summary>
    CycleLimit,

    /// <summary><see cref="AvrDebugger.Pause"/> was called.</summary>
    Paused,

    /// <summary>The CPU stopped at an instruction the chip does not have (<see cref="AvrCpu.Unsupported"/>).</summary>
    UnsupportedInstruction,
}

/// <summary>Where and why the debugger stopped.</summary>
/// <param name="Reason">Why it stopped.</param>
/// <param name="Address">The flash byte address of the next instruction.</param>
/// <param name="DataAddress">For <see cref="StopReason.DataChanged"/>, the data address that changed.</param>
public sealed record StopInfo(StopReason Reason, int Address, int? DataAddress = null);

/// <summary>
/// Breakpoints, data watches, and stepping for an AVR program. The debugger runs the program one step at a time
/// through <c>step</c> (such as <see cref="Boards.ArduinoUno.Step"/>), which runs an instruction, the clock events,
/// and interrupts. Addresses of instructions are flash byte addresses, as in a listing.
/// </summary>
public sealed class AvrDebugger
{
    private const ushort BreakOpcode = 0x9598;

    private readonly AvrCpu cpu;
    private readonly Action step;
    private readonly SortedSet<int> breakpoints = [];
    private readonly Dictionary<int, byte> watches = [];
    private volatile bool pauseRequested;

    /// <param name="cpu">The CPU of the board.</param>
    /// <param name="step">Runs one instruction of the board, then its clock events and interrupts.</param>
    public AvrDebugger(AvrCpu cpu, Action step)
    {
        this.cpu = cpu;
        this.step = step;
    }

    /// <summary>The flash byte address of the next instruction.</summary>
    public int Address => 2 * cpu.PC;

    /// <summary>The breakpoint addresses (flash byte addresses), in order.</summary>
    public IReadOnlyCollection<int> Breakpoints => breakpoints;

    /// <summary>The watched data addresses.</summary>
    public IReadOnlyCollection<int> Watches => watches.Keys;

    /// <summary>Sets a breakpoint on the instruction at flash byte address <paramref name="address"/>.</summary>
    public void AddBreakpoint(int address)
    {
        if (0 != (address & 1))
        {
            throw new ArgumentException("An instruction address is even.", nameof(address));
        }
        breakpoints.Add(address);
    }

    public void RemoveBreakpoint(int address) => breakpoints.Remove(address);

    public void ClearBreakpoints() => breakpoints.Clear();

    /// <summary>Stops a run when the byte at data address <paramref name="dataAddress"/> (a register, I/O register,
    /// or SRAM) changes value.</summary>
    public void AddWatch(int dataAddress) => watches[dataAddress] = cpu.Peek(dataAddress);

    public void RemoveWatch(int dataAddress) => watches.Remove(dataAddress);

    public void ClearWatches() => watches.Clear();

    /// <summary>Asks a <see cref="Run"/> in progress (on another thread) to stop after its current instruction.</summary>
    public void Pause() => pauseRequested = true;

    /// <summary>The next instruction, disassembled.</summary>
    public DisassembledInstruction NextInstruction =>
        AvrDisassembler.Disassemble(cpu.ProgramMemory.AsSpan(cpu.PC, Math.Min(2, cpu.ProgramMemory.Length - cpu.PC)), Address);

    /// <summary>Runs one instruction (into a call, and into an interrupt routine if one is taken).</summary>
    public StopInfo StepInstruction()
    {
        StepOnce();
        return UnsupportedStop() ?? CheckWatches() ?? new StopInfo(StopReason.StepComplete, Address);
    }

    /// <summary>
    /// Runs one instruction; a CALL, RCALL, or ICALL runs until the routine returns to the next instruction. Stops
    /// early at a breakpoint, a BREAK, a watch, or after <paramref name="maxCycles"/> cycles.
    /// </summary>
    public StopInfo StepOver(long maxCycles = long.MaxValue)
    {
        var instruction = NextInstruction;
        if (instruction.Mnemonic is not ("call" or "rcall" or "icall"))
        {
            return StepInstruction();
        }
        int returnAddress = instruction.Address + instruction.Length;
        int stackPointer = cpu.SP;
        return RunUntil(() => returnAddress == Address && stackPointer == cpu.SP, maxCycles);
    }

    /// <summary>
    /// Runs until the current routine returns: a RET or RETI that leaves the stack pointer above where it was. Stops
    /// early at a breakpoint, a BREAK, a watch, or after <paramref name="maxCycles"/> cycles.
    /// </summary>
    public StopInfo StepOut(long maxCycles = long.MaxValue)
    {
        int stackPointer = cpu.SP;
        bool returned = false;
        return RunUntil(() => returned, maxCycles, opcode =>
        {
            if (0x9508 == opcode || 0x9518 == opcode)
            {
                returned = cpu.SP > stackPointer;
            }
        });
    }

    /// <summary>
    /// Runs until the next instruction is at a breakpoint or is BREAK, a watched address changes, <see cref="Pause"/>
    /// is called, or <paramref name="maxCycles"/> cycles pass. The first instruction always runs, so a run can continue
    /// from a breakpoint.
    /// </summary>
    public StopInfo Run(long maxCycles = long.MaxValue) => RunUntil(() => false, maxCycles);

    private StopInfo RunUntil(Func<bool> done, long maxCycles, Action<ushort>? afterStep = null)
    {
        pauseRequested = false;
        long end = maxCycles > long.MaxValue - cpu.Cycles ? long.MaxValue : cpu.Cycles + maxCycles;
        while (true)
        {
            ushort opcode = cpu.ProgramWord(cpu.PC);
            StepOnce();
            afterStep?.Invoke(opcode);
            if (UnsupportedStop() is { } unsupported)
            {
                return unsupported;
            }
            if (CheckWatches() is { } changed)
            {
                return changed;
            }
            if (done())
            {
                return new StopInfo(StopReason.StepComplete, Address);
            }
            if (breakpoints.Contains(Address))
            {
                return new StopInfo(StopReason.Breakpoint, Address);
            }
            if (!cpu.Sleeping && BreakOpcode == cpu.ProgramWord(cpu.PC))
            {
                return new StopInfo(StopReason.BreakInstruction, Address);
            }
            if (cpu.Cycles >= end)
            {
                return new StopInfo(StopReason.CycleLimit, Address);
            }
            if (pauseRequested)
            {
                pauseRequested = false;
                return new StopInfo(StopReason.Paused, Address);
            }
        }
    }

    private void StepOnce() => step();

    /// <summary>A stop at the instruction the chip does not have, while the CPU is stopped there.</summary>
    private StopInfo? UnsupportedStop() =>
        null == cpu.Unsupported ? null : new StopInfo(StopReason.UnsupportedInstruction, cpu.Unsupported.ByteAddress);

    /// <summary>Returns a stop for the first watched address whose value changed, and takes the new values.</summary>
    private StopInfo? CheckWatches()
    {
        StopInfo? stop = null;
        foreach (var (dataAddress, value) in watches.ToArray())
        {
            byte now = cpu.Peek(dataAddress);
            if (now != value)
            {
                watches[dataAddress] = now;
                stop ??= new StopInfo(StopReason.DataChanged, Address, dataAddress);
            }
        }
        return stop;
    }
}
