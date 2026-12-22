// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Core.Peripherals;
using UBoardSim.Components;
using UBoardSim.Avr;
using UBoardSim.Core.Boards;

namespace UBoardSim.Tests;

/// <summary>
/// The sleep modes, PRR, and BODS on the Uno. Reference: ATmega328P datasheet section "PM - Power Management and
/// Sleep Modes" (the sleep mode table, the wake-up sources of each mode, PRR, and MCUCR BODS and BODSE).
/// </summary>
public class SleepModeTests
{
    private const int TCNT0 = 0x46, TCCR0B = 0x45, PRR = 0x64, MCUCR = 0x55;
    private const byte BODS = 0x40, BODSE = 0x20;

    // Vectors, as byte addresses for .org
    private const int Int0Vector = 0x04, Pcint0Vector = 0x0C, WatchdogVector = 0x18, AdcVector = 0x54, UsartRxVector = 0x48;

    private static ArduinoUno Load(string source)
    {
        var uno = new ArduinoUno();
        var result = AvrAssembler.Assemble(source);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        uno.LoadProgram(result.ToBinary());
        return uno;
    }

    /// <summary>
    /// A program that starts Timer0 (no prescaling), runs <paramref name="setup"/>, then sleeps in mode
    /// <paramref name="mode"/> in a loop. Each interrupt handler in <paramref name="handlers"/> (a vector byte address
    /// and code) counts in r20 and sets r21 to its vector. The main loop counts wake-ups in r22.
    /// </summary>
    private static string SleepProgram(int mode, string setup, params (int Vector, string Code)[] handlers) =>
        SleepProgramWith(mode, setup, "", handlers);

    /// <summary><see cref="SleepProgram"/>, with <paramref name="beforeSleep"/> run before each SLEEP.</summary>
    private static string SleepProgramWith(int mode, string setup, string beforeSleep, (int Vector, string Code)[] handlers)
    {
        var vectors = string.Join("\n", handlers.Select((handler, index) => $"""
              .org {handler.Vector}
              rjmp handler{index}
        """));
        var bodies = string.Join("\n", handlers.Select((handler, index) => $"""
        handler{index}:
              {handler.Code}
              inc r20
              ldi r21, {handler.Vector}
              reti
        """));
        return $"""
              rjmp start
        {vectors}
              .org 0x68
        start:
              clr r20
              clr r21
              clr r22
              ldi r16, 0x01
              out 0x25, r16       ; TCCR0B: Timer0, no prescaling
              {setup}
              ldi r16, {(mode << 1) | 1}
              out 0x33, r16       ; SMCR: the sleep mode, SE
              sei
        sleep_loop:
              {beforeSleep}
              sleep
        awake:
              inc r22
              rjmp sleep_loop
        {bodies}
        """;
    }

    /// <summary>Enables the watchdog interrupt with a 16 ms timeout.</summary>
    private const string WatchdogInterrupt16Ms = """
              ldi r16, 0x18
              sts 0x60, r16       ; WDTCSR: WDCE | WDE
              ldi r16, 0x40
              sts 0x60, r16       ; WDTCSR: WDIE, 16 ms
        """;

    /// <summary>Runs until the PC reaches the byte address <paramref name="address"/>; returns the cycle.</summary>
    private static long RunUntilPc(ArduinoUno uno, int address, long maxCycles)
    {
        long end = uno.Cpu.Cycles + maxCycles;
        while (address / 2 != uno.Cpu.PC && uno.Cpu.Cycles < end)
        {
            uno.Step();
        }
        Assert.Equal(address / 2, (int)uno.Cpu.PC);
        return uno.Cpu.Cycles;
    }

    [Theory(DisplayName = "Sleep: the watchdog wakes the CPU from each mode, after the start-up time of the mode")]
    [InlineData(0, 0)] // idle
    [InlineData(1, 0)] // ADC noise reduction
    [InlineData(2, 16384)] // power-down: 16K CK with the Uno's fuses
    [InlineData(3, 16384)] // power-save
    [InlineData(6, 6)] // standby
    [InlineData(7, 6)] // extended standby
    public void WatchdogWakeUp(int mode, long startup)
    {
        var uno = Load(SleepProgram(mode, WatchdogInterrupt16Ms, (WatchdogVector, "nop")));
        long flag = -1;
        uno.Cpu.InterruptFlagRaised += interrupt =>
        {
            if (0x60 == interrupt.FlagRegister && -1 == flag)
            {
                flag = uno.Cpu.Cycles;
            }
        };
        long entered = RunUntilPc(uno, WatchdogVector, 20 * 16_000);
        Assert.True(0 < flag);
        // The start-up time, then the interrupt response time, 4 cycles longer when the CPU sleeps.
        Assert.InRange(entered - flag, startup + 8, startup + 8 + 1);
    }

    [Theory(DisplayName = "Sleep: Timer0 counts in idle, and stops in every other mode")]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(6, false)]
    public void TimerStopsOutsideIdle(int mode, bool counts)
    {
        var uno = Load(SleepProgram(mode, ""));
        uno.RunCycles(200);
        Assert.True(uno.Cpu.Sleeping);
        int before = uno.Cpu.ReadData(TCNT0);
        uno.RunCycles(100);
        int after = uno.Cpu.ReadData(TCNT0);
        Assert.Equal(counts, before != after);
    }

    [Fact(DisplayName = "Sleep: after a wake-up from power-down, Timer0 continues from the count it stopped at")]
    public void TimerResumesAfterPowerDown()
    {
        var uno = Load(SleepProgram(2, WatchdogInterrupt16Ms, (WatchdogVector, "in r23, 0x26"))); // r23 = TCNT0
        uno.RunCycles(100);
        Assert.True(uno.Cpu.Sleeping);
        int asleep = uno.Timer0.DebugTcnt;
        RunUntilPc(uno, WatchdogVector, 20 * 16_000);
        uno.RunCycles(4); // the IN instruction
        // Only the cycles awake (the wake-up's 4 cycles, the interrupt entry, and the RJMP) were counted.
        Assert.InRange((uno.Cpu.Data[23] - asleep + 256) % 256, 4, 12);
    }

    [Fact(DisplayName = "Sleep: INT0 at a low level wakes the CPU from power-down, and an edge does not")]
    public void Int0WakesFromPowerDownOnlyAtLowLevel()
    {
        foreach (var (eicra, wakes) in new[] { (0x00, true), (0x02, false), (0x01, false) })
        {
            var uno = Load(SleepProgram(2, $"""
                  ldi r16, {eicra}
                  sts 0x69, r16       ; EICRA: ISC01:0
                  ldi r16, 0x01
                  out 0x1D, r16       ; EIMSK: INT0
            """, (Int0Vector, "cbi 0x1D, 0"))); // the handler disables INT0, so a low level runs it once
            IBoard board = uno;
            var d2 = board.Pin("D2");
            d2.Apply(true);
            uno.RunCycles(100);
            Assert.True(uno.Cpu.Sleeping);
            d2.Apply(false);
            uno.RunCycles(20_000);
            Assert.Equal(wakes ? 1 : 0, (int)uno.Cpu.Data[20]);
            Assert.Equal(wakes, !uno.Cpu.Sleeping || 0 != uno.Cpu.Data[22]);
            if (!wakes)
            {
                Assert.Equal(0, uno.Cpu.Data[0x3C] & 0x01); // the edge did not set INTF0
            }
        }
    }

    [Fact(DisplayName = "Sleep: a pin change interrupt wakes the CPU from power-down")]
    public void PinChangeWakesFromPowerDown()
    {
        var uno = Load(SleepProgram(2, """
              ldi r16, 0x01
              sts 0x68, r16       ; PCICR: PCIE0 (PORTB)
              sts 0x6B, r16       ; PCMSK0: PCINT0 (D8)
        """, (Pcint0Vector, "nop")));
        IBoard board = uno;
        board.Pin("D8").Apply(false);
        uno.RunCycles(100);
        board.Pin("D8").Apply(true);
        uno.RunCycles(20_000);
        Assert.Equal(1, uno.Cpu.Data[20]);
        Assert.Equal(Pcint0Vector, uno.Cpu.Data[21]);
    }

    [Fact(DisplayName = "Sleep: a low level that ends during the start-up time wakes the CPU without the interrupt")]
    public void LevelEndsDuringStartup()
    {
        var uno = Load(SleepProgram(2, """
              ldi r16, 0x01
              out 0x1D, r16       ; EIMSK: INT0, low level
        """, (Int0Vector, "nop")));
        IBoard board = uno;
        var d2 = board.Pin("D2");
        d2.Apply(true);
        uno.RunCycles(100);
        d2.Apply(false);
        uno.RunCycles(1000);
        Assert.True(uno.Cpu.Sleeping); // still starting the oscillator
        d2.Apply(true);
        uno.RunCycles(16_000);
        Assert.Equal(0, uno.Cpu.Data[20]); // no interrupt
        Assert.Equal(1, uno.Cpu.Data[22]); // but the CPU woke and ran the instruction after SLEEP
    }

    [Fact(DisplayName = "Sleep: ADC noise reduction mode starts a conversion, whose interrupt wakes the CPU")]
    public void AdcNoiseReduction()
    {
        var uno = Load(SleepProgram(1, """
              ldi r16, 0x40
              sts 0x7C, r16       ; ADMUX: AVCC, ADC0
              ldi r16, 0x8A
              sts 0x7A, r16       ; ADCSRA: ADEN, ADIE, prescaler 4
        """, (AdcVector, "lds r23, 0x78")));
        uno.SetAnalogVoltage("A0", 2.5);
        long entered = RunUntilPc(uno, AdcVector, 2000);
        Assert.InRange(entered, 25 * 4, 25 * 4 + 60);
        uno.RunCycles(10);
        Assert.Equal(1, uno.Cpu.Data[20]);
        Assert.Equal(0x00, uno.Cpu.Data[23]); // 512 = 0x200: ADCL is 0x00
        Assert.Equal(0x02, uno.Cpu.Data[0x79]); // ADCH
    }

    [Fact(DisplayName = "Sleep: in power-down the ADC stops, so a conversion in progress does not finish")]
    public void AdcStopsInPowerDown()
    {
        var uno = Load(SleepProgram(2, """
              ldi r16, 0xCF
              sts 0x7A, r16       ; ADCSRA: ADEN, ADSC, ADIE, prescaler 128
        """, (AdcVector, "nop")));
        uno.RunCycles(20_000);
        Assert.True(uno.Cpu.Sleeping);
        Assert.True(uno.Adc!.Converting);
        Assert.Equal(0, uno.Cpu.Data[20]);
    }

    [Fact(DisplayName = "Sleep: the USART receives in idle and wakes the CPU, and receives nothing in power-down")]
    public void UsartRxOnlyInIdle()
    {
        foreach (var (mode, receives) in new[] { (0, true), (2, false) })
        {
            var uno = Load(SleepProgram(mode, """
                  ldi r16, 103
                  sts 0xC4, r16       ; UBRR0L: 9600 baud
                  ldi r16, 0x90
                  sts 0xC1, r16       ; UCSR0B: RXCIE0, RXEN0
            """, (UsartRxVector, "lds r23, 0xC6")));
            IBoard board = uno;
            var terminal = new SerialTerminal(board, board.Pin("D1"), board.Pin("D0"));
            uno.RunMilliseconds(0.1);
            terminal.Send((byte)'K');
            uno.RunMilliseconds(2);
            Assert.Equal(receives ? 1 : 0, (int)uno.Cpu.Data[20]);
            Assert.Equal(receives ? (byte)'K' : 0, uno.Cpu.Data[23]);
        }
    }

    [Fact(DisplayName = "PRR: PRTIM0 stops Timer0, its registers read 0 and ignore writes, and clearing it resumes the count")]
    public void PrrStopsTimer0()
    {
        var uno = Load("""
            idle:
              rjmp idle
        """);
        var cpu = uno.Cpu;
        cpu.WriteData(TCCR0B, 0x01);
        uno.RunCycles(50);
        int before = cpu.ReadData(TCNT0);
        cpu.WriteData(PRR, 0x20); // PRTIM0
        Assert.Equal(0, cpu.ReadData(TCNT0));
        Assert.Equal(0, cpu.ReadData(TCCR0B));
        cpu.WriteData(TCNT0, 200); // ignored
        uno.RunCycles(100);
        cpu.WriteData(PRR, 0);
        int after = cpu.ReadData(TCNT0);
        Assert.InRange(after - before, 0, 3);
        Assert.Equal(0x01, cpu.ReadData(TCCR0B));
    }

    [Fact(DisplayName = "PRR: each bit stops its own peripheral only")]
    public void PrrBits()
    {
        var uno = new ArduinoUno();
        foreach (var (bit, domain) in new[]
        {
            (7, ClockDomain.Twi), (6, ClockDomain.Timer2), (5, ClockDomain.Timer0), (3, ClockDomain.Timer1),
            (2, ClockDomain.Spi), (1, ClockDomain.Usart), (0, ClockDomain.Adc),
        })
        {
            uno.Cpu.WriteData(PRR, (byte)(1 << bit));
            foreach (var other in Enum.GetValues<ClockDomain>())
            {
                Assert.Equal(other == domain, uno.Cpu.Events.IsFrozen(other));
            }
        }
        uno.Cpu.WriteData(PRR, 0x10); // bit 4 is reserved
        Assert.DoesNotContain(Enum.GetValues<ClockDomain>(), domain => uno.Cpu.Events.IsFrozen(domain));
    }

    [Fact(DisplayName = "PRR: with PRADC set, the analog comparator cannot use the ADC multiplexer")]
    public void PrrAdcAndComparator()
    {
        var uno = new ArduinoUno();
        uno.SetAnalogVoltage("D6", 2.0);
        uno.SetAnalogVoltage("D7", 3.0);
        uno.SetAnalogVoltage("A1", 1.0);
        uno.Cpu.WriteData(0x7C, 0x01); // ADMUX: ADC1
        uno.Cpu.WriteData(0x7B, 0x40); // ADCSRB: ACME
        uno.RunCycles(8); // the comparator's propagation delay and output synchronizer (6 cycles to rise, 4 to fall)
        Assert.Equal(0x20, uno.Cpu.Data[0x50] & 0x20); // 2.0 V against A1, 1.0 V
        uno.Cpu.WriteData(PRR, 0x01); // PRADC
        uno.Cpu.WriteData(0x50, 0x10); // ACSR: clear ACI; and compare again
        uno.RunCycles(8); // the comparator's propagation delay and output synchronizer (6 cycles to rise, 4 to fall)
        Assert.Equal(0, uno.Cpu.Data[0x50] & 0x20); // 2.0 V against AIN1, 3.0 V
    }

    [Fact(DisplayName = "PRR: a reset clears PRR")]
    public void ResetClearsPrr()
    {
        var uno = new ArduinoUno();
        uno.Cpu.WriteData(PRR, 0xFF);
        uno.PressReset();
        Assert.Equal(0, uno.Cpu.Data[PRR]);
        Assert.False(uno.Cpu.Events.IsFrozen(ClockDomain.Timer0));
    }

    [Fact(DisplayName = "BODS: set only by the timed sequence with BODSE, and cleared 3 cycles later")]
    public void BodsTimedSequence()
    {
        var uno = new ArduinoUno();
        var cpu = uno.Cpu;
        cpu.WriteData(MCUCR, BODS);
        Assert.Equal(0, cpu.Data[MCUCR] & BODS);
        cpu.WriteData(MCUCR, BODS | BODSE);
        Assert.Equal(BODSE, cpu.Data[MCUCR] & (BODS | BODSE));
        cpu.Cycles += 2;
        cpu.WriteData(MCUCR, BODS);
        Assert.Equal(BODS, cpu.Data[MCUCR] & BODS);
        cpu.Cycles += 3;
        cpu.Tick();
        Assert.Equal(0, cpu.Data[MCUCR] & (BODS | BODSE));

        cpu.WriteData(MCUCR, BODS | BODSE);
        cpu.Cycles += 5; // too late
        cpu.Tick();
        cpu.WriteData(MCUCR, BODS);
        Assert.Equal(0, cpu.Data[MCUCR] & BODS);
    }

    [Fact(DisplayName = "BODS: a SLEEP right after the sequence turns the BOD off, and waking from standby takes about 60 µs")]
    public void BodsSleep()
    {
        var uno = Load(SleepProgramWith(6, WatchdogInterrupt16Ms, """
              ldi r18, 0x60
              ldi r19, 0x40
              out 0x35, r18       ; MCUCR: BODS | BODSE
              out 0x35, r19       ; MCUCR: BODS
        """, [(WatchdogVector, "nop")]));
        long flag = -1;
        uno.Cpu.InterruptFlagRaised += interrupt =>
        {
            if (0x60 == interrupt.FlagRegister && -1 == flag)
            {
                flag = uno.Cpu.Cycles;
            }
        };
        uno.RunCycles(100);
        Assert.True(uno.Cpu.Sleeping);
        Assert.True(uno.PowerManagement.BodDisabledInSleep);
        long entered = RunUntilPc(uno, WatchdogVector, 20 * 16_000);
        Assert.InRange(entered - flag, 960 + 8, 960 + 9);
        Assert.False(uno.PowerManagement.BodDisabledInSleep);
    }

    [Fact(DisplayName = "Sleep: the reserved modes stop no clock")]
    public void ReservedModes()
    {
        var uno = Load(SleepProgram(4, ""));
        uno.RunCycles(200);
        Assert.True(uno.Cpu.Sleeping);
        int before = uno.Cpu.ReadData(TCNT0);
        uno.RunCycles(50);
        Assert.NotEqual(before, uno.Cpu.ReadData(TCNT0));
    }

    [Fact(DisplayName = "Clock domains: a frozen domain's events wait with the cycles they had left, and others run")]
    public void FrozenDomainEventsWait()
    {
        var cpu = new AvrCpu(new ushort[1024], new AvrDataSpace());
        var ran = new List<(string Name, long Cycle)>();
        cpu.Events.Add(() => ran.Add(("timer", cpu.Cycles)), 100, ClockDomain.Timer0);
        cpu.Events.Add(() => ran.Add(("system", cpu.Cycles)), 200);
        cpu.Cycles = 30;
        cpu.Tick();
        cpu.Events.SetFrozen(1 << (int)ClockDomain.Timer0);
        cpu.Events.Add(() => ran.Add(("late", cpu.Cycles)), 10, ClockDomain.Timer0); // scheduled while frozen
        cpu.Cycles = 500;
        cpu.Tick();
        Assert.Equal([("system", 500L)], ran);
        long resumedFor = 0;
        cpu.Events.Resumed += (domain, cycles) => resumedFor = ClockDomain.Timer0 == domain ? cycles : -1;
        cpu.Events.SetFrozen(0);
        Assert.Equal(470, resumedFor);
        cpu.Cycles = 509;
        cpu.Tick();
        Assert.Single(ran);
        cpu.Cycles = 510;
        cpu.Tick();
        Assert.Equal(("late", 510L), ran[1]);
        cpu.Cycles = 569;
        cpu.Tick();
        Assert.Equal(2, ran.Count);
        cpu.Cycles = 570; // 70 cycles were left when the domain froze
        cpu.Tick();
        Assert.Equal(("timer", 570L), ran[2]);
    }

    [Fact(DisplayName = "Clock domains: ClearClockEvent removes an event that waits in a frozen domain")]
    public void ClearParkedEvent()
    {
        var cpu = new AvrCpu(new ushort[1024], new AvrDataSpace());
        int runs = 0;
        var callback = cpu.Events.Add(() => ++runs, 10, ClockDomain.Spi);
        cpu.Events.SetFrozen(1 << (int)ClockDomain.Spi);
        Assert.True(cpu.Events.Remove(callback));
        cpu.Events.SetFrozen(0);
        cpu.Cycles = 100;
        cpu.Tick();
        Assert.Equal(0, runs);
    }

    [Fact(DisplayName = "BODS: BODSE clears itself 4 cycles after it is set")]
    public void BodseClears()
    {
        var uno = new ArduinoUno();
        var cpu = uno.Cpu;
        cpu.WriteData(MCUCR, BODS | BODSE);
        cpu.Cycles += 3;
        cpu.Tick();
        Assert.Equal(BODSE, cpu.Data[MCUCR] & BODSE);
        cpu.Cycles += 1;
        cpu.Tick();
        Assert.Equal(0, cpu.Data[MCUCR] & BODSE);
    }

    [Fact(DisplayName = "BODS: the BOD stays on in idle")]
    public void BodsNotInIdle()
    {
        var uno = Load(SleepProgramWith(0, "", """
              ldi r18, 0x60
              ldi r19, 0x40
              out 0x35, r18       ; MCUCR: BODS | BODSE
              out 0x35, r19       ; MCUCR: BODS
        """, []));
        uno.Cpu.WriteData(TCCR0B, 0); // nothing wakes the CPU
        uno.RunCycles(100);
        Assert.True(uno.Cpu.Sleeping);
        Assert.False(uno.PowerManagement.BodDisabledInSleep);
    }

    [Fact(DisplayName = "Sleep: entering idle with the ADC ready starts a conversion")]
    public void IdleStartsAdcConversion()
    {
        var uno = Load(SleepProgram(0, """
              ldi r16, 0
              out 0x25, r16       ; TCCR0B: Timer0 stopped
              ldi r16, 0x8A
              sts 0x7A, r16       ; ADCSRA: ADEN, ADIE, prescaler 4
        """, (AdcVector, "nop")));
        uno.RunCycles(400);
        // Each SLEEP starts a conversion, whose interrupt wakes the CPU, which sleeps again.
        Assert.InRange(uno.Cpu.Data[20], 2, 5);
        Assert.Equal(uno.Cpu.Data[20], uno.Cpu.Data[22]);
        Assert.Equal(AdcVector, uno.Cpu.Data[21]);
    }

    [Fact(DisplayName = "PRR: with PRSPI set, the SPI slave ignores the master's clock")]
    public void PrrStopsSpiSlave()
    {
        var uno = new ArduinoUno();
        IBoard board = uno;
        uno.Cpu.WriteData(0x4C, 0x40); // SPCR: SPE, slave
        uno.Cpu.WriteData(PRR, 0x04); // PRSPI
        var master = new SpiMaster(board, board.Pin("D13"), board.Pin("D11"), board.Pin("D12"), board.Pin("D10"),
            clockHz: 250_000);
        master.Transfer([0xA5]);
        uno.RunMilliseconds(0.1);
        uno.Cpu.WriteData(PRR, 0);
        Assert.Equal(0, uno.Cpu.Data[0x4D] & 0x80); // no SPIF
        Assert.Equal(0, uno.Cpu.Data[0x4E]);
    }

    [Fact(DisplayName = "PRR: with PRTIM0 set, edges on T0 are not counted")]
    public void PrrStopsExternalClock()
    {
        var uno = new ArduinoUno();
        IBoard board = uno;
        var t0 = board.Pin("D4");
        t0.Apply(false);
        uno.Cpu.WriteData(TCCR0B, 0x07); // external clock on T0, rising edge
        uno.RunCycles(2); // the timer takes the new clock select at its next clock event
        // Each level lasts a few cycles, for T0's synchronizer to sample it.
        t0.Apply(true);
        uno.RunCycles(4);
        t0.Apply(false);
        uno.RunCycles(4);
        Assert.Equal(1, uno.Cpu.ReadData(TCNT0));
        uno.Cpu.WriteData(PRR, 0x20); // PRTIM0
        t0.Apply(true);
        uno.RunCycles(4);
        t0.Apply(false);
        uno.RunCycles(4);
        uno.Cpu.WriteData(PRR, 0);
        uno.RunCycles(4);
        Assert.Equal(1, uno.Cpu.ReadData(TCNT0));
    }

    [Fact(DisplayName = "PRR: with PRTIM1 set, an ICP1 edge is not captured until the clock runs again")]
    public void PrrDelaysInputCapture()
    {
        var uno = new ArduinoUno();
        IBoard board = uno;
        var icp1 = board.Pin("D8");
        icp1.Apply(false);
        uno.Cpu.WriteData(0x81, 0x41); // TCCR1B: ICES1, no prescaling
        uno.Cpu.WriteData(PRR, 0x08); // PRTIM1
        icp1.Apply(true);
        Assert.Equal(0, uno.Cpu.Data[0x36] & 0x20);
        uno.Cpu.WriteData(PRR, 0);
        uno.RunCycles(4); // ICP1's synchronizer samples the new level when its clock runs again
        Assert.Equal(0x20, uno.Cpu.Data[0x36] & 0x20); // the edge detector sees the new level
    }

    [Fact(DisplayName = "Sleep: in power-down the analog comparator sets no flag; after waking, the changed output does")]
    public void ComparatorInPowerDown()
    {
        var uno = Load(SleepProgram(2, """
              ldi r16, 0x01
              sts 0x68, r16       ; PCICR: PCIE0
              sts 0x6B, r16       ; PCMSK0: PCINT0 (D8)
        """, (Pcint0Vector, "nop")));
        IBoard board = uno;
        board.Pin("D8").Apply(false);
        uno.SetAnalogVoltage("D7", 2.0);
        uno.RunCycles(100);
        uno.Cpu.WriteData(0x50, 0x10); // ACSR: clear ACI
        Assert.True(uno.Cpu.Sleeping);
        uno.SetAnalogVoltage("D6", 3.0);
        Assert.Equal(0, uno.Cpu.Data[0x50] & 0x30); // no ACO, no ACI
        board.Pin("D8").Apply(true); // wakes the CPU
        uno.RunCycles(20_000);
        Assert.Equal(1, uno.Cpu.Data[20]);
        Assert.Equal(0x30, uno.Cpu.Data[0x50] & 0x30);
    }
}
