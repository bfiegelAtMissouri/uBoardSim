// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// The input capture unit of Timer/Counter1. Reference: ATmega328P datasheet, Timer/Counter1 section "Input Capture
/// Unit" and the TCCR1B, TIFR1, and TIMSK1 register descriptions.
/// </summary>
public class InputCaptureTests
{
    private const int TIFR1 = 0x36, TIMSK1 = 0x6F, TCCR1B = 0x81, TCNT1 = 0x84, TCNT1H = 0x85, ICR1 = 0x86, ICR1H = 0x87;
    private const int DDRB = 0x24, PORTB = 0x25;
    private const byte ICNC1 = 0x80, ICES1 = 0x40, CS10 = 0x01, WGM12 = 0x08, WGM13 = 0x10;
    private const byte ICF1 = 0x20, ICIE1 = 0x20;
    private const int CaptureVector = 0x14;

    private static (AvrCpu Cpu, AvrIoPort PortB, AvrTimer Timer1) Create()
    {
        var cpu = new AvrCpu(new ushort[1024], new AvrDataSpace());
        var portB = new AvrIoPort(cpu, AvrPortConfigs.PortB);
        var timer1 = new AvrTimer(cpu, AvrTimerConfigs.Timer1);
        return (cpu, portB, timer1);
    }

    /// <summary>The cycles from a change of ICP1 to the capture: the pin's synchronizer and edge detector, one cycle
    /// fewer than a T1 edge takes to count, as an Arduino Uno and Mega measured (ICR1 held the count 2 cycles after the
    /// edge).</summary>
    private const int Sync = 2;

    private static void Advance(AvrCpu cpu, long cycles)
    {
        for (long cycle = 0; cycles > cycle; ++cycle)
        {
            ++cpu.Cycles;
            cpu.Tick();
        }
    }

    private static int ReadIcr1(AvrCpu cpu) => cpu.ReadData(ICR1) | (cpu.ReadData(ICR1H) << 8);

    /// <summary>TCNT1 as the program reads it: TCNT1L, which latches TCNT1H, then TCNT1H.</summary>
    private static int ReadTcnt1(AvrCpu cpu) => cpu.ReadData(TCNT1) | (cpu.ReadData(TCNT1H) << 8);

    [Fact(DisplayName = "Input capture: a rising edge on ICP1 copies TCNT1 to ICR1 and sets ICF1 when ICES1 is set")]
    public void RisingEdgeCapture()
    {
        var (cpu, portB, _) = Create();
        portB.SetPin(0, false);
        cpu.WriteData(TCCR1B, ICES1 | CS10);
        Advance(cpu, 100);
        Assert.Equal(0, cpu.Data[TIFR1] & ICF1);
        int count = ReadTcnt1(cpu);
        Assert.InRange(count, 98, 100);
        portB.SetPin(0, true);
        Advance(cpu, Sync - 1);
        Assert.Equal(0, cpu.Data[TIFR1] & ICF1);
        Advance(cpu, 1);
        Assert.Equal(ICF1, cpu.Data[TIFR1] & ICF1);
        Assert.Equal(count + Sync, ReadIcr1(cpu));
    }

    [Fact(DisplayName = "Input capture: ICES1 selects the edge; with it clear, only a falling edge captures")]
    public void EdgeSelect()
    {
        var (cpu, portB, _) = Create();
        portB.SetPin(0, false);
        cpu.WriteData(TCCR1B, CS10);
        Advance(cpu, 50);
        portB.SetPin(0, true);
        Advance(cpu, 30);
        Assert.Equal(0, cpu.Data[TIFR1] & ICF1);
        int count = ReadTcnt1(cpu);
        portB.SetPin(0, false);
        Advance(cpu, Sync);
        Assert.Equal(ICF1, cpu.Data[TIFR1] & ICF1);
        Assert.Equal(count + Sync, ReadIcr1(cpu));
    }

    [Fact(DisplayName = "Input capture: ICF1 is cleared by writing 1 to it, and the capture interrupt is requested when ICIE1 is set")]
    public void FlagAndInterrupt()
    {
        var (cpu, portB, _) = Create();
        portB.SetPin(0, false);
        cpu.WriteData(TCCR1B, ICES1 | CS10);
        cpu.WriteData(TIMSK1, ICIE1);
        portB.SetPin(0, true);
        Advance(cpu, Sync);
        Assert.Equal(CaptureVector, cpu.Interrupts.Next);
        cpu.WriteData(TIFR1, 0);
        Assert.Equal(ICF1, cpu.Data[TIFR1] & ICF1);
        cpu.WriteData(TIFR1, ICF1);
        Assert.Equal(0, cpu.Data[TIFR1] & ICF1);
        Assert.Equal(-1, cpu.Interrupts.Next);
    }

    [Fact(DisplayName = "Timer (datasheet): writing 0 to a TIFR1 flag leaves it set")]
    public void TifrWriteZeroLeavesFlags()
    {
        var (cpu, portB, _) = Create();
        portB.SetPin(0, false);
        cpu.WriteData(TCCR1B, ICES1 | CS10);
        portB.SetPin(0, true);
        Advance(cpu, Sync);
        cpu.WriteData(TIFR1, 0x01); // TOV1 only
        Assert.Equal(ICF1, cpu.Data[TIFR1] & ICF1);
    }

    [Fact(DisplayName = "Input capture: the noise canceler ignores a pulse shorter than 4 cycles and delays a capture by 4 cycles")]
    public void NoiseCanceler()
    {
        var (cpu, portB, _) = Create();
        portB.SetPin(0, false);
        cpu.WriteData(TCCR1B, ICNC1 | ICES1 | CS10);
        Advance(cpu, 20);
        portB.SetPin(0, true);
        Advance(cpu, 3);
        portB.SetPin(0, false);
        Advance(cpu, 10);
        Assert.Equal(0, cpu.Data[TIFR1] & ICF1);

        int count = ReadTcnt1(cpu);
        portB.SetPin(0, true);
        Advance(cpu, Sync + 3);
        Assert.Equal(0, cpu.Data[TIFR1] & ICF1);
        Advance(cpu, 1);
        Assert.Equal(ICF1, cpu.Data[TIFR1] & ICF1);
        Assert.Equal(count + Sync + 4, ReadIcr1(cpu));
    }

    [Fact(DisplayName = "Input capture: disabled in a mode that uses ICR1 as TOP")]
    public void DisabledWhenIcrIsTop()
    {
        var (cpu, portB, _) = Create();
        portB.SetPin(0, false);
        cpu.WriteData(ICR1H, 0x01);
        cpu.WriteData(ICR1, 0x00); // TOP = 256
        cpu.WriteData(TCCR1B, WGM13 | WGM12 | ICES1 | CS10); // mode 12: CTC with TOP = ICR1
        Advance(cpu, 10);
        portB.SetPin(0, true);
        Advance(cpu, Sync);
        Assert.Equal(0, cpu.Data[TIFR1] & ICF1);
        Assert.Equal(256, ReadIcr1(cpu));
    }

    [Fact(DisplayName = "Input capture: the program can trigger a capture by writing PORTB0 with ICP1 an output")]
    public void SoftwareTrigger()
    {
        var (cpu, _, _) = Create();
        cpu.WriteData(TCCR1B, ICES1 | CS10);
        cpu.WriteData(DDRB, 0x01);
        Advance(cpu, 42);
        int count = ReadTcnt1(cpu);
        cpu.WriteData(PORTB, 0x01);
        Advance(cpu, Sync);
        Assert.Equal(ICF1, cpu.Data[TIFR1] & ICF1);
        Assert.Equal(count + Sync, ReadIcr1(cpu));
    }

    [Fact(DisplayName = "Input capture: reading ICR1L latches ICR1H, so a capture between the two reads does not mix the values")]
    public void SixteenBitRead()
    {
        var (cpu, portB, _) = Create();
        portB.SetPin(0, false);
        cpu.WriteData(TCCR1B, ICES1 | CS10);
        Advance(cpu, 0x0100 - Sync);
        Assert.Equal(0x00FF - Sync, ReadTcnt1(cpu));
        portB.SetPin(0, true);
        Advance(cpu, Sync); // captures 0x00FF
        Assert.Equal(0xFF, cpu.ReadData(ICR1));
        portB.SetPin(0, false);
        Advance(cpu, Sync);
        portB.SetPin(0, true);
        Advance(cpu, Sync); // captures 0x00FF + 2 * Sync
        Assert.Equal(0x00, cpu.ReadData(ICR1H)); // the high byte of 0x00FF
        Assert.Equal(0x00FF + 2 * Sync, ReadIcr1(cpu));
    }

    [Fact(DisplayName = "Input capture: with the analog comparator as the source, an edge of its output captures, and the pin is ignored")]
    public void ComparatorSource()
    {
        var (cpu, portB, timer1) = Create();
        portB.SetPin(0, false);
        cpu.WriteData(TCCR1B, ICES1 | CS10);
        timer1.SetCaptureSource(true);
        Advance(cpu, 25);
        portB.SetPin(0, true);
        Assert.Equal(0, cpu.Data[TIFR1] & ICF1);
        int count = ReadTcnt1(cpu);
        timer1.ComparatorOutputChanged(true);
        Assert.Equal(ICF1, cpu.Data[TIFR1] & ICF1);
        Assert.Equal(count, ReadIcr1(cpu));
    }

    [Fact(DisplayName = "Input capture: changing the source to an input at a different level is an edge, and can capture")]
    public void SourceChangeCaptures()
    {
        var (cpu, portB, timer1) = Create();
        portB.SetPin(0, false);
        cpu.WriteData(TCCR1B, ICES1 | CS10);
        timer1.ComparatorOutputChanged(true); // not yet the source
        Assert.Equal(0, cpu.Data[TIFR1] & ICF1);
        Advance(cpu, 12);
        int count = ReadTcnt1(cpu);
        timer1.SetCaptureSource(true); // from ICP1 (low) to ACO (high): a rising edge
        Assert.Equal(ICF1, cpu.Data[TIFR1] & ICF1);
        Assert.Equal(count, ReadIcr1(cpu));
    }

    [Fact(DisplayName = "Input capture: Timer/Counter0 has no input capture unit")]
    public void Timer0HasNone()
    {
        var cpu = new AvrCpu(new ushort[1024], new AvrDataSpace());
        var portB = new AvrIoPort(cpu, AvrPortConfigs.PortB);
        _ = new AvrTimer(cpu, AvrTimerConfigs.Timer0);
        cpu.WriteData(0x45, CS10);
        portB.SetPin(0, true);
        Assert.Equal(0, cpu.Data[0x35] & ICF1);
    }

    [Fact(DisplayName = "CPU: InterruptFlagRaised reports a flag going from clear to set, not one already set")]
    public void FlagRaisedEvent()
    {
        var (cpu, portB, _) = Create();
        var raised = new List<int>();
        cpu.Interrupts.Raised += interrupt => raised.Add(interrupt.Address);
        portB.SetPin(0, false);
        cpu.WriteData(TCCR1B, ICES1 | CS10);
        portB.SetPin(0, true);
        Advance(cpu, Sync);
        portB.SetPin(0, false);
        Advance(cpu, Sync);
        portB.SetPin(0, true); // ICF1 is still set
        Advance(cpu, Sync);
        // OCR1A and OCR1B are 0, so their flags are raised too as TCNT1 leaves 0.
        Assert.Equal([CaptureVector], raised.Where(address => CaptureVector == address));
    }

    [Fact(DisplayName = "Input capture: turning the noise canceler on with the input unchanged does not capture")]
    public void NoiseCancelerSwitchNoEdge()
    {
        var (cpu, portB, _) = Create();
        portB.SetPin(0, false);
        cpu.WriteData(TCCR1B, ICES1 | CS10);
        portB.SetPin(0, true);
        Advance(cpu, Sync);
        cpu.WriteData(TIFR1, ICF1);
        cpu.WriteData(TCCR1B, ICNC1 | ICES1 | CS10);
        Advance(cpu, 10);
        cpu.WriteData(TCCR1B, ICES1 | CS10);
        Assert.Equal(0, cpu.Data[TIFR1] & ICF1);
    }

    [Fact(DisplayName = "Input capture: the captured count is up to date even when the counter's clock events have not run")]
    public void CaptureBringsCounterUpToDate()
    {
        var (cpu, portB, _) = Create();
        portB.SetPin(0, false);
        cpu.WriteData(TCCR1B, ICES1 | CS10);
        Advance(cpu, 10);
        int count = ReadTcnt1(cpu);
        cpu.Cycles += 100; // no Tick: the counter has not been brought up to date
        portB.SetPin(0, true);
        Advance(cpu, Sync);
        Assert.Equal(count + 100 + Sync, ReadIcr1(cpu));
    }

    [Fact(DisplayName = "Input capture: setting ICIE1 with ICF1 already set requests the interrupt")]
    public void EnableAfterFlag()
    {
        var (cpu, portB, _) = Create();
        portB.SetPin(0, false);
        cpu.WriteData(TCCR1B, ICES1 | CS10);
        portB.SetPin(0, true);
        Advance(cpu, Sync);
        Assert.Equal(-1, cpu.Interrupts.Next);
        cpu.WriteData(TIMSK1, ICIE1);
        Assert.Equal(CaptureVector, cpu.Interrupts.Next);
    }

    [Fact(DisplayName = "Input capture: with the noise canceler, a change of the input that is not the source does not delay a capture")]
    public void OtherInputDoesNotRestartNoiseCanceler()
    {
        var (cpu, portB, timer1) = Create();
        portB.SetPin(0, false);
        cpu.WriteData(TCCR1B, ICNC1 | ICES1 | CS10);
        Advance(cpu, 10);
        int count = ReadTcnt1(cpu);
        portB.SetPin(0, true);
        Advance(cpu, Sync + 2);
        timer1.ComparatorOutputChanged(true); // not the source
        Advance(cpu, 2);
        Assert.Equal(ICF1, cpu.Data[TIFR1] & ICF1);
        Assert.Equal(count + Sync + 4, ReadIcr1(cpu));

        // And the other way round: the comparator is the source, and ICP1 changes.
        cpu.WriteData(TIFR1, ICF1);
        timer1.ComparatorOutputChanged(false);
        timer1.SetCaptureSource(true);
        Advance(cpu, 10);
        count = ReadTcnt1(cpu);
        timer1.ComparatorOutputChanged(true);
        Advance(cpu, 2);
        portB.SetPin(0, false);
        Advance(cpu, 2);
        Assert.Equal(ICF1, cpu.Data[TIFR1] & ICF1);
        Assert.Equal(count + 4, ReadIcr1(cpu));
    }
}
