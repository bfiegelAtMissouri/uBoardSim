// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// GAPS.md RP-1, RP-3, RP-4, RP-6, RP-8, RP-9, and RP-13, a second pass after rp_audit, measured with nothing wired.
// Drag rp_audit2.uf2 onto the RPI-RP2 drive, open the board's serial port, and copy what it prints. On its first start
// it records the reset registers, sets SYSCFG.PROC_IN_SYNC_BYPASS bit 28 (GPIO 28 is left unused), marks watchdog
// scratch 0 and 1, and restarts itself through SYSRESETREQ; after that start it measures and prints the results every
// 2 seconds. It drives GPIO 6 and runs I2C0 on GPIO 8 and 9 with the pads' pull-ups only (no device answers).

#include <stdio.h>
#include "pico/stdlib.h"
#include "hardware/clocks.h"
#include "hardware/i2c.h"
#include "hardware/sync.h"
#include "hardware/structs/rosc.h"
#include "hardware/structs/scb.h"
#include "hardware/structs/sio.h"
#include "hardware/structs/syscfg.h"
#include "hardware/structs/systick.h"
#include "hardware/structs/vreg_and_chip_reset.h"
#include "hardware/structs/watchdog.h"
#include "hardware/structs/xip_ctrl.h"

#define MARK 0x52455354u
#define REG(address) (*(volatile uint32_t *)(address))
#define PIN 6

static uint32_t first_chip_reset, first_reason, after_chip_reset, after_reason, after_bypass, after_scratch1;
static uint32_t chip_id, gitref;
static uint32_t rosc_regs[5], rosc_khz;
static uint32_t div_csr[10], div_quotient[10];
static uint32_t gpio_in_sync[6], gpio_in_bypass[6];
static uint32_t xip_hit, xip_acc, xip_stat;
static int i2c_result[2];
static uint32_t i2c_cycles[2], i2c_hcnt[2], i2c_lcnt[2], i2c_spklen[2];

static void systick_start(void)
{
    systick_hw->csr = 0;
    systick_hw->rvr = 0x00FFFFFF;
    systick_hw->cvr = 0;
    systick_hw->csr = 5;
}

static uint32_t systick_elapsed(uint32_t start)
{
    return (start - systick_hw->cvr) & 0x00FFFFFF;
}

// 1000000 / 7 on the SIO divider, then CSR and QUOTIENT read after n NOPs.
#define DIV_AFTER(n)                                                                                                   \
    static void __no_inline_not_in_flash_func(div_after_##n)(void)                                                     \
    {                                                                                                                  \
        uint32_t csr, quotient;                                                                                        \
        __asm volatile(                                                                                                \
            "str %[dividend], [%[sio], #0x60]\n"                                                                       \
            "str %[divisor], [%[sio], #0x64]\n"                                                                        \
            ".rept " #n "\n nop\n .endr\n"                                                                             \
            "ldr %[csr], [%[sio], #0x78]\n"                                                                            \
            "ldr %[quotient], [%[sio], #0x70]\n"                                                                       \
            : [csr] "=&l"(csr), [quotient] "=&l"(quotient)                                                             \
            : [sio] "l"(sio_hw), [dividend] "l"(1000000u), [divisor] "l"(7u)                                           \
            : "memory");                                                                                               \
        div_csr[n] = csr;                                                                                              \
        div_quotient[n] = quotient;                                                                                    \
    }
DIV_AFTER(0) DIV_AFTER(1) DIV_AFTER(2) DIV_AFTER(3) DIV_AFTER(4)
DIV_AFTER(5) DIV_AFTER(6) DIV_AFTER(7) DIV_AFTER(8) DIV_AFTER(9)

// GPIO 6 driven high through SIO, then GPIO_IN read after n NOPs.
#define IN_AFTER(n)                                                                                                    \
    static uint32_t __no_inline_not_in_flash_func(in_after_##n)(void)                                                  \
    {                                                                                                                  \
        uint32_t value;                                                                                                \
        __asm volatile(                                                                                                \
            "str %[pin], [%[sio], #0x14]\n"                                                                            \
            ".rept " #n "\n nop\n .endr\n"                                                                             \
            "ldr %[value], [%[sio], #0x04]\n"                                                                          \
            : [value] "=&l"(value)                                                                                     \
            : [sio] "l"(sio_hw), [pin] "l"(1u << PIN)                                                                  \
            : "memory");                                                                                               \
        return (value >> PIN) & 1;                                                                                     \
    }
IN_AFTER(0) IN_AFTER(1) IN_AFTER(2) IN_AFTER(3) IN_AFTER(4) IN_AFTER(5)

static uint32_t (*const in_after[6])(void) = {in_after_0, in_after_1, in_after_2, in_after_3, in_after_4, in_after_5};

static void measure_divider(void)
{
    uint32_t irq = save_and_disable_interrupts();
    div_after_0(); div_after_1(); div_after_2(); div_after_3(); div_after_4();
    div_after_5(); div_after_6(); div_after_7(); div_after_8(); div_after_9();
    restore_interrupts(irq);
}

static void measure_gpio_in(void)
{
    gpio_init(PIN);
    gpio_set_dir(PIN, GPIO_OUT);
    for (int bypass = 0; 2 > bypass; ++bypass)
    {
        if (bypass)
        {
            hw_set_bits(&syscfg_hw->proc_in_sync_bypass, 1u << PIN);
        }
        for (int n = 0; 6 > n; ++n)
        {
            gpio_put(PIN, 0);
            busy_wait_us(2);
            uint32_t irq = save_and_disable_interrupts();
            uint32_t value = in_after[n]();
            restore_interrupts(irq);
            (bypass ? gpio_in_bypass : gpio_in_sync)[n] = value;
        }
    }
    hw_clear_bits(&syscfg_hw->proc_in_sync_bypass, 1u << PIN);
    gpio_put(PIN, 0);
}

static const uint8_t flash_table[4096] = {1, 2, 3};

static void measure_xip(void)
{
    xip_ctrl_hw->ctr_hit = 0;
    xip_ctrl_hw->ctr_acc = 0;
    volatile const uint8_t *table = flash_table;
    uint32_t sum = 0;
    for (int pass = 0; 2 > pass; ++pass)
    {
        for (int i = 0; sizeof flash_table > i; i += 8)
        {
            sum += table[i];
        }
    }
    xip_hit = xip_ctrl_hw->ctr_hit;
    xip_acc = xip_ctrl_hw->ctr_acc;
    xip_stat = xip_ctrl_hw->stat + 0 * sum;
}

static void measure_i2c(int index, uint baud)
{
    i2c_init(i2c0, baud);
    gpio_set_function(8, GPIO_FUNC_I2C);
    gpio_set_function(9, GPIO_FUNC_I2C);
    gpio_pull_up(8);
    gpio_pull_up(9);
    sleep_ms(1);
    i2c_hcnt[index] = i2c0->hw->fs_scl_hcnt;
    i2c_lcnt[index] = i2c0->hw->fs_scl_lcnt;
    i2c_spklen[index] = i2c0->hw->fs_spklen;
    uint8_t byte = 0;
    uint32_t irq = save_and_disable_interrupts();
    systick_start();
    uint32_t start = systick_hw->cvr;
    i2c_result[index] = i2c_write_timeout_us(i2c0, 0x7F, &byte, 1, false, 5000);
    i2c_cycles[index] = systick_elapsed(start);
    restore_interrupts(irq);
    i2c_deinit(i2c0);
}

int main(void)
{
    uint32_t chip_reset = vreg_and_chip_reset_hw->chip_reset;
    uint32_t reason = watchdog_hw->reason;
    uint32_t bypass = syscfg_hw->proc_in_sync_bypass;
    if (MARK != watchdog_hw->scratch[0])
    {
        watchdog_hw->scratch[0] = MARK;
        watchdog_hw->scratch[1] = 0x12345678;
        watchdog_hw->scratch[2] = chip_reset;
        watchdog_hw->scratch[3] = reason;
        syscfg_hw->proc_in_sync_bypass = 1u << 28;
        scb_hw->aircr = 0x05FA0004;
        for (;;)
        {
        }
    }
    after_chip_reset = chip_reset;
    after_reason = reason;
    after_bypass = bypass;
    after_scratch1 = watchdog_hw->scratch[1];
    first_chip_reset = watchdog_hw->scratch[2];
    first_reason = watchdog_hw->scratch[3];
    watchdog_hw->scratch[0] = 0;
    syscfg_hw->proc_in_sync_bypass = 0;
    stdio_init_all();
    sleep_ms(500);
    chip_id = REG(0x40000000);
    gitref = REG(0x40000040);
    rosc_regs[0] = rosc_hw->ctrl;
    rosc_regs[1] = rosc_hw->freqa;
    rosc_regs[2] = rosc_hw->freqb;
    rosc_regs[3] = rosc_hw->div;
    rosc_regs[4] = rosc_hw->phase;
    rosc_khz = frequency_count_khz(CLOCKS_FC0_SRC_VALUE_ROSC_CLKSRC);
    measure_divider();
    measure_gpio_in();
    measure_xip();
    measure_i2c(0, 100000);
    measure_i2c(1, 400000);
    for (;;)
    {
        printf("RP2040 audit 2, clk_sys %lu Hz\n", (unsigned long)clock_get_hz(clk_sys));
        printf("RP-3 first start: CHIP_RESET 0x%08lx REASON 0x%lx; after SYSRESETREQ: CHIP_RESET 0x%08lx REASON 0x%lx "
            "PROC_IN_SYNC_BYPASS 0x%08lx scratch1 0x%08lx\n", (unsigned long)first_chip_reset, (unsigned long)first_reason,
            (unsigned long)after_chip_reset, (unsigned long)after_reason, (unsigned long)after_bypass,
            (unsigned long)after_scratch1);
        sleep_ms(20);
        printf("RP-6 CHIP_ID 0x%08lx GITREF_RP2040 0x%08lx\n", (unsigned long)chip_id, (unsigned long)gitref);
        printf("RP-4 ROSC CTRL 0x%08lx FREQA 0x%08lx FREQB 0x%08lx DIV 0x%08lx PHASE 0x%08lx, ROSC_CLKSRC %lu kHz\n",
            (unsigned long)rosc_regs[0], (unsigned long)rosc_regs[1], (unsigned long)rosc_regs[2],
            (unsigned long)rosc_regs[3], (unsigned long)rosc_regs[4], (unsigned long)rosc_khz);
        sleep_ms(20);
        printf("RP-8 divider 1000000/7, CSR and QUOTIENT read after n NOPs:");
        for (int n = 0; 10 > n; ++n)
        {
            printf(" %d:%lx/%lx", n, (unsigned long)div_csr[n], (unsigned long)div_quotient[n]);
        }
        printf("\n");
        sleep_ms(20);
        printf("RP-9 GPIO_IN bit 6 read after n NOPs following GPIO_OUT_SET: synchronized");
        for (int n = 0; 6 > n; ++n)
        {
            printf(" %lu", (unsigned long)gpio_in_sync[n]);
        }
        printf(", bypassed");
        for (int n = 0; 6 > n; ++n)
        {
            printf(" %lu", (unsigned long)gpio_in_bypass[n]);
        }
        printf("\n");
        sleep_ms(20);
        printf("RP-1 XIP after 2 passes over 512 bytes 8 apart: CTR_HIT %lu CTR_ACC %lu STAT 0x%lx\n",
            (unsigned long)xip_hit, (unsigned long)xip_acc, (unsigned long)xip_stat);
        printf("RP-13 I2C0 write to 0x7F (no device): 100 kHz result %d, %lu cycles (HCNT %lu LCNT %lu SPKLEN %lu); "
            "400 kHz result %d, %lu cycles (HCNT %lu LCNT %lu SPKLEN %lu)\n", i2c_result[0], (unsigned long)i2c_cycles[0],
            (unsigned long)i2c_hcnt[0], (unsigned long)i2c_lcnt[0], (unsigned long)i2c_spklen[0], i2c_result[1],
            (unsigned long)i2c_cycles[1], (unsigned long)i2c_hcnt[1], (unsigned long)i2c_lcnt[1],
            (unsigned long)i2c_spklen[1]);
        printf("done\n\n");
        sleep_ms(2000);
    }
}
