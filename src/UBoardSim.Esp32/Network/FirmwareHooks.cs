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

/// <summary>Returns from the hooked function with <paramref name="Value"/> in a2, without running the rest of
/// it.</summary>
public sealed record ReturnRequest(uint Value) : FirmwareRequest;

/// <summary>What a host routine sees of the hooked call: its arguments, the core, and the last call's result.</summary>
public sealed class HookContext(XtensaCpu core, uint[] arguments)
{
    /// <summary>The core the task runs on now: a call the routine made may have returned on the other one.</summary>
    public XtensaCpu Core { get; internal set; } = core;

    /// <summary>The hooked function's arguments, a2 to a7 as it was entered.</summary>
    public uint[] Arguments { get; } = arguments;

    /// <summary>The result of the last firmware function the routine called.</summary>
    public uint Result { get; internal set; }

    public static FirmwareRequest Call(uint target, params uint[] arguments) => new CallRequest(target, arguments);

    public static FirmwareRequest Return(uint value) => new ReturnRequest(value);
}

/// <summary>
/// Runs host routines in place of, or before, functions of a running ESP32 program (windowed ABI, as ESP-IDF builds
/// for the Xtensa cores). A routine is hooked at the instruction after the function's ENTRY, where its arguments are
/// in a2 to a7. It may call firmware functions in turn (as CALL8 from the hooked function, returning to the same
/// instruction, so the routine continues where it left off) and then either return from the hooked function or let
/// the function run. Each run of a routine is told apart by its stack pointer, so tasks that enter the same function
/// each get their own, and a task that moves to the other core during a call goes on with its own there.
/// </summary>
public sealed class FirmwareHooks
{
    private readonly IReadOnlyList<XtensaCpu> cores;
    private readonly Func<uint, byte> read;
    private readonly Dictionary<uint, IEnumerator<FirmwareRequest>> running = [];
    private readonly Dictionary<uint, HookContext> contexts = [];
    private readonly Dictionary<uint, CallRequest> waiting = [];
    private uint returnStub;
    private readonly List<uint> stubCandidates = [];

    /// <param name="read">Reads a byte of the core's address space.</param>
    public FirmwareHooks(IReadOnlyList<XtensaCpu> cores, Func<uint, byte> read)
    {
        this.cores = cores;
        this.read = read;
    }

    /// <summary>Functions ending in RETW.N (a small one is enough): one of them is where a routine that returns early
    /// sends the core, so that the return goes through the core's own RETW.N.</summary>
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
        contexts.Clear();
        waiting.Clear();
        returnStub = 0;
    }

    /// <summary>Hooks <paramref name="routine"/> at the function at <paramref name="function"/>, which must begin
    /// with ENTRY (checked when it is first reached).</summary>
    public void Hook(uint function, Func<HookContext, IEnumerable<FirmwareRequest>> routine)
    {
        uint at = function + 3;
        foreach (var core in cores) core.SetHook(at, cpu => Reached(cpu, function, at, routine));
    }

    private bool Reached(XtensaCpu cpu, uint function, uint at, Func<HookContext, IEnumerable<FirmwareRequest>> routine)
    {
        // ENTRY is opcode 0x36 in its first byte; anything else means the symbol does not match the code.
        if (0x36 != (read(function) & 0x3F)) return false;
        uint key = cpu.GetA(1);
        // A call that waited for a window spill goes now.
        if (waiting.Remove(key, out var spilled))
        {
            if (cpu.SpillForCall())
            {
                waiting[key] = spilled;
                return true;
            }
            cpu.CallFunction(spilled.Target, at, spilled.Arguments);
            return true;
        }
        if (running.TryGetValue(key, out var run))
        {
            contexts[key].Core = cpu;
            contexts[key].Result = cpu.GetA(10);
        }
        else
        {
            var context = new HookContext(cpu, [cpu.GetA(2), cpu.GetA(3), cpu.GetA(4), cpu.GetA(5), cpu.GetA(6), cpu.GetA(7)]);
            run = routine(context).GetEnumerator();
            running[key] = run;
            contexts[key] = context;
        }
        if (!run.MoveNext())
        {
            Finish(key);
            return false;
        }
        switch (run.Current)
        {
            case CallRequest call:
                // A call writes a8 to a15: spill first, which brings the core back here.
                if (cpu.SpillForCall())
                {
                    waiting[key] = call;
                    return true;
                }
                cpu.CallFunction(call.Target, at, call.Arguments);
                return true;
            case ReturnRequest result:
                uint stub = ReturnStub();
                Finish(key);
                if (0 == stub) return false;
                cpu.SetA(2, result.Value);
                cpu.Pc = stub;
                return true;
            default:
                Finish(key);
                return false;
        }
    }

    private void Finish(uint key)
    {
        running.Remove(key);
        contexts.Remove(key);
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
