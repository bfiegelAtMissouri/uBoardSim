// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>What a program finds at a peripheral's registers.</summary>
[Flags]
public enum GatedAccess
{
    Open = 0,
    /// <summary>Writes are lost.</summary>
    NoWrites = 1,
    /// <summary>Reads give 0.</summary>
    ReadsZero = 2,
    /// <summary>Reads give the word that was last read.</summary>
    ReadsLast = 4,
    Closed = NoWrites | ReadsZero,
}

/// <summary>
/// How a peripheral of an ESP32-C3 or ESP32-C6 takes its clocks and its reset, as the boards showed (tools/measurements/c3_c6_clock_gates).
/// </summary>
/// <param name="Block">The peripheral's 4 KB block.</param>
/// <param name="Device">What a reset clears.</param>
/// <param name="Clock">Whether the clock that the bus gives its registers runs.</param>
/// <param name="InReset">Whether a reset holds it.</param>
public sealed record ModuleGate(uint Block, EspDevice Device, Func<bool> Clock, Func<bool> InReset)
{
    /// <summary>The registers without the clock: they keep their values and take no writes, unless told otherwise.</summary>
    public GatedAccess Unclocked { get; init; } = GatedAccess.NoWrites;

    /// <summary>Whether the function clock runs, for a peripheral whose registers need it too: without it they are
    /// <see cref="WithoutFunctionClock"/>. Null for the others.</summary>
    public Func<bool>? FunctionClock { get; init; }

    /// <summary>The registers without the function clock.</summary>
    public GatedAccess WithoutFunctionClock { get; init; } = GatedAccess.Closed;

    /// <summary>The registers while the reset is held.</summary>
    public GatedAccess Held { get; init; } = GatedAccess.Closed;

    /// <summary>Told when a reset is over.</summary>
    public Action? Released { get; init; }

    /// <summary>Whether the clock runs that the peripheral counts, on which <see cref="Stop"/> is told; null when no register gates it.
    /// </summary>
    public Func<bool>? Counts { get; init; }

    /// <summary>Lets the peripheral's time stand (true) or go on.</summary>
    public Action<bool>? Stop { get; init; }
}

/// <summary>The clocks and resets of a chip's peripherals, by their blocks.</summary>
public sealed class ModuleGates
{
    readonly ModuleGate[] gates;
    readonly bool[] held;
    readonly GatedAccess[] access = new GatedAccess[256];
    readonly uint[] lastRead = new uint[256];

    /// <summary>Every device starts from its reset values.</summary>
    public ModuleGates(ModuleGate[] gates)
    {
        this.gates = gates;
        held = [.. gates.Select(_ => true)];
        foreach (var gate in gates) gate.Device.ModuleReset();
        Update();
    }

    /// <summary>What a program finds at a block's registers now.</summary>
    public GatedAccess At(uint block) => 256 > block ? access[block] : GatedAccess.Open;

    /// <summary>A register's value as the program reads it, from what the device answers.</summary>
    public uint Reading(uint block, uint value)
    {
        if (256 <= block) return value;
        var now = access[block];
        if (0 != (now & GatedAccess.ReadsZero)) return 0;
        return 0 != (now & GatedAccess.ReadsLast) ? lastRead[block] : lastRead[block] = value;
    }

    /// <summary>Follows the clock and reset registers after a write to them. A device whose reset sets in returns to its reset values.</summary>
    public void Update()
    {
        for (int n = 0; gates.Length > n; ++n)
        {
            var gate = gates[n];
            bool wasHeld = held[n];
            held[n] = gate.InReset();
            if (held[n] && !wasHeld) gate.Device.ModuleReset();
            if (wasHeld && !held[n]) gate.Released?.Invoke();
            access[gate.Block] = held[n] ? gate.Held : false == gate.FunctionClock?.Invoke() ? gate.WithoutFunctionClock
                : gate.Clock() ? GatedAccess.Open : gate.Unclocked;
            if (gate.Counts is { } counts) gate.Stop?.Invoke(!counts());
        }
    }
}
