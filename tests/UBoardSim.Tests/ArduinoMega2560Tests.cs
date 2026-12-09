// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;
using UBoardSim.Core.Assembler;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// The Arduino Mega 2560 R3 and the ATmega2560's differences from the ATmega328P. Reference: ATmega640/1280/1281/
/// 2560/2561 datasheet (Atmel document 2549Q): the register summary, Table 14-1 (vectors), "External Interrupts",
/// "Power Management and Sleep Modes", "ADC" (Table 26-4), "Analog Comparator" (Table 25-1), "Boot Loader Support"
/// (Tables 29-13 and 29-15), "Memory Programming" (Table 30-6), and "System and Reset Characteristics"; the Arduino
/// Mega 2560 pin mapping (ArduinoCore-avr variants/mega/pins_arduino.h).
/// </summary>
public class ArduinoMega2560Tests
{
    // Data-space addresses
    private const int EICRA = 0x69, EICRB = 0x6A, PCICR = 0x68, PCMSK1 = 0x6C, PCIFR = 0x3B, EIFR = 0x3C;
    private const int PRR0 = 0x64, PRR1 = 0x65, UCSR1B = 0xC9, UBRR1L = 0xCC, UDR1 = 0xCE, UCSR3B = 0x131, UDR3 = 0x136;
    private const int ADMUX = 0x7C, ADCSRA = 0x7A, ADCSRB = 0x7B, ADCL = 0x78, ADCH = 0x79, ACSR = 0x50;
    private const int TCCR5B = 0x121, TCNT5 = 0x124, MCUCR = 0x55;

    /// <summary>The first byte address after the 57 two-word vectors.</summary>
    private const int CodeStart = 57 * 4;

    private static ArduinoMega2560 Load(string source, AvrFuses? fuses = null)
    {
        var mega = new ArduinoMega2560(fuses: fuses);
        var result = AvrAssembler.Assemble(source, ArduinoMega2560.FlashBytes);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        mega.LoadProgram(result.ToBinary());
        return mega;
    }

    [Fact(DisplayName = "Mega: 256 KB of flash, 8 KB of SRAM from 0x200 (SP starts at 0x21FF), and 4 KB of EEPROM")]
    public void Memory()
    {
        var mega = new ArduinoMega2560();
        Assert.Equal(0x20000, mega.Cpu.ProgramMemory.Length);
        Assert.Equal(0x200, mega.Cpu.RegisterSpace);
        Assert.Equal(0x2200, mega.Cpu.Data.Length);
        Assert.Equal(0x21FF, mega.Cpu.SP);
        Assert.True(mega.Cpu.Pc22Bits);
        Assert.Equal(4096, ((EepromMemoryBackend)mega.EepromBackend).Memory.Length);
        Assert.Equal("Arduino Mega 2560 R3", mega.Name);
    }

    [Fact(DisplayName = "Mega: the header pins are D0 to D53 and A0 to A15, on the ports pins_arduino.h gives")]
    public void PinMap()
    {
        var mega = new ArduinoMega2560();
        IBoard board = mega;
        Assert.Equal(70, board.PinNames.Count);
        Assert.Equal("D0", board.PinNames[0]);
        Assert.Equal("D53", board.PinNames[53]);
        Assert.Equal("A0", board.PinNames[54]);
        Assert.Equal("A15", board.PinNames[69]);
        (string Name, AvrIoPort Port, int Bit)[] expected =
        [
            ("D0", mega.PortE, 0), ("D2", mega.PortE, 4), ("D4", mega.PortG, 5), ("D5", mega.PortE, 3),
            ("D9", mega.PortH, 6), ("D13", mega.PortB, 7), ("D14", mega.PortJ, 1), ("D15", mega.PortJ, 0),
            ("D20", mega.PortD, 1), ("D21", mega.PortD, 0), ("D22", mega.PortA, 0), ("D30", mega.PortC, 7),
            ("D38", mega.PortD, 7), ("D41", mega.PortG, 0), ("D42", mega.PortL, 7), ("D49", mega.PortL, 0),
            ("D50", mega.PortB, 3), ("D53", mega.PortB, 0), ("A0", mega.PortF, 0), ("A8", mega.PortK, 0),
            ("A15", mega.PortK, 7),
        ];
        foreach (var (name, port, bit) in expected)
        {
            var pin = (AvrDigitalPin)board.Pin(name);
            Assert.Same(port, pin.Port);
            Assert.Equal(bit, pin.Bit);
        }
        Assert.Throws<ArgumentException>(() => board.Pin("D54"));
        Assert.Throws<ArgumentOutOfRangeException>(() => mega.Pin(70));
    }

    [Fact(DisplayName = "Mega: port G has 6 pins; PG6 and PG7 read 0 and ignore writes")]
    public void PortGHasSixPins()
    {
        var mega = new ArduinoMega2560();
        var data = mega.Cpu.Data;
        mega.Cpu.WriteData(Atmega2560Configs.PortG.DDR, 0xFF);
        mega.Cpu.WriteData(Atmega2560Configs.PortG.PORT, 0xFF);
        Assert.Equal(0x3F, data[Atmega2560Configs.PortG.DDR]);
        Assert.Equal(0x3F, data[Atmega2560Configs.PortG.PORT]);
        Assert.Equal(0x3F, data[Atmega2560Configs.PortG.PIN]);
        mega.Cpu.WriteData(Atmega2560Configs.PortG.PIN, 0xC0); // toggles nothing
        Assert.Equal(0x3F, data[Atmega2560Configs.PortG.PORT]);
    }

    [Fact(DisplayName = "Mega: CALL pushes a 3-byte return address (the 17-bit program counter)")]
    public void CallPushesThreeBytes()
    {
        var mega = Load($"""
              jmp start
              .org {CodeStart}
        start:
              call sub
        done:
              rjmp done
        sub:
              in r20, 0x3D        ; SPL
              in r21, 0x3E        ; SPH
              ret
        """);
        mega.RunCycles(100);
        Assert.Equal(0x21FC, mega.Cpu.Data[20] | (mega.Cpu.Data[21] << 8));
        Assert.Equal(0x21FF, mega.Cpu.SP);
        Assert.Equal(CodeStart / 2 + 2, mega.Cpu.Data[0x21FE] << 8 | mega.Cpu.Data[0x21FF]);
    }

    /// <summary>
    /// A program with handlers for INT0 (vector 1), INT4 (vector 5), INT6 (vector 7), PCINT1 (vector 10), and the
    /// Timer/Counter5 overflow (vector 50), each counting in its own register (r20 to r24), that runs
    /// <paramref name="setup"/> and then sleeps in <paramref name="sleepMode"/> in a loop, or loops when it is null.
    /// </summary>
    private static ArduinoMega2560 InterruptProgram(string setup, int? sleepMode = null) => Load($"""
              jmp start
              .org 0x04
              jmp int0_handler
              .org 0x14
              jmp int4_handler
              .org 0x1C
              jmp int6_handler
              .org 0x28
              jmp pcint1_handler
              .org 0xC8
              jmp timer5_ovf_handler
              .org {CodeStart}
        start:
              clr r20
              clr r21
              clr r22
              clr r23
              clr r24
              {setup}
              {(null == sleepMode ? "" : $"ldi r16, {(sleepMode << 1) | 1}\n      out 0x33, r16")}
              sei
        main_loop:
              {(null == sleepMode ? "" : "sleep")}
              rjmp main_loop
        int0_handler:
              inc r20
              reti
        int4_handler:
              inc r21
              reti
        int6_handler:
              inc r22
              reti
        pcint1_handler:
              inc r23
              reti
        timer5_ovf_handler:
              inc r24
              reti
        """);

    [Fact(DisplayName = "Mega: INT6 (PE6, EICRB) on a rising edge sets INTF6 and runs vector 7")]
    public void Int6RisingEdge()
    {
        var mega = InterruptProgram($"""
              ldi r16, 0x30
              sts {EICRB}, r16    ; ISC61:0 = 11, rising edge
              ldi r16, 0x40
              out 0x1D, r16       ; EIMSK: INT6
        """);
        mega.RunCycles(200);
        mega.PortE.SetPin(6, true);
        mega.RunCycles(50);
        mega.PortE.SetPin(6, false);
        mega.RunCycles(50);
        Assert.Equal(1, mega.Cpu.Data[22]);
        Assert.Equal(0, mega.Cpu.Data[EIFR] & 0x40);
    }

    [Fact(DisplayName = "Mega: an INT0 edge wakes the CPU from power-down (INT3:0 edges are asynchronous)")]
    public void Int0EdgeWakesFromPowerDown()
    {
        var mega = InterruptProgram($"""
              ldi r16, 0x02
              sts {EICRA}, r16    ; ISC01:0 = 10, falling edge
              ldi r16, 0x01
              out 0x1D, r16       ; EIMSK: INT0
        """, AvrPowerManagement.PowerDown);
        mega.RunCycles(500);
        Assert.True(mega.Cpu.Sleeping);
        Assert.True(mega.PortD.PinLevel(0)); // PD0 is SCL, which the I2C bus holds high
        mega.PortD.SetPin(0, false);
        mega.RunCycles(20_000); // 16K CK start-up
        Assert.Equal(1, mega.Cpu.Data[20]);
    }

    [Fact(DisplayName = "Mega: an INT4 edge does not wake the CPU from power-down (INT7:4 edges need the I/O clock)")]
    public void Int4EdgeDoesNotWakeFromPowerDown()
    {
        var mega = InterruptProgram($"""
              ldi r16, 0x03
              sts {EICRB}, r16    ; ISC41:0 = 11, rising edge
              ldi r16, 0x10
              out 0x1D, r16       ; EIMSK: INT4
        """, AvrPowerManagement.PowerDown);
        mega.RunCycles(500);
        mega.PortE.SetPin(4, true);
        mega.RunCycles(20_000);
        Assert.Equal(0, mega.Cpu.Data[21]);
        Assert.True(mega.Cpu.Sleeping);
    }

    [Fact(DisplayName = "Mega: INT4 at a low level wakes the CPU from power-down")]
    public void Int4LowLevelWakesFromPowerDown()
    {
        var mega = InterruptProgram("""
              ldi r16, 0x10
              out 0x1D, r16       ; EIMSK: INT4, ISC41:0 = 00, low level
              ldi r16, 0x10
              out 0x0E, r16       ; PORTE: the pull-up on PE4
        """, AvrPowerManagement.PowerDown);
        mega.PortE.SetPin(4, true);
        mega.RunCycles(500);
        Assert.True(mega.Cpu.Sleeping);
        mega.PortE.SetPin(4, false);
        mega.RunCycles(20_000);
        Assert.NotEqual(0, mega.Cpu.Data[21]);
    }

    [Fact(DisplayName = "Mega: PCINT8 (PE0) and PCINT15 (PJ6) share PCMSK1 and PCIF1; an unmasked pin does nothing")]
    public void PinChangeGroup1SpansPortsEAndJ()
    {
        var mega = InterruptProgram($"""
              ldi r16, 0x02
              sts {PCICR}, r16    ; PCIE1
              ldi r16, 0x81
              sts {PCMSK1}, r16   ; PCINT15 (PJ6) and PCINT8 (PE0)
        """);
        mega.RunCycles(200);
        mega.PortE.SetPin(0, true);
        mega.RunCycles(50);
        Assert.Equal(1, mega.Cpu.Data[23]);
        mega.PortJ.SetPin(6, true);
        mega.RunCycles(50);
        Assert.Equal(2, mega.Cpu.Data[23]);
        mega.PortJ.SetPin(5, true); // PCINT14, not in PCMSK1
        mega.RunCycles(50);
        Assert.Equal(2, mega.Cpu.Data[23]);
        Assert.Equal(0, mega.Cpu.Data[PCIFR] & 0x02);
    }

    [Fact(DisplayName = "Mega: the Timer/Counter5 overflow runs vector 50; PRR1.PRTIM5 stops the timer")]
    public void Timer5OverflowAndPowerReduction()
    {
        var mega = InterruptProgram($"""
              ldi r16, 0x01
              sts 0x73, r16       ; TIMSK5: TOIE5
              sts {TCCR5B}, r16   ; CS50: no prescaling
        """);
        mega.RunCycles(0x10000 + 400);
        Assert.Equal(1, mega.Cpu.Data[24]);
        mega.Cpu.WriteData(PRR1, 0x20); // PRTIM5
        int count = mega.Cpu.ReadData(TCNT5);
        Assert.Equal(0, count); // the registers read 0 while PRR stops the timer
        mega.RunCycles(0x20000);
        Assert.Equal(1, mega.Cpu.Data[24]);
        mega.Cpu.WriteData(PRR1, 0);
        mega.RunCycles(0x10000);
        Assert.Equal(2, mega.Cpu.Data[24]);
    }

    [Fact(DisplayName = "Mega: USART1 and USART3 transmit from their own registers; PRR1.PRUSART1 blocks USART1's")]
    public void UsartsOneAndThree()
    {
        var mega = new ArduinoMega2560();
        var sent1 = new List<byte>();
        var sent3 = new List<byte>();
        mega.Usart1.OnByteTransmit = sent1.Add;
        mega.Usart3.OnByteTransmit = sent3.Add;
        mega.Cpu.WriteData(UCSR1B, 0x08); // TXEN1
        mega.Cpu.WriteData(UCSR3B, 0x08); // TXEN3
        mega.Cpu.WriteData(UDR1, 0x31);
        mega.Cpu.WriteData(UDR3, 0x33);
        Assert.Equal([0x31], sent1);
        Assert.Equal([0x33], sent3);
        mega.Cpu.WriteData(UBRR1L, 103);
        mega.Cpu.WriteData(PRR1, 0x01); // PRUSART1
        Assert.Equal(0, mega.Cpu.ReadData(UBRR1L));
        mega.Cpu.WriteData(PRR1, 0);
        Assert.Equal(103, mega.Cpu.ReadData(UBRR1L));
        mega.Cpu.WriteData(PRR0, 0x02); // PRUSART0 leaves USART1 running
        Assert.Equal(103, mega.Cpu.ReadData(UBRR1L));
    }

    /// <summary>Converts the input that <paramref name="admux"/> and <paramref name="adcsrb"/> select; returns the
    /// 10-bit result.</summary>
    private static int Convert(ArduinoMega2560 mega, byte admux, byte adcsrb)
    {
        mega.Cpu.WriteData(ADMUX, admux);
        mega.Cpu.WriteData(ADCSRB, adcsrb);
        mega.Cpu.WriteData(ADCSRA, 0xC7); // ADEN, ADSC, prescaler 128
        mega.RunCycles(25 * 128 + 10);
        Assert.Equal(0, mega.Cpu.Data[ADCSRA] & 0x40);
        return mega.Cpu.Data[ADCL] | (mega.Cpu.Data[ADCH] << 8);
    }

    [Fact(DisplayName = "Mega: the ADC reads A8 to A15 with MUX5, and the differential inputs in two's complement")]
    public void AdcInputs()
    {
        var mega = new ArduinoMega2560();
        mega.Adc!.ArefCapacitor = null; // an ideal reference: these conversions change it from one to the next
        for (int channel = 0; 16 > channel; ++channel)
        {
            mega.SetAnalogVoltage(channel, 0.1 * channel);
        }
        // Single-ended against AVCC (REFS1:0 = 01): ADC13 is 1.3 V.
        Assert.Equal((int)Math.Floor(1.3 / 5 * 1024), Convert(mega, 0x45, 0x08));
        // 001001: ADC1 - ADC0 at 10x against 2.56 V (REFS1:0 = 11): 512 * 10 * 0.1 / 2.56 = 200.
        Assert.Equal(200, Convert(mega, 0xC9, 0x00));
        // 010000: ADC0 - ADC1 at 1x: 512 * -0.1 / 2.56 = -20 = 0x3EC.
        Assert.Equal(0x3EC, Convert(mega, 0xD0, 0x00));
        // 101001: ADC9 - ADC8 at 10x: 200.
        Assert.Equal(200, Convert(mega, 0xC9, 0x08));
        // 1.16 V on ADC15 against 2.56 V is 1.16 * 1024 / 2.56 = 464 exactly, though the floating-point quotient is
        // just below it.
        mega.SetAnalogVoltage(15, 1.16);
        Assert.Equal(464, Convert(mega, 0xC7, 0x08));
        // A difference beyond the range saturates: ADC3 - ADC2 at 200x (001111) is 512 * 200 * 0.1 / 2.56 > 511.
        Assert.Equal(0x1FF, Convert(mega, 0xCF, 0x00));
        // 011110: the 1.1 V bandgap against 2.56 V.
        Assert.Equal((int)Math.Floor(1.1 / 2.56 * 1024), Convert(mega, 0xDE, 0x00));
    }

    [Fact(DisplayName = "Mega: DIDR2 disables the digital inputs of A8 to A15 (port K)")]
    public void Didr2()
    {
        var mega = new ArduinoMega2560();
        mega.PortK.SetPin(3, true);
        Assert.True(mega.PortK.PinLevel(3));
        mega.Cpu.WriteData(0x7D, 0x08); // ADC11D
        Assert.False(mega.PortK.PinLevel(3));
        mega.Cpu.WriteData(0x7D, 0);
        Assert.True(mega.PortK.PinLevel(3));
    }

    [Fact(DisplayName = "Mega: the comparator compares AIN0 (PE2) with ADC9 when ACME, MUX5, and MUX2:0 = 001 select it")]
    public void ComparatorMultiplexer()
    {
        var mega = new ArduinoMega2560();
        mega.Comparator.SetInputVoltages(2.0, 3.0); // AIN0 (not on a header) and AIN1 (D5)
        mega.SetAnalogVoltage("A1", 4.0);
        mega.SetAnalogVoltage("A9", 1.0);
        mega.RunCycles(8); // the comparator's propagation delay and output synchronizer (6 cycles to rise, 4 to fall)
        Assert.False(mega.Comparator.Output);
        mega.Cpu.WriteData(ADMUX, 0x01);
        mega.Cpu.WriteData(ADCSRB, 0x40); // ACME: ADC1
        mega.RunCycles(8); // the comparator's propagation delay and output synchronizer (6 cycles to rise, 4 to fall)
        Assert.False(mega.Comparator.Output);
        mega.Cpu.WriteData(ADCSRB, 0x48); // ACME and MUX5: ADC9
        mega.RunCycles(8); // the comparator's propagation delay and output synchronizer (6 cycles to rise, 4 to fall)
        Assert.True(mega.Comparator.Output);
        Assert.Equal(0x20, mega.Cpu.Data[ACSR] & 0x20);
        mega.SetAnalogVoltage("D5", 1.5); // AIN1
        Assert.Equal(1.5, mega.Comparator.Ain1Volts);
    }

    [Fact(DisplayName = "Mega: SIGRD reads the signature 1E 98 01; the default fuses are the Mega's with BOOTRST unprogrammed")]
    public void SignatureAndFuses()
    {
        var mega = Load($"""
              jmp start
              .org {CodeStart}
        start:
              ldi r30, 0
              ldi r31, 0
              ldi r16, 0x21       ; SIGRD | SPMEN
              out 0x37, r16
              lpm r20, Z
              ldi r30, 2
              out 0x37, r16
              lpm r21, Z
              ldi r30, 4
              out 0x37, r16
              lpm r22, Z
        done:
              rjmp done
        """);
        mega.RunCycles(100);
        Assert.Equal([0x1E, 0x98, 0x01], mega.Cpu.Data[20..23]);
        Assert.Equal(0xFF, mega.Fuses.Low);
        Assert.Equal(0xD9, mega.Fuses.High);
        Assert.Equal(0xFD, mega.Fuses.Extended);
        Assert.Equal(4096, mega.Fuses.BootSizeWords);
        Assert.Equal(0x1F000, mega.Fuses.BootStartWord);
        Assert.Equal(2.7, mega.Fuses.BrownOutVolts);
        Assert.Equal(0x1FE00, (AvrFuses.Atmega2560 with { High = 0xDF }).BootStartWord);
    }

    [Fact(DisplayName = "Mega: a boot loader at 0x1F000 writes a 128-word page above 128 KB, addressed with RAMPZ")]
    public void SelfProgrammingWithRampz()
    {
        // BOOTRST programmed (high fuse 0xD8): reset starts the boot loader section at word 0x1F000 (byte 0x3E000).
        // The page is at word 0x10080 (byte 0x20100): RAMPZ = 2, Z = 0x0100. Word n of the page is 0xA500 + n.
        var mega = Load("""
              .org 0x3E000
              ldi r16, 0x02
              out 0x3B, r16       ; RAMPZ
              ldi r30, 0x00
              ldi r31, 0x01
              ldi r17, 128
              clr r0
              ldi r16, 0xA5
              mov r1, r16
        fill:
              ldi r16, 0x01       ; SPMEN: load R1:R0 into the page buffer
              out 0x37, r16
              spm
              inc r0
              adiw r30, 2
              dec r17
              brne fill
              ldi r30, 0x00
              ldi r31, 0x01
              ldi r16, 0x03       ; PGERS | SPMEN
              out 0x37, r16
              spm
        wait_erase:
              in r16, 0x37
              sbrc r16, 0
              rjmp wait_erase
              ldi r16, 0x05       ; PGWRT | SPMEN
              out 0x37, r16
              spm
        wait_write:
              in r16, 0x37
              sbrc r16, 0
              rjmp wait_write
              ldi r20, 0xAA
        done:
              rjmp done
        """, AvrFuses.Atmega2560 with { High = 0xD8 });
        Assert.Equal(0x1F000, mega.Cpu.PC);
        mega.RunMilliseconds(12);
        Assert.Equal(0xAA, mega.Cpu.Data[20]);
        for (int word = 0; 128 > word; ++word)
        {
            Assert.Equal(0xA500 + word, mega.Cpu.ProgramMemory[0x10080 + word]);
        }
        // The next page, and the page that Z alone (without RAMPZ) addresses, keep their contents.
        Assert.Equal(0, mega.Cpu.ProgramMemory[0x10080 + 128]);
        Assert.Equal(0, mega.Cpu.ProgramMemory[0x0080]);
    }

    [Fact(DisplayName = "Mega: MCUCR has no BODS; JTD changes only when written twice within 4 cycles")]
    public void McuControl()
    {
        var mega = Load($"""
              jmp start
              .org {CodeStart}
        start:
              ldi r16, 0x60
              out 0x35, r16       ; BODS | BODSE: no such bits
              in r23, 0x35
              ldi r16, 0x40
              out 0x35, r16
              in r20, 0x35
              ldi r16, 0x80
              out 0x35, r16       ; JTD once
              in r21, 0x35
              out 0x35, r16       ; JTD again within 4 cycles
              in r22, 0x35
        done:
              rjmp done
        """);
        mega.RunCycles(100);
        Assert.Equal(0, mega.Cpu.Data[23]);
        Assert.Equal(0, mega.Cpu.Data[20]);
        Assert.Equal(0, mega.Cpu.Data[21]);
        Assert.Equal(0x80, mega.Cpu.Data[22]);
        Assert.Equal(0x80, mega.Cpu.Data[MCUCR]);
    }

    [Fact(DisplayName = "Mega: the power-on reset releases above 1.4 V and holds below 1.3 V; the BOD level is 2.7 V")]
    public void PowerOnReset()
    {
        var mega = new ArduinoMega2560();
        mega.SupplyVolts = 1.25;
        Assert.True(mega.HeldInReset);
        mega.SupplyVolts = 1.35;
        Assert.True(mega.HeldInReset);
        mega.SupplyVolts = 5.0;
        mega.RunCycles(ArduinoMega2560.ResetTimeoutCycles + 10);
        Assert.False(mega.HeldInReset);
        Assert.Equal(0x01, mega.Cpu.Data[0x54]); // PORF
        mega.SupplyVolts = 2.6;
        mega.RunCycles(100);
        Assert.True(mega.HeldInReset);
        Assert.Equal(0x04, mega.Cpu.Data[0x54] & 0x04); // BORF
    }

    [Fact(DisplayName = "Mega: Timer/Counter1 in fast PWM drives OC1C (PB7, D13) as it drives OC1A (PB5, D11)")]
    public void FastPwmChannelC()
    {
        var mega = new ArduinoMega2560();
        mega.Cpu.WriteData(Atmega2560Configs.PortB.DDR, 0xA0);
        mega.Cpu.WriteData(0x89, 0);
        mega.Cpu.WriteData(0x88, 64); // OCR1A
        mega.Cpu.WriteData(0x8D, 0);
        mega.Cpu.WriteData(0x8C, 64); // OCR1C
        mega.Cpu.WriteData(0x80, 0x89); // TCCR1A: COM1A1, COM1C1, WGM10
        mega.Cpu.WriteData(0x81, 0x09); // TCCR1B: WGM12 (fast PWM, 8-bit), CS10
        mega.RunCycles(300);
        int highA = 0, highC = 0;
        for (int sample = 0; 2560 > sample; ++sample)
        {
            mega.RunCycles(1);
            highA += PinState.High == mega.GetPinState(11) ? 1 : 0;
            highC += PinState.High == mega.GetPinState(13) ? 1 : 0;
        }
        Assert.InRange(highC, 10 * 64, 10 * 65); // ten periods of 256 cycles
        Assert.Equal(highA, highC);
    }

    [Fact(DisplayName = "Mega: the board's pull-up resistors hold SDA (D20) and SCL (D21) high without the internal pull-ups")]
    public void I2cPullUpResistors()
    {
        var mega = new ArduinoMega2560();
        Assert.True(mega.I2cBus!.PullUpResistors);
        mega.Cpu.WriteData(0xBC, 0x04); // TWCR: TWEN
        Assert.Equal(0, mega.Cpu.Data[Atmega2560Configs.PortD.PORT]);
        Assert.True(mega.PortD.PinLevel(0));
        Assert.True(mega.PortD.PinLevel(1));
    }

    [Fact(DisplayName = "Mega: OCF1C requests vector 19 when OCIE1C is set after it; writing 1 to OCF1C withdraws the request")]
    public void CompareMatchCInterrupt()
    {
        var mega = Load($"""
              jmp start
              .org 0x4C
              jmp compc_handler
              .org {CodeStart}
        start:
              clr r20
              ldi r16, 0
              sts 0x8D, r16
              ldi r16, 100
              sts 0x8C, r16       ; OCR1C = 100
              ldi r16, 0x01
              sts 0x81, r16       ; TCCR1B: CS10
        loop:
              rjmp loop
        compc_handler:
              inc r20
              reti
        """);
        var cpu = mega.Cpu;
        mega.RunCycles(400); // a compare match with OCIE1C clear and interrupts disabled
        Assert.Equal(0x08, cpu.Data[0x36] & 0x08); // TIFR1.OCF1C
        cpu.WriteData(0x6F, 0x08); // TIMSK1: OCIE1C, after the flag
        cpu.Data[0x5F] |= 0x80; // SREG.I
        mega.RunCycles(50);
        Assert.Equal(1, cpu.Data[20]);
        Assert.Equal(0, cpu.Data[0x36] & 0x08); // cleared by taking the interrupt
        cpu.Data[0x5F] &= 0x7F; // interrupts disabled again
        mega.RunCycles(0x10000); // the next match: requested, but not taken
        Assert.Equal(0x08, cpu.Data[0x36] & 0x08);
        cpu.WriteData(0x36, 0x08); // writing 1 clears OCF1C and the request
        cpu.Data[0x5F] |= 0x80;
        mega.RunCycles(50);
        Assert.Equal(1, cpu.Data[20]);
    }

    [Fact(DisplayName = "Mega: the output compare modulator gives PB7 (D13) OC0A AND OC1C with PORTB7 = 0, and OR with 1")]
    public void OutputCompareModulator()
    {
        var mega = new ArduinoMega2560();
        var cpu = mega.Cpu;
        bool Pb7() => PinState.High == mega.GetPinState(13);
        cpu.WriteData(Atmega2560Configs.PortB.DDR, 0x80);
        cpu.WriteData(0x44, 0xC0); // TCCR0A: COM0A1:0 = 11, set OC0A at a compare match (normal mode)
        cpu.WriteData(0x45, 0x80); // TCCR0B: FOC0A, so OC0A = 1
        Assert.True(Pb7()); // OC0A alone drives the pin
        cpu.WriteData(0x80, 0x08); // TCCR1A: COM1C1:0 = 10, clear OC1C at a compare match
        cpu.WriteData(0x82, 0x20); // TCCR1C: FOC1C, so OC1C = 0
        Assert.False(Pb7()); // PORTB7 = 0: 1 AND 0
        cpu.WriteData(Atmega2560Configs.PortB.PORT, 0x80);
        Assert.True(Pb7()); // PORTB7 = 1: 1 OR 0
        cpu.WriteData(0x80, 0x0C); // TCCR1A: COM1C1:0 = 11, set OC1C
        cpu.WriteData(0x82, 0x20); // FOC1C: OC1C = 1
        cpu.WriteData(Atmega2560Configs.PortB.PORT, 0);
        Assert.True(Pb7()); // 1 AND 1
        cpu.WriteData(0x80, 0); // OC1C disconnected: OC0A alone again
        cpu.WriteData(0x44, 0x80); // COM0A1:0 = 10, clear OC0A
        cpu.WriteData(0x45, 0x80); // FOC0A: OC0A = 0
        Assert.False(Pb7());
        cpu.WriteData(Atmega2560Configs.PortB.PORT, 0x80); // PORTB7 does not drive the pin while OC0A overrides it
        Assert.False(Pb7());
    }

    [Fact(DisplayName = "Mega: the ADC reports the first conversion after a reference change and a differential conversion within 125 us")]
    public void AdcSettlingReports()
    {
        var mega = new ArduinoMega2560();
        var issues = new List<AdcSettlingIssue>();
        mega.Adc!.UnsettledConversion += issues.Add;
        Convert(mega, 0x40, 0x00); // AVCC (changed from AREF), ADC0
        Assert.Equal([AdcSettlingIssue.FirstAfterReferenceChange], issues);
        issues.Clear();
        Convert(mega, 0x41, 0x00); // the same reference, ADC1: nothing to report
        Assert.Empty(issues);
        Convert(mega, 0x49, 0x00); // ADC1 - ADC0 at 10x, just selected
        Assert.Equal([AdcSettlingIssue.DifferentialNotSettled], issues);
        issues.Clear();
        mega.RunCycles(125 * 16);
        Convert(mega, 0x49, 0x00); // the same differential input, 125 us later
        Assert.Empty(issues);
        Convert(mega, 0xC9, 0x00); // the 2.56 V reference: both reports
        Assert.Equal([AdcSettlingIssue.FirstAfterReferenceChange, AdcSettlingIssue.DifferentialNotSettled], issues);
        issues.Clear();
        mega.Cpu.WriteData(ADMUX, 0xCB); // ADC1 - ADC0 at 200x: a new differential input
        mega.RunCycles(100 * 16);
        Convert(mega, 0xCB, 0x00); // 100 us later: not settled
        Assert.Equal([AdcSettlingIssue.DifferentialNotSettled], issues);
        issues.Clear();
        mega.Cpu.WriteData(ADMUX, 0xC9); // ADC1 - ADC0 at 10x
        mega.RunCycles(130 * 16);
        Convert(mega, 0xC9, 0x00); // 130 us later: settled
        Assert.Empty(issues);
    }

    [Fact(DisplayName = "Mega: with JTAGEN programmed, PF4 to PF7 belong to JTAG (pull-ups on TCK, TMS, TDI) until JTD is written twice")]
    public void JtagPins()
    {
        var mega = new ArduinoMega2560(fuses: AvrFuses.Atmega2560 with { High = 0x99 }); // the factory high fuse
        var cpu = mega.Cpu;
        int pinF = Atmega2560Configs.PortF.PIN;
        cpu.WriteData(Atmega2560Configs.PortF.DDR, 0xF0);
        cpu.WriteData(Atmega2560Configs.PortF.PORT, 0x00);
        Assert.Equal(0xB0, cpu.Data[pinF] & 0xF0); // TCK, TMS, TDI pulled up; TDO tri-stated
        Assert.Equal(PinState.InputPullUp, mega.GetPinState(ArduinoMega2560.A0 + 4));
        Assert.Equal(PinState.Input, mega.GetPinState(ArduinoMega2560.A0 + 6));
        cpu.WriteData(MCUCR, 0x80);
        Assert.Equal(0xB0, cpu.Data[pinF] & 0xF0); // JTD written once: no change
        cpu.WriteData(MCUCR, 0x80);
        Assert.Equal(0x00, cpu.Data[pinF] & 0xF0); // JTD set: the port's outputs, low
        Assert.Equal(PinState.Low, mega.GetPinState(ArduinoMega2560.A0 + 4));
        mega.PressReset(); // JTD is 0 after a reset: JTAG has the pins again
        Assert.Equal(0xB0, cpu.Data[pinF] & 0xF0);
        var unprogrammed = new ArduinoMega2560(); // the Mega's fuses: JTAGEN unprogrammed
        unprogrammed.Cpu.WriteData(Atmega2560Configs.PortF.DDR, 0xF0);
        Assert.Equal(PinState.Low, unprogrammed.GetPinState(ArduinoMega2560.A0 + 4));
    }

    [Fact(DisplayName = "Mega: with AS2 set, TOSC1 (PG4) and TOSC2 (PG3) are disconnected from port G")]
    public void OscillatorPins()
    {
        var mega = new ArduinoMega2560();
        var cpu = mega.Cpu;
        cpu.WriteData(Atmega2560Configs.PortG.DDR, 0x18);
        cpu.WriteData(Atmega2560Configs.PortG.PORT, 0x18);
        Assert.Equal(0x18, cpu.Data[Atmega2560Configs.PortG.PIN] & 0x18);
        cpu.WriteData(0xB6, 0x20); // ASSR: AS2
        Assert.Equal(0, cpu.Data[Atmega2560Configs.PortG.PIN] & 0x18);
        Assert.Equal(PinState.Input, mega.PortG.GetPinState(4));
        Assert.Equal(PinState.Input, mega.PortG.GetPinState(3));
        cpu.WriteData(0xB6, 0);
        Assert.Equal(PinState.High, mega.PortG.GetPinState(4));
    }

    [Fact(DisplayName = "Mega: differential conversions that free running mode starts take 14 ADC clocks; the first takes 25")]
    public void DifferentialFreeRunningTiming()
    {
        var mega = new ArduinoMega2560();
        var issues = new List<AdcSettlingIssue>();
        mega.Adc!.UnsettledConversion += issues.Add;
        var starts = new List<long>();
        var convert = mega.Adc.OnAdcRead;
        mega.Adc.OnAdcRead = input =>
        {
            starts.Add(mega.Cpu.Cycles);
            convert(input);
        };
        mega.Cpu.WriteData(ADMUX, 0xC9); // ADC1 - ADC0 at 10x, 2.56 V
        mega.RunCycles(130 * 16); // settled
        mega.Cpu.WriteData(ADCSRB, 0x00); // ADTS = 0: free running
        mega.Cpu.WriteData(ADCSRA, 0xE7); // ADEN, ADSC, ADATE, prescaler 128
        mega.RunCycles(60 * 128);
        Assert.True(4 <= starts.Count);
        Assert.Equal(25 * 128, starts[1] - starts[0]);
        Assert.Equal(14 * 128, starts[2] - starts[1]);
        Assert.Equal(14 * 128, starts[3] - starts[2]);
        Assert.DoesNotContain(AdcSettlingIssue.DifferentialAutoTriggered, issues); // free running gives valid results
    }

    [Fact(DisplayName = "Mega: an auto-triggered differential conversion after the first is reported; turning ADEN off and on avoids it")]
    public void DifferentialAutoTrigger()
    {
        var mega = new ArduinoMega2560();
        var issues = new List<AdcSettlingIssue>();
        mega.Adc!.UnsettledConversion += issues.Add;
        var cpu = mega.Cpu;
        cpu.WriteData(ADMUX, 0xC9);
        mega.RunCycles(130 * 16);
        cpu.WriteData(ADCSRB, 0x04); // ADTS = 100: Timer/Counter0 overflow
        cpu.WriteData(ADCSRA, 0xA7); // ADEN, ADATE, prescaler 128
        cpu.WriteData(0x45, 0x01); // TCCR0B: Timer/Counter0, no prescaling: an overflow each 256 cycles
        mega.RunCycles(300); // the first trigger: an extended conversion
        Assert.DoesNotContain(AdcSettlingIssue.DifferentialAutoTriggered, issues);
        issues.Clear();
        mega.RunCycles(26 * 128);
        cpu.WriteData(0x35, 0x01); // TIFR0: clear TOV0, so the next overflow is a new trigger
        mega.RunCycles(300);
        Assert.Equal([AdcSettlingIssue.DifferentialAutoTriggered], issues);
    }
}

