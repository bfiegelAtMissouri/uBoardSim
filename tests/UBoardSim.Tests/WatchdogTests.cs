// SPDX-License-Identifier: MIT
// Ported from avr8js, src/peripherals/watchdog.spec.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Core.Boards;
using UBoardSim.Avr;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Tests;

public class WatchdogTests
{
    private const int R20 = 20;

    private const int MCUSR = 0x54;
    private const byte WDRF = 1 << 3;

    private const int WDTCSR = 0x60;
    private const byte WDP0 = 1 << 0;
    private const byte WDP1 = 1 << 1;
    private const byte WDP2 = 1 << 2;
    private const byte WDE = 1 << 3;
    private const byte WDCE = 1 << 4;
    private const byte WDP3 = 1 << 5;
    private const byte WDIE = 1 << 6;
    private const byte WDIF = 1 << 7;

    private const int IntWdt = 0xC;

    private static (AvrCpu Cpu, AvrWatchdog Watchdog) Create(ushort[]? program = null)
    {
        var cpu = new AvrCpu(program ?? new ushort[1024], new AvrDataSpace());
        var clock = new AvrClock(cpu, 16_000_000);
        return (cpu, new AvrWatchdog(cpu, AvrWatchdogConfigs.Watchdog, clock));
    }

    [Fact(DisplayName = "Watchdog: should correctly calculate the prescaler from WDTCSR")]
    public void Prescaler()
    {
        var (cpu, watchdog) = Create();
        cpu.WriteData(WDTCSR, WDCE | WDE);
        cpu.WriteData(WDTCSR, 0);
        Assert.Equal(2048, watchdog.Prescaler);
        cpu.WriteData(WDTCSR, WDP2 | WDP1 | WDP0);
        Assert.Equal(256 * 1024, watchdog.Prescaler);
        cpu.WriteData(WDTCSR, WDP3 | WDP0);
        Assert.Equal(1024 * 1024, watchdog.Prescaler);
    }

    [Fact(DisplayName = "Watchdog: should not change the prescaler unless WDCE is set")]
    public void PrescalerProtected()
    {
        var (cpu, watchdog) = Create();
        cpu.WriteData(WDTCSR, 0);
        Assert.Equal(2048, watchdog.Prescaler);
        cpu.WriteData(WDTCSR, WDP2 | WDP1 | WDP0);
        Assert.Equal(2048, watchdog.Prescaler);

        cpu.WriteData(WDTCSR, WDCE | WDE);
        cpu.Cycles += 5; // WDCE should expire after 4 cycles
        cpu.WriteData(WDTCSR, WDP2 | WDP1 | WDP0);
        Assert.Equal(2048, watchdog.Prescaler);
    }

    [Fact(DisplayName = "Watchdog: should reset the CPU when the timer expires")]
    public void ResetOnTimeout()
    {
        var (program, _, _, _) = TestUtilities.AsmProgram($"""
            ; register addresses
            _REPLACE WDTCSR, {WDTCSR}

            ; Setup watchdog
            ldi r16, {WDE | WDCE}
            sts WDTCSR, r16
            ldi r16, {WDE}
            sts WDTCSR, r16

            nop

            break
            """);
        var (cpu, watchdog) = Create(program);
        var runner = new TestProgramRunner(cpu);

        // Setup: enable watchdog timer
        runner.RunInstructions(4);
        Assert.True(watchdog.Enabled);

        // Now we skip 8ms. Watchdog shouldn't fire, yet
        cpu.Cycles += 16000 * 8;
        runner.RunInstructions(1);

        // Now we skip an extra 8ms. Watchdog should fire and reset!
        cpu.Cycles += 16000 * 8;
        cpu.Tick();
        Assert.Equal(0, cpu.PC);
        Assert.Equal(WDRF, cpu.ReadData(MCUSR));
    }

    [Fact(DisplayName = "Watchdog: should extend the watchdog timeout when executing a WDR instruction")]
    public void WdrExtendsTimeout()
    {
        var (program, _, _, _) = TestUtilities.AsmProgram($"""
            ; register addresses
            _REPLACE WDTCSR, {WDTCSR}

            ; Setup watchdog
            ldi r16, {WDE | WDCE}
            sts WDTCSR, r16
            ldi r16, {WDE}
            sts WDTCSR, r16

            wdr
            nop

            break
            """);
        var (cpu, watchdog) = Create(program);
        var runner = new TestProgramRunner(cpu);

        // Setup: enable watchdog timer
        runner.RunInstructions(4);
        Assert.True(watchdog.Enabled);

        // Now we skip 8ms. Watchdog shouldn't fire, yet
        cpu.Cycles += 16000 * 8;
        runner.RunInstructions(1);
        Assert.NotEqual(0, cpu.PC);

        // Now we skip an extra 8ms. We extended the timeout with WDR, so watchdog won't fire yet
        cpu.Cycles += 16000 * 8;
        runner.RunInstructions(1);
        Assert.NotEqual(0, cpu.PC);

        // Finally, another 8ms bring us to 16ms since last WDR, and watchdog should fire
        cpu.Cycles += 16000 * 8;
        cpu.Tick();
        Assert.Equal(0, cpu.PC);
    }

    [Fact(DisplayName = "Watchdog: should fire an interrupt when the watchdog expires and WDIE is set")]
    public void InterruptOnTimeout()
    {
        var (program, _, _, _) = TestUtilities.AsmProgram($"""
            ; register addresses
            _REPLACE WDTCSR, {WDTCSR}

            ; Setup watchdog
            ldi r16, {WDE | WDCE}
            sts WDTCSR, r16
            ldi r16, {WDE | WDIE}
            sts WDTCSR, r16

            nop
            sei

            break
            """);
        var (cpu, watchdog) = Create(program);
        var runner = new TestProgramRunner(cpu);

        // Setup: enable watchdog timer
        runner.RunInstructions(4);
        Assert.True(watchdog.Enabled);

        // Now we skip 8ms. Watchdog shouldn't fire, yet
        cpu.Cycles += 16000 * 8;
        runner.RunInstructions(1);

        // Now we skip an extra 8ms. Watchdog should fire and jump to the interrupt handler. SEI enables
        // interrupts; by the datasheet the instruction after SEI runs first, so this takes 2 instructions where
        // avr8js takes 1. The instruction after SEI is BREAK, which the runner skips over (its handler does nothing).
        cpu.Cycles += 16000 * 8;
        new TestProgramRunner(cpu, _ => { }).RunInstructions(2);

        Assert.Equal(IntWdt, cpu.PC);
        // The watchdog timer should also clean the WDIE bit, so next timeout will reset the MCU.
        Assert.Equal(0, cpu.ReadData(WDTCSR) & WDIE);
    }

    [Fact(DisplayName = "Watchdog: should not reset the CPU if the watchdog has been disabled")]
    public void DisabledDoesNotReset()
    {
        var (program, _, _, _) = TestUtilities.AsmProgram($"""
            ; register addresses
            _REPLACE WDTCSR, {WDTCSR}

            ; Setup watchdog
            ldi r16, {WDE | WDCE}
            sts WDTCSR, r16
            ldi r16, {WDE}
            sts WDTCSR, r16

            ; disable watchdog
            ldi r16, {WDE | WDCE}
            sts WDTCSR, r16
            ldi r16, 0
            sts WDTCSR, r16

            ldi r20, 55

            break
            """);
        var (cpu, watchdog) = Create(program);
        var runner = new TestProgramRunner(cpu);

        // Setup: enable watchdog timer
        runner.RunInstructions(4);
        Assert.True(watchdog.Enabled);

        // Now we skip 8ms. Watchdog shouldn't fire, yet. We disable it.
        cpu.Cycles += 16000 * 8;
        runner.RunInstructions(4);

        // Now we skip an extra 20ms. Watchdog shouldn't reset!
        cpu.Cycles += 16000 * 20;
        runner.RunInstructions(1);
        Assert.NotEqual(0, cpu.PC);
        Assert.Equal(55, cpu.Data[R20]); // assert that `ldi r20, 55` ran
    }

    // Tests of the datasheet behavior where uBoardSim differs from avr8js.

    /// <summary>Calls Tick enough times to run every clock event that is due (Tick runs one per call).</summary>
    private static void RunDueEvents(AvrCpu cpu)
    {
        for (int i = 0; i < 4; ++i)
        {
            cpu.Tick();
        }
    }

    private static void EnableResetMode(AvrCpu cpu, byte wdp = 0)
    {
        cpu.WriteData(WDTCSR, WDCE | WDE);
        cpu.WriteData(WDTCSR, (byte)(WDE | wdp));
    }

    [Fact(DisplayName = "Watchdog (datasheet): WDRF forces WDE on, and after a watchdog reset the watchdog runs at 16 ms")]
    public void WdrfForcesWde()
    {
        var (cpu, watchdog) = Create();
        EnableResetMode(cpu, WDP2 | WDP1 | WDP0); // 2 s
        cpu.Cycles += 16_000_000 * 3;
        RunDueEvents(cpu);
        Assert.Equal(WDRF, cpu.Data[MCUSR]);
        Assert.Equal(WDE, cpu.Data[WDTCSR]);
        Assert.Equal(2048, watchdog.Prescaler);

        // The timed sequence cannot clear WDE while WDRF is set.
        cpu.WriteData(WDTCSR, WDCE | WDE);
        cpu.WriteData(WDTCSR, 0);
        Assert.Equal(WDE, cpu.Data[WDTCSR] & WDE);

        // After clearing WDRF, it can.
        cpu.WriteData(MCUSR, 0);
        cpu.WriteData(WDTCSR, WDCE | WDE);
        cpu.WriteData(WDTCSR, 0);
        Assert.False(watchdog.Enabled);
    }

    [Fact(DisplayName = "Watchdog (datasheet): the watchdog resets again 16 ms after a watchdog reset unless the program turns it off")]
    public void ResetLoop()
    {
        var cpu = new AvrCpu(new ushort[1024], new AvrDataSpace());
        int resets = 0;
        var clock = new AvrClock(cpu, 16_000_000);
        var watchdog = new AvrWatchdog(cpu, AvrWatchdogConfigs.Watchdog, clock);
        watchdog.OnSystemReset = () =>
        {
            ++resets;
            cpu.Reset();
        };
        EnableResetMode(cpu);
        for (int i = 0; i < 3; ++i)
        {
            cpu.Cycles += 256_000; // 16 ms
            RunDueEvents(cpu);
        }
        Assert.Equal(3, resets);
    }

    [Fact(DisplayName = "Watchdog (datasheet): WDIF is cleared by writing 1 and kept by writing 0")]
    public void WdifWriteOneToClear()
    {
        var (cpu, _) = Create();
        cpu.WriteData(WDTCSR, WDIE);
        cpu.Cycles += 256_000;
        cpu.Tick();
        Assert.Equal(WDIF, cpu.Data[WDTCSR] & WDIF);
        cpu.WriteData(WDTCSR, WDIE);
        Assert.Equal(WDIF, cpu.Data[WDTCSR] & WDIF);
        cpu.WriteData(WDTCSR, WDIF | WDIE);
        Assert.Equal(0, cpu.Data[WDTCSR] & WDIF);
    }

    [Fact(DisplayName = "Watchdog (datasheet): MCUSR flags are cleared by writing 0, and writing 1 does not set them")]
    public void McusrWriteZeroToClear()
    {
        var (cpu, _) = Create();
        cpu.WriteData(MCUSR, WDRF);
        Assert.Equal(0, cpu.Data[MCUSR]);
        cpu.Data[MCUSR] = WDRF | 1;
        cpu.WriteData(MCUSR, 0xFF & ~WDRF);
        Assert.Equal(1, cpu.Data[MCUSR]);
    }

    [Fact(DisplayName = "Watchdog (datasheet): with WDTON programmed, the watchdog runs in system reset mode from reset, WDE stays 1 and WDIE 0, and it resets the chip")]
    public void WatchdogAlwaysOn()
    {
        var uno = new ArduinoUno(fuses: new AvrFuses { High = 0xCF }); // WDTON programmed
        Assert.Equal(WDE, uno.Cpu.Data[WDTCSR]);
        uno.Cpu.WriteData(WDTCSR, WDIE); // no timed sequence: WDP keeps its value, and WDE and WDIE are locked
        Assert.Equal(WDE, uno.Cpu.Data[WDTCSR]);
        uno.Cpu.WriteData(WDTCSR, WDCE | WDE);
        uno.Cpu.WriteData(WDTCSR, WDIE | WDP0); // within the timed sequence: WDP changes, WDE stays, WDIE does not
        Assert.Equal(WDE | WDP0, uno.Cpu.Data[WDTCSR]);
        uno.RunMilliseconds(40); // 32 ms timeout
        Assert.Equal(WDRF, uno.Cpu.Data[MCUSR] & WDRF);
    }

    [Fact(DisplayName = "Watchdog: in interrupt and system reset mode, running the interrupt clears WDIF and WDIE, and a time-out whose interrupt has not run is followed by a reset")]
    public void InterruptAndResetMode()
    {
        foreach (bool interruptsOn in new[] { true, false })
        {
            var (cpu, watchdog) = Create();
            int resets = 0;
            watchdog.OnSystemReset = () => ++resets;
            cpu.WriteData(WDTCSR, WDCE | WDE);
            cpu.WriteData(WDTCSR, WDE | WDIE);
            cpu.Data[AvrCpu.StatusRegisterAddress] = interruptsOn ? (byte)0x80 : (byte)0;
            void TimeOut()
            {
                cpu.Cycles += 2 * 16_000_000 / 128_000 * 2048;
                cpu.Tick();
            }
            TimeOut();
            Assert.Equal(0, resets);
            const int WDIF = 0x80;
            Assert.Equal(interruptsOn ? 0 : WDIF | WDIE, cpu.Data[WDTCSR] & (WDIF | WDIE));
            TimeOut();
            Assert.Equal(1, resets);
        }
    }
}
