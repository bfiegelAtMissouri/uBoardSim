// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C), "CPUINT - CPU Interrupt Controller".

using System.Numerics;
using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>
/// The interrupt controller (CPUINT). An interrupt waits while its flag and its enable bit are both 1; taking it clears
/// neither, but for the few flags whose peripheral says so, nor SREG's I bit. A handler of priority level 0 can be interrupted by the one vector that LVL1VEC raises to level
/// 1, and either by a non-maskable interrupt, which does not need I. RETI ends the highest level that runs.
/// </summary>
public sealed class XtInterrupts : IAvrInterruptUnit
{
    // CTRLA
    private const byte VectorSelect = 0x40, CompactVectors = 0x20, RoundRobin = 0x01;

    // STATUS
    private const byte NonMaskableRuns = 0x80, Level1Runs = 0x02, Level0Runs = 0x01;

    /// <summary>The words of a vector, which holds a JMP.</summary>
    private const int LongVectorWords = 2;

    private readonly XtProtection protection;
    private readonly AvrRegister control, status, lowestPriority, level1Vector;
    private readonly int vectorWords;

    private readonly Dictionary<int, Action> taken = [];

    /// <summary>One bit for each vector whose interrupt waits.</summary>
    private ulong waiting;

    /// <summary>One bit for each vector that is non-maskable.</summary>
    private ulong nonMaskable;

    /// <param name="longVectors">True where a vector has two words (JMP), on chips with more than 8 KB of flash.</param>
    public XtInterrupts(XtDataSpace space, XtProtection protection, int address, bool longVectors = true)
    {
        this.protection = protection;
        vectorWords = longVectors ? LongVectorWords : 1;
        control = space.Add(address, VectorSelect | CompactVectors | RoundRobin);
        space.Protect(control, XtProtectionKey.IoRegister, VectorSelect | CompactVectors);
        status = space.Add(address + 1, 0);
        lowestPriority = space.Add(address + 2);
        level1Vector = space.Add(address + 3);
    }

    /// <summary>The word address of the application's vector table: after the boot section, whose own is at 0.</summary>
    public int ApplicationVectors { get; set; }

    /// <summary>The vectors whose handlers run, for tests and tools: STATUS.</summary>
    public byte Status => status.Value;

    /// <summary>Makes <paramref name="vector"/> wait while <paramref name="flags"/> and <paramref name="enables"/> have a 1 in
    /// the same bit of <paramref name="mask"/>.</summary>
    public void Add(int vector, AvrRegister flags, AvrRegister enables, int mask) =>
        Add(vector, () => 0 != (flags.Value & enables.Value & mask), flags, enables);

    /// <summary>Makes <paramref name="vector"/> wait while <paramref name="waits"/> says so, which depends on
    /// <paramref name="registers"/> alone.</summary>
    public void Add(int vector, Func<bool> waits, params AvrRegister[] registers)
    {
        if (64 <= vector)
        {
            throw new ArgumentOutOfRangeException(nameof(vector), vector, "A vector number is 1 to 63.");
        }
        ulong bit = 1UL << vector;
        void Update() => waiting = waits() ? waiting | bit : waiting & ~bit;
        foreach (var register in registers)
        {
            register.Changed += Update;
        }
        Update();
    }

    /// <summary>Does <paramref name="action"/> when the CPU takes an interrupt, for the few flags that this clears.</summary>
    public void OnTaken(int vector, Action action) => taken[vector] = action;

    /// <summary>Makes a vector's interrupt non-maskable.</summary>
    public void SetNonMaskable(int vector) => nonMaskable |= 1UL << vector;

    /// <summary>The number of the vector to take now, or -1.</summary>
    public int Waiting(bool enabled)
    {
        if (0 == waiting || protection.HoldsInterrupts)
        {
            return -1;
        }
        if (0 != (waiting & nonMaskable))
        {
            return status.Has(NonMaskableRuns) ? -1 : BitOperations.TrailingZeroCount(waiting & nonMaskable);
        }
        if (!enabled || status.Has(NonMaskableRuns | Level1Runs))
        {
            return -1;
        }
        int raised = level1Vector.Value;
        if (0 != raised && 64 > raised && 0 != (waiting & 1UL << raised))
        {
            return raised;
        }
        if (status.Has(Level0Runs))
        {
            return -1;
        }
        // The vector after the one with the lowest priority comes first, and the lowest itself last.
        int first = lowestPriority.Value + 1;
        return BitOperations.TrailingZeroCount(BitOperations.RotateRight(waiting, first)) + first & 63;
    }

    public void Enter(AvrCpu cpu, int vector)
    {
        int slot = vector;
        if (0 != (nonMaskable & 1UL << vector))
        {
            status.Set(NonMaskableRuns);
        }
        else if (level1Vector.Value == vector)
        {
            status.Set(Level1Runs);
            slot = control.Has(CompactVectors) ? 2 : vector;
        }
        else
        {
            status.Set(Level0Runs);
            slot = control.Has(CompactVectors) ? 3 : vector;
            if (control.Has(RoundRobin))
            {
                lowestPriority.Value = (byte)vector;
            }
        }
        AvrInterrupt.Raise(cpu, (control.Has(VectorSelect) ? 0 : ApplicationVectors) + slot * vectorWords);
        if (taken.TryGetValue(vector, out var action))
        {
            action();
        }
    }

    public void Leave(AvrCpu cpu) =>
        status.Clear(status.Has(NonMaskableRuns) ? NonMaskableRuns : status.Has(Level1Runs) ? Level1Runs : Level0Runs);
}
