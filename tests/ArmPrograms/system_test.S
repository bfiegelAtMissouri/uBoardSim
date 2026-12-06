/* A test of the Cortex-M0+ core's flags, byte operations, and exception model, with its own vectors. Each LOG writes a
 * word to 0x40000008, which the test records; system_test.expected lists the words in order, in hexadecimal. */
    .syntax unified
    .thumb

    .macro LOG reg
    str \reg, [r7]
    .endm

    .section .vectors, "a"
    .word 0x20040000
    .word reset_handler
    .word default_handler        /* NMI */
    .word hard_fault_handler
    .word 0, 0, 0, 0, 0, 0, 0
    .word svc_handler
    .word 0, 0
    .word default_handler        /* PendSV */
    .word systick_handler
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

    /* Flags. */
    movs r0, #1
    lsls r1, r0, #31             /* 0x80000000 */
    adds r2, r1, r1              /* 0: Z, C, V */
    mrs r3, apsr
    LOG r3                       /* 70000000 */
    movs r4, #5
    subs r4, r4, #6              /* -1: N, borrow (C clear) */
    mrs r3, apsr
    LOG r3                       /* 80000000 */
    LOG r4                       /* ffffffff */
    movs r4, #6
    subs r4, r4, #6              /* 0: Z, C (no borrow) */
    mrs r3, apsr
    LOG r3                       /* 60000000 */
    movs r5, #3
    rsbs r5, r5, #0              /* -3 */
    LOG r5                       /* fffffffd */
    movs r5, #0xFF
    sxtb r6, r5
    LOG r6                       /* ffffffff */
    adds r6, r6, #1              /* 0 with carry */
    adcs r6, r6                  /* 0 + 0 + 1 */
    LOG r6                       /* 00000001 */
    ldr r0, =0x7FFFFFFF
    movs r1, #1
    cmn r0, r1                   /* overflow: N, V */
    mrs r3, apsr
    LOG r3                       /* 90000000 */

    /* Shifts by a register past 31, with the carry. */
    movs r0, #3
    movs r1, #32
    lsls r0, r1                  /* 0, C = bit 0 = 1 */
    mrs r3, apsr
    LOG r3                       /* 60000000 */
    ldr r0, =0x80000000
    movs r1, #33
    lsrs r0, r1                  /* 0, C = 0 */
    mrs r3, apsr
    LOG r3                       /* 40000000 */
    ldr r0, =0x80000000
    movs r1, #40
    asrs r0, r1                  /* -1, C = 1 */
    LOG r0                       /* ffffffff */
    ldr r0, =0x12345678
    movs r1, #8
    rors r0, r1
    LOG r0                       /* 78123456 */

    /* Byte operations and sign-extending loads. */
    ldr r0, =0x11223344
    rev r1, r0
    LOG r1                       /* 44332211 */
    rev16 r1, r0
    LOG r1                       /* 22114433 */
    ldr r0, =0x000080FF
    revsh r1, r0
    LOG r1                       /* ffffff80 */
    uxth r1, r0
    LOG r1                       /* 000080ff */
    ldr r2, =data
    movs r3, #1
    ldrsb r1, [r2, r3]           /* 0x80 */
    LOG r1                       /* ffffff80 */
    movs r3, #2
    ldrsh r1, [r2, r3]           /* 0x8001 */
    LOG r1                       /* ffff8001 */
    ldrh r1, [r2, #2]
    LOG r1                       /* 00008001 */

    /* NVIC: IRQ0 at priority 0x80 and IRQ1 at 0x40. IRQ0's handler pends IRQ1, which preempts it. */
    ldr r0, =0xE000E400
    ldr r1, =0x00004080
    str r1, [r0]
    ldr r0, =0xE000E100
    movs r1, #3
    str r1, [r0]                 /* ISER: IRQ0 and IRQ1 */
    ldr r0, =0xE000E200
    movs r1, #1
    str r1, [r0]                 /* ISPR: IRQ0 */
    movs r1, #0xAA
    LOG r1                       /* 000000aa, after the handlers */

    /* PRIMASK holds IRQ1 off until CPSIE. */
    cpsid i
    ldr r0, =0xE000E200
    movs r1, #2
    str r1, [r0]
    ldr r0, =0xE000ED04
    ldr r1, [r0]                 /* ICSR: ISRPENDING and VECTPENDING 17 */
    LOG r1                       /* 00411000 */
    movs r1, #0xBB
    LOG r1                       /* 000000bb, before IRQ1 */
    cpsie i
    movs r1, #0xCC
    LOG r1                       /* 000000cc, after IRQ1 */

    /* An undefined instruction faults; the HardFault handler logs the stacked PC and skips it. */
    ldr r0, =resume
    ldr r1, =resume_address
    str r0, [r1]
undefined_here:
    udf #7
    nop
    /* A BX to an even address faults; the handler resumes at the label below. */
    ldr r0, =resume
    ldr r1, =resume_address
    adr r2, after_bx
    adds r2, r2, #1
    str r2, [r1]
    ldr r0, =even_target
    bx r0
    .align 2
after_bx:
    movs r1, #0xDD
    LOG r1                       /* 000000dd */

    /* SVC: taken at once; the handler logs IPSR. */
    svc #3
    movs r1, #0xEE
    LOG r1                       /* 000000ee */

    /* SEV sets the event register, so the next WFE returns at once and clears it. */
    sev
    wfe
    movs r1, #0x11
    LOG r1                       /* 00000011 */

    /* SysTick on the processor clock: COUNTFLAG after the count reaches 0, cleared by the read. */
    ldr r0, =0xE000E010
    movs r1, #50
    str r1, [r0, #4]             /* RVR */
    str r1, [r0, #8]             /* CVR: cleared */
    movs r1, #5
    str r1, [r0]                 /* ENABLE, CLKSOURCE */
1:  ldr r1, [r0]
    lsrs r1, r1, #17
    bcc 1b
    ldr r1, [r0]
    lsrs r1, r1, #16
    LOG r1                       /* 00000000 */
    movs r1, #0
    str r1, [r0]

    ldr r1, =0x40000004
    movs r0, #0
    str r0, [r1]
2:  b 2b

    .thumb_func
irq0_handler:
    mrs r3, ipsr
    LOG r3                       /* 00000010 */
    ldr r0, =0xE000E200
    movs r1, #2
    str r1, [r0]                 /* ISPR: IRQ1 */
    movs r3, #0x01
    LOG r3                       /* 00000001, after IRQ1's handler */
    bx lr

    .thumb_func
irq1_handler:
    mrs r3, ipsr
    LOG r3                       /* 00000011 */
    mov r3, lr
    LOG r3                       /* fffffff1 (preempting) or fffffff9 */
    bx lr

    .thumb_func
svc_handler:
    mrs r3, ipsr
    LOG r3                       /* 0000000b */
    bx lr

    .thumb_func
systick_handler:
    bx lr

    .thumb_func
hard_fault_handler:
    mrs r3, ipsr
    LOG r3                       /* 00000003 */
    mov r0, sp
    ldr r1, [r0, #24]            /* the stacked PC */
    LOG r1
    ldr r2, =resume_address
    ldr r2, [r2]
    ldr r3, =resume
    cmp r2, r3
    bne 1f
    adds r1, r1, #2              /* past the 16-bit UDF */
    str r1, [r0, #24]
    bx lr
1:  movs r3, #1
    bics r2, r3
    str r2, [r0, #24]
    bx lr

    .thumb_func
default_handler:
    b default_handler

resume:
    .word 0
even_target:
    nop
    nop

    .align 2
data:
    .byte 0x7F, 0x80, 0x01, 0x80
    .ltorg

    .bss
    .align 2
resume_address:
    .word 0
