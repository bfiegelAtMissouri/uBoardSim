// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Core.Assembler;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// The ATtiny2313A and ATtiny4313. Reference: ATtiny2313A/4313 datasheet (Atmel document 8246B): "Pin
/// Configurations", "AVR Memories", "Interrupts" (the vector table), "External Interrupts", "Power Management and Sleep
/// Modes", "8-bit Timer/Counter0 with PWM", "16-bit Timer/Counter1", "USART", "Analog Comparator", and "EEPROM Data
/// Memory".
/// </summary>
public class AttinyX313Tests
{
    // Data-space addresses (I/O address + 0x20)
    private const int PINA = 0x39, DDRA = 0x3A, PORTA = 0x3B, PINB = 0x36, PORTB = 0x38, PIND = 0x30, PORTD = 0x32,
        MCUCR = 0x55, GIFR = 0x5A, TIMSK = 0x59, TIFR = 0x58, TCCR0B = 0x53, TCCR1B = 0x4E, ACSR = 0x28, DIDR = 0x21,
        EECR = 0x3C, EEDR = 0x3D, EEAR = 0x3E, PRR = 0x26, UCSRB = 0x2A, UDR = 0x2C;

    private static readonly PartLibrary Library = PartLibrary.Builtin();

    private static AttinyX313Chip Chip(string source = "loop: rjmp loop", AvrChipConfig? config = null)
    {
        var chip = new AttinyX313Chip(config);
        var result = AvrAssembler.Assemble(source);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        chip.LoadProgram(result.ToBinary());
        return chip;
    }

    [Fact(DisplayName = "ATtiny2313A/4313: BODCR's timed sequence (BPDS and BPDSE) turns the brown-out detector off for a sleep")]
    public void BodcrDisablesBodInSleep()
    {
        const string Program = """
                  ldi r16, 0x30
                  out 0x35, r16   ; MCUCR: SE, SM0 (power-down)
                  ldi r18, 0x03
                  ldi r19, 0x02
                  out 0x07, r18   ; BODCR: BPDS | BPDSE
                  out 0x07, r19   ; BODCR: BPDS
                  sleep
            idle: rjmp idle
            """;
        // BODLEVEL2:0 = 101: the brown-out detector at 2.7 V.
        var config = AvrChipConfigs.Attiny4313 with { DefaultFuses = AvrChipConfigs.Attiny4313.DefaultFuses with { High = 0xDB } };
        var chip = Chip(Program, config);
        chip.RunCycles(100);
        Assert.True(chip.Cpu.Sleeping);
        chip.SupplyVolts = 2.0;
        chip.RunCycles(1000);
        Assert.False(chip.HeldInReset); // the BOD is off for the sleep

        // Without the sequence, the brown-out detector stays on in the sleep and resets the chip.
        var plain = Chip(Program.Replace("out 0x07, r18", "nop").Replace("out 0x07, r19", "nop"), config);
        plain.RunCycles(100);
        Assert.True(plain.Cpu.Sleeping);
        plain.SupplyVolts = 2.0;
        plain.RunCycles(1000);
        Assert.True(plain.HeldInReset);
    }

    [Fact(DisplayName = "ATtiny2313A/4313: memory sizes, signatures, reset time-out, no ADC, and pins D0 to D16 in the DIP's order")]
    public void Memories()
    {
        var tiny4313 = new AttinyX313Chip();
        Assert.Equal("ATtiny4313", tiny4313.Name);
        Assert.Equal(4096, tiny4313.Cpu.ProgramBytesLength);
        Assert.Equal(0x60 + 256, tiny4313.Cpu.Data.Length);
        Assert.Equal(256, tiny4313.Chip.Eeprom.Size);
        Assert.Equal([0x1E, 0x92, 0x0D], tiny4313.Fuses.Signature);
        Assert.Equal(14 + 64 * 8000, tiny4313.ResetTimeout);
        Assert.Null(tiny4313.Adc);
        Assert.Equal(0, tiny4313.AnalogPinCount);
        Assert.Single(tiny4313.Usarts);
        Assert.Equal(18, tiny4313.HeaderPinCount); // D17 is PA2, RESET
        Assert.Equal("PA1", AttinyX313Chip.PortPinName("D2"));
        Assert.Equal("PD6", AttinyX313Chip.PortPinName("D8"));
        Assert.Equal("PB7", AttinyX313Chip.PortPinName("D16"));
        Assert.Equal("D9", tiny4313.AnalogInputOf("D9")); // AIN0
        Assert.Null(tiny4313.AnalogInputOf("D2"));
        // BODLEVEL2:0 are high fuse bits 3:1.
        Assert.Null(tiny4313.Fuses.BrownOutVolts);
        Assert.Equal(2.7, (tiny4313.Fuses with { High = 0xDB }).BrownOutVolts);

        var tiny2313 = new AttinyX313Chip(AvrChipConfigs.Attiny2313);
        Assert.Equal("ATtiny2313A", tiny2313.Name);
        Assert.Equal(2048, tiny2313.Cpu.ProgramBytesLength);
        Assert.Equal(0x60 + 128, tiny2313.Cpu.Data.Length);
        Assert.Equal([0x1E, 0x91, 0x0A], tiny2313.Fuses.Signature);
    }

    [Fact(DisplayName = "ATtiny4313: ports A, B, and D, and MCUCR's PUD (bit 7) set and cleared beside the sleep and interrupt sense bits")]
    public void Ports()
    {
        var chip = Chip();
        chip.Cpu.WriteData(DDRA, 0xFF);
        Assert.Equal(0x03, chip.Cpu.ReadData(DDRA)); // DDA2 reads 0: PA2 is RESET
        chip.Cpu.WriteData(PORTA, 0x02);
        Assert.Equal(PinState.High, chip.GetPinState(2)); // D2: PA1
        chip.Cpu.WriteData(PORTB, 0x80);
        Assert.Equal(PinState.InputPullUp, chip.GetPinState(16)); // D16: PB7
        chip.SetPin(8, true); // D8: PD6
        Assert.Equal(0x40, chip.Cpu.Data[PIND] & 0x40);
        chip.Cpu.WriteData(MCUCR, 0xFF);
        Assert.Equal(0xFF, chip.Cpu.Data[MCUCR]);
        Assert.Equal(PinState.Input, chip.GetPinState(16));
        chip.Cpu.WriteData(MCUCR, 0x7F);
        Assert.Equal(0x7F, chip.Cpu.Data[MCUCR]);
        Assert.Equal(PinState.InputPullUp, chip.GetPinState(16));
        Assert.Equal(0x02, chip.Cpu.Data[PINA] & 0x02);
        Assert.Equal(0x80, chip.Cpu.Data[PINB] & 0x80);
    }

    [Fact(DisplayName = "ATtiny4313: Timer/Counter0 and Timer/Counter1 share TIMSK and TIFR, each with its own bits and vectors")]
    public void SharedTimerRegisters()
    {
        var chip = Chip("""
                  rjmp start
                  .org 0x08
                  rjmp compare1       ; vector 5: TIMER1 COMPA
                  .org 0x0C
                  rjmp overflow0      ; vector 7: TIMER0 OVF
                  .org 0x2A
            start:
                  clr r20
                  clr r21
                  ldi r16, 0x03
                  out 0x2B, r16       ; OCR1AH
                  ldi r16, 0xE7
                  out 0x2A, r16       ; OCR1AL: 999
                  ldi r16, 0x42
                  out 0x39, r16       ; TIMSK: OCIE1A and TOIE0
                  ldi r16, 0x01
                  out 0x33, r16       ; TCCR0B: no prescaling
                  ldi r16, 0x09
                  out 0x2E, r16       ; TCCR1B: CTC, no prescaling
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
        Assert.Equal(39, chip.Cpu.Data[20]);
        Assert.Equal(10, chip.Cpu.Data[21]);

        // Flags without the interrupts: TOV0 (bit 1) and TOV1 (bit 7); writing one clears only it.
        var flags = Chip();
        flags.Cpu.WriteData(TCCR0B, 0x01);
        flags.Cpu.WriteData(TCCR1B, 0x01);
        flags.RunCycles(70_000);
        Assert.Equal(0x82, flags.Cpu.Data[TIFR] & 0x82);
        flags.Cpu.WriteData(TIFR, 0x02);
        Assert.Equal(0x80, flags.Cpu.Data[TIFR] & 0x82);
        Assert.Equal(0, flags.Cpu.Data[TIMSK]);
    }

    [Fact(DisplayName = "ATtiny4313: the USART sends on TXD (PD1) and receives on RXD (PD0)")]
    public void Usart()
    {
        var chip = Chip("""
                  ldi r16, 51
                  out 0x09, r16       ; UBRRL: 9600 baud at 8 MHz
                  ldi r16, 0x18
                  out 0x0A, r16       ; UCSRB: RXEN, TXEN
                  ldi r16, 'H'
                  out 0x0C, r16       ; UDR
            wait: sbis 0x0B, 7        ; UCSRA.RXC
                  rjmp wait
                  in r20, 0x0C
            loop: rjmp loop
            """);
        var sent = new List<byte>();
        chip.Usarts[0].OnByteTransmit = sent.Add;
        chip.RunCycles(1000);
        Assert.Equal([(byte)'H'], sent);
        Assert.Equal(0x18, chip.Cpu.Data[UCSRB]);
        chip.Usarts[0].WriteByte((byte)'z');
        chip.RunMilliseconds(2);
        Assert.Equal((byte)'z', chip.Cpu.Data[20]);
        Assert.Equal(PinState.High, chip.GetPinState(1)); // TXD idles high after the frame
        // PRUSART stops the USART's registers.
        chip.Cpu.WriteData(PRR, 0x01);
        chip.Cpu.WriteData(UDR, 0x41);
        Assert.Single(sent);
    }

    [Fact(DisplayName = "ATtiny4313: INT0 (PD2), INT1 (PD3), and the pin change interrupts of ports B, A, and D, each with its own flag and vector")]
    public void Interrupts()
    {
        var chip = Chip("""
                  rjmp start
                  rjmp int0
                  rjmp int1
                  .org 0x16
                  rjmp pcintb         ; vector 12
                  .org 0x26
                  rjmp pcinta         ; vector 20
                  rjmp pcintd         ; vector 21
            start:
                  clr r20
                  ldi r16, 0x0C
                  out 0x12, r16       ; PORTD: pull-ups on PD2 and PD3
                  ldi r16, 0x0A
                  out 0x35, r16       ; MCUCR: INT0 and INT1 on falling edges
                  ldi r16, 0x01
                  out 0x20, r16       ; PCMSK: PCINT0 (PB0)
                  out 0x04, r16       ; PCMSK1: PCINT8 (PA0)
                  ldi r16, 0x40
                  out 0x05, r16       ; PCMSK2: PCINT17 (PD6)
                  ldi r16, 0xF8
                  out 0x3B, r16       ; GIMSK: INT1, INT0, PCIE0, PCIE2, PCIE1
                  sei
            loop: rjmp loop
            int0: ori r20, 0x01
                  reti
            int1: ori r20, 0x02
                  reti
            pcintb:
                  ori r20, 0x04
                  reti
            pcinta:
                  ori r20, 0x08
                  reti
            pcintd:
                  ori r20, 0x10
                  reti
            """);
        chip.RunCycles(100);
        (int Pin, bool Level, int Bit)[] steps = [(4, false, 0x01), (5, false, 0x02), (9, true, 0x04), (3, true, 0x08), (8, true, 0x10)];
        int expected = 0;
        foreach (var (pin, level, bit) in steps)
        {
            chip.SetPin(pin, level);
            chip.RunCycles(100);
            expected |= bit;
            Assert.Equal(expected, chip.Cpu.Data[20]);
        }

        var flags = Chip();
        flags.Cpu.WriteData(0x40, 0x01); // PCMSK
        flags.Cpu.WriteData(0x24, 0x01); // PCMSK1
        flags.SetPin(9, true);
        flags.SetPin(3, true);
        Assert.Equal(0x28, flags.Cpu.Data[GIFR]); // PCIF0 and PCIF1
        flags.Cpu.WriteData(GIFR, 0x08);
        Assert.Equal(0x20, flags.Cpu.Data[GIFR]);
    }

    [Fact(DisplayName = "ATtiny4313: MCUCR's SM1 (bit 6) and SM0 (bit 4): 01 powers down, 10 is standby, and 00 is idle, where Timer/Counter0 runs")]
    public void SleepModes()
    {
        // The SLEEP instruction gathers SM1 and SM0 into the mode: 1 for 01, 2 for 10.
        foreach (var (mcucr, mode, timerRuns) in new[] { (0x30, 1, false), (0x60, 2, false), (0x20, 0, true) })
        {
            var chip = Chip($"""
                      ldi r16, 0x01
                      out 0x33, r16       ; TCCR0B: no prescaling
                      ldi r16, {mcucr}
                      out 0x35, r16       ; MCUCR: SE and the sleep mode
                loop: sleep
                      rjmp loop
                """);
            chip.RunCycles(100);
            Assert.True(chip.Cpu.Sleeping);
            Assert.Equal(mode, chip.PowerManagement.SleepMode);
            byte count = chip.Cpu.ReadData(0x52);
            chip.RunCycles(100);
            Assert.Equal(timerRuns, count != chip.Cpu.ReadData(0x52));
        }
    }

    [Fact(DisplayName = "ATtiny4313: the analog comparator (AIN0 PB0, AIN1 PB1) with DIDR, and the EEPROM addressed by EEAR alone")]
    public void ComparatorAndEeprom()
    {
        var chip = Chip();
        chip.SetAnalogVoltage("D9", 2.0);
        chip.SetAnalogVoltage("D10", 1.0);
        chip.RunCycles(4); // the comparator output synchronizer
        Assert.Equal(0x20, chip.Cpu.Data[ACSR] & 0x20);
        chip.SetAnalogVoltage("D10", 3.0);
        chip.RunCycles(4); // the comparator output synchronizer
        Assert.Equal(0, chip.Cpu.Data[ACSR] & 0x20);
        chip.SetPin(9, true);
        Assert.Equal(0x01, chip.Cpu.Data[PINB] & 0x01);
        chip.Cpu.WriteData(DIDR, 0x01); // AIN0D
        Assert.Equal(0, chip.Cpu.Data[PINB] & 0x01);

        chip.Cpu.Data[0] = 0xFF; // r0: not part of the address
        chip.Cpu.WriteData(EEAR, 0xFF);
        chip.Cpu.WriteData(EEDR, 0x3C);
        chip.Cpu.WriteData(EECR, 0x04);
        chip.Cpu.WriteData(EECR, 0x02);
        chip.RunMilliseconds(3.5);
        Assert.Equal(0x3C, chip.EepromBackend.ReadMemory(0xFF));
    }

    [Fact(DisplayName = "ATtiny2313A/4313 OSCCAL, as an ATtiny2313A measured: a reset loads the 8 MHz calibration byte, bit 7 reads 0, and a write moves the 8 MHz oscillator along its measured curve")]
    public void OscillatorCalibration()
    {
        const int OSCCAL = 0x51;
        var chip = Chip(config: AvrChipConfigs.Attiny2313);
        Assert.Equal(0x61, chip.Cpu.ReadData(OSCCAL));
        Assert.Equal(8_000_000, chip.Clock.Frequency);
        chip.Cpu.WriteData(OSCCAL, 0xFF);
        Assert.Equal(0x7F, chip.Cpu.ReadData(OSCCAL));
        Assert.InRange(chip.Clock.Frequency, 13_530_000, 13_550_000); // 27487 / 16240 of 8 MHz
        chip.Cpu.WriteData(OSCCAL, 0x00);
        Assert.InRange(chip.Clock.Frequency, 3_265_000, 3_275_000); // 6638 / 16240
        chip.PowerOn();
        Assert.Equal(0x61, chip.Cpu.ReadData(OSCCAL));
        Assert.Equal(8_000_000, chip.Clock.Frequency);
    }

    [Fact(DisplayName = "ATtiny2313A/4313 OSCCAL with the 4 MHz oscillator (low fuse 0x62, CKDIV8 cleared): a reset loads the 8 MHz calibration byte, so the oscillator runs at 3.79 MHz until the program loads the second calibration byte (signature row byte 3), as an ATtiny2313A measured")]
    public void OscillatorCalibrationFourMegahertz()
    {
        const int OSCCAL = 0x51, CLKPR = 0x46;
        var config = AvrChipConfigs.Attiny2313;
        var chip = new AttinyX313Chip(config, 4_000_000, config.DefaultFuses with { Low = 0x62 });
        chip.Cpu.WriteData(CLKPR, 0x80);
        chip.Cpu.WriteData(CLKPR, 0x00);
        Assert.Equal(0x61, chip.Cpu.ReadData(OSCCAL));
        Assert.InRange(chip.Clock.Frequency, 3_785_000, 3_792_000); // 7745 / 8176 of 4 MHz
        chip.Cpu.WriteData(OSCCAL, 0x64);
        Assert.Equal(4_000_000, chip.Clock.Frequency);
    }

    [Fact(DisplayName = "ATtiny2313A data space past its end, as measured: 0xE0 to 0xFF repeat SRAM from 0x60, and 0x100 and up repeat the first 256 bytes, registers and I/O included")]
    public void DataSpaceRepeats()
    {
        var chip = Chip(config: AvrChipConfigs.Attiny2313);
        chip.Cpu.WriteData(0x7C, 0xA0);
        Assert.Equal(0xA0, chip.Cpu.ReadData(0xFC));
        Assert.Equal(0xA0, chip.Cpu.ReadData(0x17C));
        Assert.Equal(0xA0, chip.Cpu.ReadData(0x27C));
        chip.Cpu.WriteData(0xE0, 0x5A);
        Assert.Equal(0x5A, chip.Cpu.ReadData(0x60));
        chip.Cpu.WriteData(0x33, 0x3C); // GPIOR0
        chip.Cpu.WriteData(0xB3, 0x96);
        Assert.Equal(0x3C, chip.Cpu.ReadData(0x133));
        chip.Cpu.WriteData(0x185, 0xC3);
        Assert.Equal(0xC3, chip.Cpu.ReadData(0x85));
    }

    [Fact(DisplayName = "ATtiny2313A EEPROM times, as measured at 8 MHz: an erase or a write alone takes 14176 cycles and both 27248, and with OSCCAL 0x20 below the calibration byte a write takes the same cycles, since the calibrated oscillator times it")]
    public void EepromTimes()
    {
        const int OSCCAL = 0x51;
        long Time(AttinyX313Chip chip, int eepm)
        {
            chip.Cpu.WriteData(EEAR, 5);
            chip.Cpu.WriteData(EEDR, 0x55);
            chip.Cpu.WriteData(EECR, (byte)((eepm << 4) | 0x04)); // EEMPE
            chip.Cpu.WriteData(EECR, (byte)((eepm << 4) | 0x06)); // EEPE
            long start = chip.Cpu.Cycles;
            while (0 != (chip.Cpu.ReadData(EECR) & 0x02))
            {
                chip.Step();
            }
            return chip.Cpu.Cycles - start;
        }
        var tiny = Chip(config: AvrChipConfigs.Attiny2313);
        Assert.InRange(Time(tiny, 1), 14_170, 14_185); // erase only
        Assert.InRange(Time(tiny, 2), 14_170, 14_185); // write only
        Assert.InRange(Time(tiny, 0), 27_240, 27_255); // erase and write
        tiny.Cpu.WriteData(OSCCAL, 0x41);
        Assert.InRange(Time(tiny, 0), 27_240, 27_255);
    }

    [Fact(DisplayName = "DWDR without a debugger: I/O 0x27 reads 0xFF and ignores writes on the ATtiny2313A and ATtiny4313, as an ATtiny2313A measured")]
    public void DebugWireDataRegister()
    {
        const int DWDR = 0x47;
        var tiny2313 = Chip(config: AvrChipConfigs.Attiny2313);
        Assert.Equal(0xFF, tiny2313.Cpu.ReadData(DWDR));
        tiny2313.Cpu.WriteData(DWDR, 0x5A);
        Assert.Equal(0xFF, tiny2313.Cpu.ReadData(DWDR));
        var tiny4313 = Chip();
        tiny4313.Cpu.WriteData(DWDR, 0x5A);
        Assert.Equal(0xFF, tiny4313.Cpu.ReadData(DWDR));
    }

    [Fact(DisplayName = "ATtiny4313 chip: its pins are the 20-pin DIP's; on the breadboard it runs and drives PB0")]
    public void OnTheBreadboard()
    {
        var definition = Library.Definition(BoardKinds.Attiny4313);
        Assert.Equal(20, definition.Pins.Count);
        Assert.Equal((0, 3), (definition.Pin("RESET").X, definition.Pin("RESET").Y));
        Assert.Equal((9, 3), (definition.Pin("GND").X, definition.Pin("GND").Y));
        Assert.Equal((0, 0), (definition.Pin("VCC").X, definition.Pin("VCC").Y));
        Assert.Equal((8, 0), (definition.Pin("PB0").X, definition.Pin("PB0").Y));

        // RESET (pin 1) f11, GND (pin 10) f20; PB0 (pin 12) e19, VCC (pin 20) e11.
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "bb", Type = "breadboard-830" });
        project.Parts.Add(new PartInstance { Id = "uno", Type = "arduino-uno-r3", X = 0, Y = 20 });
        project.Parts.Add(new PartInstance { Id = "chip", Type = BoardKinds.Attiny4313, X = 10, Y = 4 });
        project.Wires.Add(new Wire { From = "bb.a11", To = "uno.5V" });
        project.Wires.Add(new Wire { From = "bb.j20", To = "uno.GND1" });
        var simulation = new CircuitSimulation(project, Library);
        Assert.Empty(simulation.Warnings);
        var chip = simulation.Boards["chip"];
        Assert.IsType<AttinyX313Chip>(chip);
        simulation.Board!.LoadProgram(AvrAssembler.Assemble("loop: rjmp loop").ToBinary());
        chip.LoadProgram(AvrAssembler.Assemble("""
                  sbi 0x17, 0         ; DDRB: PB0 an output
                  sbi 0x18, 0         ; PORTB: PB0 high
            loop: rjmp loop
            """).ToBinary());
        simulation.PowerOn();
        simulation.RunMilliseconds(70);
        Assert.Equal(5.0, simulation.Volts(new PinRef("chip", "PB0")), 1);
    }
}
