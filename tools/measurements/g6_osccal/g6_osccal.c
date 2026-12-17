// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// G6: the ATmega48's internal RC oscillator frequency at each even OSCCAL value, timed against the STK500's
// oscillator. On the STK500 the chip sits in SCKT3200A2 (ISP ribbon from ISP6PIN to SPROG2) with its factory fuses
// (the internal 8 MHz RC oscillator, CKDIV8); the XTAL1 jumper and OSCSEL on 1-2 bring the STK500's software clock
// to pin 9, which is PB6, a port pin with the internal oscillator. The program sets the prescaler to 1 (8 MHz at the
// factory calibration), and for OSCCAL = 0, 2, ..., 254 counts Timer1 cycles (clk/1) across 8 periods of the
// reference, after one period to settle. It moves OSCCAL one step at a time (the datasheet asks for small steps),
// returns to the factory value, and writes the 128 counts to EEPROM as little-endian words (address 2n for OSCCAL 2n),
// since the oscillator also times EEPROM writes. The frequency at OSCCAL 2n is count * f_ref / 8.
//
// Build and run (f_ref = 3600 Hz is the STK500's 7.3728 MHz crystal / 2 / 1024, exactly):
//   avr-gcc -mmcu=atmega48 -Os -o g6_osccal.elf g6_osccal.c && avr-objcopy -O ihex g6_osccal.elf g6_osccal.hex
//   avrdude -c stk500v2 -P PORT -p m48 -B 50 -x fosc=3600 -U flash:w:g6_osccal.hex:i
//   (wait a second) avrdude -c stk500v2 -P PORT -p m48 -B 50 -U calibration:r:-:h -U eeprom:r:eeprom.hex:i

#include <avr/eeprom.h>
#include <avr/io.h>
#include <stdint.h>

#define PERIODS 8

static uint16_t counts[128];

static void WaitRisingEdge(void)
{
    while (PINB & _BV(PINB6))
    {
    }
    while (!(PINB & _BV(PINB6)))
    {
    }
}

static uint16_t Measure(void)
{
    WaitRisingEdge();
    uint16_t start = TCNT1;
    for (uint8_t period = 0; PERIODS > period; ++period)
    {
        WaitRisingEdge();
    }
    return TCNT1 - start;
}

static void StepTo(uint8_t target)
{
    while (target != OSCCAL)
    {
        OSCCAL += target > OSCCAL ? 1 : -1;
        for (volatile uint8_t pause = 0; 50 > pause; ++pause)
        {
        }
    }
}

int main(void)
{
    CLKPR = _BV(CLKPCE);
    CLKPR = 0;
    uint8_t factory = OSCCAL;
    DDRB &= ~_BV(DDB6);
    PORTB &= ~_BV(PORTB6);
    TCCR1A = 0;
    TCCR1B = _BV(CS10);
    for (uint16_t value = 0; 256 > value; value += 2)
    {
        StepTo((uint8_t)value);
        WaitRisingEdge(); // settle
        counts[value / 2] = Measure();
    }
    StepTo(factory);
    for (uint8_t index = 0; 128 > index; ++index)
    {
        eeprom_write_word((uint16_t *)(uint16_t)(2 * index), counts[index]);
    }
    for (;;)
    {
    }
}
