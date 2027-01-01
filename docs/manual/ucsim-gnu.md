# The ATmega328P, ESP32-C3, and RP2040 in uCSim

These three use the GNU assembler's syntax, the same as the Arduino IDE, ESP-IDF, and the Pico SDK, so what you write here moves to a real
board. Choose the processor in the toolbar first. Every program on this page is complete.

## What changes from the 68HC11

| | 68HC11 | ATmega328P | ESP32-C3 | RP2040 |
|:--|:--|:--|:--|:--|
| Registers | A, B, X, Y | r0 to r31, 8 bits | a0-a7, t0-t6, s0-s11, 32 bits | r0 to r12, 32 bits |
| A comment starts with | `*` or a space after the operand | `;` | `#` | `@` |
| Load the number 5 | `LDAA #5` | `ldi r16, 5` | `li a0, 5` | `movs r0, #5` |
| Hex | `$1F` | `0x1F` | `0x1F` | `0x1F` |
| Call, return | `JSR`, `RTS` | `call`, `ret` | `jal`, `ret` | `bl`, `bx lr` |
| The program ends | `STOP` | `ret` from main | `ret` from main | `bx lr` from main |

A label ends with a colon, and may be followed by an instruction on the same line. Operands are separated by commas, with the destination first except in a store.
The program starts at `main`, which `.global main` makes known.

Variables go after `.data`, constants and code after `.text`. The stack is ready when `main` starts.

## The same program three times

Each adds the numbers in a table and stores their sum, 67.

On the ATmega328P, X is a pointer made of r26 and r27, and `X+` moves it along by itself. `.global __do_copy_data` copies the
starting values from flash to SRAM:

```asm
#include <avr/io.h>
        .global __do_copy_data
        .data
table:  .byte   3, 14, 15, 9, 26
sum:    .byte   0

        .text
        .global main
main:   ldi     XL, lo8(table)      ; X points to the table
        ldi     XH, hi8(table)
        ldi     r16, 5              ; how many are left
        clr     r17                 ; the sum so far
next:   ld      r18, X+             ; take a number
        add     r17, r18
        dec     r16
        brne    next
        sts     sum, r17
        ret
```

On the ESP32-C3 there are no flags: a branch compares registers itself.

```asm
        .data
table:  .byte   3, 14, 15, 9, 26
        .balign 4
sum:    .word   0

        .text
        .global main
main:   la      a0, table           # a0 points to the table
        li      a1, 5               # how many are left
        li      a2, 0               # the sum so far
next:   lbu     a3, 0(a0)           # take a number
        addi    a0, a0, 1
        add     a2, a2, a3
        addi    a1, a1, -1
        bnez    a1, next
        la      a0, sum
        sw      a2, 0(a0)
        ret
```

On the RP2040, instructions that end in `s` set the flags, and `ldr r0, =table` loads an address. `.thumb_func` goes before `main` and before each
interrupt routine:

```asm
        .syntax unified
        .data
table:  .byte   3, 14, 15, 9, 26
        .balign 4
sum:    .word   0

        .text
        .global main
        .thumb_func
main:   ldr     r0, =table          @ r0 points to the table
        movs    r1, #5              @ how many are left
        movs    r2, #0              @ the sum so far
next:   ldrb    r3, [r0]            @ take a number
        adds    r0, #1
        adds    r2, r2, r3
        subs    r1, #1
        bne     next
        ldr     r0, =sum
        str     r2, [r0]
        bx      lr
```

`.balign 4` puts the word at a multiple of 4. The RP2040 stops with a fault at a word that is not.

## Subroutines

Pass values in the first registers, and get the result back in the same place. Each processor has registers that a subroutine may change and
registers that it must give back unchanged:

| | Values and result | Free to change | Save first |
|:--|:--|:--|:--|
| ATmega328P | r24, then r22 | r18-r27, r30, r31 | r2-r17, r28, r29 |
| ESP32-C3 | a0-a7, result in a0 | a and t registers | s registers, and ra if it calls another |
| RP2040 | r0-r3, result in r0 | r0-r3, r12 | r4-r11, and lr if it calls another |

The ESP32-C3 and the RP2040 keep the return address in a register, so a second call loses the first one's. On the RP2040, begin such a subroutine with
`push {r4, lr}` and end it with `pop {r4, pc}`. The ESP32-C3 has no push: make room with `addi sp, sp, -16`, store with
`sw ra, 12(sp)`, and undo both at the end.

`main` is a subroutine too. If it calls one, it saves its own return address the same way.

## A pin that blinks by itself

A timer can drive a pin while the program does nothing. This ATmega328P program makes a square wave of 1 kHz on PD6:

```asm
#include <avr/io.h>
        .global main
main:   sbi     _SFR_IO_ADDR(DDRD), DDD6            ; PD6 is an output
        ldi     r16, 124
        out     _SFR_IO_ADDR(OCR0A), r16            ; 125 counts each half
        ldi     r16, (1 << COM0A0) | (1 << WGM01)   ; invert PD6 at each match
        out     _SFR_IO_ADDR(TCCR0A), r16
        ldi     r16, (1 << CS01) | (1 << CS00)      ; count every 64 cycles
        out     _SFR_IO_ADDR(TCCR0B), r16
done:   rjmp    done
```

Open **Pin Scope**, choose PD6, and press **Run**. The frequency is 16 MHz / 64 / 125 / 2. Halve OCR0A and see what happens to it.

`in`, `out`, `sbi`, and `cbi` need `_SFR_IO_ADDR(...)` around a register's name. The registers farther up, such as TCCR1B, take `lds` and `sts` with the
name alone.

## Analog pins

To try the A/D converter, open **A/D converter** in the I/O Registers panel and set a pin's voltage with its slider. The analog
comparator's two pins have sliders under **Analog comparator**.

## The serial port

This one sends a greeting at 9600 baud. It appears in the **Serial Port** panel:

```asm
#include <avr/io.h>
        .global main
main:   ldi     r16, 103                    ; 9600 baud at 16 MHz
        sts     UBRR0L, r16
        ldi     r16, 1 << TXEN0
        sts     UCSR0B, r16                 ; the transmitter on
        ldi     ZL, lo8(text)
        ldi     ZH, hi8(text)
next:   lpm     r17, Z+                     ; a character, from flash
        tst     r17
        breq    done                        ; 0 ends the text
wait:   lds     r16, UCSR0A
        sbrs    r16, UDRE0                  ; room for a byte?
        rjmp    wait
        sts     UDR0, r17
        rjmp    next
done:   ret

text:   .asciz  "Hello from uCSim"
        .balign 2
```

To receive, turn the receiver on too (RXEN0), and wait for RXC0 in UCSR0A before each `lds` of UDR0. Type in the panel's box and
press **Send**.

## Pins on the ESP32-C3 and RP2040

Peripherals are memory addresses there. Include their names, load the address, and read or write a whole word. This RP2040 program sets GPIO15 high:

```asm
#include "hardware/regs/addressmap.h"
#include "hardware/regs/io_bank0.h"
#include "hardware/regs/sio.h"
        .syntax unified
        .text
        .global main
        .thumb_func
main:   ldr     r0, =IO_BANK0_BASE + IO_BANK0_GPIO15_CTRL_OFFSET
        movs    r1, #5                          @ function 5: the program drives it
        str     r1, [r0]
        ldr     r0, =SIO_BASE
        ldr     r1, =1 << 15
        str     r1, [r0, #SIO_GPIO_OE_SET_OFFSET]
        str     r1, [r0, #SIO_GPIO_OUT_SET_OFFSET]
        bx      lr
```

And this ESP32-C3 program does the same with GPIO10:

```asm
#include "soc/gpio_reg.h"
        .text
        .global main
main:   li      a1, 1 << 10
        li      a0, GPIO_ENABLE_W1TS_REG
        sw      a1, 0(a0)                   # an output
        li      a0, GPIO_OUT_W1TS_REG
        sw      a1, 0(a0)                   # and high
        ret
```

Registers whose names end in `W1TS` or `SET` change only the bits you write as 1, so you need not read them first.

## Macros and more than one file

A macro is a group of instructions with a name. This ESP32-C3 program adds three numbers with one:

```asm
        .macro  addnext to, pointer             # to += *pointer++
        lw      t0, 0(\pointer)
        addi    \pointer, \pointer, 4
        add     \to, \to, t0
        .endm

        .data
sum:    .word   0
        .section .rodata
table:  .word   22, 5, 40

        .text
        .global main
main:   la      a0, table
        li      a1, 0
        .rept   3
        addnext a1, a0
        .endr
        la      a0, sum
        sw      a1, 0(a0)
        ret
```

The List View shows the instructions that each use puts in the program, with + before them, and **Step** goes through them one by
one. A macro is not a subroutine: its instructions are in the program once for each use. In a macro, end a label's name with `\@`, or
use a number such as `1:`, so that each use has a label of its own.

To keep macros in a file of their own, save it in the folder of your program, and write `.include "mymacros.inc"`. Save the
program first, so that uCSim knows the folder. The browser version of uCSim cannot read other files.

A table or a picture that is a file already needs no typing: `.incbin "table.bin"` puts the file's bytes there as they are.

Macros work the same on the ATmega328P and the RP2040. This ATmega328P program adds the same numbers, from a table in flash:

```asm
        .macro  addnext to                      ; to += the next byte at Z
        lpm     r0, Z+
        add     \to, r0
        .endm

        .section .bss
sum:    .space  1
        .section .progmem.data
table:  .byte   22, 5, 40

        .text
        .global main
main:   ldi     r30, lo8(table)
        ldi     r31, hi8(table)
        ldi     r16, 0
        .rept   3
        addnext r16
        .endr
        sts     sum, r16
        ret
```

## Structures

When several values belong together, `.struct 0` names their places. Each label after it is a number, the distance of its field from the
start, and `.space` says how large the field is. Nothing goes in memory until the next `.data` or `.text`. This ESP32-C3 program
adds the prices of two items, each with a count of its own:

```asm
        .struct 0
price:  .space  4                               # price is 0
count:  .space  4                               # count is 4
itemsize:                                       # and a whole item takes 8 bytes

        .data
items:  .word   15, 2                           # 2 at 15
        .word   37, 1                           # 1 at 37
total:  .word   0

        .text
        .global main
main:   la      a0, items
        li      a1, 2                           # how many items are left
        li      a2, 0                           # the sum so far
next:   lw      t0, price(a0)
        lw      t1, count(a0)
        mul     t0, t0, t1
        add     a2, a2, t0
        addi    a0, a0, itemsize                # the next item
        addi    a1, a1, -1
        bnez    a1, next
        la      a0, total
        sw      a2, 0(a0)
        ret
```

To give an item another field, add it after `.struct`: the instructions follow by themselves, and only the data needs its values. The
RP2040 writes `ldr r0, [r1, #count]`, and the ATmega328P `ldd r24, Y+count`. `.offset` is another name for `.struct`.

## The cache

The ESP32-C3 and RP2040 keep the program in flash, which is slow, and read it through a small, fast memory: the cache. The **Cache** panel
shows what is in it. Step through a loop and watch: the first time around, an instruction can miss, and its line comes from flash,
which takes over a hundred cycles on the ESP32-C3. From then on each one hits. The last instruction's address is shown split as the cache uses it: the set
where it looks, the byte in the line, and the tag, which tells the lines of one set apart.

On the ESP32-C3, code can be in SRAM instead, where it never waits for flash. The start-up code copies what follows
`.section .iram1, "ax"` there before the program starts:

```asm
        .section .iram1, "ax"                   # in SRAM
add3:   lw      t0, 0(a0)                       # a1 = the sum of three words at a0
        lw      t1, 4(a0)
        lw      t2, 8(a0)
        add     a1, t0, t1
        add     a1, a1, t2
        ret

        .data
table:  .word   22, 5, 40
sum:    .word   0

        .text                                   # in flash
        .global main
main:   mv      s0, ra                          # call changes ra
        la      a0, table
        call    add3
        la      a0, sum
        sw      a1, 0(a0)
        jr      s0
```

Step through it: in `add3` the Cache panel's reads stand still. Put `.text` in place of the `.section` line, and they count again. Use `call`
to go from flash to SRAM, since `jal` and `j` do not reach that far.

## Deep sleep

In deep sleep an ESP32-C3 turns off nearly everything, SRAM too, and when it wakes, the program starts again from `main`. Only the
8 KB of RTC memory keep their values. A variable is there after `.section .rtc.data, "aw"`, or `.section .rtc.bss, "aw"` when it starts at 0, and
code after `.section .rtc.text, "ax"`. This program sleeps for 1 ms at a time, until it has started three times:

```asm
#include "soc/rtc_cntl_reg.h"

        .section .rtc.data, "aw"
starts: .word   0                               # deep sleep keeps it

        .data
fresh:  .word   0                               # deep sleep does not

        .text
        .global main
main:   lw      a0, fresh                       # count this start in both
        addi    a0, a0, 1
        sw      a0, fresh, t0
        lw      a0, starts
        addi    a0, a0, 1
        sw      a0, starts, t0
        li      a1, 3
        beq     a0, a1, done

        li      t0, RTC_CNTL_TIME_UPDATE_REG
        li      t1, RTC_CNTL_TIME_UPDATE
        sw      t1, 0(t0)                       # what time is it?
        li      t0, RTC_CNTL_TIME_LOW0_REG
        lw      t1, 0(t0)
        addi    t1, t1, 136                     # wake 1 ms from now: the clock is 136 kHz
        li      t0, RTC_CNTL_SLP_TIMER0_REG
        sw      t1, 0(t0)
        li      t0, RTC_CNTL_SLP_TIMER1_REG
        li      t1, RTC_CNTL_MAIN_TIMER_ALARM_EN
        sw      t1, 0(t0)
        li      t0, RTC_CNTL_WAKEUP_STATE_REG
        li      t1, 8 << RTC_CNTL_WAKEUP_ENA_S  # the timer wakes the chip
        sw      t1, 0(t0)
        li      t0, RTC_CNTL_DIG_PWC_REG
        li      t1, RTC_CNTL_DG_WRAP_PD_EN      # turn off the rest: deep sleep
        sw      t1, 0(t0)
        li      t0, RTC_CNTL_STATE0_REG
        li      t1, RTC_CNTL_SLEEP_EN
        sw      t1, 0(t0)                       # good night
wait:   j       wait
done:   ret
```

At the end `starts` is 3 and `fresh` is 1. RTC memory is slower than SRAM: an instruction of 4 bytes takes 2 cycles there.

A reset that is not a wake from deep sleep gives those variables their first values again. To keep a variable through a software or watchdog
reset too, put it after `.section .rtc_noinit, "aw"`. Nothing sets it, so at power-on it holds no value to rely on: store a number of your own
beside it, and look for that number first. This program restarts the chip until it has started three times:

```asm
#include "soc/rtc_cntl_reg.h"

        .equ    MAGIC, 0x600DF00D

        .section .rtc_noinit, "aw"
magic:  .space  4                               # MAGIC once starts has a value
starts: .space  4

        .text
        .global main
main:   lw      a0, magic
        li      a1, MAGIC
        beq     a0, a1, count                   # a reset, not the power-on?
        sw      a1, magic, t0
        sw      zero, starts, t0                # power-on: start from 0
count:  lw      a0, starts
        addi    a0, a0, 1
        sw      a0, starts, t0
        li      a1, 3
        beq     a0, a1, done
        li      t0, RTC_CNTL_OPTIONS0_REG
        li      t1, RTC_CNTL_SW_SYS_RST
        sw      t1, 0(t0)                       # restart the chip
wait:   j       wait
done:   ret
```

## From uCSim to a board

A `.S` file for the ATmega328P runs on an Uno: in uBoardSim, load it into an Uno in a design
([Loading programs](programs.md)), or add it to an Arduino sketch. Interrupts, the start-up state, and the other
peripherals are in the Help tab's guide for each processor.

## From another assembler to uCSim

**Open** takes the `.hex` file that the GNU tools make. A program for the ATmega328P needs nothing special: avr-gcc's `.hex` opens as it is,
and so does an Arduino sketch's. For the ESP32-C3 and the RP2040, the program must be linked for the addresses where uCSim puts one, and
without the maker's library, whose start-up code needs more of the chip than uCSim runs:

```
riscv32-esp-elf-as -march=rv32imc_zicsr prog.s -o prog.o
riscv32-esp-elf-ld -Ttext=0x42000020 -Tdata=0x3FC80000 --section-start=.rodata=0x3C100000 -e main prog.o -o prog.elf
riscv32-esp-elf-objcopy -O ihex prog.elf prog.hex

arm-none-eabi-as -mcpu=cortex-m0plus -mthumb prog.s -o prog.o
arm-none-eabi-ld -Ttext=0x10000200 -Tdata=0x200000C0 --section-start=.rodata=0x10100000 -e main prog.o -o prog.elf
arm-none-eabi-objcopy -O ihex prog.elf prog.hex
```

A `.hex` file does not say how large `.bss` is. The source that uCSim makes sets 4096 bytes after `.data` to 0; change the number at its end if
the program has more. For a sketch or a program that uses ESP-IDF or the Pico SDK, use a board in uBoardSim.
