/* A test of the Cortex-M33 core's exception model, with its own vectors: configurable faults and their escalation,
 * BASEPRI, FAULTMASK, priority grouping, an IT block interrupted, the floating-point context and stack alignment in
 * exception frames, the exclusive monitor, tail-chaining, and STIR. Each LOG writes a word to 0x40000008, which the test
 * records; system_test_m33.expected lists the words in order, in hexadecimal. */
    .syntax unified
    .thumb

    .macro LOG reg
    str \reg, [r7]
    .endm

    /* Where the fault handler resumes after the next fault. */
    .macro RESUME label
    ldr r8, =\label
    bic r8, r8, #1
    ldr r9, =resume_address
    str r8, [r9]
    .endm

    .macro MARK value
    movs r3, #\value
    LOG r3
    .endm

    .section .vectors, "a"
    .word 0x20040000
    .word reset_handler
    .word default_handler        /* NMI */
    .word fault_handler          /* HardFault */
    .word fault_handler          /* MemManage */
    .word fault_handler          /* BusFault */
    .word fault_handler          /* UsageFault */
    .word 0, 0, 0, 0
    .word svc_handler
    .word 0, 0
    .word pendsv_handler
    .word default_handler        /* SysTick */
    .word irq0_handler
    .word irq1_handler
    .rept 30
    .word default_handler
    .endr

    .text
    .global reset_handler
    .thumb_func
reset_handler:
    ldr r7, =0x40000008
    ldr r10, =0xE000E000         /* the System Control Space */

    ldr r0, [r10, #0xD00]        /* CPUID */
    LOG r0                       /* 411fd210 */

    /* UsageFault, BusFault, and MemManage enabled. */
    ldr r0, =0x70000
    str r0, [r10, #0xD24]

    /* Division by zero gives 0 until CCR.DIV_0_TRP, then faults (DIVBYZERO). */
    movs r0, #7
    movs r1, #0
    sdiv r2, r0, r1
    LOG r2                       /* 00000000 */
    ldr r4, [r10, #0xD14]
    orr r4, r4, #0x10
    str r4, [r10, #0xD14]
    RESUME 1f
    sdiv r2, r0, r1              /* 00000006 02000000 */
1:  MARK 0xD0                    /* 000000d0 */

    /* An unaligned LDR works until CCR.UNALIGN_TRP; LDRD needs word alignment always (UNALIGNED). */
    ldr r5, =data
    ldr r0, [r5, #1]
    LOG r0                       /* 11800180 */
    RESUME 1f
    add r6, r5, #1
    ldrd r0, r1, [r6]            /* 00000006 01000000 */
1:  orr r4, r4, #0x08
    str r4, [r10, #0xD14]
    RESUME 1f
    ldrh r0, [r5, #1]            /* 00000006 01000000 */
1:  bic r4, r4, #0x08
    str r4, [r10, #0xD14]
    MARK 0xD1                    /* 000000d1 */

    /* An undefined instruction (UNDEFINSTR) and a BX to an even address (INVSTATE). */
    RESUME 1f
    udf #7                       /* 00000006 00010000 */
1:  RESUME 1f
    ldr r0, =even_target
    bx r0                        /* 00000006 00020000 */
1:  MARK 0xD2                    /* 000000d2 */

    /* With CPACR 0, a floating-point instruction faults (NOCP), as does a coprocessor the chip lacks. */
    RESUME 1f
    vadd.f32 s0, s1, s2          /* 00000006 00080000 */
1:  RESUME 1f
    mcr p0, #0, r0, c0, c0, #0   /* 00000006 00080000 */
1:  ldr r0, =0x00F00000
    str r0, [r10, #0xD88]        /* CPACR: CP10 and CP11 full access */
    dsb
    isb
    MARK 0xD3                    /* 000000d3 */

    /* With UsageFault disabled, a division by zero escalates to HardFault (FORCED). */
    ldr r0, =0x30000
    str r0, [r10, #0xD24]
    movs r0, #7
    movs r1, #0
    RESUME 1f
    sdiv r2, r0, r1              /* 00000003 02000000 40000000 */
1:  ldr r0, =0x70000
    str r0, [r10, #0xD24]
    MARK 0xD4                    /* 000000d4 */

    /* BASEPRI: IRQ0 at priority 0x40 and IRQ1 at 0x80. BASEPRI 0x80 holds IRQ1 off but not IRQ0. BASEPRI_MAX only
     * raises the masking. */
    ldr r0, =0x00008040
    str r0, [r10, #0x400]        /* IPR0 */
    movs r0, #3
    str r0, [r10, #0x100]        /* ISER */
    movs r0, #0x80
    msr basepri, r0
    movs r0, #2
    str r0, [r10, #0x200]        /* ISPR: IRQ1 */
    isb
    MARK 0xB1                    /* 000000b1 */
    movs r0, #1
    str r0, [r10, #0x200]        /* ISPR: IRQ0: 00000010 */
    isb
    movs r0, #0xC0
    msr basepri_max, r0
    mrs r0, basepri
    LOG r0                       /* 00000080 */
    movs r0, #0x40
    msr basepri_max, r0
    mrs r0, basepri
    LOG r0                       /* 00000040 */
    movs r0, #0
    msr basepri, r0              /* IRQ1: 00000011 */
    isb
    MARK 0xB2                    /* 000000b2 */

    /* FAULTMASK holds every interrupt off until CPSIE F. */
    cpsid f
    mrs r0, faultmask
    LOG r0                       /* 00000001 */
    movs r0, #1
    str r0, [r10, #0x200]
    isb
    MARK 0xF1                    /* 000000f1 */
    cpsie f                      /* IRQ0: 00000010 */
    isb
    MARK 0xF2                    /* 000000f2 */

    /* Priority grouping: IRQ0 at 0x40 and IRQ1 at 0x50, and IRQ1's handler pends IRQ0. With PRIGROUP 0 the group
     * priorities differ and IRQ0 preempts; with PRIGROUP 5 (group priority in bits 7:6) they are equal and IRQ0 waits
     * for IRQ1 to return. */
    ldr r0, =0x00005040
    str r0, [r10, #0x400]
    ldr r1, =pend_irq0
    movs r0, #1
    str r0, [r1]
    movs r0, #2
    str r0, [r10, #0x200]        /* 00000011 00000010 00000021 */
    isb
    MARK 0xC1                    /* 000000c1 */
    ldr r0, =0x05FA0500
    str r0, [r10, #0xD0C]        /* AIRCR: PRIGROUP 5 */
    ldr r0, [r10, #0xD0C]
    LOG r0                       /* fa050500 */
    movs r0, #2
    str r0, [r10, #0x200]        /* 00000011 00000021 00000010 */
    isb
    MARK 0xC2                    /* 000000c2 */
    ldr r0, =0x05FA0000
    str r0, [r10, #0xD0C]
    ldr r1, =pend_irq0
    movs r0, #0
    str r0, [r1]

    /* An interrupt inside an IT block: the IT state is stacked and restored, so the rest of the block keeps its
     * conditions. IRQ0's handler logs the IT bits of the stacked xPSR. */
    ldr r1, =log_it
    movs r0, #1
    str r0, [r1]
    add r5, r10, #0x200
    movs r6, #1
    movs r4, #0
    cmp r4, r4
    itte eq
    streq r6, [r5]               /* 00000010 00000c00 */
    addeq r4, #1
    addne r4, #16
    LOG r4                       /* 00000001 */
    movs r0, #0
    str r0, [r1]

    /* The floating-point context: once an FP instruction runs, CONTROL.FPCA (and in the Secure state SFPA) is set and an exception stacks S0 to S15
     * and FPSCR too (EXC_RETURN 0xFFFFFFE9, a 0x68-byte frame); the handler's changes to S0 and FPSCR are undone on
     * return. The SVC handler logs IPSR, EXC_RETURN, the frame size, and the stacked xPSR's realignment bit. */
    mrs r0, control
    LOG r0                       /* 00000000 */
    vmov.f32 s0, #1.0
    ldr r0, =0x00C00000
    vmsr fpscr, r0
    mrs r0, control
    LOG r0                       /* 0000000c */
    mov r11, sp
    svc #1                       /* 0000000b ffffffe9 00000068 00000000 */
    vmov r0, s0
    LOG r0                       /* 3f800000 */
    vmrs r0, fpscr
    LOG r0                       /* 00c00000 */
    movs r0, #0
    msr control, r0              /* FPCA clear: a basic 0x20-byte frame */
    mov r11, sp
    svc #2                       /* 0000000b fffffff9 00000020 00000000 */
    /* A stack pointer that is not 8-byte aligned gets 4 bytes of padding, marked in the stacked xPSR. */
    sub sp, sp, #4
    mov r11, sp
    svc #2                       /* 0000000b fffffff9 00000024 00000200 */
    add sp, sp, #4
    movs r0, #0
    msr control, r0

    /* The exclusive monitor: STREX succeeds after LDREX, fails after CLREX, and fails after an exception. */
    ldr r5, =exclusive
    movs r2, #5
    ldrex r0, [r5]
    strex r1, r2, [r5]
    LOG r1                       /* 00000000 */
    ldrex r0, [r5]
    clrex
    strex r1, r2, [r5]
    LOG r1                       /* 00000001 */
    ldrex r0, [r5]
    mov r11, sp
    svc #2                       /* 0000000b fffffff9 00000020 00000000 */
    strex r1, r2, [r5]
    LOG r1                       /* 00000001 */
    ldr r0, [r5]
    LOG r0                       /* 00000005 */

    /* Tail-chaining: SVC 4 pends PendSV, which runs when the SVC handler returns, before thread mode resumes. */
    mov r11, sp
    svc #4                       /* 0000000b fffffff9 00000020 00000000 00000044 0000000e fffffff9 */
    MARK 0x45                    /* 00000045 */

    /* STIR pends an interrupt by number. */
    movs r0, #1
    str r0, [r10, #0xF00]        /* 00000011 */
    isb
    MARK 0x46                    /* 00000046 */

    ldr r1, =0x40000004
    movs r0, #0
    str r0, [r1]
2:  b 2b

    .thumb_func
irq0_handler:
    mrs r3, ipsr
    LOG r3                       /* 00000010 */
    ldr r0, =log_it
    ldr r0, [r0]
    cbz r0, 1f
    ldr r0, [sp, #28]            /* the stacked xPSR */
    ldr r1, =0x0600FC00
    ands r0, r1
    LOG r0
1:  bx lr

    .thumb_func
irq1_handler:
    mrs r3, ipsr
    LOG r3                       /* 00000011 */
    ldr r0, =pend_irq0
    ldr r0, [r0]
    cbz r0, 1f
    movs r0, #1
    ldr r1, =0xE000E200
    str r0, [r1]
    isb
    MARK 0x21                    /* 00000021 */
1:  bx lr

    .thumb_func
svc_handler:
    mrs r3, ipsr
    LOG r3                       /* 0000000b */
    mov r3, lr
    LOG r3
    /* The frame size: the thread's stack pointer, which it copies to R11 before each SVC, less SP (thread mode runs
     * on MSP, so the frame is on this stack), and the stacked xPSR's realignment bit. */
    mov r2, sp
    sub r2, r11, r2
    LOG r2
    ldr r0, [sp, #28]            /* the stacked xPSR */
    and r1, r0, #0x200
    LOG r1
    /* Changes the thread's FP state, which the return undoes when it was stacked. */
    vmov.f32 s0, #2.0
    movs r0, #0
    vmsr fpscr, r0
    ldr r0, [sp, #24]            /* the stacked PC, after the SVC */
    ldrb r0, [r0, #-2]           /* the SVC's immediate */
    cmp r0, #4
    bne 2f
    ldr r1, =0xE000ED04
    mov r0, #0x10000000
    str r0, [r1]                 /* ICSR: PENDSVSET */
    MARK 0x44
2:  bx lr

    .thumb_func
pendsv_handler:
    mrs r3, ipsr
    LOG r3                       /* 0000000e */
    mov r3, lr
    LOG r3                       /* fffffff9 */
    bx lr

    /* Logs IPSR and CFSR (and HFSR in HardFault), clears them, and resumes at resume_address in Thumb state outside any
     * IT block. */
    .thumb_func
fault_handler:
    mrs r3, ipsr
    LOG r3
    ldr r0, =0xE000ED28
    ldr r1, [r0]
    LOG r1
    str r1, [r0]
    cmp r3, #3
    bne 1f
    ldr r1, [r0, #4]
    LOG r1
    str r1, [r0, #4]
1:  tst lr, #4
    ite eq
    mrseq r0, msp
    mrsne r0, psp
    ldr r1, =resume_address
    ldr r1, [r1]
    str r1, [r0, #24]
    ldr r1, [r0, #28]
    ldr r2, =0x0600FC00
    bics r1, r2
    orr r1, r1, #0x01000000
    str r1, [r0, #28]
    bx lr

    .thumb_func
default_handler:
    b default_handler

even_target:
    nop
    nop

    .align 2
data:
    .byte 0x7F, 0x80, 0x01, 0x80, 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88
    .ltorg

    .bss
    .align 2
resume_address:
    .word 0
pend_irq0:
    .word 0
log_it:
    .word 0
exclusive:
    .word 0
