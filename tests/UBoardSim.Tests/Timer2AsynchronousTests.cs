// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Core.Assembler;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// Timer/Counter2 counting asynchronously from a 32.768 kHz watch crystal on TOSC1, as on a board built for it (an Uno
/// carries its 16 MHz crystal on those pins, so the tests set <see cref="AvrTimer.AsynchronousClockHz"/>). Reference:
/// ATmega328P datasheet sections "Asynchronous Operation of Timer/Counter2", the ASSR register description, and "Sleep
/// Modes" (the active clock domains of each mode).
/// </summary>
public class Timer2AsynchronousTests
{
    private const int ASSR = 0xB6, TCCR2B = 0xB1, TCNT2 = 0xB2, OCR2A = 0xB3;
    private const byte AS2 = 0x20, TCN2UB = 0x10, OCR2AUB = 0x08;
    private const double CrystalHz = 32768;

    /// <summary>
    /// A program that counts asynchronously with prescaler 128 (an overflow each second), counts the overflows in r20,
    /// and sleeps in <paramref name="sleepMode"/>, or loops when it is null.
    /// </summary>
    private static ArduinoUno OverflowProgram(int? sleepMode, double crystalHz = CrystalHz, string setup = "")
    {
        var uno = new ArduinoUno();
        uno.Timer2.AsynchronousClockHz = crystalHz;
        var result = AvrAssembler.Assemble($"""
              rjmp start
              .org 0x24           ; TIMER2 OVF
              rjmp overflow
              .org 0x68
        start:
              clr r20
              {setup}
              ldi r16, {AS2}
              sts {ASSR}, r16
              ldi r16, 0x05       ; CS22:0 = 101: clkT2S / 128
              sts {TCCR2B}, r16
        wait_update:
              lds r16, {ASSR}
              andi r16, 0x1F
              brne wait_update
              ldi r16, 0x01
              sts 0x70, r16       ; TIMSK2: TOIE2
              {(null == sleepMode ? "" : $"ldi r16, {(sleepMode << 1) | 1}\n      out 0x33, r16")}
              sei
        main_loop:
              {(null == sleepMode ? "" : "sleep")}
              rjmp main_loop
        overflow:
              inc r20
              reti
        """);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        uno.LoadProgram(result.ToBinary());
        return uno;
    }

    [Fact(DisplayName = "Timer2 asynchronous: a 32.768 kHz crystal with prescaler 128 overflows once a second")]
    public void OverflowsEachSecond()
    {
        var uno = OverflowProgram(null);
        uno.RunMilliseconds(3050);
        Assert.Equal(3, uno.Cpu.Data[20]);
    }

    [Fact(DisplayName = "Timer2 asynchronous: it keeps counting in power-save, and its overflow wakes the CPU")]
    public void CountsInPowerSave()
    {
        var uno = OverflowProgram(AvrPowerManagement.PowerSave);
        uno.RunMilliseconds(3050);
        Assert.Equal(3, uno.Cpu.Data[20]);
        Assert.True(uno.Cpu.Sleeping);
    }

    [Fact(DisplayName = "Timer2 asynchronous: it keeps counting in extended standby and ADC noise reduction")]
    public void CountsInExtendedStandbyAndAdcNoiseReduction()
    {
        var standby = OverflowProgram(AvrPowerManagement.ExtendedStandby);
        standby.RunMilliseconds(2050);
        Assert.Equal(2, standby.Cpu.Data[20]);
        var adcNoiseReduction = OverflowProgram(AvrPowerManagement.AdcNoiseReduction);
        adcNoiseReduction.RunMilliseconds(2050);
        Assert.Equal(2, adcNoiseReduction.Cpu.Data[20]);
    }

    [Fact(DisplayName = "Timer2 asynchronous: it stops in power-down and standby")]
    public void StopsInPowerDownAndStandby()
    {
        var powerDown = OverflowProgram(AvrPowerManagement.PowerDown);
        powerDown.RunMilliseconds(2050);
        Assert.Equal(0, powerDown.Cpu.Data[20]);
        var standby = OverflowProgram(AvrPowerManagement.Standby);
        standby.RunMilliseconds(2050);
        Assert.Equal(0, standby.Cpu.Data[20]);
    }

    [Fact(DisplayName = "Timer2 synchronous: it stops in power-save, where only the asynchronous clock runs")]
    public void SynchronousStopsInPowerSave()
    {
        var uno = new ArduinoUno();
        var result = AvrAssembler.Assemble("""
              rjmp start
              .org 0x24
              rjmp overflow
              .org 0x68
        start:
              clr r20
              ldi r16, 0x07       ; CS22:0 = 111: clkI/O / 1024
              sts 0xB1, r16
              ldi r16, 0x01
              sts 0x70, r16       ; TIMSK2: TOIE2
              ldi r16, 0x07       ; SMCR: power-save, SE
              out 0x33, r16
              sei
        main_loop:
              sleep
              rjmp main_loop
        overflow:
              inc r20
              reti
        """);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        uno.LoadProgram(result.ToBinary());
        uno.RunMilliseconds(100); // an overflow would come each 16.384 ms
        Assert.Equal(0, uno.Cpu.Data[20]);
    }

    [Fact(DisplayName = "Timer2 asynchronous: a write sets its update busy flag until two rising edges of TOSC1 latch it")]
    public void UpdateBusyFlags()
    {
        var uno = new ArduinoUno();
        uno.Timer2.AsynchronousClockHz = CrystalHz;
        var cpu = uno.Cpu;
        cpu.WriteData(ASSR, AS2);
        Assert.Equal(AS2, cpu.Data[ASSR]);
        cpu.WriteData(OCR2A, 100);
        cpu.WriteData(TCNT2, 7);
        Assert.Equal(AS2 | OCR2AUB | TCN2UB, cpu.Data[ASSR]);
        Assert.Equal(0, cpu.Data[OCR2A]); // the previous value until the update
        // Written at cycle 0, on an edge: the next two rising edges come at 488.28 and 976.56 cycles.
        uno.RunCycles(900);
        Assert.Equal(AS2 | OCR2AUB | TCN2UB, cpu.Data[ASSR]);
        uno.RunCycles(80);
        Assert.Equal(AS2, cpu.Data[ASSR]);
        Assert.Equal(100, cpu.Data[OCR2A]);
        Assert.Equal(7, cpu.ReadData(TCNT2)); // stopped: no clock select
        cpu.WriteData(ASSR, 0xFF); // the busy flags are read only; EXCLK and AS2 are written
        Assert.Equal(0x60, cpu.Data[ASSR]);
    }

    [Fact(DisplayName = "Timer2 asynchronous: with nothing on TOSC1 (an Uno or a Mega) the timer does not count")]
    public void NoClockOnTosc1()
    {
        var uno = OverflowProgram(null, 0, "");
        uno.RunMilliseconds(100); // the busy flags never clear: the program waits, and the timer has no clock
        Assert.Equal(0, uno.Cpu.Data[20]);
        Assert.Equal(0, uno.Cpu.ReadData(TCNT2));
    }

    [Fact(DisplayName = "Timer2 asynchronous: the crystal keeps real time when CLKPR divides the CPU clock")]
    public void IndependentOfClockPrescaler()
    {
        // CLKPR = 1: the CPU runs at 8 MHz, so a second is 8,000,000 cycles; the overflows still come each second.
        var uno = OverflowProgram(null, CrystalHz, """
              ldi r16, 0x80
              sts 0x61, r16       ; CLKPR: CLKPCE
              ldi r16, 0x01
              sts 0x61, r16       ; CLKPS = 1: divide by 2
        """);
        uno.RunCycles(3 * 8_000_000 + 400_000);
        Assert.Equal(3, uno.Cpu.Data[20]);
        Assert.InRange(uno.TimeSeconds, 3.0, 3.1);
    }

    [Fact(DisplayName = "Timer2 asynchronous: a CLKPR change while it counts does not change its rate")]
    public void ClockPrescalerChangeWhileCounting()
    {
        var uno = OverflowProgram(null);
        uno.RunMilliseconds(1500);
        Assert.Equal(1, uno.Cpu.Data[20]);
        uno.Cpu.WriteData(0x61, 0x80); // CLKPR: CLKPCE
        uno.Cpu.WriteData(0x61, 0x01); // divide by 2: 8 MHz
        uno.RunCycles(8_000_000 + 400_000); // 1.05 s more
        Assert.Equal(2, uno.Cpu.Data[20]);
        uno.RunCycles(4_000_000); // 0.5 s more: the third overflow at 3 s
        Assert.Equal(3, uno.Cpu.Data[20]);
    }

    [Fact(DisplayName = "Timer2 asynchronous: after a wake-up from power-save, TCNT2 reads its value from before the sleep until the next TOSC1 edge")]
    public void CountAfterWakeUp()
    {
        var uno = new ArduinoUno();
        uno.Timer2.AsynchronousClockHz = CrystalHz;
        var result = AvrAssembler.Assemble($"""
              rjmp start
              .org 0x1C           ; TIMER2 COMPA (vector 7)
              rjmp compare
              .org 0x68
        start:
              ldi r16, {AS2}
              sts {ASSR}, r16
              ldi r16, 50
              sts {OCR2A}, r16
              ldi r16, 0x01       ; CS22:0 = 001: clkT2S, no prescaling
              sts {TCCR2B}, r16
        wait_update:
              lds r16, {ASSR}
              andi r16, 0x1F
              brne wait_update
              ldi r16, 0x02
              sts 0x70, r16       ; TIMSK2: OCIE2A
              ldi r16, 0x07       ; SMCR: power-save, SE
              out 0x33, r16
              sei
              lds r20, {TCNT2}    ; the count as the CPU goes to sleep
              sleep
        done:
              rjmp done
        compare:
              lds r21, {TCNT2}    ; read at once after the wake-up
              ldi r17, 0
        delay:
              dec r17
              brne delay          ; 767 cycles: past the next TOSC1 edge (every 488.28 cycles)
              lds r22, {TCNT2}
              reti
        """);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        uno.LoadProgram(result.ToBinary());
        uno.RunMilliseconds(5); // one compare match: the next comes 256 edges (7.8 ms) later
        byte beforeSleep = uno.Cpu.Data[20];
        Assert.True(50 > beforeSleep);
        Assert.Equal(beforeSleep, uno.Cpu.Data[21]);
        // The compare match at 50 woke the CPU; the oscillator start-up (16K CK) let about 33 more edges pass.
        Assert.InRange(uno.Cpu.Data[22], 80, 90);
    }

    [Fact(DisplayName = "Timer2 asynchronous: with AS2 set, TOSC1 (PB6) and TOSC2 (PB7) are disconnected from port B")]
    public void OscillatorPins()
    {
        // The internal RC oscillator (low fuse 0xE2) leaves PB6 and PB7 to port B and to TOSC1 and TOSC2.
        var chip = new Atmega328pChip(fuses: new AvrFuses { Low = 0xE2 });
        var portB = chip.Port('B');
        chip.Cpu.WriteData(0x24, 0xC0); // DDRB: PB6 and PB7 outputs
        chip.Cpu.WriteData(0x25, 0xC0);
        Assert.Equal(0xC0, chip.Cpu.Data[0x23] & 0xC0);
        chip.Cpu.WriteData(ASSR, AS2);
        Assert.Equal(0, chip.Cpu.Data[0x23] & 0xC0);
        Assert.Equal(PinState.Input, portB.GetPinState(6));
        portB.SetPin(6, true); // the crystal's signal is not a digital input
        Assert.Equal(0, chip.Cpu.Data[0x23] & 0xC0);
        chip.Cpu.WriteData(ASSR, 0);
        Assert.Equal(PinState.High, portB.GetPinState(6));

        // With the Uno's crystal on XTAL1 and XTAL2, PB6 and PB7 are never port pins.
        var uno = new ArduinoUno();
        uno.Cpu.WriteData(0x24, 0xC0);
        uno.Cpu.WriteData(0x25, 0xC0);
        Assert.Equal(0, uno.Cpu.Data[0x23] & 0xC0);
        uno.Cpu.WriteData(ASSR, 0);
        Assert.Equal(PinState.Input, uno.PortB.GetPinState(6));
    }
}

