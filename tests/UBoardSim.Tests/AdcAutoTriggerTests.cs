// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;
using UBoardSim.Core.Boards;

namespace UBoardSim.Tests;

/// <summary>
/// ADC auto triggering and free running mode on the Uno. Reference: ATmega328P datasheet section "ADC" (subsections
/// "Starting a Conversion" and "Prescaling and Conversion Timing", tables "ADC Auto Trigger Source Selections" and
/// "ADC Conversion Time").
/// </summary>
public class AdcAutoTriggerTests
{
    private const int ADCSRA = 0x7A, ADCSRB = 0x7B, ADMUX = 0x7C, ADCL = 0x78, ADCH = 0x79;
    private const byte ADEN = 0x80, ADSC = 0x40, ADATE = 0x20, ADIF = 0x10;
    private const int TIFR0 = 0x35, TCCR0B = 0x45, TIFR1 = 0x36, TCCR1B = 0x81, OCR1B = 0x8A, EICRA = 0x69;
    private const byte TOV0 = 0x01, OCF1B = 0x04, TOV1 = 0x01, ICF1 = 0x20;

    /// <summary>An Uno whose program does nothing, with 1.0 V on A0 (ADC0) and AVCC (5 V) as the reference.</summary>
    private static ArduinoUno Uno()
    {
        var uno = new ArduinoUno();
        uno.LoadProgram([0xFF, 0xCF]); // rjmp .-2
        uno.SetAnalogVoltage("A0", 1.0);
        uno.Cpu.WriteData(ADMUX, 0x40); // REFS0: AVCC; ADC0
        return uno;
    }

    /// <summary>Records the cycle of each conversion's end, clearing ADIF each time so the next sets it again.</summary>
    private static List<long> RecordConversions(ArduinoUno uno)
    {
        var ends = new List<long>();
        uno.Cpu.InterruptFlagRaised += interrupt =>
        {
            if (ADCSRA == interrupt.FlagRegister && ADIF == interrupt.FlagMask)
            {
                ends.Add(uno.Cpu.Cycles);
                uno.Cpu.Data[ADCSRA] &= unchecked((byte)~ADIF);
            }
        };
        return ends;
    }

    private static int Result(ArduinoUno uno) => uno.Cpu.ReadData(ADCL) | (uno.Cpu.ReadData(ADCH) << 8);

    [Theory(DisplayName = "ADC: a conversion the program starts after ADEN waits for the ADC clock, so its end moves in steps of one ADC clock, phase-locked to ADEN, as an Arduino Uno and Mega measured")]
    [InlineData(2)]
    [InlineData(8)]
    [InlineData(128)]
    public void ConversionWaitsForAdcClock(int prescaler)
    {
        int adps = prescaler switch { 2 => 1, 8 => 3, _ => 7 };
        var endsSinceEnable = new List<long>();
        for (int delay = 4; 4 + prescaler + 1 > delay; ++delay)
        {
            var uno = Uno();
            var ends = RecordConversions(uno);
            uno.Cpu.WriteData(ADCSRA, (byte)(ADEN | adps));
            long enabled = uno.Cpu.Cycles;
            uno.RunCycles(delay);
            uno.Cpu.WriteData(ADCSRA, (byte)(ADEN | ADSC | adps));
            uno.RunCycles(26 * prescaler + 20);
            Assert.Single(ends);
            endsSinceEnable.Add(ends[0] - enabled);
        }
        // Every end falls on the same phase of the ADC clock, and a sweep of one period crosses one step.
        Assert.Single(endsSinceEnable.Select(end => end % prescaler).Distinct());
        Assert.Equal(2, endsSinceEnable.Distinct().Count());
        Assert.Equal(prescaler, endsSinceEnable.Max() - endsSinceEnable.Min());
    }

    [Fact(DisplayName = "ADC free running: after the first conversion (25 ADC clocks), each one starts the next and takes 13")]
    public void FreeRunning()
    {
        var uno = Uno();
        var ends = RecordConversions(uno);
        long start = uno.Cpu.Cycles;
        uno.Cpu.WriteData(ADCSRA, ADEN | ADSC | ADATE | 0x07); // prescaler 128; ADCSRB.ADTS = 0
        uno.RunCycles(25 * 128 + 3 * 13 * 128 + 100);
        Assert.Equal(4, ends.Count);
        Assert.InRange(ends[0] - start, 25 * 128, 25 * 128 + 3);
        for (int index = 1; ends.Count > index; ++index)
        {
            Assert.InRange(ends[index] - ends[index - 1], 13 * 128 - 3, 13 * 128 + 3);
        }
        Assert.Equal(ADSC, uno.Cpu.Data[ADCSRA] & ADSC); // ADSC stays set
        Assert.Equal(204, Result(uno)); // 1.0 V / 5 V * 1024
    }

    [Fact(DisplayName = "ADC free running: each conversion reads the input as it is then")]
    public void FreeRunningFollowsInput()
    {
        var uno = Uno();
        uno.Cpu.WriteData(ADCSRA, ADEN | ADSC | ADATE | 0x02); // prescaler 4
        uno.RunCycles(25 * 4 + 10);
        Assert.Equal(204, Result(uno));
        uno.SetAnalogVoltage("A0", 2.5);
        uno.RunCycles(2 * 13 * 4 + 10);
        Assert.Equal(512, Result(uno));
    }

    [Fact(DisplayName = "ADC free running: clearing ADATE stops after the conversion in progress, and ADSC clears")]
    public void FreeRunningStops()
    {
        var uno = Uno();
        var ends = RecordConversions(uno);
        uno.Cpu.WriteData(ADCSRA, ADEN | ADSC | ADATE | 0x07);
        uno.RunCycles(25 * 128 + 100);
        Assert.Single(ends);
        uno.Cpu.WriteData(ADCSRA, ADEN | 0x07); // ADATE cleared during the second conversion
        Assert.Equal(ADSC, uno.Cpu.Data[ADCSRA] & ADSC);
        uno.RunCycles(3 * 13 * 128);
        Assert.Equal(2, ends.Count);
        Assert.Equal(0, uno.Cpu.Data[ADCSRA] & ADSC);
    }

    [Fact(DisplayName = "ADC auto trigger: ADATE with ADTS = 0 does not start a conversion without ADSC, even with ADIF set")]
    public void FreeRunningNeedsAdsc()
    {
        var uno = Uno();
        uno.Cpu.WriteData(ADCSRA, ADEN | ADSC | 0x02);
        uno.RunCycles(200);
        Assert.Equal(ADIF, uno.Cpu.Data[ADCSRA] & ADIF);
        uno.Cpu.WriteData(ADCSRA, ADEN | ADATE | 0x02);
        Assert.False(uno.Adc!.Converting);
        uno.RunCycles(200);
        Assert.False(uno.Adc.Converting);
        Assert.Equal(0, uno.Cpu.Data[ADCSRA] & ADSC);
    }

    [Fact(DisplayName = "ADC auto trigger: a Timer0 overflow starts a conversion only after TOV0 has been cleared")]
    public void Timer0OverflowNeedsFlagCleared()
    {
        var uno = Uno();
        var ends = RecordConversions(uno);
        uno.Cpu.WriteData(ADCSRB, 0x04); // ADTS: Timer/Counter0 overflow
        uno.Cpu.WriteData(ADCSRA, ADEN | ADATE | 0x01); // prescaler 2
        uno.Cpu.WriteData(TCCR0B, 0x01); // Timer0, no prescaling: an overflow every 256 cycles
        uno.RunCycles(256 * 4);
        Assert.Single(ends); // TOV0 was never cleared, so it had one positive edge
        uno.Cpu.WriteData(TIFR0, TOV0);
        uno.RunCycles(256 * 2);
        Assert.Equal(2, ends.Count);
    }

    [Fact(DisplayName = "ADC auto trigger: an auto-triggered conversion takes 13.5 ADC clocks, and the first 25")]
    public void AutoTriggeredConversionTime()
    {
        var uno = Uno();
        var ends = RecordConversions(uno);
        var triggers = new List<long>();
        uno.Cpu.InterruptFlagRaised += interrupt =>
        {
            if (TIFR0 == interrupt.FlagRegister && TOV0 == interrupt.FlagMask)
            {
                triggers.Add(uno.Cpu.Cycles);
                uno.Cpu.Data[TIFR0] &= unchecked((byte)~TOV0);
            }
        };
        uno.Cpu.WriteData(ADCSRB, 0x04);
        uno.Cpu.WriteData(ADCSRA, ADEN | ADATE | 0x03); // prescaler 8
        uno.Cpu.WriteData(TCCR0B, 0x01);
        uno.RunCycles(256 * 3 + 200);
        Assert.Equal(3, ends.Count);
        Assert.InRange(ends[0] - triggers[0], 25 * 8, 25 * 8 + 3);
        Assert.InRange(ends[1] - triggers[1], 27 * 8 / 2, 27 * 8 / 2 + 3);
        Assert.InRange(ends[2] - triggers[2], 27 * 8 / 2, 27 * 8 / 2 + 3);
    }

    [Fact(DisplayName = "ADC auto trigger: a trigger during a conversion is ignored")]
    public void TriggerDuringConversionIgnored()
    {
        var uno = Uno();
        var ends = RecordConversions(uno);
        int triggers = 0;
        uno.Cpu.InterruptFlagRaised += interrupt =>
        {
            if (TIFR0 == interrupt.FlagRegister && TOV0 == interrupt.FlagMask)
            {
                ++triggers;
                uno.Cpu.Data[TIFR0] &= unchecked((byte)~TOV0);
            }
        };
        uno.Cpu.WriteData(ADCSRB, 0x04);
        uno.Cpu.WriteData(ADCSRA, ADEN | ADATE | 0x07); // prescaler 128: 1728 cycles per auto-triggered conversion
        uno.Cpu.WriteData(TCCR0B, 0x01);
        uno.RunCycles(8000); // conversions end about 3456, 5312, and 7104 cycles from the start
        Assert.True(triggers > 3 * ends.Count);
        Assert.Equal(3, ends.Count);
    }

    [Fact(DisplayName = "ADC auto trigger: Timer1 compare match B, overflow, and capture event start conversions")]
    public void Timer1Sources()
    {
        foreach (var (adts, flag) in new[] { (5, OCF1B), (6, TOV1), (7, ICF1) })
        {
            var uno = Uno();
            var ends = RecordConversions(uno);
            IBoard board = uno;
            board.Pin("D8").Apply(false);
            uno.Cpu.WriteData(ADCSRB, (byte)adts);
            uno.Cpu.WriteData(ADCSRA, ADEN | ADATE | 0x01);
            uno.Cpu.WriteData(OCR1B + 1, 0);
            uno.Cpu.WriteData(OCR1B, 100);
            uno.Cpu.WriteData(TCCR1B, 0x41); // ICES1, no prescaling
            uno.RunCycles(50);
            Assert.Empty(ends);
            if (ICF1 == flag)
            {
                board.Pin("D8").Apply(true); // ICP1
            }
            uno.RunCycles(ICF1 == flag ? 100 : 66000);
            Assert.Single(ends);
            Assert.Equal(flag, uno.Cpu.Data[TIFR1] & flag);
        }
    }

    [Fact(DisplayName = "ADC auto trigger: the analog comparator and INT0 start conversions")]
    public void ComparatorAndInt0Sources()
    {
        var uno = Uno();
        var ends = RecordConversions(uno);
        uno.Cpu.WriteData(ADCSRB, 0x01); // analog comparator
        uno.Cpu.WriteData(ADCSRA, ADEN | ADATE | 0x01);
        uno.SetAnalogVoltage("D7", 1.0);
        uno.RunCycles(10);
        uno.SetAnalogVoltage("D6", 2.0); // ACO toggles: ACI set
        uno.RunCycles(100);
        Assert.Single(ends);

        uno = Uno();
        ends = RecordConversions(uno);
        IBoard board = uno;
        board.Pin("D2").Apply(false);
        uno.Cpu.WriteData(EICRA, 0x03); // INT0 on a rising edge
        uno.Cpu.WriteData(ADCSRB, 0x02); // external interrupt request 0
        uno.Cpu.WriteData(ADCSRA, ADEN | ADATE | 0x01);
        uno.RunCycles(10);
        board.Pin("D2").Apply(true);
        uno.RunCycles(100);
        Assert.Single(ends);
    }

    [Fact(DisplayName = "ADC (datasheet): clearing ADEN during a conversion ends it without a result")]
    public void DisablingEndsConversion()
    {
        var uno = Uno();
        var ends = RecordConversions(uno);
        uno.Cpu.WriteData(ADCSRA, ADEN | ADSC | 0x07);
        uno.RunCycles(1000);
        uno.Cpu.WriteData(ADCSRA, 0x07);
        Assert.False(uno.Adc!.Converting);
        Assert.Equal(0, uno.Cpu.Data[ADCSRA] & ADSC);
        uno.RunCycles(4000);
        Assert.Empty(ends);
        Assert.Equal(0, Result(uno));
    }

    [Fact(DisplayName = "ADC auto trigger: another flag of the same register does not start a conversion, and ADSC reads 1 during an auto-triggered one")]
    public void OnlySelectedFlagTriggers()
    {
        var uno = Uno();
        var ends = RecordConversions(uno);
        uno.Cpu.WriteData(ADCSRB, 0x04); // Timer/Counter0 overflow
        uno.Cpu.WriteData(ADCSRA, ADEN | ADATE | 0x07);
        uno.Cpu.WriteData(0x47, 10); // OCR0A: OCF0A, in TIFR0 with TOV0, is set at 10
        uno.Cpu.WriteData(TCCR0B, 0x01);
        uno.RunCycles(200);
        Assert.Equal(0x02, uno.Cpu.Data[TIFR0] & 0x02);
        Assert.False(uno.Adc!.Converting);
        Assert.Equal(0, uno.Cpu.Data[ADCSRA] & ADSC);
        uno.RunCycles(100); // the overflow at 256
        Assert.True(uno.Adc.Converting);
        Assert.Equal(ADSC, uno.Cpu.ReadData(ADCSRA) & ADSC);
        Assert.Empty(ends);
    }

    [Fact(DisplayName = "ADC free running: ADSC written with ADEN clear reads 0 once and does not keep converting")]
    public void FreeRunningNeedsAden()
    {
        var uno = Uno();
        var ends = RecordConversions(uno);
        uno.Cpu.WriteData(ADCSRA, ADSC | ADATE | 0x01);
        uno.RunCycles(500);
        Assert.Single(ends);
        Assert.False(uno.Adc!.Converting);
        Assert.Equal(0, Result(uno));
    }
}
