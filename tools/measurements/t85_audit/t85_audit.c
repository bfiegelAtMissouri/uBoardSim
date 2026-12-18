// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// GAPS.md T85-11, T85-4, V4, and G11 on an ATtiny85 in the STK500 (SCKT3400D1, ribbon on SPROG1, RST wired to PB5),
// factory fuses (internal 8 MHz RC, CKDIV8). The results go to EEPROM from address 0:
//   0      PINB after USICR selects three-wire mode with PB1 (DO) an output and USIDR at its reset value 0
//   1..24  PINB at each cycle after USCK (PB2, driven by the chip itself) rises and falls, with USIDR 0x80 and an
//          external positive-edge clock (USICS1): 4 reads after each of 6 edges
//   25..29 TCNT1 read 5 times in successive cycles after TCCR1 starts the timer at CK (8 MHz)
//   30..33 TCNT1 read 4 times after OUT TCNT1, 0x80 with the timer running
//   34..43 TIFR read 10 times after the timer starts from 0 with OCR1A 3
//   44..53 TIFR read 10 times after the timer starts from 0xFD (overflow 3 counts later)
//   54     DWDR (I/O 0x22) at reset; 55 DWDR after writing 0x5A
//   56     SPMCSR after SPM with RFLB and SPMEN and R0 = 0xFE (lock mode 2); 57 LPM with RFLB of the lock bits after
//   avr-gcc -mmcu=attiny85 -Os -o t85_audit.elf t85_audit.c && avr-objcopy -O ihex t85_audit.elf t85_audit.hex
//   avrdude -c stk500v2 -P PORT -p t85 -B 50 -U flash:w:t85_audit.hex:i
//   (wait a second) avrdude ... -U eeprom:r:eeprom.bin:r -U lock:r:-:h; then a chip erase (-e) clears the lock bits

#include <avr/io.h>
#include <avr/eeprom.h>
#include <avr/interrupt.h>

static uint8_t r[64];

#define IN4(base) \
    __asm__ volatile("in %0, %4\n in %1, %4\n in %2, %4\n in %3, %4" \
        : "=r"(r[base]), "=r"(r[base + 1]), "=r"(r[base + 2]), "=r"(r[base + 3]) : "I"(_SFR_IO_ADDR(PINB)))

int main(void)
{
    cli();
    // T85-11: the output latch at reset.
    DDRB = (1 << PB1) | (1 << PB2);
    USICR = (1 << USIWM0);
    __asm__ volatile("nop\n nop");
    r[0] = PINB;
    // DO after each USCK edge, external positive-edge clock, USIDR 0x80.
    USIDR = 0x80;
    USICR = (1 << USIWM0) | (1 << USICS1);
    uint8_t high = PORTB | (1 << PB2), low = PORTB & ~(1 << PB2);
    for (uint8_t e = 0; 6 > e; ++e)
    {
        __asm__ volatile("out %0, %1" :: "I"(_SFR_IO_ADDR(PORTB)), "r"(0 == (e & 1) ? high : low));
        IN4(1 + 4 * e);
    }
    // T85-4: Timer/Counter1 at CK (8 MHz).
    CLKPR = 1 << CLKPCE;
    CLKPR = 0;
    TCCR1 = 0;
    GTCCR = 0;
    TCNT1 = 0;
    __asm__ volatile("out %5, %6\n in %0, %7\n in %1, %7\n in %2, %7\n in %3, %7\n in %4, %7"
        : "=r"(r[25]), "=r"(r[26]), "=r"(r[27]), "=r"(r[28]), "=r"(r[29])
        : "I"(_SFR_IO_ADDR(TCCR1)), "r"((uint8_t)1), "I"(_SFR_IO_ADDR(TCNT1)));
    __asm__ volatile("out %4, %5\n in %0, %4\n in %1, %4\n in %2, %4\n in %3, %4"
        : "=r"(r[30]), "=r"(r[31]), "=r"(r[32]), "=r"(r[33])
        : "I"(_SFR_IO_ADDR(TCNT1)), "r"((uint8_t)0x80));
    for (uint8_t pass = 0; 2 > pass; ++pass)
    {
        TCCR1 = 0;
        TCNT1 = 0 == pass ? 0 : 0xFD;
        OCR1A = 3;
        OCR1C = 0xFF;
        TIFR = 0xFF;
        __asm__ volatile("nop\n nop\n nop");
        uint8_t *t = &r[34 + 10 * pass];
        __asm__ volatile(
            "out %[tccr], %[one]\n"
            "in r18, %[tifr]\n st Z+, r18\n"
            "in r18, %[tifr]\n st Z+, r18\n"
            "in r18, %[tifr]\n st Z+, r18\n"
            "in r18, %[tifr]\n st Z+, r18\n"
            "in r18, %[tifr]\n st Z+, r18\n"
            "in r18, %[tifr]\n st Z+, r18\n"
            "in r18, %[tifr]\n st Z+, r18\n"
            "in r18, %[tifr]\n st Z+, r18\n"
            "in r18, %[tifr]\n st Z+, r18\n"
            "in r18, %[tifr]\n st Z+, r18\n"
            : "+z"(t) : [tccr] "I"(_SFR_IO_ADDR(TCCR1)), [one] "r"((uint8_t)1), [tifr] "I"(_SFR_IO_ADDR(TIFR))
            : "r18", "memory");
    }
    TCCR1 = 0;
    // V4: DWDR, I/O 0x22.
    __asm__ volatile("in %0, 0x22" : "=r"(r[54]));
    __asm__ volatile("out 0x22, %0" :: "r"((uint8_t)0x5A));
    __asm__ volatile("in %0, 0x22" : "=r"(r[55]));
    // G11: SPM with RFLB and SPMEN, R0 = 0xFE.
    __asm__ volatile(
        "ldi r24, 0xFE\n mov r0, r24\n ldi r30, 1\n ldi r31, 0\n"
        "ldi r24, 0x09\n out %1, r24\n spm\n"
        "nop\n nop\n in %0, %1\n"
        : "=r"(r[56]) : "I"(_SFR_IO_ADDR(SPMCSR)) : "r0", "r24", "r30", "r31");
    for (volatile uint16_t w = 0; 2000 > w; ++w) {}
    __asm__ volatile(
        "ldi r30, 1\n ldi r31, 0\n ldi r24, 0x09\n out %1, r24\n lpm %0, Z\n"
        : "=r"(r[57]) : "I"(_SFR_IO_ADDR(SPMCSR)) : "r24", "r30", "r31");
    eeprom_write_block(r, (void *)0, 58);
    for (;;) {}
}
