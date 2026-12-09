; SPDX-License-Identifier: MIT
; Copyright (c) 2026 Brian Fiegel.
;
; Cycle-exact timer sequences for v2b_flags.ino. Each function disables interrupts, saves the timer registers the
; Arduino core uses, runs one sequence, restores them, and returns what it read. A delay of n cycles is a jump into a
; NOP sled (IJMP to n words before its end).

#include <avr/io.h>

#if defined(__AVR_ATmega2560__)
#define T0_PORT PORTD
#define T0_DDR DDRD
#define T0_BIT 7
#define ICP_PORT PORTD
#define ICP_DDR DDRD
#define ICP_BIT 4
#define AIN1_PORT PORTE
#define AIN1_DDR DDRE
#define AIN1_BIT 3
#else
#define T0_PORT PORTD
#define T0_DDR DDRD
#define T0_BIT 4
#define ICP_PORT PORTB
#define ICP_DDR DDRB
#define ICP_BIT 0
#define AIN1_PORT PORTD
#define AIN1_DDR DDRD
#define AIN1_BIT 7
#endif

#define IO(reg) _SFR_IO_ADDR(reg)
#define SLED_WORDS 80

.macro SLED
    .rept SLED_WORDS
    nop
    .endr
.endm

; Points Z at \end minus \count words (\count in a register, at most SLED_WORDS).
.macro SLED_Z end, count
    ldi r30, lo8(gs(\end))
    ldi r31, hi8(gs(\end))
    sub r30, \count
    sbc r31, r1
.endm

.macro TIMER0_SAVE
    in r18, IO(SREG)
    cli
    in r19, IO(TCCR0A)
    in r21, IO(TCCR0B)
    out IO(TCCR0B), r1
    out IO(TCCR0A), r1
    out IO(TCNT0), r1
.endm

.macro TIMER0_RESTORE
    out IO(TCCR0B), r1
    out IO(GTCCR), r1
    out IO(TCNT0), r1
    out IO(OCR0A), r1
    out IO(TCCR0A), r19
    ldi r23, 0x07
    out IO(TIFR0), r23
    out IO(TCCR0B), r21
    out IO(SREG), r18
.endm

; uint16_t v2b_clear(uint8_t k, uint8_t ocr0b): Timer0 in CTC mode with OCR0A = 5 and OCR0B = ocr0b at clk/1, started
; from 0; k cycles after the start, clears TIFR0 by writing 1s. Returns TIFR0 read in the next cycle (low byte) and
; TCNT0 read in the cycle after that (high byte).
.global v2b_clear
v2b_clear:
    TIMER0_SAVE
    ldi r23, 5
    out IO(OCR0A), r23
    out IO(OCR0B), r22
    ldi r23, (1 << WGM01)
    out IO(TCCR0A), r23
    ldi r23, 0x07
    out IO(TIFR0), r23
    ldi r25, 1
    SLED_Z clear_end, r24
    out IO(TCCR0B), r25
    ijmp
    SLED
clear_end:
    out IO(TIFR0), r23
    in r24, IO(TIFR0)
    in r25, IO(TCNT0)
    out IO(OCR0B), r1
    TIMER0_RESTORE
    ret

; uint8_t v2b_release(uint8_t n, uint8_t cs): holds the prescaler with TSM and PSRSYNC, selects clock cs, releases it,
; and returns TCNT0 n cycles after the release.
.global v2b_release
v2b_release:
    TIMER0_SAVE
    ldi r23, (1 << TSM) | (1 << PSRSYNC)
    out IO(GTCCR), r23
    out IO(TCCR0B), r22
    SLED_Z release_end, r24
    .rept 20
    nop
    .endr
    out IO(GTCCR), r1
    ijmp
    SLED
release_end:
    in r24, IO(TCNT0)
    TIMER0_RESTORE
    ret
