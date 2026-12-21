// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// GAPS.md G11 on the ATtiny2313A: ../g11_lockbits/g11_lockbits.c (the ATtiny85's) on the setup of t2313_audit.c
// (MPLAB PICkit 5, no other wiring), factory fuses, run at 8 MHz (CLKPR 0). What SPM with RFLB and SPMEN does with
// R0 = 0xFE. Once, in the first power window after programming (EEPROM byte 0 still 0xFF), the results go to EEPROM
// from address 0:
//   0..3   LPM with RFLB at Z = 0, 1, 2, 3 before the SPM (low fuse, lock bits, extended fuse, high fuse)
//   4      TCNT0 (CK/8) just before the SPM; 5 TCNT0 just after it (a halted CPU shows a large difference)
//   6..13  SPMCSR read in 8 successive cycles after the SPM
//   14,15  Timer/Counter1 counts (CK/8, low and high) from the SPM until SPMEN cleared; 0xFFFF if it never did
//   16     SPMCSR after that
//   17..20 LPM with RFLB at Z = 0..3 after it
//   avr-gcc -mmcu=attiny2313a -Os -o t2313_lockbits.elf t2313_lockbits.c
//   avr-objcopy -O ihex -R .eeprom t2313_lockbits.elf t2313_lockbits.hex
//   avrdude -c pickit5_isp -p t2313a -x vtarg=5.0 -B 10 -e -U flash:w:t2313_lockbits.hex:i
//   avrdude ... -U eeprom:r:-:h -U lock:r:-:h; then a chip erase (-e) clears the lock bits

#include <avr/io.h>
#include <avr/interrupt.h>

static uint8_t r[21];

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
    EEAR = 0;
    EECR = 1 << EERE;
    if (0xFF != EEDR)
    {
        for (;;)
        {
        }
    }
    for (uint8_t z = 0; 4 > z; ++z)
    {
        r[z] = ReadFuseByte(z);
    }
    TCCR0A = 0;
    TCCR0B = 2; // CK/8
    TCCR1A = 0;
    TCCR1B = 2; // CK/8
    uint16_t start = TCNT1;
    __asm__ volatile(
        "ldi r24, 0xFE\n mov r0, r24\n ldi r30, 1\n ldi r31, 0\n ldi r24, 0x09\n"
        "in %0, %10\n out %11, r24\n spm\n in %1, %10\n"
        "in %2, %11\n in %3, %11\n in %4, %11\n in %5, %11\n in %6, %11\n in %7, %11\n in %8, %11\n in %9, %11\n"
        : "=r"(r[4]), "=r"(r[5]), "=r"(r[6]), "=r"(r[7]), "=r"(r[8]), "=r"(r[9]), "=r"(r[10]), "=r"(r[11]),
          "=r"(r[12]), "=r"(r[13])
        : "I"(_SFR_IO_ADDR(TCNT0)), "I"(_SFR_IO_ADDR(SPMCSR)) : "r0", "r24", "r30", "r31");
    uint16_t counts = 0xFFFF;
    for (;;)
    {
        if (!(SPMCSR & (1 << SPMEN)))
        {
            counts = TCNT1 - start;
            break;
        }
        if (0x8000 < (uint16_t)(TCNT1 - start))
        {
            break;
        }
    }
    r[14] = (uint8_t)counts;
    r[15] = (uint8_t)(counts >> 8);
    r[16] = SPMCSR;
    for (uint8_t z = 0; 4 > z; ++z)
    {
        r[17 + z] = ReadFuseByte(z);
    }
    // The EEPROM was erased with the chip: write-only (EEPM1), about 1.8 ms a byte.
    for (uint8_t i = 0; sizeof r > i; ++i)
    {
        while (EECR & (1 << EEPE))
        {
        }
        EEAR = i;
        EEDR = r[i];
        EECR = (1 << EEPM1) | (1 << EEMPE);
        EECR |= 1 << EEPE;
    }
    for (;;)
    {
    }
}
