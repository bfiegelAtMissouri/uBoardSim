// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Core.Assembler;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Cpu;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// The timing of output compare matches. Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document
/// DS40002061A), section "Output Compare Unit" of Timer/Counter0: "A match will set the Output Compare Flag (OCF0A or
/// OCF0B) at the next timer clock cycle", and "Compare Match Blocking by TCNT0 Write": "All CPU write operations to the
/// TCNT0 Register will block any Compare Match that occur in the next timer clock cycle, even when the timer is
/// stopped"; section "Fast PWM Mode" (the duty cycle and the extreme values of OCR0A). The datasheet does not say
/// which wins when a flag is cleared in the cycle a match sets it; an Arduino Uno measured that the clear does
/// (tools/measurements/v2b_flags).
/// </summary>
public class CompareMatchTests
{
    // ATmega328P data-space addresses and bits
    private const int TIFR0 = 0x35, TCCR0A = 0x44, TCCR0B = 0x45, TCNT0 = 0x46, OCR0A = 0x47;
    private const byte OCF0A = 0x02, TOV0 = 0x01, WGM01 = 0x02, Clk1 = 1, Clk64 = 3;

    private static (AvrCpu Cpu, AvrTimer Timer) Timer0()
    {
        var cpu = new AvrCpu(new ushort[0x1000]);
        var timer = new AvrTimer(cpu, AvrTimerConfigs.Timer0);
        return (cpu, timer);
    }

    /// <summary>Writes a register as an instruction does: the clock events the write schedules run at the next cycle.</summary>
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

    [Fact(DisplayName = "Compare match: with clk/64, OCF0A is set at the timer clock after TCNT0 reaches OCR0A, 64 cycles later")]
    public void FlagAtNextTimerClock()
    {
        var (cpu, _) = Timer0();
        Write(cpu, OCR0A, 2);
        Write(cpu, TCCR0B, Clk64); // the prescaler's ticks are at multiples of 64
        RunTo(cpu, 128);
        Assert.Equal(2, cpu.ReadData(TCNT0));
        Assert.Equal(0, cpu.Data[TIFR0] & OCF0A);
        RunTo(cpu, 191);
        Assert.Equal(0, cpu.Data[TIFR0] & OCF0A);
        RunTo(cpu, 192);
        Assert.Equal(3, cpu.ReadData(TCNT0));
        Assert.Equal(OCF0A, cpu.Data[TIFR0] & OCF0A);
    }

    [Fact(DisplayName = "Compare match: clearing OCF0A in the cycle the match sets it leaves it clear, as an Arduino Uno measured; the next match sets it")]
    public void ClearWinsOverSetInTheSameCycle()
    {
        static (AvrCpu Cpu, long FlagCycle) Start()
        {
            var (cpu, _) = Timer0();
            Write(cpu, OCR0A, 5);
            Write(cpu, TCCR0A, WGM01);
            Write(cpu, TCCR0B, Clk1);
            long cycle = cpu.Cycles;
            while (0 == (cpu.Data[TIFR0] & OCF0A))
            {
                RunTo(cpu, ++cycle);
            }
            return (cpu, cycle);
        }

        long flagCycle = Start().FlagCycle;
        var (cpu, _) = Timer0();
        Write(cpu, OCR0A, 5);
        Write(cpu, TCCR0A, WGM01);
        Write(cpu, TCCR0B, Clk1);
        RunTo(cpu, flagCycle - 1);
        Write(cpu, TIFR0, OCF0A); // the write's cycle is flagCycle
        Assert.Equal(flagCycle, cpu.Cycles);
        Assert.Equal(0, cpu.Data[TIFR0] & OCF0A);
        RunTo(cpu, flagCycle + 5);
        Assert.Equal(0, cpu.Data[TIFR0] & OCF0A);
        RunTo(cpu, flagCycle + 6); // the next match, one period of OCR0A + 1 later
        Assert.Equal(OCF0A, cpu.Data[TIFR0] & OCF0A);
    }

    [Fact(DisplayName = "Compare match: a TCNT0 write equal to OCR0A blocks the match at the next timer clock; the next pass matches")]
    public void TcntWriteBlocksMatch()
    {
        var (cpu, _) = Timer0();
        Write(cpu, OCR0A, 0x40);
        Write(cpu, TCCR0B, Clk1);
        Write(cpu, TCNT0, 0x40);
        RunTo(cpu, 20);
        Assert.Equal(0, cpu.Data[TIFR0] & OCF0A);
        RunTo(cpu, 259); // TCNT0 is 0x40 again (it read 0x40 at cycle 3)
        Assert.Equal(0x40, cpu.ReadData(TCNT0));
        Assert.Equal(0, cpu.Data[TIFR0] & OCF0A);
        RunTo(cpu, 260);
        Assert.Equal(OCF0A, cpu.Data[TIFR0] & OCF0A);
    }

    [Fact(DisplayName = "Compare match: a TCNT0 write blocks the match even while the timer is stopped")]
    public void TcntWriteBlocksMatchWhileStopped()
    {
        var (cpu, _) = Timer0();
        Write(cpu, OCR0A, 0x40);
        Write(cpu, TCNT0, 0x40);
        RunTo(cpu, 100);
        Write(cpu, TCCR0B, Clk1);
        RunTo(cpu, 120);
        Assert.Equal(0, cpu.Data[TIFR0] & OCF0A);
        Assert.Equal(0x40 + 19, cpu.ReadData(TCNT0));
    }

    [Fact(DisplayName = "Compare match: OCR0A written equal to TCNT0 is not blocked, so the next timer clock matches")]
    public void OcrWriteIsNotBlocked()
    {
        var (cpu, _) = Timer0();
        Write(cpu, TCCR0B, Clk1);
        Write(cpu, TCNT0, 0x3E);
        RunTo(cpu, 4);
        Assert.Equal(0x40, cpu.ReadData(TCNT0));
        Write(cpu, OCR0A, 0x40);
        Assert.Equal(OCF0A, cpu.Data[TIFR0] & OCF0A);
    }

    [Fact(DisplayName = "Compare match: in CTC mode a TCNT0 write equal to OCR0A blocks the clear, so the counter goes on to MAX and wraps")]
    public void CtcClearBlockedByTcntWrite()
    {
        var (cpu, _) = Timer0();
        Write(cpu, OCR0A, 0x40);
        Write(cpu, TCCR0A, WGM01);
        Write(cpu, TCCR0B, Clk1);
        Write(cpu, TCNT0, 0x40);
        RunTo(cpu, 10);
        Assert.Equal(0x40 + 6, cpu.ReadData(TCNT0)); // written in cycle 3, counting from cycle 5
        Assert.Equal(0, cpu.Data[TIFR0] & (OCF0A | TOV0));
        RunTo(cpu, 4 + 0xC0);
        Assert.Equal(0, cpu.ReadData(TCNT0));
        Assert.Equal(TOV0, cpu.Data[TIFR0] & (OCF0A | TOV0)); // TOV0 at the wrap from MAX
    }

    [Theory(DisplayName = "Compare match: fast PWM on OC0A is high for OCR0A + 1 of 256 timer clocks, a one-clock spike for 0 and always high for 255")]
    [InlineData(0x7F, 128)]
    [InlineData(0, 1)]
    [InlineData(0xFF, 256)]
    public void FastPwmDuty(int ocr, int highClocks)
    {
        var chip = new Atmega328pChip();
        var result = AvrAssembler.Assemble($"""
                  sbi 0x0A, 6        ; DDRD: OC0A (PD6) an output
                  ldi r16, {ocr}
                  out 0x27, r16      ; OCR0A
                  ldi r16, 0x83
                  out 0x24, r16      ; TCCR0A: COM0A1, fast PWM (WGM01, WGM00)
                  ldi r16, 0x02
                  out 0x25, r16      ; TCCR0B: clk/8, so the 2-cycle loop resolves one timer clock
            loop: rjmp loop
            """);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        chip.LoadProgram(result.ToBinary());
        var port = chip.Port('D');
        chip.RunCycles(3000); // past the first BOTTOM, which sets OC0A for the first time
        long high = 0, start = chip.Cpu.Cycles;
        long last = start;
        bool level = port.PinLevel(6);
        port.PinChanged += (pin, newLevel) =>
        {
            if (6 != pin)
            {
                return;
            }
            if (level)
            {
                high += chip.Cpu.Cycles - last;
            }
            last = chip.Cpu.Cycles;
            level = newLevel;
        };
        chip.RunCycles(256 * 8 * 20);
        if (level)
        {
            high += chip.Cpu.Cycles - last;
        }
        double periods = (chip.Cpu.Cycles - start) / (256.0 * 8);
        Assert.InRange(high / periods / 8, highClocks - 0.25, highClocks + 0.25);
    }
}
