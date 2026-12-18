// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// GAPS.md G11 on an ATtiny85 in the STK500 (SCKT3400D1, ribbon on SPROG1, RST wired to PB5), factory fuses, run at
// 8 MHz (CLKPR 0). What SPM with RFLB and SPMEN does with R0 = 0xFE. The results go to EEPROM from address 0:
//   0..3   LPM with RFLB at Z = 0, 1, 2, 3 before the SPM (low fuse, lock bits, extended fuse, high fuse)
//   4      TCNT0 (CK/8) just before the SPM; 5 TCNT0 just after it (a halted CPU shows a large difference)
//   6..13  SPMCSR read in 8 successive cycles after the SPM
//   14,15  polls (low, high) until SPMEN clears, 7 cycles each; 0xFFFF if it never did
//   16     SPMCSR after the poll
//   17..20 LPM with RFLB at Z = 0..3 after it
//   avr-gcc -mmcu=attiny85 -Os -o g11_lockbits.elf g11_lockbits.c && avr-objcopy -O ihex g11_lockbits.elf g11_lockbits.hex
//   avrdude -c stk500v2 -P PORT -p t85 -B 50 -U flash:w:g11_lockbits.hex:i
//   (wait a second) avrdude ... -U eeprom:r:eeprom.bin:r -U lock:r:-:h; then a chip erase (-e) clears the lock bits

#include <avr/io.h>
#include <avr/eeprom.h>
#include <avr/interrupt.h>

static uint8_t r[24];

static uint8_t ReadFuseByte(uint8_t z)
{
    uint8_t value;
    __asm__ volatile(
        "mov r30, %1\n ldi r31, 0\n ldi r24, 0x09\n out %2, r24\n lpm %0, Z\n"
        : "=r"(value) : "r"(z), "I"(_SFR_IO_ADDR(SPMCSR)) : "r24", "r30", "r31");
    return value;
}

int main(void)
{
    cli();
    CLKPR = 1 << CLKPCE;
    CLKPR = 0;
    for (uint8_t z = 0; 4 > z; ++z)
    {
        r[z] = ReadFuseByte(z);
    }
    TCCR0A = 0;
    TCCR0B = 2; // CK/8
    __asm__ volatile(
        "ldi r24, 0xFE\n mov r0, r24\n ldi r30, 1\n ldi r31, 0\n ldi r24, 0x09\n"
        "in %0, %10\n out %11, r24\n spm\n in %1, %10\n"
        "in %2, %11\n in %3, %11\n in %4, %11\n in %5, %11\n in %6, %11\n in %7, %11\n in %8, %11\n in %9, %11\n"
        : "=r"(r[4]), "=r"(r[5]), "=r"(r[6]), "=r"(r[7]), "=r"(r[8]), "=r"(r[9]), "=r"(r[10]), "=r"(r[11]),
          "=r"(r[12]), "=r"(r[13])
        : "I"(_SFR_IO_ADDR(TCNT0)), "I"(_SFR_IO_ADDR(SPMCSR)) : "r0", "r24", "r30", "r31");
    uint16_t polls = 0;
    while ((SPMCSR & (1 << SPMEN)) && 0xFFFF != polls)
    {
        ++polls;
    }
    r[14] = (uint8_t)polls;
    r[15] = (uint8_t)(polls >> 8);
    r[16] = SPMCSR;
    for (uint8_t z = 0; 4 > z; ++z)
    {
        r[17 + z] = ReadFuseByte(z);
    }
    eeprom_write_block(r, (void *)0, 21);
    for (;;) {}
}
