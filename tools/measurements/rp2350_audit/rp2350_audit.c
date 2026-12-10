// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// GAPS.md RP2350-5, RP2350-7, RP2350-8, RP2350-11, RP2350-14, and RP2350-19, measured with nothing wired. Drag
// rp2350_audit.uf2 onto the RP2350 drive (hold BOOTSEL while plugging the board in), open the board's serial port at any
// baud rate, and copy what it prints. On its first start it records the reset registers, marks watchdog scratch 0 to
// 3, and restarts itself through SYSRESETREQ; after that start it measures and prints the results every 2 seconds. It
// locks TIMER1 (until the next reset), and erases and rewrites the last 4 KB sector of the first 2 MB of flash.

#include <stdio.h>
#include <string.h>
#include "pico/stdlib.h"
#include "hardware/clocks.h"
#include "hardware/flash.h"
#include "hardware/resets.h"
#include "hardware/sync.h"
#include "hardware/watchdog.h"
#include "hardware/structs/powman.h"
#include "hardware/structs/scb.h"
#include "hardware/structs/systick.h"
#include "hardware/structs/timer.h"
#include "hardware/structs/watchdog.h"
#include "hardware/regs/trng.h"

#define MARK 0x52455354u
#define REG(address) (*(volatile uint32_t *)(address))

static uint32_t first_chip_reset, first_reason, after_chip_reset, after_reason, after_scratch[4];
static uint32_t cpuid, fpccr, mvfr[3], loop_systick, loop_cyccnt;
static uint32_t rosc_khz, ref_khz, sys_khz;
static uint32_t trng_version, trng_cycles[2], trng_busy_seen;
static uint8_t jedec[4];
static uint32_t flash_erase_us, flash_program_us;
static uint32_t lock_before, timer1_alarm0, timer1_armed, timer1_inte, timer1_rawh, timer1_rawl, timer1_rawl_unlocked;
static uint32_t systick_calib, systick_ref_per_ms;

static void systick_start(uint32_t clksource)
{
    systick_hw->csr = 0;
    systick_hw->rvr = 0x00FFFFFF;
    systick_hw->cvr = 0;
    systick_hw->csr = (clksource << 2) | 1;
}

static uint32_t systick_elapsed(uint32_t start, uint32_t end)
{
    return (start - end) & 0x00FFFFFF;
}

// 10,000 iterations of LDR, ADDS, SUBS, and a taken BNE, run from SRAM.
static void __no_inline_not_in_flash_func(timed_loop)(void)
{
    uint32_t word = 0;
    uint32_t irq = save_and_disable_interrupts();
    REG(0xE000EDFC) |= 1u << 24;            // DEMCR.TRCENA
    REG(0xE0001004) = 0;                    // DWT_CYCCNT
    REG(0xE0001000) |= 1;                   // DWT_CTRL.CYCCNTENA
    systick_start(1);
    uint32_t start = systick_hw->cvr;
    uint32_t cyc_start = REG(0xE0001004);
    uint32_t count = 10000, scratch;
    __asm volatile(
        "1: ldr %[scratch], [%[address]]\n"
        "   adds %[scratch], %[scratch], #1\n"
        "   subs %[count], %[count], #1\n"
        "   bne 1b\n"
        : [count] "+l"(count), [scratch] "=&l"(scratch)
        : [address] "l"(&word)
        : "cc", "memory");
    uint32_t cyc_end = REG(0xE0001004);
    loop_systick = systick_elapsed(start, systick_hw->cvr);
    loop_cyccnt = cyc_end - cyc_start;
    restore_interrupts(irq);
}

static void measure_core(void)
{
    cpuid = REG(0xE000ED00);
    fpccr = REG(0xE000EF34);
    for (int i = 0; 3 > i; ++i)
    {
        mvfr[i] = REG(0xE000EF40 + 4 * i);
    }
    timed_loop();
    systick_calib = systick_hw->calib;
    uint32_t irq = save_and_disable_interrupts();
    systick_start(0);
    uint32_t start = systick_hw->cvr;
    uint32_t t0 = time_us_32();
    while (1000 > time_us_32() - t0)
    {
    }
    systick_ref_per_ms = systick_elapsed(start, systick_hw->cvr);
    restore_interrupts(irq);
}

static void measure_clocks(void)
{
    rosc_khz = frequency_count_khz(CLOCKS_FC0_SRC_VALUE_ROSC_CLKSRC);
    ref_khz = frequency_count_khz(CLOCKS_FC0_SRC_VALUE_CLK_REF);
    sys_khz = frequency_count_khz(CLOCKS_FC0_SRC_VALUE_CLK_SYS);
}

static void measure_trng(void)
{
    reset_unreset_block_num_wait_blocking(RESET_TRNG);
    trng_version = REG(TRNG_BASE + TRNG_RNG_VERSION_OFFSET);
    for (int run = 0; 2 > run; ++run)
    {
        REG(TRNG_BASE + TRNG_RND_SOURCE_ENABLE_OFFSET) = 0;
        REG(TRNG_BASE + TRNG_RNG_ICR_OFFSET) = 0xFFFFFFFF;
        uint32_t irq = save_and_disable_interrupts();
        systick_start(1);
        uint32_t start = systick_hw->cvr;
        REG(TRNG_BASE + TRNG_RND_SOURCE_ENABLE_OFFSET) = 1;
        uint32_t polls = 0;
        while (0 == (REG(TRNG_BASE + TRNG_TRNG_VALID_OFFSET) & 1) && 1000000 > ++polls)
        {
            if (REG(TRNG_BASE + TRNG_TRNG_BUSY_OFFSET) & 1)
            {
                trng_busy_seen = 1;
            }
        }
        trng_cycles[run] = systick_elapsed(start, systick_hw->cvr);
        restore_interrupts(irq);
        for (int i = 0; 6 > i; ++i)
        {
            (void)REG(TRNG_BASE + TRNG_EHR_DATA0_OFFSET + 4 * i);
        }
    }
    REG(TRNG_BASE + TRNG_RND_SOURCE_ENABLE_OFFSET) = 0;
}

static void measure_flash(void)
{
    static uint8_t page[FLASH_PAGE_SIZE];
    uint8_t command[4] = {0x9F, 0, 0, 0};
    flash_do_cmd(command, jedec, sizeof command);
    memset(page, 0xA5, sizeof page);
    uint32_t offset = 2 * 1024 * 1024 - FLASH_SECTOR_SIZE;
    uint32_t irq = save_and_disable_interrupts();
    uint64_t t0 = time_us_64();
    flash_range_erase(offset, FLASH_SECTOR_SIZE);
    uint64_t t1 = time_us_64();
    flash_range_program(offset, page, sizeof page);
    uint64_t t2 = time_us_64();
    restore_interrupts(irq);
    flash_erase_us = (uint32_t)(t1 - t0);
    flash_program_us = (uint32_t)(t2 - t1);
}

static void measure_timer_lock(void)
{
    reset_unreset_block_num_wait_blocking(RESET_TIMER1);
    timer_hw_t *timer = timer1_hw;
    timer->source = 0;
    lock_before = timer->locked;
    timer1_rawl_unlocked = timer->timerawl;
    timer->locked = 1;
    timer->alarm[0] = 0x11111111;
    timer->inte = 0x1;
    timer->timelw = 0x22222222;
    timer->timehw = 0x33333333;
    timer1_alarm0 = timer->alarm[0];
    timer1_armed = timer->armed;
    timer1_inte = timer->inte;
    timer1_rawh = timer->timerawh;
    timer1_rawl = timer->timerawl;
}

int main(void)
{
    uint32_t chip_reset = powman_hw->chip_reset;
    uint32_t reason = watchdog_hw->reason;
    if (MARK != watchdog_hw->scratch[0])
    {
        watchdog_hw->scratch[0] = MARK;
        watchdog_hw->scratch[1] = 0x12345678;
        watchdog_hw->scratch[2] = chip_reset;
        watchdog_hw->scratch[3] = reason;
        scb_hw->aircr = 0x05FA0004;         // SYSRESETREQ
        for (;;)
        {
        }
    }
    after_chip_reset = chip_reset;
    after_reason = reason;
    for (int i = 0; 4 > i; ++i)
    {
        after_scratch[i] = watchdog_hw->scratch[i];
    }
    first_chip_reset = after_scratch[2];
    first_reason = after_scratch[3];
    watchdog_hw->scratch[0] = 0;
    stdio_init_all();
    sleep_ms(500);
    measure_core();
    measure_clocks();
    measure_trng();
    measure_flash();
    measure_timer_lock();
    for (;;)
    {
        printf("RP2350 audit measurements, clk_sys %lu Hz\n", (unsigned long)clock_get_hz(clk_sys));
        printf("RP2350-5 CPUID 0x%08lx FPCCR 0x%08lx MVFR0 0x%08lx MVFR1 0x%08lx MVFR2 0x%08lx\n", (unsigned long)cpuid,
            (unsigned long)fpccr, (unsigned long)mvfr[0], (unsigned long)mvfr[1], (unsigned long)mvfr[2]);
        printf("RP2350-5 10000 x (LDR ADDS SUBS BNE) from SRAM: SysTick %lu cycles, DWT CYCCNT %lu\n",
            (unsigned long)loop_systick, (unsigned long)loop_cyccnt);
        printf("RP2350-5 SysTick: SYST_CALIB 0x%08lx, reference ticks in 1000 us %lu\n", (unsigned long)systick_calib,
            (unsigned long)systick_ref_per_ms);
        printf("RP2350-7 frequency counter: ROSC %lu kHz, clk_ref %lu kHz, clk_sys %lu kHz\n", (unsigned long)rosc_khz,
            (unsigned long)ref_khz, (unsigned long)sys_khz);
        printf("RP2350-8 first start: CHIP_RESET 0x%08lx REASON 0x%08lx; after SYSRESETREQ: CHIP_RESET 0x%08lx REASON "
            "0x%08lx scratch 0x%08lx 0x%08lx\n", (unsigned long)first_chip_reset, (unsigned long)first_reason,
            (unsigned long)after_chip_reset, (unsigned long)after_reason, (unsigned long)after_scratch[0],
            (unsigned long)after_scratch[1]);
        printf("RP2350-11 TRNG: RNG_VERSION 0x%08lx, cycles to TRNG_VALID %lu %lu, BUSY seen %lu\n",
            (unsigned long)trng_version, (unsigned long)trng_cycles[0], (unsigned long)trng_cycles[1],
            (unsigned long)trng_busy_seen);
        printf("RP2350-14 flash: JEDEC ID %02x %02x %02x, 4 KB sector erase %lu us, 256-byte page program %lu us\n",
            jedec[1], jedec[2], jedec[3], (unsigned long)flash_erase_us, (unsigned long)flash_program_us);
        printf("RP2350-19 TIMER1 LOCKED before %lu; after lock and writes: ALARM0 0x%08lx ARMED 0x%lx INTE 0x%lx "
            "TIMERAWH 0x%08lx TIMERAWL 0x%08lx (0x%08lx before)\n", (unsigned long)lock_before,
            (unsigned long)timer1_alarm0, (unsigned long)timer1_armed, (unsigned long)timer1_inte,
            (unsigned long)timer1_rawh, (unsigned long)timer1_rawl, (unsigned long)timer1_rawl_unlocked);
        printf("done\n\n");
        sleep_ms(2000);
    }
}
