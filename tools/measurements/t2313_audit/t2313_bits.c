// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// Follow-ups to t2313_audit.c's writable bits on the ATtiny2313A, on the same setup (MPLAB PICkit 5, no other wiring),
// at 8 MHz (CLKPR 0). Once, in the first power window after programming (EEPROM byte 0 still 0xFF), the program
// writes 0x00 to EEPROM byte 0 and the readings from address 1:
//   1      UCSRB after writing 0x02 (RXB8 alone, receiver off)
//   2      UCSRB after writing 0x12 (RXEN and RXB8)
//   3      SPMCSR after writing 0x80; 4 after writing 0x00
//   5      WDTCR after writing 0x09 (WDE, WDP0) without WDCE; 6 after writing 0x01 (WDP0) without WDCE
//   7      USICR after writing 0x02 (USICLK, USICS1:0 = 00); 8 after writing 0x0A (USICS1, USICLK)
//   9      I/O 0x1F as the program started; 10 after writing 0x00
//   avr-gcc -mmcu=attiny2313a -Os -o t2313_bits.elf t2313_bits.c
//   avr-objcopy -O ihex -R .eeprom t2313_bits.elf t2313_bits.hex
//   avrdude -c pickit5_isp -p t2313a -x vtarg=5.0 -B 10 -e -U flash:w:t2313_bits.hex:i
//   avrdude ... -U eeprom:r:-:h

#include <avr/io.h>
#include <avr/interrupt.h>

uint8_t io1fAtStart __attribute__((section(".noinit")));

void captureIo(void) __attribute__((naked, used, section(".init0")));
void captureIo(void)
{
    __asm__ volatile("in r24, 0x1F\n sts io1fAtStart, r24\n" ::: "r24");
}

static uint8_t r[11];

int main(void)
{
    cli();
    CLKPR = 1 << CLKPCE;
    CLKPR = 0;
    EEAR = 0;
    EECR = 1 << EERE;
    if (0xFF != EEDR)
    {
        for (;;)
        {
        }
    }
    UCSRB = 0x02;
    r[1] = UCSRB;
    UCSRB = 0x12;
    r[2] = UCSRB;
    UCSRB = 0;
    SPMCSR = 0x80;
    r[3] = SPMCSR;
    SPMCSR = 0x00;
    r[4] = SPMCSR;
    WDTCR = 0x09;
    r[5] = WDTCR;
    WDTCR = 0x01;
    r[6] = WDTCR;
    WDTCR = (1 << WDCE) | (1 << WDE);
    WDTCR = 0;
    USICR = 0x02;
    r[7] = USICR;
    USICR = 0x0A;
    r[8] = USICR;
    USICR = 0;
    r[9] = io1fAtStart;
    __asm__ volatile("out 0x1F, __zero_reg__\n in %0, 0x1F\n" : "=r"(r[10]));
    r[0] = 0x00;
    for (uint8_t i = 1; sizeof r > i; ++i)
    {
        while (EECR & (1 << EEPE))
        {
        }
        EEAR = i;
        EEDR = r[i];
        EECR = (1 << EEPM1) | (1 << EEMPE);
        EECR |= 1 << EEPE;
    }
    while (EECR & (1 << EEPE))
    {
    }
    EEAR = 0;
    EEDR = 0x00;
    EECR = (1 << EEPM1) | (1 << EEMPE);
    EECR |= 1 << EEPE;
    for (;;)
    {
    }
}
