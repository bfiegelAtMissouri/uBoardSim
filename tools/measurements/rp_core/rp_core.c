// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// GAPS.md RP-8, RP-9, RP2350-5, and RP2350-16 to RP2350-19: exceptions, GPIO_IN, the cores' FIFO, and narrow writes on an
// RP2040 or an RP2350, with nothing wired. Built with pico-sdk 2.3.1 (PICO_SDK_PATH=<Arduino-Pico 6.5.0>/pico-sdk,
// cmake -DPICO_BOARD=pico or pico2_w). Load rp_core.bin with picotool, open the board's USB serial port, and copy what
// it prints (every 3 seconds).
//
//   pend:    SysTick's count, from a read before the store that pends one or two interrupts, at each handler's first and
//            last read and at a read after the return. The handlers and the vectors are in SRAM;
//   span:    the cycles between two reads of SysTick around a few instructions, a call of a handler, and SVC;
//   systick: the cycles from SysTick's wrap to its handler's first read, while the core runs a long row of one instruction;
//   gpio:    GPIO_IN's bit 6 read n NOPs after the store to GPIO_OUT_SET that raises GPIO 6 (an output), n = 0 to 7,
//            without and with SYSCFG's synchronizer bypass, and on the RP2350 through the GPIO coprocessor too;
//   fifo:    what an empty FIFO reads, its status, and how many words go in before it is full;
//   shared:  64 loads by core 0 of one SRAM bank while core 1 loads from the same bank or another;
//   narrow:  a register after 0 and then a byte or halfword are stored to it;
//   divide:  (RP2040) QUOTIENT and REMAINDER n NOPs after the divisor's store, for signed operands;
//   other registers and memories that only a chip can tell.
//
// A watchdog resets a program that hangs. It then prints the test it hung in for 30 seconds and restarts into BOOTSEL.

#include <stdio.h>
#include "pico/stdlib.h"
#include "pico/bootrom.h"
#include "pico/multicore.h"
#include "hardware/clocks.h"
#include "hardware/exception.h"
#include "hardware/flash.h"
#include "hardware/irq.h"
#include "hardware/pio.h"
#include "hardware/pwm.h"
#include "hardware/sync.h"
#include "hardware/watchdog.h"
#include "hardware/structs/dma.h"
#include "hardware/structs/i2c.h"
#include "hardware/structs/iobank0.h"
#include "hardware/structs/nvic.h"
#include "hardware/structs/sio.h"
#include "hardware/structs/syscfg.h"
#include "hardware/structs/systick.h"
#include "hardware/structs/uart.h"
#if PICO_RP2350
#include "hardware/structs/sysinfo.h"
#include "hardware/structs/timer.h"
#define SPARE_IRQ 46
#define PEND_REGISTER 0xe000e204
#define SCRATCH_A 0x20080e00
#define CORE1_BANK 0x20081e00
#else
#define SPARE_IRQ 26
#define PEND_REGISTER 0xe000e200
#define SCRATCH_A 0x20040e00
#define CORE1_BANK 0x20041e00
#endif

#if PICO_RP2350
#define RUNS_BY_CHIP 2       // with and without a floating-point context; through SIO and the GPIO coprocessor
#else
#define RUNS_BY_CHIP 1
#endif
#define MAGIC 0x434F5245
#define IDLE 0xFFFFFFFF         // no test runs: a reset then is picotool's, which leaves the scratch registers as they are
#define STAGE(test) (watchdog_hw->scratch[1] = (test))
#define PIN 6
#define NAKED(name) __attribute__((naked, noinline, section(".time_critical." name)))

uint32_t handler_log[6], acknowledge[2];
static uint32_t bank_words[16] __attribute__((aligned(16)));

#define HANDLER(name, offset) \
    NAKED(#name) void name(void) \
    { \
        __asm volatile(".syntax unified\n" \
            "ldr r1, 1f\nldr r3, [r1]\nldr r2, 2f\nstr r3, [r2, #" #offset "]\n" \
            "ldr r2, 3f\nldr r3, [r2, #4]\nldr r2, [r2]\nstr r3, [r2]\n" \
            "ldr r2, 2f\nldr r3, [r1]\nstr r3, [r2, #" #offset " + 4]\nbx lr\n" \
            ".balign 4\n1: .word 0xe000e018\n2: .word handler_log\n3: .word acknowledge\n"); \
    }
HANDLER(first_handler, 0)
HANDLER(second_handler, 8)

// Reads SysTick, stores value to address, and reads SysTick again after a barrier (or 60 NOPs). result: the two reads.
#define PENDER(name, wait) \
    NAKED(#name) void name(uint32_t address, uint32_t value, uint32_t *result) \
    { \
        __asm volatile(".syntax unified\npush {r4, r5, r6, lr}\nldr r4, 1f\nnop\nldr r5, [r4]\nstr r1, [r0]\n" wait \
            "\nldr r6, [r4]\nstr r5, [r2]\nstr r6, [r2, #4]\npop {r4, r5, r6, pc}\n.balign 4\n1: .word 0xe000e018\n"); \
    }
PENDER(pend_barrier, "dsb\nisb")
PENDER(pend_nops, ".rept 60\nnop\n.endr")

// The cycles between two reads of SysTick around a body; r0: an address the body may use.
#define SPAN(name, body) \
    NAKED(#name) uint32_t name(uint32_t address) \
    { \
        __asm volatile(".syntax unified\npush {r4, r5, r6, lr}\nldr r4, 1f\nmovs r1, #0\nldr r5, [r4]\n" body "\nldr r6, [r4]\n" \
            "subs r0, r5, r6\npop {r4, r5, r6, pc}\n.balign 4\n1: .word 0xe000e018\n"); \
    }
SPAN(span_empty, "")
SPAN(span_nops, "nop\nnop\nnop\nnop\nnop\nnop\nnop\nnop")
SPAN(span_systick, "ldr r3, [r4]\nldr r3, [r4]\nldr r3, [r4]\nldr r3, [r4]")
SPAN(span_systick_store, "ldr r3, [r4]\nstr r3, [r0]")
SPAN(span_store, "str r1, [r0]\nstr r1, [r0]\nstr r1, [r0]\nstr r1, [r0]")
SPAN(span_dsb, "dsb")
SPAN(span_isb, "isb")
SPAN(span_both, "dsb\nisb")
SPAN(span_store_both, "str r1, [r0]\ndsb\nisb")
SPAN(span_call, "blx r0")
SPAN(span_svc, "svc #0")
SPAN(span_svc_nops, "svc #0\nnop\nnop\nnop\nnop\nnop\nnop\nnop\nnop")

// Starts SysTick with its interrupt and runs the row of instructions until past its wrap; r0: SRAM's address.
#define ROW(name, count, instructions) \
    NAKED(#name) void name(uint32_t address) \
    { \
        __asm volatile(".syntax unified\npush {r4, r5, r6, lr}\nmovs r4, #0xe0\nlsls r4, r4, #24\nmovs r5, #0xe0\nlsls r5, r5, #8\norrs r4, r5\nadds r4, #0x10\nmovs r5, #0\nstr r5, [r4, #8]\nmovs r5, #7\n" \
            "movs r1, #3\nmovs r2, #5\nstr r5, [r4]\n.rept " #count "\n" instructions "\n.endr\npop {r4, r5, r6, pc}\n"); \
    }
ROW(row_nop, 900, "nop")
ROW(row_adds, 900, "adds r1, r1, r2")
ROW(row_ldr, 450, "ldr r3, [r0]")
ROW(row_str, 450, "str r2, [r0]")
ROW(row_ldm, 200, "ldmia r0!, {r1, r2, r3, r6}\nsubs r0, #16")
ROW(row_branch, 450, "b 2f\n2:")
ROW(row_wfi, 1, "wfi\nnop\nnop")

static const struct { const char *name; void (*run)(uint32_t); } rows[] = {
    {"nop", row_nop}, {"adds", row_adds}, {"ldr", row_ldr}, {"str", row_str}, {"ldm of 4, subs", row_ldm}, {"b", row_branch}, {"wfi", row_wfi},
};

// Raises GPIO 6 and reads GPIO_IN n NOPs later.
#define READER(n) \
    NAKED("read_after_" #n) uint32_t read_after_##n(uint32_t set, uint32_t in, uint32_t bit) \
    { \
        __asm volatile(".syntax unified\nnop\nnop\nstr r2, [r0]\n.rept " #n "\nnop\n.endr\nldr r0, [r1]\nbx lr\n"); \
    }
READER(0) READER(1) READER(2) READER(3) READER(4) READER(5) READER(6) READER(7)
static uint32_t (*const readers[])(uint32_t, uint32_t, uint32_t) = {
    read_after_0, read_after_1, read_after_2, read_after_3, read_after_4, read_after_5, read_after_6, read_after_7,
};

#if PICO_RP2350
// The same through the GPIO coprocessor, as pico-sdk does it for the Arm cores (the addresses are not used).
#define COPROCESSOR_READER(n) \
    NAKED("coprocessor_read_after_" #n) uint32_t coprocessor_read_after_##n(uint32_t set, uint32_t in, uint32_t bit) \
    { \
        __asm volatile(".syntax unified\nnop\nnop\nmcr p0, #2, r2, c0, c0\n.rept " #n "\nnop\n.endr\nmrc p0, #0, r0, c0, c8\nbx lr\n"); \
    }
COPROCESSOR_READER(0) COPROCESSOR_READER(1) COPROCESSOR_READER(2) COPROCESSOR_READER(3) COPROCESSOR_READER(4) COPROCESSOR_READER(5)
COPROCESSOR_READER(6) COPROCESSOR_READER(7)
static uint32_t (*const coprocessor_readers[])(uint32_t, uint32_t, uint32_t) = {
    coprocessor_read_after_0, coprocessor_read_after_1, coprocessor_read_after_2, coprocessor_read_after_3,
    coprocessor_read_after_4, coprocessor_read_after_5, coprocessor_read_after_6, coprocessor_read_after_7,
};
#else
#define coprocessor_readers readers
#endif

NAKED("load_64") uint32_t load_64(uint32_t address)
{
    __asm volatile(".syntax unified\npush {r4, r5}\nldr r4, 1f\nnop\nldr r1, [r4]\n.rept 64\nldr r3, [r0]\n.endr\nldr r2, [r4]\n"
        "subs r0, r1, r2\npop {r4, r5}\nbx lr\n.balign 4\n1: .word 0xe000e018\n");
}

// Core 1: fills no FIFO; loads from the address it is told to, without end, in a row of 64.
static volatile uint32_t core1_address, core1_running;
NAKED("load_forever") void load_forever(uint32_t address, volatile uint32_t *told)
{
    __asm volatile(".syntax unified\npush {r4, lr}\n1:\n.rept 64\nldr r3, [r0]\n.endr\nldr r2, [r1]\ncmp r2, r0\nbeq 1b\npop {r4, pc}\n");
}

static void __no_inline_not_in_flash_func(core1_main)(void)
{
    save_and_disable_interrupts();
    for (;;)
    {
        uint32_t address = core1_address;
        core1_running = address;
        if (0 != address) load_forever(address, &core1_address);
        else while (0 == core1_address) __wfe();
    }
}

static void tell_core1(uint32_t address)
{
    core1_address = address;
    __sev();
    while (address != core1_running) {}
    busy_wait_us_32(5);
}

// A HardFault of a probed 16-bit load: the load gives 0xDEADFA17 in r0 and the program goes on after it.
NAKED("skip_fault") void skip_fault(void)
{
    __asm volatile(".syntax unified\nmov r0, sp\nldr r1, [r0, #24]\nadds r1, #2\nstr r1, [r0, #24]\nldr r1, 1f\nstr r1, [r0]\nbx lr\n"
        ".balign 4\n1: .word 0xDEADFA17\n");
}
NAKED("probe") uint32_t probe(uint32_t address)
{
    __asm volatile(".syntax unified\nldr r0, [r0]\nnop\nnop\nbx lr\n");
}

#if !PICO_RP2350
#define DIVIDER(n) \
    NAKED("divide_" #n) void divide_##n(uint32_t base, int32_t dividend, int32_t divisor, uint32_t *result) \
    { \
        __asm volatile(".syntax unified\npush {r4, r5}\nstr r1, [r0, #0x68]\nstr r2, [r0, #0x6c]\n.rept " #n "\nnop\n.endr\n" \
            "ldr r4, [r0, #0x74]\nstr r4, [r3]\nldr r4, [r0, #0x78]\nnop\nnop\nnop\nnop\nnop\nnop\nnop\nnop\n" \
            "str r1, [r0, #0x68]\nstr r2, [r0, #0x6c]\n.rept " #n "\nnop\n.endr\n" \
            "ldr r5, [r0, #0x70]\nstr r5, [r3, #4]\npop {r4, r5}\nbx lr\n"); \
    }
DIVIDER(0) DIVIDER(1) DIVIDER(2) DIVIDER(3) DIVIDER(4) DIVIDER(5) DIVIDER(6) DIVIDER(7) DIVIDER(8)
static void (*const dividers[])(uint32_t, int32_t, int32_t, uint32_t *) = {
    divide_0, divide_1, divide_2, divide_3, divide_4, divide_5, divide_6, divide_7, divide_8,
};
#endif

static uint32_t since(uint32_t start, uint32_t end) { return (start - end) & 0xFFFFFF; }

static void systick_free(void)
{
    systick_hw->csr = 0;
    systick_hw->rvr = 0xFFFFFF;
    systick_hw->cvr = 0;
    systick_hw->csr = 5;
}

// Turns off every interrupt but those in keep (of the spare ones' word), and gives what was on.
struct enabled { uint32_t words[2]; };
static struct enabled only_spare(void)
{
#if PICO_RP2350
    struct enabled before = {{nvic_hw->iser[0], nvic_hw->iser[1]}};
    nvic_hw->icer[0] = nvic_hw->icer[1] = 0xFFFFFFFF;
#else
    struct enabled before = {{nvic_hw->iser, 0}};
    nvic_hw->icer = 0xFFFFFFFF;
#endif
    irq_set_enabled(SPARE_IRQ, true);
    irq_set_enabled(SPARE_IRQ + 1, true);
    return before;
}

static void restore(struct enabled before)
{
#if PICO_RP2350
    nvic_hw->icer[0] = nvic_hw->icer[1] = 0xFFFFFFFF;
    nvic_hw->iser[0] = before.words[0];
    nvic_hw->iser[1] = before.words[1];
#else
    nvic_hw->icer = 0xFFFFFFFF;
    nvic_hw->iser = before.words[0];
#endif
}

struct pend_result { uint32_t cycles[5]; };

static struct pend_result __no_inline_not_in_flash_func(pend_once)(void (*run)(uint32_t, uint32_t, uint32_t *), uint32_t address, uint32_t value)
{
    uint32_t reads[2] = {0, 0};
    for (int i = 0; 6 > i; ++i) handler_log[i] = 0;
    run(address, value, reads);
    struct pend_result result = {{since(reads[0], handler_log[0]), since(reads[0], handler_log[1]),
        since(reads[0], handler_log[2]), since(reads[0], handler_log[3]), since(reads[0], reads[1])}};
    return result;
}

static void print_pend(const char *name, struct pend_result r, bool two)
{
    printf("pend: %s: %lu %lu", name, (unsigned long)r.cycles[0], (unsigned long)r.cycles[1]);
    if (two) printf(" %lu %lu", (unsigned long)r.cycles[2], (unsigned long)r.cycles[3]);
    printf(" %lu\n", (unsigned long)r.cycles[4]);
}

static void set_floating_context(bool active)
{
#if PICO_RP2350
    if (active) __asm volatile("vmov s0, r0" ::: "s0");
    else __asm volatile("mrs r0, control\nbic r0, #4\nmsr control, r0\nisb" ::: "r0");
#endif
}

static void run_pend_tests(void)
{
    static uint32_t dummy;
    const uint32_t bit = 1u << (SPARE_IRQ & 31);
    acknowledge[0] = (uint32_t)&dummy;
    acknowledge[1] = 0;
    struct pend_result results[2][4];
    struct pend_result gpio[2];
    uint32_t saved = save_and_disable_interrupts();
    struct enabled before = only_spare();
    systick_free();
    restore_interrupts(saved);
    for (int floating = 0; RUNS_BY_CHIP > floating; ++floating)
        for (int i = 0; 4 > i; ++i)
        {
            set_floating_context(0 != floating);
            results[floating][i] = pend_once(0 == (i & 1) ? pend_barrier : pend_nops, PEND_REGISTER, 2 > i ? bit : 3 * bit);
        }
    // GPIO 6's rising edge.
    gpio_init(PIN);
    gpio_set_dir(PIN, true);
    irq_set_exclusive_handler(IO_IRQ_BANK0, first_handler);
    gpio_acknowledge_irq(PIN, 0xF);
    gpio_set_irq_enabled(PIN, GPIO_IRQ_EDGE_RISE, true);
    irq_set_enabled(IO_IRQ_BANK0, true);
    acknowledge[0] = (uint32_t)&io_bank0_hw->intr[PIN / 8];
    acknowledge[1] = GPIO_IRQ_EDGE_RISE << (4 * (PIN % 8));
    for (int i = 0; 2 > i; ++i)
    {
        set_floating_context(false);
        gpio_put(PIN, false);
        busy_wait_us_32(2);
        gpio[i] = pend_once(pend_nops, (uint32_t)&sio_hw->gpio_set, 1u << PIN);
    }
    gpio_set_irq_enabled(PIN, GPIO_IRQ_EDGE_RISE, false);
    irq_set_enabled(IO_IRQ_BANK0, false);
    irq_remove_handler(IO_IRQ_BANK0, first_handler);
    gpio_put(PIN, false);
    saved = save_and_disable_interrupts();
    restore(before);
    restore_interrupts(saved);
    for (int floating = 0; RUNS_BY_CHIP > floating; ++floating)
    {
        const char *names[2][4] = {{"one, barrier", "one, nops", "two, barrier", "two, nops"},
            {"one, barrier, floating point", "one, nops, floating point", "two, barrier, floating point", "two, nops, floating point"}};
        for (int i = 0; 4 > i; ++i) print_pend(names[floating][i], results[floating][i], 2 <= i);
    }
    print_pend("GPIO 6's edge, nops", gpio[0], false);
    print_pend("GPIO 6's edge again, nops", gpio[1], false);
}

static void run_span_tests(void)
{
    static uint32_t dummy;
    static const struct { const char *name; uint32_t (*run)(uint32_t); uint32_t address; } spans[] = {
        {"nothing", span_empty, 0}, {"8 nops", span_nops, 0}, {"4 ldr SYST_CVR", span_systick, 0},
        {"ldr SYST_CVR, str it", span_systick_store, (uint32_t)&dummy}, {"4 str SRAM", span_store, (uint32_t)&dummy},
        {"4 str a clear NVIC_ISPR", span_store, PEND_REGISTER}, {"dsb", span_dsb, 0}, {"isb", span_isb, 0}, {"dsb, isb", span_both, 0},
        {"str SRAM, dsb, isb", span_store_both, (uint32_t)&dummy}, {"str NVIC_ISPR, dsb, isb", span_store_both, PEND_REGISTER},
        {"blx the handler", span_call, (uint32_t)first_handler}, {"svc the handler", span_svc, 0}, {"svc the handler, 8 nops", span_svc_nops, 0},
    };
    acknowledge[0] = (uint32_t)&dummy;
    acknowledge[1] = 0;
    for (unsigned i = 0; sizeof spans / sizeof spans[0] > i; ++i)
    {
        set_floating_context(false);
        handler_log[0] = handler_log[1] = 0;
        uint32_t saved = save_and_disable_interrupts();
        if (span_svc == spans[i].run || span_svc_nops == spans[i].run) restore_interrupts(saved);
        uint32_t cycles = spans[i].run(spans[i].address);
        restore_interrupts(saved);
        printf("span: %s: %lu", spans[i].name, (unsigned long)(cycles & 0xFFFFFF));
        if (0 != handler_log[0]) printf(", in the handler %lu", (unsigned long)since(handler_log[0], handler_log[1]));
        printf("\n");
    }
}

static void run_systick_tests(void)
{
    enum { ROWS = sizeof rows / sizeof rows[0], TRIES = 6 };
    static uint32_t dummy, cycles[ROWS][TRIES];
    acknowledge[0] = (uint32_t)&systick_hw->csr;
    acknowledge[1] = 4;                         // the handler stops SysTick after its first read
    uint32_t saved = save_and_disable_interrupts();
    struct enabled before = only_spare();
    for (unsigned r = 0; ROWS > r; ++r)
        for (unsigned i = 0; TRIES > i; ++i)
        {
            systick_hw->csr = 0;
            systick_hw->rvr = 399 + i;
            handler_log[0] = 0;
            set_floating_context(false);
            __asm volatile("cpsie i\nisb");
            rows[r].run((uint32_t)bank_words);
            __asm volatile("cpsid i");
            cycles[r][i] = 399 + i - handler_log[0];
        }
    (void)dummy;
    systick_free();
    restore(before);
    restore_interrupts(saved);
    for (unsigned r = 0; ROWS > r; ++r)
    {
        printf("systick: %s:", rows[r].name);
        for (unsigned i = 0; TRIES > i; ++i) printf(" %lu", (unsigned long)cycles[r][i]);
        printf("\n");
    }
}

static void run_gpio_tests(void)
{
    gpio_init(PIN);
    gpio_set_dir(PIN, true);
#if PICO_RP2350
    volatile uint32_t *bypass = (volatile uint32_t *)(SYSCFG_BASE + SYSCFG_PROC_IN_SYNC_BYPASS_OFFSET);
#else
    volatile uint32_t *bypass = &syscfg_hw->proc_in_sync_bypass;
#endif
    for (int kind = 0; 2 * RUNS_BY_CHIP > kind; ++kind)
    {
        int bypassed = kind & 1;
        uint32_t (*const *read)(uint32_t, uint32_t, uint32_t) = 2 > kind ? readers : coprocessor_readers;
        uint32_t seen = 0;
        *bypass = 0 == bypassed ? 0 : 1u << PIN;
        for (int n = 0; 8 > n; ++n)
        {
            uint32_t saved = save_and_disable_interrupts();
            (void)read[n]((uint32_t)&sio_hw->gpio_set, (uint32_t)&sio_hw->gpio_in, 1u << PIN);     // so that the code is fetched once before
            sio_hw->gpio_clr = 1u << PIN;
            busy_wait_us_32(2);
            seen |= ((read[n]((uint32_t)&sio_hw->gpio_set, (uint32_t)&sio_hw->gpio_in, 1u << PIN) >> PIN) & 1) << n;
            restore_interrupts(saved);
        }
        printf("gpio: %s%s, after 0 to 7 nops:", 2 > kind ? "" : "coprocessor, ", 0 == bypassed ? "synchronized" : "bypassed");
        for (int n = 0; 8 > n; ++n) printf(" %lu", (unsigned long)((seen >> n) & 1));
        printf("\n");
    }
    *bypass = 0;
    gpio_put(PIN, false);
}

static void run_core1_tests(void)
{
    core1_address = 0;
    core1_running = 1;
    multicore_launch_core1(core1_main);
    while (0 != core1_running) {}
    busy_wait_us_32(5);
    printf("fifo: status before, an empty read, status after, status cleared: 0x%lx", (unsigned long)sio_hw->fifo_st);
    printf(" 0x%lx", (unsigned long)sio_hw->fifo_rd);
    printf(" 0x%lx", (unsigned long)sio_hw->fifo_st);
    sio_hw->fifo_st = 0;
    printf(" 0x%lx\n", (unsigned long)sio_hw->fifo_st);
    // Core 1 does not read its FIFO now.
    int depth = 0;
    while (32 > depth && 0 != (sio_hw->fifo_st & SIO_FIFO_ST_RDY_BITS))
    {
        sio_hw->fifo_wr = 0x100 + depth;
        ++depth;
    }
    printf("fifo: words until full, status: %d 0x%lx", depth, (unsigned long)sio_hw->fifo_st);
    sio_hw->fifo_wr = 0x999;
    printf(" 0x%lx\n", (unsigned long)sio_hw->fifo_st);
    sio_hw->fifo_st = 0;

    static const struct { const char *name; uint32_t mine, theirs; } pairs[] = {
        {"SRAM bank 0, core 1 idle", (uint32_t)&bank_words[0], 0},
        {"SRAM bank 0, core 1 the same bank", (uint32_t)&bank_words[0], (uint32_t)&bank_words[4]},
        {"SRAM bank 0, core 1 bank 1", (uint32_t)&bank_words[0], (uint32_t)&bank_words[1]},
        {"SYSCFG, core 1 idle", SYSCFG_BASE, 0},
        {"SYSCFG, core 1 the same", SYSCFG_BASE, SYSCFG_BASE},
        {"PIO0 FSTAT, core 1 the same", PIO0_BASE + 4, PIO0_BASE + 4},
        {"SIO GPIO_IN, core 1 the same", SIO_BASE + 4, SIO_BASE + 4},
    };
    for (unsigned i = 0; sizeof pairs / sizeof pairs[0] > i; ++i)
    {
        uint32_t cycles[4];
        tell_core1(pairs[i].theirs);
        uint32_t saved = save_and_disable_interrupts();
        for (int k = 0; 4 > k; ++k) cycles[k] = load_64(pairs[i].mine);
        restore_interrupts(saved);
        printf("shared: %s: %lu %lu %lu %lu\n", pairs[i].name, (unsigned long)cycles[0], (unsigned long)cycles[1], (unsigned long)cycles[2], (unsigned long)cycles[3]);
    }
    multicore_reset_core1();        // so that it makes no accesses during the other tests
}

static void narrow(const char *name, uint32_t address)
{
    volatile uint32_t *word = (volatile uint32_t *)address;
    uint32_t values[4];
    uint32_t before = *word;
    *word = 0;
    *(volatile uint8_t *)address = 0x5A;
    values[0] = *word;
    *word = 0;
    *(volatile uint8_t *)(address + 1) = 0x5A;
    values[1] = *word;
    *word = 0;
    *(volatile uint16_t *)address = 0x1234;
    values[2] = *word;
    *word = 0;
    *(volatile uint16_t *)(address + 2) = 0x1234;
    values[3] = *word;
    *word = before;
    printf("narrow: %s, byte 0x5A at +0 and +1, halfword 0x1234 at +0 and +2: 0x%lx 0x%lx 0x%lx 0x%lx\n", name, (unsigned long)values[0],
        (unsigned long)values[1], (unsigned long)values[2], (unsigned long)values[3]);
}

static void run_register_tests(void)
{
    reset_unreset_block_num_wait_blocking(RESET_PIO0);
    reset_unreset_block_num_wait_blocking(RESET_I2C1);
    reset_unreset_block_num_wait_blocking(RESET_UART1);
    narrow("WATCHDOG SCRATCH2", (uint32_t)&watchdog_hw->scratch[2]);
    narrow("PWM slice 7's CC", (uint32_t)&pwm_hw->slice[7].cc);
    narrow("DMA channel 11's READ_ADDR", (uint32_t)&dma_hw->ch[11].read_addr);
    narrow("PIO0 SM3 PINCTRL", (uint32_t)&pio0->sm[3].pinctrl);
    narrow("UART1 IBRD", (uint32_t)&uart1_hw->ibrd);
    narrow("I2C1 SAR", (uint32_t)&i2c1_hw->sar);
    narrow("SIO INTERP1 BASE0", (uint32_t)&interp1_hw->base[0]);
    uint8_t command[6] = {0x90, 0, 0, 0, 0, 0}, answer[6];
    uint32_t saved = save_and_disable_interrupts();
    flash_do_cmd(command, answer, sizeof command);
    restore_interrupts(saved);
    printf("flash: command 0x90's manufacturer and device: 0x%02x 0x%02x\n", answer[4], answer[5]);
    printf("probe: ROM at 0x3FFC, 0x4000, 0x7FFC, 0x8000, 0x10000: 0x%lx", (unsigned long)probe(0x3FFC));
    printf(" 0x%lx", (unsigned long)probe(0x4000));
    printf(" 0x%lx", (unsigned long)probe(0x7FFC));
    printf(" 0x%lx", (unsigned long)probe(0x8000));
    printf(" 0x%lx\n", (unsigned long)probe(0x10000));
#if PICO_RP2350
    printf("register: GITREF_RP2350 0x%lx\n", (unsigned long)sysinfo_hw->gitref_rp2350);
    printf("register: DWT_CTRL 0x%lx\n", (unsigned long)*(volatile uint32_t *)0xe0001000);
    // TIMER1 with LOCKED set: which registers still take a write. A reset of the block clears LOCKED.
    reset_unreset_block_num_wait_blocking(RESET_TIMER1);
    timer1_hw->locked = 1;
    timer1_hw->dbgpause = 0;
    timer1_hw->pause = 1;
    timer1_hw->source = 1;
    timer1_hw->intf = 1;
    timer1_hw->inte = 1;
    printf("locked: DBGPAUSE, PAUSE, SOURCE, INTF, INTE after writes of 0, 1, 1, 1, 1: 0x%lx 0x%lx 0x%lx 0x%lx 0x%lx", (unsigned long)timer1_hw->dbgpause,
        (unsigned long)timer1_hw->pause, (unsigned long)timer1_hw->source, (unsigned long)timer1_hw->intf, (unsigned long)timer1_hw->inte);
    timer1_hw->locked = 0;
    printf(", LOCKED after 0 0x%lx\n", (unsigned long)timer1_hw->locked);
    reset_unreset_block_num_wait_blocking(RESET_TIMER1);
#else
    static const struct { int32_t dividend, divisor; } operands[] = {{-1000000, 7}, {1000000, -7}, {-1000000, -7}};
    for (unsigned k = 0; 3 > k; ++k)
    {
        uint32_t values[9][2];
        uint32_t saved_state = save_and_disable_interrupts();
        for (int n = 0; 9 > n; ++n) dividers[n](SIO_BASE, operands[k].dividend, operands[k].divisor, values[n]);
        restore_interrupts(saved_state);
        printf("divide: %ld / %ld, REMAINDER then QUOTIENT after 0 to 8 nops:", (long)operands[k].dividend, (long)operands[k].divisor);
        for (int n = 0; 9 > n; ++n) printf(" 0x%lx,0x%lx", (unsigned long)values[n][0], (unsigned long)values[n][1]);
        printf("\n");
    }
#endif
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
    exception_set_exclusive_handler(HARDFAULT_EXCEPTION, skip_fault);
    exception_set_exclusive_handler(SVCALL_EXCEPTION, first_handler);
    exception_set_exclusive_handler(SYSTICK_EXCEPTION, first_handler);
    irq_set_exclusive_handler(SPARE_IRQ, first_handler);
    irq_set_exclusive_handler(SPARE_IRQ + 1, second_handler);
    unreset_block_num_wait_blocking(RESET_PWM);
    unreset_block_num_wait_blocking(RESET_DMA);
    systick_free();
    multicore_reset_core1();
    for (;;)
    {
        STAGE(IDLE);
        sleep_ms(3000);
        STAGE(0);
        watchdog_update();
        printf("RP core, clk_sys %lu Hz\n", (unsigned long)clock_get_hz(clk_sys));
        STAGE(1);
        run_pend_tests();
        run_span_tests();
        STAGE(2);
        run_systick_tests();
        STAGE(3);
        run_gpio_tests();
        STAGE(4);
        run_core1_tests();
        STAGE(5);
        run_register_tests();
        STAGE(0);
        printf("== end\n\n");
        stdio_flush();
        watchdog_update();
    }
}
