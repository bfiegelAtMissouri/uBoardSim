/*
 * Start-up code and vectors for the Xtensa test programs. The program runs in one flat RAM from 0x40000000.
 * Output: each byte stored to 0x60000000 is one character of output. The program ends with BREAK 1, 15 (passed in a2:
 * the value main returned). An exception other than Alloca and the level 1 timer interrupt ends it with BREAK 1, 1,
 * with EXCCAUSE in a2 and EPC1 in a3.
 */
        .section .vectors, "ax"
        .global _vectors
_vectors:

        .org 0x00
_WindowOverflow4:
        s32e    a0, a5, -16
        s32e    a1, a5, -12
        s32e    a2, a5, -8
        s32e    a3, a5, -4
        rfwo

        .org 0x40
_WindowUnderflow4:
        l32e    a0, a5, -16
        l32e    a1, a5, -12
        l32e    a2, a5, -8
        l32e    a3, a5, -4
        rfwu

        .org 0x80
_WindowOverflow8:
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
_WindowUnderflow8:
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
_WindowOverflow12:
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
_WindowUnderflow12:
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

        .org 0x300
_KernelExceptionVector:
        j       _unexpected

        .org 0x340
_UserExceptionVector:
        wsr     a0, excsave1
        rsr     a0, exccause
        bnei    a0, 5, 1f
        j       _alloca
1:      bnei    a0, 4, 2f
        j       _level1_interrupt
2:      j       _unexpected

        .org 0x3C0
_DoubleExceptionVector:
        j       _unexpected

        .org 0x400
_ResetVector:
        j       _start

        .align  4
        .literal_position
_unexpected:
        rsr     a2, exccause
        rsr     a3, epc1
        break   1, 1

        /* Alloca exception: MOVSP found the caller's registers spilled to the stack. Reload them with the window
           underflow handler for the caller's call size, which returns (RFWU) to the MOVSP to run it again. On entry a0 is
           in EXCSAVE1. */
_alloca:
        rsr     a0, windowbase          /* this window's base, for PS.OWB */
        rotw    -1                      /* that value is now in a4; a0 to a3 are free */
        rsr     a2, ps
        extui   a3, a2, 8, 4
        xor     a3, a3, a4
        slli    a3, a3, 8
        xor     a2, a2, a3              /* PS.OWB = this window's base */
        wsr     a2, ps
        rsync
        rsr     a4, excsave1            /* the interrupted a0 (the return address and call size) */
        bbci    a4, 31, _WindowUnderflow4
        rotw    -1
        bbci    a8, 30, _WindowUnderflow8
        rotw    -1
        j       _WindowUnderflow12

        /* Level 1 interrupt (the CCOMPARE0 timer): counts in xt_interrupt_count and sets the next compare value
           2000 cycles later. It saves the registers it uses in xt_interrupt_save, not on the stack: in the windowed ABI
           the 16 bytes below the stack pointer can hold the caller's spilled registers. On entry a0 is in EXCSAVE1. */
_level1_interrupt:
        movi    a0, xt_interrupt_save
        s32i    a2, a0, 0
        s32i    a3, a0, 4
        movi    a2, xt_interrupt_count
        l32i    a3, a2, 0
        addi    a3, a3, 1
        s32i    a3, a2, 0
        rsr     a3, ccount
        movi    a2, 2000
        add     a3, a3, a2
        wsr     a3, ccompare0
        l32i    a2, a0, 0
        l32i    a3, a0, 4
        rsr     a0, excsave1
        rfe

        .global _start
_start:
        movi    a0, _vectors
        wsr     a0, vecbase
        movi    a0, 0
        movi    a1, _stack_top
        movi    a2, 0x40020             /* PS: WOE, UM, INTLEVEL 0, EXCM 0 */
        wsr     a2, ps
        rsync
        movi    a2, 1                   /* window start: only frame 0 */
        wsr     a2, windowstart
        movi    a2, 0
        wsr     a2, windowbase
        rsync
        movi    a2, 1                   /* enable the floating point coprocessor */
        wsr     a2, cpenable
        rsync
        call4   main
        mov     a2, a6
        break   1, 15

        .data
        .align  4
        .global xt_interrupt_count
xt_interrupt_count:
        .word   0
xt_interrupt_save:
        .word   0, 0
