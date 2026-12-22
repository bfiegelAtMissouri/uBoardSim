// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// What CLKO outputs in each sleep mode, on an ATmega328P in the STK500 at 5 V with CKOUT programmed (low fuse 0x22: the
// calibrated 8 MHz oscillator divided by 8). CLKO is on PB0; PB1 marks the measurement for an Arduino Uno that counts CLKO's
// edges (v3_counter): N + 1 short pulses give the mode N (0 awake; 1 to 6 idle, ADC noise reduction, power-down, power-save,
// standby, and extended standby), then PB1 is high from just before SLEEP until just after the watchdog's interrupt, 0.25 s
// later, wakes the CPU.
// avr-gcc -mmcu=atmega328p -DF_CPU=1000000UL -Os -o v3_clko.elf v3_clko.c && avr-objcopy -O ihex v3_clko.elf v3_clko.hex
#include <avr/interrupt.h>
#include <avr/io.h>
#include <avr/sleep.h>
#include <avr/wdt.h>
#include <util/delay.h>

static volatile uint8_t woken;

ISR(WDT_vect) { woken = 1; }

static void startWatchdog(void) {
  cli();
  wdt_reset();
  woken = 0;
  WDTCSR = _BV(WDCE) | _BV(WDE);
  WDTCSR = _BV(WDIE) | _BV(WDP2);  // an interrupt after 0.25 s
  sei();
}

int main(void) {
  static const uint8_t modes[] = {0, SLEEP_MODE_IDLE, SLEEP_MODE_ADC, SLEEP_MODE_PWR_DOWN, SLEEP_MODE_PWR_SAVE, SLEEP_MODE_STANDBY, SLEEP_MODE_EXT_STANDBY};
  MCUSR = 0;
  DDRB = _BV(PB1);
  while (1) {
    for (uint8_t mode = 0; mode < sizeof modes; ++mode) {
      _delay_ms(20);
      for (uint8_t pulse = 0; pulse <= mode; ++pulse) {
        PORTB |= _BV(PB1);
        _delay_ms(1);
        PORTB &= ~_BV(PB1);
        _delay_ms(1);
      }
      _delay_ms(5);
      startWatchdog();
      PORTB |= _BV(PB1);
      if (0 == mode) {
        while (!woken) {}
      } else {
        set_sleep_mode(modes[mode]);
        sleep_mode();
      }
      PORTB &= ~_BV(PB1);
    }
  }
}
