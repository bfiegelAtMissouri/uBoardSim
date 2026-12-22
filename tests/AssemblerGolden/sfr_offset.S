; SPDX-License-Identifier: MIT
; Copyright (c) 2026 Brian Fiegel.
; __SFR_OFFSET 0 before <avr/io.h> makes the names I/O addresses, for in and out without _SFR_IO_ADDR.
#define __SFR_OFFSET 0
#include <avr/io.h>
start:  sbi     DDRB, DDB5
loop:   sbi     PINB, PINB5
        in      r24, TIFR0
        out     PORTD, r24
        sts     TIMSK1, r24
        rjmp    loop
