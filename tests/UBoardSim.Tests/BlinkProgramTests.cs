// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel

using UBoardSim.Avr;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// Runs programs from tests/Programs, built by avr-gcc 7.3.0, and checks when PB5 changes. Together these check the
/// HEX loader, the GPIO port, the CPU's cycle counting, Timer0, and interrupts.
/// </summary>
public class BlinkProgramTests
{
    private const int PB5 = 5;

    /// <summary>
    /// Cycles from reset to the first OUT to PORTB, counted before OUT's own cycle: JMP (3), the C startup code
    /// (EOR, OUT, LDI, LDI, OUT, OUT: 6), CALL main (4), then SBI (2), LDI, IN, and EOR (3).
    /// </summary>
    private const long FirstToggleCycle = 18;

    /// <summary>
    /// Cycles from one OUT to PORTB to the next: _delay_ms(500) at 16 MHz (8,000,000 cycles: LDI x3, the
    /// SUBI/SBCI/SBCI/BRNE loop 1,599,999 times, RJMP .+0, NOP), then RJMP back (2), IN, EOR, and OUT (3).
    /// </summary>
    private const long TogglePeriodCycles = 8_000_005;

    /// <summary>An ATmega328P (32 KB flash, 2 KB SRAM) with a program from tests/Programs loaded.</summary>
    private static AvrCpu LoadProgram(string fileName)
    {
        string hex = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Programs", fileName));
        var cpu = new AvrCpu(new ushort[0x4000], new AvrDataSpace(0x800));
        IntelHex.Load(hex, cpu);
        return cpu;
    }

    /// <summary>
    /// blink.hex: the expected cycle counts come from the program's disassembly (avr-objdump -d) and the ATmega328P
    /// instruction timing.
    /// </summary>
    [Fact(DisplayName = "blink.hex: PB5 toggles every 500 ms of 16 MHz cycles, plus the 5-cycle loop")]
    public void BlinkTogglesPb5()
    {
        var cpu = LoadProgram("blink.hex");
        var portB = new AvrIoPort(cpu, AvrPortConfigs.PortB);

        var toggles = new List<(long Cycle, int Value)>();
        portB.AddListener((value, oldValue) =>
        {
            if ((value & (1 << PB5)) != (oldValue & (1 << PB5)))
            {
                toggles.Add((cpu.Cycles, value & (1 << PB5)));
            }
        });

        while (toggles.Count < 3)
        {
            AvrInstruction.Execute(cpu);
            cpu.Tick();
            Assert.True(cpu.Cycles < 3 * TogglePeriodCycles, "PB5 did not toggle three times.");
        }

        Assert.Equal(
            [
                (FirstToggleCycle, 1 << PB5),
                (FirstToggleCycle + TogglePeriodCycles, 0),
                (FirstToggleCycle + 2 * TogglePeriodCycles, 1 << PB5),
            ],
            toggles);
        Assert.Equal(PinState.High, portB.GetPinState(PB5));
    }

    /// <summary>Word address of the TIMER0_OVF interrupt vector.</summary>
    private const int Timer0OverflowVector = 0x20;

    /// <summary>Timer0 at clock/64 overflows every 64 * 256 cycles.</summary>
    private const long OverflowPeriodCycles = 64 * 256;

    /// <summary>
    /// The most cycles an overflow interrupt can wait: the program reads the 4-byte count with interrupts off
    /// (CLI, four 2-cycle LDS, then OUT SREG: 10 cycles), and then the instruction in progress must finish.
    /// </summary>
    private const long MaxInterruptDelayCycles = 16;

    /// <summary>SRAM address of the program's 32-bit overflow counter (from the disassembly).</summary>
    private const int OverflowCountAddress = 0x100;

    /// <summary>
    /// timer0_blink.hex sets up Timer0 as the Arduino core does for millis(): fast PWM, clock/64, and the overflow
    /// interrupt, whose service routine counts overflows. The main loop toggles PB5 after each 100 overflows.
    /// </summary>
    [Fact(DisplayName = "timer0_blink.hex: Timer0 overflow interrupts every 16,384 cycles, and PB5 toggles every 100 of them")]
    public void Timer0BlinkTogglesPb5()
    {
        var cpu = LoadProgram("timer0_blink.hex");
        var portB = new AvrIoPort(cpu, AvrPortConfigs.PortB);
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);

        var toggles = new List<long>();
        portB.AddListener((value, oldValue) =>
        {
            if ((value & (1 << PB5)) != (oldValue & (1 << PB5)))
            {
                toggles.Add(cpu.Cycles);
            }
        });

        var interrupts = new List<long>();
        while (toggles.Count < 3)
        {
            AvrInstruction.Execute(cpu);
            cpu.Tick();
            if (Timer0OverflowVector == cpu.PC)
            {
                interrupts.Add(cpu.Cycles);
            }
            Assert.True(cpu.Cycles < 4 * 100 * OverflowPeriodCycles, "PB5 did not toggle three times.");
        }

        // The service routine ran once for each interrupt taken, and its count is in SRAM.
        Assert.Equal(interrupts.Count, BitConverter.ToInt32(cpu.Data[OverflowCountAddress..(OverflowCountAddress + 4)]));
        Assert.InRange(interrupts.Count, 300, 301);

        // Each interrupt comes one overflow period after the one before, within the interrupt delay, and over the
        // whole run the timer keeps exact time.
        for (int i = 1; i < interrupts.Count; ++i)
        {
            Assert.InRange(interrupts[i] - interrupts[i - 1],
                OverflowPeriodCycles - MaxInterruptDelayCycles, OverflowPeriodCycles + MaxInterruptDelayCycles);
        }
        Assert.InRange(interrupts[^1] - interrupts[0] - (interrupts.Count - 1) * OverflowPeriodCycles,
            -MaxInterruptDelayCycles, MaxInterruptDelayCycles);

        // PB5 toggles every 100 overflows (1,638,400 cycles, 102.4 ms at 16 MHz), within the main loop's polling time.
        const long togglePeriod = 100 * OverflowPeriodCycles;
        const long maxPollingCycles = 64;
        for (int i = 1; i < toggles.Count; ++i)
        {
            Assert.InRange(toggles[i] - toggles[i - 1], togglePeriod - maxPollingCycles, togglePeriod + maxPollingCycles);
        }
    }
}
