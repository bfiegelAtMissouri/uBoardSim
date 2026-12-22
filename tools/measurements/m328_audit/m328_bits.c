// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// Bits whose reading in m328_audit.c depends on others, on the same chip and set-up. Each result is one EEPROM byte from 0, in
// the order of PROBES: the register is written with the value and read at once; the marker 0x55 follows them.
#include <avr/interrupt.h>
#include <avr/io.h>
#include <avr/wdt.h>

struct Probe { uint8_t address, value; };
static const struct Probe PROBES[] = {
    {0xC1, 0x02}, {0xC1, 0x04}, {0xC1, 0x06}, {0xC1, 0x10}, {0xC1, 0x12}, {0xC1, 0x14}, {0xC1, 0x16}, {0xC1, 0x00},  // UCSR0B: RXB8 1, UCSZ02 2, RXEN0 4
    {0xB6, 0x00}, {0xB6, 0x1F}, {0xB6, 0x20}, {0xB6, 0x3F}, {0xB6, 0x40}, {0xB6, 0x60}, {0xB6, 0x00},                // ASSR: AS2 5, EXCLK 6
    {0x55, 0x40}, {0x55, 0x20}, {0x55, 0x60}, {0x55, 0x40}, {0x55, 0x00},                                            // MCUCR: BODS 6, BODSE 5
    {0x43, 0x01}, {0x43, 0x02}, {0x43, 0x03}, {0x43, 0x80}, {0x43, 0x83}, {0x43, 0x03}, {0x43, 0x00},                // GTCCR: TSM 7, PSRASY 1, PSRSYNC 0
    {0xBC, 0x04}, {0xBC, 0x08}, {0xBB, 0x00}, {0xBC, 0x04}, {0xBC, 0x00},                                            // TWCR: TWEN 2, TWWC 3; TWDR written with TWINT 0
    {0x5B, 0xFF}, {0x5B, 0x00}, {0x64, 0x10}, {0x64, 0x00},                                                          // 0x5B; PRR bit 4
    {0x57, 0x40}, {0x57, 0x02}, {0x57, 0x10}, {0x57, 0x11}, {0x57, 0x01}, {0x57, 0x00},                              // SPMCSR: RWWSB 6, SPMEN 0
};
#define COUNT (sizeof PROBES / sizeof PROBES[0])

static uint8_t results[COUNT];

int main(void) {
  cli();
  MCUSR = 0;
  wdt_disable();
  for (uint8_t i = 0; i < COUNT; ++i) {
    volatile uint8_t *at = (volatile uint8_t *)(uint16_t)PROBES[i].address;
    uint8_t value = PROBES[i].value;
    __asm__ volatile("st Z, %1\n ld %0, Z\n" : "=&r"(results[i]) : "r"(value), "z"(at));
    for (volatile uint8_t wait = 0; wait < 10; ++wait) {}
  }
  for (uint8_t i = 0; i <= COUNT; ++i) {
    EEAR = i;
    EEDR = i < COUNT ? results[i] : 0x55;
    EECR = _BV(EEMPE);
    EECR = _BV(EEPE);
    while (EECR & _BV(EEPE)) {}
  }
  while (1) {}
}
