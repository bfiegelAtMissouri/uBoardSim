// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// GAPS.md RP-1: the RP2040's XIP cache, measured with nothing wired, to find where a Pico's 7 extra misses in
// rp_audit2's loop come from. Built with pico-sdk 2.3.1 (PICO_SDK_PATH=<Arduino-Pico 6.5.0>/pico-sdk,
// cmake -DPICO_BOARD=pico). Load rp_xip.bin with picotool, open the board's USB serial port, and copy what it prints
// (every 2 seconds). Each test runs with interrupts off after flushing the cache, and reads CTR_HIT and CTR_ACC:
//   data:    code in SRAM, two passes of byte reads 8 bytes apart over a 4096-byte table in flash;
//   audit2:  rp_audit2's loop as it was, code in flash, without the flush;
//   fetch:   code in flash, 1000 iterations of a loop with no data access, cold and again warm;
//   ways:    code in SRAM, reads of lines A, B, and C, 8 KB apart in flash (one set of the two-way cache), in the
//            orders printed, with each read's hit (1) or miss (0), read after a short wait, and the sequence's hits.

#include <stdio.h>
#include "pico/stdlib.h"
#include "hardware/sync.h"
#include "hardware/structs/xip_ctrl.h"

static const uint8_t flash_table[4096] __attribute__((aligned(8))) = {1, 2, 3};
static const uint8_t flash_big[32768] __attribute__((aligned(8192))) = {4, 5, 6};

static void __attribute__((noinline)) __not_in_flash_func(flush)(void)
{
    xip_ctrl_hw->flush = 1;
    (void)xip_ctrl_hw->flush;
    while (0 == (xip_ctrl_hw->stat & XIP_STAT_FLUSH_READY_BITS)) {}
}

static void __attribute__((noinline)) __not_in_flash_func(clear)(void)
{
    xip_ctrl_hw->ctr_hit = 0;
    xip_ctrl_hw->ctr_acc = 0;
}

static uint32_t data_hit, data_acc, audit_hit, audit_acc, fetch_hit[2], fetch_acc[2];

static void __attribute__((noinline)) __not_in_flash_func(measure_data)(void)
{
    flush();
    clear();
    volatile const uint8_t *table = flash_table;
    uint32_t sum = 0;
    for (int pass = 0; 2 > pass; ++pass)
        for (int i = 0; sizeof flash_table > i; i += 8) sum += table[i];
    data_hit = xip_ctrl_hw->ctr_hit;
    data_acc = xip_ctrl_hw->ctr_acc + 0 * sum;
}

static void __attribute__((noinline)) measure_audit2(void)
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
    audit_hit = xip_ctrl_hw->ctr_hit;
    audit_acc = xip_ctrl_hw->ctr_acc + 0 * sum;
}

// 1000 iterations of a 4-instruction loop in flash with no data access.
static void __attribute__((noinline, aligned(16))) fetch_loop(void)
{
    __asm volatile(
        ".syntax unified\n"
        "movs r0, #250\n"
        "lsls r0, r0, #2\n"
        "1: nop\n"
        "nop\n"
        "subs r0, r0, #1\n"
        "bne 1b\n" ::: "r0", "cc");
}

static void measure_fetch(void)
{
    flush();
    clear();
    fetch_loop();
    fetch_hit[0] = xip_ctrl_hw->ctr_hit;
    fetch_acc[0] = xip_ctrl_hw->ctr_acc;
    clear();
    fetch_loop();
    fetch_hit[1] = xip_ctrl_hw->ctr_hit;
    fetch_acc[1] = xip_ctrl_hw->ctr_acc;
}

// The orders, in SRAM so that reading them does not touch the cache.
static char orders[][8] = {"AB", "ABA", "ABC", "ABCA", "ABCB", "ABAC", "ABACB", "ABACA", "ABCAB", "ABCCBA"};
#define ORDERS (sizeof orders / sizeof orders[0])
static char way_result[ORDERS][8];
static uint32_t way_hits[ORDERS];

static void __attribute__((noinline)) __not_in_flash_func(measure_ways)(void)
{
    for (unsigned o = 0; ORDERS > o; ++o)
    {
        flush();
        uint32_t start = xip_ctrl_hw->ctr_hit;
        const char *order = orders[o];
        int n = 0;
        for (; order[n]; ++n)
        {
            volatile const uint8_t *line = flash_big + 8192 * (order[n] - 'A');
            uint32_t before = xip_ctrl_hw->ctr_hit;
            (void)*line;
            for (volatile int wait = 0; 20 > wait; ++wait) {}
            way_result[o][n] = before != xip_ctrl_hw->ctr_hit ? '1' : '0';
        }
        way_result[o][n] = 0;
        way_hits[o] = xip_ctrl_hw->ctr_hit - start;
    }
}

int main(void)
{
    stdio_init_all();
    for (;;)
    {
        sleep_ms(2000);
        uint32_t saved = save_and_disable_interrupts();
        measure_data();
        flush();
        measure_audit2();
        measure_fetch();
        measure_ways();
        restore_interrupts(saved);
        printf("RP-1 XIP cache\n");
        printf("data: CTR_HIT %lu CTR_ACC %lu\n", (unsigned long)data_hit, (unsigned long)data_acc);
        printf("audit2 after a flush: CTR_HIT %lu CTR_ACC %lu\n", (unsigned long)audit_hit, (unsigned long)audit_acc);
        printf("fetch cold: CTR_HIT %lu CTR_ACC %lu; warm: CTR_HIT %lu CTR_ACC %lu\n", (unsigned long)fetch_hit[0],
            (unsigned long)fetch_acc[0], (unsigned long)fetch_hit[1], (unsigned long)fetch_acc[1]);
        for (unsigned o = 0; ORDERS > o; ++o) printf("ways %s: %s (%lu hits)\n", orders[o], way_result[o],
            (unsigned long)way_hits[o]);
        printf("== end\n");
    }
}
