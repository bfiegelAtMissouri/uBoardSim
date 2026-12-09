; SPDX-License-Identifier: MIT
; Copyright (c) 2026 Brian Fiegel.
;
; Cycle-exact ADC sequences for m5_adc.ino. Timer1 runs at clk/1 from 0 as the clock. The ADC interrupt, taken while
; the CPU runs a NOP sled, copies TCNT1 into r3:r2, so its latency is the same every time.

#include <avr/io.h>

#define IO(reg) _SFR_IO_ADDR(reg)
#define SLED_WORDS 140
#define WAIT_WORDS 3600

.macro SLED
    .rept SLED_WORDS
    nop
    .endr
.endm

.global ADC_vect
ADC_vect:
    lds r2, TCNT1L
    lds r3, TCNT1H
    reti

; uint32_t m5_convert(uint8_t adps, uint8_t d, uint8_t second): with Timer1 started at clk/1, enables the ADC at
; prescaler adps from off two cycles later (time 0 of the ADC prescaler, at TCNT1 about 2). With second 0, starts the
; first conversion d cycles after enabling it; with second 1, runs the first conversion to its end, waits for ADIF,
; and starts a second one d cycles later. Returns TCNT1 at the conversion's start (read just before the write that sets
; ADSC; low word) and TCNT1 as the ADC interrupt saw it (high word), or 0xFFFF if no interrupt came.
.global m5_convert
m5_convert:
    push r2
    push r3
    push r28
    push r29
    in r18, IO(SREG)
    cli
    lds r19, TIMSK0
    sts TIMSK0, r1
    lds r28, TCCR1A
    lds r29, TCCR1B
    sts TCCR1B, r1
    sts TCCR1A, r1
    sts TCNT1H, r1
    sts TCNT1L, r1
    ldi r23, (1 << ADIF)
    sts ADCSRA, r23
    ldi r23, 0xFF
    mov r2, r23
    mov r3, r23
    mov r23, r24
    ori r23, (1 << ADEN)
    mov r21, r23
    ori r21, (1 << ADSC) | (1 << ADIE)
    ldi r30, lo8(gs(convert_delay_end))
    ldi r31, hi8(gs(convert_delay_end))
    sub r30, r22
    sbc r31, r1
    ldi r25, (1 << CS10)
    sts TCCR1B, r25
    sts ADCSRA, r23
    tst r20
    breq convert_delay
    ori r23, (1 << ADSC)
    sts ADCSRA, r23
convert_wait:
    lds r25, ADCSRA
    sbrs r25, ADIF
    rjmp convert_wait
    ori r25, (1 << ADIF)
    sts ADCSRA, r25
convert_delay:
    ijmp
    SLED
convert_delay_end:
    lds r22, TCNT1L
    lds r23, TCNT1H
    sts ADCSRA, r21
    sei
    .rept WAIT_WORDS
    nop
    .endr
    cli
    mov r24, r2
    mov r25, r3
    ldi r20, (1 << ADIF)
    sts ADCSRA, r20
    sts TCCR1B, r1
    sts TCNT1H, r1
    sts TCNT1L, r1
    ldi r20, (1 << ICF1) | (1 << OCF1B) | (1 << OCF1A) | (1 << TOV1)
    out IO(TIFR1), r20
    sts TCCR1A, r28
    sts TCCR1B, r29
    sts TIMSK0, r19
    out IO(SREG), r18
    pop r29
    pop r28
    pop r3
    pop r2
    ret
