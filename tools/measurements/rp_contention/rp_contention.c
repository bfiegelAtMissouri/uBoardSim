// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// GAPS.md RP-7 and RP2350-16: the two cores of an RP2040 and an RP2350 competing for the bus fabric, with nothing wired. Built
// with pico-sdk 2.3.1 (cmake -DPICO_BOARD=pico or pico2_w). Load it with picotool, open the board's USB serial port, and copy
// what it prints (every 3 seconds).
//
// Core 1 sleeps in WFE; core 0 wakes it with SEV and starts n NOPs later, for n from 0 to 7, so each run repeats exactly. Core
// 0's code is in SCRATCH_Y and core 1's in SCRATCH_X except where a line says otherwise, so that instruction fetches meet nothing.
// Each line gives, for the 8 values of n, both cores' cycles between two reads of their SysTicks around their instructions, and
// the counts of BUSCTRL's events at the port named: contested accesses and accesses, and before them on the RP2350 the
// upstream and downstream stalls.
//
// A watchdog resets a program that hangs. It then prints the test it hung in for 30 seconds and restarts into BOOTSEL.

#include <stdio.h>
#include "pico/stdlib.h"
#include "pico/bootrom.h"
#include "pico/multicore.h"
#include "hardware/clocks.h"
#include "hardware/resets.h"
#include "hardware/sync.h"
#include "hardware/watchdog.h"
#include "hardware/structs/busctrl.h"
#include "hardware/structs/systick.h"

#define MAGIC 0x434F4E54
#define IDLE 0xFFFFFFFF         // no test runs: a reset then is picotool's, which leaves the scratch registers as they are
#define STAGE(test) (watchdog_hw->scratch[1] = (test))
#define OFFSETS 8

#if PICO_RP2350
enum { SRAM0 = 13, SCRATCH_X = 5, SCRATCH_Y = 4, APB = 2, AHB = 3, FLASH = 15, ROM = 16 };
#define EVENTS 4
#define EVENT_NAMES "stalls up, down, contested, accesses"
#else
enum { SRAM0 = 7, SCRATCH_X = 3, SCRATCH_Y = 2, APB = 0, AHB = 1, FLASH = 8, ROM = 9 };
#define EVENTS 2
#define EVENT_NAMES "contested, accesses"
#endif

typedef uint32_t (*timed_run)(uint32_t address, uint32_t nops);

// Core 0's run: SEV, a branch to one of 8 NOPs, SysTick, the row, SysTick.
#define CORE0_RUN(name, section, count, body) \
    uint32_t name(uint32_t address, uint32_t nops); \
    __asm(".syntax unified\n.section " section "." #name ",\"ax\",%progbits\n.balign 16\n.global " #name "\n.type " #name \
        ",%function\n.thumb_func\n" #name ":\npush {r4-r7, lr}\nldr r4, 8f\nldr r3, 7f\nlsls r1, r1, #1\nsubs r3, r1\nmovs r1, #0\n" \
        "movs r2, #0\nsev\nbx r3\n.balign 4\n8: .word 0xe000e018\n7: .word 5f + 1\n.balign 16\n.rept 8\nnop\n.endr\n" \
        "5: ldr r5, [r4]\nnop\n.rept " #count "\n" body "\n.endr\nldr r6, [r4]\nsubs r0, r5, r6\nlsls r0, r0, #8\nlsrs r0, r0, #8\n" \
        "pop {r4-r7, pc}\n.previous\n")

// Core 1's run: says it is ready, sleeps until core 0's SEV, then SysTick, the row, SysTick.
#define CORE1_RUN(name, section, count, body) \
    uint32_t name(uint32_t address, uint32_t nops); \
    __asm(".syntax unified\n.section " section "." #name ",\"ax\",%progbits\n.balign 16\n.global " #name "\n.type " #name \
        ",%function\n.thumb_func\n" #name ":\npush {r4-r7, lr}\nldr r4, 8f\nldr r3, 7f\nmovs r1, #1\nmovs r2, #0\nsev\nwfe\n" \
        "str r1, [r3]\ndsb\nb 5f\n.balign 4\n8: .word 0xe000e018\n7: .word core1_ready\n.balign 16\n5: wfe\nnop\n" \
        "ldr r5, [r4]\nnop\n.rept " #count "\n" body "\n.endr\nldr r6, [r4]\nsubs r0, r5, r6\nlsls r0, r0, #8\nlsrs r0, r0, #8\n" \
        "pop {r4-r7, pc}\n.previous\n")

#define LOAD "ldr r2, [r0]"
#define STORE "str r1, [r0]"
#define LOAD_ADDS "ldr r2, [r0]\nadds r7, #1\nadds r7, #1"
#define ADDS "adds r7, #1"

CORE0_RUN(run0_load, ".scratch_y", 64, LOAD);
CORE0_RUN(run0_store, ".scratch_y", 64, STORE);
CORE0_RUN(run0_load_adds, ".scratch_y", 32, LOAD_ADDS);
CORE0_RUN(run0_adds, ".scratch_y", 64, ADDS);
CORE0_RUN(run0_adds_sram, ".time_critical", 64, ADDS);
CORE0_RUN(run0_adds_flash, ".text", 64, ADDS);
CORE0_RUN(run0_load_flash, ".text", 64, LOAD);
CORE1_RUN(run1_load, ".scratch_x", 128, LOAD);
CORE1_RUN(run1_store, ".scratch_x", 128, STORE);
CORE1_RUN(run1_load_adds, ".scratch_x", 64, LOAD_ADDS);
CORE1_RUN(run1_adds, ".scratch_x", 256, ADDS);
CORE1_RUN(run1_adds_sram, ".time_critical", 256, ADDS);
CORE1_RUN(run1_adds_flash, ".text", 256, ADDS);

uint32_t __scratch_x("control") core1_ready;
static volatile uint32_t __scratch_x("control") core1_address, core1_cycles;
static volatile timed_run __scratch_x("control") core1_run;
static uint32_t __scratch_x("words") word_x;
static uint32_t __scratch_y("words") word_y;
static uint32_t words[8] __attribute__((aligned(16)));
static const uint32_t flash_word __attribute__((aligned(16))) = 0x12345678;

static void start_systick(void)
{
    systick_hw->csr = 0;
    systick_hw->rvr = 0xFFFFFF;
    systick_hw->cvr = 0;
    systick_hw->csr = 5;
}

static void __scratch_x("core1_main") core1_main(void)
{
    __asm volatile("cpsid i");
    systick_hw->csr = 0;
    systick_hw->rvr = 0xFFFFFF;
    systick_hw->cvr = 0;
    systick_hw->csr = 5;
    for (;;)
    {
        timed_run run = core1_run;
        if (NULL == run) continue;
        core1_cycles = run(core1_address, 0);
        core1_run = NULL;
    }
}

#define SYSCFG_WORD SYSCFG_BASE
#define SCRATCH_REGISTER ((uint32_t)&watchdog_hw->scratch[2])
#define PIO_READ (PIO0_BASE + 4)
#define PIO_WRITE (PIO0_BASE + 0xD0)
#define CORE0_HIGH 0x001
#define CORE1_HIGH 0x010
struct contest { const char *name; timed_run mine; uint32_t my_address; timed_run theirs; uint32_t their_address, priority, port; };
static const struct contest contests[] = {
    {"ldr bank 0; idle", run0_load, (uint32_t)&words[0], NULL, 0, 0, SRAM0},
    {"str bank 0; idle", run0_store, (uint32_t)&words[0], NULL, 0, 0, SRAM0},
    {"ldr adds adds bank 0; idle", run0_load_adds, (uint32_t)&words[0], NULL, 0, 0, SRAM0},
    {"adds; idle", run0_adds, 0, NULL, 0, 0, SCRATCH_Y},
    {"ldr bank 0; ldr bank 0", run0_load, (uint32_t)&words[0], run1_load, (uint32_t)&words[4], 0, SRAM0},
    {"ldr bank 0; ldr bank 1", run0_load, (uint32_t)&words[0], run1_load, (uint32_t)&words[1], 0, SRAM0},
    {"ldr bank 0; str bank 0", run0_load, (uint32_t)&words[0], run1_store, (uint32_t)&words[4], 0, SRAM0},
    {"str bank 0; ldr bank 0", run0_store, (uint32_t)&words[0], run1_load, (uint32_t)&words[4], 0, SRAM0},
    {"str bank 0; str bank 0", run0_store, (uint32_t)&words[0], run1_store, (uint32_t)&words[4], 0, SRAM0},
    {"ldr bank 0; ldr adds adds bank 0", run0_load, (uint32_t)&words[0], run1_load_adds, (uint32_t)&words[4], 0, SRAM0},
    {"ldr adds adds bank 0; ldr bank 0", run0_load_adds, (uint32_t)&words[0], run1_load, (uint32_t)&words[4], 0, SRAM0},
    {"ldr adds adds bank 0; the same", run0_load_adds, (uint32_t)&words[0], run1_load_adds, (uint32_t)&words[4], 0, SRAM0},
    {"ldr bank 0; ldr bank 0, core 0 high", run0_load, (uint32_t)&words[0], run1_load, (uint32_t)&words[4], CORE0_HIGH, SRAM0},
    {"ldr bank 0; ldr bank 0, core 1 high", run0_load, (uint32_t)&words[0], run1_load, (uint32_t)&words[4], CORE1_HIGH, SRAM0},
    {"ldr adds adds bank 0; the same, core 0 high", run0_load_adds, (uint32_t)&words[0], run1_load_adds, (uint32_t)&words[4], CORE0_HIGH, SRAM0},
    {"ldr adds adds bank 0; the same, core 1 high", run0_load_adds, (uint32_t)&words[0], run1_load_adds, (uint32_t)&words[4], CORE1_HIGH, SRAM0},
    {"adds; ldr from core 0's code bank", run0_adds, 0, run1_load, (uint32_t)&word_y, 0, SCRATCH_Y},
    {"ldr from core 1's code bank; adds", run0_load, (uint32_t)&word_x, run1_adds, 0, 0, SCRATCH_X},
    {"ldr from core 1's code bank; ldr bank 0", run0_load, (uint32_t)&word_x, run1_load, (uint32_t)&words[0], 0, SCRATCH_X},
    {"adds in striped SRAM; the same", run0_adds_sram, 0, run1_adds_sram, 0, 0, SRAM0},
    {"ldr bank 0; adds in striped SRAM", run0_load, (uint32_t)&words[0], run1_adds_sram, 0, 0, SRAM0},
    {"ldr SYSCFG; idle", run0_load, SYSCFG_WORD, NULL, 0, 0, APB},
    {"ldr SYSCFG; the same", run0_load, SYSCFG_WORD, run1_load, SYSCFG_WORD, 0, APB},
    {"ldr SYSCFG; the same, core 0 high", run0_load, SYSCFG_WORD, run1_load, SYSCFG_WORD, CORE0_HIGH, APB},
    {"ldr SYSCFG; the same, core 1 high", run0_load, SYSCFG_WORD, run1_load, SYSCFG_WORD, CORE1_HIGH, APB},
    {"str SCRATCH2; idle", run0_store, SCRATCH_REGISTER, NULL, 0, 0, APB},
    {"str SCRATCH2; the same", run0_store, SCRATCH_REGISTER, run1_store, SCRATCH_REGISTER, 0, APB},
    {"ldr SYSCFG; str SCRATCH2", run0_load, SYSCFG_WORD, run1_store, SCRATCH_REGISTER, 0, APB},
    {"ldr adds adds SYSCFG; ldr SYSCFG", run0_load_adds, SYSCFG_WORD, run1_load, SYSCFG_WORD, 0, APB},
    {"ldr adds adds SYSCFG; the same", run0_load_adds, SYSCFG_WORD, run1_load_adds, SYSCFG_WORD, 0, APB},
    {"ldr PIO0; idle", run0_load, PIO_READ, NULL, 0, 0, AHB},
    {"ldr PIO0; the same", run0_load, PIO_READ, run1_load, PIO_READ, 0, AHB},
    {"str PIO0; the same", run0_store, PIO_WRITE, run1_store, PIO_WRITE, 0, AHB},
    {"ldr adds adds PIO0; the same", run0_load_adds, PIO_READ, run1_load_adds, PIO_READ, 0, AHB},
    {"ldr ROM; the same", run0_load, 0x10, run1_load, 0x10, 0, ROM},
    {"ldr flash; the same", run0_load, (uint32_t)&flash_word, run1_load, (uint32_t)&flash_word, 0, FLASH},
    {"adds in flash; idle", run0_adds_flash, 0, NULL, 0, 0, FLASH},
    {"adds in flash; the same", run0_adds_flash, 0, run1_adds_flash, 0, 0, FLASH},
    {"adds in flash; ldr flash", run0_adds_flash, 0, run1_load, (uint32_t)&flash_word, 0, FLASH},
    {"ldr bank 0 in flash; adds in flash", run0_load_flash, (uint32_t)&words[0], run1_adds_flash, 0, 0, FLASH},
};
#define CONTESTS (sizeof contests / sizeof contests[0])
static uint32_t mine[OFFSETS], theirs[OFFSETS], counts[OFFSETS][EVENTS];

static void __scratch_y("run_contest") run_contest(const struct contest *contest)
{
    timed_run my_run = contest->mine, their_run = contest->theirs;
    uint32_t my_address = contest->my_address, port = contest->port;
    core1_address = contest->their_address;
    uint32_t saved = save_and_disable_interrupts();
    busctrl_hw->priority = contest->priority;
#if PICO_RP2350
    busctrl_hw->perfctr_en = 1;
#endif
    // The first run of an offset only fills the cache.
    for (int run = 0; 2 * OFFSETS > run; ++run)
    {
        int offset = run / 2;
        core1_ready = 0;
        core1_run = their_run;
        if (NULL != their_run)
            while (0 == *(volatile uint32_t *)&core1_ready) {}
        for (int event = 0; EVENTS > event; ++event) busctrl_hw->counter[event].sel = EVENTS * port + (unsigned)event;
        busy_wait_at_least_cycles(100);
        for (int event = 0; EVENTS > event; ++event) busctrl_hw->counter[event].value = 0;
        mine[offset] = my_run(my_address, (uint32_t)offset);
        while (NULL != core1_run) {}
        for (int event = 0; EVENTS > event; ++event) counts[offset][event] = busctrl_hw->counter[event].value;
        theirs[offset] = core1_cycles;
    }
    busctrl_hw->priority = 0;
    restore_interrupts(saved);
}

static void report_hang(void)
{
    uint32_t stage = watchdog_hw->scratch[1];
    watchdog_hw->scratch[0] = 0;
    stdio_init_all();
    for (int second = 0; 30 > second; ++second)
    {
        sleep_ms(1000);
        printf("hung in test %lu\n", (unsigned long)stage);
    }
    reset_usb_boot(0, 0);
}

int main(void)
{
    if (MAGIC == watchdog_hw->scratch[0] && IDLE != watchdog_hw->scratch[1]) report_hang();
    watchdog_hw->scratch[0] = MAGIC;
    STAGE(0);
    watchdog_enable(8000, true);
    stdio_init_all();
    unreset_block_num_wait_blocking(RESET_PIO0);
    start_systick();
    multicore_reset_core1();
    multicore_launch_core1(core1_main);
    for (;;)
    {
        STAGE(IDLE);
        sleep_ms(3000);
        STAGE(0);
        watchdog_update();
        printf("RP contention, clk_sys %lu Hz\n", (unsigned long)clock_get_hz(clk_sys));
        for (unsigned c = 0; CONTESTS > c; ++c)
        {
            STAGE(c + 1);
            watchdog_update();
            run_contest(&contests[c]);
            printf("%s: core 0", contests[c].name);
            for (int offset = 0; OFFSETS > offset; ++offset) printf(" %lu", (unsigned long)mine[offset]);
            if (NULL != contests[c].theirs)
            {
                printf("; core 1");
                for (int offset = 0; OFFSETS > offset; ++offset) printf(" %lu", (unsigned long)theirs[offset]);
            }
            printf("; " EVENT_NAMES);
            for (int offset = 0; OFFSETS > offset; ++offset)
                for (int event = 0; EVENTS > event; ++event)
                    printf("%c%lu", 0 == event ? ' ' : '/', (unsigned long)counts[offset][event]);
            printf("\n");
        }
        STAGE(0);
        printf("== end\n\n");
        stdio_flush();
        watchdog_update();
    }
}
