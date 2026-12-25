// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// GAPS.md RP-12: SPI0 of an RP2040 and an RP2350 as a device (SSPCR1.MS), with nothing wired. IO_BANK0's input overrides (INOVER)
// play the controller on RX (GPIO 4), CSn (GPIO 5), and SCK (GPIO 6), and GPIO 7's STATUS shows what the block puts on TX. Built
// with pico-sdk 2.3.1 (cmake -DPICO_BOARD=pico or pico2_w). Load it with picotool, open the board's USB serial port, and copy
// what it prints (every 3 seconds).
//
// A trace has a mark for each step: 0 or 1 where the block drives TX, z or Z where its output is off (the output then 0 or 1).
// "c" stands before the mark after CSn falls, "C" after it rises, and "|" between frames. Each clock edge has a mark. SSPSR
// traces give SSPSR in hex at the same steps.
//
// A watchdog resets a program that hangs, into BOOTSEL.

#include <stdio.h>
#include "pico/stdlib.h"
#include "pico/bootrom.h"
#include "hardware/clocks.h"
#include "hardware/resets.h"
#include "hardware/spi.h"
#include "hardware/sync.h"
#include "hardware/watchdog.h"
#include "hardware/structs/iobank0.h"
#include "hardware/structs/systick.h"

#define MAGIC 0x53504944
enum { RX = 4, CSN = 5, SCK = 6, TX = 7 };
enum { MOTOROLA = 0, TI = 1, MICROWIRE = 2 };
enum { SSE = 2, MS = 4, SOD = 8 };

static char trace[400], states[400];
static int traced, stated;

static uint32_t low_input(uint32_t function) { return function | 2u << IO_BANK0_GPIO0_CTRL_INOVER_LSB; }

static void drive(int pin, int level)
{
    io_bank0_hw->io[pin].ctrl = low_input(GPIO_FUNC_SPI) | (uint32_t)level << IO_BANK0_GPIO0_CTRL_INOVER_LSB;
}

static void mark(void)
{
    busy_wait_us(2);
    uint32_t status = io_bank0_hw->io[TX].status;
    int out = status >> 9 & 1, enabled = status >> 13 & 1;
    if ((int)sizeof trace - 2 > traced) trace[traced++] = enabled ? '0' + out : out ? 'Z' : 'z';
    if ((int)sizeof states - 4 > stated) stated += sprintf(&states[stated], "%02lx ", (unsigned long)spi0_hw->sr);
}

static void note(char c) { if ((int)sizeof trace - 2 > traced) trace[traced++] = c; }

static void set_select(int level)
{
    drive(CSN, level);
    note(level ? 'C' : 'c');
    mark();
}

// Sends the count highest of the bits of value below bits, SCK idling at spo, with RX set half a bit before the edge that samples it.
static void clock_bits(uint32_t value, int bits, int count, int spo, int sph)
{
    for (int bit = bits - 1; bits - 1 - count < bit; --bit)
    {
        if (!sph) drive(RX, value >> bit & 1);
        drive(SCK, !spo);
        if (sph) drive(RX, value >> bit & 1);
        mark();
        drive(SCK, spo);
        mark();
    }
}

static void begin(int format, int spo, int sph, int bits, uint32_t control1)
{
    spi0_hw->cr1 = 0;
    reset_block_num(RESET_SPI0);
    unreset_block_num_wait_blocking(RESET_SPI0);
    drive(RX, 0);
    drive(CSN, TI == format ? 0 : 1);
    drive(SCK, spo);
    drive(TX, 0);
    spi0_hw->cpsr = 2;
    spi0_hw->cr0 = (uint32_t)(sph << 7 | spo << 6 | format << 4 | (bits - 1));
    spi0_hw->cr1 = MS | control1;
    spi0_hw->cr1 = MS | SSE | control1;
    traced = stated = 0;
    busy_wait_us(2);
}

static void report(const char *name, bool with_states)
{
    trace[traced] = states[stated] = 0;
    printf("%s: TX %s, received", name, trace);
    while (spi0_hw->sr & SPI_SSPSR_RNE_BITS) printf(" %lx", (unsigned long)spi0_hw->dr);
    printf(", SSPSR %lx, SSPRIS %lx\n", (unsigned long)spi0_hw->sr, (unsigned long)spi0_hw->ris);
    if (with_states) printf("  SSPSR %s\n", states);
    watchdog_update();
}

static void frames(void)
{
    char name[80];
    for (int mode = 0; 4 > mode; ++mode)
    {
        int spo = mode >> 1, sph = mode & 1;
        begin(MOTOROLA, spo, sph, 8, 0);
        mark();
        spi0_hw->dr = 0xA5;
        spi0_hw->dr = 0x3C;
        mark();
        note('|');
        set_select(0);
        clock_bits(0x96, 8, 8, spo, sph);
        set_select(1);
        note('|');
        set_select(0);
        clock_bits(0x69, 8, 8, spo, sph);
        set_select(1);
        sprintf(name, "mode %d, two frames, CSn high between", mode);
        report(name, true);

        begin(MOTOROLA, spo, sph, 8, 0);
        for (uint32_t i = 0; 4 > i; ++i) spi0_hw->dr = 0xA5 + 0x11 * i;
        set_select(0);
        for (uint32_t i = 0; 3 > i; ++i)
        {
            clock_bits(0x96 + i, 8, 8, spo, sph);
            note('|');
        }
        set_select(1);
        sprintf(name, "mode %d, three frames, CSn low throughout", mode);
        report(name, true);

        begin(MOTOROLA, spo, sph, 8, 0);
        spi0_hw->dr = 0xF7;
        for (int i = 0; 3 > i; ++i)
        {
            set_select(0);
            clock_bits(0x81, 8, 8, spo, sph);
            set_select(1);
            note('|');
        }
        sprintf(name, "mode %d, one value for three frames", mode);
        report(name, false);

        begin(MOTOROLA, spo, sph, 8, 0);
        set_select(0);
        clock_bits(0x81, 8, 8, spo, sph);
        set_select(1);
        sprintf(name, "mode %d, nothing to send", mode);
        report(name, false);

        begin(MOTOROLA, spo, sph, 8, 0);
        spi0_hw->dr = 0xA5;
        spi0_hw->dr = 0x3C;
        set_select(0);
        clock_bits(0xFF, 8, 4, spo, sph);
        set_select(1);
        note('|');
        set_select(0);
        clock_bits(0x96, 8, 8, spo, sph);
        set_select(1);
        sprintf(name, "mode %d, CSn high after 4 bits, then a frame", mode);
        report(name, true);

        begin(MOTOROLA, spo, sph, 8, 0);
        set_select(0);
        spi0_hw->dr = 0xA5;
        mark();
        clock_bits(0x96, 8, 8, spo, sph);
        set_select(1);
        sprintf(name, "mode %d, value written after CSn fell", mode);
        report(name, false);

        begin(MOTOROLA, spo, sph, 8, 0);
        set_select(0);
        clock_bits(0xFF, 8, 3, spo, sph);
        spi0_hw->dr = 0xA5;
        clock_bits(0xF6, 5, 5, spo, sph);
        set_select(1);
        note('|');
        set_select(0);
        clock_bits(0x96, 8, 8, spo, sph);
        set_select(1);
        sprintf(name, "mode %d, value written after 3 bits", mode);
        report(name, false);

        begin(MOTOROLA, spo, sph, 8, 0);
        spi0_hw->dr = 0xA5;
        clock_bits(0x96, 8, 8, spo, sph);
        sprintf(name, "mode %d, a clock with CSn high", mode);
        report(name, false);
    }
    begin(MOTOROLA, 0, 1, 8, 0);
    spi0_hw->dr = 0xA5;
    set_select(0);
    clock_bits(0x96, 8, 8, 0, 1);
    note('|');
    spi0_hw->dr = 0xB6;
    mark();
    clock_bits(0x97, 8, 8, 0, 1);
    note('|');
    clock_bits(0x98, 8, 8, 0, 1);
    note('|');
    spi0_hw->dr = 0xC7;
    spi0_hw->dr = 0xD8;
    clock_bits(0x99, 8, 8, 0, 1);
    set_select(1);
    report("mode 1, CSn low throughout, values written between frames, one frame without", true);

    begin(MOTOROLA, 0, 0, 8, SOD);
    spi0_hw->dr = 0xA5;
    set_select(0);
    clock_bits(0x96, 8, 8, 0, 0);
    set_select(1);
    report("mode 0, SOD", false);

    begin(MOTOROLA, 0, 1, 16, 0);
    spi0_hw->dr = 0xA5C3;
    spi0_hw->dr = 0x1234;
    set_select(0);
    clock_bits(0x9669, 16, 16, 0, 1);
    clock_bits(0x4321, 16, 16, 0, 1);
    set_select(1);
    report("mode 1, 16 bits", false);

    begin(MOTOROLA, 0, 1, 8, 0);
    set_select(0);
    for (uint32_t i = 0; 10 > i; ++i) clock_bits(0x10 + i, 8, 8, 0, 1);
    set_select(1);
    traced = 0;
    report("mode 1, ten frames unread", false);
}

// One bit in TI's format: SCK rises, the data changes, SCK falls, and the bit is sampled.
static void ti_bit(int select_level, int data)
{
    drive(CSN, select_level);
    drive(SCK, 1);
    drive(RX, data);
    mark();
    drive(SCK, 0);
    mark();
}

static void other_formats(void)
{
    begin(TI, 0, 0, 8, 0);
    spi0_hw->dr = 0xA5;
    spi0_hw->dr = 0x3C;
    mark();
    note('|');
    ti_bit(1, 0);
    note('|');
    for (int bit = 7; 0 <= bit; --bit) ti_bit(0 == bit, 0x96 >> bit & 1);
    note('|');
    for (int bit = 7; 0 <= bit; --bit) ti_bit(0, 0x69 >> bit & 1);
    note('|');
    ti_bit(0, 0);
    ti_bit(0, 0);
    report("TI, two frames that follow one another", true);

    begin(TI, 0, 0, 8, 0);
    ti_bit(1, 0);
    note('|');
    spi0_hw->dr = 0xA5;
    for (int bit = 7; 0 <= bit; --bit) ti_bit(0, 0x96 >> bit & 1);
    note('|');
    ti_bit(0, 0);
    ti_bit(1, 0);
    note('|');
    for (int bit = 7; 4 <= bit; --bit) ti_bit(0, 0x96 >> bit & 1);
    ti_bit(1, 0);
    note('|');
    for (int bit = 7; 0 <= bit; --bit) ti_bit(0, 0x96 >> bit & 1);
    report("TI, a value written after the frame pulse, then a frame cut short by another", true);

    begin(MICROWIRE, 0, 0, 8, 0);
    spi0_hw->dr = 0xA5;
    spi0_hw->dr = 0x3C;
    set_select(0);
    clock_bits(0x96, 8, 8, 0, 0);
    note('|');
    clock_bits(0, 1, 1, 0, 0);
    note('|');
    clock_bits(0, 8, 8, 0, 0);
    set_select(1);
    report("Microwire, one frame", true);

    begin(MICROWIRE, 0, 0, 8, 0);
    spi0_hw->dr = 0xA5;
    set_select(0);
    clock_bits(0x96, 8, 8, 0, 0);
    clock_bits(0, 1, 1, 0, 0);
    clock_bits(0, 8, 8, 0, 0);
    note('|');
    spi0_hw->dr = 0x3C;
    clock_bits(0x69, 8, 8, 0, 0);
    clock_bits(0, 1, 1, 0, 0);
    clock_bits(0, 8, 8, 0, 0);
    set_select(1);
    report("Microwire, two frames, CSn low throughout", true);
}

// Whether TX shows the second bit n cycles of clk_sys after the store that moves SCK, for n from 0: SysTick reads give the time.
static void __not_in_flash_func(latency)(void)
{
    systick_hw->csr = 5;
    systick_hw->rvr = 0xFFFFFF;
    volatile uint32_t *sck = &io_bank0_hw->io[SCK].ctrl, *csn = &io_bank0_hw->io[CSN].ctrl;
    volatile uint32_t *status = &io_bank0_hw->io[TX].status;
    uint32_t low = low_input(GPIO_FUNC_SPI), high = low | 1u << IO_BANK0_GPIO0_CTRL_INOVER_LSB;
    uint8_t levels[3][24];
    for (int which = 0; 3 > which; ++which)
        for (int n = 0; 24 > n; ++n)
        {
            begin(MOTOROLA, 0, 1 == which, 8, 0);
            spi0_hw->dr = 1 == which ? 0x80 : 2 == which ? 0x80 : 0x40;
            if (2 != which) set_select(0);
            if (0 == which)
            {
                drive(SCK, 1);
                busy_wait_us(1);
            }
            uint32_t irq = save_and_disable_interrupts();
            volatile uint32_t *moved = 2 == which ? csn : sck;
            uint32_t value = 1 == which ? high : low;
            __asm volatile(".syntax unified\n movs r2, #24\n subs r2, r2, %[n]\n lsls r2, r2, #1\n adr r3, 1f\n adds r3, r3, r2\n adds r3, #1\n"
                " str %[value], [%[moved]]\n bx r3\n .balign 4\n1:\n .rept 24\n nop\n .endr\n ldr %[value], [%[status]]\n"
                : [value] "+l"(value) : [moved] "l"(moved), [status] "l"(status), [n] "l"(n) : "r2", "r3", "cc", "memory");
            restore_interrupts(irq);
            levels[which][n] = value >> 9 & 1;
        }
    static const char *const names[] = {"mode 0, SCK's fall to the second bit", "mode 1, SCK's rise to the first bit", "mode 0, CSn's fall to the first bit"};
    for (int which = 0; 3 > which; ++which)
    {
        printf("%s, TX after n NOPs:", names[which]);
        for (int n = 0; 24 > n; ++n) printf(" %u", levels[which][n]);
        printf("\n");
    }
}

// The cycles from the clock edge that ends a frame until RTRIS, polled from RAM.
static void __not_in_flash_func(timeouts)(void)
{
    static const uint32_t settings[][2] = {{2, 0}, {2, 1}, {2, 4}, {2, 9}, {2, 40}, {4, 0}, {4, 1}, {4, 9}, {6, 0}, {6, 1}, {6, 9}, {20, 0}, {20, 1}, {20, 9}, {100, 0}, {100, 9}, {254, 0}, {254, 1}};
    for (unsigned i = 0; count_of(settings) > i; ++i)
    {
        printf("receive timeout, CPSR %lu, SCR %lu:", (unsigned long)settings[i][0], (unsigned long)settings[i][1]);
        for (int run = 0; 3 > run; ++run)
        {
            begin(MOTOROLA, 0, 1, 8, 0);
            spi0_hw->cr1 = MS;
            spi0_hw->cpsr = settings[i][0];
            spi0_hw->cr0 = settings[i][1] << 8 | 0x87;
            spi0_hw->cr1 = MS | SSE;
            set_select(0);
            clock_bits(0x5A, 8, 7, 0, 1);
            drive(SCK, 1);
            busy_wait_us(1);
            uint32_t low = low_input(GPIO_FUNC_SPI);
            uint32_t irq = save_and_disable_interrupts();
            uint32_t start = systick_hw->cvr;
            io_bank0_hw->io[SCK].ctrl = low;
            uint32_t now, polls = 0;
            do now = systick_hw->cvr;
            while (!(spi0_hw->ris & 2) && 200000 > ++polls);
            restore_interrupts(irq);
            printf(" %lu", (unsigned long)((start - now) & 0xFFFFFF));
        }
        printf(" cycles\n");
        watchdog_update();
    }
}

static void disabled(void)
{
    static const uint32_t modes[][2] = {{0, MS}, {0, 0}, {0, SSE}, {0x40, 0}, {0x40, SSE}, {0x10, 0}, {0x10, SSE}, {0x20, 0}, {0x20, SSE}};
    for (unsigned i = 0; count_of(modes) > i; ++i)
    {
        begin(MOTOROLA, 0, 0, 8, 0);
        spi0_hw->cr1 = 0;
        spi0_hw->cr0 = modes[i][0] | 7;
        spi0_hw->cr1 = modes[i][1];
        busy_wait_us(2);
        printf("SSPCR0 %02lx, SSPCR1 %lx, output enable and level of RX, CSn, SCK, TX:", (unsigned long)modes[i][0] | 7, (unsigned long)modes[i][1]);
        for (int pin = RX; TX >= pin; ++pin)
        {
            uint32_t status = io_bank0_hw->io[pin].status;
            printf(" %lu/%lu", (unsigned long)(status >> 13 & 1), (unsigned long)(status >> 9 & 1));
        }
        printf("\n");
    }
}

// The block as the controller, with half bits of 508 cycles: each change of CSn, SCK, and TX, as output enable and level, with the
// half bits since the write that started it.
static void __not_in_flash_func(controller)(int format, int spo, int sph, int values)
{
    static uint32_t times[80], seen[80];
    spi0_hw->cr1 = 0;
    reset_block_num(RESET_SPI0);
    unreset_block_num_wait_blocking(RESET_SPI0);
    for (int pin = RX; TX >= pin; ++pin) io_bank0_hw->io[pin].ctrl = GPIO_FUNC_SPI;
    spi0_hw->cpsr = 254;
    spi0_hw->cr0 = 3u << 8 | (uint32_t)(sph << 7 | spo << 6 | format << 4 | 3);
    spi0_hw->cr1 = SSE;
    uint32_t irq = save_and_disable_interrupts();
    uint32_t start = systick_hw->cvr, last = ~0u;
    for (int i = 0; values > i; ++i) spi0_hw->dr = 0xA;
    int changes = 0;
    for (;;)
    {
        uint32_t time = (start - systick_hw->cvr) & 0xFFFFFF, now = 0;
        for (int pin = CSN; TX >= pin; ++pin)
        {
            uint32_t status = io_bank0_hw->io[pin].status;
            now = now << 2 | (status >> 13 & 1) << 1 | (status >> 9 & 1);
        }
        if (now != last && 80 > changes)
        {
            times[changes] = time;
            seen[changes++] = last = now;
        }
        if (40000 < time) break;
    }
    restore_interrupts(irq);
    printf("controller, SSPCR0 %02lx, %d values:", (unsigned long)spi0_hw->cr0 & 0xFF, values);
    for (int i = 0; changes > i; ++i)
    {
        printf(" %lu.%lu", (unsigned long)(times[i] / 508), (unsigned long)(times[i] % 508 * 10 / 508));
        for (int shift = 4; 0 <= shift; shift -= 2) printf("%c", "zZ01"[seen[i] >> shift & 3]);
    }
    printf("\n");
    watchdog_update();
}

int main(void)
{
    if (watchdog_enable_caused_reboot() && MAGIC == watchdog_hw->scratch[0]) reset_usb_boot(0, 0);
    watchdog_hw->scratch[0] = MAGIC;
    stdio_init_all();
    clock_configure(clk_peri, 0, CLOCKS_CLK_PERI_CTRL_AUXSRC_VALUE_CLK_SYS, clock_get_hz(clk_sys), clock_get_hz(clk_sys));
    watchdog_enable(8000, true);
    for (int pin = RX; TX >= pin; ++pin) gpio_set_function((uint)pin, GPIO_FUNC_SPI);
    for (;;)
    {
        for (int i = 0; 6 > i; ++i)
        {
            sleep_ms(500);
            watchdog_update();
        }
        printf("SPI as a device, clk_sys and clk_peri %lu Hz\n", (unsigned long)clock_get_hz(clk_sys));
        frames();
        other_formats();
        latency();
        timeouts();
        disabled();
        controller(MOTOROLA, 0, 0, 2);
        controller(MOTOROLA, 0, 1, 2);
        controller(MOTOROLA, 1, 1, 1);
        controller(TI, 0, 0, 2);
        controller(MICROWIRE, 0, 0, 2);
        printf("== end\n\n");
        stdio_flush();
    }
}
