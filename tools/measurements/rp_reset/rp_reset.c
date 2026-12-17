// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// GAPS.md RP-3: what an RP2040 keeps through SYSRESETREQ, measured with nothing wired. Built with pico-sdk 2.3.1
// (PICO_SDK_PATH=<Arduino-Pico 6.5.0>/pico-sdk, cmake -DPICO_BOARD=pico). Load rp_reset.bin with picotool, open the
// board's USB serial port, and copy what it prints.
//
// On its first start the program takes every block out of reset, writes a mark into a register of each block that
// pico-sdk leaves alone, into a word of SRAM that the runtime does not clear, and into SIO (GPIO 7's output, spinlock
// 31, interpolator 0), enables NVIC IRQ 31, starts core 1 counting in SRAM, and writes AIRCR.SYSRESETREQ. On the
// next start a pre-init function, which runs before pico-sdk's runtime resets the peripherals, reads them all back,
// reading a block only if RESET_DONE says it is out of reset. The program then prints the results every 2 seconds.

#include <stdio.h>
#include "pico/stdlib.h"
#include "pico/multicore.h"
#include "pico/runtime_init.h"

#define REG(address) (*(volatile uint32_t *)(address))
#define MARK 0x52535431u

// The registers marked, with the value written and the RESETS bit of their block (32 for none).
typedef struct
{
    const char *name;
    uint32_t address, value, mask;
    int reset_bit;
} marked_t;

static const marked_t marked[] =
{
    {"CLOCKS CLK_GPOUT0_DIV", 0x40008004, 0x00000300, 0xFFFFFFFF, 32},
    {"IO_BANK0 GPIO7_CTRL", 0x4001403C, 0x00000005, 0xFFFFFFFF, 5},
    {"PADS_BANK0 GPIO7", 0x4001C020, 0x0000007B, 0xFFFFFFFF, 8},
    {"BUSCTRL BUS_PRIORITY", 0x40030000, 0x00000001, 0xFFFFFFFF, 1},
    {"UART1 IBRD", 0x40038024, 0x00000055, 0xFFFFFFFF, 23},
    {"SPI1 SSPCPSR", 0x40040010, 0x00000042, 0xFFFFFFFF, 17},
    {"I2C1 IC_SS_SCL_HCNT", 0x40048014, 0x00000123, 0xFFFFFFFF, 4},
    {"ADC DIV", 0x4004C010, 0x00050000, 0xFFFFFFFF, 0},
    {"PWM CH7_TOP", 0x4005009C, 0x00001234, 0xFFFFFFFF, 14},
    {"TIMER DBGPAUSE", 0x4005402C, 0x00000002, 0xFFFFFFFF, 21},
    {"RTC CLKDIV_M1", 0x4005C000, 0x00001111, 0xFFFFFFFF, 15},
    {"SYSCFG PROC_IN_SYNC_BYPASS", 0x4000400C, 0x10000000, 0xFFFFFFFF, 18},
    {"DMA CH11_READ_ADDR", 0x500002C0, 0x20001234, 0xFFFFFFFF, 2},
    {"PIO1 SM0_CLKDIV", 0x503000C8, 0x00030000, 0xFFFFFFFF, 11},
    {"SIO INTERP0_ACCUM0", 0xD0000080, 0x0000CAFE, 0xFFFFFFFF, 32},
    {"NVIC ISER", 0xE000E100, 0x80000000, 0x80000000, 32},
    {"NVIC IPR7", 0xE000E41C, 0xC0000000, 0xC0000000, 32},
};
#define MARKED (sizeof marked / sizeof marked[0])

static uint32_t __uninitialized_ram(sram_mark);
static volatile uint32_t __uninitialized_ram(core1_count);

// What the pre-init function read on the start after the reset.
static uint32_t read_value[MARKED];
static bool read_done[MARKED];
static uint32_t at_reset, at_reset_done, at_frce_on, at_frce_off, at_wdsel, at_psm_done, at_chip_reset, at_reason;
static uint32_t at_scratch[4], at_sram, at_gpio_oe, at_gpio_out, at_spinlock_st, at_fifo_st, at_timer, at_vtor;
static uint32_t at_count[2];
static bool after_reset;

static void __not_in_flash_func(core1_counter)(void)
{
    for (;;) ++core1_count;
}

// Runs before pico-sdk's EARLY_RESETS (00100) and CLOCKS (00500) steps.
static void snapshot(void)
{
    if (MARK != REG(0x4005800C)) return;
    after_reset = true;
    at_count[0] = core1_count;
    for (volatile int i = 0; 20000 > i; ++i) {}
    at_count[1] = core1_count;
    at_reset = REG(0x4000C000);
    at_reset_done = REG(0x4000C008);
    at_frce_on = REG(0x40010000);
    at_frce_off = REG(0x40010004);
    at_wdsel = REG(0x40010008);
    at_psm_done = REG(0x4001000C);
    at_chip_reset = REG(0x40064008);
    at_reason = REG(0x40058008);
    for (int i = 0; 4 > i; ++i) at_scratch[i] = REG(0x4005800C + 4 * i);
    at_sram = sram_mark;
    at_gpio_oe = REG(0xD0000020);
    at_gpio_out = REG(0xD0000010);
    at_spinlock_st = REG(0xD000005C);
    at_fifo_st = REG(0xD0000050);
    at_vtor = REG(0xE000ED08);
    if (0 != (at_reset_done & (1u << 21))) at_timer = REG(0x40054028);
    for (unsigned i = 0; MARKED > i; ++i)
    {
        int bit = marked[i].reset_bit;
        if (32 != bit && 0 == (at_reset_done & (1u << bit))) continue;
        read_value[i] = REG(marked[i].address);
        read_done[i] = true;
    }
}
PICO_RUNTIME_INIT_FUNC(snapshot, "00002");

static void mark_and_reset(void)
{
    // Every block out of reset (USB and the clocks' blocks are pico-sdk's already).
    REG(0x4000C000 + 0x3000) = 0x01FFFFFF;
    while (0x01FFFFFF != (REG(0x4000C008) & 0x01FFFFFF)) {}
    for (unsigned i = 0; MARKED > i; ++i)
    {
        volatile uint32_t *reg = (volatile uint32_t *)marked[i].address;
        if (marked[i].mask == 0xFFFFFFFF) *reg = marked[i].value;
        else *reg = (*reg & ~marked[i].mask) | marked[i].value;
    }
    REG(0xD0000024) = 1u << 7; // GPIO_OUT_SET
    REG(0xD0000034) = 1u << 7; // GPIO_OE_SET
    (void)REG(0xD000017C);     // claim spinlock 31
    sram_mark = MARK;
    core1_count = 0;
    multicore_launch_core1(core1_counter);
    sleep_ms(10);
    REG(0x40058010) = core1_count; // SCRATCH1: core 1's count just before the reset
    REG(0x40058014) = REG(0x40054028); // SCRATCH2: TIMERAWL just before the reset
    REG(0x4005800C) = MARK;
    REG(0xE000ED0C) = 0x05FA0004; // AIRCR.SYSRESETREQ
    for (;;) {}
}

int main(void)
{
    if (!after_reset) mark_and_reset();
    stdio_init_all();
    for (;;)
    {
        sleep_ms(2000);
        printf("RP-3 SYSRESETREQ, read before pico-sdk's runtime resets\n");
        printf("RESETS RESET 0x%08lx RESET_DONE 0x%08lx\n", (unsigned long)at_reset, (unsigned long)at_reset_done);
        printf("PSM FRCE_ON 0x%08lx FRCE_OFF 0x%08lx WDSEL 0x%08lx DONE 0x%08lx\n", (unsigned long)at_frce_on,
            (unsigned long)at_frce_off, (unsigned long)at_wdsel, (unsigned long)at_psm_done);
        printf("CHIP_RESET 0x%08lx WATCHDOG REASON 0x%08lx SCRATCH0..3 %08lx %08lx %08lx %08lx\n",
            (unsigned long)at_chip_reset, (unsigned long)at_reason, (unsigned long)at_scratch[0],
            (unsigned long)at_scratch[1], (unsigned long)at_scratch[2], (unsigned long)at_scratch[3]);
        printf("TIMERAWL before the reset %lu, at the snapshot %lu\n", (unsigned long)at_scratch[2],
            (unsigned long)at_timer);
        printf("core 1 count before the reset %lu; at the snapshot %lu, then %lu\n", (unsigned long)at_scratch[1],
            (unsigned long)at_count[0], (unsigned long)at_count[1]);
        printf("SRAM mark 0x%08lx (written 0x%08lx)\n", (unsigned long)at_sram, (unsigned long)MARK);
        printf("SIO GPIO_OE 0x%08lx GPIO_OUT 0x%08lx SPINLOCK_ST 0x%08lx FIFO_ST 0x%08lx VTOR 0x%08lx\n",
            (unsigned long)at_gpio_oe, (unsigned long)at_gpio_out, (unsigned long)at_spinlock_st,
            (unsigned long)at_fifo_st, (unsigned long)at_vtor);
        for (unsigned i = 0; MARKED > i; ++i)
        {
            if (!read_done[i]) printf("%s: block in reset\n", marked[i].name);
            else printf("%s: 0x%08lx (written 0x%08lx, mask 0x%08lx)\n", marked[i].name,
                (unsigned long)read_value[i], (unsigned long)marked[i].value, (unsigned long)marked[i].mask);
        }
        printf("== end\n");
    }
}
