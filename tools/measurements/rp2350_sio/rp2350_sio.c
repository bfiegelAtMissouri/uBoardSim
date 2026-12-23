// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// GAPS.md RP-8 and RP2350-17: SIO's interpolators, TMDS encoder, FIFOs, and spinlocks on the RP2350, with nothing
// wired. Built with pico-sdk 2.3.1 (cmake -DPICO_BOARD=pico2_w). Load rp2350_sio.bin with picotool, open the board's USB
// serial port, and copy what it prints (every 3 seconds). Every setting comes from a xorshift generator with a fixed
// seed, so a simulator can compute the same lines:
//   interp: 2000 random settings of each interpolator (MASK_MSB never below MASK_LSB), each read in the order
//           CTRL_LANE0, ACCUM0_ADD, ACCUM1_ADD, PEEK0, PEEK1, PEEK2, one POP, ACCUM0, ACCUM1, then BASE0 and BASE1
//           after a write of BASE_1AND0; the first 24 in full, and an FNV-1a hash of all the words read;
//   tmds:   2000 random reads of the encoder's eight output registers, with a new TMDS_CTRL every 16 and a new
//           TMDS_WDATA every 4; the first 48 in full, and the hash;
//   fifo:   what an empty FIFO returns, and spinlock 0 released by a write at +0x80 (erratum E2).
// The watchdog restarts the board if the program stops.

#include <stdio.h>
#include "pico/stdlib.h"
#include "hardware/watchdog.h"
#include "hardware/structs/interp.h"
#include "hardware/structs/sio.h"

static uint32_t state;

static uint32_t next_random(void)
{
    state ^= state << 13;
    state ^= state >> 17;
    state ^= state << 5;
    return state;
}

static uint32_t hash;

static void add_to_hash(uint32_t word)
{
    for (int i = 0; 4 > i; ++i)
    {
        hash = (hash ^ (word >> (8 * i) & 0xFF)) * 16777619u;
    }
}

static uint32_t random_lane(void)
{
    uint32_t value = next_random();
    uint32_t low = value >> 5 & 31, high = value >> 10 & 31;
    if (high < low) value = (value & ~0x7FE0u) | high << 5 | low << 10;
    return value & 0x1FFFFF;
}

static void interp_vectors(int index)
{
    interp_hw_t *hw = 0 == index ? interp0_hw : interp1_hw;
    state = 0x12345678 + (uint32_t)index;
    hash = 2166136261u;
    for (int n = 0; 2000 > n; ++n)
    {
        uint32_t lane0 = random_lane(), lane1 = random_lane(), mode = next_random();
        if (0 == (mode & 3)) lane0 |= 0 == index ? 1u << 21 : 1u << 22;
        hw->ctrl[0] = lane0;
        hw->ctrl[1] = lane1;
        // Small values as often as large ones.
        for (int i = 0; 2 > i; ++i) hw->accum[i] = next_random() >> (mode >> (4 + 5 * i) & 31);
        for (int i = 0; 3 > i; ++i) hw->base[i] = next_random() >> (mode >> (14 + 5 * i) & 31);
        uint32_t words[11];
        words[0] = hw->ctrl[0];
        words[1] = hw->add_raw[0];
        words[2] = hw->add_raw[1];
        words[3] = hw->peek[0];
        words[4] = hw->peek[1];
        words[5] = hw->peek[2];
        words[6] = hw->pop[n % 3];
        words[7] = hw->accum[0];
        words[8] = hw->accum[1];
        uint32_t added = next_random();
        hw->add_raw[n & 1] = added;
        hw->base01 = next_random();
        words[9] = hw->base[0];
        words[10] = hw->base[1];
        for (int i = 0; 11 > i; ++i) add_to_hash(words[i]);
        add_to_hash(hw->accum[n & 1]);
        if (24 > n)
        {
            printf("interp%d %d:", index, n);
            for (int i = 0; 11 > i; ++i) printf(" %08lx", (unsigned long)words[i]);
            printf(" %08lx\n", (unsigned long)hw->accum[n & 1]);
        }
    }
    printf("interp%d hash %08lx\n", index, (unsigned long)hash);
}

static void tmds_vectors(void)
{
    volatile uint32_t *registers = (volatile uint32_t *)&sio_hw->tmds_ctrl;
    state = 0x2468ACE1;
    hash = 2166136261u;
    for (int n = 0; 2000 > n; ++n)
    {
        if (0 == n % 16)
        {
            uint32_t control = next_random() & 0x0F9FFFFF;
            if (5 < (control >> 24 & 7)) control &= ~(4u << 24);
            registers[0] = control | 1u << 28;
        }
        if (0 == n % 4) registers[1] = next_random();
        uint32_t select = next_random() >> 8 & 7;
        uint32_t word = registers[2 + select];
        add_to_hash(word);
        if (48 > n) printf("tmds %d: %lu %08lx\n", n, (unsigned long)select, (unsigned long)word);
    }
    printf("tmds ctrl %08lx wdata %08lx\n", (unsigned long)registers[0], (unsigned long)registers[1]);
    printf("tmds hash %08lx\n", (unsigned long)hash);
}

int main(void)
{
    stdio_init_all();
    watchdog_enable(8000, true);
    for (;;)
    {
        for (int i = 0; 30 > i; ++i)
        {
            sleep_ms(100);
            watchdog_update();
        }
        printf("RP2350 SIO\n");
        interp_vectors(0);
        interp_vectors(1);
        tmds_vectors();
        uint32_t before = sio_hw->fifo_st;
        uint32_t empty = sio_hw->fifo_rd;
        uint32_t after = sio_hw->fifo_st;
        sio_hw->fifo_st = 0;
        printf("fifo: FIFO_ST %lx, FIFO_RD %08lx, FIFO_ST %lx\n", (unsigned long)before, (unsigned long)empty,
            (unsigned long)after);
        // Spinlock 0 claimed, then DOORBELL_OUT_SET (+0x180, spinlock 0's +0x80) written with 0.
        sio_hw->spinlock[0] = 0;
        uint32_t claimed = sio_hw->spinlock[0];
        uint32_t held = sio_hw->spinlock_st;
        sio_hw->doorbell_out_set = 0;
        printf("spinlock: claimed %lx, SPINLOCK_ST %lx, after DOORBELL_OUT_SET = 0 %lx\n", (unsigned long)claimed,
            (unsigned long)held & 1, (unsigned long)sio_hw->spinlock_st & 1);
        printf("== end\n");
    }
}
