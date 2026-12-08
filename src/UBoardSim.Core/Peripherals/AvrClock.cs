// SPDX-License-Identifier: MIT
// Ported from avr8js, src/peripherals/clock.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), section "System Clock
// Prescaler" and the CLKPR register description.

using UBoardSim.Core.Cpu;

namespace UBoardSim.Core.Peripherals;

/// <summary>The clock prescale register address.</summary>
public sealed record AvrClockConfig
{
    public required int CLKPR { get; init; }
}

public static class AvrClockConfigs
{
    public static readonly AvrClockConfig Clock = new() { CLKPR = 0x61 };
}

/// <summary>
/// The system clock prescaler (CLKPR) and the elapsed time. <see cref="AvrCpu.Cycles"/> counts CPU clock cycles,
/// so the time of a cycle changes when the program changes the prescaler.
/// </summary>
public sealed class AvrClock
{
    private const byte CLKPCE = 0x80; // Clock Prescaler Change Enable

    /// <summary>CLKPCE clears itself this many cycles after it is written.</summary>
    private const int ChangeEnableCycles = 4;

    /// <summary>
    /// The division factor for each CLKPS3:0 value. The datasheet lists 9 to 15 as reserved; avr8js measured these
    /// values on an ATmega328P with an oscilloscope.
    /// </summary>
    private static readonly int[] Prescalers = [1, 2, 4, 8, 16, 32, 64, 128, 256, 2, 4, 8, 16, 32, 64, 128];

    private readonly AvrCpu cpu;
    private long baseFreqHz;
    private readonly int clkpr;

    /// <summary>The cycle until which CLKPS can be written, or 0 when CLKPCE is not set.</summary>
    private long clockEnabledCycles;
    private int prescalerValue = 1;

    /// <summary>The time before the last prescaler change, in nanoseconds, and the cycle of that change.</summary>
    private double nanosAtChange;
    private long cyclesAtChange;

    public AvrClock(AvrCpu cpu, long baseFreqHz, AvrClockConfig? config = null)
    {
        this.cpu = cpu;
        this.baseFreqHz = baseFreqHz;
        config ??= AvrClockConfigs.Clock;
        clkpr = config.CLKPR;
        cpu.WriteHooks[config.CLKPR] = (clkpr, _, _, _) =>
        {
            bool changeEnabled = 0 != clockEnabledCycles && clockEnabledCycles >= cpu.Cycles;
            if (!changeEnabled && CLKPCE == clkpr)
            {
                // CLKPCE is written only with the other bits zero.
                clockEnabledCycles = cpu.Cycles + ChangeEnableCycles;
            }
            else if (changeEnabled)
            {
                clockEnabledCycles = 0;
                int index = clkpr & 0x0F;
                if (PrescalerDisabled)
                {
                    // The bits are stored, but the system clock does not change.
                    cpu.Data[config.CLKPR] = (byte)index;
                    return true;
                }
                FrequencyChanging?.Invoke();
                nanosAtChange = TimeNanos;
                cyclesAtChange = cpu.Cycles;
                prescalerValue = Prescalers[index];
                cpu.Data[config.CLKPR] = (byte)index;
                FrequencyChanged?.Invoke();
            }
            return true;
        };
    }

    /// <summary>True when the prescaler is disabled (the ATtiny25/45/85's ATtiny15 compatibility mode): CLKPS3:0 do not
    /// change the system clock.</summary>
    public bool PrescalerDisabled { get; set; }

    /// <summary>The division after a reset: 8 with the CKDIV8 fuse programmed (CLKPS3:0 = 0011), otherwise 1.</summary>
    public int InitialPrescaler { get; set; } = 1;

    /// <summary>The clock source's frequency in hertz, before the prescaler.</summary>
    public long SourceFrequencyHz => baseFreqHz;

    /// <summary>Changes the clock source's frequency, as new clock fuses do when the chip leaves serial programming.
    /// The time keeps counting.</summary>
    public void SetSourceFrequency(long hz)
    {
        FrequencyChanging?.Invoke();
        nanosAtChange = TimeNanos;
        cyclesAtChange = cpu.Cycles;
        baseFreqHz = hz;
        FrequencyChanged?.Invoke();
    }

    /// <summary>Sets the prescaler to its reset value, <see cref="InitialPrescaler"/>. The time keeps counting.</summary>
    public void Reset()
    {
        FrequencyChanging?.Invoke();
        nanosAtChange = TimeNanos;
        cyclesAtChange = cpu.Cycles;
        clockEnabledCycles = 0;
        prescalerValue = InitialPrescaler;
        cpu.Data[clkpr] = (byte)System.Numerics.BitOperations.Log2((uint)InitialPrescaler);
        FrequencyChanged?.Invoke();
    }

    /// <summary>Starts the time again from 0 at the current cycle, as at power-on.</summary>
    public void RestartTime()
    {
        nanosAtChange = 0;
        cyclesAtChange = cpu.Cycles;
    }

    /// <summary>Raised just before the CPU clock frequency changes (CLKPR, or a reset), while <see cref="Frequency"/>
    /// is still the old one.</summary>
    public event Action? FrequencyChanging;

    /// <summary>Raised just after the CPU clock frequency changes.</summary>
    public event Action? FrequencyChanged;

    /// <summary>The CPU clock frequency in hertz.</summary>
    public double Frequency => (double)baseFreqHz / prescalerValue;

    public int Prescaler => prescalerValue;

    /// <summary>The time since the start, in nanoseconds.</summary>
    public double TimeNanos => nanosAtChange + (cpu.Cycles - cyclesAtChange) / Frequency * 1e9;

    public double TimeMicros => TimeNanos / 1e3;

    public double TimeMillis => TimeNanos / 1e6;
}
