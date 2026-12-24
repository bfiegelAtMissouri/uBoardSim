// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// GAPS.md RP-1 and RP-7: the RP2040's bus wait states and its XIP cache's misses, with nothing wired. Built with
// pico-sdk 2.3.1 (PICO_SDK_PATH=<Arduino-Pico 6.5.0>/pico-sdk, cmake -DPICO_BOARD=pico). Load rp_bus.bin with picotool,
// open the board's USB serial port, and copy what it prints (every 3 seconds). Everything timed runs from SRAM with
// interrupts off, on SysTick at the processor clock, except the flash runs.
//   bus:    32 copies of an access, in cycles, less the empty run's time;
//   xip:    reads of flash with the SSI's divider (BAUDR) at the boot's setting, 4, and 6: the cycles, less the empty
//           run's, and CTR_HIT of CTR_ACC;
//   words:  which words of the lines around a word read once are in the cache afterwards (1 a hit, 0 a miss);
//   stream: the cycles until each word of a streaming read is in the FIFO, for the three dividers;
//   both:   core 0's 64 loads or stores while core 1 runs a loop of loads in the same or another SRAM bank.
//
// A watchdog resets a program that hangs. It then prints the test it hung in for 30 seconds and restarts into BOOTSEL.

#include <stdio.h>
#include "pico/stdlib.h"
#include "pico/bootrom.h"
#include "pico/multicore.h"
#include "hardware/adc.h"
#include "hardware/clocks.h"
#include "hardware/i2c.h"
#include "hardware/pwm.h"
#include "hardware/rtc.h"
#include "hardware/spi.h"
#include "hardware/sync.h"
#include "hardware/watchdog.h"
#include "hardware/structs/rosc.h"
#include "hardware/structs/ssi.h"
#include "hardware/structs/systick.h"
#include "hardware/structs/xip_ctrl.h"

#define MAGIC 0x52504255
#define STAGE(test) (watchdog_hw->scratch[1] = (test))

typedef uint32_t (*timed_run)(uint32_t address);

#define RUN_IN(section, name, count, body)                                                                             \
    uint32_t name(uint32_t address);                                                                                   \
    __asm(".syntax unified\n.section " section "." #name ",\"ax\",%progbits\n.balign 64\n.global " #name               \
          "\n.type " #name ",%function\n.thumb_func\n" #name ":\n"                                                     \
          "push {r4-r7, lr}\nldr r4, 8f\nmovs r2, #0\nmovs r3, #0\nmovs r1, #0\nb 9f\n.balign 4\n8: .word 0xe000e018\n"  \
          ".balign 32\n9: nop\nnop\nnop\nnop\nldr r5, [r4]\n.rept " #count "\n" body "\n.endr\nldr r6, [r4]\n"           \
          "subs r0, r5, r6\nlsls r0, r0, #8\nlsrs r0, r0, #8\npop {r4-r7, pc}\n.previous\n")
#define RUN(name, count, body) RUN_IN(".time_critical", name, count, body)
#define FLASH_RUN(name, count, body) RUN_IN(".text", name, count, body)

RUN(run_empty, 0, "nop");
RUN(run_ldr, 32, "ldr r2, [r0]");
RUN(run_str, 32, "str r1, [r0]");
RUN(run_strb, 32, "strb r1, [r0]");
RUN(run_ldr_add1, 32, "ldr r2, [r0]\nadds r3, #1");
RUN(run_str_add3, 32, "str r1, [r0]\nadds r3, #1\nadds r3, #1\nadds r3, #1");
RUN(run_ldr_ldr, 16, "ldr r2, [r0]\nldr r2, [r0]");
RUN(run_one, 1, "ldr r2, [r0]");
RUN(run_byte, 1, "ldrb r2, [r0]");
RUN(run_bytes, 1, "ldrb r2, [r0]\nldrb r2, [r0, #1]\nldrb r2, [r0, #2]\nldrb r2, [r0, #3]");
RUN(run_two, 1, "ldr r2, [r0]\nldr r3, [r0, #4]");
RUN(run_two_back, 1, "ldr r2, [r0, #4]\nldr r3, [r0]");
RUN(run_two_again, 1, "ldr r2, [r0]\nldr r3, [r0, #4]\nldr r2, [r0]\nldr r3, [r0, #4]");
RUN(run_two_add40, 1, "ldr r2, [r0]\n.rept 40\nadds r3, #1\n.endr\nldr r3, [r0, #4]");
RUN(run_two_add400, 1, "ldr r2, [r0]\n.rept 400\nadds r3, #1\n.endr\nldr r3, [r0, #4]");
RUN(run_two_far, 1, "ldr r2, [r0]\nldr r3, [r0, #8]");
RUN(run_two_apart, 1, "ldr r2, [r0]\nldr r3, [r0, #32]");
RUN(run_ldm2, 1, "ldmia r0!, {r2, r3}");
RUN(run_seq8, 1, "ldr r2, [r0]\nldr r2, [r0, #4]\nldr r2, [r0, #8]\nldr r2, [r0, #12]\n"
                 "ldr r2, [r0, #16]\nldr r2, [r0, #20]\nldr r2, [r0, #24]\nldr r2, [r0, #28]");
RUN(run_loads64, 64, "ldr r2, [r0]");
RUN(run_stores64, 64, "str r1, [r0]");
FLASH_RUN(flash_adds2, 2, "adds r3, #1");
FLASH_RUN(flash_adds16, 16, "adds r3, #1");
FLASH_RUN(flash_adds64, 64, "adds r3, #1");
FLASH_RUN(flash_adds128, 128, "adds r3, #1");
FLASH_RUN(flash_loads16, 16, "ldr r2, [r0]\nadds r3, #1");
FLASH_RUN(flash_branches16, 16, "b 1f\n.balign 16\n1: adds r3, #1");
FLASH_RUN(flash_muls16, 16, "ldr r2, [r0]\nldr r2, [r0]\nldr r2, [r0]\nldr r2, [r0]");

static uint32_t word_sram[8] __attribute__((aligned(16)));
static const uint32_t flash_words[4096] __attribute__((aligned(16384))) = {0x11111111, 0x22222222, 0x33333333, 0x44444444};
static uint32_t empty_cycles;

struct bus_test { const char *name; timed_run run; uint32_t address, cycles; };
static struct bus_test bus_tests[] = {
    {"ldr SRAM", run_ldr, (uint32_t)word_sram, 0},
    {"str SRAM", run_str, (uint32_t)word_sram, 0},
    {"ldr ROM", run_ldr, 0x10, 0},
    {"ldr SIO GPIO_IN", run_ldr, 0xd0000004, 0},
    {"str SIO GPIO_OUT_CLR", run_str, 0xd0000018, 0},
    {"ldr XIP hit", run_ldr, (uint32_t)flash_words, 0},
    {"ldr SysTick", run_ldr, 0xe000e018, 0},
    {"ldr XIP_CTRL CTR_HIT", run_ldr, 0x1400000c, 0},
    {"str XIP_CTRL CTR_HIT", run_str, 0x1400000c, 0},
    {"ldr SSI SR", run_ldr, 0x18000028, 0},
    {"ldr SSI TXFTLR", run_ldr, 0x18000018, 0},
    {"ldr SYSINFO", run_ldr, 0x40000000, 0},
    {"ldr SYSCFG", run_ldr, 0x40004000, 0},
    {"ldr CLOCKS", run_ldr, 0x40008078, 0},
    {"ldr RESETS", run_ldr, 0x4000c008, 0},
    {"ldr PSM DONE", run_ldr, 0x4001000c, 0},
    {"ldr IO_BANK0", run_ldr, 0x40014004, 0},
    {"ldr PADS_BANK0", run_ldr, 0x4001c004, 0},
    {"ldr XOSC STATUS", run_ldr, 0x40024004, 0},
    {"ldr PLL_SYS CS", run_ldr, 0x40028000, 0},
    {"ldr BUSCTRL", run_ldr, 0x40030000, 0},
    {"ldr UART0 FR", run_ldr, 0x40034018, 0},
    {"str UART0 IBRD", run_str, 0x40034024, 0},
    {"set UART0 IBRD", run_str, 0x40036024, 0},
    {"ldr SPI0 SR", run_ldr, 0x4003c00c, 0},
    {"str SPI0 CPSR", run_str, 0x4003c010, 0},
    {"set SPI0 CPSR", run_str, 0x4003e010, 0},
    {"ldr I2C0 STATUS", run_ldr, 0x40044070, 0},
    {"str I2C0 INTR_MASK", run_str, 0x40044030, 0},
    {"set I2C0 INTR_MASK", run_str, 0x40046030, 0},
    {"ldr ADC CS", run_ldr, 0x4004c000, 0},
    {"str ADC DIV", run_str, 0x4004c010, 0},
    {"set ADC DIV", run_str, 0x4004e010, 0},
    {"ldr PWM CC", run_ldr, 0x4005000c, 0},
    {"str PWM CC", run_str, 0x4005000c, 0},
    {"strb PWM CC", run_strb, 0x4005000c, 0},
    {"set PWM CC", run_str, 0x4005200c, 0},
    {"ldr TIMER TIMERAWL", run_ldr, 0x40054028, 0},
    {"ldr WATCHDOG SCRATCH2", run_ldr, 0x40058014, 0},
    {"str WATCHDOG SCRATCH2", run_str, 0x40058014, 0},
    {"set WATCHDOG SCRATCH2", run_str, 0x4005a014, 0},
    {"ldr RTC CTRL", run_ldr, 0x4005c00c, 0},
    {"ldr RTC RTC_0", run_ldr, 0x4005c01c, 0},
    {"ldr ROSC STATUS", run_ldr, 0x40060018, 0},
    {"ldr VREG", run_ldr, 0x40064000, 0},
    {"ldr DMA CH11 READ_ADDR", run_ldr, 0x500002c0, 0},
    {"str DMA CH11 READ_ADDR", run_str, 0x500002c0, 0},
    {"ldr USB RAM", run_ldr, 0x50100f00, 0},
    {"str USB RAM", run_str, 0x50100f00, 0},
    {"ldr USB SIE_STATUS", run_ldr, 0x50110050, 0},
    {"ldr PIO0 FSTAT", run_ldr, 0x50200004, 0},
    {"str PIO0 SM0_SHIFTCTRL", run_str, 0x502000d0, 0},
    {"ldr SCRATCH2; adds", run_ldr_add1, 0x40058014, 0},
    {"str SCRATCH2; adds; adds; adds", run_str_add3, 0x40058014, 0},
    {"str SRAM; adds; adds; adds", run_str_add3, (uint32_t)word_sram, 0},
};
#define BUS_TESTS (sizeof bus_tests / sizeof bus_tests[0])

static void __no_inline_not_in_flash_func(run_bus_tests)(void)
{
    (void)*(volatile uint32_t *)flash_words;
    run_empty(0);
    empty_cycles = run_empty(0);
    for (unsigned t = 0; BUS_TESTS > t; ++t)
    {
        STAGE(0x100 + t);
        bus_tests[t].run(bus_tests[t].address);
        bus_tests[t].cycles = bus_tests[t].run(bus_tests[t].address) - empty_cycles;
    }
}

static void __no_inline_not_in_flash_func(flush)(void)
{
    xip_ctrl_hw->flush = 1;
    (void)xip_ctrl_hw->flush;
    while (0 == (xip_ctrl_hw->stat & XIP_STAT_FLUSH_READY_BITS)) {}
}

static void __no_inline_not_in_flash_func(set_divider)(uint32_t divider)
{
    while (0 != (ssi_hw->sr & SSI_SR_BUSY_BITS)) {}
    ssi_hw->ssienr = 0;
    ssi_hw->baudr = divider;
    ssi_hw->ssienr = 1;
}

struct xip_test { const char *name; timed_run run; uint32_t offset; bool cold; uint32_t cycles[3], hit[3], acc[3]; };
#define NO_ALLOCATE 0x01000000
#define NO_CACHE 0x02000000
#define NEITHER 0x03000000
static struct xip_test xip_tests[] = {
    {"nothing", run_empty, 0, true, {0}, {0}, {0}},
    {"miss 1 word", run_one, 0, true, {0}, {0}, {0}},
    {"miss 1 word at +4", run_one, 4, true, {0}, {0}, {0}},
    {"miss 1 byte at +5", run_byte, 5, true, {0}, {0}, {0}},
    {"miss, the word's other bytes", run_bytes, 0, true, {0}, {0}, {0}},
    {"miss, the line's other word", run_two, 0, true, {0}, {0}, {0}},
    {"miss, the line's other word, backward", run_two_back, 0, true, {0}, {0}, {0}},
    {"miss, the line's other word, both again", run_two_again, 0, true, {0}, {0}, {0}},
    {"miss, 40 adds, the line's other word", run_two_add40, 0, true, {0}, {0}, {0}},
    {"miss, 400 adds, the line's other word", run_two_add400, 0, true, {0}, {0}, {0}},
    {"miss, the next line", run_two_far, 0, true, {0}, {0}, {0}},
    {"miss, a line 32 bytes on", run_two_apart, 0, true, {0}, {0}, {0}},
    {"miss ldm of 2 words", run_ldm2, 0, true, {0}, {0}, {0}},
    {"miss 8 words (4 lines)", run_seq8, 0, true, {0}, {0}, {0}},
    {"hit 8 words", run_seq8, 0, false, {0}, {0}, {0}},
    {"no-allocate alias, 8 words", run_seq8, NO_ALLOCATE, true, {0}, {0}, {0}},
    {"no-cache alias, 8 words", run_seq8, NO_CACHE, true, {0}, {0}, {0}},
    {"no-cache, no-allocate alias, 1 word", run_one, NEITHER, true, {0}, {0}, {0}},
    {"no-cache, no-allocate alias, 8 words", run_seq8, NEITHER, true, {0}, {0}, {0}},
    {"2 adds in flash, cold", flash_adds2, 0, true, {0}, {0}, {0}},
    {"16 adds in flash, cold", flash_adds16, 0, true, {0}, {0}, {0}},
    {"64 adds in flash, cold", flash_adds64, 0, true, {0}, {0}, {0}},
    {"64 adds in flash, warm", flash_adds64, 0, false, {0}, {0}, {0}},
    {"128 adds in flash, cold", flash_adds128, 0, true, {0}, {0}, {0}},
    {"128 adds in flash, warm", flash_adds128, 0, false, {0}, {0}, {0}},
    {"16 of ldr SRAM, adds in flash, cold", flash_loads16, 1, true, {0}, {0}, {0}},
    {"16 of ldr SRAM, adds in flash, warm", flash_loads16, 1, false, {0}, {0}, {0}},
    {"16 of 4 ldr SRAM in flash, cold", flash_muls16, 1, true, {0}, {0}, {0}},
    {"16 of 4 ldr SRAM in flash, warm", flash_muls16, 1, false, {0}, {0}, {0}},
    {"16 branches 16 bytes on in flash, cold", flash_branches16, 0, true, {0}, {0}, {0}},
    {"16 branches 16 bytes on in flash, warm", flash_branches16, 0, false, {0}, {0}, {0}},
};
#define XIP_TESTS (sizeof xip_tests / sizeof xip_tests[0])
static uint32_t dividers[3];

static void __no_inline_not_in_flash_func(run_xip_tests)(void)
{
    dividers[0] = ssi_hw->baudr;
    dividers[1] = 4;
    dividers[2] = 6;
    for (int pass = 0; 3 > pass; ++pass)
    {
        set_divider(dividers[pass]);
        for (unsigned t = 0; XIP_TESTS > t; ++t)
        {
            struct xip_test *test = &xip_tests[t];
            uint32_t address = 1 == test->offset ? (uint32_t)word_sram : (uint32_t)flash_words + test->offset;
            STAGE(0x200 + 0x40 * (unsigned)pass + t);
            flush();
            if (!test->cold)
            {
                // Twice, since a line filled at random can push out one the run needs.
                test->run(address);
                test->run(address);
            }
            busy_wait_at_least_cycles(1000);
            xip_ctrl_hw->ctr_hit = 0;
            xip_ctrl_hw->ctr_acc = 0;
            uint32_t cycles = test->run(address);
            test->hit[pass] = xip_ctrl_hw->ctr_hit;
            test->acc[pass] = xip_ctrl_hw->ctr_acc;
            test->cycles[pass] = cycles - empty_cycles;
        }
    }
    set_divider(dividers[0]);
}

#define PROBED 6
static char probed[4][PROBED + 1];

// After a flush, reads word number which, then one of the first 6 words.
static void __no_inline_not_in_flash_func(run_words_test)(void)
{
    volatile const uint32_t *words = flash_words;
    for (int which = 0; 4 > which; ++which)
        for (int probe = 0; PROBED > probe; ++probe)
        {
            STAGE(0x300 + 16 * (unsigned)which + (unsigned)probe);
            flush();
            (void)words[which];
            busy_wait_at_least_cycles(1000);
            xip_ctrl_hw->ctr_hit = 0;
            (void)words[probe];
            busy_wait_at_least_cycles(1000);
            probed[which][probe] = 0 != xip_ctrl_hw->ctr_hit ? '1' : '0';
        }
}

#define STREAM_WORDS 16
static uint32_t stream_cycles[3][STREAM_WORDS];
static void __no_inline_not_in_flash_func(run_stream_test)(void)
{
    for (int pass = 0; 3 > pass; ++pass)
    {
        STAGE(0x380 + (unsigned)pass);
        set_divider(dividers[pass]);
        while (0 == (xip_ctrl_hw->stat & XIP_STAT_FIFO_EMPTY_BITS)) (void)xip_ctrl_hw->stream_fifo;
        busy_wait_at_least_cycles(1000);
        xip_ctrl_hw->stream_addr = (uint32_t)flash_words;
        uint32_t start = systick_hw->cvr;
        xip_ctrl_hw->stream_ctr = STREAM_WORDS;
        for (int i = 0; STREAM_WORDS > i; ++i)
        {
            while (0 != (xip_ctrl_hw->stat & XIP_STAT_FIFO_EMPTY_BITS)) {}
            stream_cycles[pass][i] = (start - systick_hw->cvr) & 0xFFFFFF;
            (void)xip_ctrl_hw->stream_fifo;
        }
    }
    set_divider(dividers[0]);
}

static volatile uint32_t *volatile core1_address;
static void __no_inline_not_in_flash_func(core1_loop)(void)
{
    save_and_disable_interrupts();
    for (;;)
    {
        volatile uint32_t *address = core1_address;
        if (NULL == address) continue;
        while (address == core1_address)
        {
            for (int i = 0; 100 > i; ++i)
                __asm volatile(".rept 16\nldr r3, [%0]\n.endr" ::"l"(address) : "r3");
        }
    }
}

static uint32_t both_cycles[3][2];
static void __no_inline_not_in_flash_func(run_both_test)(void)
{
    STAGE(0x400);
    for (int other = 0; 3 > other; ++other)
    {
        core1_address = 0 == other ? NULL : &word_sram[1 == other ? 0 : 2];
        busy_wait_at_least_cycles(10000);
        both_cycles[other][0] = run_loads64((uint32_t)word_sram) - empty_cycles;
        both_cycles[other][1] = run_stores64((uint32_t)word_sram) - empty_cycles;
    }
    core1_address = NULL;
    busy_wait_at_least_cycles(10000);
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
    rtc_init();
    i2c_init(i2c0, 400000);
    spi_init(spi0, 1000000);
    uart_init(uart0, 115200);
    unreset_block_num_wait_blocking(RESET_PIO0);
    unreset_block_num_wait_blocking(RESET_PWM);
    systick_hw->csr = 0;
    systick_hw->rvr = 0x00FFFFFF;
    systick_hw->cvr = 0;
    systick_hw->csr = 5;
    for (;;)
    {
        sleep_ms(3000);
        watchdog_update();
        uint32_t saved = save_and_disable_interrupts();
        run_bus_tests();
        run_xip_tests();
        run_words_test();
        run_stream_test();
        multicore_launch_core1(core1_loop);
        run_both_test();
        multicore_reset_core1();
        restore_interrupts(saved);
        STAGE(0);
        watchdog_update();
        printf("RP2040 bus, clk_sys %lu Hz, empty run %lu cycles\n", (unsigned long)clock_get_hz(clk_sys),
            (unsigned long)empty_cycles);
        for (unsigned t = 0; BUS_TESTS > t; ++t)
            printf("bus: 32 of %s: %lu\n", bus_tests[t].name, (unsigned long)bus_tests[t].cycles);
        printf("xip: CTRLR0 0x%08lx SPI_CTRLR0 0x%08lx RX_SAMPLE_DLY %lu\n", (unsigned long)ssi_hw->ctrlr0,
            (unsigned long)ssi_hw->spi_ctrlr0, (unsigned long)ssi_hw->rx_sample_dly);
        for (unsigned t = 0; XIP_TESTS > t; ++t)
        {
            struct xip_test *test = &xip_tests[t];
            printf("xip: %s:", test->name);
            for (int pass = 0; 3 > pass; ++pass)
                printf("%s BAUDR %lu %lu cycles (%lu of %lu)", 0 == pass ? "" : ",", (unsigned long)dividers[pass],
                    (unsigned long)test->cycles[pass], (unsigned long)test->hit[pass], (unsigned long)test->acc[pass]);
            printf("\n");
        }
        for (int which = 0; 4 > which; ++which) printf("words: after word %d: %s\n", which, probed[which]);
        for (int pass = 0; 3 > pass; ++pass)
        {
            printf("stream: BAUDR %lu words at", (unsigned long)dividers[pass]);
            for (int i = 0; STREAM_WORDS > i; ++i) printf(" %lu", (unsigned long)stream_cycles[pass][i]);
            printf("\n");
        }
        for (int other = 0; 3 > other; ++other)
            printf("both: core 1 %s: 64 loads %lu, 64 stores %lu\n", 0 == other ? "idle" : 1 == other ? "loads the same bank"
                : "loads another bank", (unsigned long)both_cycles[other][0], (unsigned long)both_cycles[other][1]);
        printf("== end\n");
    }
}
