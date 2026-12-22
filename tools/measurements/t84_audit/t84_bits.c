// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// Which bits of an ATtiny84A's I/O registers store a write, on a chip powered and programmed by an MPLAB PICkit 5 over
// ISP with no other wiring, at 8 MHz (CLKPR 0). The PICkit powers the chip for about 110 ms after each avrdude session, so
// each session goes on from the last register recorded.
// EEPROM: from 4 * n, for I/O address n: the value as the program started, the value read after writing the mask, the
// value read after writing 0, and 0x00 once the three are written. Registers not probed (the ports, which hold the ISP
// pins; WDTCSR; DWDR; OSCCAL; SPL; SREG) have only their value at the start, and 0x01.
// From 256: the data space past RAMEND (0x25F). A 4-byte buffer B holds 0xA1 to 0xA4; 256 + i is the read of B[1] at
// B + 1 + 0x100 * (i + 1) for i = 0 to 7, 264 the low and 265 the high byte of B's address, and 266 is 0x00 when done.
//   avr-gcc -mmcu=attiny84a -Os -o t84_bits.elf t84_bits.c
//   avr-objcopy -O ihex -R .eeprom t84_bits.elf t84_bits.hex
//   avrdude -c pickit5_isp -p t84a -x vtarg=5.0 -B 10 -e -U flash:w:t84_bits.hex:i
//   avrdude ... -U eeprom:r:-:h (until every fourth byte is written)
// The program changes no fuses or lock bits.

#include <avr/io.h>
#include <avr/interrupt.h>

#define DATA_SPACE_RECORD 256
#define DONE 0x00
#define NOT_PROBED 0x01

uint8_t ioAtStart[64] __attribute__((section(".noinit")));

void captureIo(void) __attribute__((naked, used, section(".init0")));
void captureIo(void)
{
#define CAPTURE(n) "in r24, " #n "\n sts ioAtStart + " #n ", r24\n"
#define CAPTURE8(n) CAPTURE(n + 0) CAPTURE(n + 1) CAPTURE(n + 2) CAPTURE(n + 3) CAPTURE(n + 4) CAPTURE(n + 5) \
    CAPTURE(n + 6) CAPTURE(n + 7)
    __asm__ volatile(CAPTURE8(0) CAPTURE8(8) CAPTURE8(16) CAPTURE8(24) CAPTURE8(32) CAPTURE8(40) CAPTURE8(48)
                     CAPTURE8(56) ::: "r24");
}

static uint8_t readByte(uint16_t address)
{
    while (EECR & (1 << EEPE))
    {
    }
    EEAR = address;
    EECR = 1 << EERE;
    return EEDR;
}

static void writeByte(uint16_t address, uint8_t value)
{
    if (value == readByte(address))
    {
        return;
    }
    EEAR = address;
    EEDR = value;
    EECR = 1 << EEMPE;
    EECR = (1 << EEMPE) | (1 << EEPE);
    while (EECR & (1 << EEPE))
    {
    }
}

static uint8_t isProbed(uint8_t address)
{
    switch (address)
    {
        case 0x16: case 0x17: case 0x18: case 0x19: case 0x1A: case 0x1B: // the ports
        case 0x21: // WDTCSR
        case 0x27: // DWDR
        case 0x31: // OSCCAL
        case 0x3D: case 0x3F: // SPL, SREG
            return 0;
        default:
            return 1;
    }
}

int main(void)
{
    cli();
    CLKPR = 1 << CLKPCE;
    CLKPR = 0;
    for (uint8_t n = 0; 64 > n; ++n)
    {
        uint16_t record = 4 * (uint16_t)n;
        if (0xFF != readByte(record + 3))
        {
            continue;
        }
        writeByte(record, ioAtStart[n]);
        if (!isProbed(n))
        {
            writeByte(record + 3, NOT_PROBED);
            continue;
        }
        // EECR without EEPE and EEMPE, CLKPR without CLKPCE.
        uint8_t mask = 0x1C == n ? 0xF9 : 0x26 == n ? 0x7F : 0xFF, ones, zeros;
        volatile uint8_t *reg = (volatile uint8_t *)(uint16_t)(0x20 + n);
        uint8_t before;
        __asm__ volatile(
            "ld %0, %a3\n st %a3, %4\n ld %1, %a3\n st %a3, __zero_reg__\n ld %2, %a3\n st %a3, %0\n"
            : "=&r"(before), "=&r"(ones), "=&r"(zeros) : "e"(reg), "r"(mask));
        writeByte(record + 1, ones);
        writeByte(record + 2, zeros);
        writeByte(record + 3, DONE);
    }
    if (0xFF == readByte(DATA_SPACE_RECORD + 10))
    {
        volatile uint8_t buffer[4];
        for (uint8_t i = 0; sizeof buffer > i; ++i)
        {
            buffer[i] = 0xA1 + i;
        }
        uint16_t at = (uint16_t)buffer;
        for (uint8_t i = 0; 8 > i; ++i)
        {
            writeByte(DATA_SPACE_RECORD + i, *(volatile uint8_t *)(at + 1 + 0x100 * (uint16_t)(i + 1)));
        }
        writeByte(DATA_SPACE_RECORD + 8, at & 0xFF);
        writeByte(DATA_SPACE_RECORD + 9, at >> 8);
        writeByte(DATA_SPACE_RECORD + 10, DONE);
    }
    for (;;)
    {
    }
}
