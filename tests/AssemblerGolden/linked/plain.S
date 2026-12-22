; SPDX-License-Identifier: MIT
; Copyright (c) 2026 Brian Fiegel.
; A global main alone: the vectors and the start-up code, with a table aligned to 32 bytes in flash.
#include <avr/io.h>
        .global main
main:   sbi     _SFR_IO_ADDR(DDRB), DDB0
loop:   rjmp    loop
        .p2align 5
table:  .byte   1, 2, 3
