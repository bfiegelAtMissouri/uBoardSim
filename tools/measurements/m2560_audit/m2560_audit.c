// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// What every I/O register of an ATmega2560 reads after a write of ones and after a write of 0, one register at a time with
// interrupts off, on an Arduino Mega 2560 at 16 MHz, loaded through its boot loader. It prints the results on Serial (115200 baud) every 2 s:
//   address  value before  written  after it  after 0
// Not probed: the ports (the header pins may be wired), RAMPZ, EIND, the stack pointer, SREG, and the UDRn.
//   avr-gcc -mmcu=atmega2560 -Os -o m2560_audit.elf m2560_audit.c && avr-objcopy -O ihex m2560_audit.elf m2560_audit.hex
//   avrdude -c wiring -P PORT -p m2560 -b 115200 -D -U flash:w:m2560_audit.hex:i
#define F_CPU 16000000UL
#include <avr/interrupt.h>
#include <avr/io.h>
#include <avr/wdt.h>
#include <util/delay.h>

#define FIRST 0x20
#define COUNT 0x1E0
#define SKIP 0x100

static uint8_t before[COUNT], ones[COUNT], zeros[COUNT];

// What is written in place of 0xFF, where a bit would do harm.
static uint16_t maskOf(uint16_t address)
{
    if (0x35 > address || (0x100 <= address && 0x10B >= address))
    {
        return SKIP; // the ports
    }
    switch (address)
    {
        case 0x5B: case 0x5C: case 0x5D: case 0x5E: case 0x5F: // RAMPZ, EIND, SPL, SPH, SREG
        case 0xC6: case 0xCE: case 0xD6: case 0x136: // UDR0 to UDR3
            return SKIP;
        case 0x3F: return 0x38; // EECR without EERE, EEPE, and EEMPE
        case 0x4C: return 0xBF; // SPCR without SPE
        case 0x57: return 0xFE; // SPMCSR without SPMEN
        case 0x60: return 0x67; // WDTCSR without WDIF, WDCE, and WDE
        case 0x61: return 0x7F; // CLKPR without CLKPCE
        case 0x74: return 0x7F; // XMCRA without SRE
        default: return 0xFF;
    }
}

static void put(char c)
{
    while (!(UCSR0A & (1 << UDRE0)))
    {
    }
    UDR0 = c;
}

static void putHex(uint8_t value)
{
    put("0123456789ABCDEF"[value >> 4]);
    put("0123456789ABCDEF"[value & 15]);
}

int main(void)
{
    cli();
    MCUSR = 0;
    wdt_disable();
    for (uint16_t i = 0; COUNT > i; ++i)
    {
        uint16_t mask = maskOf(FIRST + i);
        if (SKIP == mask)
        {
            continue;
        }
        volatile uint8_t *reg = (volatile uint8_t *)(FIRST + i);
        uint8_t was, one, zero;
        __asm__ volatile("ld %0, %a3\n st %a3, %4\n ld %1, %a3\n st %a3, __zero_reg__\n ld %2, %a3\n st %a3, %0\n"
            : "=&r"(was), "=&r"(one), "=&r"(zero) : "e"(reg), "r"((uint8_t)mask));
        before[i] = was;
        ones[i] = one;
        zeros[i] = zero;
    }
    UCSR0B = 0;
    UCSR0A = 1 << U2X0;
    UCSR0C = 3 << UCSZ00;
    UBRR0 = 16; // 115200 baud
    UCSR0B = 1 << TXEN0;
    for (;;)
    {
        for (uint16_t i = 0; COUNT > i; ++i)
        {
            uint16_t mask = maskOf(FIRST + i);
            if (SKIP == mask)
            {
                continue;
            }
            putHex((FIRST + i) >> 8);
            putHex(FIRST + i);
            put(' ');
            putHex(before[i]);
            put(' ');
            putHex(mask);
            put(' ');
            putHex(ones[i]);
            put(' ');
            putHex(zeros[i]);
            put('\n');
        }
        put('.');
        put('\n');
        _delay_ms(2000);
    }
}
