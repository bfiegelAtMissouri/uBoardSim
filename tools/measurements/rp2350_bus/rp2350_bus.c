// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// GAPS.md RP2350-7, RP2350-15, RP2350-16, and RP-13: the RP2350's stepping and ring oscillator, bus wait states, XIP
// cache, and I2C timing, with nothing wired. Built with pico-sdk (cmake -DPICO_BOARD=pico2_w). Load rp2350_bus.uf2 with
// picotool, open the board's USB serial port, and copy what it prints (every 3 seconds). Everything timed runs from SRAM
// with interrupts off, on SysTick at the processor clock, except where a line says otherwise.
//   chip:   the boot ROM's stepping byte, CHIP_ID, the ring oscillator's registers as the program found them, and
//           ROSC_CLKSRC's frequency for several divisors;
//   bus:    a run of 32 copies of an access, in cycles, less the empty run's time;
//   xip:    reads of flash through the cached and uncached windows for three QMI clock divisors, with CTR_HIT and CTR_ACC;
//   cache:  what maintenance, pinning, writes, and disabling the cache do, seen in the counters and the data;
//   stream: the cycles until each word of a streaming read is in the FIFO;
//   i2c:    a one-byte write to the absent address 0x7F, whose SCL and SDA the pads' pull-ups raise: the cycles from
//           the write to IC_DATA_CMD to TX_ABRT and to STOP_DET, the edges GPIO_IN shows, and pico-sdk's
//           i2c_write_timeout_us cold and warm.

#include <stdio.h>
#include "pico/stdlib.h"
#include "hardware/clocks.h"
#include "hardware/i2c.h"
#include "hardware/spi.h"
#include "hardware/adc.h"
#include "hardware/resets.h"
#include "hardware/sync.h"
#include "hardware/watchdog.h"
#include "hardware/structs/qmi.h"
#include "hardware/structs/rosc.h"
#include "hardware/structs/sio.h"
#include "hardware/structs/systick.h"
#include "hardware/structs/xip_ctrl.h"

// The test under way, kept through a reset by the watchdog and printed after it.
#define STAGE(test) (watchdog_hw->scratch[1] = (test))

typedef uint32_t (*timed_run)(uint32_t address, uint32_t other);

#define RUN(name, count, body)                                                                                         \
    uint32_t name(uint32_t address, uint32_t other);                                                                   \
    __asm(".syntax unified\n.section .time_critical." #name ",\"ax\",%progbits\n.balign 16\n.global " #name            \
          "\n.type " #name ",%function\n.thumb_func\n" #name ":\n"                                                     \
          "push {r4-r7, lr}\nldr r4, =0xe000e018\nmovs r2, #0\nmovs r3, #0\n.balign 8\n"                               \
          "ldr.w r5, [r4]\n.rept " #count "\n" body "\n.endr\nldr.w r6, [r4]\n"                                        \
          "subs r0, r5, r6\nlsls r0, r0, #8\nlsrs r0, r0, #8\npop {r4-r7, pc}\n.ltorg\n.previous\n")

RUN(run_empty, 0, "nop");
RUN(run_ldr, 32, "ldr r2, [r0]");
RUN(run_str, 32, "str r1, [r0]");
RUN(run_str_add3, 32, "str r1, [r0]\nadds r3, #1\nadds r3, #1\nadds r3, #1");
RUN(run_ldr_add1, 32, "ldr r2, [r0]\nadds r3, #1");
RUN(run_one, 1, "ldr r2, [r0]");
RUN(run_half, 1, "ldrh r2, [r0]");
RUN(run_ldrd, 1, "ldrd r2, r3, [r0]");
RUN(run_two, 1, "ldr r2, [r0]\nldr r3, [r0, #4]");
RUN(run_two_far, 1, "ldr r2, [r0]\nldr r3, [r0, #8]");
RUN(run_two_far_add40, 1, "ldr r2, [r0]\n.rept 40\nadds r3, #1\n.endr\nldr r3, [r0, #8]");
RUN(run_two_far_add400, 1, "ldr r2, [r0]\n.rept 400\nadds r3, #1\n.endr\nldr r3, [r0, #8]");
RUN(run_seq8, 1, "ldr r2, [r0]\nldr r2, [r0, #4]\nldr r2, [r0, #8]\nldr r2, [r0, #12]\n"
                 "ldr r2, [r0, #16]\nldr r2, [r0, #20]\nldr r2, [r0, #24]\nldr r2, [r0, #28]");
RUN(run_store, 1, "str r1, [r0]");

#define FLASH_RUN(name, body)                                                                                          \
    uint32_t name(uint32_t address, uint32_t other);                                                                   \
    __asm(".syntax unified\n.section .text." #name ",\"ax\",%progbits\n.balign 1024\n.global " #name                   \
          "\n.type " #name ",%function\n.thumb_func\n" #name ":\n"                                                     \
          "push {r4-r7, lr}\nldr r4, =0xe000e018\nb 9f\n.ltorg\n.balign 16\n9: nop\nnop\nnop\nnop\nnop\nnop\n"          \
          "ldr.w r5, [r4]\n" body                                                                                      \
          "\nldr.w r6, [r4]\n"                                                                                         \
          "subs r0, r5, r6\nlsls r0, r0, #8\nlsrs r0, r0, #8\npop {r4-r7, pc}\n.previous\n")
FLASH_RUN(flash_adds64, ".rept 64\nadds r3, #1\n.endr");
FLASH_RUN(flash_adds128, ".rept 128\nadds r3, #1\n.endr");
FLASH_RUN(flash_addw64, ".rept 64\nadd.w r3, r3, #1\n.endr");

static uint32_t word_sram[8];
static const uint32_t flash_words[4096] __attribute__((aligned(16384))) = {0x11111111, 0x22222222, 0x33333333, 0x44444444};
static uint32_t empty_cycles;

struct bus_test { const char *name; timed_run run; uint32_t address, other, cycles; };
static struct bus_test bus_tests[] = {
    {"ldr SRAM", run_ldr, (uint32_t)word_sram, 0, 0},
    {"str SRAM", run_str, (uint32_t)word_sram, 0, 0},
    {"ldr ROM", run_ldr, 0x10, 0, 0},
    {"ldr boot RAM", run_ldr, 0x400e0000, 0, 0},
    {"ldr SIO GPIO_IN", run_ldr, 0xd0000004, 0, 0},
    {"ldr XIP hit", run_ldr, (uint32_t)flash_words, 0, 0},
    {"ldr SYSINFO", run_ldr, 0x40000000, 0, 0},
    {"ldr SYSCFG", run_ldr, 0x40008000, 0, 0},
    {"ldr CLOCKS", run_ldr, 0x40010078, 0, 0},
    {"ldr PSM DONE", run_ldr, 0x4001800c, 0, 0},
    {"ldr RESETS", run_ldr, 0x40020008, 0, 0},
    {"ldr IO_BANK0", run_ldr, 0x40028004, 0, 0},
    {"ldr PADS_BANK0", run_ldr, 0x40038004, 0, 0},
    {"ldr XOSC STATUS", run_ldr, 0x40048004, 0, 0},
    {"ldr PLL_SYS CS", run_ldr, 0x40050000, 0, 0},
    {"ldr ACCESSCTRL", run_ldr, 0x40060000, 0, 0},
    {"ldr BUSCTRL", run_ldr, 0x40068000, 0, 0},
    {"ldr UART0 FR", run_ldr, 0x40070018, 0, 0},
    {"str UART0 IBRD", run_str, 0x40070024, 1, 0},
    {"set UART0 IBRD", run_str, 0x40072024, 1, 0},
    {"ldr SPI0 SR", run_ldr, 0x4008000c, 0, 0},
    {"str SPI0 CPSR", run_str, 0x40080010, 2, 0},
    {"set SPI0 CPSR", run_str, 0x40082010, 2, 0},
    {"ldr I2C0 STATUS", run_ldr, 0x40090070, 0, 0},
    {"ldr I2C0 RAW_INTR_STAT", run_ldr, 0x40090034, 0, 0},
    {"str I2C0 INTR_MASK", run_str, 0x40090030, 0, 0},
    {"set I2C0 INTR_MASK", run_str, 0x40092030, 0, 0},
    {"ldr ADC CS", run_ldr, 0x400a0000, 0, 0},
    {"str ADC DIV", run_str, 0x400a0010, 0, 0},
    {"ldr PWM CC", run_ldr, 0x400a800c, 0, 0},
    {"str PWM CC", run_str, 0x400a800c, 0, 0},
    {"set PWM CC", run_str, 0x400aa00c, 0, 0},
    {"ldr TIMER0 TIMERAWL", run_ldr, 0x400b0028, 0, 0},
    {"ldr HSTX_CTRL CSR", run_ldr, 0x400c0000, 0, 0},
    {"str HSTX_CTRL BIT0", run_str, 0x400c0004, 0, 0},
    {"ldr XIP_CTRL STAT", run_ldr, 0x400c8008, 0, 0},
    {"ldr QMI M0_TIMING", run_ldr, 0x400d000c, 0, 0},
    {"ldr WATCHDOG SCRATCH0", run_ldr, 0x400d800c, 0, 0},
    {"str WATCHDOG SCRATCH0", run_str, 0x400d800c, 0, 0},
    {"set WATCHDOG SCRATCH0", run_str, 0x400da00c, 0, 0},
    {"ldr ROSC STATUS", run_ldr, 0x400e801c, 0, 0},
    {"ldr TRNG VERSION", run_ldr, 0x400f01c0, 0, 0},
    {"ldr SHA256 CSR", run_ldr, 0x400f8000, 0, 0},
    {"ldr POWMAN STATE", run_ldr, 0x40100038, 0, 0},
    {"ldr TICKS", run_ldr, 0x40108000, 0, 0},
    {"ldr OTP CTRL", run_ldr, 0x40120164, 0, 0},
    {"ldr OTP_DATA row 0", run_ldr, 0x40130000, 0, 0},
    {"ldr GLITCH_DETECTOR ARM", run_ldr, 0x40158000, 0, 0},
    {"ldr DMA CH11 READ_ADDR", run_ldr, 0x500002c0, 0, 0},
    {"str DMA CH11 READ_ADDR", run_str, 0x500002c0, 0, 0},
    {"ldr USB RAM", run_ldr, 0x50100f00, 0, 0},
    {"str USB RAM", run_str, 0x50100f00, 0, 0},
    {"ldr USB SIE_STATUS", run_ldr, 0x50110050, 0, 0},
    {"ldr PIO0 FSTAT", run_ldr, 0x50200004, 0, 0},
    {"str PIO0 SM0_CLKDIV", run_str, 0x502000c8, 0x10000, 0},
    {"ldr HSTX_FIFO STAT", run_ldr, 0x50600000, 0, 0},
    {"ldr SCRATCH0; adds", run_ldr_add1, 0x400d800c, 0, 0},
    {"str SCRATCH0; adds; adds; adds", run_str_add3, 0x400d800c, 0, 0},
    {"str SRAM; adds; adds; adds", run_str_add3, (uint32_t)word_sram, 0, 0},
};
#define BUS_TESTS (sizeof bus_tests / sizeof bus_tests[0])

static void __no_inline_not_in_flash_func(run_bus_tests)(void)
{
    (void)*(volatile uint32_t *)flash_words;
    empty_cycles = run_empty(0, 0);
    empty_cycles = run_empty(0, 0);
    for (unsigned t = 0; BUS_TESTS > t; ++t)
    {
        STAGE(0x100 + t);
        bus_tests[t].run(bus_tests[t].address, bus_tests[t].other);
        bus_tests[t].cycles = bus_tests[t].run(bus_tests[t].address, bus_tests[t].other) - empty_cycles;
    }
}

enum { INVALIDATE_WAY = 0, CLEAN_WAY = 1, INVALIDATE_ADDRESS = 2, CLEAN_ADDRESS = 3, PIN = 7 };
static inline void maintain(uint32_t offset, uint32_t operation)
{
    *(volatile uint8_t *)(0x18000000 + (offset & ~7u) + operation) = 0;
}
static void __no_inline_not_in_flash_func(invalidate_all)(void)
{
    for (uint32_t line = 0; 0x4000 > line; line += 8) maintain(line, INVALIDATE_WAY);
    __dsb();
}

struct xip_test { const char *name; timed_run run; uint32_t offset, window; bool invalidate; uint32_t cycles[3], hit, acc; };
static struct xip_test xip_tests[] = {
    {"uncached word", run_one, 0, 0x04000000, false, {0}, 0, 0},
    {"uncached word at +4", run_one, 4, 0x04000000, false, {0}, 0, 0},
    {"uncached halfword", run_half, 0, 0x04000000, false, {0}, 0, 0},
    {"uncached ldrd", run_ldrd, 0, 0x04000000, false, {0}, 0, 0},
    {"uncached 2 words of a line", run_two, 0, 0x04000000, false, {0}, 0, 0},
    {"uncached 2 words of 2 lines", run_two_far, 0, 0x04000000, false, {0}, 0, 0},
    {"uncached 8 words", run_seq8, 0, 0x04000000, false, {0}, 0, 0},
    {"miss 1 word", run_one, 0, 0, true, {0}, 0, 0},
    {"miss 1 word at +4", run_one, 4, 0, true, {0}, 0, 0},
    {"miss ldrd", run_ldrd, 0, 0, true, {0}, 0, 0},
    {"miss, the line's other word", run_two, 0, 0, true, {0}, 0, 0},
    {"miss, the next line", run_two_far, 0, 0, true, {0}, 0, 0},
    {"miss, 40 adds, the next line", run_two_far_add40, 0, 0, true, {0}, 0, 0},
    {"miss, 400 adds, the next line", run_two_far_add400, 0, 0, true, {0}, 0, 0},
    {"miss 8 words (4 lines)", run_seq8, 0, 0, true, {0}, 0, 0},
    {"hit 1 word", run_one, 0, 0, false, {0}, 0, 0},
    {"hit 8 words", run_seq8, 0, 0, false, {0}, 0, 0},
    {"store to a missing line", run_store, 0, 0, true, {0}, 0, 0},
    {"64 adds in flash, cold", flash_adds64, 0, 0, true, {0}, 0, 0},
    {"64 adds in flash, warm", flash_adds64, 0, 0, false, {0}, 0, 0},
    {"128 adds in flash, cold", flash_adds128, 0, 0, true, {0}, 0, 0},
    {"128 adds in flash, warm", flash_adds128, 0, 0, false, {0}, 0, 0},
    {"64 add.w in flash, cold", flash_addw64, 0, 0, true, {0}, 0, 0},
    {"64 add.w in flash, warm", flash_addw64, 0, 0, false, {0}, 0, 0},
};
#define XIP_TESTS (sizeof xip_tests / sizeof xip_tests[0])
static uint32_t timing[3], rfmt, rcmd, xip_control;

static void __no_inline_not_in_flash_func(set_timing)(uint32_t value)
{
    qmi_hw->m[0].timing = value;
    __dsb();
    (void)*(volatile uint32_t *)(0x14000000 + 0x40000);
}

static void __no_inline_not_in_flash_func(run_xip_tests)(void)
{
    uint32_t boot_timing = qmi_hw->m[0].timing;
    rfmt = qmi_hw->m[0].rfmt;
    rcmd = qmi_hw->m[0].rcmd;
    xip_control = xip_ctrl_hw->ctrl;
    for (int pass = 0; 3 > pass; ++pass)
    {
        timing[pass] = (boot_timing & ~0xFFu) | ((boot_timing & 0xFF) + (uint32_t)pass);
        set_timing(timing[pass]);
        for (unsigned t = 0; XIP_TESTS > t; ++t)
        {
            struct xip_test *test = &xip_tests[t];
            STAGE(0x200 + t);
            if (test->invalidate) invalidate_all();
            else if (0 == test->window) test->run((uint32_t)flash_words, 0);
            // A read elsewhere, then a wait, so that no test follows its own line on the flash's bus.
            (void)*(volatile uint32_t *)(0x14000000 + 0x40000);
            busy_wait_at_least_cycles(1000);
            xip_ctrl_hw->ctr_hit = 0;
            xip_ctrl_hw->ctr_acc = 0;
            test->cycles[pass] = test->run((uint32_t)flash_words + test->window + test->offset, 0) - empty_cycles;
            test->hit = xip_ctrl_hw->ctr_hit;
            test->acc = xip_ctrl_hw->ctr_acc;
        }
    }
    set_timing(boot_timing);
}

struct note { const char *name; uint32_t value; };
static struct note notes[48];
static unsigned note_count;
static void __no_inline_not_in_flash_func(note)(const char *name, uint32_t value)
{
    STAGE(0x300 + note_count);
    notes[note_count].name = name;
    notes[note_count++].value = value;
}

static void __no_inline_not_in_flash_func(clear_counters)(void)
{
    xip_ctrl_hw->ctr_hit = 0;
    xip_ctrl_hw->ctr_acc = 0;
}

// CTR_HIT in bits 16 up and CTR_ACC in bits 0 to 15.
static uint32_t __no_inline_not_in_flash_func(counters)(void)
{
    uint32_t hit = xip_ctrl_hw->ctr_hit;
    return hit << 16 | xip_ctrl_hw->ctr_acc;
}

#define READ(address) (*(volatile uint32_t *)(address))
#define TRIALS 1000

static void __no_inline_not_in_flash_func(run_cache_tests)(void)
{
    const uint32_t a = (uint32_t)flash_words, b = a + 0x2000, offset = a & 0x03FFFFFF;
    const uint32_t pinned = 0x13FFC000 + (a & 0x1FF8), pinned_offset = pinned & 0x03FFFFFF;
    uint32_t other_line = 0;
    note_count = 0;
    uint32_t lost = 0;
    for (int i = 0; TRIALS > i; ++i)
    {
        maintain(offset, INVALIDATE_WAY);
        maintain(offset + 0x2000, INVALIDATE_WAY);
        (void)READ(a);
        (void)READ(b);
        clear_counters();
        (void)READ(a);
        if (0 == xip_ctrl_hw->ctr_hit) ++lost;
    }
    note("A, B, A of an empty set: A lost, of 1000", lost);
    lost = 0;
    for (int i = 0; TRIALS > i; ++i)
    {
        (void)READ(a);
        (void)READ(b);
        clear_counters();
        (void)READ(a);
        if (0 == xip_ctrl_hw->ctr_hit) ++lost;
    }
    note("A, B, A of a full set: A lost, of 1000", lost);

    invalidate_all();
    clear_counters();
    maintain(offset, INVALIDATE_ADDRESS);
    note("counters after a maintenance write", counters());
    (void)READ(a);
    maintain(offset, CLEAN_ADDRESS);
    clear_counters();
    (void)READ(a);
    note("read after clean by address", counters());
    maintain(offset, CLEAN_WAY);
    maintain(offset + 0x2000, CLEAN_WAY);
    clear_counters();
    (void)READ(a);
    note("read after clean by set/way of both ways", counters());
    maintain(offset + 0x4000, INVALIDATE_ADDRESS);
    clear_counters();
    (void)READ(a);
    note("read after invalidate by another address of the set", counters());
    maintain(offset, INVALIDATE_ADDRESS);
    clear_counters();
    (void)READ(a);
    note("read after invalidate by address", counters());
    maintain(offset, INVALIDATE_WAY);
    maintain(offset + 0x2000, INVALIDATE_WAY);
    clear_counters();
    (void)READ(a);
    note("read after invalidate by set/way of both ways", counters());

    // A write to the flash's window, which CTRL.WRITABLE_M0 leaves read-only.
    invalidate_all();
    clear_counters();
    *(volatile uint32_t *)a = 0x55555555;
    note("write to a missing line", counters());
    clear_counters();
    note("read after it", READ(a));
    note("counters of that read", counters());
    clear_counters();
    *(volatile uint32_t *)a = 0x55555555;
    note("write to a present line", counters());
    note("read after it", READ(a));
    clear_counters();
    *(volatile uint32_t *)(a + 0x04000000) = 0x55555555;
    note("write to the uncached window", counters());

    // Pinning a line outside the QMI's windows, in way 0 or 1 as bit 13 of its address says.
    invalidate_all();
    maintain(pinned_offset, PIN);
    clear_counters();
    READ(pinned) = 0x12345678;
    READ(pinned + 4) = 0x9ABCDEF0;
    note("two writes to a pinned line", counters());
    note("its first word", READ(pinned));
    note("its second word", READ(pinned + 4));
    lost = 0;
    for (uint32_t i = 0; 128 > i; ++i) (void)READ(0x10000000 + (a & 0x1FF8) + 0x2000 * i);
    clear_counters();
    note("its first word after 128 other lines of the set", READ(pinned));
    note("counters of that read", counters());
    clear_counters();
    for (int i = 0; TRIALS > i; ++i)
    {
        maintain((a & 0x1FF8) + ((pinned_offset ^ 0x2000) & 0x2000), INVALIDATE_WAY);
        (void)READ(a);
        clear_counters();
        (void)READ(a);
        if (0 == xip_ctrl_hw->ctr_hit) ++lost;
    }
    note("A, A with the set's other line pinned: second A missed, of 1000", lost);
    maintain(pinned_offset, CLEAN_ADDRESS);
    note("the pinned word after a clean", READ(pinned));
    xip_ctrl_hw->ctrl = xip_control & ~XIP_CTRL_EN_SECURE_BITS;
    clear_counters();
    (void)READ(a);
    (void)READ(a);
    note("two reads with EN_SECURE clear", counters());
    xip_ctrl_hw->ctrl = xip_control;
    note("the pinned word after that", READ(pinned));
    maintain(pinned_offset, INVALIDATE_ADDRESS);
    invalidate_all();
    // Pinning a line that holds flash: the cache's data memory keeps what it held.
    (void)READ(a);
    (void)READ(a + 4);
    maintain(offset, PIN);
    clear_counters();
    note("a pinned flash line's word", READ(a));
    note("counters of that read", counters());
    READ(a) = 0x0BADF00D;
    note("the word after a write to it", READ(a));
    note("the uncached word", READ(a + 0x04000000));
    maintain(offset, INVALIDATE_ADDRESS);
    note("the word after an invalidate", READ(a));
    other_line = xip_ctrl_hw->stat;
    note("XIP_CTRL STAT", other_line);
    invalidate_all();
}

#define STREAM_WORDS 16
static uint32_t stream_cycles[STREAM_WORDS];
static void __no_inline_not_in_flash_func(run_stream_test)(void)
{
    STAGE(0x400);
    while (0 == (xip_ctrl_hw->stat & XIP_STAT_FIFO_EMPTY_BITS)) (void)xip_ctrl_hw->stream_fifo;
    busy_wait_at_least_cycles(1000);
    xip_ctrl_hw->stream_addr = (uint32_t)flash_words;
    uint32_t start = systick_hw->cvr;
    xip_ctrl_hw->stream_ctr = STREAM_WORDS;
    for (int i = 0; STREAM_WORDS > i; ++i)
    {
        while (0 != (xip_ctrl_hw->stat & XIP_STAT_FIFO_EMPTY_BITS)) {}
        stream_cycles[i] = (start - systick_hw->cvr) & 0xFFFFFF;
        (void)xip_ctrl_hw->stream_fifo;
    }
}

#define SAMPLES 6000
static uint8_t samples[SAMPLES];
#define SDA 8
#define SCL 9
struct i2c_test { uint32_t hcnt, lcnt, spklen, abort, stop, sample_cycles; };
static struct i2c_test i2c_tests[] = {
    {500, 750, 46, 0, 0, 0}, {126, 187, 11, 0, 0, 0}, {126, 187, 11, 0, 0, 0}, {300, 400, 11, 0, 0, 0},
    {400, 400, 11, 0, 0, 0}, {300, 500, 11, 0, 0, 0}, {300, 400, 1, 0, 0, 0}, {300, 400, 60, 0, 0, 0},
};
#define I2C_TESTS (sizeof i2c_tests / sizeof i2c_tests[0])
#define MAX_EDGES 40
static struct { uint16_t at; uint8_t level; } edges[I2C_TESTS][MAX_EDGES];
static int edge_count[I2C_TESTS];

static void __no_inline_not_in_flash_func(start_write)(const struct i2c_test *test)
{
    i2c_hw_t *hw = i2c0_hw;
    hw->enable = 0;
    hw->fs_scl_hcnt = test->hcnt;
    hw->fs_scl_lcnt = test->lcnt;
    hw->fs_spklen = test->spklen;
    hw->tar = 0x7F;
    hw->enable = 1;
    (void)hw->clr_intr;
    (void)hw->clr_tx_abrt;
    (void)hw->clr_stop_det;
}

static void __no_inline_not_in_flash_func(run_i2c_tests)(void)
{
    i2c_hw_t *hw = i2c0_hw;
    for (unsigned t = 0; I2C_TESTS > t; ++t)
    {
        struct i2c_test *test = &i2c_tests[t];
        STAGE(0x500 + t);
        busy_wait_at_least_cycles(30000);
        start_write(test);
        busy_wait_at_least_cycles(7500);
        uint32_t start = systick_hw->cvr;
        hw->data_cmd = 0x200;
        while (0 == (hw->raw_intr_stat & 0x40)) {}
        test->abort = (start - systick_hw->cvr) & 0xFFFFFF;
        while (0 == (hw->raw_intr_stat & 0x200)) {}
        test->stop = (start - systick_hw->cvr) & 0xFFFFFF;
        busy_wait_at_least_cycles(30000);
        start_write(test);
        busy_wait_at_least_cycles(7500);
        uint8_t *at = samples, *end = samples + SAMPLES;
        start = systick_hw->cvr;
        hw->data_cmd = 0x200;
        __asm volatile(
            ".syntax unified\n1: ldr r3, [%[in]]\n"
            "lsrs r3, r3, #8\n"
            "strb r3, [%[at]]\n"
            "adds %[at], #1\n"
            "cmp %[at], %[end]\n"
            "bne 1b\n" : [at] "+l"(at) : [in] "l"(0xd0000004), [end] "l"(end) : "r3", "cc", "memory");
        test->sample_cycles = (start - systick_hw->cvr) & 0xFFFFFF;
        uint8_t last = 3;
        int n = 0;
        for (int i = 0; SAMPLES > i && MAX_EDGES > n; ++i)
        {
            uint8_t level = samples[i] & 3;
            if (level == last) continue;
            edges[t][n].at = (uint16_t)i;
            edges[t][n].level = level;
            ++n;
            last = level;
        }
        edge_count[t] = n;
    }
}

static uint32_t sdk_write[2][2];
static uint32_t rosc_start[5], rosc_khz[6];
static const uint32_t divisors[6] = {8, 4, 2, 16, 32, 0};

int main(void)
{
    uint32_t last_stage = watchdog_hw->scratch[1];
    rosc_start[0] = rosc_hw->ctrl;
    rosc_start[1] = rosc_hw->freqa;
    rosc_start[2] = rosc_hw->freqb;
    rosc_start[3] = rosc_hw->div;
    rosc_start[4] = rosc_hw->status;
    stdio_init_all();
    i2c_init(i2c0, 400000);
    spi_init(spi0, 1000000);
    adc_init();
    gpio_set_function(SDA, GPIO_FUNC_I2C);
    gpio_set_function(SCL, GPIO_FUNC_I2C);
    gpio_pull_up(SDA);
    gpio_pull_up(SCL);
    unreset_block_num_wait_blocking(RESET_UART0);
    unreset_block_num_wait_blocking(RESET_PWM);
    unreset_block_num_wait_blocking(RESET_HSTX);
    unreset_block_num_wait_blocking(RESET_SHA256);
    unreset_block_num_wait_blocking(RESET_TRNG);
    for (int i = 0; 6 > i; ++i)
    {
        rosc_hw->div = 0xAA00 + divisors[i];
        sleep_ms(2);
        rosc_khz[i] = frequency_count_khz(CLOCKS_FC0_SRC_VALUE_ROSC_CLKSRC);
    }
    rosc_hw->div = rosc_start[3];
    watchdog_enable(8000, true);
    for (;;)
    {
        sleep_ms(3000);
        watchdog_update();
        printf("last test before the reset: 0x%lx\n", (unsigned long)last_stage);
        sleep_ms(100);
        systick_hw->csr = 0;
        systick_hw->rvr = 0x00FFFFFF;
        systick_hw->cvr = 0;
        systick_hw->csr = 5;
        uint32_t saved = save_and_disable_interrupts();
        run_bus_tests();
        run_xip_tests();
        run_cache_tests();
        run_stream_test();
        run_i2c_tests();
        for (int speed = 0; 2 > speed; ++speed)
        {
            uint8_t byte = 0;
            i2c_init(i2c0, 0 == speed ? 100000 : 400000);
            busy_wait_at_least_cycles(30000);
            for (int run = 0; 2 > run; ++run)
            {
                STAGE(0x600 + 16 * speed + run);
                if (0 == run) invalidate_all();
                uint32_t start = systick_hw->cvr;
                i2c_write_timeout_us(i2c0, 0x55, &byte, 1, false, 5000);
                sdk_write[speed][run] = (start - systick_hw->cvr) & 0xFFFFFF;
                busy_wait_at_least_cycles(30000);
            }
        }
        restore_interrupts(saved);
        STAGE(0);
        last_stage = 0;
        watchdog_update();
        printf("RP2350 bus, clk_sys %lu Hz, empty run %lu cycles\n", (unsigned long)clock_get_hz(clk_sys),
            (unsigned long)empty_cycles);
        printf("chip: ROM byte 0x13 %u, CHIP_ID 0x%08lx, ROSC at start CTRL 0x%08lx FREQA 0x%08lx FREQB 0x%08lx DIV 0x%08lx "
            "STATUS 0x%08lx\n", *(volatile uint8_t *)0x13, (unsigned long)*(volatile uint32_t *)0x40000000,
            (unsigned long)rosc_start[0], (unsigned long)rosc_start[1], (unsigned long)rosc_start[2],
            (unsigned long)rosc_start[3], (unsigned long)rosc_start[4]);
        for (int i = 0; 6 > i; ++i)
            printf("chip: ROSC DIV %lu: %lu kHz\n", (unsigned long)divisors[i], (unsigned long)rosc_khz[i]);
        for (unsigned t = 0; BUS_TESTS > t; ++t)
            printf("bus: 32 of %s: %lu\n", bus_tests[t].name, (unsigned long)bus_tests[t].cycles);
        printf("xip: M0_TIMING 0x%08lx M0_RFMT 0x%08lx M0_RCMD 0x%08lx CTRL 0x%08lx\n", (unsigned long)timing[0],
            (unsigned long)rfmt, (unsigned long)rcmd, (unsigned long)xip_control);
        for (unsigned t = 0; XIP_TESTS > t; ++t)
            printf("xip: %s: CLKDIV %lu %lu, %lu %lu, %lu %lu cycles (%lu hits of %lu)\n", xip_tests[t].name,
                (unsigned long)(timing[0] & 0xFF), (unsigned long)xip_tests[t].cycles[0],
                (unsigned long)(timing[1] & 0xFF), (unsigned long)xip_tests[t].cycles[1],
                (unsigned long)(timing[2] & 0xFF), (unsigned long)xip_tests[t].cycles[2],
                (unsigned long)xip_tests[t].hit, (unsigned long)xip_tests[t].acc);
        for (unsigned n = 0; note_count > n; ++n)
            printf("cache: %s: 0x%08lx (%lu)\n", notes[n].name, (unsigned long)notes[n].value, (unsigned long)notes[n].value);
        printf("stream: words at");
        for (int i = 0; STREAM_WORDS > i; ++i) printf(" %lu", (unsigned long)stream_cycles[i]);
        printf("\n");
        watchdog_update();
        for (unsigned t = 0; I2C_TESTS > t; ++t)
        {
            struct i2c_test *test = &i2c_tests[t];
            printf("i2c: HCNT %lu LCNT %lu SPKLEN %lu: TX_ABRT %lu STOP_DET %lu; %d samples in %lu; edges",
                (unsigned long)test->hcnt, (unsigned long)test->lcnt, (unsigned long)test->spklen,
                (unsigned long)test->abort, (unsigned long)test->stop, SAMPLES, (unsigned long)test->sample_cycles);
            for (int e = 0; edge_count[t] > e; ++e)
                printf(" %lu:%c%c", (unsigned long)((uint64_t)edges[t][e].at * test->sample_cycles / SAMPLES),
                    0 != (edges[t][e].level & 2) ? 'C' : 'c', 0 != (edges[t][e].level & 1) ? 'D' : 'd');
            printf("\n");
        }
        printf("i2c: i2c_write_timeout_us 100 kHz cold %lu warm %lu, 400 kHz cold %lu warm %lu\n",
            (unsigned long)sdk_write[0][0], (unsigned long)sdk_write[0][1], (unsigned long)sdk_write[1][0],
            (unsigned long)sdk_write[1][1]);
        printf("== end\n");
    }
}
