// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32.Firmware;
using UBoardSim.Xtensa;

namespace UBoardSim.Esp32.Network;

/// <summary>What a host routine asks of the core: call a firmware function, or return from the hooked one.</summary>
public abstract record FirmwareRequest;

/// <summary>Calls the firmware function at <paramref name="Target"/>; the routine continues with its result in
/// <see cref="HookContext.Result"/>.</summary>
public sealed record CallRequest(uint Target, uint[] Arguments) : FirmwareRequest;

/// <summary>Returns <paramref name="Value"/> from the hooked function, without running the rest of it.</summary>
public sealed record ReturnRequest(uint Value) : FirmwareRequest;

/// <summary>What a host routine sees of the hooked call: its arguments and the last call's result.</summary>
public sealed class HookContext(uint[] arguments, uint returnAddress)
{
    /// <summary>The hooked function's arguments as it was entered, those in registers: 6 on an Xtensa core, 8 on a RISC-V
    /// one. If the function itself then runs, it runs with what is here.</summary>
    public uint[] Arguments { get; } = arguments;

    internal uint ReturnAddress { get; } = returnAddress;

    /// <summary>The result of the last firmware function the routine called.</summary>
    public uint Result { get; internal set; }

    public static FirmwareRequest Call(uint target, params uint[] arguments) => new CallRequest(target, arguments);

    public static FirmwareRequest Return(uint value) => new ReturnRequest(value);
}

/// <summary>
/// Runs host routines in place of, or before, functions of a running ESP32 program. A routine is hooked at the function's
/// beginning. It may call firmware functions in turn (each returns to the hook, so the routine continues where it left off)
/// and then either return from the hooked function or let the function run. Each run of a routine is told apart by its
/// function and stack pointer, so tasks that enter the same function each get their own, and a task that moves to the
/// other core during a call goes on with its own there.
/// </summary>
public sealed class FirmwareHooks
{
    private sealed record Run(IEnumerator<FirmwareRequest> Routine, HookContext Context)
    {
        /// <summary>A call the core was not ready for.</summary>
        public CallRequest? Waiting;
    }

    private readonly IReadOnlyList<HookedCore> cores;
    private readonly Func<uint, byte> read;
    private readonly Dictionary<(uint Function, uint Stack), Run> running = [];
    private uint returnStub;
    private readonly List<uint> stubCandidates = [];

    /// <param name="read">Reads a byte of the core's address space.</param>
    public FirmwareHooks(IReadOnlyList<HookedCore> cores, Func<uint, byte> read)
    {
        this.cores = cores;
        this.read = read;
    }

    /// <summary>Functions ending in RETW.N (a small one is enough): one of them is where a routine that returns early
    /// sends an Xtensa core, so that the return goes through the core's own RETW.N.</summary>
    public void AddReturnCandidate(uint functionStart, uint size)
    {
        if (5 <= size) stubCandidates.Add(functionStart + size - 2);
    }

    /// <summary>Looks through a program's table for the small functions that <see cref="AddReturnCandidate"/> takes: one in
    /// internal RAM if there is one (it can run while the flash cache is off), else one in flash.</summary>
    public void AddReturnCandidates(FirmwareSymbols symbols, RadioChip chip)
    {
        foreach (bool internalRam in new[] { true, false })
            foreach (var (address, size) in symbols.Sized)
                if (8 <= size && 24 >= size &&
                    internalRam == (chip.InstructionRamLow <= address && chip.InstructionRamHigh > address))
                    AddReturnCandidate(address, size);
    }

    /// <summary>Forgets the routines in progress, as after the chip resets.</summary>
    public void Clear()
    {
        running.Clear();
        returnStub = 0;
    }

    /// <summary>Hooks <paramref name="routine"/> at the function at <paramref name="function"/>.</summary>
    public void Hook(uint function, Func<HookContext, IEnumerable<FirmwareRequest>> routine)
    {
        foreach (var core in cores) core.SetHook(function, () => Reached(core, function, routine));
    }

    private bool Reached(HookedCore core, uint function, Func<HookContext, IEnumerable<FirmwareRequest>> routine)
    {
        var key = (function, core.StackPointer);
        if (!running.TryGetValue(key, out var run))
        {
            var context = new HookContext(core.Arguments(), core.ReturnAddress);
            running[key] = run = new Run(routine(context).GetEnumerator(), context);
        }
        else if (run.Waiting is { } waiting)
        {
            run.Waiting = null;
            Call(core, function, run, waiting);
            return true;
        }
        else
        {
            run.Context.Result = core.Result;
        }
        if (run.Routine.MoveNext())
        {
            if (run.Routine.Current is CallRequest call)
            {
                Call(core, function, run, call);
                return true;
            }
            if (run.Routine.Current is ReturnRequest result && core.Return(result.Value, run.Context.ReturnAddress, ReturnStub))
            {
                running.Remove(key);
                return true;
            }
        }
        running.Remove(key);
        core.Continue(run.Context.Arguments, run.Context.ReturnAddress);
        return false;
    }

    private static void Call(HookedCore core, uint function, Run run, CallRequest call)
    {
        if (core.ReadyToCall()) core.Call(call.Target, function, call.Arguments);
        else run.Waiting = call;
    }

    private uint ReturnStub()
    {
        if (0 != returnStub) return returnStub;
        foreach (uint candidate in stubCandidates)
        {
            try
            {
                if (0x1D == read(candidate) && 0xF0 == read(candidate + 1)) return returnStub = candidate;
            }
            catch (XtensaBusException)
            {
            }
        }
        return 0;
    }
}
