// SPDX-License-Identifier: MIT
// Ported from avr8js, src/peripherals/watchdog.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), sections "Watchdog
// Timer" and "Resetting the AVR" (MCUSR), and the WDTCSR register description.

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals;

/// <summary>The watchdog's interrupt vector and register addresses.</summary>
public sealed record AvrWatchdogConfig
{
    public required byte WatchdogInterrupt { get; init; }
    public required int MCUSR { get; init; }
    public required int WDTCSR { get; init; }

    /// <summary>True for the ATtiny chips' safety level 1, which they have with WDTON unprogrammed: WDE can be set and WDP3:0
    /// changed at any time, and only clearing WDE takes the timed sequence. WDCE does not read back. Measured on an ATtiny2313A
    /// (tools/measurements/t2313_audit); the ATtiny25/45/85 and ATtiny24/44/84 by their datasheets' tables of the levels.
    /// </summary>
    public bool HasSafetyLevel1 { get; init; }
}

public static class AvrWatchdogConfigs
{
    public static readonly AvrWatchdogConfig Watchdog = new() { WatchdogInterrupt = 0x0C, MCUSR = 0x54, WDTCSR = 0x60 };
}

/// <summary>
/// The watchdog timer, clocked by the 128 kHz watchdog oscillator: interrupt mode, system reset mode, and interrupt
/// and system reset mode, with the timed sequence for changing WDE and WDP, and the WDR instruction.
/// </summary>
public sealed class AvrWatchdog
{
    // MCUSR bits
    private const byte WDRF = 0x08; // Watchdog System Reset Flag

    // WDTCSR bits
    private const byte WDIF = 0x80; // Watchdog Interrupt Flag (cleared by writing 1)
    private const byte WDIE = 0x40; // Watchdog Interrupt Enable
    private const byte WDP3 = 0x20;
    private const byte WDCE = 0x10; // Watchdog Change Enable
    private const byte WDE = 0x08; // Watchdog System Reset Enable
    private const byte WDP210 = 0x07;
    private const byte PROTECT_MASK = WDE | WDP3 | WDP210;

    /// <summary>The watchdog oscillator frequency in hertz.</summary>
    public const int ClockFrequency = 128_000;

    /// <summary>WDCE clears itself this many cycles after it is written with WDE.</summary>
    private const int ChangeEnableCycles = 4;

    private readonly AvrCpu cpu;
    private readonly AvrRegister WDTCSR;
    private readonly AvrRegister MCUSR;
    private readonly AvrWatchdogConfig config;
    private readonly AvrClock clock;
    private readonly AvrInterruptConfig watchdogInterrupt;
    private readonly Action checkWatchdog;

    private long changeEnabledCycles;
    private long watchdogTimeout;
    private bool scheduled;

    /// <summary>
    /// Called on a watchdog system reset, after which the watchdog sets WDRF in MCUSR. The default resets the CPU
    /// (<see cref="AvrCpu.Reset"/>); a board replaces it to reset its peripherals too.
    /// </summary>
    public Action OnSystemReset { get; set; }

    /// <summary>
    /// True when the WDTON fuse is programmed: the watchdog is in system reset mode from reset, with WDE locked to 1
    /// and WDIE to 0. Changing WDP still takes the timed sequence.
    /// </summary>
    public bool AlwaysOn { get; set; }

    public AvrWatchdog(AvrCpu cpu, AvrWatchdogConfig config, AvrClock clock)
    {
        this.cpu = cpu;
        this.config = config;
        var io = cpu.Io;
        WDTCSR = io[config.WDTCSR];
        MCUSR = io[config.MCUSR];
        this.clock = clock;
        OnSystemReset = cpu.Reset;
        checkWatchdog = CheckWatchdog;
        watchdogInterrupt = cpu.Interrupts.Add(new AvrInterruptConfig
        {
            Address = config.WatchdogInterrupt, FlagRegister = (ushort)config.WDTCSR, FlagMask = WDIF,
            EnableRegister = (ushort)config.WDTCSR, EnableMask = WDIE,
            OnTaken = () =>
            {
                if (WDTCSR.Has(WDE))
                {
                    WDTCSR.Clear(WDIE); // from interrupt and system reset mode to system reset mode
                }
            },
        });
        cpu.OnWatchdogReset = ResetWatchdog;

        WDTCSR.OnWrite(value =>
        {
            byte oldValue = WDTCSR.Value;
            // WDIF is cleared by writing 1 and kept by writing 0.
            bool clearFlag = 0 != (value & WDIF);
            byte flag = clearFlag ? (byte)0 : (byte)(oldValue & WDIF);
            bool startsSequence = 0 != (value & WDCE) && 0 != (value & WDE);
            if (config.HasSafetyLevel1 && !AlwaysOn)
            {
                bool changeEnabled = cpu.Cycles < changeEnabledCycles;
                if (startsSequence)
                {
                    changeEnabledCycles = cpu.Cycles + ChangeEnableCycles;
                }
                value = (byte)((value & ~(WDCE | WDIF)) | (changeEnabled ? 0 : oldValue & WDE));
            }
            else if (startsSequence)
            {
                // Start of the timed sequence: WDE and WDP keep their values; WDCE reads as 1 for four cycles.
                changeEnabledCycles = cpu.Cycles + ChangeEnableCycles;
                value = (byte)((value & ~(PROTECT_MASK | WDIF)) | (oldValue & PROTECT_MASK));
                cpu.Events.Add(() => WDTCSR.Clear(WDCE), ChangeEnableCycles);
            }
            else
            {
                if (cpu.Cycles >= changeEnabledCycles)
                {
                    value = (byte)((value & ~PROTECT_MASK) | (oldValue & PROTECT_MASK));
                }
                value &= unchecked((byte)~(WDCE | WDIF));
            }

            // WDE is forced to 1 while WDRF is set in MCUSR; WDTON locks WDE to 1 and WDIE to 0.
            if (MCUSR.Has(WDRF) || AlwaysOn)
            {
                value |= WDE;
            }
            if (AlwaysOn)
            {
                value &= unchecked((byte)~WDIE);
            }
            WDTCSR.Value = (byte)(value | flag);
            if (clearFlag)
            {
                cpu.Interrupts.Clear(watchdogInterrupt);
            }

            if (Enabled)
            {
                ResetWatchdog();
                if (!scheduled)
                {
                    scheduled = true;
                    cpu.Events.Add(checkWatchdog, watchdogTimeout - cpu.Cycles);
                }
            }
        });

        // MCUSR flags are cleared by writing 0; writing 1 has no effect.
        MCUSR.OnWrite(value =>
        {
            byte oldValue = MCUSR.Value;
            MCUSR.Value = (byte)(oldValue & value);
        });
    }

    /// <summary>
    /// Sets the watchdog to its state after a reset: off, unless WDRF is set in MCUSR or the WDTON fuse is programmed,
    /// which turn WDE on with the 16 ms timeout. Call after the CPU's clock events are cleared.
    /// </summary>
    public void Reset()
    {
        changeEnabledCycles = 0;
        scheduled = false;
        WDTCSR.Value = AlwaysOn || MCUSR.Has(WDRF) ? WDE : (byte)0;
        if (Enabled && !HeldInReset)
        {
            ResetWatchdog();
            scheduled = true;
            cpu.Events.Add(checkWatchdog, watchdogTimeout - cpu.Cycles);
        }
    }

    /// <summary>True while a board holds the chip in reset: the watchdog does not count until
    /// <see cref="ReleaseReset"/>.</summary>
    public bool HeldInReset { get; set; }

    /// <summary>Ends the reset: the watchdog takes its reset state and, when WDRF forces it on, starts counting.</summary>
    public void ReleaseReset()
    {
        HeldInReset = false;
        Reset();
    }

    /// <summary>Restarts the timeout; the WDR instruction calls this.</summary>
    public void ResetWatchdog()
    {
        long cycles = (long)Math.Floor(clock.Frequency / ClockFrequency * Prescaler);
        watchdogTimeout = cpu.Cycles + cycles;
    }

    /// <summary>True when WDE or WDIE is set.</summary>
    public bool Enabled => 0 != (WDTCSR.Value & (WDE | WDIE));

    /// <summary>The number of watchdog oscillator cycles per timeout, from WDP3:0: 2048 (16 ms) to 1,048,576 (8 s).</summary>
    public int Prescaler
    {
        get
        {
            byte wdtcsr = WDTCSR.Value;
            int value = ((wdtcsr & WDP3) >> 2) | (wdtcsr & WDP210);
            return 2048 << value;
        }
    }

    private void CheckWatchdog()
    {
        if (Enabled && cpu.Cycles >= watchdogTimeout)
        {
            byte wdtcsr = WDTCSR.Value;
            // In interrupt and system reset mode, a time-out resets the chip if the interrupt of the one before has not run.
            if (0 != (wdtcsr & WDE) && (0 == (wdtcsr & WDIE) || 0 != (wdtcsr & WDIF)))
            {
                OnSystemReset();
                MCUSR.Set(WDRF);

                // After a watchdog reset, WDRF forces WDE on, and WDP is reset: the watchdog runs with a 16 ms timeout
                // until the program clears WDRF and turns it off.
                Reset();
                return;
            }
            if (0 != (wdtcsr & WDIE))
            {
                cpu.Interrupts.Raise(watchdogInterrupt);
            }
            ResetWatchdog();
        }
        if (Enabled)
        {
            scheduled = true;
            cpu.Events.Add(checkWatchdog, watchdogTimeout - cpu.Cycles);
        }
        else
        {
            scheduled = false;
        }
    }
}
