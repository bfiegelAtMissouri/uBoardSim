// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// GAPS.md M2: what an ATmega328P's LPM reads from the RWW section while RWWSB is set, measured on the STK500 (the chip
// in SCKT3200A2 on its internal 8 MHz RC oscillator, CKDIV8, as from the factory). The program runs from the boot
// section (BOOTSZ 2048 words, BOOTRST programmed: high fuse 0xD8). It writes the page at 0x1000 with a pattern, then
// starts erasing it and, while SPM is busy, reads with LPM the erased page (0x1000), another RWW page (0x0800, which holds 0x11 to 0x88), and
// the boot section (0x7000), timing each read with Timer1 at the CPU clock. It records each read and SPMCSR in EEPROM
// from address 0; after the erase it re-enables the RWW section and reads 0x1000 and 0x0800 again.
//   avr-gcc -mmcu=atmega328p -Os -Wl,--section-start=.text=0x7000 -Wl,--section-start=.rwwdata=0x800 -o m2_rww.elf m2_rww.c
//   avr-objcopy -O ihex m2_rww.elf m2_rww.hex
//   avrdude -c stk500v2 -P PORT -p m328p -B 50 -U hfuse:w:0xD8:m -U flash:w:m2_rww.hex:i
//   (wait a second) avrdude ... -U eeprom:r:eeprom.hex:i, then restore -U hfuse:w:0xD9:m

#include <avr/io.h>
#include <avr/boot.h>
#include <avr/eeprom.h>
#include <avr/interrupt.h>

#define PAGE 0x1000u
#define OTHER 0x0800u
#define BOOT 0x7000u

// Known bytes in another RWW page, placed at 0x0800 by the link line.
const uint8_t other_page[8] __attribute__((used, section(".rwwdata"))) = {0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88};

static uint8_t log_[96];
static uint8_t n;

static void put(uint8_t value) { if (sizeof log_ > n) log_[n++] = value; }

static uint8_t read_byte(uint16_t address)
{
    uint8_t value;
    __asm__ volatile("lpm %0, Z" : "=r"(value) : "z"(address));
    return value;
}

int main(void)
{
    cli();
    TCCR1B = 1;
    // Write the pattern page.
    for (uint8_t i = 0; SPM_PAGESIZE > i; i += 2) boot_page_fill(PAGE + i, (uint16_t)(0xA5 ^ i) | (uint16_t)(0x5A ^ i) << 8);
    boot_page_erase(PAGE);
    boot_spm_busy_wait();
    boot_page_write(PAGE);
    boot_spm_busy_wait();
    boot_rww_enable();
    put(read_byte(PAGE));
    put(read_byte(PAGE + 1));
    put(read_byte(OTHER));
    // Erase it, reading while SPM is busy.
    boot_page_erase(PAGE);
    uint16_t start = TCNT1;
    for (uint8_t k = 0; 6 > k; ++k)
    {
        uint16_t t = TCNT1 - start;
        uint8_t spmcsr = SPMCSR;
        put(spmcsr);
        put(read_byte(PAGE + k));
        put(read_byte(OTHER + k));
        put(read_byte(BOOT + k));
        put((uint8_t)t);
        put((uint8_t)(t >> 8));
    }
    boot_spm_busy_wait();
    uint16_t done = TCNT1 - start;
    put((uint8_t)done);
    put((uint8_t)(done >> 8));
    put(SPMCSR);
    put(read_byte(PAGE));
    put(read_byte(OTHER));
    boot_rww_enable();
    put(SPMCSR);
    put(read_byte(PAGE));
    put(read_byte(PAGE + 1));
    put(read_byte(OTHER));
    put(read_byte(BOOT));
    eeprom_write_block(log_, (void *)0, n);
    for (;;) {}
}
