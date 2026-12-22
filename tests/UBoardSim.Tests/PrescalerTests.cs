// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Core.Boards;
using UBoardSim.Avr;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// The timer prescalers and GTCCR. Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document
/// DS40002061A), sections "Timer/Counter0 and Timer/Counter1 Prescalers" (the prescaler is free running and shared;
/// the first count comes 1 to N+1 cycles after the timer is enabled; PSRSYNC, TSM) and "Timer/Counter2 Prescaler"
/// (PSRASY); ATtiny25/45/85 datasheet (Atmel document 2586Q), GTCCR TSM and PSR0; ATtiny2313A/4313 datasheet (Atmel
/// document 8246B), GTCCR PSR10.
/// </summary>
public class PrescalerTests
{
    // ATmega328P data-space addresses
    private const int GTCCR = 0x43, TCCR0B = 0x45, TCNT0 = 0x46, TCCR1B = 0x81, TCNT1 = 0x84, TCCR2B = 0xB1,
        TCNT2 = 0xB2, ASSR = 0xB6;

    // GTCCR bits
    private const byte TSM = 0x80, PSRASY = 0x02, PSRSYNC = 0x01;

    /// <summary>clk/64 for Timer/Counter0 and Timer/Counter1 (CS = 3), and for Timer/Counter2 (CS = 4).</summary>
    private const byte Clk64 = 3, Clk64Timer2 = 4;

    private static (AvrCpu Cpu, AvrTimer[] Timers, AvrPrescalerReset Reset) Atmega328()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        AvrTimer[] timers =
        [
            new(cpu, AvrTimerConfigs.Timer0), new(cpu, AvrTimerConfigs.Timer1), new(cpu, AvrTimerConfigs.Timer2),
        ];
        var reset = new AvrPrescalerReset(cpu, AvrPrescalerResetConfigs.Atmega328, timers);
        return (cpu, timers, reset);
    }

    /// <summary>Writes a register as an instruction does: the clock events that the write schedules (such as a new
    /// clock select's) run at the next cycle.</summary>
    private static void Write(AvrCpu cpu, int address, byte value)
    {
        cpu.WriteData((ushort)address, value);
        RunTo(cpu, cpu.Cycles + 1);
    }

    private static void RunTo(AvrCpu cpu, long cycle)
    {
        cpu.Cycles = cycle;
        cpu.Tick();
    }

    [Fact(DisplayName = "Prescaler: a timer that selects clk/64 counts at the free-running prescaler's ticks, 1 to 64 cycles after the write, and Timer/Counter0 and Timer/Counter1 share the ticks")]
    public void FirstCountAtPrescalerTick()
    {
        var (cpu, _, _) = Atmega328();
        RunTo(cpu, 100);
        Write(cpu, TCCR0B, Clk64);
        RunTo(cpu, 110);
        Write(cpu, TCCR1B, Clk64);

        RunTo(cpu, 127);
        Assert.Equal(0, cpu.ReadData(TCNT0));
        Assert.Equal(0, cpu.ReadData(TCNT1));
        RunTo(cpu, 128); // the prescaler's tick: 28 cycles after Timer/Counter0's write, 18 after Timer/Counter1's
        Assert.Equal(1, cpu.ReadData(TCNT0));
        Assert.Equal(1, cpu.ReadData(TCNT1));
        RunTo(cpu, 192);
        Assert.Equal(2, cpu.ReadData(TCNT0));
        Assert.Equal(2, cpu.ReadData(TCNT1));
    }

    [Fact(DisplayName = "Prescaler: PSRSYNC restarts the prescaler of Timer/Counter0 and Timer/Counter1, reads 0, and leaves Timer/Counter2's prescaler alone")]
    public void PsrsyncResetsSynchronousPrescaler()
    {
        var (cpu, _, _) = Atmega328();
        RunTo(cpu, 100);
        Write(cpu, TCCR0B, Clk64);
        Write(cpu, TCCR2B, Clk64Timer2);
        RunTo(cpu, 150);
        Write(cpu, GTCCR, PSRSYNC);
        Assert.Equal(0, cpu.ReadData(GTCCR));

        RunTo(cpu, 192);
        // Counted at 128; the prescaler starts from 0 one cycle after the write (measured), so the tick at 192 moves to
        // 215.
        Assert.Equal(1, cpu.ReadData(TCNT0));
        Assert.Equal(2, cpu.ReadData(TCNT2)); // its own prescaler: 128 and 192
        RunTo(cpu, 214);
        Assert.Equal(1, cpu.ReadData(TCNT0));
        RunTo(cpu, 215);
        Assert.Equal(2, cpu.ReadData(TCNT0));
    }

    [Fact(DisplayName = "Prescaler: with TSM, PSRSYNC stays set and halts Timer/Counter0 and Timer/Counter1; writing TSM 0 clears it and both start together")]
    public void TsmHaltsAndStartsTimersTogether()
    {
        var (cpu, _, _) = Atmega328();
        RunTo(cpu, 100);
        Write(cpu, TCCR2B, 1); // clk/1, which does not come from a prescaler, from cycle 101
        Write(cpu, GTCCR, TSM | PSRSYNC);
        Write(cpu, TCCR0B, Clk64);
        Write(cpu, TCCR1B, Clk64);
        Write(cpu, TCNT0, 10);
        Write(cpu, TCNT1 + 1, 0);
        Write(cpu, TCNT1, 20);
        RunTo(cpu, 1000);
        Assert.Equal(TSM | PSRSYNC, cpu.ReadData(GTCCR));
        Assert.Equal(10, cpu.ReadData(TCNT0));
        Assert.Equal(20, cpu.ReadData(TCNT1));
        Assert.Equal((1000 - 101) & 0xFF, cpu.ReadData(TCNT2));

        Write(cpu, GTCCR, 0); // at cycle 1000: the prescaler starts from 0 a cycle later
        Assert.Equal(0, cpu.ReadData(GTCCR));
        RunTo(cpu, 1064);
        Assert.Equal(10, cpu.ReadData(TCNT0));
        Assert.Equal(20, cpu.ReadData(TCNT1));
        RunTo(cpu, 1065);
        Assert.Equal(11, cpu.ReadData(TCNT0));
        Assert.Equal(21, cpu.ReadData(TCNT1));
    }

    [Fact(DisplayName = "Prescaler: TSM with PSRSYNC also halts a timer at clk/1, which an Arduino Uno and Mega measured, and it counts from the release")]
    public void TsmHaltsClk1()
    {
        var (cpu, _, _) = Atmega328();
        RunTo(cpu, 100);
        Write(cpu, GTCCR, TSM | PSRSYNC);
        Write(cpu, TCCR0B, 1);
        RunTo(cpu, 200);
        Assert.Equal(0, cpu.ReadData(TCNT0));
        Write(cpu, GTCCR, 0); // at cycle 200: the timer counts from 201, a cycle later, as measured
        RunTo(cpu, 220);
        Assert.Equal(19, cpu.ReadData(TCNT0));
        RunTo(cpu, 221);
        Assert.Equal(20, cpu.ReadData(TCNT0));
    }

    [Fact(DisplayName = "Prescaler: with TSM, writing PSRSYNC 0 releases its prescaler while PSRASY holds Timer/Counter2's")]
    public void TsmKeepsEachResetBit()
    {
        var (cpu, _, _) = Atmega328();
        Write(cpu, GTCCR, TSM | PSRSYNC | PSRASY);
        Write(cpu, TCCR0B, Clk64);
        Write(cpu, TCCR2B, Clk64Timer2);
        RunTo(cpu, 500);
        Write(cpu, GTCCR, TSM | PSRASY);
        Assert.Equal(TSM | PSRASY, cpu.ReadData(GTCCR));
        RunTo(cpu, 565); // the prescaler starts from 0 a cycle after the release
        Assert.Equal(1, cpu.ReadData(TCNT0));
        Assert.Equal(0, cpu.ReadData(TCNT2));
    }

    [Fact(DisplayName = "Prescaler: PSRASY written while Timer/Counter2 counts asynchronously reads 1 until the next TOSC1 edge")]
    public void PsrasyAsynchronousStaysSetUntilTosc1Edge()
    {
        var (cpu, timers, _) = Atmega328();
        timers[2].AsynchronousClockHz = 32768;
        Write(cpu, ASSR, 0x20); // AS2
        RunTo(cpu, 10);
        Write(cpu, GTCCR, PSRASY);
        Assert.Equal(PSRASY, cpu.ReadData(GTCCR));
        RunTo(cpu, 400);
        Assert.Equal(PSRASY, cpu.ReadData(GTCCR));
        RunTo(cpu, 489); // 16 MHz / 32.768 kHz: the first TOSC1 edge is at cycle 488.28, so the reset is at cycle 489
        Assert.Equal(0, cpu.ReadData(GTCCR));
    }

    [Fact(DisplayName = "Prescaler: on the ATtiny85, TSM with PSR0 halts Timer/Counter0 and keeps Timer/Counter1's GTCCR bits")]
    public void Attiny85Psr0()
    {
        var chip = new AttinyX5Chip();
        const int GTCCR85 = 0x4C, TCCR0B85 = 0x53, TCNT085 = 0x52;
        chip.Cpu.WriteData(GTCCR85, TSM | 0x40 | 0x20 | 0x01); // TSM, PWM1B, COM1B1, PSR0
        chip.Cpu.WriteData(TCCR0B85, Clk64);
        chip.RunCycles(10_000);
        Assert.Equal(0, chip.Cpu.ReadData(TCNT085));
        Assert.Equal(TSM | 0x40 | 0x20 | 0x01, chip.Cpu.ReadData(GTCCR85));
        chip.Cpu.WriteData(GTCCR85, 0x40 | 0x20);
        Assert.Equal(0x40 | 0x20, chip.Cpu.ReadData(GTCCR85));
        chip.RunCycles(6400);
        Assert.InRange(chip.Cpu.ReadData(TCNT085), 99, 101);
    }

    [Fact(DisplayName = "Prescaler: the ATtiny2313A/4313 has no TSM, so its GTCCR reads 0 after PSR10 and the timers keep counting")]
    public void AttinyX313HasNoTsm()
    {
        var chip = new AttinyX313Chip();
        const int GTCCR313 = 0x43, TCCR0B313 = 0x53, TCNT0313 = 0x52;
        chip.Cpu.WriteData(TCCR0B313, Clk64);
        chip.Cpu.WriteData(GTCCR313, TSM | 0x01);
        Assert.Equal(0, chip.Cpu.ReadData(GTCCR313));
        chip.RunCycles(6400);
        Assert.InRange(chip.Cpu.ReadData(TCNT0313), 99, 101);
    }

    [Fact(DisplayName = "Prescaler: the prescaler stops with the I/O clock in power-down and keeps its phase, but keeps running while PRR stops one timer")]
    public void PrescalerPhaseAcrossClockStops()
    {
        var (cpu, _, _) = Atmega328();
        RunTo(cpu, 100);
        Write(cpu, TCCR0B, Clk64);
        Write(cpu, TCCR1B, Clk64);
        RunTo(cpu, 140);
        // Timer/Counter1 alone stopped (PRR) for 30 cycles; the prescaler keeps its ticks at multiples of 64.
        cpu.Events.SetFrozen(1 << (int)ClockDomain.Timer1);
        RunTo(cpu, 170);
        cpu.Events.SetFrozen(0);
        RunTo(cpu, 192);
        Assert.Equal(2, cpu.ReadData(TCNT0));
        Assert.Equal(2, cpu.ReadData(TCNT1));
        // The I/O clock and both timers stopped for 1000 cycles: every later tick comes 1000 cycles later.
        RunTo(cpu, 200);
        cpu.Events.SetFrozen((1 << (int)ClockDomain.Io) | (1 << (int)ClockDomain.Timer0) | (1 << (int)ClockDomain.Timer1));
        RunTo(cpu, 1200);
        cpu.Events.SetFrozen(0);
        RunTo(cpu, 1255);
        Assert.Equal(2, cpu.ReadData(TCNT0));
        RunTo(cpu, 1256);
        Assert.Equal(3, cpu.ReadData(TCNT0));
        Assert.Equal(3, cpu.ReadData(TCNT1));
    }
}
