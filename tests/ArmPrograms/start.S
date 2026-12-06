/* The vector table and reset handler of the Cortex-M0+ test programs: zero .bss, run main on the process stack (the
 * handlers use the main stack), then write main's result to the exit register at 0x40000004. Handlers the program
 * does not define loop forever. */
    .syntax unified
    .thumb

    .section .vectors, "a"
    .word _stack_top
    .word reset_handler
    .word default_handler        /* NMI */
    .word default_handler        /* HardFault */
    .word 0, 0, 0, 0, 0, 0, 0
    .word SVC_Handler
    .word 0, 0
    .word PendSV_Handler
    .word SysTick_Handler
    .rept 32
    .word default_handler
    .endr

    .text
    .thumb_func
    .global reset_handler
reset_handler:
    ldr r0, =_bss_start
    ldr r1, =_bss_end
    movs r2, #0
1:  cmp r0, r1
    bhs 2f
    str r2, [r0]
    adds r0, #4
    b 1b
2:
#ifdef __ARM_FP
    /* Full access to the floating-point unit (CPACR CP10 and CP11). */
    ldr r0, =0xE000ED88
    ldr r1, [r0]
    ldr r2, =0x00F00000
    orrs r1, r2
    str r1, [r0]
#endif
    ldr r0, =_process_stack_top
    msr psp, r0
    movs r0, #2
    msr control, r0
    isb
    bl main
    ldr r1, =0x40000004
    str r0, [r1]
3:  b 3b

    .thumb_func
    .weak SVC_Handler, PendSV_Handler, SysTick_Handler
SVC_Handler:
PendSV_Handler:
SysTick_Handler:
    .thumb_func
default_handler:
    b default_handler
