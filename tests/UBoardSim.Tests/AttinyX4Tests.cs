// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Core.Assembler;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// The ATtiny24, ATtiny44, and ATtiny84. Reference: ATtiny24A/44A/84A datasheet (Atmel document 8183F): "Pin
/// Configurations", "AVR Memories", "Interrupts" (the vector table), "External Interrupts", "Power Management and Sleep
/// Modes", "8-bit Timer/Counter0 with PWM", "16-bit Timer/Counter1", "Analog Comparator", and "Analog to Digital
/// Converter".
/// </summary>
public class AttinyX4Tests
{
    // Data-space addresses (I/O address + 0x20)
    private const int PINA = 0x39, DDRA = 0x3A, PORTA = 0x3B, PINB = 0x36, DDRB = 0x37, PORTB = 0x38, PCMSK0 = 0x32,
        PCMSK1 = 0x40, GIFR = 0x5A, TCCR0A = 0x50, TCCR0B = 0x53, OCR0A = 0x56, TCCR1A = 0x4F, TCCR1B = 0x4E,
        OCR1A = 0x4A, ICR1 = 0x44, TIFR1 = 0x2B, ADMUX = 0x27, ADCSRA = 0x26, ADCSRB = 0x23, ADCL = 0x24, ADCH = 0x25,
        ACSR = 0x28, PRR = 0x20, SPL = 0x5D;

    private static readonly PartLibrary Library = PartLibrary.Builtin();

    private static AttinyX4Chip Chip(string source = "loop: rjmp loop", AvrChipConfig? config = null)
    {
        var chip = new AttinyX4Chip(config);
        var result = AvrAssembler.Assemble(source);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        chip.LoadProgram(result.ToBinary());
        return chip;
    }

    /// <summary>The fraction of the next <paramref name="cycles"/> cycles that pin <paramref name="pin"/> is high.</summary>
    private static double HighFraction(AvrBoard chip, int pin, int cycles)
    {
        long high = 0, start = chip.Cpu.Cycles, last = start;
        while (chip.Cpu.Cycles < start + cycles)
        {
            bool level = PinState.High == chip.GetPinState(pin);
            chip.Step();
            if (level)
            {
                high += chip.Cpu.Cycles - last;
            }
            last = chip.Cpu.Cycles;
        }
        return (double)high / (last - start);
    }

    /// <summary>Converts the ADC input that <paramref name="admux"/> selects (prescaler 128) and returns ADCH:ADCL.</summary>
    private static int Convert(AvrBoard chip, byte admux, byte adcsrb = 0)
    {
        chip.Cpu.WriteData(ADCSRB, adcsrb);
        chip.Cpu.WriteData(ADMUX, admux);
        chip.Cpu.WriteData(ADCSRA, 0xC7);
        chip.RunCycles(26 * 128);
        Assert.Equal(0, chip.Cpu.Data[ADCSRA] & 0x40);
        return chip.Cpu.ReadData(ADCL) | (chip.Cpu.ReadData(ADCH) << 8);
    }

    [Fact(DisplayName = "ATtiny24/44/84: memory sizes, signatures, reset time-out, and pins D0 to D10 in the clockwise mapping")]
    public void Memories()
    {
        var tiny84 = new AttinyX4Chip();
        Assert.Equal("ATtiny84", tiny84.Name);
        Assert.Equal(8192, tiny84.Cpu.ProgramBytesLength);
        Assert.Equal(0x60 + 512, tiny84.Cpu.Data.Length);
        Assert.Equal(512, tiny84.Chip.Eeprom.Size);
        Assert.Equal([0x1E, 0x93, 0x0C], tiny84.Fuses.Signature);
        Assert.Equal(14 + 64 * 8000, tiny84.ResetTimeout);
        Assert.Equal(12, tiny84.HeaderPinCount); // D11 is PB3, RESET
        Assert.Equal(8, tiny84.AnalogPinCount);
        Assert.Empty(tiny84.AnalogOnlyInputs);
        Assert.Equal("A5", tiny84.AnalogInputOf("D5"));
        Assert.Equal("D1", tiny84.AnalogInputOf("D1")); // AIN0
        Assert.Null(tiny84.AnalogInputOf("D8"));
        Assert.Equal((PORTB, 2), (tiny84.PortPin(8).Port.PortConfig.PORT, tiny84.PortPin(8).Bit));
        Assert.Equal((PORTB, 0), (tiny84.PortPin(10).Port.PortConfig.PORT, tiny84.PortPin(10).Bit));

        var tiny44 = new AttinyX4Chip(AvrChipConfigs.Attiny44);
        Assert.Equal(4096, tiny44.Cpu.ProgramBytesLength);
        Assert.Equal(0x60 + 256, tiny44.Cpu.Data.Length);
        Assert.Equal([0x1E, 0x92, 0x07], tiny44.Fuses.Signature);
        var tiny24 = new AttinyX4Chip(AvrChipConfigs.Attiny24);
        Assert.Equal(2048, tiny24.Cpu.ProgramBytesLength);
        Assert.Equal(128, tiny24.Chip.Eeprom.Size);
        Assert.Equal([0x1E, 0x91, 0x0B], tiny24.Fuses.Signature);
    }

    [Fact(DisplayName = "ATtiny84: ports A and B drive and read their pins; port B has PB0 to PB3 only")]
    public void Ports()
    {
        var chip = Chip();
        chip.Cpu.WriteData(DDRA, 0xF0);
        chip.Cpu.WriteData(PORTA, 0xA5);
        Assert.Equal(PinState.High, chip.GetPinState(7));
        Assert.Equal(PinState.Low, chip.GetPinState(6));
        Assert.Equal(PinState.InputPullUp, chip.GetPinState(0));
        chip.SetPin(1, true);
        Assert.Equal(0xA7, chip.Cpu.Data[PINA]); // PA0 and PA2 pulled up, PA1 applied
        chip.Cpu.WriteData(DDRB, 0xFF);
        chip.Cpu.WriteData(PORTB, 0xFF);
        Assert.Equal(0x07, chip.Cpu.ReadData(DDRB)); // DDB3 reads 0: PB3 is RESET
        Assert.Equal(PinState.High, chip.GetPinState(8)); // D8 is PB2
    }

    [Fact(DisplayName = "ATtiny84: Timer/Counter0 and Timer/Counter1 overflow and compare interrupts run their vectors (word addresses 11 and 6)")]
    public void TimerVectors()
    {
        var chip = Chip("""
                  rjmp start
                  .org 0x0C
                  rjmp compare1       ; vector 7: TIM1_COMPA
                  .org 0x16
                  rjmp overflow0      ; vector 12: TIM0_OVF
                  .org 0x22
            start:
                  clr r20
                  clr r21
                  ldi r16, 0x01
                  out 0x39, r16       ; TIMSK0: TOIE0
                  out 0x33, r16       ; TCCR0B: no prescaling
                  ldi r16, 0x03
                  out 0x2B, r16       ; OCR1AH
                  ldi r16, 0xE7
                  out 0x2A, r16       ; OCR1AL: 999
                  ldi r16, 0x02
                  out 0x0C, r16       ; TIMSK1: OCIE1A
                  ldi r16, 0x09
                  out 0x2E, r16       ; TCCR1B: CTC (WGM12), no prescaling
                  sei
            loop: rjmp loop
            overflow0:
                  inc r20
                  reti
            compare1:
                  inc r21
                  reti
            """);
        chip.RunCycles(10_100);
        Assert.Equal(39, chip.Cpu.Data[20]); // every 256 cycles
        Assert.Equal(10, chip.Cpu.Data[21]); // every 1000 cycles
    }

    [Fact(DisplayName = "ATtiny84: fast PWM on OC0A (PB2) and OC1A (PA6), and Timer/Counter1 input capture from ICP1 (PA7) and from the analog comparator")]
    public void PwmAndCapture()
    {
        var chip = Chip();
        chip.Cpu.WriteData(DDRB, 0x04);
        chip.Cpu.WriteData(DDRA, 0x40);
        chip.Cpu.WriteData(OCR0A, 63);
        chip.Cpu.WriteData(TCCR0A, 0x83); // COM0A1, fast PWM
        chip.Cpu.WriteData(TCCR0B, 0x01);
        chip.Cpu.WriteData(OCR1A + 1, 0);
        chip.Cpu.WriteData(OCR1A, 191);
        chip.Cpu.WriteData(TCCR1A, 0x81); // COM1A1, WGM10: 8-bit fast PWM with WGM12
        chip.Cpu.WriteData(TCCR1B, 0x09);
        chip.RunCycles(512);
        Assert.InRange(HighFraction(chip, 8, 256 * 8), 0.24, 0.26);
        Assert.InRange(HighFraction(chip, 6, 256 * 8), 0.74, 0.76);

        // Input capture on ICP1's rising edge (ICES1), then from the comparator output (ACIC).
        var capture = Chip();
        capture.Cpu.WriteData(TCCR1B, 0x41); // ICES1, no prescaling
        capture.RunCycles(300);
        capture.SetPin(7, true);
        capture.RunCycles(4); // ICP1's synchronizer: the edge reaches the capture unit 3 cycles later
        Assert.Equal(0x20, capture.Cpu.Data[TIFR1] & 0x20);
        int first = capture.Cpu.ReadData(ICR1) | (capture.Cpu.ReadData(ICR1 + 1) << 8);
        Assert.InRange(first, 290, 310);
        capture.Cpu.WriteData(TIFR1, 0x20);
        capture.SetAnalogVoltage("D2", 2.0); // AIN1
        capture.Cpu.WriteData(ACSR, 0x04); // ACIC
        capture.RunCycles(200);
        capture.SetAnalogVoltage("D1", 3.0); // AIN0 above AIN1: ACO rises
        capture.RunCycles(4); // the comparator output synchronizer
        Assert.Equal(0x20, capture.Cpu.Data[ACSR] & 0x20);
        Assert.Equal(0x20, capture.Cpu.Data[TIFR1] & 0x20);
        // AIN0 is also ADC1: the ADC reads the voltage set on it.
        Assert.Equal(614, Convert(capture, 0x01));
    }

    [Fact(DisplayName = "ATtiny84: pin change interrupts 0 (port A) and 1 (port B) set PCIF0 and PCIF1 and run their own vectors")]
    public void PinChanges()
    {
        var chip = Chip("""
                  rjmp start
                  .org 0x04
                  rjmp pcint0
                  rjmp pcint1
                  .org 0x22
            start:
                  clr r20
                  clr r21
                  ldi r16, 0x01
                  out 0x12, r16       ; PCMSK0: PCINT0 (PA0)
                  out 0x20, r16       ; PCMSK1: PCINT8 (PB0)
                  ldi r16, 0x30
                  out 0x3B, r16       ; GIMSK: PCIE1 and PCIE0
                  sei
            loop: rjmp loop
            pcint0:
                  inc r20
                  reti
            pcint1:
                  inc r21
                  reti
            """);
        chip.RunCycles(100);
        chip.SetPin(0, true); // D0: PA0
        chip.RunCycles(100);
        Assert.Equal((1, 0), (chip.Cpu.Data[20], chip.Cpu.Data[21]));
        chip.SetPin(10, true); // D10: PB0
        chip.RunCycles(100);
        Assert.Equal((1, 1), (chip.Cpu.Data[20], chip.Cpu.Data[21]));

        var flags = Chip();
        flags.Cpu.WriteData(PCMSK0, 0x01);
        flags.Cpu.WriteData(PCMSK1, 0x01);
        flags.SetPin(0, true);
        flags.SetPin(10, true);
        Assert.Equal(0x30, flags.Cpu.Data[GIFR]);
        flags.Cpu.WriteData(GIFR, 0x10);
        Assert.Equal(0x20, flags.Cpu.Data[GIFR]);
    }

    [Fact(DisplayName = "ATtiny84: the ADC's eight inputs, ADLAR in ADCSRB, MUX5:0's 0 V, 1.1 V, temperature sensor, and differential pairs (reversed with MUX5)")]
    public void Adc()
    {
        var chip = Chip();
        chip.SetAnalogVoltage("A7", 2.5);
        Assert.Equal(512, Convert(chip, 0x07));
        Assert.Equal(512 << 6, Convert(chip, 0x07, 0x10)); // ADLAR (ADCSRB bit 4)
        chip.SetAnalogVoltage("A7", 0.55);
        Assert.Equal(512, Convert(chip, 0x87)); // REFS1:0 = 10: 1.1 V
        Assert.Equal(0, Convert(chip, 0x20));
        Assert.Equal(225, Convert(chip, 0x21)); // 1.1 V with VCC: 1024 * 1.1 / 5
        Assert.Equal(300, Convert(chip, 0xA2)); // ADC8, the temperature sensor, with 1.1 V
        chip.SetAnalogVoltage("A0", 2.0);
        chip.SetAnalogVoltage("A1", 1.5);
        Assert.Equal(102, Convert(chip, 0x08)); // ADC0 - ADC1, gain 1
        Assert.Equal(0, Convert(chip, 0x28)); // ADC1 - ADC0: negative, unipolar
        Assert.Equal(-52 & 0x3FF, Convert(chip, 0x28, 0x80)); // bipolar (BIN)
        chip.SetAnalogVoltage("A1", 1.95);
        Assert.Equal(204, Convert(chip, 0x09)); // gain 20
    }

    [Fact(DisplayName = "ATtiny84: SM1:0 = 11 is standby, which stops Timer/Counter0, and stopping Timer/Counter0 with PRR leaves SPL writable")]
    public void StandbyAndPrr()
    {
        var chip = Chip("""
                  ldi r16, 0x01
                  out 0x33, r16       ; TCCR0B: no prescaling
                  ldi r16, 0x38
                  out 0x35, r16       ; MCUCR: SE, SM1:0 = 11
            loop: sleep
                  rjmp loop
            """);
        chip.RunCycles(100);
        Assert.True(chip.Cpu.Sleeping);
        byte count = chip.Cpu.ReadData(0x52);
        chip.RunCycles(1000);
        Assert.Equal(count, chip.Cpu.ReadData(0x52));

        var prr = Chip();
        prr.Cpu.WriteData(PRR, 0x04); // PRTIM0
        prr.Cpu.WriteData(SPL, 0x40);
        Assert.Equal(0x40, prr.Cpu.Data[SPL]);
    }

    [Fact(DisplayName = "ATtiny84 chip: its pins are the 14-pin DIP's; on the breadboard it runs, PB2 (D8) drives an output, and the ADC reads PA0")]
    public void OnTheBreadboard()
    {
        var definition = Library.Definition(BoardKinds.Attiny84);
        Assert.Equal(14, definition.Pins.Count);
        Assert.Equal((0, 3), (definition.Pin("VCC").X, definition.Pin("VCC").Y));
        Assert.Equal((3, 3), (definition.Pin("RESET").X, definition.Pin("RESET").Y));
        Assert.Equal((1, 0), (definition.Pin("PA0").X, definition.Pin("PA0").Y));
        Assert.Equal((0, 0), (definition.Pin("GND").X, definition.Pin("GND").Y));
        Assert.Equal("PB2", AttinyX4Chip.PortPinName("D8"));

        // VCC (pin 1) f11, RESET (pin 4) f14, PB2 (pin 5) f15; PA0 (pin 13) e12, GND (pin 14) e11.
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "bb", Type = "breadboard-830" });
        project.Parts.Add(new PartInstance { Id = "uno", Type = "arduino-uno-r3", X = 0, Y = 20 });
        project.Parts.Add(new PartInstance { Id = "chip", Type = BoardKinds.Attiny84, X = 10, Y = 4 });
        project.Wires.Add(new Wire { From = "bb.j11", To = "uno.5V" });
        project.Wires.Add(new Wire { From = "bb.a11", To = "uno.GND1" });
        project.Wires.Add(new Wire { From = "bb.a12", To = "uno.3V3" });
        var simulation = new CircuitSimulation(project, Library);
        Assert.Empty(simulation.Warnings);
        var chip = simulation.Boards["chip"];
        Assert.IsType<AttinyX4Chip>(chip);
        simulation.Board!.LoadProgram(AvrAssembler.Assemble("loop: rjmp loop").ToBinary());
        chip.LoadProgram(AvrAssembler.Assemble("""
                  sbi 0x17, 2         ; DDRB: PB2 an output
                  sbi 0x18, 2         ; PORTB: PB2 high
                  ldi r16, 0xC7
                  out 0x06, r16       ; ADCSRA: convert ADC0 (PA0) with VCC
            loop: rjmp loop
            """).ToBinary());
        simulation.PowerOn();
        simulation.RunMilliseconds(70);
        Assert.Equal(5.0, simulation.Volts(new PinRef("chip", "PB2")), 1);
        int adc = chip.Cpu.ReadData(ADCL) | (chip.Cpu.ReadData(ADCH) << 8);
        Assert.Equal((int)(3.3 / 5 * 1024), adc);
    }

    [Fact(DisplayName = "DWDR without a debugger: reads 0xFF and ignores writes on the ATtiny84 and ATtiny24, as an ATtiny84A measured")]
    public void DebugWireDataRegister()
    {
        const int DWDR = 0x47;
        var chip = Chip();
        Assert.Equal(0xFF, chip.Cpu.ReadData(DWDR));
        chip.Cpu.WriteData(DWDR, 0x5A);
        Assert.Equal(0xFF, chip.Cpu.ReadData(DWDR));
        var tiny24 = Chip(config: AvrChipConfigs.Attiny24);
        tiny24.Cpu.WriteData(DWDR, 0x5A);
        Assert.Equal(0xFF, tiny24.Cpu.ReadData(DWDR));
    }
}
