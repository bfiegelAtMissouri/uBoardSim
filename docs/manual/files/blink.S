; SPDX-License-Identifier: MIT
; Copyright (c) 2026 Brian Fiegel.

; Blinks the Uno's LED, on pin 13 (PB5), about once a second.
#include <avr/io.h>

        .global main
main:
        sbi   _SFR_IO_ADDR(DDRB), 5     ; pin 13 is an output
loop:
        sbi   _SFR_IO_ADDR(PINB), 5     ; writing 1 to PINB inverts the pin
        ldi   r20, 31                   ; 31 x 65,536 x 4 cycles is half a second at 16 MHz
wait:
        ldi   r24, 0
        ldi   r25, 0
count:
        sbiw  r24, 1                    ; r25:r24 counts down from 65,536
        brne  count
        dec   r20
        brne  wait
        rjmp  loop
