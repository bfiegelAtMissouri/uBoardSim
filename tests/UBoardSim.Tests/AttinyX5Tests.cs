// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Core.Assembler;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// The ATtiny25, ATtiny45, and ATtiny85. Reference: ATtiny25/45/85 datasheet (Atmel document 2586Q): "Pin
/// Configurations", "AVR Memories", "Interrupts" (the vector table), "External Interrupts", "Power Management and Sleep
/// Modes", "8-bit Timer/Counter0 with PWM", "8-bit Timer/Counter1", "Analog Comparator", "Analog to Digital
/// Converter", "EEPROM Data Memory", and "System Clock and Clock Options".
/// </summary>
public class AttinyX5Tests
{
    // Data-space addresses (I/O address + 0x20)
    private const int PINB = 0x36, DDRB = 0x37, PORTB = 0x38, PCMSK = 0x35, DIDR0 = 0x34, MCUCR = 0x55, GIMSK = 0x5B,
        GIFR = 0x5A, TIMSK = 0x59, TIFR = 0x58, TCCR0A = 0x4A, TCCR0B = 0x53, OCR0A = 0x49, OCR0B = 0x48, TCCR1 = 0x50,
        OCR1A = 0x4E, OCR1B = 0x4B, OCR1C = 0x4D, GTCCR = 0x4C, PLLCSR = 0x47, CLKPR = 0x46, ADMUX = 0x27,
        ADCSRA = 0x26, ADCSRB = 0x23, ADCL = 0x24, ADCH = 0x25, ACSR = 0x28, WDTCR = 0x41, EECR = 0x3C, EEDR = 0x3D,
        EEARL = 0x3E;

    private const byte TOV0 = 0x02, OCF1A = 0x40, OCF1B = 0x20, TOV1 = 0x04;
    private const byte PLLE = 0x02, PCKE = 0x04, PLOCK = 0x01, LSM = 0x80;

    private static readonly PartLibrary Library = PartLibrary.Builtin();

    /// <summary>An ATtiny85 at 8 MHz running <paramref name="source"/> (by default an endless loop).</summary>
    private static AttinyX5Chip Chip(string source = "loop: rjmp loop", AvrChipConfig? config = null)
    {
        var chip = new AttinyX5Chip(config);
        var result = AvrAssembler.Assemble(source);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        chip.LoadProgram(result.ToBinary());
        return chip;
    }

    /// <summary>The fraction of the next <paramref name="cycles"/> cycles that pin <paramref name="pin"/> is high.</summary>
    private static double HighFraction(AvrBoard chip, int pin, int cycles)
    {
        int high = 0;
        long end = chip.Cpu.Cycles + cycles;
        long last = chip.Cpu.Cycles;
        while (chip.Cpu.Cycles < end)
        {
            bool level = PinState.High == chip.GetPinState(pin);
            chip.Step();
            if (level)
            {
                high += (int)(chip.Cpu.Cycles - last);
            }
            last = chip.Cpu.Cycles;
        }
        return (double)high / (last - (end - cycles));
    }

    /// <summary>Converts the ADC input that <paramref name="admux"/> selects (prescaler 128) and returns ADC.</summary>
    private static int Convert(AvrBoard chip, byte admux, byte adcsrb = 0)
    {
        chip.Cpu.WriteData(ADCSRB, adcsrb);
        chip.Cpu.WriteData(ADMUX, admux);
        chip.Cpu.WriteData(ADCSRA, 0xC7); // ADEN, ADSC, prescaler 128
        chip.RunCycles(26 * 128);
        Assert.Equal(0, chip.Cpu.Data[ADCSRA] & 0x40); // ADSC clear: the conversion is done
        return chip.Cpu.ReadData(ADCL) | (chip.Cpu.ReadData(ADCH) << 8);
    }

    [Fact(DisplayName = "ATtiny25/45/85: memory sizes, SRAM from 0x60, signature, reset time-out of 14 CK + 64 ms, and pins D0 to D5")]
    public void Memories()
    {
        var tiny85 = new AttinyX5Chip();
        Assert.Equal("ATtiny85", tiny85.Name);
        Assert.Equal(8192, tiny85.Cpu.ProgramBytesLength);
        Assert.Equal(0x60 + 512, tiny85.Cpu.Data.Length);
        Assert.Equal(0x25F, tiny85.Cpu.SP);
        Assert.Equal(512, tiny85.Chip.Eeprom.Size);
        Assert.Equal([0x1E, 0x93, 0x0B], tiny85.Fuses.Signature);
        Assert.Equal(8_000_000, tiny85.CpuFrequencyHz);
        Assert.Equal(14 + 64 * 8000, tiny85.ResetTimeout);
        Assert.Equal(["D0", "D1", "D2", "D3", "D4", "D5"], tiny85.PinNames);
        Assert.Equal(["A0"], tiny85.AnalogOnlyInputs);
        Assert.Equal(4, tiny85.AnalogPinCount);
        Assert.Equal("A1", tiny85.AnalogInputOf("D2"));
        Assert.Equal("A3", tiny85.AnalogInputOf("D3"));
        Assert.Equal("D0", tiny85.AnalogInputOf("D0")); // AIN0
        Assert.Null(tiny85.Spi);
        Assert.Null(tiny85.Twi);
        Assert.Empty(tiny85.Usarts);

        var tiny45 = new AttinyX5Chip(AvrChipConfigs.Attiny45);
        Assert.Equal("ATtiny45", tiny45.Name);
        Assert.Equal(4096, tiny45.Cpu.ProgramBytesLength);
        Assert.Equal(0x60 + 256, tiny45.Cpu.Data.Length);
        Assert.Equal(256, tiny45.Chip.Eeprom.Size);
        Assert.Equal([0x1E, 0x92, 0x06], tiny45.Fuses.Signature);

        var tiny25 = new AttinyX5Chip(AvrChipConfigs.Attiny25);
        Assert.Equal(2048, tiny25.Cpu.ProgramBytesLength);
        Assert.Equal(0x60 + 128, tiny25.Cpu.Data.Length);
        Assert.Equal(128, tiny25.Chip.Eeprom.Size);
        Assert.Equal([0x1E, 0x91, 0x08], tiny25.Fuses.Signature);
    }

    [Fact(DisplayName = "ATtiny85: port B drives and reads PB0 to PB4, and MCUCR PUD (bit 6) turns the pull-ups off")]
    public void PortB()
    {
        var chip = Chip("""
                  ldi r16, 0x07
                  out 0x17, r16       ; DDRB: PB0 to PB2 outputs
                  ldi r16, 0x0D
                  out 0x18, r16       ; PORTB: PB0 and PB2 high, PB3's pull-up on
            loop: rjmp loop
            """);
        chip.RunCycles(20);
        Assert.Equal(PinState.High, chip.GetPinState(0));
        Assert.Equal(PinState.Low, chip.GetPinState(1));
        Assert.Equal(PinState.High, chip.GetPinState(2));
        Assert.Equal(PinState.InputPullUp, chip.GetPinState(3));
        Assert.Equal(PinState.Input, chip.GetPinState(4));
        chip.SetPin(4, true);
        Assert.Equal(0x1D, chip.Cpu.Data[PINB] & 0x1F); // PB0 and PB2 driven high, PB3 pulled up, PB4 applied
        chip.Cpu.WriteData(MCUCR, 0x40); // PUD
        Assert.Equal(0x40, chip.Cpu.Data[MCUCR]);
        Assert.Equal(PinState.Input, chip.GetPinState(3));
        // MCUCR also holds SE, SM1:0, and ISC01:00, stored as written.
        chip.Cpu.WriteData(MCUCR, 0x7B);
        Assert.Equal(0x7B, chip.Cpu.Data[MCUCR]);
    }

    [Fact(DisplayName = "ATtiny85: Timer/Counter0's overflow interrupt runs its vector (word address 5), and its flag is TIFR bit 1")]
    public void Timer0Overflow()
    {
        var chip = Chip("""
                  rjmp start
                  .org 0x0A
                  rjmp overflow
                  .org 0x1E
            start:
                  clr r20
                  ldi r16, 0x02
                  out 0x39, r16       ; TIMSK: TOIE0
                  ldi r16, 0x01
                  out 0x33, r16       ; TCCR0B: no prescaling
                  sei
            loop: rjmp loop
            overflow:
                  inc r20
                  reti
            """);
        chip.RunCycles(10 * 256 + 100);
        Assert.Equal(10, chip.Cpu.Data[20]);

        // Without the interrupt enabled, the flag is set and stays.
        var flagOnly = Chip();
        flagOnly.Cpu.WriteData(TCCR0B, 0x03); // prescaler 64: an overflow every 16384 cycles
        flagOnly.RunCycles(16_000);
        Assert.Equal(0, flagOnly.Cpu.Data[TIFR] & TOV0);
        flagOnly.RunCycles(1_000);
        Assert.Equal(TOV0, flagOnly.Cpu.Data[TIFR] & TOV0);
        flagOnly.Cpu.WriteData(TIFR, TOV0);
        Assert.Equal(0, flagOnly.Cpu.Data[TIFR] & TOV0);
    }

    [Fact(DisplayName = "ATtiny85: Timer/Counter0 fast PWM drives OC0A on PB0 and OC0B on PB1")]
    public void Timer0Pwm()
    {
        var chip = Chip();
        chip.Cpu.WriteData(DDRB, 0x03);
        chip.Cpu.WriteData(OCR0A, 63);
        chip.Cpu.WriteData(OCR0B, 191);
        chip.Cpu.WriteData(TCCR0A, 0xA3); // COM0A1, COM0B1, fast PWM
        chip.Cpu.WriteData(TCCR0B, 0x01);
        chip.RunCycles(512);
        Assert.InRange(HighFraction(chip, 0, 256 * 8), 0.24, 0.26);
        Assert.InRange(HighFraction(chip, 1, 256 * 8), 0.74, 0.76);
    }

    [Fact(DisplayName = "ATtiny85: Timer/Counter1 counts with prescalers of 1 to 16384, sets TOV1 as it overflows, and PSR1 resets the prescaler")]
    public void Timer1Counting()
    {
        var chip = Chip();
        var timer = chip.TinyTimer1!;
        chip.Cpu.WriteData(GTCCR, 0x02); // PSR1
        long start = chip.Cpu.Cycles;
        chip.Cpu.WriteData(TCCR1, 0x04); // CS13:0 = 0100: CK/8
        chip.RunCycles(1000);
        // The start takes 4 cycles to pass the synchronization registers, as an ATtiny85 measured at CK.
        Assert.Equal((int)((chip.Cpu.Cycles - start - 4) / 8 % 256), timer.Count);
        Assert.Equal(8, timer.Divider);
        chip.RunCycles(1100); // past 256 counts
        Assert.Equal(TOV1, chip.Cpu.Data[TIFR] & TOV1);
        chip.Cpu.WriteData(TCCR1, 0x0F);
        Assert.Equal(16384, timer.Divider);
    }

    [Fact(DisplayName = "ATtiny85: Timer/Counter1 with CTC1 clears after OCR1C, sets OCF1A, and toggles OC1A (PB1) on each compare match")]
    public void Timer1Ctc()
    {
        var chip = Chip();
        var timer = chip.TinyTimer1!;
        chip.Cpu.WriteData(DDRB, 0x02);
        chip.Cpu.WriteData(OCR1C, 99);
        chip.Cpu.WriteData(OCR1A, 50);
        long start = chip.Cpu.Cycles;
        chip.Cpu.WriteData(TCCR1, 0x91); // CTC1, COM1A0 (toggle), CK
        chip.RunCycles(250);
        Assert.Equal((int)((chip.Cpu.Cycles - start - 4) % 100), timer.Count); // the first count comes 5 cycles in
        Assert.Equal(OCF1A, chip.Cpu.Data[TIFR] & OCF1A);
        Assert.Equal(0, chip.Cpu.Data[TIFR] & TOV1); // the counter never passes 0xFF
        // OC1A toggles every 100 cycles: high half the time.
        Assert.InRange(HighFraction(chip, 1, 2000), 0.49, 0.51);
    }

    [Fact(DisplayName = "ATtiny85: Timer/Counter1 PWM B drives OC1B (PB4) and /OC1B (PB3), sets TOV1 at OCR1C, and buffers OCR1B")]
    public void Timer1Pwm()
    {
        var chip = Chip();
        chip.Cpu.WriteData(DDRB, 0x18);
        chip.Cpu.WriteData(OCR1C, 199);
        chip.Cpu.WriteData(OCR1B, 50);
        chip.Cpu.WriteData(GTCCR, 0x50); // PWM1B, COM1B1:0 = 01: OC1B and its complement
        chip.Cpu.WriteData(TCCR1, 0x01); // CK
        chip.RunCycles(400);
        Assert.Equal(TOV1 | OCF1B, chip.Cpu.Data[TIFR] & (TOV1 | OCF1B));
        Assert.InRange(HighFraction(chip, 4, 2000), 0.24, 0.26);
        Assert.InRange(HighFraction(chip, 3, 2000), 0.74, 0.76);

        // A new OCR1B reads back at once but takes effect as the counter reaches OCR1C.
        chip.Cpu.WriteData(OCR1B, 150);
        Assert.Equal(150, chip.Cpu.ReadData(OCR1B));
        chip.RunCycles(400);
        Assert.InRange(HighFraction(chip, 4, 2000), 0.74, 0.76);

        // COM1B1:0 = 10: OC1B only; OCR1B 0 holds it low and OCR1B = OCR1C holds it high.
        chip.Cpu.WriteData(GTCCR, 0x60);
        chip.Cpu.WriteData(OCR1B, 0);
        chip.RunCycles(400);
        Assert.Equal(0, HighFraction(chip, 4, 1000));
        chip.Cpu.WriteData(OCR1B, 199);
        chip.RunCycles(400);
        Assert.Equal(1, HighFraction(chip, 4, 1000));
        Assert.Equal(PinState.Low, chip.GetPinState(3)); // /OC1B is PORTB's again
    }

    [Fact(DisplayName = "ATtiny85: the Timer/Counter1 dead time generator delays the rising edges of OC1B and /OC1B by DT1BH and DT1BL clocks of the DTPS1 prescaler, and swallows a pulse shorter than its dead time")]
    public void Timer1DeadTime()
    {
        const int DTPS1 = 0x43, DT1B = 0x44;
        var chip = Chip();
        chip.Cpu.WriteData(DDRB, 0x18);
        chip.Cpu.WriteData(OCR1C, 199);
        chip.Cpu.WriteData(OCR1B, 50);
        chip.Cpu.WriteData(DTPS1, 0x01); // CK/2
        chip.Cpu.WriteData(DT1B, 0x5A); // OC1B 5 clocks (10 cycles), /OC1B 10 clocks (20 cycles)
        chip.Cpu.WriteData(GTCCR, 0x50); // PWM1B, COM1B1:0 = 01: OC1B and its complement
        chip.Cpu.WriteData(TCCR1, 0x01); // CK
        chip.RunCycles(400);
        Assert.InRange(HighFraction(chip, 4, 2000), 0.19, 0.21); // 50 - 10 of 200 cycles
        Assert.InRange(HighFraction(chip, 3, 2000), 0.64, 0.66); // 150 - 20 of 200 cycles
        Assert.Equal(0x01, chip.Cpu.ReadData(DTPS1));

        // 15 clocks of CK/8 (120 cycles) is longer than OC1B's 50-cycle pulse: OC1B stays low.
        chip.Cpu.WriteData(DTPS1, 0xFF); // bits 7:2 are reserved
        Assert.Equal(0x03, chip.Cpu.ReadData(DTPS1));
        chip.Cpu.WriteData(DT1B, 0xF0);
        chip.RunCycles(400);
        Assert.Equal(0, HighFraction(chip, 4, 2000));
        Assert.InRange(HighFraction(chip, 3, 2000), 0.74, 0.76);
    }

    [Fact(DisplayName = "ATtiny85: a TCNT1 write reaches the counter four cycles later, as measured")]
    public void Timer1WriteDelay()
    {
        const int TCNT1 = 0x4F;
        var chip = Chip();
        chip.Cpu.WriteData(TCCR1, 0x0F); // CK/16384: the counter stays at 0 here
        chip.Cpu.WriteData(TCNT1, 100);
        Assert.Equal(0, chip.Cpu.ReadData(TCNT1));
        chip.RunCycles(2);
        Assert.Equal(0, chip.Cpu.ReadData(TCNT1));
        chip.RunCycles(2);
        Assert.Equal(100, chip.Cpu.ReadData(TCNT1));
    }

    [Fact(DisplayName = "PINx reads a pin's change from the second cycle after it: an IN right after an OUT reads the old level, as an ATtiny85 measured")]
    public void PinSynchronizer()
    {
        var chip = Chip("""
            ldi r16, 1
            out 0x17, r16
            out 0x18, r16
            in r1, 0x16
            in r2, 0x16
            ldi r16, 0
            out 0x18, r16
            sbic 0x16, 0
            ldi r17, 1
            loop: rjmp loop
            """);
        chip.RunCycles(20);
        Assert.Equal(0, chip.Cpu.Data[1] & 1);
        Assert.Equal(1, chip.Cpu.Data[2] & 1);
        Assert.Equal(1, chip.Cpu.Data[17]); // SBIC right after the OUT still sees PB0 high
    }

    [Fact(DisplayName = "ATtiny85: TCNT1 and the Timer/Counter1 flags read back as an ATtiny85 measured at CK (tools/measurements/t85_audit)")]
    public void Timer1MeasuredSynchronization()
    {
        // TCNT1 read in successive cycles after the start, then after a write while counting (the chip, with more code
        // between, read 0x0D, 0x0E, 0x0F, 0x80).
        var counts = Chip("""
            ldi r20, 1
            out 0x30, r20
            in r1, 0x2F
            in r2, 0x2F
            in r3, 0x2F
            in r4, 0x2F
            in r5, 0x2F
            ldi r20, 0x80
            out 0x2F, r20
            in r6, 0x2F
            in r7, 0x2F
            in r8, 0x2F
            in r9, 0x2F
            loop: rjmp loop
            """);
        counts.RunCycles(40);
        Assert.Equal(new byte[] { 0, 0, 0, 0, 1, 4, 5, 6, 0x80 }, counts.Cpu.Data[1..10].ToArray());

        // TIFR read every 3 cycles after the timer starts from 0xFD with OCR1A 3, OCR1B 0, and OCR1C 0xFF.
        var flags = Chip("""
            ldi r20, 0xFF
            out 0x2D, r20
            out 0x38, r20
            ldi r20, 3
            out 0x2E, r20
            ldi r20, 0xFD
            out 0x2F, r20
            nop
            nop
            nop
            nop
            ldi r20, 1
            out 0x30, r20
            in r1, 0x38
            nop
            nop
            in r2, 0x38
            nop
            nop
            in r3, 0x38
            nop
            nop
            in r4, 0x38
            nop
            nop
            in r5, 0x38
            loop: rjmp loop
            """);
        flags.RunCycles(60);
        Assert.Equal(new byte[] { 0x00, 0x00, 0x04, 0x24, 0x64 }, flags.Cpu.Data[1..6].ToArray());
    }

    [Fact(DisplayName = "ATtiny85: the PLL locks 100 µs after PLLE, and with PCKE Timer/Counter1 counts its 64 MHz clock (32 MHz with LSM)")]
    public void Pll()
    {
        var chip = Chip();
        var timer = chip.TinyTimer1!;
        chip.Cpu.WriteData(PLLCSR, PCKE); // PCKE without PLLE stays clear
        Assert.Equal(0, chip.Cpu.Data[PLLCSR]);
        chip.Cpu.WriteData(PLLCSR, PLLE);
        chip.RunCycles(790);
        Assert.Equal(0, chip.Cpu.Data[PLLCSR] & PLOCK);
        chip.RunCycles(20); // 800 cycles at 8 MHz
        Assert.Equal(PLOCK, chip.Cpu.Data[PLLCSR] & PLOCK);
        chip.Cpu.WriteData(PLLCSR, PLLE | PCKE);
        Assert.Equal(PLLE | PCKE | PLOCK, chip.Cpu.Data[PLLCSR]);
        Assert.True(timer.Asynchronous);
        chip.Cpu.WriteData(GTCCR, 0x02); // PSR1
        long start = chip.Cpu.Cycles;
        chip.Cpu.WriteData(TCCR1, 0x01);
        chip.RunCycles(25);
        Assert.Equal((int)(8 * (chip.Cpu.Cycles - start) % 256), timer.Count);
        chip.Cpu.WriteData(TCCR1, 0x00);
        chip.Cpu.WriteData(0x4F, 0); // TCNT1
        chip.RunCycles(2); // the write reaches the counter two cycles later in asynchronous mode
        chip.Cpu.WriteData(PLLCSR, LSM | PLLE | PCKE);
        start = chip.Cpu.Cycles;
        chip.Cpu.WriteData(TCCR1, 0x01);
        chip.RunCycles(25);
        Assert.Equal((int)(4 * (chip.Cpu.Cycles - start) % 256), timer.Count);
    }

    [Fact(DisplayName = "ATtiny85: INT0 (PB2) and the pin change interrupt run their vectors; GIFR clears INTF0 and PCIF separately")]
    public void ExternalInterrupts()
    {
        var chip = Chip("""
                  rjmp start
                  rjmp int0
                  rjmp pcint
                  .org 0x1E
            start:
                  clr r20
                  clr r21
                  ldi r16, 0x0C
                  out 0x18, r16       ; PORTB: pull-ups on PB2 and PB3
                  ldi r16, 0x02
                  out 0x35, r16       ; MCUCR: ISC01:00 = 10, INT0 on a falling edge
                  ldi r16, 0x08
                  out 0x15, r16       ; PCMSK: PCINT3
                  ldi r16, 0x60
                  out 0x3B, r16       ; GIMSK: INT0 and PCIE
                  sei
            loop: rjmp loop
            int0: inc r20
                  reti
            pcint:
                  inc r21
                  reti
            """);
        chip.RunCycles(100);
        chip.SetPin(2, false);
        chip.RunCycles(100);
        Assert.Equal(1, chip.Cpu.Data[20]);
        Assert.Equal(0, chip.Cpu.Data[21]);
        chip.SetPin(3, false);
        chip.RunCycles(100);
        Assert.Equal(1, chip.Cpu.Data[20]);
        Assert.Equal(1, chip.Cpu.Data[21]);

        // Without the interrupts enabled, both flags are set; writing INTF0 clears INTF0 alone.
        var flags = Chip();
        flags.Cpu.WriteData(PORTB, 0x0C);
        flags.Cpu.WriteData(MCUCR, 0x02);
        flags.Cpu.WriteData(PCMSK, 0x08);
        flags.SetPin(2, false);
        flags.SetPin(3, false);
        flags.RunCycles(10);
        Assert.Equal(0x60, flags.Cpu.Data[GIFR]);
        flags.Cpu.WriteData(GIFR, 0x40);
        Assert.Equal(0x20, flags.Cpu.Data[GIFR]);
        flags.Cpu.WriteData(GIFR, 0x20);
        Assert.Equal(0, flags.Cpu.Data[GIFR]);
        Assert.Equal(0, flags.Cpu.Data[GIMSK]);
    }

    [Fact(DisplayName = "ATtiny85: SLEEP with MCUCR SE and SM1:0 = 10 powers down, stopping Timer/Counter0, and a pin change wakes it; SM1:0 = 11 (reserved) stops no clock")]
    public void PowerDown()
    {
        string Program(int mode) => $"""
                  rjmp start
                  .org 0x04
                  reti                ; PCINT0
                  .org 0x1E
            start:
                  clr r22
                  ldi r16, 0x01
                  out 0x18, r16       ; PORTB: PB0's pull-up
                  out 0x15, r16       ; PCMSK: PCINT0
                  ldi r16, 0x20
                  out 0x3B, r16       ; GIMSK: PCIE
                  ldi r16, 0x01
                  out 0x33, r16       ; TCCR0B: Timer/Counter0, no prescaling
                  ldi r16, {0x20 | (mode << 3)}
                  out 0x35, r16       ; MCUCR: SE and the sleep mode
                  sei
            loop: sleep
                  inc r22
                  rjmp loop
            """;
        var chip = Chip(Program(2));
        chip.RunCycles(200);
        Assert.True(chip.Cpu.Sleeping);
        Assert.Equal(2, chip.PowerManagement.SleepMode);
        byte count = chip.Cpu.ReadData(0x52); // TCNT0
        chip.RunCycles(1000);
        Assert.Equal(count, chip.Cpu.ReadData(0x52));
        chip.SetPin(0, false);
        chip.RunCycles(100);
        Assert.Equal(1, chip.Cpu.Data[22]);

        var reserved = Chip(Program(3));
        reserved.RunCycles(200);
        Assert.True(reserved.Cpu.Sleeping);
        byte before = reserved.Cpu.ReadData(0x52);
        reserved.RunCycles(100);
        Assert.NotEqual(before, reserved.Cpu.ReadData(0x52));
    }

    [Fact(DisplayName = "ATtiny85: the ADC converts A0 to A3 with VCC, 1.1 V, and 2.56 V references, the temperature sensor, and differential inputs, unipolar or bipolar")]
    public void Adc()
    {
        var chip = Chip();
        chip.SetAnalogVoltage("A1", 2.5);
        Assert.Equal(512, Convert(chip, 0x01)); // VCC (5 V)
        chip.SetAnalogVoltage("A1", 0.55);
        Assert.Equal(512, Convert(chip, 0x81)); // REFS1:0 = 10: 1.1 V
        chip.SetAnalogVoltage("A1", 1.28);
        Assert.Equal(512, Convert(chip, 0x91)); // REFS2:0 = 110: 2.56 V
        chip.SetAnalogVoltage("A0", 1.25); // ADC0, on RESET
        Assert.Equal(256, Convert(chip, 0x00));
        Assert.Equal(300, Convert(chip, 0x8F)); // ADC4, the temperature sensor, with 1.1 V
        Assert.Equal(225, Convert(chip, 0x0C)); // the 1.1 V bandgap with VCC: 1024 * 1.1 / 5

        // ADC2 - ADC3, gain 1 then 20.
        chip.SetAnalogVoltage("A2", 2.0);
        chip.SetAnalogVoltage("A3", 1.5);
        Assert.Equal(102, Convert(chip, 0x06));
        chip.SetAnalogVoltage("A2", 1.55);
        Assert.Equal(204, Convert(chip, 0x07));
        // A negative difference: 0 unipolar, two's complement bipolar (BIN), and positive again with IPR.
        chip.SetAnalogVoltage("A2", 1.0);
        Assert.Equal(0, Convert(chip, 0x06));
        Assert.Equal(-52 & 0x3FF, Convert(chip, 0x06, 0x80));
        Assert.Equal(102, Convert(chip, 0x06, 0x20));

        // A pin that is an output reads as its output level; DIDR0 disables a pin's digital input.
        chip.Cpu.WriteData(DDRB, 0x04);
        chip.Cpu.WriteData(PORTB, 0x04);
        Assert.Equal(1023, Convert(chip, 0x01));
        Assert.Equal(0x04, chip.Cpu.Data[PINB] & 0x04);
        chip.Cpu.WriteData(DIDR0, 0x04); // ADC1D
        Assert.Equal(0, chip.Cpu.Data[PINB] & 0x04);
    }

    [Fact(DisplayName = "ATtiny85: the analog comparator compares AIN0 (PB0) with AIN1 (PB1), or with ADC0 to ADC3 by ACME and MUX1:0")]
    public void Comparator()
    {
        var chip = Chip();
        chip.SetAnalogVoltage("D0", 2.0);
        chip.SetAnalogVoltage("D1", 1.0);
        chip.RunCycles(4); // the comparator output synchronizer
        Assert.Equal(0x20, chip.Cpu.Data[ACSR] & 0x20); // ACO
        chip.SetAnalogVoltage("D1", 3.0);
        chip.RunCycles(4); // the comparator output synchronizer
        Assert.Equal(0, chip.Cpu.Data[ACSR] & 0x20);
        chip.SetAnalogVoltage("A3", 1.0);
        chip.Cpu.WriteData(ADMUX, 0x03);
        chip.Cpu.WriteData(ADCSRB, 0x40); // ACME, with ADEN clear: ADC3 is the negative input
        chip.RunCycles(4); // the comparator output synchronizer
        Assert.Equal(0x20, chip.Cpu.Data[ACSR] & 0x20);
        chip.Cpu.WriteData(ACSR, 0x04); // bit 2 is reserved
        chip.RunCycles(4); // the comparator output synchronizer
        Assert.Equal(0, chip.Cpu.Data[ACSR] & 0x04);
    }

    [Fact(DisplayName = "ATtiny85: the watchdog (WDTCR) sets WDIF after 16 ms, the EEPROM (EECR at I/O 0x1C) writes in 3.4 ms, and CLKPR divides the clock")]
    public void WatchdogEepromAndClock()
    {
        var chip = Chip();
        chip.Cpu.WriteData(WDTCR, 0x40); // WDIE, WDP3:0 = 0: 2048 watchdog clocks
        chip.RunMilliseconds(15.9);
        Assert.Equal(0, chip.Cpu.Data[WDTCR] & 0x80);
        chip.RunMilliseconds(0.2);
        Assert.Equal(0x80, chip.Cpu.Data[WDTCR] & 0x80);

        chip.Cpu.WriteData(EEARL, 0xFF);
        chip.Cpu.WriteData(0x3F, 0x01); // EEARH: address 0x1FF, the last byte
        chip.Cpu.WriteData(EEDR, 0x5A);
        chip.Cpu.WriteData(EECR, 0x04); // EEMPE
        chip.Cpu.WriteData(EECR, 0x02); // EEPE
        chip.RunMilliseconds(3.5);
        Assert.Equal(0, chip.Cpu.Data[EECR] & 0x02);
        Assert.Equal(0x5A, chip.EepromBackend.ReadMemory(0x1FF));

        chip.Cpu.WriteData(CLKPR, 0x80);
        chip.Cpu.WriteData(CLKPR, 0x03);
        Assert.Equal(8, chip.Clock.Prescaler);
    }

    [Fact(DisplayName = "ATtiny85 chip: its pins are the 8-pin DIP's; on the breadboard it runs at its clock, PB0 drives an output, the ADC reads PB2 and RESET, and RESET held low holds it in reset")]
    public void OnTheBreadboard()
    {
        var definition = Library.Definition(BoardKinds.Attiny85);
        Assert.Equal(8, definition.Pins.Count);
        Assert.Equal("Microcontrollers", definition.Category);
        Assert.Equal((0, 3), (definition.Pin("RESET").X, definition.Pin("RESET").Y));
        Assert.Equal((3, 3), (definition.Pin("GND").X, definition.Pin("GND").Y));
        Assert.Equal((3, 0), (definition.Pin("PB0").X, definition.Pin("PB0").Y));
        Assert.Equal((0, 0), (definition.Pin("VCC").X, definition.Pin("VCC").Y));
        Assert.Equal("PB3", AttinyX5Chip.PortPinName("D3"));
        Assert.Equal("RESET", AttinyX5Chip.PortPinName("A0"));
        Assert.Equal(8_000_000, BoardKinds.ClockHz(new PartInstance { Id = "t", Type = BoardKinds.Attiny85 }));

        // RESET (pin 1) f11, PB3 f12, PB4 f13, GND f14; PB0 (pin 5) e14, PB1 e13, PB2 e12, VCC (pin 8) e11. An Uno
        // supplies 5 V and GND, and 3.3 V to PB2.
        Project Bench(params (string From, string To)[] wires)
        {
            var project = new Project();
            project.Parts.Add(new PartInstance { Id = "bb", Type = "breadboard-830" });
            project.Parts.Add(new PartInstance { Id = "uno", Type = "arduino-uno-r3", X = 0, Y = 20 });
            project.Parts.Add(new PartInstance { Id = "chip", Type = BoardKinds.Attiny85, X = 10, Y = 4 });
            project.Wires.Add(new Wire { From = "bb.a11", To = "uno.5V" });
            project.Wires.Add(new Wire { From = "bb.j14", To = "uno.GND1" });
            project.Wires.Add(new Wire { From = "bb.a12", To = "uno.3V3" });
            project.Wires.AddRange(wires.Select(wire => new Wire { From = wire.From, To = wire.To }));
            return project;
        }
        const string Program = """
                  sbi 0x17, 0         ; DDRB: PB0 an output
                  ldi r16, 0x01
                  out 0x07, r16       ; ADMUX: VCC reference, ADC1 (PB2)
                  ldi r16, 0xC7
                  out 0x06, r16       ; ADCSRA: start a conversion
            loop: sbi 0x16, 0         ; PINB: toggle PB0
                  ldi r16, 249
            wait: dec r16
                  nop
                  brne wait           ; 4 cycles a pass: 996 cycles with the sbi and ldi
                  rjmp loop
            """;
        var simulation = new CircuitSimulation(Bench(), Library);
        Assert.Empty(simulation.Warnings);
        var chip = simulation.Boards["chip"];
        Assert.IsType<AttinyX5Chip>(chip);
        Assert.Equal(8_000_000, chip.CpuFrequencyHz);
        var uno = simulation.Board!;
        var idle = AvrAssembler.Assemble("loop: rjmp loop");
        uno.LoadProgram(idle.ToBinary());
        chip.LoadProgram(AvrAssembler.Assemble(Program).ToBinary());
        simulation.PowerOn();
        simulation.RunMilliseconds(70); // past the reset time-outs (64 and 65 ms)
        // PB0 toggles every 1000 cycles: 4 kHz at 8 MHz, 8 edges a millisecond.
        var pb0 = new PinRef("chip", "PB0");
        int edges = 0;
        bool last = 2.5 < simulation.Volts(pb0);
        for (int step = 0; 1000 > step; ++step)
        {
            simulation.RunMilliseconds(0.001);
            bool now = 2.5 < simulation.Volts(pb0);
            if (now != last)
            {
                ++edges;
                last = now;
            }
        }
        Assert.InRange(edges, 7, 9);
        int adc = chip.Cpu.ReadData(ADCL) | (chip.Cpu.ReadData(ADCH) << 8);
        Assert.Equal((int)(3.3 / 5 * 1024), adc);
        // ADC0 reads RESET, which the chip's pull-up holds at VCC.
        Assert.Equal(1023, Convert(chip, 0x00));

        var held = new CircuitSimulation(Bench(("bb.j11", "uno.GND2")), Library);
        var heldChip = held.Boards["chip"];
        held.Board!.LoadProgram(idle.ToBinary());
        heldChip.LoadProgram(AvrAssembler.Assemble(Program).ToBinary());
        held.PowerOn();
        held.RunMilliseconds(80);
        Assert.True(heldChip.HeldInReset);
        Assert.Equal(0, held.Volts(pb0), 3);
    }

    [Fact(DisplayName = "DWDR without a debugger: reads 0xFF and ignores writes on the ATtiny85, as measured; plain storage on the ATtiny45")]
    public void DebugWireDataRegister()
    {
        const int DWDR = 0x42;
        var chip = Chip();
        Assert.Equal(0xFF, chip.Cpu.ReadData(DWDR));
        chip.Cpu.WriteData(DWDR, 0x5A);
        Assert.Equal(0xFF, chip.Cpu.ReadData(DWDR));
        var tiny45 = Chip(config: AvrChipConfigs.Attiny45);
        tiny45.Cpu.WriteData(DWDR, 0x5A);
        Assert.Equal(0x5A, tiny45.Cpu.ReadData(DWDR));
    }
}
