; SPDX-License-Identifier: MIT
; Copyright (c) 2026 Brian Fiegel.
;
; Cycle-exact timer sequences for v2_timers.ino. Each function disables interrupts, saves the timer registers the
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

; uint8_t v2_first_count(uint8_t d, uint8_t n, uint8_t cs): resets the prescaler (PSRSYNC), waits d cycles, selects
; clock cs for Timer0, waits n cycles, and returns TCNT0.
.global v2_first_count
v2_first_count:
    TIMER0_SAVE
    ldi r23, (1 << PSRSYNC)
    ldi r26, lo8(gs(fc_select_end))
    ldi r27, hi8(gs(fc_select_end))
    sub r26, r22
    sbc r27, r1
    SLED_Z fc_reset_end, r24
    out IO(GTCCR), r23
    ijmp
    SLED
fc_reset_end:
    out IO(TCCR0B), r20
    movw r30, r26
    ijmp
    SLED
fc_select_end:
    in r24, IO(TCNT0)
    TIMER0_RESTORE
    ret

; uint16_t v2_tsm(uint8_t cs): holds the prescaler with TSM and PSRSYNC, selects clock cs, and returns TCNT0 20 cycles
; later (low byte) and 20 cycles after TSM is released (high byte).
.global v2_tsm
v2_tsm:
    TIMER0_SAVE
    ldi r23, (1 << TSM) | (1 << PSRSYNC)
    out IO(GTCCR), r23
    out IO(TCCR0B), r24
    .rept 20
    nop
    .endr
    in r22, IO(TCNT0)
    out IO(GTCCR), r1
    .rept 20
    nop
    .endr
    in r25, IO(TCNT0)
    mov r24, r22
    TIMER0_RESTORE
    ret

; uint16_t v2_ctc(uint8_t value, uint8_t n, uint8_t running): Timer0 in CTC mode with OCR0A = 5 at clk/1. With running
; 0, writes TCNT0 = value with the timer stopped and then starts it; otherwise writes TCNT0 = value while it counts,
; one cycle after clearing the flags. Returns TCNT0 (low byte) and TIFR0 (high byte) n cycles later.
.global v2_ctc
v2_ctc:
    TIMER0_SAVE
    ldi r23, 5
    out IO(OCR0A), r23
    ldi r23, (1 << WGM01)
    out IO(TCCR0A), r23
    ldi r23, 0x07
    out IO(TIFR0), r23
    ldi r25, 1
    SLED_Z ctc_end, r22
    tst r20
    breq ctc_stopped
    out IO(TCCR0B), r25
    .rept 12
    nop
    .endr
    out IO(TIFR0), r23
    out IO(TCNT0), r24
    ijmp
ctc_stopped:
    out IO(TCNT0), r24
    out IO(TCCR0B), r25
    ijmp
    SLED
ctc_end:
    in r24, IO(TCNT0)
    in r25, IO(TIFR0)
    TIMER0_RESTORE
    ret

; uint8_t v2_t0(uint8_t rising): Timer0 clocked by T0 (rising or falling edge), with T0 an output; drives the
; counted edge and reads TCNT0 in each of the 8 cycles after it. Bit k of the result is set when the read k + 1 cycles
; after the edge was not 0.
.global v2_t0
v2_t0:
    TIMER0_SAVE
    sbi IO(T0_DDR), T0_BIT
    ldi r25, 6
    tst r24
    breq t0_falling
    cbi IO(T0_PORT), T0_BIT
    ldi r25, 7
    rjmp t0_ready
t0_falling:
    sbi IO(T0_PORT), T0_BIT
t0_ready:
    out IO(TCCR0B), r25
    .rept 16
    nop
    .endr
    out IO(TCNT0), r1
    in r23, IO(T0_PORT)
    ldi r25, (1 << T0_BIT)
    eor r23, r25
    .rept 8
    nop
    .endr
    out IO(T0_PORT), r23
    in r20, IO(TCNT0)
    in r22, IO(TCNT0)
    in r24, IO(TCNT0)
    in r25, IO(TCNT0)
    in r26, IO(TCNT0)
    in r27, IO(TCNT0)
    in r30, IO(TCNT0)
    in r31, IO(TCNT0)
    cbi IO(T0_PORT), T0_BIT
    cbi IO(T0_DDR), T0_BIT
    clr r23
    cpse r20, r1
    ori r23, 0x01
    cpse r22, r1
    ori r23, 0x02
    cpse r24, r1
    ori r23, 0x04
    cpse r25, r1
    ori r23, 0x08
    cpse r26, r1
    ori r23, 0x10
    cpse r27, r1
    ori r23, 0x20
    cpse r30, r1
    ori r23, 0x40
    cpse r31, r1
    ori r23, 0x80
    mov r24, r23
    TIMER0_RESTORE
    ret

; uint16_t v2_icp(uint8_t rising): Timer1 at clk/1 from 0, with ICP1 an output; drives the captured edge 10 cycles
; after the timer starts and returns ICR1, or 0xFFFF if nothing was captured.
.global v2_icp
v2_icp:
    in r18, IO(SREG)
    cli
    lds r19, TCCR1A
    lds r21, TCCR1B
    sts TCCR1B, r1
    sts TCCR1A, r1
    sts TCNT1H, r1
    sts TCNT1L, r1
    sbi IO(ICP_DDR), ICP_BIT
    ldi r25, (1 << CS10)
    tst r24
    breq icp_falling
    cbi IO(ICP_PORT), ICP_BIT
    ldi r25, (1 << ICES1) | (1 << CS10)
    rjmp icp_ready
icp_falling:
    sbi IO(ICP_PORT), ICP_BIT
icp_ready:
    .rept 8
    nop
    .endr
    ldi r23, (1 << ICF1)
    out IO(TIFR1), r23
    in r22, IO(ICP_PORT)
    ldi r23, (1 << ICP_BIT)
    eor r22, r23
    sts TCCR1B, r25
    .rept 10
    nop
    .endr
    out IO(ICP_PORT), r22
    .rept 10
    nop
    .endr
    sts TCCR1B, r1
    lds r24, ICR1L
    lds r25, ICR1H
    sbis IO(TIFR1), ICF1
    ser r24
    sbis IO(TIFR1), ICF1
    ser r25
    cbi IO(ICP_PORT), ICP_BIT
    cbi IO(ICP_DDR), ICP_BIT
    ldi r23, (1 << ICF1) | (1 << TOV1)
    out IO(TIFR1), r23
    sts TCNT1H, r1
    sts TCNT1L, r1
    sts TCCR1A, r19
    sts TCCR1B, r21
    out IO(SREG), r18
    ret

; void v2_ain1_set(uint8_t high): makes AIN1 an output at the given level.
.global v2_ain1_set
v2_ain1_set:
    sbi IO(AIN1_DDR), AIN1_BIT
    cbi IO(AIN1_PORT), AIN1_BIT
    tst r24
    breq ain1_done
    sbi IO(AIN1_PORT), AIN1_BIT
ain1_done:
    ret

; void v2_ain1_release(void): makes AIN1 an input without the pull-up.
.global v2_ain1_release
v2_ain1_release:
    cbi IO(AIN1_PORT), AIN1_BIT
    cbi IO(AIN1_DDR), AIN1_BIT
    ret

; uint8_t v2_ac(uint8_t n): flips AIN1, waits n cycles, and returns ACSR.
.global v2_ac
v2_ac:
    in r18, IO(SREG)
    cli
    in r23, IO(AIN1_PORT)
    ldi r25, (1 << AIN1_BIT)
    eor r23, r25
    SLED_Z ac_end, r24
    out IO(AIN1_PORT), r23
    ijmp
    SLED
ac_end:
    in r24, IO(ACSR)
    out IO(SREG), r18
    ret

; uint8_t v2_ac_fast(void): flips AIN1 and reads ACSR in each of the 8 cycles after it. Bit k of the result is ACO as
; the read k + 1 cycles after the flip saw it.
.global v2_ac_fast
v2_ac_fast:
    in r18, IO(SREG)
    cli
    in r23, IO(AIN1_PORT)
    ldi r25, (1 << AIN1_BIT)
    eor r23, r25
    out IO(AIN1_PORT), r23
    in r20, IO(ACSR)
    in r21, IO(ACSR)
    in r22, IO(ACSR)
    in r24, IO(ACSR)
    in r25, IO(ACSR)
    in r26, IO(ACSR)
    in r27, IO(ACSR)
    in r30, IO(ACSR)
    clr r23
    sbrc r20, ACO
    ori r23, 0x01
    sbrc r21, ACO
    ori r23, 0x02
    sbrc r22, ACO
    ori r23, 0x04
    sbrc r24, ACO
    ori r23, 0x08
    sbrc r25, ACO
    ori r23, 0x10
    sbrc r26, ACO
    ori r23, 0x20
    sbrc r27, ACO
    ori r23, 0x40
    sbrc r30, ACO
    ori r23, 0x80
    mov r24, r23
    out IO(SREG), r18
    ret

#if !defined(__AVR_ATmega2560__)
; uint8_t v2_dwdr(uint8_t value): writes DWDR (I/O 0x31) and returns what it reads back.
.global v2_dwdr
v2_dwdr:
    out 0x31, r24
    in r24, 0x31
    ret

; uint8_t v2_dwdr_read(void): returns DWDR.
.global v2_dwdr_read
v2_dwdr_read:
    in r24, 0x31
    ret
#endif
