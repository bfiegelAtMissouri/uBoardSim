// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C).

using UBoardSim.Core.Peripherals.Xt;

namespace UBoardSim.Tests;

/// <summary>The ATmega4809's ADC0 with VREF, AC0, CCL, and CRCSCAN.</summary>
public class XtAnalogLogicTests
{
    private const int Adc = 0x600, Reference = 0xA0, Comparator = 0x680, Logic = 0x1C0, Events = 0x180, Crc = 0x120;

    private readonly XtTestChip test = new(new XtFuses { Osccfg = 0x01 });

    public XtAnalogLogicTests() => test.RunIdle();

    private int Convert()
    {
        test.Store(Adc + 8, 1);
        while (0 == (test.Fetch(Adc + 0x0B) & 1))
        {
            test.Cycles(1);
        }
        return test.FetchWord(Adc + 0x10);
    }

    [Theory]
    [InlineData(0x10, 0x00, 2.5, 512)] // VDD, 5 V
    [InlineData(0x00, 0x10, 0.55, 512)] // the internal 1.1 V
    [InlineData(0x00, 0x30, 4.3, 1023)]
    [InlineData(0x00, 0x20, 3.0, 1023)] // above 2.5 V
    [InlineData(0x20, 0x00, 1.0, 512)] // VREFA, 2 V
    public void AdcConverts(byte control, byte reference, double volts, int expected)
    {
        test.Chip.Pin("PD7").Volts = 2;
        test.Chip.Pin("PE1").Volts = volts;
        test.Store(Reference, reference);
        test.Store(Adc + 2, control);
        test.Store(Adc + 6, 9); // AIN9
        test.Store(Adc, 1);
        Assert.Equal(expected, Convert());
        Assert.Equal(0, test.Fetch(Adc + 0x0B)); // cleared by the read
    }

    [Fact]
    public void AdcTakes13Clocks()
    {
        test.Store(Adc + 2, 0x13); // DIV16
        test.Store(Adc, 1);
        long start = test.Cpu.Cycles;
        Convert();
        Assert.Equal(16 / 2 + 2 + 13 * 16, test.Cpu.Cycles - start, 1.0);
        test.Store(Adc + 5, 4); // SAMPLEN
        test.Store(Adc + 3, 3); // SAMPDLY
        start = test.Cpu.Cycles;
        Convert();
        Assert.Equal(16 / 2 + 2 + 20 * 16, test.Cpu.Cycles - start, 1.0);
    }

    [Fact]
    public void AdcAccumulatesAndCompares()
    {
        test.Chip.Pin("PD0").Volts = 1;
        test.StoreWord(Adc + 0x14, 3000);
        test.Store(Adc + 4, 2); // above
        test.Store(Adc + 1, 4); // 16 samples
        test.Store(Adc + 2, 0x10);
        test.Store(Adc, 1);
        test.Store(Adc + 8, 1);
        while (0 == (test.Fetch(Adc + 0x0B) & 1))
        {
            test.Cycles(1);
        }
        Assert.Equal(3, test.Fetch(Adc + 0x0B));
        Assert.Equal(16 * 205, test.FetchWord(Adc + 0x10));
    }

    [Fact]
    public void AdcMeasuresTheTemperature()
    {
        test.Chip.Adc0.Temperature = 25;
        test.Store(Reference, 0x10);
        test.Store(Adc + 6, 0x1E);
        test.Store(Adc, 1);
        int kelvin = (Convert() - test.Fetch(0x1121)) * test.Fetch(0x1120) + 0x80 >> 8;
        Assert.InRange(kelvin, 297, 299);
    }

    [Fact]
    public void AdcRunsFreely()
    {
        test.Chip.Pin("PD0").Volts = 5;
        test.Store(Adc + 2, 0x10);
        test.Store(Adc, 3);
        Assert.Equal(1023, Convert());
        test.Chip.Pin("PD0").Volts = 0;
        test.Cycles(100);
        Assert.Equal(0, test.FetchWord(Adc + 0x10));
        Assert.Equal(1, test.Fetch(Adc + 8));
    }

    [Fact]
    public void ComparatorFollowsItsPins()
    {
        test.Chip.Pin("PD2").Volts = 1;
        test.Store(Reference, 0x02); // 2.5 V
        test.Store(Comparator + 4, 128);
        test.Store(Comparator + 2, 0x03); // DACREF
        test.Store(Comparator, 0x41);
        test.Cycles(1000);
        Assert.False(test.Chip.Pin("PA7").Level);
        Assert.Equal(0, test.Fetch(Comparator + 7));
        test.Store(0x400, 0x80);
        test.Chip.Pin("PD2").Volts = 1.3;
        test.Cycles(10);
        Assert.True(test.Chip.Pin("PA7").Level);
        Assert.Equal(0x11, test.Fetch(Comparator + 7));
        test.Store(Comparator + 7, 1);
        Assert.Equal(0x10, test.Fetch(Comparator + 7));
    }

    [Fact]
    public void ComparatorHysteresis()
    {
        test.Chip.Pin("PD3").Volts = 2;
        test.Store(Comparator, 0x07); // 60 mV
        test.Cycles(1000);
        bool At(double volts)
        {
            test.Chip.Pin("PD2").Volts = volts;
            test.Cycles(10);
            return 0 != (test.Fetch(Comparator + 7) & 0x10);
        }
        Assert.False(At(2.02));
        Assert.True(At(2.04));
        Assert.True(At(1.98));
        Assert.False(At(1.96));
    }

    [Fact]
    public void LogicCombinesPins()
    {
        test.Store(Logic + 9, 0x55); // IN0 and IN1 from pins
        test.Store(Logic + 0x0B, 0x08); // AND
        test.Store(Logic + 8, 0x41);
        test.Store(Logic, 0x01);
        foreach (var (a, b) in ((bool, bool)[])[(false, false), (true, false), (false, true), (true, true)])
        {
            test.Chip.Pin("PA0").SetExternal(a);
            test.Chip.Pin("PA1").SetExternal(b);
            Assert.Equal(a && b, test.Chip.Pin("PA3").Level);
        }
        test.Store(Logic + 0x0B, 0x0E); // enable-protected
        Assert.Equal(0x08, test.Fetch(Logic + 0x0B));
    }

    [Theory]
    [InlineData(0x10, 2)] // the synchronizer
    [InlineData(0x20, 4)] // the filter
    public void LogicFilterDelays(byte filter, int clocks)
    {
        test.Chip.Pin("PC0").SetExternal(false);
        test.Store(Logic + 0x0D, 0x05);
        test.Store(Logic + 0x0F, 0x02);
        test.Store(Logic + 0x0C, (byte)(0x41 | filter));
        test.Store(Logic, 0x01);
        test.Cycles(20);
        test.Chip.Pin("PC0").SetExternal(true);
        long start = test.Cpu.Cycles;
        Assert.Equal(clocks, test.UntilPin("PC3", true) - start);
    }

    [Fact]
    public void LogicLatchSetsAndResets()
    {
        test.Chip.Pin("PA0").SetExternal(false);
        test.Chip.Pin("PC0").SetExternal(false);
        test.Store(Logic + 1, 0x04); // RS
        test.Store(Logic + 9, 0x05);
        test.Store(Logic + 0x0B, 0x02);
        test.Store(Logic + 0x0D, 0x05);
        test.Store(Logic + 0x0F, 0x02);
        test.Store(Logic + 5, 0x03);
        test.Store(Logic + 0x0C, 0x01);
        test.Store(Logic + 8, 0x41);
        test.Store(Logic, 0x01);
        void Pulse(string pin)
        {
            test.Chip.Pin(pin).SetExternal(true);
            test.Cycles(5);
            test.Chip.Pin(pin).SetExternal(false);
            test.Cycles(5);
        }
        Assert.False(test.Chip.Pin("PA3").Level);
        Pulse("PA0");
        Assert.True(test.Chip.Pin("PA3").Level);
        Assert.Equal(1, test.Fetch(Logic + 7));
        Pulse("PC0");
        Assert.False(test.Chip.Pin("PA3").Level);
    }

    [Fact]
    public void LogicToggleFlopDividesItsClock()
    {
        test.Store(Logic + 1, 0x02); // JK, with J and K high
        test.Store(Logic + 0x0B, 0xFF);
        test.Store(Logic + 0x0F, 0xFF);
        test.Store(Logic + 0x0C, 0x01);
        test.Store(Logic + 8, 0x4B); // OSCULP32K
        test.Store(Logic, 0x01);
        test.UntilPin("PA3", false);
        long rise = test.UntilPin("PA3", true);
        Assert.Equal(16e6 / 32768, test.UntilPin("PA3", false) - rise, 1.0);
    }

    [Fact]
    public void LogicTakesTheTimersOutputs()
    {
        test.Store(Logic + 9, 0x0A); // TCA0 WO0
        test.Store(Logic + 0x0B, 0x01); // inverted
        test.Store(Logic + 8, 0x41);
        test.Store(Logic, 0x01);
        test.StoreWord(0xA26, 99);
        test.StoreWord(0xA28, 20);
        test.Store(0xA01, 0x03);
        test.Store(0xA00, 0x01);
        test.UntilPin("PA3", true);
        long fall = test.UntilPin("PA3", false);
        Assert.Equal(20, test.UntilPin("PA3", true) - fall);
    }

    [Fact]
    public void ComparatorEventStartsAConversion()
    {
        test.Chip.Pin("PD2").Volts = 0;
        test.Chip.Pin("PD3").Volts = 1;
        test.Store(Events + 0x10, 0x20);
        test.Store(Events + 0x28, 1);
        test.Store(Comparator, 0x01);
        test.Store(Adc + 9, 1);
        test.Store(Adc, 1);
        test.Cycles(500);
        Assert.Equal(0, test.Fetch(Adc + 0x0B));
        test.Chip.Pin("PD2").Volts = 2;
        test.Cycles(100);
        Assert.Equal(1, test.Fetch(Adc + 0x0B));
    }

    [Fact]
    public void CrcChecksTheFlash()
    {
        // The checksum of an erased flash but for its last word, which is the CRC of what is before it.
        test.Store(Crc, 0x01);
        Assert.Equal(0, test.Fetch(Crc + 2));
        int crc = 0xFFFF;
        var chip = test.Chip;
        int end = chip.Cpu.ProgramBytesLength - 2;
        for (int address = 0; end > address; ++address)
        {
            crc ^= chip.Cpu.ReadProgramByte(address) << 8;
            for (int bit = 0; 8 > bit; ++bit)
            {
                crc = (0 != (crc & 0x8000) ? crc << 1 ^ 0x1021 : crc << 1) & 0xFFFF;
            }
        }
        chip.Cpu.WriteProgramByte(end, (byte)(crc >> 8));
        chip.Cpu.WriteProgramByte(end + 1, (byte)crc);
        test.Store(Crc, 0x01);
        Assert.Equal(2, test.Fetch(Crc + 2));
        Assert.InRange(chip.Cpu.StalledUntil - chip.Cpu.Cycles, 24576 * 3, 24576 * 3 + 3);
    }
}
