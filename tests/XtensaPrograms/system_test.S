/*
 * Tests of the parts of the Xtensa core that compiled C does not reach: exceptions that a handler resumes from, the
 * floating point coprocessor enable, CALL4 and CALL12 windows, zero-overhead loops, S32C1I, a high-priority software
 * interrupt, WAITI, MAC16, and the floating point rounding modes. Each check prints "ok N" or "FAIL N"; the expected
 * output (system_test.expected) is written from the Xtensa ISA's definitions of these instructions, not from a run.
 * Runs in the same flat RAM as the C programs (see start.S); this file has its own vectors and start-up code.
 */
        .section .vectors, "ax"
        .global _vectors
_vectors:
        .org 0x00
        s32e    a0, a5, -16
        s32e    a1, a5, -12
        s32e    a2, a5, -8
        s32e    a3, a5, -4
        rfwo
        .org 0x40
        l32e    a0, a5, -16
        l32e    a1, a5, -12
        l32e    a2, a5, -8
        l32e    a3, a5, -4
        rfwu
        .org 0x80
        s32e    a0, a9, -16
        l32e    a0, a1, -12
        s32e    a2, a9, -8
        s32e    a1, a9, -12
        s32e    a3, a9, -4
        s32e    a4, a0, -32
        s32e    a5, a0, -28
        s32e    a6, a0, -24
        s32e    a7, a0, -20
        rfwo
        .org 0xC0
        l32e    a1, a9, -12
        l32e    a0, a9, -16
        l32e    a7, a1, -12
        l32e    a2, a9, -8
        l32e    a4, a7, -32
        l32e    a3, a9, -4
        l32e    a5, a7, -28
        l32e    a6, a7, -24
        l32e    a7, a7, -20
        rfwu
        .org 0x100
        s32e    a0, a13, -16
        l32e    a0, a1, -12
        s32e    a1, a13, -12
        s32e    a2, a13, -8
        s32e    a3, a13, -4
        s32e    a4, a0, -48
        s32e    a5, a0, -44
        s32e    a6, a0, -40
        s32e    a7, a0, -36
        s32e    a8, a0, -32
        s32e    a9, a0, -28
        s32e    a10, a0, -24
        s32e    a11, a0, -20
        rfwo
        .org 0x140
        l32e    a1, a13, -12
        l32e    a0, a13, -16
        l32e    a11, a1, -12
        l32e    a2, a13, -8
        l32e    a4, a11, -48
        l32e    a8, a11, -32
        l32e    a3, a13, -4
        l32e    a5, a11, -44
        l32e    a6, a11, -40
        l32e    a7, a11, -36
        l32e    a9, a11, -28
        l32e    a10, a11, -24
        l32e    a11, a11, -20
        rfwu

        .org 0x1C0
_Level3InterruptVector:
        j       _level3

        .org 0x300
_KernelExceptionVector:
        break   1, 1

        .org 0x340
_UserExceptionVector:
        wsr     a0, excsave1
        j       _user_exception

        .org 0x3C0
_DoubleExceptionVector:
        break   1, 1

        .org 0x400
_ResetVector:
        j       _start
        .text

        .align  4
        .literal_position

/* User exception handler. Records EXCCAUSE in last_cause and the count of level 1 interrupts in timer_count.
   IntegerDivideByZero: skips the 3-byte instruction. Coprocessor0Disabled: enables the coprocessor and runs the
   instruction again. Level1Interrupt (CCOMPARE0): moves CCOMPARE0 far ahead, which clears the request. */
        .align  4
_user_exception:
        movi    a0, saved
        s32i    a2, a0, 0
        s32i    a3, a0, 4
        rsr     a2, exccause
        movi    a3, last_cause
        s32i    a2, a3, 0
        bnei    a2, 6, 1f
        rsr     a3, epc1
        addi    a3, a3, 3
        wsr     a3, epc1
        j       9f
1:      bnei    a2, 32, 2f
        movi    a3, 1
        wsr     a3, cpenable
        rsync
        j       9f
2:      bnei    a2, 4, 8f
        movi    a3, timer_count
        l32i    a2, a3, 0
        addi    a2, a2, 1
        s32i    a2, a3, 0
        rsr     a2, ccount
        movi    a3, 0x40000000
        add     a2, a2, a3
        wsr     a2, ccompare0
        j       9f
8:      break   1, 1
9:      l32i    a2, a0, 0
        l32i    a3, a0, 4
        rsr     a0, excsave1
        rfe

/* Level 3 interrupt (software interrupt 29): records PS as saved in EPS3 and clears the request. */
        .align  4
_level3:
        wsr     a2, excsave3
        movi    a2, level3_eps
        rsr     a0, eps3
        s32i    a0, a2, 0
        movi    a0, 1 << 29
        wsr     a0, intclear
        rsr     a2, excsave3
        rfi     3

/* print_check: a14 = check number, a15 = 1 if it passed. Prints "ok N\n" or "FAIL N\n" (N below 100).
   Called with CALL0; uses a12 and a13. */
        .align  4
print_check:
        movi    a12, 0x60000000
        beqz    a15, 1f
        movi    a13, 'o'
        s8i     a13, a12, 0
        movi    a13, 'k'
        s8i     a13, a12, 0
        j       2f
1:      movi    a13, 'F'
        s8i     a13, a12, 0
        movi    a13, 'A'
        s8i     a13, a12, 0
        movi    a13, 'I'
        s8i     a13, a12, 0
        movi    a13, 'L'
        s8i     a13, a12, 0
2:      movi    a13, ' '
        s8i     a13, a12, 0
        movi    a15, '0'                /* tens digit */
        movi    a13, 10
        bltu    a14, a13, 4f
3:      addi    a15, a15, 1
        addi    a14, a14, -10
        bgeu    a14, a13, 3b
        s8i     a15, a12, 0
4:      addi    a13, a14, '0'
        s8i     a13, a12, 0
        movi    a13, 10
        s8i     a13, a12, 0
        ret

/* Check that register \reg equals \value, as check number \number. */
        .macro  check number, reg, value
        movi    a14, \value
        sub     a14, \reg, a14
        movi    a15, 1
        movi    a13, 0
        movnez  a15, a13, a14
        movi    a14, \number
        call0   print_check
        .endm

/* nest12: calls itself with CALL12 a2 times, then returns the sum of the depths. Uses a3 to a11 across each call. */
        .align  4
nest12:
        entry   a1, 48
        mov     a3, a2
        movi    a4, 0x1111
        movi    a11, 0x2222
        beqz    a2, 1f
        addi    a14, a2, -1
        call12  nest12
        add     a2, a14, a3
        add     a4, a4, a11
        movi    a5, 0x3333
        beq     a4, a5, 2f
        movi    a2, 0xBAD
2:      retw
1:      movi    a2, 0
        retw

/* nest4: the same with CALL4. */
        .align  4
nest4:
        entry   a1, 32
        mov     a3, a2
        beqz    a2, 1f
        addi    a6, a2, -1
        call4   nest4
        add     a2, a6, a3
        retw
1:      movi    a2, 0
        retw

        .global _start
_start:
        movi    a0, _vectors
        wsr     a0, vecbase
        movi    a0, 0
        movi    a1, _stack_top
        movi    a2, 0x40020             /* PS: WOE, UM, INTLEVEL 0 */
        wsr     a2, ps
        movi    a2, 1
        wsr     a2, windowstart
        movi    a2, 0
        wsr     a2, windowbase
        wsr     a2, cpenable
        rsync
        call4   main
        break   1, 15

        .align  4
/* main calls with CALL12, so its frame holds the 32-byte save area for its a4 to a11 below the 16 bytes for its
   caller's a0 to a3. */
main:
        entry   a1, 64
        movi    a2, main_return         /* the checks call print_check with CALL0, which writes a0 */
        s32i    a0, a2, 0

        /* 1: QUOS by zero raises IntegerDivideByZero; the handler skips it and the destination keeps its value. */
        movi    a2, 77
        movi    a3, 5
        movi    a4, 0
        quos    a2, a3, a4
        check   1, a2, 77
        movi    a5, last_cause
        l32i    a5, a5, 0
        check   2, a5, 6

        /* 3: with CPENABLE 0 a floating point instruction raises Coprocessor0Disabled, and runs after the handler
           enables the coprocessor. */
        movi    a2, 0x3F800000          /* 1.0 */
        wfr     f1, a2
        movi    a5, last_cause
        l32i    a5, a5, 0
        check   3, a5, 32
        add.s   f2, f1, f1
        rfr     a2, f2
        check   4, a2, 0x40000000       /* 2.0 */

        /* 5: CALL12 windows 6 deep: 6+5+4+3+2+1 = 21, and the registers held across each call survive. */
        movi    a14, 6
        call12  nest12
        check   5, a14, 21
        /* 6: CALL4 windows 20 deep: 20+19+...+1 = 210 (needs overflow and underflow of 4-register frames). */
        movi    a6, 20
        call4   nest4
        check   6, a6, 210

        /* 7: LOOP runs its body a2 times; LOOPNEZ with 0 skips the body. */
        movi    a2, 5
        movi    a3, 0
        loop    a2, 1f
        addi    a3, a3, 3
1:      check   7, a3, 15
        movi    a2, 0
        movi    a3, 0
        loopnez a2, 2f
        addi    a3, a3, 1
2:      check   8, a3, 0

        /* 9: S32C1I stores when the word equals SCOMPARE1 and always returns the old word. */
        movi    a4, word
        movi    a2, 100
        s32i    a2, a4, 0
        movi    a2, 100
        wsr     a2, scompare1
        movi    a3, 200
        s32c1i  a3, a4, 0
        check   9, a3, 100
        l32i    a3, a4, 0
        check   10, a3, 200
        movi    a3, 300
        s32c1i  a3, a4, 0               /* SCOMPARE1 is 100, the word is 200: no store */
        check   11, a3, 200
        l32i    a3, a4, 0
        check   12, a3, 200

        /* 13: software interrupt 29 (level 3) is taken when enabled; the handler sees the PS it interrupted (WOE, CALLINC
           1 from the last CALL4, UM). */
        movi    a2, 1 << 29
        wsr     a2, intenable
        wsr     a2, intset
        rsync
        nop
        movi    a3, level3_eps
        l32i    a3, a3, 0
        movi    a4, 0xFFFFF0FF          /* without PS.OWB, which the last window exception left */
        and     a3, a3, a4
        check   13, a3, 0x50020
        rsr     a3, interrupt
        check   14, a3, 0

        /* 15: WAITI waits until the CCOMPARE0 timer interrupt (level 1) arrives. */
        rsr     a2, ccount
        addi    a2, a2, 100
        wsr     a2, ccompare0
        movi    a2, 1 << 6
        wsr     a2, intenable
        waiti   0
        movi    a3, timer_count
        l32i    a3, a3, 0
        check   15, a3, 1
        movi    a2, 0
        wsr     a2, intenable

        /* 16: MAC16: MUL.AA.HL then MULA.AA.LL and MULS.AA.HH into the 40-bit accumulator. */
        movi    a2, 0x00030002          /* high 3, low 2 */
        movi    a3, 0xFFFB0007          /* high -5, low 7 */
        mul.aa.hl a2, a3                /* 3 * 7 = 21 */
        mula.aa.ll a2, a3               /* + 2 * 7 = 35 */
        muls.aa.hh a2, a3               /* - (3 * -5) = 50 */
        rsr     a4, acclo
        check   16, a4, 50
        rsr     a4, acchi
        check   17, a4, 0
        movi    a2, 0x8000
        mul.aa.ll a2, a2                /* -32768 * -32768 = 0x40000000 */
        muls.aa.ll a2, a2
        muls.aa.ll a2, a2               /* 0x40000000 - 2 * 0x40000000 = -0x40000000 */
        rsr     a4, acclo
        check   18, a4, 0xC0000000
        rsr     a4, acchi
        check   19, a4, 0xFFFFFFFF

        /* 20: rounding modes: 1 + 3 * 2^-24 is halfway between the singles 1 + 2^-23 (0x3F800001) and 1 + 2^-22
           (0x3F800002). To nearest even and toward +infinity give 0x3F800002, toward zero gives 0x3F800001, and toward
           -infinity rounds the negated sum to 0xBF800002. */
        movi    a2, 0x3F800000
        wfr     f1, a2
        movi    a2, 0x34400000          /* 3 * 2^-24 */
        wfr     f2, a2
        add.s   f3, f1, f2
        rfr     a3, f3
        check   20, a3, 0x3F800002
        movi    a2, 1
        wur     a2, fcr
        add.s   f3, f1, f2
        rfr     a3, f3
        check   21, a3, 0x3F800001
        movi    a2, 2
        wur     a2, fcr
        add.s   f3, f1, f2
        rfr     a3, f3
        check   22, a3, 0x3F800002
        movi    a2, 3
        wur     a2, fcr
        neg.s   f4, f1
        neg.s   f5, f2
        add.s   f3, f4, f5               /* -(1 + 3 * 2^-24) toward -infinity */
        rfr     a3, f3
        check   23, a3, 0xBF800002
        movi    a2, 0
        wur     a2, fcr

        movi    a2, main_return
        l32i    a0, a2, 0
        retw

        .data
        .align  4
saved:          .word 0, 0
last_cause:     .word 0
timer_count:    .word 0
level3_eps:     .word 0
word:           .word 0
main_return:    .word 0
