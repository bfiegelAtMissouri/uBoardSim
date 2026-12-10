// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// GAPS.md RP2350-5, RP2350-7, and RP2350-11, a second pass after rp2350_audit: instruction timing split by
// instruction, the ring oscillator's registers, and the TRNG with its default configuration and with pico-sdk's
// (SAMPLE_CNT1 0, checks and decorrelators bypassed). Drag rp2350_audit2.uf2 onto the RP2350 drive, open the board's
// serial port, and copy what it prints; it repeats every 2 seconds.

#include <stdio.h>
#include "pico/stdlib.h"
#include "hardware/clocks.h"
#include "hardware/resets.h"
#include "hardware/sync.h"
#include "hardware/structs/rosc.h"
#include "hardware/structs/systick.h"
#include "hardware/structs/trng.h"

#define ITERATIONS 10000

static uint32_t loop_cycles[6];
static uint32_t rosc_ctrl, rosc_freqa, rosc_freqb, rosc_div, rosc_phase, rosc_khz;
static uint32_t trng_sample_cnt1, trng_default_us, trng_default_valid, trng_default_isr;
static uint32_t trng_sdk_us, trng_sdk_valid, trng_sdk_isr, trng_sdk_cycles;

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

// Each loop runs ITERATIONS times from SRAM with interrupts off; the result is SysTick cycles on the processor clock.
#define TIMED(name, body)                                                                                               \
    static uint32_t __no_inline_not_in_flash_func(name)(void)                                                          \
    {                                                                                                                   \
        uint32_t word = 0, count = ITERATIONS, scratch, other;                                                          \
        uint32_t irq = save_and_disable_interrupts();                                                                   \
        systick_start();                                                                                                \
        uint32_t start = systick_hw->cvr;                                                                               \
        __asm volatile(body                                                                                             \
            : [count] "+l"(count), [scratch] "=&l"(scratch), [other] "=&l"(other)                                       \
            : [address] "l"(&word)                                                                                      \
            : "cc", "memory");                                                                                          \
        uint32_t cycles = systick_elapsed(start);                                                                       \
        restore_interrupts(irq);                                                                                        \
        return cycles;                                                                                                  \
    }

TIMED(loop_subs_bne, "1: subs %[count], %[count], #1\n bne 1b\n")
TIMED(loop_ldr, "1: ldr %[scratch], [%[address]]\n subs %[count], %[count], #1\n bne 1b\n")
TIMED(loop_ldr_use, "1: ldr %[scratch], [%[address]]\n adds %[scratch], %[scratch], #1\n subs %[count], %[count], #1\n bne 1b\n")
TIMED(loop_str, "1: str %[count], [%[address]]\n subs %[count], %[count], #1\n bne 1b\n")
TIMED(loop_two_ldr, "1: ldr %[scratch], [%[address]]\n ldr %[other], [%[address]]\n subs %[count], %[count], #1\n bne 1b\n")
TIMED(loop_nop_b, "1: subs %[count], %[count], #1\n beq 2f\n b 1b\n 2:\n")

static void measure_rosc(void)
{
    rosc_ctrl = rosc_hw->ctrl;
    rosc_freqa = rosc_hw->freqa;
    rosc_freqb = rosc_hw->freqb;
    rosc_div = rosc_hw->div;
    rosc_phase = rosc_hw->phase;
    rosc_khz = frequency_count_khz(CLOCKS_FC0_SRC_VALUE_ROSC_CLKSRC);
}

// Waits up to 1 s for TRNG_VALID; returns the microseconds taken.
static uint32_t wait_valid(uint32_t *valid)
{
    uint64_t t0 = time_us_64();
    while (0 == (trng_hw->trng_valid & 1) && 1000000 > time_us_64() - t0)
    {
    }
    *valid = trng_hw->trng_valid;
    return (uint32_t)(time_us_64() - t0);
}

static void measure_trng(void)
{
    reset_block_num(RESET_TRNG);
    unreset_block_num_wait_blocking(RESET_TRNG);
    trng_sample_cnt1 = trng_hw->sample_cnt1;
    trng_hw->rng_icr = -1u;
    trng_hw->rnd_source_enable = 1;
    trng_default_us = wait_valid(&trng_default_valid);
    trng_default_isr = trng_hw->rng_isr;
    trng_hw->rnd_source_enable = 0;

    reset_block_num(RESET_TRNG);
    unreset_block_num_wait_blocking(RESET_TRNG);
    trng_hw->sample_cnt1 = 0;
    trng_hw->trng_debug_control = -1u;
    trng_hw->rng_icr = -1u;
    uint32_t irq = save_and_disable_interrupts();
    systick_start();
    uint32_t start = systick_hw->cvr;
    trng_hw->rnd_source_enable = -1u;
    while (trng_hw->trng_busy && 0xF00000 > systick_elapsed(start))
    {
    }
    trng_sdk_cycles = systick_elapsed(start);
    restore_interrupts(irq);
    trng_sdk_us = wait_valid(&trng_sdk_valid);
    trng_sdk_isr = trng_hw->rng_isr;
    trng_hw->rnd_source_enable = 0;
}

int main(void)
{
    stdio_init_all();
    sleep_ms(500);
    measure_rosc();
    loop_cycles[0] = loop_subs_bne();
    loop_cycles[1] = loop_ldr();
    loop_cycles[2] = loop_ldr_use();
    loop_cycles[3] = loop_str();
    loop_cycles[4] = loop_two_ldr();
    loop_cycles[5] = loop_nop_b();
    measure_trng();
    for (;;)
    {
        printf("RP2350 audit 2, clk_sys %lu Hz\n", (unsigned long)clock_get_hz(clk_sys));
        printf("RP2350-5 cycles for %d iterations from SRAM: SUBS BNE %lu; LDR SUBS BNE %lu; LDR ADDS(use) SUBS BNE %lu; "
            "STR SUBS BNE %lu; LDR LDR SUBS BNE %lu; SUBS BEQ(not taken) B %lu\n", ITERATIONS,
            (unsigned long)loop_cycles[0], (unsigned long)loop_cycles[1], (unsigned long)loop_cycles[2],
            (unsigned long)loop_cycles[3], (unsigned long)loop_cycles[4], (unsigned long)loop_cycles[5]);
        printf("RP2350-7 ROSC CTRL 0x%08lx FREQA 0x%08lx FREQB 0x%08lx DIV 0x%08lx PHASE 0x%08lx, ROSC_CLKSRC %lu kHz\n",
            (unsigned long)rosc_ctrl, (unsigned long)rosc_freqa, (unsigned long)rosc_freqb, (unsigned long)rosc_div,
            (unsigned long)rosc_phase, (unsigned long)rosc_khz);
        printf("RP2350-11 TRNG default (SAMPLE_CNT1 0x%lx): %lu us, VALID 0x%lx, RNG_ISR 0x%lx; pico-sdk setup: BUSY clear "
            "after %lu cycles, then %lu us, VALID 0x%lx, RNG_ISR 0x%lx\n", (unsigned long)trng_sample_cnt1,
            (unsigned long)trng_default_us, (unsigned long)trng_default_valid, (unsigned long)trng_default_isr,
            (unsigned long)trng_sdk_cycles, (unsigned long)trng_sdk_us, (unsigned long)trng_sdk_valid,
            (unsigned long)trng_sdk_isr);
        printf("done\n\n");
        sleep_ms(2000);
    }
}
