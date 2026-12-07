// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit;
using UBoardSim.Components;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Core.Assembler;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// The USI of the ATtiny25/45/85, ATtiny24/44/84, and ATtiny2313A/4313. Reference: ATtiny25/45/85 datasheet (Atmel
/// document 2586Q), section "USI – Universal Serial Interface" (its SPI master example, Tables 15-1 and 15-2, and the
/// register descriptions); Atmel application note AVR310 (USI TWI master).
/// </summary>
public class UsiTests
{
    // ATtiny85 data-space addresses (I/O address + 0x20)
    private const int PINB = 0x36, DDRB = 0x37, PORTB = 0x38, USICR = 0x2D, USISR = 0x2E, USIDR = 0x2F, USIBR = 0x30,
        PRR = 0x40, TCCR0A = 0x4A, TCCR0B = 0x53, OCR0A = 0x49;

    // PB0 is DI/SDA, PB1 DO, and PB2 USCK/SCL.
    private const int DI = 0, DO = 1, USCK = 2;

    private static readonly PartLibrary Library = PartLibrary.Builtin();

    private static AttinyX5Chip Chip(string source = "loop: rjmp loop")
    {
        var chip = new AttinyX5Chip();
        var result = AvrAssembler.Assemble(source);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        chip.LoadProgram(result.ToBinary());
        return chip;
    }

    private static bool Level(AvrBoard chip, int pin) => chip.Port('B').PinLevel(pin);

    [Fact(DisplayName = "USI: the datasheet's three-wire master sends a byte MSB first on DO, set up before each rising USCK edge, and shifts in the slave's byte from DI")]
    public void ThreeWireMaster()
    {
        var chip = Chip("""
                  ldi r16, 0x06
                  out 0x17, r16   ; DDRB: DO and USCK outputs
                  ldi r17, 0xA5
                  out 0x0F, r17   ; USIDR
                  ldi r16, 0x40
                  out 0x0E, r16   ; USISR: clear USIOIF, counter 0
                  ldi r16, 0x1B   ; USIWM0 | USICS1 | USICLK | USITC
            loop: out 0x0D, r16
                  sbis 0x0E, 6
                  rjmp loop
                  in r18, 0x0F
                  sts 0x100, r18
            done: rjmp done
            """);
        var port = chip.Port('B');
        int sent = 0, risingEdges = 0, slaveBit = 7;
        const int slaveByte = 0x3C;
        port.SetPin(DI, 0 != (slaveByte & 0x80));
        port.PinChanged += (pin, level) =>
        {
            if (USCK != pin)
            {
                return;
            }
            if (level)
            {
                sent = (sent << 1) | (port.PinLevel(DO) ? 1 : 0);
                ++risingEdges;
            }
            else if (0 < slaveBit)
            {
                // The slave sets its next bit on the falling edge (SPI mode 0).
                --slaveBit;
                port.SetPin(DI, 0 != (slaveByte & (1 << slaveBit)));
            }
        };
        chip.RunCycles(1000);
        Assert.Equal(8, risingEdges);
        Assert.Equal(0xA5, sent);
        Assert.Equal(slaveByte, chip.Cpu.Data[0x100]);
        Assert.Equal(slaveByte, chip.Cpu.Data[USIBR]);
        Assert.False(Level(chip, USCK)); // 16 toggles: back low
    }

    [Fact(DisplayName = "USI: a three-wire slave counts both USCK edges, shifts DI in on the rising edge, and changes DO on the falling edge; 16 edges overflow and fill USIBR")]
    public void ThreeWireSlave()
    {
        var chip = Chip();
        chip.Cpu.WriteData(DDRB, 1 << DO);
        chip.Cpu.WriteData(USICR, 0x18); // USIWM0 | USICS1: three-wire, external clock, positive edge
        chip.Cpu.WriteData(USIDR, 0x96);
        chip.RunCycles(2); // a clock in the same cycle as a USIDR write does not shift
        var port = chip.Port('B');
        port.SetPin(USCK, false);
        Assert.True(Level(chip, DO)); // the latch is open while USCK is low: bit 7 at once
        int sent = 0;
        const int masterByte = 0x5A;
        for (int bit = 7; 0 <= bit; --bit)
        {
            port.SetPin(DI, 0 != (masterByte & (1 << bit)));
            port.SetPin(USCK, true);
            sent = (sent << 1) | (Level(chip, DO) ? 1 : 0);
            port.SetPin(DI, 0 == (masterByte & (1 << bit))); // DI after the edge does not count
            bool doAfterRise = Level(chip, DO);
            port.SetPin(USCK, false);
            chip.RunCycles(1); // DO changes a cycle after the falling edge
            if (7 == bit)
            {
                Assert.Equal(2, chip.Cpu.Data[USISR] & 0x0F); // both edges counted
                Assert.True(doAfterRise); // DO held through the high half
                Assert.False(Level(chip, DO)); // the next bit (0) appears on the falling edge
            }
        }
        Assert.Equal(0x96, sent);
        Assert.Equal(masterByte, chip.Cpu.Data[USIDR]);
        Assert.Equal(masterByte, chip.Cpu.Data[USIBR]);
        Assert.Equal(0x40, chip.Cpu.Data[USISR] & 0x4F); // USIOIF, counter 0
    }

    [Fact(DisplayName = "USI: with USICS1:0 = 00, a USICLK strobe shifts and counts once and DO follows at once; with 10 and 11 the latch follows the clock edge chosen")]
    public void SoftwareStrobeAndNegativeEdge()
    {
        var chip = Chip();
        chip.Cpu.WriteData(DDRB, 1 << DO);
        chip.Port('B').SetPin(DI, true);
        chip.Cpu.WriteData(USICR, 0x10); // three-wire, no clock
        chip.Cpu.WriteData(USIDR, 0x80);
        Assert.True(Level(chip, DO));
        chip.RunCycles(2);
        chip.Cpu.WriteData(USICR, 0x12); // USICLK strobe
        Assert.Equal(0x01, chip.Cpu.Data[USIDR]); // DI (high) shifted in
        Assert.False(Level(chip, DO));
        Assert.Equal(1, chip.Cpu.Data[USISR] & 0x0F);
        Assert.Equal(0x10, chip.Cpu.ReadData(USICR)); // USICLK and USITC read 0

        // USICS1:0 = 11: shifts on the falling edge; the latch is open while USCK is high.
        var slave = Chip();
        var port = slave.Port('B');
        slave.Cpu.WriteData(DDRB, 1 << DO);
        port.SetPin(USCK, true);
        port.SetPin(DI, false);
        slave.Cpu.WriteData(USICR, 0x1C);
        slave.Cpu.WriteData(USIDR, 0x40);
        slave.RunCycles(2);
        Assert.False(Level(slave, DO));
        port.SetPin(USCK, false); // shift
        Assert.Equal(0x80, slave.Cpu.Data[USIDR]);
        Assert.False(Level(slave, DO)); // latched before the shift
        port.SetPin(USCK, true);
        slave.RunCycles(1);
        Assert.True(Level(slave, DO));
    }

    [Fact(DisplayName = "USI: with USICS1:0 = 01, each Timer/Counter0 compare match A shifts and counts")]
    public void TimerClock()
    {
        var chip = Chip();
        chip.Port('B').SetPin(DI, true);
        chip.Cpu.WriteData(USICR, 0x14); // three-wire, Timer/Counter0 compare match
        chip.Cpu.WriteData(OCR0A, 9);
        chip.Cpu.WriteData(TCCR0A, 0x02); // CTC
        chip.Cpu.WriteData(TCCR0B, 0x01); // clk/1: a match every 10 cycles
        chip.RunCycles(55);
        Assert.Equal(5, chip.Cpu.Data[USISR] & 0x0F);
        Assert.Equal(0x1F, chip.Cpu.Data[USIDR]);
        chip.RunCycles(110);
        Assert.Equal(0x40, chip.Cpu.Data[USISR] & 0x40); // 16 matches: overflow
    }

    [Fact(DisplayName = "USI: two-wire mode drives SDA and SCL open drain with no pull-ups, detects a start and holds SCL low from its next falling edge until USISIF is cleared, flags a stop, and reports a collision")]
    public void TwoWireStartStopAndHold()
    {
        var chip = Chip();
        var port = chip.Port('B');
        chip.Cpu.WriteData(PORTB, (1 << DI) | (1 << USCK));
        port.SetPin(USCK, true); // the bus's pull-ups hold SCL high
        Assert.True(Level(chip, DI)); // the pull-up holds SDA high
        chip.Cpu.WriteData(USICR, 0x28); // USIWM1 | USICS1
        Assert.False(Level(chip, DI)); // pull-ups off: nothing pulls SDA up, and its fall is a start
        Assert.Equal(0x80, chip.Cpu.Data[USISR] & 0x80);
        port.SetPin(DI, true);
        chip.Cpu.WriteData(USISR, 0xF0); // clear the flags and the counter
        chip.Cpu.WriteData(DDRB, 1 << USCK); // SCL enabled, SDA input
        Assert.Equal(0, chip.Cpu.Data[USISR]);
        port.SetPin(DI, false); // start
        Assert.Equal(0x80, chip.Cpu.Data[USISR] & 0x80);
        Assert.True(Level(chip, USCK)); // not held until SCL falls
        port.SetPin(USCK, false);
        port.SetPin(USCK, true); // the master lets go, but the slave holds SCL
        Assert.False(Level(chip, USCK));
        chip.Cpu.WriteData(USISR, 0x80); // clearing USISIF releases SCL
        Assert.True(Level(chip, USCK));

        port.SetPin(DI, true); // stop: SDA rises while SCL is high
        Assert.Equal(0x20, chip.Cpu.Data[USISR] & 0x20);
        chip.Cpu.WriteData(USISR, 0x20);
        Assert.Equal(0, chip.Cpu.Data[USISR] & 0x20);

        // USIDC: USIDR bit 7 (1) against SDA held low by another device.
        chip.Cpu.WriteData(USIDR, 0x80);
        port.SetPin(DI, false);
        Assert.Equal(0x10, chip.Cpu.ReadData(USISR) & 0x10);
        port.SetPin(DI, true);
        Assert.Equal(0, chip.Cpu.ReadData(USISR) & 0x10);

        // SDA output enabled: USIDR bit 7 = 0 pulls it low; PORTB0 = 0 also does. With SCL low the latch is open.
        chip.Cpu.WriteData(USISR, 0xF0); // the start and stop just made
        port.SetPin(USCK, false);
        chip.RunCycles(1);
        chip.Cpu.WriteData(DDRB, (1 << DI) | (1 << USCK));
        Assert.True(Level(chip, DI));
        chip.Cpu.WriteData(USIDR, 0x00);
        Assert.False(Level(chip, DI));
        chip.Cpu.WriteData(USIDR, 0x80);
        chip.Cpu.WriteData(PORTB, 1 << USCK);
        Assert.False(Level(chip, DI));
    }

    [Fact(DisplayName = "USI: in two-wire mode 11 a counter overflow holds SCL low until USIOIF is cleared")]
    public void TwoWireOverflowHold()
    {
        var chip = Chip();
        var port = chip.Port('B');
        port.SetPin(DI, true);
        port.SetPin(USCK, true);
        chip.Cpu.WriteData(PORTB, (1 << DI) | (1 << USCK));
        chip.Cpu.WriteData(DDRB, 1 << USCK);
        chip.Cpu.WriteData(USICR, 0x38); // USIWM1:0 = 11, external clock
        chip.Cpu.WriteData(USISR, 0xEE); // no flags; counter 14: two edges to the overflow
        port.SetPin(USCK, false);
        port.SetPin(USCK, true);
        Assert.Equal(0x40, chip.Cpu.Data[USISR] & 0x40);
        port.SetPin(USCK, false);
        port.SetPin(USCK, true);
        Assert.False(Level(chip, USCK)); // held
        chip.Cpu.WriteData(USISR, 0x40);
        Assert.True(Level(chip, USCK));
    }

    [Fact(DisplayName = "USI: the start and overflow interrupts run at their vectors and keep their flags; PRUSI stops the USI and blocks its registers")]
    public void InterruptsAndPowerReduction()
    {
        var chip = Chip("""
                  rjmp main
                  .org 13 * 2
                  rjmp start
                  rjmp overflow
            main: ldi r16, 0xC0
                  out 0x0D, r16  ; USISIE | USIOIE, mode 00, no clock
                  sei
            loop: rjmp loop
            start: inc r20
                  ldi r16, 0x80
                  out 0x0E, r16  ; clear USISIF
                  reti
            overflow: inc r21
                  ldi r16, 0x40
                  out 0x0E, r16
                  reti
            """);
        chip.RunCycles(20);
        chip.Cpu.WriteData(USICR, 0xCA); // USICS1 | USICLK: count USITC strobes only
        chip.Cpu.WriteData(USISR, 0x0F);
        chip.Cpu.WriteData(USICR, 0xCB); // USITC: the 16th count
        chip.RunCycles(50);
        Assert.Equal(1, chip.Cpu.Data[21]);
        chip.Cpu.WriteData(USICR, 0xD8); // mode 01, external clock on both edges: any USCK edge sets USISIF
        chip.Port('B').SetPin(USCK, !chip.Port('B').PinLevel(USCK));
        chip.RunCycles(50);
        Assert.Equal(1, chip.Cpu.Data[20]);

        chip.Cpu.WriteData(PRR, 0x02); // PRUSI
        Assert.Equal(0, chip.Cpu.ReadData(USICR));
        int count = chip.Cpu.Data[USISR] & 0x0F;
        chip.Port('B').SetPin(USCK, !chip.Port('B').PinLevel(USCK));
        Assert.Equal(count, chip.Cpu.Data[USISR] & 0x0F);
    }

    [Theory(DisplayName = "USI: the ATtiny84's (PA6, PA5, PA4) and the ATtiny2313A's (PB5, PB6, PB7, USIBR at 0x00) pins and vectors")]
    [InlineData(BoardKinds.Attiny84, 'A', 6, 5, 4, 0x30, 15)]
    [InlineData(BoardKinds.Attiny2313, 'B', 5, 6, 7, 0x20, 15)]
    public void OtherChips(string type, char portLetter, int di, int doPin, int usck, int usibr, int startVector)
    {
        var chip = BoardKinds.Create(type);
        var result = AvrAssembler.Assemble($"""
                  rjmp main
                  .org {startVector} * 2
                  rjmp start
                  rjmp overflow
            main: sei
            loop: rjmp loop
            start: reti
            overflow: inc r21
                  ldi r16, 0x40
                  out 0x0E, r16
                  reti
            """);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        chip.LoadProgram(result.ToBinary());
        var port = chip.Port(portLetter);
        chip.Cpu.WriteData(port.PortConfig.DDR, (byte)(1 << doPin));
        chip.Cpu.WriteData(USICR, 0x58); // USIOIE | USIWM0 | USICS1
        chip.Cpu.WriteData(USIDR, 0xF0);
        chip.RunCycles(2);
        int sent = 0;
        for (int bit = 7; 0 <= bit; --bit)
        {
            port.SetPin(di, 0 != (0x33 & (1 << bit)));
            port.SetPin(usck, true);
            sent = (sent << 1) | (port.PinLevel(doPin) ? 1 : 0);
            port.SetPin(usck, false);
            chip.RunCycles(1);
        }
        chip.RunCycles(50);
        Assert.Equal(0xF0, sent);
        Assert.Equal(0x33, chip.Cpu.Data[usibr]);
        Assert.Equal(1, chip.Cpu.Data[21]);
    }

    [Fact(DisplayName = "USI: an ATtiny85 as AVR310's two-wire master wakes an MPU-6050 on the breadboard and reads WHO_AM_I (0x68) through its 10 kΩ pull-ups")]
    public void TwoWireMasterReadsMpu6050()
    {
        // AVR310's USI_TWI_Master_Transfer, at about 100 kHz from 8 MHz: SCL toggles by USITC, the counter counts both
        // edges (16 for a byte, 2 for an acknowledge), and the master waits while SCL is held low.
        const string Source = """
                  sbi 0x18, 0         ; PORTB: SDA and SCL released
                  sbi 0x18, 2
                  sbi 0x17, 0         ; DDRB: SDA and SCL enabled
                  sbi 0x17, 2
                  ldi r16, 0xFF
                  out 0x0F, r16       ; USIDR
                  ldi r16, 0x2A       ; USIWM1 | USICS1 | USICLK
                  out 0x0D, r16
                  ldi r16, 0xF0
                  out 0x0E, r16
                  ldi r26, 0x10       ; X: each acknowledge from 0x110
                  ldi r27, 0x01
                  rcall start
                  ldi r24, 0xD0       ; 0x68, write
                  rcall send
                  ldi r24, 0x6B       ; PWR_MGMT_1
                  rcall send
                  ldi r24, 0x00       ; wake
                  rcall send
                  rcall stop
                  rcall start
                  ldi r24, 0xD0
                  rcall send
                  ldi r24, 0x75       ; WHO_AM_I
                  rcall send
                  rcall start         ; repeated start
                  ldi r24, 0xD1       ; 0x68, read
                  rcall send
                  cbi 0x17, 0         ; SDA input
                  ldi r24, 0xF0
                  rcall transfer
                  sts 0x100, r24
                  ldi r16, 0xFF       ; NACK
                  out 0x0F, r16
                  ldi r24, 0xFE
                  rcall transfer
                  rcall stop
            done: rjmp done

            ; Sends r24, then stores its acknowledge bit (0 = ACK) at X.
            send: cbi 0x18, 2
                  out 0x0F, r24
                  ldi r24, 0xF0
                  rcall transfer
                  cbi 0x17, 0
                  ldi r24, 0xFE
                  rcall transfer
                  andi r24, 1
                  st X+, r24
                  ret

            ; Clocks USISR = r24 to its overflow; returns USIDR in r24 and releases SDA.
            transfer: out 0x0E, r24
                  ldi r23, 0x2B       ; USIWM1 | USICS1 | USICLK | USITC
            t1:   rcall delay
                  out 0x0D, r23       ; SCL high
            t2:   sbis 0x16, 2        ; wait while a slave holds SCL low
                  rjmp t2
                  rcall delay
                  out 0x0D, r23       ; SCL low
                  sbis 0x0E, 6
                  rjmp t1
                  rcall delay
                  in r24, 0x0F
                  ldi r16, 0xFF
                  out 0x0F, r16
                  sbi 0x17, 0
                  ret

            start: sbi 0x18, 2
            s1:   sbis 0x16, 2
                  rjmp s1
                  rcall delay
                  cbi 0x18, 0
                  rcall delay
                  cbi 0x18, 2
                  sbi 0x18, 0
                  ret

            stop: cbi 0x18, 0
                  sbi 0x18, 2
            p1:   sbis 0x16, 2
                  rjmp p1
                  rcall delay
                  sbi 0x18, 0
                  rcall delay
                  ret

            delay: ldi r20, 12
            d1:   dec r20
                  brne d1
                  ret
            """;
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "uno", Type = "arduino-uno-r3", X = 0, Y = 20 });
        project.Parts.Add(new PartInstance { Id = "t", Type = BoardKinds.Attiny85, X = 60, Y = 0 });
        project.Parts.Add(new PartInstance { Id = "m", Type = "mpu6050", X = 100, Y = 0 });
        foreach (var (from, to) in new[]
                 {
                     ("t.VCC", "uno.5V"), ("t.GND", "uno.GND1"), ("m.VCC", "uno.5V"), ("m.GND", "uno.GND1"),
                     ("m.SDA", "t.PB0"), ("m.SCL", "t.PB2"),
                 })
        {
            project.Wires.Add(new Wire { From = from, To = to });
        }
        var simulation = new CircuitSimulation(project, Library);
        Assert.Empty(simulation.Warnings);
        var assembled = TestAssembler.Assemble(Source);
        Assert.Empty(assembled.Errors);
        var tiny = simulation.Boards["t"];
        tiny.LoadProgram(assembled.Bytes);
        simulation.PowerOn();
        simulation.RunMilliseconds(80);
        Assert.Equal(new byte[6], tiny.Cpu.Data[0x110..0x116]); // each byte acknowledged
        Assert.Equal(0x68, tiny.Cpu.Data[0x100]);
        Assert.False(((Mpu6050)simulation.Part<SensorControls>("m").Sensor).Sleeping);
    }
}
