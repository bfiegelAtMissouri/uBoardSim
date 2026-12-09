// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), sections "Timer/Counter0
// and Timer/Counter1 Prescalers" and "Timer/Counter2 Prescaler" (GTCCR); ATmega640/1280/1281/2560/2561 datasheet
// (Atmel document 2549Q), section "Timer/Counter 0, 1, 3, 4, and 5 Prescaler"; ATtiny24A/44A/84A datasheet (Atmel
// document 8183F) and ATtiny2313A/4313 datasheet (Atmel document 8246B), section "Timer/Counter Prescaler"
// (GTCCR PSR10); ATtiny25/45/85 datasheet (Atmel document 2586Q), section "Timer/Counter Prescaler" (GTCCR TSM and
// PSR0).

using UBoardSim.Core.Cpu;

namespace UBoardSim.Core.Peripherals;

/// <summary>One prescaler: its reset bit in GTCCR, and the indices in <see cref="Boards.AvrChipConfig.Timers"/> of the
/// timers it clocks.</summary>
public sealed record AvrPrescalerConfig(byte ResetBit, IReadOnlyList<int> Timers);

/// <summary>GTCCR's prescaler bits: TSM, and the reset bit of each prescaler.</summary>
public sealed record AvrPrescalerResetConfig
{
    public required int GTCCR { get; init; }

    /// <summary>The TSM bit; 0 for a chip without one (the ATtiny2313A/4313).</summary>
    public byte Tsm { get; init; } = 0x80;

    public required IReadOnlyList<AvrPrescalerConfig> Prescalers { get; init; }
}

/// <summary>The prescaler reset configurations of the supported chips.</summary>
public static class AvrPrescalerResetConfigs
{
    /// <summary>The ATmega48PA to ATmega328P: PSRSYNC resets the prescaler of Timer/Counter0 and Timer/Counter1, and
    /// PSRASY the prescaler of Timer/Counter2.</summary>
    public static readonly AvrPrescalerResetConfig Atmega328 = new()
    {
        GTCCR = 0x43,
        Prescalers = [new(0x01, [0, 1]), new(0x02, [2])],
    };

    /// <summary>The ATmega2560: PSRSYNC resets the prescaler of Timer/Counter0, 1, 3, 4, and 5, and PSRASY the
    /// prescaler of Timer/Counter2.</summary>
    public static readonly AvrPrescalerResetConfig Atmega2560 = new()
    {
        GTCCR = 0x43,
        Prescalers = [new(0x01, [0, 1, 3, 4, 5]), new(0x02, [2])],
    };

    /// <summary>The ATtiny24/44/84: PSR10 resets the prescaler of Timer/Counter0 and Timer/Counter1.</summary>
    public static readonly AvrPrescalerResetConfig AttinyX4 = new()
    {
        GTCCR = 0x43,
        Prescalers = [new(0x01, [0, 1])],
    };

    /// <summary>The ATtiny2313A/4313: PSR10 resets the prescaler of Timer/Counter0 and Timer/Counter1; there is no
    /// TSM.</summary>
    public static readonly AvrPrescalerResetConfig AttinyX313 = AttinyX4 with { Tsm = 0 };

    /// <summary>The ATtiny25/45/85: PSR0 resets Timer/Counter0's prescaler. GTCCR's other bits belong to
    /// Timer/Counter1 (<see cref="AvrTinyTimer1"/>).</summary>
    public static readonly AvrPrescalerResetConfig AttinyX5 = new()
    {
        GTCCR = 0x4C,
        Prescalers = [new(0x01, [0])],
    };
}

/// <summary>
/// A timer prescaler. It runs freely from its reset, whatever clock its timers select, so a timer that selects a
/// prescaled clock (clk/N) counts at the prescaler's ticks: the first count comes 1 to N cycles after the clock select
/// write, depending on the prescaler's state. It counts the I/O clock, which stops in the sleep modes that stop that
/// clock, or, for Timer/Counter2 counting asynchronously, the TOSC1 clock. A reset starts it from 0; held in reset (TSM),
/// it does not tick, so its timers that select a prescaled clock do not count. The undivided clock (clk/1) and an
/// external clock do not come from the prescaler.
/// </summary>
public sealed class AvrTimerPrescaler
{
    private readonly List<AvrTimer> timers = [];

    /// <summary>The time, in the clock's units, at which the prescaler was at 0.</summary>
    private long origin;

    /// <summary>Now in the prescaler's clock: the CPU cycle, or the TOSC1 edge of an asynchronous Timer/Counter2.</summary>
    internal Func<long> Now { get; set; }

    /// <summary>True while the prescaler counts the TOSC1 clock, which does not stop with the I/O clock.</summary>
    internal bool CountsTosc1 { get; set; }

    /// <summary>True while the prescaler is held in reset (GTCCR TSM with its reset bit set).</summary>
    public bool Held { get; private set; }

    public AvrTimerPrescaler(AvrCpu cpu)
    {
        Now = () => cpu.Cycles;
        cpu.DomainResumed += (domain, stoppedCycles) =>
        {
            if (ClockDomain.Io == domain && !CountsTosc1)
            {
                origin += stoppedCycles; // the prescaler did not count while the I/O clock was stopped
            }
        };
    }

    internal void Attach(AvrTimer timer)
    {
        if (!timers.Contains(timer))
        {
            timers.Add(timer);
        }
    }

    internal void Detach(AvrTimer timer) => timers.Remove(timer);

    /// <summary>The last tick of the clk/<paramref name="divider"/> output at or before <paramref name="now"/>.</summary>
    internal long LastTick(long now, int divider) => now - (((now - origin) % divider) + divider) % divider;

    /// <summary>Starts the prescaler from 0 now, without telling its timers (at a reset, or a change of its clock).</summary>
    internal void Restart() => origin = Now();

    /// <summary>A reset pulse: the prescaler starts from 0 now, and its timers count from its new ticks.</summary>
    /// <remarks>The prescaler starts from 0 one cycle after the write that resets it: a prescaled clock first counts
    /// N + 1 cycles after the write, as an Arduino Uno and Mega measured it (tools/measurements/v2_timers).</remarks>
    public void Reset()
    {
        foreach (var timer in timers)
        {
            timer.PrescalerResetting();
        }
        int startDelay = CountsTosc1 ? 0 : ResetStartDelay;
        origin = Now() + startDelay;
        foreach (var timer in timers)
        {
            timer.PrescalerRestarted(startDelay, 0);
        }
    }

    /// <summary>The system clock cycles from a reset pulse, or the release from TSM, to the prescaler's start from 0,
    /// measured with PSRSYNC (a released timer at clk/1 also counts from a cycle later); a prescaler counting TOSC1
    /// starts at the edge.</summary>
    private const int ResetStartDelay = 1;

    /// <summary>Holds the prescaler in reset (true), or releases it to start from 0 now (false).</summary>
    public void Hold(bool held)
    {
        if (held == Held)
        {
            return;
        }
        foreach (var timer in timers)
        {
            timer.PrescalerResetting();
        }
        Held = held;
        int startDelay = held || CountsTosc1 ? 0 : ResetStartDelay;
        origin = Now() + startDelay;
        foreach (var timer in timers)
        {
            timer.PrescalerRestarted(startDelay, startDelay);
        }
    }

    /// <summary>After a chip reset: running, from 0 now.</summary>
    internal void ResetState()
    {
        Held = false;
        Restart();
    }

    /// <summary>The CPU cycles until the reset of an asynchronous prescaler takes effect: the next TOSC1 edge.</summary>
    internal long ResetDelay => timers.Count > 0 ? timers[0].PrescalerResetDelay : 0;
}

/// <summary>
/// GTCCR's prescaler control: writing a prescaler's reset bit (PSRSYNC, PSRASY, PSR10, PSR0) resets it, and the bit
/// reads 0 again at once, except that PSRASY written while Timer/Counter2 counts asynchronously reads 1 until the reset
/// takes effect at the next TOSC1 edge. With TSM set, the reset bits keep the written values and hold their prescalers
/// in reset, so the timers they clock stop and can be set to the same state; writing TSM 0 clears the reset bits, and
/// the held prescalers start together.
/// </summary>
public sealed class AvrPrescalerReset
{
    private readonly AvrCpu cpu;
    private readonly AvrPrescalerResetConfig config;
    private readonly AvrTimerPrescaler[] prescalers;
    private readonly byte ownedBits;

    /// <summary>TSM and the reset bits as they read.</summary>
    private byte state;

    /// <summary>Counts resets, so a pending asynchronous reset that a later write or a chip reset replaced does nothing.</summary>
    private int generation;

    public AvrPrescalerReset(AvrCpu cpu, AvrPrescalerResetConfig config, IReadOnlyList<AvrTimer> timers)
    {
        this.cpu = cpu;
        this.config = config;
        prescalers = config.Prescalers.Select(prescalerConfig =>
        {
            var prescaler = new AvrTimerPrescaler(cpu);
            foreach (int index in prescalerConfig.Timers)
            {
                timers[index].Prescaler = prescaler;
            }
            return prescaler;
        }).ToArray();
        ownedBits = (byte)(config.Tsm | config.Prescalers.Aggregate(0, (bits, prescaler) => bits | prescaler.ResetBit));

        var previous = cpu.WriteHooks[config.GTCCR];
        cpu.WriteHooks[config.GTCCR] = (value, oldValue, address, mask) =>
        {
            // GTCCR's other bits belong to the ATtiny25/45/85's Timer/Counter1, whose hook stores them; elsewhere they
            // are reserved and read 0.
            bool stored = previous?.Invoke(value, oldValue, address, mask) ?? false;
            byte others = null == previous ? (byte)0 : (byte)((stored ? cpu.Data[config.GTCCR] : value) & ~ownedBits);
            Write(value);
            cpu.Data[config.GTCCR] = (byte)(others | state);
            return true;
        };
    }

    /// <summary>The prescaler of each reset bit, in the configuration's order.</summary>
    public IReadOnlyList<AvrTimerPrescaler> Prescalers => prescalers;

    private void Write(byte value)
    {
        bool tsm = 0 != config.Tsm && 0 != (value & config.Tsm);
        byte newState = tsm ? config.Tsm : (byte)0;
        for (int index = 0; index < prescalers.Length; ++index)
        {
            var prescaler = prescalers[index];
            byte resetBit = config.Prescalers[index].ResetBit;
            bool written = 0 != (value & resetBit);
            if (tsm)
            {
                // The written value is kept, holding the prescaler in reset while it is 1.
                prescaler.Hold(written);
                newState |= written ? resetBit : (byte)0;
                continue;
            }
            if (prescaler.Held)
            {
                prescaler.Hold(false); // TSM written 0: the held prescalers start together
                continue;
            }
            if (!written)
            {
                newState |= (byte)(state & resetBit); // a pending asynchronous reset stays pending
                continue;
            }
            long delay = prescaler.ResetDelay;
            if (0 == delay)
            {
                prescaler.Reset();
                continue;
            }
            // Counting asynchronously: the bit reads 1 until the reset takes effect at the next TOSC1 edge.
            newState |= resetBit;
            int pending = ++generation;
            cpu.AddClockEvent(() =>
            {
                if (pending != generation)
                {
                    return;
                }
                prescaler.Reset();
                cpu.Data[config.GTCCR] &= (byte)~resetBit;
                state &= (byte)~resetBit;
            }, delay);
        }
        state = newState;
    }

    /// <summary>A chip reset: GTCCR reads 0, and every prescaler runs from 0 now.</summary>
    public void Reset()
    {
        ++generation;
        state = 0;
        cpu.Data[config.GTCCR] &= (byte)~ownedBits;
        foreach (var prescaler in prescalers)
        {
            prescaler.ResetState();
        }
    }

    /// <summary>At the end of the reset time-out: the prescalers start from 0 as the chip leaves reset.</summary>
    public void ReleaseReset()
    {
        foreach (var prescaler in prescalers)
        {
            prescaler.Restart();
        }
    }
}
