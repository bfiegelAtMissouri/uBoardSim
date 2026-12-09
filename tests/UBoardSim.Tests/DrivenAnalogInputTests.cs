// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Core.Boards;

namespace UBoardSim.Tests;

/// <summary>
/// An analog input pin that the program makes an output: the ADC converts, and the analog comparator compares, the
/// level the pin drives, as the pin's voltage is that level. Reference: ATmega328P datasheet sections "I/O-Ports"
/// (the pin driver) and "Analog-to-Digital Converter" (the input multiplexer reads the pin).
/// </summary>
public class DrivenAnalogInputTests
{
    private const int ADCL = 0x78, ADCH = 0x79, ADCSRA = 0x7A, ADCSRB = 0x7B, ADMUX = 0x7C;
    private const int DDRC = 0x27, PORTC = 0x28, DDRD = 0x2A, PORTD = 0x2B, ACSR = 0x50;
    private const byte ACO = 0x20, ACI = 0x10, ACBG = 0x40, ACME = 0x40;

    private static int Convert(AvrBoard board, byte admux)
    {
        board.Cpu.WriteData(ADMUX, admux);
        board.Cpu.WriteData(ADCSRA, 0xC7); // ADEN, ADSC, prescaler 128
        board.RunCycles(25 * 128 + 10);
        return board.Cpu.Data[ADCL] | (board.Cpu.Data[ADCH] << 8);
    }

    [Fact(DisplayName = "Driven analog input: A0 as an output converts as 0 V or 5 V; as an input, the applied voltage again")]
    public void AdcReadsOutputLevel()
    {
        var uno = new ArduinoUno();
        uno.SetAnalogVoltage("A0", 2.5);
        Assert.Equal(512, Convert(uno, 0x40)); // AVCC reference, ADC0
        uno.Cpu.WriteData(PORTC, 0x01);
        uno.Cpu.WriteData(DDRC, 0x01);
        Assert.Equal(1023, Convert(uno, 0x40));
        uno.Cpu.WriteData(PORTC, 0x00);
        Assert.Equal(0, Convert(uno, 0x40));
        uno.Cpu.WriteData(DDRC, 0x00);
        Assert.Equal(512, Convert(uno, 0x40));
    }

    [Fact(DisplayName = "Driven analog input: the driven level follows the supply voltage")]
    public void DrivenLevelIsSupply()
    {
        var uno = new ArduinoUno();
        uno.Cpu.WriteData(PORTC, 0x01);
        uno.Cpu.WriteData(DDRC, 0x01);
        uno.SupplyVolts = 4.5; // above the BOD level; AVCC stays the board's 5 V
        Assert.Equal(921, Convert(uno, 0x40)); // 4.5 / 5 * 1024
    }

    [Fact(DisplayName = "Driven analog input: the comparator sees AIN1 (D7) driven low and high, and sets ACI on the change")]
    public void ComparatorReadsOutputLevel()
    {
        var uno = new ArduinoUno();
        uno.Cpu.WriteData(ACSR, ACBG); // bandgap (1.1 V) against AIN1, toggle mode
        uno.Cpu.WriteData(DDRD, 0x80);
        uno.RunCycles(8); // the comparator's propagation delay and output synchronizer (6 cycles to rise, 4 to fall)
        Assert.Equal(ACO, uno.Cpu.Data[ACSR] & ACO); // AIN1 driven low
        uno.Cpu.WriteData(ACSR, ACBG | ACI);
        uno.Cpu.WriteData(PORTD, 0x80);
        uno.RunCycles(8); // the comparator's propagation delay and output synchronizer (6 cycles to rise, 4 to fall)
        Assert.Equal(0, uno.Cpu.Data[ACSR] & ACO); // AIN1 driven to 5 V
        Assert.Equal(ACI, uno.Cpu.Data[ACSR] & ACI);
    }

    [Fact(DisplayName = "Driven analog input: with ACME, the comparator's negative input is A0's driven level")]
    public void ComparatorMultiplexerReadsOutputLevel()
    {
        var uno = new ArduinoUno();
        uno.Cpu.WriteData(ADCSRB, ACME);
        uno.Cpu.WriteData(ADMUX, 0x00); // ADC0
        uno.Cpu.WriteData(ACSR, ACBG);
        uno.Cpu.WriteData(PORTC, 0x01);
        uno.Cpu.WriteData(DDRC, 0x01);
        uno.RunCycles(8); // the comparator's propagation delay and output synchronizer (6 cycles to rise, 4 to fall)
        Assert.Equal(0, uno.Cpu.Data[ACSR] & ACO);
        uno.Cpu.WriteData(PORTC, 0x00);
        uno.RunCycles(8); // the comparator's propagation delay and output synchronizer (6 cycles to rise, 4 to fall)
        Assert.Equal(ACO, uno.Cpu.Data[ACSR] & ACO);
    }
}
