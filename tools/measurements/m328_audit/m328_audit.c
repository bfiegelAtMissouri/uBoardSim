// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// Every I/O register of an ATmega328P: its value at the start of a program (no boot loader, no C runtime before it), and what
// it reads after a write of 0xFF and after a write of 0x00, one register at a time with interrupts off. In the STK500 at 5 V,
// with any clock. The results go into the EEPROM once, after a chip erase; decode.py prints them:
//   0x000-0x0DF  data address 0x20 to 0xFF at the start    0x0E0-0x1BF  after 0xFF (or the mask below)    0x1C0-0x29F  after 0
//   0x2A0-       16-bit registers written high byte first with 0x1234 and read low byte first (TCNT1, ICR1, OCR1A, OCR1B), low
//                then high; then OCR1AH written alone with 0x56: OCR1AH, OCR1AL; ICR1 in mode 14 written with 0x789A
//   0x2B0        the marker 0x55: done
// avr-gcc -mmcu=atmega328p -Os -o m328_audit.elf m328_audit.c && avr-objcopy -O ihex m328_audit.elf m328_audit.hex
// avrdude -c stk500v2 -P PORT -p m328p -B 50 -e -U flash:w:m328_audit.hex:i ; wait 5 s ; avrdude ... -U eeprom:r:audit.bin:r
#include <avr/interrupt.h>
#include <avr/io.h>
#include <avr/pgmspace.h>
#include <avr/wdt.h>

#define FIRST 0x20
#define COUNT 0xE0
#define SKIP 0x100

static uint8_t atStart[COUNT] __attribute__((section(".noinit")));

void capture(void) __attribute__((naked, used, section(".init0")));
void capture(void) {
  __asm__ volatile(
      "ldi r30, 0x20\n ldi r31, 0\n ldi r28, lo8(atStart)\n ldi r29, hi8(atStart)\n"
      "1: ld r24, Z+\n st Y+, r24\n tst r31\n breq 1b\n");
}

static void save(uint16_t address, uint8_t value) {
  while (EECR & _BV(EEPE)) {}
  EEAR = address;
  EEDR = value;
  EECR = _BV(EEMPE);
  EECR = _BV(EEPE);
  while (EECR & _BV(EEPE)) {}
}

static uint8_t load(uint16_t address) {
  while (EECR & _BV(EEPE)) {}
  EEAR = address;
  EECR = _BV(EERE);
  return EEDR;
}

// What is written in place of 0xFF, where a bit would do harm: SKIP leaves the register alone (the ports with the programmer's
// and the Uno's wires, the stack pointer, SREG, UDR0).
static uint16_t maskOf(uint8_t address) {
  switch (address) {
    case 0x23: case 0x24: case 0x25: case 0x26: case 0x29: case 0x2A: case 0x2B: case 0x5D: case 0x5E: case 0x5F: case 0xC6: return SKIP;
    case 0x3F: return 0x38;  // EECR without EERE, EEPE, EEMPE
    case 0x4C: return 0xBF;  // SPCR without SPE
    case 0x57: return 0xFE;  // SPMCSR without SPMEN
    case 0x60: return 0x67;  // WDTCSR without WDIF, WDCE, WDE
    case 0x61: return 0x7F;  // CLKPR without CLKPCE
    default: return 0xFF;
  }
}

#define R16(address) (*(volatile uint16_t *)(uint16_t)(address))

int main(void) {
  cli();
  MCUSR = 0;
  wdt_disable();
  if (0x55 == load(0x2B0)) while (1) {}
  for (uint8_t i = 0; i < COUNT; ++i) save(i, atStart[i]);
  for (uint8_t i = 0; i < COUNT; ++i) {
    volatile uint8_t *at = (volatile uint8_t *)(uint16_t)(FIRST + i);
    uint16_t mask = maskOf(FIRST + i);
    uint8_t ones = 0xEE, zeros = 0xEE;
    if (SKIP != mask) {
      uint8_t before = *at;
      *at = mask;
      ones = *at;
      *at = 0;
      zeros = *at;
      if (0x61 != FIRST + i && 0x68 > FIRST + i) *at = before;
    }
    save(0xE0 + i, ones);
    save(0x1C0 + i, zeros);
  }
  static const uint8_t wide[] = {0x84, 0x86, 0x88, 0x8A};
  uint16_t to = 0x2A0;
  for (uint8_t i = 0; i < sizeof wide; ++i) {
    R16(wide[i]) = 0x1234;
    uint16_t value = R16(wide[i]);
    save(to++, value);
    save(to++, value >> 8);
  }
  OCR1AH = 0x56;
  uint8_t high = OCR1AH, low = OCR1AL;
  save(to++, high);
  save(to++, low);
  TCCR1A = _BV(WGM11);
  TCCR1B = _BV(WGM13) | _BV(WGM12);
  ICR1 = 0x789A;
  uint16_t top = ICR1;
  save(to++, top);
  save(to++, top >> 8);
  save(0x2B0, 0x55);
  while (1) {}
}
