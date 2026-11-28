; Directives, expressions, numbers, strings, labels, and comments, compared with GNU as.
# A '#' at the start of a line is a comment.
/* A block comment
   over two lines. */
        .text
        .global start
start:  ldi r16, 0x10           ; hexadecimal
        ldi r17, 010            ; octal
        ldi r18, 0b101          /* binary, then a block comment */
        ldi r19, 'A'            ; character
        ldi r20, '\n'           ; escaped character
        ldi r21, -1             ; two's complement
        ldi R22, ~0x0F          ; register names in any case
        LDI r23, 255            ; mnemonics in any case

; Operator precedence and results as in GNU as.
        .byte 1+2|4, 1|2+4, 2*3|1, 2|3*4, 10-2-3, 7/2, -7/2, -7%3, 1<<3+1, 6&3^1, ~0&0xff, !0, !5
        .byte 1 == 1, 1 != 2, 2 > 1, 1 < 2, 1 >= 2, 1 <= 2, 1 <> 1, 1 && 0, 1 || 0, (1 + 2) * 3
        .balign 2

; Byte-select functions (avr-as 2.26 accepts these in instruction operands, not in .byte).
        ldi r16, lo8(0x1234)
        ldi r17, hi8(0x1234)
        ldi r18, hh8(0x123456)
        ldi r19, hlo8(0x123456)
        ldi r20, hhi8(0x12345678)
        ldi r21, lo8(-1)
        ldi r22, hi8(-1)
        ldi r23, pm_lo8(0x1234)
        ldi r24, pm_hi8(0x1234)
        ldi r25, pm_hh8(0x123456)

; Symbols: .equ, .set, and =, defined before and after use.
        .equ LED_BIT, 5
        .set COUNT, 3
        TABLE_SIZE = COUNT * 2
        ldi r24, LED_BIT + 1
        ldi r25, TABLE_SIZE
        ldi r26, LATER
        .equ LATER, 0x42
        .set COUNT, 4           ; .set can change a symbol
        ldi r27, COUNT

; Labels, including numeric local labels and case-sensitive names.
1:      nop
        rjmp 1b
        rjmp 1f
1:      nop
lower:  nop
LOWER:  nop
        rjmp lower
        rjmp LOWER
        rjmp .-2                ; jump to itself
        rjmp .                  ; on to the next instruction
        brne .+2
        eor r1, r1 $ nop        ; two statements on one line

; Program memory addresses for ICALL and LPM.
        ldi r30, lo8(pm(target))
        ldi r31, hi8(pm(target))
        ldi r30, pm_lo8(target)
        ldi r31, pm_hi8(target)
        ldi r30, lo8(table)
        ldi r31, hi8(table)
        jmp target
        call target
target: ret
        .word pm(target), target, -2, 0x1234, 'a', 'b' + 1
        .short 7
        .2byte 8
        .long 0x11223344
        .int 5
        .4byte -1

; Data.
table:  .byte 1, 2, 3
        .ascii "hi"
        .asciz "x"
        .string "yz"
        .ascii "a\n\t\\\"\0\x41\101"
        .space 3
        .skip 2, 0xAA
        .p2align 2, 0x55
        .align 3
        .balign 4, 0x11
        .byte .
        .org 0x200
        .byte 0x77
        .org . + 3, 0xFF
        .byte 0x88
        .balign 2
        rjmp start
        .end
        This line is after .end, so the assembler does not read it.
