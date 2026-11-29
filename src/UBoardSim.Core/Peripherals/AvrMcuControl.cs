// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), the MCUCR register
// descriptions in sections "Interrupts" (IVSEL, IVCE), "I/O-Ports" (PUD), and "Power Management and Sleep Modes"
// (BODS, BODSE).

using UBoardSim.Core.Cpu;

namespace UBoardSim.Core.Peripherals;

/// <summary>
/// MCUCR, the MCU Control Register. PUD disables the pull-ups of every port. IVSEL moves the interrupt vectors to the
/// start of the boot loader section; it changes only by the timed sequence (IVCE written to 1, then within 4 cycles
/// IVSEL written with IVCE 0), and interrupts are not taken from the cycle IVCE is set until after the instruction
/// that follows the IVSEL write, or for 4 cycles. BODS turns the brown-out detector off for a sleep: it is set by
/// writing BODS and BODSE to 1, then within 4 cycles BODS to 1 and BODSE to 0, and clears itself 3 cycles later.
/// </summary>
public sealed class AvrMcuControl
{
    public const int MCUCR = 0x55;

    private const byte BODS = 0x40, BODSE = 0x20, PUD = 0x10, IVSEL = 0x02, IVCE = 0x01;

    /// <summary>The cycles in which BODS and IVSEL can be set after BODSE and IVCE, and the cycles BODS stays set.</summary>
    private const int TimedWindowCycles = 4, BodsActiveCycles = 3;

    private readonly AvrCpu cpu;
    private readonly int bootStartWord;
    private long bodseUntil = long.MinValue;
    private long bodsUntil = long.MinValue;
    private long ivceUntil = long.MinValue;

    /// <param name="bootStartWord">The word address that IVSEL moves the interrupt vectors to.</param>
    public AvrMcuControl(AvrCpu cpu, int bootStartWord)
    {
        this.cpu = cpu;
        this.bootStartWord = bootStartWord;
        cpu.WriteHooks[MCUCR] = (value, oldValue, _, _) =>
        {
            byte stored = (byte)((value & PUD) | (oldValue & IVSEL));

            if (0 != (value & BODS) && 0 != (value & BODSE))
            {
                bodseUntil = cpu.Cycles + TimedWindowCycles;
                stored |= BODSE;
                cpu.AddClockEvent(() => cpu.Data[MCUCR] &= unchecked((byte)~BODSE), TimedWindowCycles);
            }
            else if (0 != (value & BODS) && cpu.Cycles < bodseUntil)
            {
                bodseUntil = long.MinValue;
                bodsUntil = cpu.Cycles + BodsActiveCycles;
                stored |= BODS;
                cpu.AddClockEvent(() => cpu.Data[MCUCR] &= unchecked((byte)~BODS), BodsActiveCycles);
            }
            else if (BodsActive)
            {
                stored |= BODS;
            }

            if (0 != (value & IVCE))
            {
                ivceUntil = cpu.Cycles + TimedWindowCycles;
                cpu.InterruptsBlockedUntil = ivceUntil;
                stored |= IVCE;
                cpu.AddClockEvent(() => cpu.Data[MCUCR] &= unchecked((byte)~IVCE), TimedWindowCycles);
            }
            else if (cpu.Cycles < ivceUntil)
            {
                ivceUntil = long.MinValue;
                stored = (byte)((stored & ~IVSEL) | (value & IVSEL));
                cpu.InterruptVectorBase = 0 != (value & IVSEL) ? bootStartWord : 0;
                // Interrupts wait until after the instruction that follows this one.
                cpu.InterruptsBlockedUntil = cpu.Cycles + 2;
            }

            cpu.Data[MCUCR] = stored;
            bool pullUpsDisabled = 0 != (stored & PUD);
            if (pullUpsDisabled != cpu.PullUpsDisabled)
            {
                cpu.PullUpsDisabled = pullUpsDisabled;
                foreach (var port in cpu.GpioPorts)
                {
                    port.RefreshPullUps();
                }
            }
            return true;
        };
    }

    /// <summary>True while BODS is set: a SLEEP now turns the brown-out detector off.</summary>
    public bool BodsActive => cpu.Cycles < bodsUntil;

    /// <summary>Clears MCUCR after a reset: the pull-ups enabled, and the vectors at address 0.</summary>
    public void Reset()
    {
        cpu.Data[MCUCR] = 0;
        bodseUntil = long.MinValue;
        bodsUntil = long.MinValue;
        ivceUntil = long.MinValue;
        cpu.InterruptVectorBase = 0;
        if (cpu.PullUpsDisabled)
        {
            cpu.PullUpsDisabled = false;
            foreach (var port in cpu.GpioPorts)
            {
                port.RefreshPullUps();
            }
        }
    }
}
