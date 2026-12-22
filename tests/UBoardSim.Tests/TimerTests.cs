// SPDX-License-Identifier: MIT
// Ported from avr8js, src/peripherals/timer.spec.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Tests;

public class TimerTests
{
    private const int R1 = 1;
    private const int R17 = 17;
    private const int R18 = 18;
    private const int R19 = 19;
    private const int R20 = 20;
    private const int R21 = 21;
    private const int R22 = 22;
    private const int SREG = 95;
    private const int TIFR0 = 0x35;
    private const int TCCR0A = 0x44;
    private const int TCCR0B = 0x45;
    private const int TCNT0 = 0x46;
    private const int OCR0A = 0x47;
    private const int OCR0B = 0x48;
    private const int TIMSK0 = 0x6e;
    private const int TIMSK1 = 0x6f;
    private const int TIFR1 = 0x36;
    private const int TCCR1A = 0x80;
    private const int TCCR1B = 0x81;
    private const int TCCR1C = 0x82;
    private const int TCNT1 = 0x84;
    private const int TCNT1H = 0x85;
    private const int ICR1 = 0x86;
    private const int ICR1H = 0x87;
    private const int OCR1A = 0x88;
    private const int OCR1AH = 0x89;
    private const int OCR1B = 0x8a;
    private const int OCR1C = 0x8c;
    private const int OCR1CH = 0x8d;
    private const int TCCR2B = 0xb1;
    private const int TCNT2 = 0xb2;
    private const int TOV0 = 1;
    private const int TOV1 = 1;
    private const int OCIE0A = 2;
    private const int OCIE0B = 4;
    private const int TOIE0 = 1;
    private const int OCF0A = 2;
    private const int OCF0B = 4;
    private const int OCF1A = 1 << 1;
    private const int OCF1B = 1 << 2;
    private const int OCF1C = 1 << 3;
    private const int WGM00 = 1;
    private const int WGM10 = 1;
    private const int WGM01 = 2;
    private const int WGM11 = 2;
    private const int WGM12 = 8;
    private const int WGM13 = 16;
    private const int CS00 = 1;
    private const int CS01 = 2;
    private const int CS02 = 4;
    private const int CS10 = 1;
    private const int CS21 = 2;
    private const int CS22 = 4;
    private const int COM0B1 = 1 << 5;
    private const int COM1C0 = 1 << 2;
    private const int FOC0B = 1 << 6;
    private const int FOC1C = 1 << 5;
    private const int T0 = 4; // PD4 on ATmega328p

    private const string NopOpCode = "0000";

    /// <summary>Records each timer override of a port's pins as (pin, mode), like a vitest spy on timerOverridePin.</summary>
    private sealed class OverrideRecorder
    {
        public readonly List<(int Pin, PinOverrideMode Mode)> Calls = [];

        public OverrideRecorder(AvrIoPort port) => port.TimerOverridden += (pin, mode) => Calls.Add((pin, mode));
    }

    [Fact(DisplayName = "timer: should update timer every tick when prescaler is 1")]
    public void ShouldUpdateTimerEveryTickWhenPrescalerIs1()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);
        cpu.WriteData(TCCR0B, CS00); // Set prescaler to 1
        cpu.Cycles = 1;
        cpu.Tick();
        cpu.Cycles = 2;
        cpu.Tick();
        var tcnt = cpu.ReadData(TCNT0);
        Assert.Equal(1, tcnt);
    }

    [Fact(DisplayName = "timer: should update timer every 64 ticks when prescaler is 3")]
    public void ShouldUpdateTimerEvery64TicksWhenPrescalerIs3()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);
        cpu.WriteData(TCCR0B, CS01 | CS00); // Set prescaler to 64
        cpu.Cycles = 1;
        cpu.Tick();
        cpu.Cycles = 1 + 64;
        cpu.Tick();
        var tcnt = cpu.ReadData(TCNT0);
        Assert.Equal(1, tcnt);
    }

    [Fact(DisplayName = "timer: should not update timer if it has been disabled")]
    public void ShouldNotUpdateTimerIfItHasBeenDisabled()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);
        cpu.WriteData(TCCR0B, 0); // No prescaler (timer disabled)
        cpu.Cycles = 1;
        cpu.Tick();
        cpu.Cycles = 100000;
        cpu.Tick();
        var tcnt = cpu.ReadData(TCNT0);
        Assert.Equal(0, tcnt); // TCNT should stay 0
    }

    [Fact(DisplayName = "timer: should set the TOV flag when timer wraps above TOP value")]
    public void ShouldSetTheTovFlagWhenTimerWrapsAboveTopValue()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);
        cpu.WriteData(TCNT0, 0xff);
        cpu.WriteData(TCCR0B, CS00); // Set prescaler to 1

        cpu.Cycles = 1;
        cpu.Tick();
        Assert.Equal(0xff, cpu.ReadData(TCNT0));
        Assert.Equal(0, cpu.Data[TIFR0] & TOV0);

        ++cpu.Cycles;
        cpu.Tick();
        Assert.Equal(0, cpu.ReadData(TCNT0));
        Assert.Equal(TOV0, cpu.Data[TIFR0] & TOV0);
    }

    [Fact(DisplayName = "timer: should set the TOV if timer overflows past TOP without reaching TOP")]
    public void ShouldSetTheTovIfTimerOverflowsPastTopWithoutReachingTop()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);
        cpu.WriteData(TCNT0, 0xfe);
        cpu.WriteData(TCCR0B, CS00); // Set prescaler to 1
        cpu.Cycles = 1;
        cpu.Tick();
        Assert.Equal(0xfe, cpu.ReadData(TCNT0));
        cpu.Cycles += 4;
        cpu.Tick();
        Assert.Equal(0x2, cpu.ReadData(TCNT0));
        Assert.Equal(TOV0, cpu.Data[TIFR0] & TOV0);
    }

    [Fact(DisplayName = "timer: should clear the TOV flag when writing 1 to the TOV bit, and not trigger the interrupt")]
    public void ShouldClearTheTovFlagWhenWriting1ToTheTovBitAndNotTriggerTheInterrupt()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);
        cpu.WriteData(TCNT0, 0xff);
        cpu.WriteData(TCCR0B, CS00); // Set prescaler to 1
        cpu.Cycles = 1;
        cpu.Tick();
        cpu.Cycles = 2;
        cpu.Tick();
        Assert.Equal(TOV0, cpu.Data[TIFR0] & TOV0);
        cpu.WriteData(TIFR0, TOV0);
        Assert.Equal(0, cpu.Data[TIFR0] & TOV0);
    }

    [Fact(DisplayName = "timer: should set TOV if timer overflows in FAST PWM mode")]
    public void ShouldSetTovIfTimerOverflowsInFastPwmMode()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);
        cpu.WriteData(TCNT0, 0xff);
        cpu.WriteData(TCCR0B, CS00); // Set prescaler to 1
        cpu.Cycles = 1;
        cpu.Tick();
        cpu.WriteData(OCR0A, 0x7f);
        cpu.WriteData(TCCR0A, WGM01 | WGM00); // WGM: Fast PWM
        cpu.Cycles = 2;
        cpu.Tick();
        var tcnt = cpu.ReadData(TCNT0);
        Assert.Equal(0, tcnt);
        Assert.Equal(TOV0, cpu.Data[TIFR0] & TOV0);
    }

    [Fact(DisplayName = "timer: should generate an overflow interrupt if timer overflows and interrupts enabled")]
    public void ShouldGenerateAnOverflowInterruptIfTimerOverflowsAndInterruptsEnabled()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);
        cpu.WriteData(TCNT0, 0xff);
        cpu.WriteData(TCCR0B, CS00); // Set prescaler to 1
        cpu.Cycles = 1;
        cpu.Tick();
        cpu.WriteData(TIMSK0, TOIE0);
        cpu.Data[SREG] = 0x80; // SREG: I-------
        cpu.Cycles = 2;
        cpu.Tick();
        var tcnt = cpu.ReadData(TCNT0);
        Assert.Equal(4, tcnt); // TCNT should be 4 (one tick above + 4 cycles for interrupt; avr8js: 2 cycles)
        Assert.Equal(0, cpu.Data[TIFR0] & TOV0);
        Assert.Equal(0x20, cpu.PC);
        Assert.Equal(6, cpu.Cycles); // avr8js: 4; the interrupt response time is 4 cycles, not 2
    }

    [Fact(DisplayName = "timer: should support overriding TIFR/TOV and TIMSK/TOIE bits (issue #64)")]
    public void ShouldSupportOverridingTifrTovAndTimskToieBitsIssue64()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0 with { TOV = 2, OCFA = 2, OCFB = 8, TOIE = 2, OCIEA = 16, OCIEB = 8 });
        cpu.WriteData(TCNT0, 0xff);
        cpu.WriteData(OCR0A, 0x80); // OCFA shares TOV's bit: keep OCR0A = 0 from matching as TCNT0 leaves 0
        cpu.WriteData(TCCR0B, CS00); // Set prescaler to 1
        cpu.Cycles = 1;
        cpu.Tick();
        cpu.WriteData(TIMSK0, 2);
        cpu.Data[SREG] = 0x80; // SREG: I-------
        cpu.Cycles = 2;
        cpu.Tick();
        var tcnt = cpu.ReadData(TCNT0);
        Assert.Equal(4, tcnt); // TCNT should be 4 (one tick above + 4 cycles for interrupt; avr8js: 2 cycles)
        Assert.Equal(0, cpu.Data[TIFR0] & 2);
        Assert.Equal(0x20, cpu.PC);
        Assert.Equal(6, cpu.Cycles); // avr8js: 4; the interrupt response time is 4 cycles, not 2
    }

    [Fact(DisplayName = "timer: should not generate an overflow interrupt when global interrupts disabled")]
    public void ShouldNotGenerateAnOverflowInterruptWhenGlobalInterruptsDisabled()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);
        cpu.WriteData(TCNT0, 0xff);
        cpu.WriteData(TCCR0B, CS00); // Set prescaler to 1
        cpu.Cycles = 1;
        cpu.Tick();
        cpu.Data[TIMSK0] = TOIE0;
        cpu.Data[SREG] = 0x0; // SREG: --------
        cpu.Cycles = 2;
        cpu.Tick();
        Assert.Equal(TOV0, cpu.Data[TIFR0] & TOV0);
        Assert.Equal(0, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
    }

    [Fact(DisplayName = "timer: should not generate an overflow interrupt when TOIE0 is clear")]
    public void ShouldNotGenerateAnOverflowInterruptWhenToie0IsClear()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);
        cpu.WriteData(TCNT0, 0xff);
        cpu.WriteData(TCCR0B, CS00); // Set prescaler to 1
        cpu.Cycles = 1;
        cpu.Tick();
        cpu.Data[TIMSK0] = 0;
        cpu.Data[SREG] = 0x80; // SREG: I-------
        cpu.Cycles = 2;
        cpu.Tick();
        Assert.Equal(TOV0, cpu.Data[TIFR0] & TOV0);
        Assert.Equal(0, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
    }

    [Fact(DisplayName = "timer: should set OCF0A/B flags when OCRA/B == 0 and the timer equals to OCRA (issue #74)")]
    public void ShouldSetOcf0ABFlagsWhenOcraB0AndTheTimerEqualsToOcraIssue74()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);
        cpu.WriteData(TCNT0, 0xff);
        cpu.WriteData(OCR0A, 0x0);
        cpu.WriteData(OCR0B, 0x0);
        cpu.WriteData(TCCR0A, 0x0); // WGM: Normal
        cpu.WriteData(TCCR0B, CS00); // Set prescaler to 1
        cpu.Cycles = 1;
        cpu.Tick();
        cpu.Cycles = 2;
        cpu.Tick();
        Assert.Equal(0, cpu.ReadData(TCNT0));
        Assert.Equal(0, cpu.Data[TIFR0] & (OCF0A | OCF0B)); // the match sets the flag at the next timer clock (datasheet)
        cpu.Cycles = 3;
        cpu.Tick();
        Assert.Equal(1, cpu.ReadData(TCNT0));
        Assert.Equal(OCF0A | OCF0B, cpu.Data[TIFR0] & (OCF0A | OCF0B));
        Assert.Equal(0, cpu.PC);
        Assert.Equal(3, cpu.Cycles);
    }

    [Fact(DisplayName = "timer: should set the OCF1A flag when OCR1A == 120 and the timer overflowed past 120 in WGM mode 15 (issue #94)")]
    public void ShouldSetTheOcf1AFlagWhenOcr1A120AndTheTimerOverflowedPast120InWgmMode15Issue94()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer1);
        cpu.WriteData(TCNT1, 118);
        cpu.WriteData(OCR1A, 120);
        cpu.WriteData(OCR1B, 4); // To avoid getting the OCF1B flag set
        cpu.WriteData(TCCR1A, WGM10 | WGM11); // WGM: Fast PWM
        cpu.WriteData(TCCR1B, WGM12 | WGM13 | CS10); // Set prescaler to 1
        cpu.Cycles = 1;
        cpu.Tick();
        cpu.Cycles = 5;
        cpu.Tick();
        Assert.Equal(1, cpu.ReadData(TCNT1));
        Assert.Equal(OCF1A, cpu.Data[TIFR1] & (OCF1A | OCF1B));
        Assert.Equal(0, cpu.PC);
        Assert.Equal(5, cpu.Cycles);
    }

    [Fact(DisplayName = "timer: should set OCF0A flag when timer equals OCRA")]
    public void ShouldSetOcf0AFlagWhenTimerEqualsOcra()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);
        cpu.WriteData(TCNT0, 0x10);
        cpu.WriteData(OCR0A, 0x11);
        cpu.WriteData(TCCR0A, 0x0); // WGM: Normal
        cpu.WriteData(TCCR0B, CS00); // Set prescaler to 1
        cpu.Cycles = 1;
        cpu.Tick();
        cpu.Cycles = 2;
        cpu.Tick();
        Assert.Equal(0, cpu.Data[TIFR0]); // TCNT0 is 0x11 now; the match (TCNT0 equal to OCR0x) sets the flag at the next timer clock (datasheet)
        cpu.Cycles = 3;
        cpu.Tick();
        Assert.Equal(OCF0A, cpu.Data[TIFR0]);
        Assert.Equal(0, cpu.PC);
        Assert.Equal(3, cpu.Cycles);
    }

    [Fact(DisplayName = "timer: should reset the counter in CTC mode if it equals to OCRA")]
    public void ShouldResetTheCounterInCtcModeIfItEqualsToOcra()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);
        cpu.WriteData(TCNT0, 0x10);
        cpu.WriteData(OCR0A, 0x11);
        cpu.WriteData(TCCR0A, WGM01); // WGM: CTC
        cpu.WriteData(TCCR0B, CS00); // Set prescaler to 1
        cpu.Cycles = 1;
        cpu.Tick();
        cpu.Cycles = 3;
        cpu.Tick();
        var tcnt = cpu.ReadData(TCNT0);
        Assert.Equal(0, tcnt);
        Assert.Equal(0, cpu.PC);
        Assert.Equal(3, cpu.Cycles);
    }

    [Fact(DisplayName = "timer: should not set the TOV bit when TOP < MAX in CTC mode (issue #75)")]
    public void ShouldNotSetTheTovBitWhenTopMaxInCtcModeIssue75()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);
        cpu.WriteData(TCNT0, 0x1e);
        cpu.WriteData(OCR0A, 0x1f);
        cpu.WriteData(TCCR0A, WGM01); // WGM: CTC
        cpu.WriteData(TCCR0B, CS00); // Set prescaler to 1
        cpu.Cycles = 1;
        cpu.Tick();
        ++cpu.Cycles;
        cpu.Tick();
        ++cpu.Cycles;
        cpu.Tick();
        var tcnt = cpu.ReadData(TCNT0);
        Assert.Equal(0, tcnt);
        Assert.Equal(0, cpu.Data[TIFR0] & TOV0); // TOV0 clear
    }

    [Fact(DisplayName = "timer: should set the TOV bit when TOP == MAX in CTC mode (issue #75)")]
    public void ShouldSetTheTovBitWhenTopMaxInCtcModeIssue75()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);
        cpu.WriteData(TCNT0, 0xfe);
        cpu.WriteData(OCR0A, 0xff);
        cpu.WriteData(TCCR0A, WGM01); // WGM: CTC
        cpu.WriteData(TCCR0B, CS00); // Set prescaler to 1
        cpu.Cycles = 1;
        cpu.Tick();

        ++cpu.Cycles;
        cpu.Tick();
        Assert.Equal(0xff, cpu.ReadData(TCNT0));
        Assert.Equal(0, cpu.Data[TIFR0] & TOV0); // TOV clear

        ++cpu.Cycles;
        cpu.Tick();
        Assert.Equal(0, cpu.ReadData(TCNT0));
        Assert.Equal(TOV0, cpu.Data[TIFR0] & TOV0); // TOV set
    }

    [Fact(DisplayName = "timer: should not set the TOV bit twice on overflow (issue #80)")]
    public void ShouldNotSetTheTovBitTwiceOnOverflowIssue80()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);
        cpu.WriteData(TCNT0, 0xfe);
        cpu.WriteData(OCR0A, 0xff);
        cpu.WriteData(TCCR0A, WGM01); // WGM: CTC
        cpu.WriteData(TCCR0B, CS00); // Set prescaler to 1

        cpu.Cycles = 1;
        cpu.Tick();

        ++cpu.Cycles;
        cpu.Tick();
        Assert.Equal(0xff, cpu.ReadData(TCNT0));
        Assert.Equal(0, cpu.Data[TIFR0] & TOV0); // TOV clear

        ++cpu.Cycles;
        cpu.Tick();
        Assert.Equal(0, cpu.ReadData(TCNT0));
        Assert.Equal(TOV0, cpu.Data[TIFR0] & TOV0); // TOV set
    }

    [Fact(DisplayName = "timer: should set OCF0B flag when timer equals OCRB")]
    public void ShouldSetOcf0BFlagWhenTimerEqualsOcrb()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);
        cpu.WriteData(TCNT0, 0x10);
        cpu.WriteData(OCR0B, 0x11);
        cpu.WriteData(TCCR0A, 0x0); // WGM: (Normal)
        cpu.WriteData(TCCR0B, CS00); // Set prescaler to 1
        cpu.Cycles = 1;
        cpu.Tick();
        cpu.Cycles = 2;
        cpu.Tick();
        Assert.Equal(0, cpu.Data[TIFR0]); // TCNT0 is 0x11 now; the match (TCNT0 equal to OCR0x) sets the flag at the next timer clock (datasheet)
        cpu.Cycles = 3;
        cpu.Tick();
        Assert.Equal(OCF0B, cpu.Data[TIFR0]);
        Assert.Equal(0, cpu.PC);
        Assert.Equal(3, cpu.Cycles);
    }

    [Fact(DisplayName = "timer: should generate Timer Compare A interrupt when TCNT0 == TCNTA")]
    public void ShouldGenerateTimerCompareAInterruptWhenTcnt0Tcnta()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);
        cpu.WriteData(TCNT0, 0x20);
        cpu.WriteData(OCR0A, 0x21);
        cpu.WriteData(TCCR0B, CS00); // Set prescaler to 1
        cpu.WriteData(TIMSK0, OCIE0A);
        cpu.WriteData(95, 0x80); // SREG: I-------
        cpu.Cycles = 1;
        cpu.Tick();
        cpu.Cycles = 2;
        cpu.Tick();
        cpu.Cycles = 3; // the match (TCNT0 equal to OCR0x) sets the flag at the next timer clock (datasheet)
        cpu.Tick();
        var tcnt = cpu.ReadData(TCNT0);
        Assert.Equal(0x26, tcnt); // 0x22 at the interrupt + 4 cycles for the interrupt response
        Assert.Equal(0, cpu.Data[TIFR0] & OCF0A);
        Assert.Equal(0x1c, cpu.PC);
        Assert.Equal(7, cpu.Cycles); // avr8js: 4; a timer clock later (the match), and 4 cycles of response, not 2
    }

    [Fact(DisplayName = "timer: should not generate Timer Compare A interrupt when OCIEA is disabled")]
    public void ShouldNotGenerateTimerCompareAInterruptWhenOcieaIsDisabled()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);
        cpu.WriteData(TCNT0, 0x20);
        cpu.WriteData(OCR0A, 0x21);
        cpu.WriteData(TCCR0B, CS00); // Set prescaler to 1
        cpu.WriteData(TIMSK0, 0);
        cpu.WriteData(95, 0x80); // SREG: I-------
        cpu.Cycles = 1;
        cpu.Tick();
        cpu.Cycles = 2;
        cpu.Tick();
        var tcnt = cpu.ReadData(TCNT0);
        Assert.Equal(0x21, tcnt);
        Assert.Equal(0, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
    }

    [Fact(DisplayName = "timer: should generate Timer Compare B interrupt when TCNT0 == TCNTB")]
    public void ShouldGenerateTimerCompareBInterruptWhenTcnt0Tcntb()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);
        cpu.WriteData(TCNT0, 0x20);
        cpu.WriteData(OCR0B, 0x21);
        cpu.WriteData(TCCR0B, CS00); // Set prescaler to 1
        cpu.WriteData(TIMSK0, OCIE0B);
        cpu.WriteData(95, 0x80); // SREG: I-------
        cpu.Cycles = 1;
        cpu.Tick();
        cpu.Cycles = 2;
        cpu.Tick();
        cpu.Cycles = 3; // the match (TCNT0 equal to OCR0x) sets the flag at the next timer clock (datasheet)
        cpu.Tick();
        var tcnt = cpu.ReadData(TCNT0);
        Assert.Equal(0x26, tcnt); // 0x22 at the interrupt + 4 cycles for the interrupt response
        Assert.Equal(0, cpu.Data[TIFR0] & OCF0B);
        Assert.Equal(0x1e, cpu.PC);
        Assert.Equal(7, cpu.Cycles); // avr8js: 4; a timer clock later (the match), and 4 cycles of response, not 2
    }

    [Fact(DisplayName = "timer: should not increment TCNT on the same cycle of TCNT write (issue #36)")]
    public void ShouldNotIncrementTcntOnTheSameCycleOfTcntWriteIssue36()
    {
        // At the end of this short program, R17 should contain 0x31. Verified against
        // a physical ATmega328p.
        var (program, lines, instructionCount, labels) = TestUtilities.AsmProgram("""
            LDI r16, 0x1    ; TCCR0B = 1 << CS00;
            OUT 0x25, r16
            LDI r16, 0x30   ; TCNT0 <- 0x30
            OUT 0x26, r16
            NOP
            IN r17, 0x26    ; r17 <- TCNT
            """);
        var cpu = new AvrCpu(program, new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);
        var runner = new TestProgramRunner(cpu);
        runner.RunInstructions(instructionCount);
        Assert.Equal(0x31, cpu.Data[R17]);
    }

    [Fact(DisplayName = "timer: timer2 should count every 256 ticks when prescaler is 6 (issue #5)")]
    public void Timer2ShouldCountEvery256TicksWhenPrescalerIs6Issue5()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer2);
        cpu.WriteData(TCCR2B, CS22 | CS21); // Set prescaler to 256
        cpu.Cycles = 1;
        cpu.Tick();

        // The prescaler runs freely from cycle 0, so the counts come at its ticks, cycles 256 and 512 (avr8js counts
        // from the clock select write, so its test expects them at cycles 257 and 513).
        cpu.Cycles = 511;
        cpu.Tick();
        Assert.Equal(1, cpu.ReadData(TCNT2));

        cpu.Cycles = 512;
        cpu.Tick();
        Assert.Equal(2, cpu.ReadData(TCNT2));
    }

    [Fact(DisplayName = "timer: should update TCNT as it is being read by a 2-cycle instruction (issue #40)")]
    public void ShouldUpdateTcntAsItIsBeingReadByA2CycleInstructionIssue40()
    {
        var (program, lines, instructionCount, labels) = TestUtilities.AsmProgram("""
            LDI r16, 0x1      ; TCCR0B = 1 << CS00
            OUT 0x25, r16
            LDI r16, 0x0      ; TCNT0 <- 0
            OUT 0x26, r16
            NOP
            LDS r1, 0x46      ; r1 <- TCNT0 (2 cycles)
            """);
        var cpu = new AvrCpu(program, new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);
        var runner = new TestProgramRunner(cpu);
        runner.RunInstructions(instructionCount);
        Assert.Equal(2, cpu.Data[R1]);
    }

    [Fact(DisplayName = "timer: should not start counting before the prescaler is first set (issue #41)")]
    public void ShouldNotStartCountingBeforeThePrescalerIsFirstSetIssue41()
    {
        var (program, lines, instructionCount, labels) = TestUtilities.AsmProgram("""
            NOP
            NOP
            NOP
            NOP
            LDI r16, 0x1    ; TCCR2B = 1 << CS20;
            STS 0xb1, r16   ; Should start counting after this line
            NOP
            LDS r17, 0xb2   ; TCNT should equal 2 at this point
            """);
        var cpu = new AvrCpu(program, new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer2);
        var runner = new TestProgramRunner(cpu);
        runner.RunInstructions(instructionCount);
        Assert.Equal(2, cpu.ReadData(R17));
    }

    [Fact(DisplayName = "timer: should not keep counting for one more instruction when the timer is disabled (issue #72)")]
    public void ShouldNotKeepCountingForOneMoreInstructionWhenTheTimerIsDisabledIssue72()
    {
        var (program, lines, instructionCount, labels) = TestUtilities.AsmProgram("""
            EOR r1, r1      ; r1 = 0;
            LDI r16, 0x1    ; TCCR2B = 1 << CS20;
            STS 0xb1, r16   ; Should start counting after this instruction,
            STS 0xb1, r1    ; and stop counting *after* this one.
            NOP
            LDS r17, 0xb2   ; TCNT2 should equal 2 at this point (not counting the NOP)
            """);
        var cpu = new AvrCpu(program, new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer2);
        var runner = new TestProgramRunner(cpu);
        runner.RunInstructions(instructionCount);
        Assert.Equal(2, cpu.ReadData(R17));
    }

    [Fact(DisplayName = "timer: should clear OC0B pin when writing 1 to FOC0B")]
    public void ShouldClearOc0BPinWhenWriting1ToFoc0B()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);
        cpu.WriteData(TCCR0A, COM0B1);

        // Listen to Port B's internal callback
        var portD = new AvrIoPort(cpu, AvrPortConfigs.PortD);
        var gpioCallback = new OverrideRecorder(portD);

        cpu.WriteData(TCCR0B, FOC0B);

        Assert.Contains((5, PinOverrideMode.Clear), gpioCallback.Calls);
    }

    [Fact(DisplayName = "timer Fast PWM mode: should set OC0A on Compare Match, clear on Bottom (issue #78)")]
    public void ShouldSetOc0AOnCompareMatchClearOnBottomIssue78()
    {
        var (program, lines, instructionCount, labels) = TestUtilities.AsmProgram("""
            LDI r16, 0xfc   ; TCNT0 = 0xfc;
            OUT 0x26, r16
            LDI r16, 0xfe   ; OCR0A = 0xfe;
            OUT 0x27, r16
            ; WGM: Fast PWM, enable OC0A mode 3 (set on Compare Match, clear on Bottom)
            LDI r16, 0xc3   ; TCCR0A = (1 << COM0A1) | (1 << COM0A0) | (1 << WGM01) | (1 << WGM00);
            OUT 0x24, r16
            LDI r16, 0x1    ; TCCR0B = 1 << CS00;
            OUT 0x25, r16

            NOP             ; TCNT is now 0xfd
            beforeMatch:
            NOP             ; TCNT is now 0xfe (equal to OCR0A)
            afterMatch:
            NOP             ; TCNT is now 0xff (the compare match sets OC0A)
            beforeBottom:
            NOP             ; TCNT is now 0x00 (BOTTOM)
            afterBottom:
            NOP
            """);

        var cpu = new AvrCpu(program, new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);

        // Listen to Port D's internal callback
        var portD = new AvrIoPort(cpu, AvrPortConfigs.PortD);
        var gpioCallback = new OverrideRecorder(portD);

        var runner = new TestProgramRunner(cpu);

        runner.RunToAddress(labels["beforeMatch"]);
        Assert.Equal(0xfd, cpu.ReadData(TCNT0));
        Assert.Single(gpioCallback.Calls);
        Assert.Contains((6, PinOverrideMode.Enable), gpioCallback.Calls); // OC0A: Enable
        gpioCallback.Calls.Clear();

        runner.RunToAddress(labels["afterMatch"]);
        Assert.Equal(0xfe, cpu.ReadData(TCNT0));
        Assert.Empty(gpioCallback.Calls); // the match acts at the next timer clock (datasheet)

        runner.RunToAddress(labels["beforeBottom"]);
        Assert.Equal(0xff, cpu.ReadData(TCNT0));
        Assert.Single(gpioCallback.Calls);
        Assert.Contains((6, PinOverrideMode.Set), gpioCallback.Calls); // OC0A: Set
        gpioCallback.Calls.Clear();

        runner.RunToAddress(labels["afterBottom"]);
        Assert.Equal(0x0, cpu.ReadData(TCNT0));
        Assert.Single(gpioCallback.Calls);
        Assert.Contains((6, PinOverrideMode.Clear), gpioCallback.Calls); // OC0A: Clear
    }

    [Fact(DisplayName = "timer Fast PWM mode: should toggle OC0A on Compare Match when COM0An = 1 (issue #78)")]
    public void ShouldToggleOc0AOnCompareMatchWhenCom0An1Issue78()
    {
        var (program, lines, instructionCount, labels) = TestUtilities.AsmProgram("""
            LDI r16, 0xfc   ; TCNT0 = 0xfc;
            OUT 0x26, r16
            LDI r16, 0xfe   ; OCR0A = 0xfe;
            OUT 0x27, r16
            ; WGM: Fast PWM, enable OC0A mode 1 (Toggle)
            LDI r16, 0x43   ; TCCR0A = (1 << COM0A0) | (1 << WGM01) | (1 << WGM00);
            OUT 0x24, r16
            LDI r16, 0x09   ; TCCR0B = (1 << WGM02) | (1 << CS00);
            OUT 0x25, r16

            NOP             ; TCNT is now 0xfd
            beforeMatch:
            NOP             ; TCNT is now 0xfe (equal to OCR0A, TOP)
            afterMatch:
            NOP             ; TCNT is now 0 (the compare match toggles OC0A)
            afterOverflow:
            NOP
            """);

        var cpu = new AvrCpu(program, new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);

        // Listen to Port D's internal callback
        var portD = new AvrIoPort(cpu, AvrPortConfigs.PortD);
        var gpioCallback = new OverrideRecorder(portD);

        var runner = new TestProgramRunner(cpu);

        runner.RunToAddress(labels["beforeMatch"]);
        Assert.Equal(0xfd, cpu.ReadData(TCNT0));
        Assert.Single(gpioCallback.Calls);
        Assert.Contains((6, PinOverrideMode.Enable), gpioCallback.Calls); // OC0A: Enable
        gpioCallback.Calls.Clear();

        runner.RunToAddress(labels["afterMatch"]);
        Assert.Equal(0xfe, cpu.ReadData(TCNT0));
        Assert.Empty(gpioCallback.Calls); // the match acts at the next timer clock (datasheet)

        runner.RunToAddress(labels["afterOverflow"]);
        Assert.Equal(0, cpu.ReadData(TCNT0));
        Assert.Single(gpioCallback.Calls);
        Assert.Contains((6, PinOverrideMode.Toggle), gpioCallback.Calls); // OC0A: Toggle
    }

    [Fact(DisplayName = "timer Fast PWM mode: should leave OC0A disconnected when COM0An = 1 and WGM02 = 0 (issue #78)")]
    public void ShouldLeaveOc0ADisconnectedWhenCom0An1AndWgm020Issue78()
    {
        var (program, lines, instructionCount, labels) = TestUtilities.AsmProgram("""
            LDI r16, 0xfc   ; TCNT0 = 0xfc;
            OUT 0x26, r16
            LDI r16, 0xfe   ; OCR0A = 0xfe;
            OUT 0x27, r16
            ; WGM: Fast PWM mode 7, enable OC0A mode 1 (Toggle)
            LDI r16, 0x43   ; TCCR0A = (1 << COM0A0) | (1 << WGM01) | (1 << WGM00);
            OUT 0x24, r16
            LDI r16, 0x09   ; TCCR0B = (1 << WGM02) | (1 << CS00);
            OUT 0x25, r16

            beforeClearWGM02:
            LDI r16, 0x01   ; TCCR0B = (1 << CS00);
            OUT 0x25, r16

            afterClearWGM02:
            NOP
            """);

        var cpu = new AvrCpu(program, new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);

        // Listen to Port D's internal callback
        var portD = new AvrIoPort(cpu, AvrPortConfigs.PortD);
        var gpioCallback = new OverrideRecorder(portD);

        var runner = new TestProgramRunner(cpu);

        // First, run with the bit set and assert that the Pin Override was enabled (OC0A connected)
        runner.RunToAddress(labels["beforeClearWGM02"]);
        Assert.Single(gpioCallback.Calls);
        Assert.Contains((6, PinOverrideMode.Enable), gpioCallback.Calls);
        gpioCallback.Calls.Clear();

        // Now clear WGM02 and observe that Pin Override was disabled (OC0A disconnected)
        runner.RunToAddress(labels["afterClearWGM02"]);
        Assert.Single(gpioCallback.Calls);
        Assert.Contains((6, PinOverrideMode.None), gpioCallback.Calls);
        gpioCallback.Calls.Clear();
    }

    [Fact(DisplayName = "timer Phase-correct PWM mode: should count up to TOP, down to 0, and then set TOV flag")]
    public void ShouldCountUpToTopDownTo0AndThenSetTovFlag()
    {
        var (program, lines, instructionCount, labels) = TestUtilities.AsmProgram("""
            LDI r16, 0x3   ; OCR0A = 0x3;   // <- TOP value
            OUT 0x27, r16
            ; Set waveform generation mode (WGM) to PWM, Phase Correct, top OCR0A
            LDI r16, 0x1   ; TCCR0A = 1 << WGM00;
            OUT 0x24, r16
            LDI r16, 0x9   ; TCCR0B = (1 << WGM02) | (1 << CS00);
            OUT 0x25, r16
            LDI r16, 0x2   ; TCNT0 = 0x2;
            OUT 0x26, r16

            IN r17, 0x26   ; TCNT0 will be 2
            IN r18, 0x26   ; TCNT0 will be 3
            IN r19, 0x26   ; TCNT0 will be 2
            IN r20, 0x26   ; TCNT0 will be 1
            IN r21, 0x26   ; TCNT0 will be 0
            IN r22, 0x26   ; TCNT0 will be 1 (end of test)
            """);
        var cpu = new AvrCpu(program, new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);
        var runner = new TestProgramRunner(cpu);
        runner.RunInstructions(instructionCount);

        Assert.Equal(2, cpu.ReadData(R17));
        Assert.Equal(3, cpu.ReadData(R18));
        Assert.Equal(2, cpu.ReadData(R19));
        Assert.Equal(1, cpu.ReadData(R20));
        Assert.Equal(0, cpu.ReadData(R21));
        Assert.Equal(1, cpu.ReadData(R22));
        Assert.Equal(TOV0, cpu.Data[TIFR0] & TOV0);
    }

    [Fact(DisplayName = "timer Phase-correct PWM mode: should clear OC0A when TCNT0=OCR0A and counting up")]
    public void ShouldClearOc0AWhenTcnt0Ocr0AAndCountingUp()
    {
        var (program, lines, instructionCount, labels) = TestUtilities.AsmProgram("""
            LDI r16, 0xfe   ; OCR0A = 0xfe;   // <- TOP value
            OUT 0x27, r16
            ; Set waveform generation mode (WGM) to PWM, Phase Correct
            LDI r16, 0x81   ; TCCR0A = (1 << COM0A1) | (1 << WGM00);
            OUT 0x24, r16
            LDI r16, 0x1   ; TCCR0B = (1 << CS00);
            OUT 0x25, r16
            LDI r16, 0xfd   ; TCNT0 = 0xfd;
            OUT 0x26, r16

            NOP   ; TCNT0 will be 0xfe
            NOP   ; TCNT0 will be 0xff
            NOP   ; TCNT0 will be 0xfe again
            NOP   ; TCNT0 will be 0xfd (end of test)
            """);

        var cpu = new AvrCpu(program, new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);

        // Listen to Port D's internal callback
        var portD = new AvrIoPort(cpu, AvrPortConfigs.PortD);
        var gpioCallback = new OverrideRecorder(portD);

        int nopCount = lines.Count(line => line.Words is [NopOpCode]);
        var runner = new TestProgramRunner(cpu);
        runner.RunInstructions(instructionCount - nopCount);

        Assert.Equal(0xfd, cpu.ReadData(TCNT0));
        Assert.Contains((6, PinOverrideMode.Enable), gpioCallback.Calls);
        gpioCallback.Calls.Clear();

        runner.RunInstructions(1);
        Assert.Equal(0xfe, cpu.ReadData(TCNT0));
        Assert.Empty(gpioCallback.Calls); // the match acts at the next timer clock (datasheet)

        runner.RunInstructions(1);
        Assert.Equal(0xff, cpu.ReadData(TCNT0));
        Assert.Contains((6, PinOverrideMode.Clear), gpioCallback.Calls); // the match while counting up
        gpioCallback.Calls.Clear();

        runner.RunInstructions(1);
        Assert.Equal(0xfe, cpu.ReadData(TCNT0));
        Assert.Empty(gpioCallback.Calls);

        runner.RunInstructions(1);
        Assert.Equal(0xfd, cpu.ReadData(TCNT0));
        Assert.Contains((6, PinOverrideMode.Set), gpioCallback.Calls); // the match while counting down
    }

    [Fact(DisplayName = "timer Phase-correct PWM mode: should toggle OC0A when TCNT0=OCR0A and COM0An=1 (issue #78)")]
    public void ShouldToggleOc0AWhenTcnt0Ocr0AAndCom0An1Issue78()
    {
        var (program, lines, instructionCount, labels) = TestUtilities.AsmProgram("""
            LDI r16, 0xfe   ; OCR0A = 0xfe;   // <- TOP value
            OUT 0x27, r16
            ; Set waveform generation mode (WGM) to PWM, Phase Correct (mode 5)
            LDI r16, 0x41   ; TCCR0A = (1 << COM0A0) | (1 << WGM00);
            OUT 0x24, r16
            LDI r16, 0x09   ; TCCR0B = (1 << WGM02) | (1 << CS00);
            OUT 0x25, r16
            LDI r16, 0xfd   ; TCNT0 = 0xfd;
            OUT 0x26, r16

            beforeMatch:
            NOP             ; TCNT0 will be 0xfe
            afterMatch:
            NOP             ; TCNT0 will be 0xfd (the match at TOP toggles OC0A)
            afterTop:
            NOP
            """);

        var cpu = new AvrCpu(program, new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);

        // Listen to Port D's internal callback
        var portD = new AvrIoPort(cpu, AvrPortConfigs.PortD);
        var gpioCallback = new OverrideRecorder(portD);

        var runner = new TestProgramRunner(cpu);

        runner.RunToAddress(labels["beforeMatch"]);
        Assert.Equal(0xfd, cpu.ReadData(TCNT0));
        Assert.Contains((6, PinOverrideMode.Enable), gpioCallback.Calls);
        gpioCallback.Calls.Clear();

        runner.RunToAddress(labels["afterMatch"]);
        Assert.Equal(0xfe, cpu.ReadData(TCNT0));
        Assert.Empty(gpioCallback.Calls); // the match acts at the next timer clock (datasheet)

        runner.RunToAddress(labels["afterTop"]);
        Assert.Equal(0xfd, cpu.ReadData(TCNT0));
        Assert.Contains((6, PinOverrideMode.Toggle), gpioCallback.Calls);
        gpioCallback.Calls.Clear();
    }

    [Fact(DisplayName = "timer Phase-correct PWM mode: should leave OC0A disconnected TCNT0=OCR0A and COM0An=1 in WGM mode 1 (issue #78)")]
    public void ShouldLeaveOc0ADisconnectedTcnt0Ocr0AAndCom0An1InWgmMode1Issue78()
    {
        var (program, lines, instructionCount, labels) = TestUtilities.AsmProgram("""
            LDI r16, 0xfe   ; OCR0A = 0xfe;   // <- TOP value
            OUT 0x27, r16
            ; Set waveform generation mode (WGM) to PWM, Phase Correct (mode 1)
            LDI r16, 0x41   ; TCCR0A = (1 << COM0A0) | (1 << WGM00);
            OUT 0x24, r16
            LDI r16, 0x01   ; TCCR0B = (1 << CS00);
            OUT 0x25, r16
            LDI r16, 0xfd   ; TCNT0 = 0xfd;
            OUT 0x26, r16
            """);

        var cpu = new AvrCpu(program, new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);

        // Listen to Port D's internal callback
        var portD = new AvrIoPort(cpu, AvrPortConfigs.PortD);
        var gpioCallback = new OverrideRecorder(portD);

        var runner = new TestProgramRunner(cpu);
        runner.RunInstructions(instructionCount);

        // Assert that the pin callback wasn't called (thus it's disconnected)
        Assert.Empty(gpioCallback.Calls);
    }

    [Fact(DisplayName = "timer Phase-correct PWM mode: should not miss Compare Match when executing multi-cycle instruction (issue #79)")]
    public void ShouldNotMissCompareMatchWhenExecutingMultiCycleInstructionIssue79()
    {
        var (program, lines, instructionCount, labels) = TestUtilities.AsmProgram("""
            LDI r16, 0x10   ; OCR0A = 0x10;   // <- TOP value
            OUT 0x27, r16
            ; Set waveform generation mode (WGM) to normal, enable OC0A (Set on match)
            LDI r16, 0xc0   ; TCCR0A = (1 << COM0A1) | (1 << COM0A0);
            OUT 0x24, r16
            LDI r16, 0x1    ; TCCR0B = (1 << CS00);
            OUT 0x25, r16
            LDI r16, 0xf    ; TCNT0 = 0xf;
            OUT 0x26, r16
            RJMP 1          ; TCNT0 will be 0x11 (RJMP takes 2 cycles)
            """);

        var cpu = new AvrCpu(program, new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);

        // Listen to Port D's internal callback
        var portD = new AvrIoPort(cpu, AvrPortConfigs.PortD);
        var gpioCallback = new OverrideRecorder(portD);

        var runner = new TestProgramRunner(cpu);
        runner.RunInstructions(instructionCount);

        Assert.Equal(0x11, cpu.ReadData(TCNT0));
        Assert.Contains((6, PinOverrideMode.Enable), gpioCallback.Calls);

        // Verify that Compare Match has occured and set the OC0A pin (PD6 on ATmega328p)
        Assert.Contains((6, PinOverrideMode.Set), gpioCallback.Calls);
    }

    [Fact(DisplayName = "timer Phase-correct PWM mode: should only update OCR0A when TCNT0=TOP in PWM Phase Correct mode (issue #76)")]
    public void ShouldOnlyUpdateOcr0AWhenTcnt0TopInPwmPhaseCorrectModeIssue76()
    {
        var (program, lines, instructionCount, labels) = TestUtilities.AsmProgram("""
            LDI r16, 0x4   ; OCR0A = 0x4;
            OUT 0x27, r16
            ; Set waveform generation mode (WGM) to PWM, Phase Correct
            LDI r16, 0x01   ; TCCR0A = (1 << WGM00);
            OUT 0x24, r16
            LDI r16, 0x09   ; TCCR0B = (1 << WGM02) | (1 << CS00);
            OUT 0x25, r16
            LDI r16, 0x0   ; TCNT0 = 0x0;
            OUT 0x26, r16

            LDI r16, 0x2    ; OCR0A = 0x2; // TCNT0 should read 0x0
            OUT 0x27, r16   ; // TCNT0 should read 0x1
            NOP             ; // TCNT0 should read 0x2
            NOP             ; // TCNT0 should read 0x3
            IN r17, 0x26    ; R17 = TCNT;  // TCNT0 should read 0x4 (that's old OCR0A / TOP)
            NOP             ; // TCNT0 should read 0x3
            NOP             ; // TCNT0 should read 0x2
            NOP             ; // TCNT0 should read 0x1
            NOP             ; // TCNT0 should read 0x0
            NOP             ; // TCNT0 should read 0x1
            NOP             ; // TCNT0 should read 0x2
            IN r18, 0x26    ; R18 = TCNT; // TCNT0 should read 0x1
            """);

        var cpu = new AvrCpu(program, new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);

        var runner = new TestProgramRunner(cpu);
        runner.RunInstructions(instructionCount);

        Assert.Equal(0x4, cpu.ReadData(R17));
        Assert.Equal(0x1, cpu.ReadData(R18));
    }

    [Fact(DisplayName = "timer Phase-correct PWM mode: should update OCR0A when TCNT0=TOP and TOP=0 in PWM Phase Correct mode (issue #119)")]
    public void ShouldUpdateOcr0AWhenTcnt0TopAndTop0InPwmPhaseCorrectModeIssue119()
    {
        var (program, lines, instructionCount, labels) = TestUtilities.AsmProgram("""
            ; Set waveform generation mode (WGM) to PWM, Phase Correct
            LDI r16, 0x01   ; TCCR0A = (1 << WGM00);
            OUT 0x24, r16
            LDI r16, 0x09   ; TCCR0B = (1 << WGM02) | (1 << CS00);
            OUT 0x25, r16
            LDI r16, 0x0   ; TCNT0 = 0x0;
            OUT 0x26, r16

            IN r17, 0x26    ; R17 = TCNT; // TCNT0 should read 0x0
            IN r18, 0x26    ; R18 = TCNT; // TCNT0 should read 0x0
            LDI r16, 0x2    ; OCR0A = 0x2; // TCNT0 should read 0x1
            OUT 0x27, r16   ; // TCNT0 should read 0x1
            NOP             ; // TCNT0 should read 0x2
            IN r19, 0x26    ; R19 = TCNT; // TCNT0 should read 0x1
            """);

        var cpu = new AvrCpu(program, new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);

        var runner = new TestProgramRunner(cpu);
        runner.RunInstructions(instructionCount);

        Assert.Equal(0, cpu.ReadData(R17));
        Assert.Equal(0, cpu.ReadData(R18));
        Assert.Equal(0x1, cpu.ReadData(R19));
    }

    [Fact(DisplayName = "timer Phase-correct PWM mode: should not overrun when TOP < current value in Phase Correct mode (issue #119)")]
    public void ShouldNotOverrunWhenTopCurrentValueInPhaseCorrectModeIssue119()
    {
        var (program, lines, instructionCount, labels) = TestUtilities.AsmProgram("""
            ; Set waveform generation mode (WGM) to PWM, Phase Correct
            LDI r16, 0x01   ; TCCR0A = (1 << WGM00);
            OUT 0x24, r16
            LDI r16, 0x09   ; TCCR0B = (1 << WGM02) | (1 << CS00);
            OUT 0x25, r16
            LDI r16, 0xff   ; TCNT0 = 0xff;
            OUT 0x26, r16

            IN r17, 0x26    ; R17 = TCNT; // TCNT0 should read 255
            """);

        var cpu = new AvrCpu(program, new AvrDataSpace());
        var timer = new AvrTimer(cpu, AvrTimerConfigs.Timer0);

        var runner = new TestProgramRunner(cpu);
        runner.RunInstructions(instructionCount);

        Assert.Equal(255, cpu.ReadData(R17));
        Assert.Equal(0, timer.DebugTcnt); // TCNT should wrap
    }

    [Fact(DisplayName = "timer 16 bit timers: should increment 16-bit TCNT by 1")]
    public void ShouldIncrement16BitTcntBy1()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer1);
        cpu.WriteData(TCNT1H, 0x22); // TCNT1 <- 0x2233
        cpu.WriteData(TCNT1, 0x33); // ...
        var timerLow = cpu.ReadData(TCNT1);
        var timerHigh = cpu.ReadData(TCNT1H);
        Assert.Equal(0x2233, (timerHigh << 8) | timerLow);
        cpu.WriteData(TCCR1A, 0x0); // WGM: Normal
        cpu.WriteData(TCCR1B, CS10); // Set prescaler to 1
        cpu.Cycles = 1;
        cpu.Tick();
        cpu.Cycles = 2;
        cpu.Tick();
        cpu.ReadData(TCNT1);
        Assert.Equal(0x2234, cpu.PeekWord(TCNT1)); // TCNT1 should increment
    }

    [Fact(DisplayName = "timer 16 bit timers: should set OCF1A flag when timer equals OCRA (16 bit mode)")]
    public void ShouldSetOcf1AFlagWhenTimerEqualsOcra16BitMode()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer1);
        cpu.WriteData(TCNT1H, 0x10); // TCNT1 <- 0x10ee
        cpu.WriteData(TCNT1, 0xee); // ...
        cpu.WriteData(OCR1AH, 0x10); // OCR1 <- 0x10ef
        cpu.WriteData(OCR1A, 0xef); // ...
        cpu.WriteData(TCCR1A, 0x0); // WGM: Normal
        cpu.WriteData(TCCR1B, CS10); // Set prescaler to 1
        cpu.Cycles = 1;
        cpu.Tick();
        cpu.Cycles = 2;
        cpu.Tick();
        Assert.Equal(0, cpu.Data[TIFR1]); // TCNT1 is 0x10ef now; the match sets the flag at the next timer clock (datasheet)
        cpu.Cycles = 3;
        cpu.Tick();
        Assert.Equal(OCF1A, cpu.Data[TIFR1]);
        Assert.Equal(0, cpu.PC);
        Assert.Equal(3, cpu.Cycles);
    }

    [Fact(DisplayName = "timer 16 bit timers: should set OCF1C flag when timer equals OCRC")]
    public void ShouldSetOcf1CFlagWhenTimerEqualsOcrc()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        const int OCR1C = 0x8c;
        const int OCR1CH = 0x8d;
        const int OCF1C = 1 << 3;
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer1 with { OCRC = OCR1C, OCFC = OCF1C });
        cpu.WriteData(TCNT1H, 0);
        cpu.WriteData(TCNT1, 0x10);
        cpu.WriteData(OCR1C, 0x11);
        cpu.WriteData(OCR1CH, 0x11);
        cpu.WriteData(TCCR1A, 0x0); // WGM: (Normal)
        cpu.WriteData(TCCR1B, CS00); // Set prescaler to 1
        cpu.Cycles = 1;
        cpu.Tick();
        cpu.Cycles = 2;
        cpu.Tick();
        Assert.Equal(0, cpu.Data[TIFR1]); // TCNT1 equals OCR1C now; the match sets the flag at the next timer clock (datasheet)
        cpu.Cycles = 3;
        cpu.Tick();
        Assert.Equal(OCF1C, cpu.Data[TIFR1]);
        Assert.Equal(0, cpu.PC);
        Assert.Equal(3, cpu.Cycles);
    }

    [Fact(DisplayName = "timer 16 bit timers: should generate an overflow interrupt if timer overflows and interrupts enabled")]
    public void ShouldGenerateAnOverflowInterruptIfTimerOverflowsAndInterruptsEnabled2()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer1);
        cpu.WriteData(TCCR1A, 0x3); // TCCR1A <- WGM10 | WGM11 (Fast PWM, 10-bit)
        cpu.WriteData(TCCR1B, 0x9); // TCCR1B <- WGM12 | CS10
        cpu.WriteData(TIMSK1, 0x1); // TIMSK1: TOIE1
        cpu.Data[SREG] = 0x80; // SREG: I-------
        cpu.WriteData(TCNT1H, 0x3); // TCNT1 <- 0x3ff
        cpu.Cycles = 1;
        cpu.Tick();
        cpu.WriteData(TCNT1, 0xff); // ...
        ++cpu.Cycles; // This cycle shouldn't be counted
        cpu.Tick();
        ++cpu.Cycles;
        cpu.Tick(); // This is where we cause the overflow
        cpu.ReadData(TCNT1); // Refresh TCNT1
        Assert.Equal(4, cpu.PeekWord(TCNT1));  // avr8js: 2; the datasheet's interrupt response time is 4 cycles
        Assert.Equal(0, cpu.Data[TIFR1] & TOV1);
        Assert.Equal(0x1a, cpu.PC);
        Assert.Equal(7, cpu.Cycles); // avr8js: 5; the interrupt response time is 4 cycles, not 2
    }

    [Fact(DisplayName = "timer 16 bit timers: should reset the timer once it reaches ICR value in mode 12")]
    public void ShouldResetTheTimerOnceItReachesIcrValueInMode12()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer1);
        cpu.WriteData(TCNT1H, 0x50); // TCNT1 <- 0x500f
        cpu.WriteData(TCNT1, 0x0f); // ...
        cpu.WriteData(ICR1H, 0x50); // ICR1 <- 0x5010
        cpu.WriteData(ICR1, 0x10); // ...
        cpu.WriteData(TCCR1B, WGM13 | WGM12 | CS10); // Set prescaler to 1, WGM: CTC
        cpu.Cycles = 1;
        cpu.Tick();
        cpu.Cycles = 3; // 2 cycles should increment timer twice, beyond ICR1
        cpu.Tick();
        cpu.ReadData(TCNT1); // Refresh TCNT1
        Assert.Equal(0, cpu.PeekWord(TCNT1)); // TCNT should be 0
        Assert.Equal(0, cpu.Data[TIFR1] & TOV1);
        Assert.Equal(3, cpu.Cycles);
    }

    [Fact(DisplayName = "timer 16 bit timers: should not update the high byte of TCNT if written after the low byte (issue #37)")]
    public void ShouldNotUpdateTheHighByteOfTcntIfWrittenAfterTheLowByteIssue37()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer1);
        cpu.WriteData(TCNT1, 0x22);
        cpu.WriteData(TCNT1H, 0x55);
        cpu.Cycles = 1;
        cpu.Tick();
        var timerLow = cpu.ReadData(TCNT1);
        var timerHigh = cpu.ReadData(TCNT1H);
        Assert.Equal(0x22, (timerHigh << 8) | timerLow);
    }

    [Fact(DisplayName = "timer 16 bit timers: reading from TCNT1H before TCNT1L should return old value (issue #37)")]
    public void ReadingFromTcnt1HBeforeTcnt1LShouldReturnOldValueIssue37()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer1);
        cpu.WriteData(TCNT1H, 0xff);
        cpu.WriteData(TCNT1, 0xff);
        cpu.WriteData(TCCR1B, WGM12 | CS10); // Set prescaler to 1, WGM: CTC
        cpu.Cycles = 1;
        cpu.Tick();
        cpu.Cycles = 2;
        cpu.Tick();
        // We read the high byte before the low byte, so the high byte should still have
        // the previous value:
        var timerHigh = cpu.ReadData(TCNT1H);
        var timerLow = cpu.ReadData(TCNT1);
        Assert.Equal(0xff00, (timerHigh << 8) | timerLow);
    }

    [Fact(DisplayName = "timer 16 bit timers: should toggle OC1B on Compare Match")]
    public void ShouldToggleOc1BOnCompareMatch()
    {
        var (program, lines, instructionCount, labels) = TestUtilities.AsmProgram("""
            ; Set waveform generation mode (WGM) to Normal, top 0xFFFF
            LDI r16, 0x10   ; TCCR1A = (1 << COM1B0);
            STS 0x80, r16
            LDI r16, 0x1    ; TCCR1B = (1 << CS00);
            STS 0x81, r16
            LDI r16, 0x0    ; OCR1BH = 0x0;
            STS 0x8B, r16
            LDI r16, 0x4a   ; OCR1BL = 0x4a;
            STS 0x8A, r16
            LDI r16, 0x0    ; TCNT1H = 0x0;
            STS 0x85, r16
            LDI r16, 0x49   ; TCNT1L = 0x49;
            STS 0x84, r16

            NOP   ; TCNT1 will be 0x49
            NOP   ; TCNT1 will be 0x4a
            NOP   ; TCNT1 will be 0x4b (the match toggles the pin)
            """);

        var cpu = new AvrCpu(program, new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer1);

        // Listen to Port B's internal callback
        var portB = new AvrIoPort(cpu, AvrPortConfigs.PortB);
        var gpioCallback = new OverrideRecorder(portB);

        int nopCount = lines.Count(line => line.Words is [NopOpCode]);
        var runner = new TestProgramRunner(cpu);
        runner.RunInstructions(instructionCount - nopCount);

        Assert.Equal(0x49, cpu.ReadData(TCNT1));
        Assert.Contains((2, PinOverrideMode.Enable), gpioCallback.Calls);
        gpioCallback.Calls.Clear();

        runner.RunInstructions(1);
        Assert.Equal(0x4a, cpu.ReadData(TCNT1));
        Assert.Empty(gpioCallback.Calls); // the match acts at the next timer clock (datasheet)

        runner.RunInstructions(1);
        Assert.Equal(0x4b, cpu.ReadData(TCNT1));
        Assert.Contains((2, PinOverrideMode.Toggle), gpioCallback.Calls);
    }

    [Fact(DisplayName = "timer 16 bit timers: should toggle OC1C on Compare Match")]
    public void ShouldToggleOc1COnCompareMatch()
    {
        var (program, lines, instructionCount, labels) = TestUtilities.AsmProgram($"""
            ; Set waveform generation mode (WGM) to Normal, top 0xFFFF
            LDI r16, 0x04   ; TCCR1A = (1 << COM1C0);
            STS {TCCR1A}, r16
            LDI r16, 0x1    ; TCCR1B = (1 << CS00);
            STS {TCCR1B}, r16
            LDI r16, 0x0    ; OCR1CH = 0x0;
            STS {OCR1CH}, r16
            LDI r16, 0x4a   ; OCR1C = 0x4a;
            STS {OCR1C}, r16
            LDI r16, 0x0    ; TCNT1H = 0x0;
            STS {TCNT1H}, r16
            LDI r16, 0x49   ; TCNT1 = 0x49;
            STS {TCNT1}, r16

            NOP   ; TCNT1 will be 0x49
            NOP   ; TCNT1 will be 0x4a
            NOP   ; TCNT1 will be 0x4b (the match toggles the pin)
            """);

        var cpu = new AvrCpu(program, new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer1 with { OCRC = OCR1C, OCFC = OCF1C, CompPortC = AvrPortConfigs.PortB.PORT, CompPinC = 3 });

        // Listen to Port B's internal callback
        var portB = new AvrIoPort(cpu, AvrPortConfigs.PortB);
        var gpioCallback = new OverrideRecorder(portB);

        int nopCount = lines.Count(line => line.Words is [NopOpCode]);
        var runner = new TestProgramRunner(cpu);
        runner.RunInstructions(instructionCount - nopCount);

        Assert.Equal(0x49, cpu.ReadData(TCNT1));
        Assert.Contains((3, PinOverrideMode.Enable), gpioCallback.Calls);
        gpioCallback.Calls.Clear();

        runner.RunInstructions(1);
        Assert.Equal(0x4a, cpu.ReadData(TCNT1));
        Assert.Empty(gpioCallback.Calls); // the match acts at the next timer clock (datasheet)

        runner.RunInstructions(1);
        Assert.Equal(0x4b, cpu.ReadData(TCNT1));
        Assert.Contains((3, PinOverrideMode.Toggle), gpioCallback.Calls);
    }

    [Fact(DisplayName = "timer 16 bit timers: should toggle OC1C on when writing 1 to FOC1C")]
    public void ShouldToggleOc1COnWhenWriting1ToFoc1C()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer1 with { OCRC = OCR1C, OCFC = OCF1C, CompPortC = AvrPortConfigs.PortB.PORT, CompPinC = 3 });
        cpu.WriteData(TCCR1A, COM1C0);

        // Listen to Port B's internal callback
        var portB = new AvrIoPort(cpu, AvrPortConfigs.PortB);
        var gpioCallback = new OverrideRecorder(portB);

        cpu.WriteData(TCCR1C, FOC1C);

        Assert.Contains((3, PinOverrideMode.Toggle), gpioCallback.Calls);
    }

    [Fact(DisplayName = "timer 16 bit timers: should not toggle OC1C on when writing 1 to FOC1C in PWM mode")]
    public void ShouldNotToggleOc1COnWhenWriting1ToFoc1CInPwmMode()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer1 with { OCRC = OCR1C, OCFC = OCF1C, CompPortC = AvrPortConfigs.PortB.PORT, CompPinC = 3 });
        cpu.WriteData(TCCR1A, COM1C0 | WGM11);

        // Listen to Port B's internal callback
        var portB = new AvrIoPort(cpu, AvrPortConfigs.PortB);
        var gpioCallback = new OverrideRecorder(portB);

        cpu.WriteData(TCCR1C, FOC1C);

        Assert.Empty(gpioCallback.Calls);
    }

    [Fact(DisplayName = "timer 16 bit timers: should only update OCR1A when TCNT1=BOTTOM in PWM Phase/Frequency Correct mode (issue #76)")]
    public void ShouldOnlyUpdateOcr1AWhenTcnt1BottomInPwmPhaseFrequencyCorrectModeIssue76()
    {
        var (program, lines, instructionCount, labels) = TestUtilities.AsmProgram("""
            LDI r16, 0x0    ; OCR1AH = 0x0;
            STS 0x89, r16
            LDI r16, 0x4   ; OCR1AL = 0x4;
            STS 0x88, r16
            ; Set waveform generation mode (WGM) to PWM Phase/Frequency Correct mode (9)
            LDI r16, 0x01   ; TCCR1A = (1 << WGM10);
            STS 0x80, r16
            LDI r16, 0x11   ; TCCR1B = (1 << WGM13) | (1 << CS00);
            STS 0x81, r16
            LDI r16, 0x0    ; TCNT1H = 0x0;
            STS 0x85, r16
            LDI r16, 0x0    ; TCNT1L = 0x0;
            STS 0x84, r16

            LDI r16, 0x8   ; OCR1AL = 0x8; // TCNT1 should read 0x0
            STS 0x88, r16  ; // TCNT1 should read 0x2 (going up)
            LDS r17, 0x84  ; // TCNT1 should read 0x4 (going down)
            LDS r18, 0x84  ; // TCNT1 should read 0x2 (going down)
            NOP            ; // TCNT1 should read 0x0 (going up)
            NOP            ; // TCNT1 should read 0x1 (going up)
            NOP            ; // TCNT1 should read 0x2 (going up)
            NOP            ; // TCNT1 should read 0x3 (going up)
            NOP            ; // TCNT1 should read 0x4 (going up)
            NOP            ; // TCNT1 should read 0x5 (going up)
            LDS r19, 0x84  ; // TCNT1 should read 0x6 (going up)
            NOP            ; // TCNT1 should read 0x8 (going up)
            LDS r20, 0x84  ; // TCNT1 should read 0x7 (going up)
            """);

        var cpu = new AvrCpu(program, new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer1);

        var runner = new TestProgramRunner(cpu);
        runner.RunInstructions(instructionCount);

        Assert.Equal(0x4, cpu.ReadData(R17));
        Assert.Equal(0x2, cpu.ReadData(R18));
        Assert.Equal(0x6, cpu.ReadData(R19));
        Assert.Equal(0x7, cpu.ReadData(R20));
    }

    [Fact(DisplayName = "timer 16 bit timers: should update OCR1A when setting TCNT to 0 (issue #111)")]
    public void ShouldUpdateOcr1AWhenSettingTcntTo0Issue111()
    {
        var (program, lines, instructionCount, labels) = TestUtilities.AsmProgram("""
            CLR r1          ; r1 is our zero register
            LDI r16, 0x0    ; OCR1AH = 0x0;
            STS 0x89, r1
            LDI r16, 0x8    ; OCR1AL = 0x8;
            STS 0x88, r16
            ; Set waveform generation mode (WGM) to PWM Phase/Frequency Correct mode (9)
            LDI r16, 0x01   ; TCCR1A = (1 << WGM10);
            STS 0x80, r16
            LDI r16, 0x11   ; TCCR1B = (1 << WGM13) | (1 << CS00);
            STS 0x81, r16
            STS 0x85, r1    ; TCNT1H = 0x0;
            STS 0x84, r1    ; TCNT1L = 0x0;

            LDI r16, 0x5   ; OCR1AL = 0x5; // TCNT1 should read 0x0
            STS 0x88, r16  ; // TCNT1 should read 0x2 (going up)
            STS 0x84, r1   ; TCNT1L = 0x0;
            LDS r17, 0x84  ; // TCNT1 should read 0x1 (going up)
            LDS r18, 0x84  ; // TCNT1 should read 0x3 (going up)
            LDS r19, 0x84  ; // TCNT1 should read 0x5 (going down)
            LDS r20, 0x84  ; // TCNT1 should read 0x3 (going down)
            """);

        var cpu = new AvrCpu(program, new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer1);

        var runner = new TestProgramRunner(cpu);
        runner.RunInstructions(instructionCount);

        Assert.Equal(0x1, cpu.ReadData(R17));
        Assert.Equal(0x3, cpu.ReadData(R18));
        Assert.Equal(0x5, cpu.ReadData(R19));
        Assert.Equal(0x3, cpu.ReadData(R20));
    }

    [Fact(DisplayName = "timer 16 bit timers: should mask the unused bits of OCR1A when using fixed top values")]
    public void ShouldMaskTheUnusedBitsOfOcr1AWhenUsingFixedTopValues()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer1);
        cpu.WriteData(TCCR1A, WGM10 | WGM11); // WGM: FastPWM, top 0x3ff
        cpu.WriteData(TCCR1B, WGM12);
        cpu.WriteData(OCR1AH, 0xff);
        cpu.WriteData(OCR1A, 0xff);
        Assert.Equal(0xff, cpu.ReadData(OCR1A));
        Assert.Equal(0x03, cpu.ReadData(OCR1AH));
    }

    [Fact(DisplayName = "timer External clock: should count on the falling edge of T0 when CS=110")]
    public void ShouldCountOnTheFallingEdgeOfT0WhenCs110()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        var port = new AvrIoPort(cpu, AvrPortConfigs.PortD);
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);
        cpu.WriteData(TCCR0B, CS02 | CS01); // Count on falling edge
        cpu.Cycles = 1;
        cpu.Tick();

        // T0's synchronizer and edge detector: an edge reaches the counter 3 cycles after the pin changes (the
        // datasheet gives 2.5 to 3.5).
        port.SetPin(T0, true); // Rising edge
        StepTo(cpu, 3);
        Assert.Equal(0, cpu.ReadData(TCNT0));
        StepTo(cpu, 4);
        Assert.Equal(0, cpu.ReadData(TCNT0));

        port.SetPin(T0, false); // Falling edge
        StepTo(cpu, 6);
        Assert.Equal(0, cpu.ReadData(TCNT0));
        StepTo(cpu, 7);
        Assert.Equal(1, cpu.ReadData(TCNT0));
    }

    [Fact(DisplayName = "timer External clock: should count on the rising edge of T0 when CS=111")]
    public void ShouldCountOnTheRisingEdgeOfT0WhenCs111()
    {
        var cpu = new AvrCpu(new ushort[0x1000], new AvrDataSpace());
        var port = new AvrIoPort(cpu, AvrPortConfigs.PortD);
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);
        cpu.WriteData(TCCR0B, CS02 | CS01 | CS00); // Count on rising edge
        cpu.Cycles = 1;
        cpu.Tick();

        // T0's synchronizer and edge detector: an edge reaches the counter 3 cycles after the pin changes (the
        // datasheet gives 2.5 to 3.5).
        port.SetPin(T0, true); // Rising edge
        StepTo(cpu, 3);
        Assert.Equal(0, cpu.ReadData(TCNT0));
        StepTo(cpu, 4);
        Assert.Equal(1, cpu.ReadData(TCNT0));

        port.SetPin(T0, false); // Falling edge
        StepTo(cpu, 6);
        Assert.Equal(1, cpu.ReadData(TCNT0));
        StepTo(cpu, 7);
        Assert.Equal(1, cpu.ReadData(TCNT0));
    }

    /// <summary>Advances one cycle at a time, running the clock events due at each.</summary>
    private static void StepTo(AvrCpu cpu, long cycle)
    {
        while (cycle > cpu.Cycles)
        {
            ++cpu.Cycles;
            cpu.Tick();
        }
    }
}
