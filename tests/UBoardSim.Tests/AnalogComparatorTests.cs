// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;
using UBoardSim.Core.Assembler;
using UBoardSim.Core.Boards;

namespace UBoardSim.Tests;

/// <summary>
/// The analog comparator on the Uno: AIN0 is D6 and AIN1 is D7. Reference: ATmega328P datasheet section "AC - Analog
/// Comparator" (the multiplexed input table and the ACSR, ADCSRB, and DIDR1 descriptions).
/// </summary>
public class AnalogComparatorTests
{
    private const int ACSR = 0x50, ADCSRA = 0x7A, ADCSRB = 0x7B, ADMUX = 0x7C, DIDR0 = 0x7E, DIDR1 = 0x7F;
    private const int TIFR1 = 0x36, TCCR1B = 0x81, ICR1 = 0x86, ICR1H = 0x87, TCNT1 = 0x84, TCNT1H = 0x85;
    private const byte ACD = 0x80, ACBG = 0x40, ACO = 0x20, ACI = 0x10, ACIE = 0x08, ACIC = 0x04;
    private const byte ADEN = 0x80, ACME = 0x40, ICF1 = 0x20;
    private const int ComparatorVector = 0x2E;

    private static ArduinoUno Uno(double ain0, double ain1)
    {
        var uno = new ArduinoUno();
        uno.SetAnalogVoltage("D6", ain0);
        uno.SetAnalogVoltage("D7", ain1);
        Settle(uno);
        uno.Cpu.WriteData(ACSR, ACI); // setting the inputs one at a time can change the output
        return uno;
    }

    /// <summary>The cycles at 16 MHz from a change of the comparison to ACO: the analog propagation delay and the
    /// output synchronizer, 6 for a rising output and 4 for a falling one, as an Arduino Uno measured them.</summary>
    private const int RisingCycles = 6, FallingCycles = 4;

    /// <summary>Runs long enough for a change of the comparison to reach ACO.</summary>
    private static void Settle(ArduinoUno uno) => uno.RunCycles(RisingCycles + 2);

    [Fact(DisplayName = "Analog comparator: ACO is 1 while AIN0 (D6) is higher than AIN1 (D7)")]
    public void OutputFollowsInputs()
    {
        var uno = Uno(2.0, 1.0);
        Assert.Equal(ACO, uno.Cpu.Data[ACSR] & ACO);
        uno.SetAnalogVoltage("D6", 0.5);
        Settle(uno);
        Assert.Equal(0, uno.Cpu.Data[ACSR] & ACO);
        uno.SetAnalogVoltage("D7", 0.4);
        Settle(uno);
        Assert.Equal(ACO, uno.Cpu.Data[ACSR] & ACO);
        uno.SetAnalogVoltage("D7", 0.5); // equal: the positive input is not higher
        Settle(uno);
        Assert.Equal(0, uno.Cpu.Data[ACSR] & ACO);
    }

    [Fact(DisplayName = "Analog comparator: ACO rises 6 cycles and falls 4 cycles after the inputs change, as an Arduino Uno measured, and a change undone within the cycle is not seen")]
    public void OutputSynchronizer()
    {
        var uno = Uno(1.0, 2.0);
        long start = uno.Cpu.Cycles;
        uno.SetAnalogVoltage("D6", 3.0);
        uno.RunCycles(RisingCycles - 1);
        Assert.Equal(start + RisingCycles - 1, uno.Cpu.Cycles);
        Assert.Equal(0, uno.Cpu.Data[ACSR] & ACO);
        uno.RunCycles(1);
        Assert.Equal(ACO, uno.Cpu.Data[ACSR] & ACO);

        uno.SetAnalogVoltage("D6", 1.0);
        uno.RunCycles(FallingCycles - 1);
        Assert.Equal(ACO, uno.Cpu.Data[ACSR] & ACO);
        uno.RunCycles(1);
        Assert.Equal(0, uno.Cpu.Data[ACSR] & ACO);

        uno.SetAnalogVoltage("D6", 3.0);
        uno.RunCycles(10);
        uno.Cpu.WriteData(ACSR, ACI);
        uno.SetAnalogVoltage("D6", 1.0);
        uno.SetAnalogVoltage("D6", 3.0);
        uno.RunCycles(10);
        Assert.Equal(ACO, uno.Cpu.Data[ACSR] & (ACO | ACI));
    }

    [Fact(DisplayName = "Analog comparator: ACBG replaces AIN0 with the 1.1 V bandgap")]
    public void Bandgap()
    {
        var uno = Uno(0, 1.0);
        Assert.Equal(0, uno.Cpu.Data[ACSR] & ACO);
        uno.Cpu.WriteData(ACSR, ACBG);
        Settle(uno);
        Assert.Equal(ACO, uno.Cpu.Data[ACSR] & ACO);
        uno.SetAnalogVoltage("D7", 1.2);
        Settle(uno);
        Assert.Equal(0, uno.Cpu.Data[ACSR] & ACO);
    }

    [Fact(DisplayName = "Analog comparator: with ACME set and ADEN clear, the ADC input that MUX2:0 selects is the negative input")]
    public void MultiplexedNegativeInput()
    {
        var uno = Uno(2.0, 3.0);
        uno.SetAnalogVoltage("A2", 1.0);
        Settle(uno);
        Assert.Equal(0, uno.Cpu.Data[ACSR] & ACO);
        uno.Cpu.WriteData(ADMUX, 0x02); // ADC2 (A2)
        uno.Cpu.WriteData(ADCSRB, ACME);
        Settle(uno);
        Assert.Equal(ACO, uno.Cpu.Data[ACSR] & ACO); // 2.0 V against A2, 1.0 V
        uno.SetAnalogVoltage("A2", 2.5);
        Settle(uno);
        Assert.Equal(0, uno.Cpu.Data[ACSR] & ACO);
        uno.SetAnalogVoltage("A2", 1.0);
        uno.Cpu.WriteData(ADCSRA, ADEN); // the ADC enabled: AIN1 again
        Settle(uno);
        Assert.Equal(0, uno.Cpu.Data[ACSR] & ACO);
        uno.Cpu.WriteData(ADCSRA, 0);
        Settle(uno);
        Assert.Equal(ACO, uno.Cpu.Data[ACSR] & ACO);
        uno.SetAnalogVoltage("A3", 2.5);
        uno.Cpu.WriteData(ADMUX, 0x03); // ADC3 (A3), 2.5 V
        Settle(uno);
        Assert.Equal(0, uno.Cpu.Data[ACSR] & ACO);
    }

    [Theory(DisplayName = "Analog comparator: ACIS1:0 selects which output change sets ACI")]
    [InlineData(0, true, true)] // toggle
    [InlineData(1, false, false)] // reserved
    [InlineData(2, false, true)] // falling edge
    [InlineData(3, true, false)] // rising edge
    public void InterruptModes(int acis, bool onRising, bool onFalling)
    {
        var uno = Uno(1.0, 2.0);
        uno.Cpu.WriteData(ACSR, (byte)acis);
        uno.SetAnalogVoltage("D6", 3.0); // rising
        Settle(uno);
        Assert.Equal(onRising ? ACI : 0, uno.Cpu.Data[ACSR] & ACI);
        uno.Cpu.WriteData(ACSR, (byte)(ACI | acis));
        Settle(uno);
        Assert.Equal(0, uno.Cpu.Data[ACSR] & ACI);
        uno.SetAnalogVoltage("D6", 1.0); // falling
        Settle(uno);
        Assert.Equal(onFalling ? ACI : 0, uno.Cpu.Data[ACSR] & ACI);
    }

    [Fact(DisplayName = "Analog comparator: ACI is cleared by writing 1 and kept by writing 0; ACO is read only; ACIE requests the interrupt")]
    public void FlagAndInterrupt()
    {
        var uno = Uno(1.0, 2.0);
        uno.SetAnalogVoltage("D6", 3.0);
        Settle(uno);
        Assert.Equal(ACO | ACI, uno.Cpu.Data[ACSR]);
        Assert.Equal(-1, uno.Cpu.NextInterrupt);
        uno.Cpu.WriteData(ACSR, ACIE);
        Settle(uno);
        Assert.Equal(ACO | ACI | ACIE, uno.Cpu.Data[ACSR]);
        Assert.Equal(ComparatorVector, uno.Cpu.NextInterrupt);
        uno.Cpu.WriteData(ACSR, ACI | ACIE);
        Settle(uno);
        Assert.Equal(ACO | ACIE, uno.Cpu.Data[ACSR]);
        Assert.Equal(-1, uno.Cpu.NextInterrupt);
        uno.Cpu.WriteData(ACSR, 0);
        Settle(uno);
        Assert.Equal(ACO, uno.Cpu.Data[ACSR]); // writing 0 to ACO does not clear it
    }

    [Fact(DisplayName = "Analog comparator: while ACD is set, ACO reads 0 and an input change sets nothing")]
    public void Disabled()
    {
        var uno = Uno(1.0, 2.0);
        uno.Cpu.WriteData(ACSR, ACD);
        uno.SetAnalogVoltage("D6", 3.0);
        Settle(uno);
        Assert.Equal(ACD, uno.Cpu.Data[ACSR]);
        uno.Cpu.WriteData(ACSR, 0);
        Settle(uno);
        Assert.Equal(ACO | ACI, uno.Cpu.Data[ACSR]); // powered on again: the output changes
    }

    /// <summary>ACSR after setting ACD in mode <paramref name="acis"/> and after clearing it again, with ACO 1 before
    /// (AIN0 above AIN1) or 0, ACI cleared before each change.</summary>
    private static (byte Off, byte On) ToggleAcd(byte acis, bool outputHigh)
    {
        var uno = outputHigh ? Uno(3.0, 2.0) : Uno(1.0, 2.0);
        uno.Cpu.WriteData(ACSR, (byte)(acis | ACI));
        uno.Cpu.WriteData(ACSR, (byte)(ACD | acis));
        Settle(uno);
        byte off = uno.Cpu.Data[ACSR];
        uno.Cpu.WriteData(ACSR, (byte)(ACD | acis | ACI));
        uno.Cpu.WriteData(ACSR, acis);
        Settle(uno);
        return (off, uno.Cpu.Data[ACSR]);
    }

    // Measured on an ATmega2560 with tests/Sketches/HardwareProbe: ACD forces ACO to 0, and that change, and the change
    // back, set ACI as ACIS1:0 selects; with ACO already 0, nothing is set.
    [Theory(DisplayName = "Analog comparator (measured): setting ACD with ACO 1 is a falling edge, clearing it a rising edge")]
    [InlineData(0x00, true, ACD | ACI, ACO | ACI)] // toggle: both
    [InlineData(0x02, true, ACD | ACI, ACO)] // falling edge: on setting ACD
    [InlineData(0x03, true, ACD, ACO | ACI)] // rising edge: on clearing ACD
    [InlineData(0x00, false, ACD, 0)] // ACO already 0: no edge
    public void AcdEdges(byte acis, bool outputHigh, int off, int on)
    {
        var (offValue, onValue) = ToggleAcd(acis, outputHigh);
        Assert.Equal(off | acis, offValue);
        Assert.Equal(on | acis, onValue);
    }

    [Theory(DisplayName = "Analog comparator (measured): changing ACIS1:0 sets no flag")]
    [InlineData(0x00, 0x02)]
    [InlineData(0x00, 0x03)]
    [InlineData(0x02, 0x00)]
    [InlineData(0x02, 0x03)]
    [InlineData(0x03, 0x00)]
    [InlineData(0x03, 0x02)]
    public void AcisChangeSetsNothing(byte from, byte to)
    {
        foreach (var uno in new[] { Uno(3.0, 2.0), Uno(1.0, 2.0) })
        {
            uno.Cpu.WriteData(ACSR, (byte)(from | ACI));
            uno.Cpu.WriteData(ACSR, to);
            Settle(uno);
            Assert.Equal(0, uno.Cpu.Data[ACSR] & ACI);
        }
    }

    [Fact(DisplayName = "Analog comparator: with ACIC set, an output edge triggers Timer1 input capture")]
    public void InputCapture()
    {
        var uno = Uno(1.0, 2.0);
        uno.Cpu.WriteData(TCCR1B, 0x41); // ICES1, no prescaling
        uno.Cpu.WriteData(ACSR, ACIC);
        uno.RunCycles(300);
        Assert.Equal(0, uno.Cpu.Data[TIFR1] & ICF1);
        int count = uno.Cpu.ReadData(TCNT1) | (uno.Cpu.ReadData(TCNT1H) << 8);
        uno.SetAnalogVoltage("D6", 3.0);
        Settle(uno);
        Assert.Equal(ICF1, uno.Cpu.Data[TIFR1] & ICF1);
        Assert.Equal(count + RisingCycles, uno.Cpu.ReadData(ICR1) | (uno.Cpu.ReadData(ICR1H) << 8));
    }

    [Fact(DisplayName = "Analog comparator: an edge does not trigger input capture with ACIC clear")]
    public void NoCaptureWithoutAcic()
    {
        var uno = Uno(1.0, 2.0);
        uno.Cpu.WriteData(TCCR1B, 0x41);
        uno.SetAnalogVoltage("D6", 3.0);
        Settle(uno);
        Assert.Equal(0, uno.Cpu.Data[TIFR1] & ICF1);
    }

    [Fact(DisplayName = "DIDR1 and DIDR0: a disabled digital input buffer makes the PIN bit read 0")]
    public void DigitalInputDisable()
    {
        var uno = new ArduinoUno();
        IBoard board = uno;
        board.Pin("D6").Apply(true);
        board.Pin("D7").Apply(true);
        board.Pin("A3").Apply(true);
        Assert.Equal(0xC0, uno.Cpu.Data[0x29] & 0xC0); // PIND
        uno.Cpu.WriteData(DIDR1, 0x01); // AIN0D
        Settle(uno);
        Assert.Equal(0x80, uno.Cpu.Data[0x29] & 0xC0);
        uno.Cpu.WriteData(DIDR1, 0x02); // AIN1D
        Settle(uno);
        Assert.Equal(0x40, uno.Cpu.Data[0x29] & 0xC0);
        Assert.Equal(0x08, uno.Cpu.Data[0x26] & 0x08); // PINC3
        uno.Cpu.WriteData(DIDR0, 0x08); // ADC3D
        Settle(uno);
        Assert.Equal(0, uno.Cpu.Data[0x26] & 0x08);
        uno.Cpu.WriteData(DIDR0, 0);
        Settle(uno);
        Assert.Equal(0x08, uno.Cpu.Data[0x26] & 0x08);
    }

    [Fact(DisplayName = "Analog comparator: after a reset, ACO shows the inputs and ACI is clear")]
    public void AfterReset()
    {
        var uno = Uno(3.0, 1.0);
        uno.PressReset();
        Assert.Equal(ACO, uno.Cpu.Data[ACSR]);
    }

    [Fact(DisplayName = "Analog comparator: a program's interrupt handler runs on a rising output edge")]
    public void ProgramInterrupt()
    {
        var uno = new ArduinoUno();
        var result = AvrAssembler.Assemble("""
              rjmp start
              .org 0x5C           ; the analog comparator vector, word address 0x2E
              rjmp comparator
        start:
              ldi r16, 0x0B       ; ACIE, ACIS1:0 = 3 (rising edge)
              out 0x30, r16       ; ACSR
              clr r20
              sei
        idle:
              rjmp idle
        comparator:
              inc r20
              reti
        """);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        uno.LoadProgram(result.ToBinary());
        uno.SetAnalogVoltage("D7", 2.0);
        uno.RunCycles(100);
        uno.SetAnalogVoltage("D6", 3.0);
        uno.RunCycles(100);
        uno.SetAnalogVoltage("D6", 1.0);
        uno.RunCycles(100);
        Assert.Equal(1, uno.Cpu.Data[20]);
        Assert.Equal(0, uno.Cpu.Data[ACSR] & ACI); // cleared when the handler was entered
    }

    [Fact(DisplayName = "Arduino Uno: SetAnalogVoltage rejects pins that are not analog inputs")]
    public void RejectsOtherPins()
    {
        IBoard board = new ArduinoUno();
        Assert.Throws<ArgumentException>(() => board.SetAnalogVoltage("D5", 1.0));
    }
}
