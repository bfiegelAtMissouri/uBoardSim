// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// Whether an ATtiny85 has BODS and BODSE (MCUCR bits 7 and 2), which the datasheet gives only its later revisions. The
// datasheet's sequence writes both, then BODS alone within 4 cycles, and BODS stays set for 3 cycles.
// EEPROM: 0 MCUCR read right after 0x84 is written; 1 right after 0x80 follows it; 2 a cycle later; 3 after 4 more cycles;
// 4 right after 0x04 alone; 5 right after 0x80 alone; 6 is 0x00 when done.
//   avr-gcc -mmcu=attiny85 -Os -o t85_bods.elf t85_bods.c
// Load and read as t85_bits.c. The program changes no fuses or lock bits.

#include <avr/io.h>
#include <avr/interrupt.h>

static void writeByte(uint8_t address, uint8_t value)
{
    while (EECR & (1 << EEPE))
    {
    }
    EEAR = address;
    EEDR = value;
    EECR = 1 << EEMPE;
    EECR = (1 << EEMPE) | (1 << EEPE);
}

int main(void)
{
    uint8_t read[7];
    cli();
    __asm__ volatile("out %3, %1\n in %0, %3\n" : "=&r"(read[0]) : "r"((uint8_t)0x84), "r"((uint8_t)0), "I"(_SFR_IO_ADDR(MCUCR)));
    MCUCR = 0;
    __asm__ volatile("out %5, %3\n out %5, %4\n in %0, %5\n in %1, %5\n nop\n nop\n nop\n nop\n in %2, %5\n"
        : "=&r"(read[1]), "=&r"(read[2]), "=&r"(read[3])
        : "r"((uint8_t)0x84), "r"((uint8_t)0x80), "I"(_SFR_IO_ADDR(MCUCR)));
    MCUCR = 0;
    __asm__ volatile("out %2, %1\n in %0, %2\n" : "=&r"(read[4]) : "r"((uint8_t)0x04), "I"(_SFR_IO_ADDR(MCUCR)));
    MCUCR = 0;
    __asm__ volatile("out %2, %1\n in %0, %2\n" : "=&r"(read[5]) : "r"((uint8_t)0x80), "I"(_SFR_IO_ADDR(MCUCR)));
    MCUCR = 0;
    read[6] = 0x00;
    for (uint8_t i = 0; sizeof read > i; ++i)
    {
        writeByte(i, read[i]);
    }
    for (;;)
    {
    }
}
