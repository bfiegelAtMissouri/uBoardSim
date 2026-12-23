/* ESP-IDF's register names, the preprocessor, and a program with a table and an interrupt.
 */
#include "soc/gpio_reg.h"
#include "soc/uart_reg.h"
#include "soc/interrupt_core0_reg.h"
#include "soc/timer_group_reg.h"
#include "soc/ledc_reg.h"
#include "soc/systimer_reg.h"
#include "soc/usb_serial_jtag_reg.h"
#include "soc/system_reg.h"
#include "soc/gpio_sig_map.h"
#include "soc/io_mux_reg.h"

#define LED     5               // the pin
#define MASK(n) (1 << (n))      /* one bit */
#define PAIR(a, b) a ## b
#if defined(LED) && LED > 4
#define DELAY 1000
#elif defined LED
#define DELAY 10
#else
#error "no LED"
#endif
#ifndef __ASSEMBLER__
#error "not assembly"
#endif

        .equ    COUNT, (end - table) / 4
        .set    LAST, COUNT - 1
total = 7
        .text
        .global main
main:   addi    sp, sp, -16
        sw      ra, 12(sp); sw s0, 8(sp)        # two on a line
        li      t0, GPIO_ENABLE_W1TS_REG
        li      t1, BIT(LED) | MASK(3)
        sw      t1, 0(t0)
        li      t0, UART_FIFO_REG(0)
        li      t0, UART_STATUS_REG(1)
        li      t0, INTERRUPT_CORE0_GPIO_INTERRUPT_PRO_MAP_REG
        li      t0, TIMG_T0CONFIG_REG(0)
        li      t1, UART_TXFIFO_CNT_M
        li      t0, LEDC_LSCH0_CONF0_REG
        li      t0, SYSTIMER_UNIT0_OP_REG
        li      t0, USB_SERIAL_JTAG_EP1_REG
        li      t0, SYSTEM_SYSCLK_CONF_REG
        li      t0, IO_MUX_GPIO5_REG
        li      t1, LEDC_LS_SIG_OUT0_IDX
        li      a0, DELAY
        li      a1, PAIR(tot, al)
        la      a2, table
        lw      a3, sum
        sw      a3, sum, t0
        li      a4, '#'
1:      addi    a0, a0, -1
        bnez    a0, 1b
        beqz    a0, 2f
        j       1b
2:      call    halve
        lw      ra, 12(sp)
        lw      s0, 8(sp)
        addi    sp, sp, 16
        ret

        .p2align 2
halve:  srai    a0, a0, 1
        ret

        .data
table:  .word   3, 14, 15, COUNT, halve
end:
sum:    .word   0
