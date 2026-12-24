// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// GAPS.md RP2350-16, RP-7, and RP-16: the DMA controller's time on the bus, on an RP2040 or an RP2350, with nothing
// wired. Built with pico-sdk 2.3.1 (PICO_SDK_PATH=<Arduino-Pico 6.5.0>/pico-sdk, cmake -DPICO_BOARD=pico or pico2_w).
// Load rp_dma_bus.bin with picotool, open the board's USB serial port, and copy what it prints (every 3 seconds).
//
// The DMA times itself: a channel copies slice 0's PWM counter, which counts clk_sys, into SRAM, another starts the
// channels under test, and each of those chains to one that copies the counter again. Meanwhile the core spins in the
// scratch bank SRAM4 (RP2040) or SRAM8 (RP2350), without data accesses, with interrupts off.
//   chain:   the cycles between the copies around 1, 2, 3, 4, 8, 64, and 256 transfers of one channel, for many pairs of
//            source and destination;
//   pair:    the same around 256 transfers of each of two channels started together;
//   trace:   the counter as 16 transfers of one channel read it, less the first reading, free and paced by a timer;
//   core:    64 loads or stores of a core in a row, in cycles, alone and while an endless channel runs, with the
//            transfers that channel made meanwhile, for several settings of BUS_PRIORITY.
//
// A watchdog resets a program that hangs. It then prints the test it hung in for 30 seconds and restarts into BOOTSEL.

#include <stdio.h>
#include <string.h>
#include "pico/stdlib.h"
#include "pico/bootrom.h"
#include "hardware/adc.h"
#include "hardware/clocks.h"
#include "hardware/dma.h"
#include "hardware/i2c.h"
#include "hardware/pio.h"
#include "hardware/pwm.h"
#include "hardware/spi.h"
#include "hardware/sync.h"
#include "hardware/watchdog.h"
#include "hardware/structs/busctrl.h"
#include "hardware/structs/systick.h"
#include "hardware/structs/sysinfo.h"
#include "hardware/structs/xip_ctrl.h"
#if PICO_RP2350
#include "hardware/structs/hstx_ctrl.h"
#include "hardware/structs/powman.h"
#include "hardware/structs/sha256.h"
#define FLASH_UNCACHED 0x04000000
#define SCRATCH_A 0x20080f00
#define SCRATCH_B 0x20081000
#else
#define FLASH_UNCACHED 0x03000000
#define SCRATCH_A 0x20040f00
#define SCRATCH_B 0x20041000
#endif

#define MAGIC 0x444D4142
#define STAGE(test) (watchdog_hw->scratch[1] = (test))
#define ADDRESS(object) ((uint32_t)(uintptr_t)(object))

static uint32_t source[1024] __attribute__((aligned(64)));
static uint32_t target[1024] __attribute__((aligned(64)));
static uint32_t stamps[4] __attribute__((aligned(16)));
static uint32_t start_mask;
static const uint32_t flash_words[4096] __attribute__((aligned(16384))) = {0x11111111, 0x22222222};

enum { STAMP_START, STARTER, TEST_A, TEST_B, STAMP_A, STAMP_B };
enum { RI = 1, WI = 2, HIGH = 4 };                              // read increment, write increment, high priority
enum { FLASH_COLD = 0x100, CONSUMER = 0x200, PRODUCER = 0x400 }; // what a test needs beforehand

struct transfer { uint32_t read, write; uint16_t flags; uint8_t size, dreq; };

// Waits about 4 cycles (Cortex-M0+: 3 or 4) an iteration without a data access.
void spin(uint32_t iterations);
__asm(".syntax unified\n.section .scratch_x.spin,\"ax\",%progbits\n.balign 4\n.global spin\n.type spin,%function\n"
      ".thumb_func\nspin:\n1: subs r0, #1\nnop\nbne 1b\nbx lr\n.previous\n");

static void copy_counter(uint channel, volatile uint32_t *to, uint chain)
{
    dma_channel_config config = dma_channel_get_default_config(channel);
    channel_config_set_read_increment(&config, false);
    channel_config_set_chain_to(&config, chain);
    dma_channel_configure(channel, &config, to, &pwm_hw->slice[0].ctr, 1, false);
}

static void prepare(uint channel, const struct transfer *transfer, uint32_t count, uint chain)
{
    dma_channel_config config = dma_channel_get_default_config(channel);
    channel_config_set_read_increment(&config, 0 != (transfer->flags & RI));
    channel_config_set_write_increment(&config, 0 != (transfer->flags & WI));
    channel_config_set_high_priority(&config, 0 != (transfer->flags & HIGH));
    channel_config_set_transfer_data_size(&config, (enum dma_channel_transfer_size)transfer->size);
    channel_config_set_dreq(&config, transfer->dreq);
    channel_config_set_chain_to(&config, chain);
    dma_channel_configure(channel, &config, (void *)(uintptr_t)transfer->write, (const void *)(uintptr_t)transfer->read,
        count, false);
}

static void __no_inline_not_in_flash_func(forget_flash)(void)
{
#if PICO_RP2350
    for (uint32_t line = 0; 0x4000 > line; line += 8) *(volatile uint8_t *)(0x18000000 + line) = 0;
#else
    xip_ctrl_hw->flush = 1;
    (void)xip_ctrl_hw->flush;
#endif
}

static void state_machine(uint16_t needs)
{
    pio0->ctrl = 0;
    pio0->sm[0].shiftctrl = 0 != (needs & PRODUCER) ? 1u << PIO_SM0_SHIFTCTRL_AUTOPUSH_LSB : 1u << PIO_SM0_SHIFTCTRL_AUTOPULL_LSB;
    pio0->sm[0].shiftctrl ^= 1u << PIO_SM0_SHIFTCTRL_FJOIN_RX_LSB;   // a change of FJOIN empties the FIFOs
    pio0->sm[0].shiftctrl ^= 1u << PIO_SM0_SHIFTCTRL_FJOIN_RX_LSB;
    if (0 == (needs & (PRODUCER | CONSUMER))) return;
    pio0->instr_mem[0] = 0 != (needs & PRODUCER) ? 0x4060 : 0x6060;  // in null, 32 or out null, 32
    pio0->sm[0].clkdiv = 1u << 16;
    pio0->sm[0].execctrl = 0;                                       // wrap from 0 to 0
    pio0->ctrl = 0x111;
}

// Runs the channels in mask from the flash-independent bank. Returns whether every channel finished.
static bool __no_inline_not_in_flash_func(go)(uint16_t needs, uint32_t iterations)
{
    uint32_t saved = save_and_disable_interrupts();
    if (0 != (needs & FLASH_COLD)) forget_flash();
    spin(700);
    dma_hw->multi_channel_trigger = 1u << STAMP_START;
    spin(iterations);
    bool finished = true;
    for (int channel = 0; 6 > channel; ++channel)
        if (0 != (dma_hw->ch[channel].ctrl_trig & DMA_CH0_CTRL_TRIG_BUSY_BITS)) finished = false;
    if (!finished)
    {
        // Each channel's EN is cleared first (erratum RP2350-E5).
        for (int channel = 0; 6 > channel; ++channel) dma_hw->ch[channel].al1_ctrl = 0;
        dma_hw->abort = 0x3F;
        for (int wait = 0; 100000 > wait && 0 != dma_hw->abort; ++wait) {}
    }
    restore_interrupts(saved);
    return finished;
}

static void set_up(void)
{
    copy_counter(STAMP_START, &stamps[0], STARTER);
    dma_channel_config config = dma_channel_get_default_config(STARTER);
    channel_config_set_read_increment(&config, false);
    dma_channel_configure(STARTER, &config, &dma_hw->multi_channel_trigger, &start_mask, 1, false);
    copy_counter(STAMP_A, &stamps[2], STAMP_A);
    copy_counter(STAMP_B, &stamps[3], STAMP_B);
    stamps[2] = stamps[3] = 0;
}

struct chain_test { const char *name; struct transfer transfer; uint16_t needs; };
#define SRAM_IN ADDRESS(source)
#define SRAM_OUT ADDRESS(target)
#define WORD DMA_SIZE_32
#define HALF DMA_SIZE_16
#define BYTE DMA_SIZE_8
#define FREE DREQ_FORCE
#define PWM_CC ADDRESS(&pwm_hw->slice[1].cc)
#define PWM_CC2 ADDRESS(&pwm_hw->slice[2].cc)
#define PWM_TOP3 ADDRESS(&pwm_hw->slice[3].top)
#define SET_ALIAS 0x2000
static const struct chain_test chain_tests[] = {
    {"SRAM to SRAM", {SRAM_IN, SRAM_OUT, RI | WI, WORD, FREE}, 0},
    {"SRAM to SRAM one bank on", {SRAM_IN, SRAM_OUT + 4, RI | WI, WORD, FREE}, 0},
    {"SRAM to SRAM two banks on", {SRAM_IN, SRAM_OUT + 8, RI | WI, WORD, FREE}, 0},
    {"SRAM to SRAM three banks on", {SRAM_IN, SRAM_OUT + 12, RI | WI, WORD, FREE}, 0},
    {"SRAM to SRAM, halfwords", {SRAM_IN, SRAM_OUT, RI | WI, HALF, FREE}, 0},
    {"SRAM to SRAM, bytes", {SRAM_IN, SRAM_OUT, RI | WI, BYTE, FREE}, 0},
    {"SRAM word to word of one bank", {SRAM_IN, SRAM_OUT, 0, WORD, FREE}, 0},
    {"SRAM word to word of another bank", {SRAM_IN, SRAM_OUT + 4, 0, WORD, FREE}, 0},
    {"SRAM words to one word", {SRAM_IN, SRAM_OUT, RI, WORD, FREE}, 0},
    {"one word to SRAM words", {SRAM_IN, SRAM_OUT, WI, WORD, FREE}, 0},
    {"scratch to scratch bank", {SCRATCH_A, SCRATCH_B, 0, WORD, FREE}, 0},
    {"one scratch bank", {SCRATCH_B, SCRATCH_B + 4, 0, WORD, FREE}, 0},
    {"ROM to SRAM", {0x10, SRAM_OUT, WI, WORD, FREE}, 0},
    {"USB RAM to SRAM", {0x50100f00, SRAM_OUT, WI, WORD, FREE}, 0},
    {"SRAM to USB RAM", {SRAM_IN, 0x50100f00, RI, WORD, FREE}, 0},
    {"USB RAM to USB RAM", {0x50100f00, 0x50100f04, 0, WORD, FREE}, 0},
    {"USB SIE_STATUS to SRAM", {0x50110050, SRAM_OUT, WI, WORD, FREE}, 0},
    {"DMA register to SRAM", {ADDRESS(&dma_hw->ch[11].read_addr), SRAM_OUT, WI, WORD, FREE}, 0},
    {"SRAM to DMA register", {SRAM_IN, ADDRESS(&dma_hw->ch[11].read_addr), RI, WORD, FREE}, 0},
    {"PIO FSTAT to SRAM", {ADDRESS(&pio0->fstat), SRAM_OUT, WI, WORD, FREE}, 0},
    {"SRAM to PIO CLKDIV", {SRAM_IN, ADDRESS(&pio0->sm[1].clkdiv), RI, WORD, FREE}, 0},
    {"PIO FSTAT to PIO CLKDIV", {ADDRESS(&pio0->fstat), ADDRESS(&pio0->sm[1].clkdiv), 0, WORD, FREE}, 0},
    {"SRAM to TX FIFO by its DREQ", {SRAM_IN, ADDRESS(&pio0->txf[0]), RI, WORD, 0}, CONSUMER},
    {"RX FIFO to SRAM by its DREQ", {ADDRESS(&pio0->rxf[0]), SRAM_OUT, WI, WORD, 4}, PRODUCER},
    {"SYSINFO to SRAM", {ADDRESS(&sysinfo_hw->chip_id), SRAM_OUT, WI, WORD, FREE}, 0},
    {"SYSINFO to SRAM, bytes", {ADDRESS(&sysinfo_hw->chip_id), SRAM_OUT, WI, BYTE, FREE}, 0},
    {"UART0 FR to SRAM", {ADDRESS(&uart0_hw->fr), SRAM_OUT, WI, WORD, FREE}, 0},
    {"PWM CC to SRAM", {PWM_CC, SRAM_OUT, WI, WORD, FREE}, 0},
    {"SRAM to PWM CC", {SRAM_IN, PWM_CC, RI, WORD, FREE}, 0},
    {"SRAM to PWM CC, bytes", {SRAM_IN, PWM_CC, RI, BYTE, FREE}, 0},
    {"SRAM to PWM CC, set alias", {SRAM_IN, PWM_CC + SET_ALIAS, RI, WORD, FREE}, 0},
    {"SRAM to SPI1 CPSR", {SRAM_IN, ADDRESS(&spi1_hw->cpsr), RI, WORD, FREE}, 0},
    {"SRAM to SPI1 CPSR, set alias", {SRAM_IN, ADDRESS(&spi1_hw->cpsr) + SET_ALIAS, RI, WORD, FREE}, 0},
    {"PWM CC2 to PWM TOP3", {PWM_CC2, PWM_TOP3, 0, WORD, FREE}, 0},
    {"SPI1 SR to PWM TOP3", {ADDRESS(&spi1_hw->sr), PWM_TOP3, 0, WORD, FREE}, 0},
    {"SYSINFO to SPI1 CPSR, set alias", {ADDRESS(&sysinfo_hw->platform), ADDRESS(&spi1_hw->cpsr) + SET_ALIAS, 0, WORD, FREE}, 0},
    {"SYSINFO to PIO CLKDIV", {ADDRESS(&sysinfo_hw->platform), ADDRESS(&pio0->sm[1].clkdiv), 0, WORD, FREE}, 0},
    {"PIO FSTAT to PWM TOP3", {ADDRESS(&pio0->fstat), PWM_TOP3, 0, WORD, FREE}, 0},
    {"ADC CS to SRAM", {ADDRESS(&adc_hw->cs), SRAM_OUT, WI, WORD, FREE}, 0},
    {"SRAM to ADC DIV", {SRAM_IN, ADDRESS(&adc_hw->div), RI, WORD, FREE}, 0},
    {"flash in the cache to SRAM", {ADDRESS(flash_words), SRAM_OUT, WI, WORD, FREE}, 0},
    {"flash to SRAM, cold", {ADDRESS(flash_words), SRAM_OUT, RI | WI, WORD, FREE}, FLASH_COLD},
    {"flash to SRAM, cold, bytes", {ADDRESS(flash_words), SRAM_OUT, RI | WI, BYTE, FREE}, FLASH_COLD},
    {"flash uncached to SRAM", {ADDRESS(flash_words) + FLASH_UNCACHED, SRAM_OUT, RI | WI, WORD, FREE}, 0},
#if PICO_RP2350
    {"SHA256 SUM0 to SRAM", {ADDRESS(&sha256_hw->sum[0]), SRAM_OUT, WI, WORD, FREE}, 0},
    {"SRAM to SHA256 WDATA by its DREQ", {SRAM_IN, ADDRESS(&sha256_hw->wdata), RI, WORD, DREQ_SHA256}, 0},
    {"SRAM to SHA256 WDATA by its DREQ, bytes", {SRAM_IN, ADDRESS(&sha256_hw->wdata), RI, BYTE, DREQ_SHA256}, 0},
    {"HSTX_CTRL CSR to SRAM", {ADDRESS(&hstx_ctrl_hw->csr), SRAM_OUT, WI, WORD, FREE}, 0},
    {"POWMAN STATE to SRAM", {ADDRESS(&powman_hw->state), SRAM_OUT, WI, WORD, FREE}, 0},
    {"boot RAM to SRAM", {0x400e0000, SRAM_OUT, WI, WORD, FREE}, 0},
    {"SRAM to upper SRAM", {SRAM_IN, 0x20060000, RI | WI, WORD, FREE}, 0},
#endif
};
#define CHAIN_TESTS (sizeof chain_tests / sizeof chain_tests[0])
static const uint16_t counts[] = {1, 2, 3, 4, 8, 64, 256};
#define COUNTS (sizeof counts / sizeof counts[0])
static uint32_t chain_cycles[CHAIN_TESTS][COUNTS];
#define UNFINISHED 0xFFFFF
#define REFUSED 0xFFFFE
#if PICO_RP2350
#define BUS_ERRORS (DMA_CH0_CTRL_TRIG_READ_ERROR_BITS | DMA_CH0_CTRL_TRIG_WRITE_ERROR_BITS)
#else
#define BUS_ERRORS DMA_CH0_CTRL_TRIG_AHB_ERROR_BITS
#endif

static void run_chain_tests(void)
{
    start_mask = 1u << TEST_A;
    for (unsigned t = 0; CHAIN_TESTS > t; ++t)
        for (unsigned n = 0; COUNTS > n; ++n)
        {
            STAGE(0x1000 + 16 * t + n);
            set_up();
            state_machine(chain_tests[t].needs);
#if PICO_RP2350
            sha256_hw->csr = SHA256_CSR_RESET | SHA256_CSR_START_BITS;
#endif
            prepare(TEST_A, &chain_tests[t].transfer, counts[n], STAMP_A);
            bool finished = go(chain_tests[t].needs, 64 >= counts[n] ? 4000 : 13000);
            chain_cycles[t][n] = finished ? (stamps[2] - stamps[0]) & 0xFFFF : UNFINISHED;
            if (0 != (dma_hw->ch[TEST_A].al1_ctrl & BUS_ERRORS))
            {
                chain_cycles[t][n] = REFUSED;
                dma_hw->ch[TEST_A].al1_ctrl = DMA_CH0_CTRL_TRIG_READ_ERROR_BITS | DMA_CH0_CTRL_TRIG_WRITE_ERROR_BITS;
            }
        }
    state_machine(0);
}

struct pair_test { const char *name; struct transfer a, b; };
static const struct pair_test pair_tests[] = {
    {"SRAM to SRAM, SRAM to SRAM", {SRAM_IN, SRAM_OUT, RI | WI, WORD, FREE}, {SRAM_IN + 2048, SRAM_OUT + 2048, RI | WI, WORD, FREE}},
    {"SRAM to SRAM, SYSINFO to SRAM", {SRAM_IN, SRAM_OUT, RI | WI, WORD, FREE}, {ADDRESS(&sysinfo_hw->chip_id), SRAM_OUT + 2048, WI, WORD, FREE}},
    {"SRAM to SRAM, SRAM to PWM CC2", {SRAM_IN, SRAM_OUT, RI | WI, WORD, FREE}, {SRAM_IN + 2048, PWM_CC2, RI, WORD, FREE}},
    {"SYSINFO to SRAM, SRAM to PWM CC2", {ADDRESS(&sysinfo_hw->chip_id), SRAM_OUT, WI, WORD, FREE}, {SRAM_IN, PWM_CC2, RI, WORD, FREE}},
    {"SYSINFO to SRAM, SYSINFO to SRAM", {ADDRESS(&sysinfo_hw->chip_id), SRAM_OUT, WI, WORD, FREE}, {ADDRESS(&sysinfo_hw->chip_id), SRAM_OUT + 2048, WI, WORD, FREE}},
    {"SRAM to PWM CC2, SRAM to PWM CC", {SRAM_IN, PWM_CC2, RI, WORD, FREE}, {SRAM_IN + 2048, PWM_CC, RI, WORD, FREE}},
    {"SRAM to SRAM high, SRAM to SRAM", {SRAM_IN, SRAM_OUT, RI | WI | HIGH, WORD, FREE}, {SRAM_IN + 2048, SRAM_OUT + 2048, RI | WI, WORD, FREE}},
    {"SRAM to SRAM, SRAM to SRAM high", {SRAM_IN, SRAM_OUT, RI | WI, WORD, FREE}, {SRAM_IN + 2048, SRAM_OUT + 2048, RI | WI | HIGH, WORD, FREE}},
    {"SRAM to SRAM, SRAM to PIO CLKDIV", {SRAM_IN, SRAM_OUT, RI | WI, WORD, FREE}, {SRAM_IN + 2048, ADDRESS(&pio0->sm[1].clkdiv), RI, WORD, FREE}},
};
#define PAIR_TESTS (sizeof pair_tests / sizeof pair_tests[0])
static uint32_t pair_cycles[PAIR_TESTS][2];

static void run_pair_tests(void)
{
    start_mask = 1u << TEST_A | 1u << TEST_B;
    for (unsigned t = 0; PAIR_TESTS > t; ++t)
    {
        STAGE(0x2000 + t);
        set_up();
        prepare(TEST_A, &pair_tests[t].a, 256, STAMP_A);
        prepare(TEST_B, &pair_tests[t].b, 256, STAMP_B);
        bool finished = go(0, 4000);
        pair_cycles[t][0] = finished ? (stamps[2] - stamps[0]) & 0xFFFF : UNFINISHED;
        pair_cycles[t][1] = finished ? (stamps[3] - stamps[0]) & 0xFFFF : UNFINISHED;
    }
}

struct trace_test { const char *name; uint32_t pacing; uint8_t dreq; };
static const struct trace_test trace_tests[] = {
    {"free", 0, FREE},
    {"timer 1/1", 0x00010001, DREQ_DMA_TIMER0},
    {"timer 1/2", 0x00010002, DREQ_DMA_TIMER0},
    {"timer 1/3", 0x00010003, DREQ_DMA_TIMER0},
    {"timer 1/4", 0x00010004, DREQ_DMA_TIMER0},
    {"timer 1/5", 0x00010005, DREQ_DMA_TIMER0},
    {"timer 1/20", 0x00010014, DREQ_DMA_TIMER0},
    {"timer 2/41", 0x00020029, DREQ_DMA_TIMER0},
};
#define TRACE_TESTS (sizeof trace_tests / sizeof trace_tests[0])
#define TRACE_LENGTH 16
static uint16_t traces[TRACE_TESTS][TRACE_LENGTH];

static void run_trace_tests(void)
{
    start_mask = 1u << TEST_A;
    for (unsigned t = 0; TRACE_TESTS > t; ++t)
    {
        STAGE(0x3000 + t);
        set_up();
        dma_hw->timer[0] = trace_tests[t].pacing;
        struct transfer transfer = {ADDRESS(&pwm_hw->slice[0].ctr), SRAM_OUT, WI, WORD, trace_tests[t].dreq};
        prepare(TEST_A, &transfer, TRACE_LENGTH, STAMP_A);
        go(0, 4000);
        for (int i = 0; TRACE_LENGTH > i; ++i) traces[t][i] = (uint16_t)(target[i] - target[0]);
    }
    dma_hw->timer[0] = 0;
}

typedef uint32_t (*core_run)(uint32_t address);
#define CORE_RUN(name, body)                                                                                           \
    uint32_t name(uint32_t address);                                                                                   \
    __asm(".syntax unified\n.section .scratch_x." #name ",\"ax\",%progbits\n.balign 16\n.global " #name                \
          "\n.type " #name ",%function\n.thumb_func\n" #name ":\n"                                                     \
          "push {r4-r6, lr}\nldr r4, =0xe000e018\nmovs r2, #0\nmovs r3, #0\n.balign 8\n"                               \
          "ldr r5, [r4]\n.rept 64\n" body "\n.endr\nldr r6, [r4]\n"                                                    \
          "subs r0, r5, r6\nlsls r0, r0, #8\nlsrs r0, r0, #8\npop {r4-r6, pc}\n.ltorg\n.previous\n")
CORE_RUN(core_loads, "ldr r2, [r0]");
CORE_RUN(core_stores, "str r1, [r0]");
CORE_RUN(core_spaced_loads, "ldr r2, [r0]\nadds r3, #1\nadds r3, #1\nadds r3, #1");

struct core_test { const char *name; core_run run; uint32_t address; };
static const struct core_test core_tests[] = {
    {"64 ldr SRAM bank 0", core_loads, SRAM_IN},
    {"64 str SRAM bank 0", core_stores, SRAM_IN},
    {"64 ldr SRAM bank 0, 3 adds after each", core_spaced_loads, SRAM_IN},
    {"64 ldr SRAM bank 2", core_loads, SRAM_IN + 8},
    {"64 ldr SYSINFO", core_loads, ADDRESS(&sysinfo_hw->chip_id)},
    {"64 str PWM CC2", core_stores, PWM_CC2},
    {"64 ldr PIO0 FSTAT", core_loads, ADDRESS(&pio0->fstat)},
};
#define CORE_TESTS (sizeof core_tests / sizeof core_tests[0])
static const struct chain_test load_tests[] = {
    {"nothing", {0, 0, 0, 0, 0}, 0},
    {"SRAM bank 0 to bank 1", {SRAM_IN, SRAM_OUT + 4, 0, WORD, FREE}, 0},
    {"SRAM bank 1 to bank 0", {SRAM_IN + 4, SRAM_OUT, 0, WORD, FREE}, 0},
    {"SRAM to SRAM, 4 banks", {SRAM_IN, SRAM_OUT, RI | WI, WORD, FREE}, 0},
    {"SYSINFO to SRAM bank 0", {ADDRESS(&sysinfo_hw->chip_id), SRAM_OUT, 0, WORD, FREE}, 0},
    {"SRAM bank 0 to PWM TOP3", {SRAM_IN, PWM_TOP3, 0, WORD, FREE}, 0},
    {"SRAM bank 1 to PIO0 CLKDIV", {SRAM_IN + 4, ADDRESS(&pio0->sm[1].clkdiv), 0, WORD, FREE}, 0},
};
#define LOAD_TESTS (sizeof load_tests / sizeof load_tests[0])
// BUS_PRIORITY: every master alike, the DMA's reads and writes high, core 0 high.
static const uint32_t priorities[] = {0, BUSCTRL_BUS_PRIORITY_DMA_R_BITS | BUSCTRL_BUS_PRIORITY_DMA_W_BITS, BUSCTRL_BUS_PRIORITY_PROC0_BITS};
#define PRIORITIES 3
static uint16_t core_cycles[LOAD_TESTS][CORE_TESTS][PRIORITIES], core_transfers[LOAD_TESTS][CORE_TESTS][PRIORITIES];

static void __noinline __scratch_x("measure_core") measure_core(core_run run, uint32_t address, uint32_t trigger, uint16_t *cycles, uint16_t *transfers)
{
    volatile uint32_t *remaining = &dma_hw->ch[TEST_A].transfer_count;
    dma_hw->multi_channel_trigger = trigger;
    spin(20);
    uint32_t before = *remaining;
    uint32_t taken = run(address);
    uint32_t after = *remaining;
    *cycles = (uint16_t)taken;
    *transfers = (uint16_t)(before - after);
}

static void run_core_tests(void)
{
    for (unsigned load = 0; LOAD_TESTS > load; ++load)
        for (unsigned t = 0; CORE_TESTS > t; ++t)
            for (int p = 0; PRIORITIES > p; ++p)
            {
                STAGE(0x4000 + 0x100 * load + 16 * t + (unsigned)p);
                struct transfer transfer = load_tests[load].transfer;
                if (0 != (transfer.flags & (RI | WI)))
                {
                    // Four words of each side, over and over.
                    dma_channel_config config = dma_channel_get_default_config(TEST_A);
                    channel_config_set_write_increment(&config, true);
                    channel_config_set_ring(&config, false, 4);
                    channel_config_set_chain_to(&config, TEST_A);
                    dma_channel_configure(TEST_A, &config, target, source, 1000000, false);
                }
                else prepare(TEST_A, &transfer, 1000000, TEST_A);
                uint32_t saved = save_and_disable_interrupts();
                busctrl_hw->priority = priorities[p];
                while (0 == busctrl_hw->priority_ack) {}
                core_run run = core_tests[t].run;
                measure_core(run, core_tests[t].address, 0 == load ? 0 : 1u << TEST_A, &core_cycles[load][t][p], &core_transfers[load][t][p]);
                dma_hw->ch[TEST_A].al1_ctrl = 0;
                dma_hw->abort = 1u << TEST_A;
                for (int wait = 0; 100000 > wait && 0 != dma_hw->abort; ++wait) {}
                busctrl_hw->priority = 0;
                restore_interrupts(saved);
            }
}

// After a reset by the watchdog: says where the program hung, then waits in BOOTSEL.
static void report_hang(void)
{
    uint32_t stage = watchdog_hw->scratch[1];
    watchdog_hw->scratch[0] = 0;
    stdio_init_all();
    for (int second = 0; 30 > second; ++second)
    {
        sleep_ms(1000);
        printf("hung in test 0x%lx\n", (unsigned long)stage);
    }
    reset_usb_boot(0, 0);
}

int main(void)
{
    if (MAGIC == watchdog_hw->scratch[0]) report_hang();
    watchdog_hw->scratch[0] = MAGIC;
    STAGE(0);
    watchdog_enable(8000, true);
    stdio_init_all();
    adc_init();
    i2c_init(i2c0, 400000);
    spi_init(spi1, 1000000);
    uart_init(uart0, 115200);
    unreset_block_num_wait_blocking(RESET_PIO0);
    unreset_block_num_wait_blocking(RESET_PWM);
#if PICO_RP2350
    unreset_block_num_wait_blocking(RESET_HSTX);
    unreset_block_num_wait_blocking(RESET_SHA256);
#endif
    pwm_hw->slice[0].top = 0xFFFF;
    pwm_hw->slice[0].div = 1u << PWM_CH0_DIV_INT_LSB;
    pwm_hw->slice[0].csr = PWM_CH0_CSR_EN_BITS;
    systick_hw->csr = 0;
    systick_hw->rvr = 0x00FFFFFF;
    systick_hw->cvr = 0;
    systick_hw->csr = 5;
    for (;;)
    {
        sleep_ms(3000);
        watchdog_update();
        run_chain_tests();
        watchdog_update();
        run_pair_tests();
        run_trace_tests();
        run_core_tests();
        STAGE(0);
        watchdog_update();
        printf("DMA bus, clk_sys %lu Hz\n", (unsigned long)clock_get_hz(clk_sys));
        printf("chain: transfers");
        for (unsigned n = 0; COUNTS > n; ++n) printf(" %u", counts[n]);
        printf("\n");
        for (unsigned t = 0; CHAIN_TESTS > t; ++t)
        {
            printf("chain: %s:", chain_tests[t].name);
            for (unsigned n = 0; COUNTS > n; ++n)
                printf(UNFINISHED == chain_cycles[t][n] ? " unfinished" : REFUSED == chain_cycles[t][n] ? " refused" : " %lu",
                    (unsigned long)chain_cycles[t][n]);
            printf("\n");
            sleep_ms(5);
        }
        for (unsigned t = 0; PAIR_TESTS > t; ++t)
            printf("pair: %s: %lu %lu\n", pair_tests[t].name, (unsigned long)pair_cycles[t][0], (unsigned long)pair_cycles[t][1]);
        for (unsigned t = 0; TRACE_TESTS > t; ++t)
        {
            printf("trace: %s:", trace_tests[t].name);
            for (int i = 0; TRACE_LENGTH > i; ++i) printf(" %u", traces[t][i]);
            printf("\n");
        }
        watchdog_update();
        for (unsigned load = 0; LOAD_TESTS > load; ++load)
            for (unsigned t = 0; CORE_TESTS > t; ++t)
            {
                printf("core: %s, DMA %s:", core_tests[t].name, load_tests[load].name);
                for (int p = 0; PRIORITIES > p; ++p) printf(" %u (%u)", core_cycles[load][t][p], core_transfers[load][t][p]);
                printf("\n");
                sleep_ms(2);
            }
        printf("== end\n");
    }
}
