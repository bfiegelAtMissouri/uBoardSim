; Blink the Arduino Uno's built-in LED (PB5, pin 13) at about 1 Hz on a 16 MHz ATmega328P, in GNU as syntax.
; I/O register addresses as the IN, OUT, SBI, and CBI instructions use them (data address - 0x20).
        .equ DDRB, 0x04
        .equ PORTB, 0x05
        .equ PINB, 0x03
        .equ LED, 5
        .equ SPL, 0x3D
        .equ SPH, 0x3E
        .equ RAMEND, 0x08FF

        .org 0x0000
        jmp reset               ; reset vector

        .org 0x0068             ; past the 26 two-word interrupt vectors
reset:
        ldi r16, lo8(RAMEND)    ; stack at the top of SRAM
        out SPL, r16
        ldi r16, hi8(RAMEND)
        out SPH, r16
        sbi DDRB, LED           ; PB5 is an output

loop:
        sbi PINB, LED           ; writing 1 to PINB toggles PORTB
        rcall delay_500ms
        rjmp loop

; Waits about 500 ms: 8,000,000 cycles at 16 MHz.
delay_500ms:
        push r18
        push r19
        push r20
        ldi r18, lo8(DELAY_COUNT)
        ldi r19, hi8(DELAY_COUNT)
        ldi r20, hh8(DELAY_COUNT)
1:      subi r18, 1             ; 24-bit count down, 5 cycles a pass
        sbci r19, 0
        sbci r20, 0
        brne 1b
        pop r20
        pop r19
        pop r18
        ret
        .equ DELAY_COUNT, 8000000 / 5

; A table in flash, read with LPM.
message:
        .asciz "ATMegaSim"
        .balign 2
read_message:
        ldi r30, lo8(message)
        ldi r31, hi8(message)
2:      lpm r24, Z+
        tst r24
        brne 2b
        ret
