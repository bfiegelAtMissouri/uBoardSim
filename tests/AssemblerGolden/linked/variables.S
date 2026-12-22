; SPDX-License-Identifier: MIT
; Copyright (c) 2026 Brian Fiegel.
; Variables in every section, .data copied and .bss cleared by the start-up code, and an interrupt routine.
#include <avr/io.h>
        .global __do_copy_data
        .global __do_clear_bss
        .data
table:  .byte   1, 2, 3
count:  .word   0x1234, table, main
name:   .asciz  "abc"
        .section .bss
total:  .space  2
        .lcomm  mine, 1
        .lcomm  four, 4
        .comm   three, 3
        .comm   big, 20
        .comm   one, 1
        .comm   pair, 6, 2
        .section .noinit
kept:   .space  1
        .text
        .global main
main:   ldi     r26, lo8(table)
        ldi     r27, hi8(table)
        ldi     r28, lo8(big+1)
        ldi     r29, hi8(big+1)
        subi    r30, lo8(-(table))
        sbci    r31, hi8(-(table))
        lds     r20, count
        lds     r21, count+1
        lds     r22, mine
        lds     r22, four
        lds     r23, three
        lds     r24, one
        lds     r25, pair
        sts     total, r20
        sts     kept, r21
        rcall   sub
        rjmp    exit
        .data
later:  .byte   7
        .text
sub:    ldi     r30, lo8(text)
        ldi     r31, hi8(text)
        ret
        .global INT0_vect
INT0_vect:
        reti
text:   .ascii  "odd"
