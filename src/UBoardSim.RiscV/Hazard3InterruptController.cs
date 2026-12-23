// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Hazard3 documentation, "Xh3irq: Hazard3 interrupt controller"; Hazard3 release v1.0-rc1,
// hdl/hazard3_irq_ctrl.v (Apache 2.0); RP2350 Datasheet, section 3.8.6.1.

using System.Numerics;

namespace UBoardSim.RiscV;

/// <summary>
/// Hazard3's interrupt controller (Xh3irq) with 16 levels of priority. It drives mip.meip: set while an interrupt that is
/// pending (its line, or its bit in MEIFA) and enabled in MEIEA has a priority of at least MEICONTEXT.PREEMPT. MEINEXT
/// gives the highest priority one of at least MEICONTEXT.PPREEMPT, the lowest numbered of equals, and reading it clears
/// that interrupt's bit in MEIFA. The arrays are seen through 16-bit windows that the low bits of the instruction's source
/// value select. Entering the external interrupt's handler pushes the stack of preemption priorities, and the MRET that
/// ends it pops them.
/// </summary>
public sealed class Hazard3InterruptController
{
    public const int Meiea = 0xBE0, Meipa = 0xBE1, Meifa = 0xBE2, Meipra = 0xBE3, Meinext = 0xBE4, Meicontext = 0xBE5;

    /// <summary>MEICONTEXT.PREEMPT when nothing may preempt: above every priority.</summary>
    const uint PreemptNone = 0x10;
    const uint NoInterrupt = 1u << 31, Update = 1u << 0;
    const uint ContextTimerSave = 1u << 3, ContextSoftwareSave = 1u << 2, ContextClear = 1u << 1, ContextReturn = 1u << 0;
    const uint TimerEnable = 1u << RiscVCpu.MachineTimerInterrupt, SoftwareEnable = 1u << RiscVCpu.MachineSoftwareInterrupt;

    readonly RiscVCpu cpu;
    readonly int count;
    readonly byte[] priority;
    ulong lines, enabled, forced;
    uint previousPreviousPreempt, previousPreempt, preempt, currentInterrupt;
    bool noCurrentInterrupt, returnsFromInterrupt;

    /// <param name="cpu">The core, whose mip.meip and mie this drives.</param>
    /// <param name="count">The number of interrupts, at most 64: 52 on the RP2350.</param>
    public Hazard3InterruptController(RiscVCpu cpu, int count)
    {
        this.cpu = cpu;
        this.count = count;
        priority = new byte[count];
        Reset();
    }

    ulong Implemented => 64 == count ? ulong.MaxValue : (1UL << count) - 1;

    ulong Pending => (lines & Implemented) | forced;

    public void Reset()
    {
        Array.Clear(priority);
        enabled = forced = 0;
        previousPreviousPreempt = previousPreempt = preempt = currentInterrupt = 0;
        noCurrentInterrupt = true;
        returnsFromInterrupt = false;
        UpdatePending();
    }

    /// <summary>Sets the interrupt lines (bit n is interrupt n).</summary>
    public void SetLines(ulong value)
    {
        if (value == lines) return;
        lines = value;
        UpdatePending();
    }

    void UpdatePending() =>
        cpu.SetInterruptLine(RiscVCpu.MachineExternalInterrupt, 0 <= Highest(preempt));

    /// <summary>The pending and enabled interrupt of the highest priority, at least <paramref name="minimum"/>; -1 for
    /// none.</summary>
    int Highest(uint minimum)
    {
        int best = -1;
        for (ulong left = Pending & enabled; 0 != left; left &= left - 1)
        {
            int number = BitOperations.TrailingZeroCount(left);
            if (minimum <= priority[number] && (0 > best || priority[best] < priority[number])) best = number;
        }
        return best;
    }

    public static bool Implements(int number) => Meiea <= number && Meicontext >= number;

    static uint Window(ulong array, uint index) => 4 > index ? (uint)(array >> (int)(16 * index)) << 16 : 0;

    ulong WithWindow(ulong array, uint index, uint value) => 4 > index
        ? ((array & ~(0xFFFFUL << (int)(16 * index))) | ((ulong)(value >> 16) << (int)(16 * index))) & Implemented
        : array;

    public uint Read(int number, uint operand, RiscVCsrOperation operation)
    {
        switch (number)
        {
            case Meiea: return Window(enabled, operand & 0x1F);
            case Meipa: return Window(Pending, operand & 0x1F);
            case Meifa: return Window(forced, operand & 0x1F);
            case Meipra:
            {
                uint value = 0;
                int first = (int)(operand & 0x7F) * 4;
                for (int i = 0; 4 > i && count > first + i; ++i) value |= (uint)priority[first + i] << (16 + 4 * i);
                return value;
            }
            case Meinext:
            {
                int next = Highest(previousPreempt);
                if (0 > next)
                {
                    (nextInterrupt, nextReadCycle) = (-1, cpu.Cycles);
                    return NoInterrupt;
                }
                (nextInterrupt, nextReadCycle) = (next, cpu.Cycles);
                forced &= ~(1UL << next);
                UpdatePending();
                return (uint)next << 2;
            }
            default:
            {
                bool clears = ClearsEnables(operand, operation);
                return previousPreviousPreempt << 28 | previousPreempt << 24 | preempt << 16
                    | (noCurrentInterrupt ? 1u << 15 : 0) | currentInterrupt << 4
                    | (clears && 0 != (cpu.InterruptEnables & TimerEnable) ? ContextTimerSave : 0)
                    | (clears && 0 != (cpu.InterruptEnables & SoftwareEnable) ? ContextSoftwareSave : 0)
                    | (returnsFromInterrupt ? ContextReturn : 0);
            }
        }
    }

    // MEINEXT as this instruction read it, before the read cleared the interrupt's bit in MEIFA: the update that the same
    // instruction asks for is of that interrupt.
    int nextInterrupt = -1;
    ulong? nextReadCycle;

    static bool ClearsEnables(uint operand, RiscVCsrOperation operation) =>
        RiscVCsrOperation.Clear != operation && 0 != (operand & ContextClear);

    public void Write(int number, uint value, uint operand, RiscVCsrOperation operation)
    {
        uint index = operand & 0x1F;
        switch (number)
        {
            case Meiea: enabled = WithWindow(enabled, index, value); break;
            case Meifa: forced = WithWindow(forced, index, value); break;
            case Meipra:
            {
                int first = (int)(operand & 0x7F) * 4;
                for (int i = 0; 4 > i && count > first + i; ++i) priority[first + i] = (byte)((value >> (16 + 4 * i)) & 0xF);
                break;
            }
            case Meinext:
                if (0 != (value & Update))
                {
                    int next = cpu.Cycles == nextReadCycle ? nextInterrupt : Highest(previousPreempt);
                    preempt = PreemptFor(next);
                    noCurrentInterrupt = 0 > next;
                    currentInterrupt = 0 > next ? 0 : (uint)next;
                }
                break;
            case Meicontext:
            {
                previousPreviousPreempt = value >> 28;
                previousPreempt = (value >> 24) & 0xF;
                preempt = (value >> 16) & 0x1F;
                noCurrentInterrupt = 0 != (value & (1u << 15));
                currentInterrupt = (value >> 4) & 0x1FF;
                returnsFromInterrupt = 0 != (value & ContextReturn);
                if (ClearsEnables(operand, operation)) cpu.InterruptEnables &= ~(TimerEnable | SoftwareEnable);
                else
                    cpu.InterruptEnables |= (0 != (value & ContextTimerSave) ? TimerEnable : 0)
                        | (0 != (value & ContextSoftwareSave) ? SoftwareEnable : 0);
                break;
            }
        }
        UpdatePending();
    }

    uint PreemptFor(int number) => 0 > number ? PreemptNone : priority[number] + 1u;

    public void TrapEntered(uint cause)
    {
        returnsFromInterrupt = (RiscVCpu.InterruptCauseFlag | RiscVCpu.MachineExternalInterrupt) == cause;
        if (!returnsFromInterrupt) return;
        // The interrupt that caused the entry is the one MEINEXT shows.
        uint entered = PreemptFor(Highest(previousPreempt));
        previousPreviousPreempt = previousPreempt;
        previousPreempt = preempt & 0xF;
        preempt = entered;
        UpdatePending();
    }

    public void TrapReturned()
    {
        if (!returnsFromInterrupt) return;
        returnsFromInterrupt = false;
        preempt = previousPreempt;
        previousPreempt = previousPreviousPreempt;
        previousPreviousPreempt = 0;
        UpdatePending();
    }
}
