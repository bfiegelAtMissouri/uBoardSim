// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
/* The names <avr/io.h> gives, and the preprocessor's directives: built by avr-gcc
   (tools/gen_assembler_golden.py) for the ATmega328P. */
#define F_CPU 16000000UL
#include <avr/io.h>
#define LED PORTB5
#define temp r16
#define UBRR_FOR(baud) ((16000000 / 16) / (baud) - 1)
#define DELAY_COUNT(ms, hz) \
        ((ms) * (hz) / 1000)

        .global start
start:
        ldi     temp, _BV(LED)          ; the LED's pin; PORTB in a comment stays
        out     _SFR_IO_ADDR(DDRB), temp
        sbi     _SFR_IO_ADDR(PORTB), LED // set it
        cbi     _SFR_IO_ADDR(PORTB), PB5 /* and clear it */
        ldi     temp, hi8(RAMEND)
        out     _SFR_IO_ADDR(SPH), temp
        ldi     temp, lo8(RAMEND)
        out     _SFR_IO_ADDR(SPL), temp
        ldi     temp, (1 << CS01) | (1 << CS00)
        out     _SFR_IO_ADDR(TCCR0B), temp
        ldi     temp, (1 << WGM12) | _BV(CS11)
        sts     TCCR1B, temp
        lds     r17, TCNT1L
        lds     r18, TCNT1H
        lds     r19, UDR0
        ldi     temp, lo8(UBRR_FOR(9600))
        sts     UBRR0L, temp
        ldi     temp, hi8(UBRR_FOR(9600))
        sts     UBRR0H, temp
        ldi     XL, lo8(DELAY_COUNT(250, 1000))
        ldi     XH, hi8(DELAY_COUNT(250, 1000))
        in      temp, _SFR_IO_ADDR(SREG)
        sbrc    temp, SREG_I
        rjmp    start
#ifdef __AVR_ATmega328P__
        ldi     r20, 1
#else
        ldi     r20, 2
#endif
#if defined(TWBR) && RAMEND > 0x400
        ldi     r21, 3
#elif defined(NOTHING)
        ldi     r21, 4
#else
        ldi     r21, 5
#endif
#ifndef NOTHING
        ldi     r22, 6
# if 0
        ldi     r22, 7
#  ifdef __AVR__
        ldi     r22, 8
#  endif
# endif
#endif
#undef temp
        .equ    temp, 9
        ldi     r23, temp
        rjmp    TIMER0_OVF_vect
TIMER0_OVF_vect:
        reti
text:   .ascii  "PORTB // is not replaced; here"
        .byte   'P', ';', LED
        .p2align 1
