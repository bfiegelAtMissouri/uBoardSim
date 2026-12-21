// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// SPM page erase and page write on the ATtiny2313A, with SELFPRGEN (extended fuse bit 0) unprogrammed and then
// programmed, on the setup of t2313_audit.c (MPLAB PICkit 5, no other wiring), at 8 MHz (CLKPR 0). The page at byte
// 0x780 holds 0x11, 0x22, 0x33, ... as programmed. Once, in the first power window after programming (EEPROM byte 0
// still 0xFF), the program writes 0x00 to EEPROM byte 0 and the results from address 1:
//   0      the extended fuse, read with RFLB
//   1, 2   Timer/Counter1 counts (CPU clock / 8, low and high) across SPM page erase of 0x780
//   3      SPMCSR right after that SPM
//   4, 5   the page's first two bytes after the erase
//   6, 7   counts across the 16 buffer loads (SPMEN) of the words 0xA5F0 + n, n = 0 to 15
//   8, 9   counts across SPM page write of 0x780
//   10     SPMCSR right after that SPM
//   11, 12 the page's first two bytes after the write
//   avr-gcc -mmcu=attiny2313a -Os -Wl,--section-start=.testpage=0x780 -o t2313_spm.elf t2313_spm.c
//   avr-objcopy -O ihex -R .eeprom t2313_spm.elf t2313_spm.hex
//   avrdude -c pickit5_isp -p t2313a -x vtarg=5.0 -B 10 -e -U flash:w:t2313_spm.hex:i
//   avrdude ... -U eeprom:r:-:h     (then -U efuse:w:0xFE:m, program again, and read again; then efuse back to 0xFF)

#include <avr/io.h>
#include <avr/interrupt.h>

#define PAGE 0x780

__attribute__((used, section(".testpage"))) const uint8_t testPage[32] = {
    0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88, 0x99, 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xF0, 0x0F,
    0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88, 0x99, 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xF0, 0x0F,
};

static uint8_t results[13];

static uint8_t lpmAt(uint16_t address)
{
    uint8_t value;
    __asm__ volatile("lpm %0, Z\n" : "=r"(value) : "z"(address));
    return value;
}

// SPM with SPMCSR = command at Z = address and r1:r0 = word; returns SPMCSR right after it.
static uint8_t spm(uint8_t command, uint16_t address, uint16_t word)
{
    uint8_t after;
    __asm__ volatile(
        "movw r0, %A2\n"
        "out %3, %1\n"
        "spm\n"
        "in %0, %3\n"
        "clr r1\n"
        : "=&r"(after) : "r"(command), "r"(word), "I"(_SFR_IO_ADDR(SPMCSR)), "z"(address) : "r0");
    return after;
}

static void store(uint8_t index, uint16_t counts)
{
    results[index] = counts & 0xFF;
    results[index + 1] = counts >> 8;
}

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
    TCCR1A = 0;
    TCCR1B = 1 << CS11;

    __asm__ volatile("ldi r30, 2\n ldi r31, 0\n out %1, %2\n lpm %0, Z\n"
                     : "=r"(results[0]) : "I"(_SFR_IO_ADDR(SPMCSR)), "r"((uint8_t)((1 << RFLB) | (1 << SPMEN)))
                     : "r30", "r31");
    uint16_t start = TCNT1;
    results[3] = spm((1 << PGERS) | (1 << SPMEN), PAGE, 0);
    store(1, TCNT1 - start);
    results[4] = lpmAt(PAGE);
    results[5] = lpmAt(PAGE + 1);

    start = TCNT1;
    for (uint8_t n = 0; 16 > n; ++n)
    {
        spm(1 << SPMEN, PAGE + 2 * n, 0xA5F0 + n);
    }
    store(6, TCNT1 - start);
    start = TCNT1;
    results[10] = spm((1 << PGWRT) | (1 << SPMEN), PAGE, 0);
    store(8, TCNT1 - start);
    results[11] = lpmAt(PAGE);
    results[12] = lpmAt(PAGE + 1);

    for (uint8_t i = 0; sizeof results > i; ++i)
    {
        while (EECR & (1 << EEPE))
        {
        }
        EEAR = i + 1;
        EEDR = results[i];
        EECR = 1 << EEMPE;
        EECR |= 1 << EEPE;
    }
    while (EECR & (1 << EEPE))
    {
    }
    EEAR = 0;
    EEDR = 0x00;
    EECR = 1 << EEMPE;
    EECR |= 1 << EEPE;
    for (;;)
    {
    }
}
