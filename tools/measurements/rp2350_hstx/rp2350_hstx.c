// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// What HSTX puts on its pins, GPIO 12 to 19, which nothing may drive or load. A PIO program samples the 8 pins each
// cycle of clk_sys (150 MHz) while clk_hstx runs at a third of it, so a cycle of clk_hstx lasts 3 samples. Each test
// fills the FIFO, starts HSTX, and prints the pins' bytes (GPIO 12 is bit 0) as value*samples.

#include <stdio.h>
#include "hardware/clocks.h"
#include "hardware/dma.h"
#include "hardware/pio.h"
#include "hardware/structs/hstx_ctrl.h"
#include "hardware/structs/hstx_fifo.h"
#include "hardware/watchdog.h"
#include "pico/stdlib.h"

#define FIRST_PIN 12
#define PINS 8
#define SAMPLE_WORDS 150
#define EN 1u
#define EXPAND 2u
#define COUPLED_PIO1 (1u << 4 | 1u << 5)
#define CSR(clkdiv, clkphase, n_shifts, shift)                                                                         \
    ((uint32_t)(clkdiv) << 28 | (uint32_t)(clkphase) << 24 | (uint32_t)((n_shifts) & 31) << 16 | (uint32_t)(shift) << 8)
#define BYTES(n_shifts) CSR(1, 0, n_shifts, 8)
#define EXPAND_SHIFT(enc_n, enc_shift, raw_n, raw_shift)                                                               \
    ((uint32_t)((enc_n) & 31) << 24 | (uint32_t)(enc_shift) << 16 | (uint32_t)((raw_n) & 31) << 8 | (uint32_t)(raw_shift))
#define TMDS_LANES(bits0, rot0, bits1, rot1, bits2, rot2)                                                              \
    ((uint32_t)((bits2) - 1) << 21 | (uint32_t)(rot2) << 16 | (uint32_t)((bits1) - 1) << 13 | (uint32_t)(rot1) << 8        \
     | (uint32_t)((bits0) - 1) << 5 | (uint32_t)(rot0))
#define RAW 0x0000u
#define RAW_REPEAT 0x1000u
#define TMDS 0x2000u
#define TMDS_REPEAT 0x3000u
#define NOP 0xF000u

enum pins { STRAIGHT, DDR, CLOCK, INVERTED };

struct test
{
    const char *name;
    uint32_t csr, expand_shift, expand_tmds;
    int count;
    uint32_t words[8];
    enum pins pins;
    uint32_t late; // A word written once the others have gone, when not 0.
    int restart_count; // Words written after EN has been cleared and before it is set again.
    uint32_t restart_words[4];
};

#define RGB888 TMDS_LANES(8, 0, 8, 8, 8, 16)
#define RGB565 TMDS_LANES(5, 29, 6, 3, 5, 8)

static const struct test tests[] = {
    {"no expander, 2 words", BYTES(4), 0, 0, 2, {0x44332211, 0x88776655}, STRAIGHT, 0},
    {"no expander, N_SHIFTS 6", BYTES(6), 0, 0, 2, {0x44332211, 0x88776655}, STRAIGHT, 0},
    {"no expander, a late word", BYTES(4), 0, 0, 1, {0x44332211}, STRAIGHT, 0xAA998877},
    {"no expander, N_SHIFTS 1", BYTES(1), 0, 0, 4, {0x11, 0x22, 0x33, 0x44}, STRAIGHT, 0},
    {"DDR: SEL_P 0-7, SEL_N 8-15, SHIFT 16", CSR(1, 0, 2, 16), 0, 0, 2, {0x44332211, 0x88776655}, DDR, 0},
    {"inverted", BYTES(4), 0, 0, 1, {0x44332211}, INVERTED, 0},
    {"RAW 2", BYTES(4) | EXPAND, EXPAND_SHIFT(1, 0, 1, 0), 0, 3, {RAW | 2, 0x44332211, 0x88776655}, STRAIGHT, 0},
    {"RAW 1, RAW 1, N_SHIFTS 1", BYTES(1) | EXPAND, EXPAND_SHIFT(1, 0, 1, 0), 0, 6,
     {RAW | 1, 0x11, RAW | 1, 0x22, RAW | 1, 0x33}, STRAIGHT, 0},
    {"RAW 1, RAW 1, N_SHIFTS 2", BYTES(2) | EXPAND, EXPAND_SHIFT(1, 0, 1, 0), 0, 6,
     {RAW | 1, 0x1211, RAW | 1, 0x2221, RAW | 1, 0x3231}, STRAIGHT, 0},
    {"RAW 1, RAW 1, N_SHIFTS 3", BYTES(3) | EXPAND, EXPAND_SHIFT(1, 0, 1, 0), 0, 6,
     {RAW | 1, 0x131211, RAW | 1, 0x232221, RAW | 1, 0x333231}, STRAIGHT, 0},
    {"RAW 5, N_SHIFTS 1", BYTES(1) | EXPAND, EXPAND_SHIFT(1, 0, 1, 0), 0, 6, {RAW | 5, 0x11, 0x22, 0x33, 0x44, 0x55},
     STRAIGHT, 0},
    {"RAW 1, NOP, RAW 1, N_SHIFTS 1", BYTES(1) | EXPAND, EXPAND_SHIFT(1, 0, 1, 0), 0, 5,
     {RAW | 1, 0x11, NOP, RAW | 1, 0x22}, STRAIGHT, 0},
    {"RAW 1, 3 NOPs, RAW 1, N_SHIFTS 1", BYTES(1) | EXPAND, EXPAND_SHIFT(1, 0, 1, 0), 0, 7,
     {RAW | 1, 0x11, NOP, NOP | 5, NOP, RAW | 1, 0x22}, STRAIGHT, 0},
    {"RAW 8, RAW_N_SHIFTS 4, RAW_SHIFT 8, N_SHIFTS 1", BYTES(1) | EXPAND, EXPAND_SHIFT(1, 0, 4, 8), 0, 3,
     {RAW | 8, 0x44332211, 0x88776655}, STRAIGHT, 0},
    {"RAW 3 of RAW_N_SHIFTS 4, then RAW 2, N_SHIFTS 2", BYTES(2) | EXPAND, EXPAND_SHIFT(1, 0, 4, 8), 0, 4,
     {RAW | 3, 0x44332211, RAW | 2, 0x88776655}, STRAIGHT, 0},
    {"RAW_REPEAT 6, RAW_SHIFT 4, RAW_N_SHIFTS 2, N_SHIFTS 1", BYTES(1) | EXPAND, EXPAND_SHIFT(1, 0, 2, 4), 0, 4,
     {RAW_REPEAT | 6, 0x87654321, RAW | 1, 0xEE}, STRAIGHT, 0},
    {"RAW_REPEAT 0, N_SHIFTS 1, then RAW 1", BYTES(1) | EXPAND, EXPAND_SHIFT(1, 0, 1, 8), 0, 4,
     {RAW_REPEAT, 0x44332211, RAW | 1, 0xEE}, STRAIGHT, 0},
    {"RAW 0, 3 words", BYTES(1) | EXPAND, EXPAND_SHIFT(1, 0, 1, 0), 0, 4, {RAW, 0x11, 0x1022, 0xF033}, STRAIGHT, 0},
    {"opcode 4, count 2", BYTES(4) | EXPAND, EXPAND_SHIFT(1, 0, 1, 0), 0, 5, {0x4002, 0x44332211, 0x88776655, RAW | 1, 0xEE},
     STRAIGHT, 0},
    {"opcode 5, count 2", BYTES(4) | EXPAND, EXPAND_SHIFT(1, 0, 1, 0), 0, 5, {0x5002, 0x44332211, 0x88776655, RAW | 1, 0xEE},
     STRAIGHT, 0},
    {"opcode 14, count 2", BYTES(4) | EXPAND, EXPAND_SHIFT(1, 0, 1, 0), 0, 5,
     {0xE002, 0x44332211, 0x88776655, RAW | 1, 0xEE}, STRAIGHT, 0},
    {"command's upper half set", BYTES(4) | EXPAND, EXPAND_SHIFT(1, 0, 1, 0), 0, 2, {0xFFFF0001, 0x44332211}, STRAIGHT, 0},
    {"TMDS 4, 24-bit color", BYTES(4) | EXPAND, EXPAND_SHIFT(1, 0, 1, 0), RGB888, 5,
     {TMDS | 4, 0x00102030, 0x00FF8001, 0x00102030, 0x00102030}, STRAIGHT, 0},
    {"TMDS_REPEAT 6", BYTES(4) | EXPAND, EXPAND_SHIFT(1, 0, 1, 0), RGB888, 2, {TMDS_REPEAT | 6, 0x00102030}, STRAIGHT, 0},
    {"TMDS_REPEAT 2, TMDS_REPEAT 2", BYTES(4) | EXPAND, EXPAND_SHIFT(1, 0, 1, 0), RGB888, 4,
     {TMDS_REPEAT | 2, 0x00102030, TMDS_REPEAT | 2, 0x00102030}, STRAIGHT, 0},
    {"TMDS_REPEAT 1, NOP, TMDS_REPEAT 2", BYTES(4) | EXPAND, EXPAND_SHIFT(1, 0, 1, 0), RGB888, 5,
     {TMDS_REPEAT | 1, 0x00102030, NOP, TMDS_REPEAT | 2, 0x00102030}, STRAIGHT, 0},
    {"TMDS_REPEAT 1, RAW 1, TMDS_REPEAT 2", BYTES(4) | EXPAND, EXPAND_SHIFT(1, 0, 1, 0), RGB888, 6,
     {TMDS_REPEAT | 1, 0x00102030, RAW | 1, 0x11111111, TMDS_REPEAT | 2, 0x00102030}, STRAIGHT, 0},
    {"TMDS 6, RGB565, ENC_N_SHIFTS 2, ENC_SHIFT 16", BYTES(4) | EXPAND, EXPAND_SHIFT(2, 16, 1, 0), RGB565, 4,
     {TMDS | 6, 0x1234ABCD, 0xF81F07E0, 0xFFFF0000}, STRAIGHT, 0},
    {"clock, CLKDIV 4, CLKPHASE 0", CSR(4, 0, 6, 8), 0, 0, 2, {0x44332211, 0x08070605}, CLOCK, 0},
    {"clock, CLKDIV 4, CLKPHASE 2", CSR(4, 2, 6, 8), 0, 0, 2, {0x44332211, 0x08070605}, CLOCK, 0},
    {"clock, CLKDIV 4, CLKPHASE 6", CSR(4, 6, 6, 8), 0, 0, 2, {0x44332211, 0x08070605}, CLOCK, 0},
    {"clock, CLKDIV 3, CLKPHASE 1", CSR(3, 1, 6, 8), 0, 0, 2, {0x44332211, 0x08070605}, CLOCK, 0},
    {"clock, CLKDIV 1, CLKPHASE 1", CSR(1, 1, 6, 8), 0, 0, 1, {0x44332211}, CLOCK, 0},
    {"clock, CLKDIV 4, a late word", CSR(4, 0, 6, 8), 0, 0, 1, {0x44332211}, CLOCK, 0x08070605},
    {"RAW 3, a late word, N_SHIFTS 1", BYTES(1) | EXPAND, EXPAND_SHIFT(1, 0, 1, 0), 0, 3, {RAW | 3, 0x11, 0x22}, STRAIGHT,
     0x33},
    {"opcode 4, count 4, ENC 2 by 8, RAW 4 by 16", BYTES(1) | EXPAND, EXPAND_SHIFT(2, 8, 4, 16), 0, 3,
     {0x4004, 0x44332211, 0x88776655}, STRAIGHT, 0},
    {"opcode 15 with a count, then RAW 1", BYTES(1) | EXPAND, EXPAND_SHIFT(1, 0, 1, 0), 0, 3, {NOP | 3, RAW | 1, 0x55},
     STRAIGHT, 0},
    {"TMDS_REPEAT 5, ENC_N_SHIFTS 2, ENC_SHIFT 8", BYTES(4) | EXPAND, EXPAND_SHIFT(2, 8, 1, 0), RGB888, 2,
     {TMDS_REPEAT | 5, 0x00102030}, STRAIGHT, 0},
    {"TMDS_REPEAT 1, opcode 4, TMDS_REPEAT 2", BYTES(4) | EXPAND, EXPAND_SHIFT(1, 0, 1, 0), RGB888, 6,
     {TMDS_REPEAT | 1, 0x00102030, 0x4001, 0x11111111, TMDS_REPEAT | 2, 0x00102030}, STRAIGHT, 0},
    {"TMDS_REPEAT 1, EN clear and set, TMDS_REPEAT 2", BYTES(4) | EXPAND, EXPAND_SHIFT(1, 0, 1, 0), RGB888, 2,
     {TMDS_REPEAT | 1, 0x00102030}, STRAIGHT, 0, 2, {TMDS_REPEAT | 2, 0x00102030}},
    {"RAW_REPEAT 0, EN clear and set, RAW 1", BYTES(4) | EXPAND, EXPAND_SHIFT(1, 0, 1, 0), 0, 2, {RAW_REPEAT, 0x11111111},
     STRAIGHT, 0, 2, {RAW | 1, 0x88776655}},
    {"no expander, EN clear and set, 1 word", BYTES(6), 0, 0, 1, {0x44332211}, STRAIGHT, 0, 1, {0x88776655}},
    {"clock, CLKDIV 4, CLKPHASE 0, N_SHIFTS 5, EN clear and set", CSR(4, 0, 5, 8), 0, 0, 1, {0x44332211}, CLOCK, 0, 1,
     {0x08070605}},
};
#define TESTS (sizeof tests / sizeof tests[0])

static uint32_t samples[SAMPLE_WORDS];
static uint sampler_offset;
static int channel;

static void __no_inline_not_in_flash_func(start_sampling)(void)
{
    pio_sm_set_enabled(pio2, 0, false);
    pio_sm_clear_fifos(pio2, 0);
    pio_sm_restart(pio2, 0);
    pio_sm_exec(pio2, 0, pio_encode_jmp(sampler_offset));
    dma_channel_set_write_addr(channel, samples, false);
    dma_channel_set_trans_count(channel, SAMPLE_WORDS, true);
    pio_sm_set_enabled(pio2, 0, true);
}

static void print_samples(const char *name)
{
    const uint8_t *bytes = (const uint8_t *)samples;
    printf("%s:", name);
    int start = 0, runs = 0;
    for (int i = 1; 4 * SAMPLE_WORDS >= i && 70 > runs; ++i)
    {
        if (4 * SAMPLE_WORDS > i && bytes[i] == bytes[start]) continue;
        // The first run's length depends on when HSTX was enabled, and the last one's on the end of the samples.
        if (0 == start || 4 * SAMPLE_WORDS == i) printf(" %02x*", bytes[start]);
        else printf(" %02x*%d", bytes[start], i - start);
        start = i;
        ++runs;
    }
    printf("\n");
    stdio_flush();
}

static void __no_inline_not_in_flash_func(launch)(const struct test *test)
{
    start_sampling();
    hstx_ctrl_hw->csr = test->csr | EN;
    if (0 != test->late)
    {
        busy_wait_at_least_cycles(100);
        hstx_fifo_hw->fifo = test->late;
    }
    if (0 != test->restart_count)
    {
        busy_wait_at_least_cycles(100);
        hstx_ctrl_hw->csr = test->csr;
        busy_wait_at_least_cycles(20);
        for (int i = 0; test->restart_count > i; ++i) hstx_fifo_hw->fifo = test->restart_words[i];
        busy_wait_at_least_cycles(20);
        hstx_ctrl_hw->csr = test->csr | EN;
    }
    dma_channel_wait_for_finish_blocking(channel);
}

static void run_test(const struct test *test)
{
    hstx_ctrl_hw->csr = 0;
    reset_block_num(RESET_HSTX);
    unreset_block_num_wait_blocking(RESET_HSTX);
    for (int pin = 0; PINS > pin; ++pin)
    {
        uint32_t value = (uint32_t)pin | (uint32_t)pin << 8;
        if (DDR == test->pins) value = (uint32_t)pin | (uint32_t)(pin + 8) << 8;
        if (INVERTED == test->pins && 4 <= pin) value |= 1u << 16;
        if (CLOCK == test->pins && 7 == pin) value = 1u << 17;
        if (CLOCK == test->pins && 6 == pin) value = 1u << 17 | 1u << 16;
        hstx_ctrl_hw->bit[pin] = value;
    }
    hstx_ctrl_hw->expand_shift = test->expand_shift;
    hstx_ctrl_hw->expand_tmds = test->expand_tmds;
    for (int i = 0; test->count > i; ++i) hstx_fifo_hw->fifo = test->words[i];
    busy_wait_us(5);
    launch(test);
    print_samples(test->name);
}

/// Whether each pin follows the pad's pull, so that nothing else holds it. Erratum E9 (stepping A2) holds a pad that has
/// been high against its pull-down while its input is enabled, so the input stays off until just before that read.
static bool pins_free(void)
{
    uint32_t with_pull_up = 0, with_pull_down = 0;
    for (int pin = FIRST_PIN; FIRST_PIN + PINS > pin; ++pin)
    {
        gpio_init(pin);
        gpio_pull_up(pin);
        busy_wait_us(50);
        with_pull_up |= (uint32_t)gpio_get(pin) << (pin - FIRST_PIN);
        gpio_set_input_enabled(pin, false);
        gpio_pull_down(pin);
        busy_wait_us(50);
        gpio_set_input_enabled(pin, true);
        with_pull_down |= (uint32_t)gpio_get(pin) << (pin - FIRST_PIN);
    }
    printf("GPIO 12 to 19 read 0x%02lx pulled up and 0x%02lx pulled down\n", (unsigned long)with_pull_up,
           (unsigned long)with_pull_down);
    return 0xFF == with_pull_up && 0 == with_pull_down;
}

/// Coupled mode: PIO1's outputs 12 to 19 reach the crossbar's inputs 24 to 31. GPIO 12 to 15 show outputs 16 to 19 through HSTX,
/// and GPIO 16 to 19 show them from PIO1 itself, so that a sample holds both.
static void run_coupled(void)
{
    static const uint16_t toggles[] = {0xE00F /* set pins, 15 */, 0xE000 /* set pins, 0 */, 0xE305 /* set pins, 5 [3] */,
                                       0xE20A /* set pins, 10 [2] */};
    const pio_program_t program = {.instructions = toggles, .length = 4, .origin = -1};
    hstx_ctrl_hw->csr = 0;
    clock_configure(clk_hstx, 0, CLOCKS_CLK_HSTX_CTRL_AUXSRC_VALUE_CLK_SYS, SYS_CLK_HZ, SYS_CLK_HZ);
    for (int pin = 0; 4 > pin; ++pin) hstx_ctrl_hw->bit[pin] = (uint32_t)(28 + pin) | (uint32_t)(28 + pin) << 8;
    uint offset = pio_add_program(pio1, &program);
    pio_sm_config config = pio_get_default_sm_config();
    sm_config_set_wrap(&config, offset, offset + 3);
    sm_config_set_set_pins(&config, FIRST_PIN + 4, 4);
    for (int pin = FIRST_PIN + 4; FIRST_PIN + PINS > pin; ++pin) pio_gpio_init(pio1, pin);
    pio_sm_set_consecutive_pindirs(pio1, 0, FIRST_PIN + 4, 4, true);
    pio_sm_init(pio1, 0, offset, &config);
    for (int enabled = 0; 2 > enabled; ++enabled)
    {
        hstx_ctrl_hw->csr = COUPLED_PIO1 | (enabled ? EN : 0);
        busy_wait_us(1);
        start_sampling();
        pio_sm_set_enabled(pio1, 0, true);
        dma_channel_wait_for_finish_blocking(channel);
        pio_sm_set_enabled(pio1, 0, false);
        print_samples(enabled ? "coupled to PIO1, EN set" : "coupled to PIO1, EN clear");
    }
    hstx_ctrl_hw->csr = 0;
    pio_remove_program(pio1, &program, offset);
    clock_configure_int_divider(clk_hstx, 0, CLOCKS_CLK_HSTX_CTRL_AUXSRC_VALUE_CLK_SYS, SYS_CLK_HZ, 3);
    for (int pin = FIRST_PIN + 4; FIRST_PIN + PINS > pin; ++pin) gpio_set_function(pin, GPIO_FUNC_HSTX);
}

int main(void)
{
    stdio_init_all();
    watchdog_enable(8000, true);
    sleep_ms(3000);
    watchdog_update();
    clock_configure_int_divider(clk_hstx, 0, CLOCKS_CLK_HSTX_CTRL_AUXSRC_VALUE_CLK_SYS, SYS_CLK_HZ, 3);
    unreset_block_num_wait_blocking(RESET_HSTX);

    // in pins, 8: one sample a cycle, packed by autopush into words, the first sample in the low byte.
    static const uint16_t sample[] = {0x4008};
    const pio_program_t sampler = {.instructions = sample, .length = 1, .origin = -1};
    sampler_offset = pio_add_program(pio2, &sampler);
    pio_sm_config config = pio_get_default_sm_config();
    sm_config_set_wrap(&config, sampler_offset, sampler_offset);
    sm_config_set_in_pins(&config, FIRST_PIN);
    sm_config_set_in_shift(&config, true, true, 32);
    sm_config_set_fifo_join(&config, PIO_FIFO_JOIN_RX);
    pio_sm_init(pio2, 0, sampler_offset, &config);
    channel = dma_claim_unused_channel(true);
    dma_channel_config dma = dma_channel_get_default_config(channel);
    channel_config_set_read_increment(&dma, false);
    channel_config_set_write_increment(&dma, true);
    channel_config_set_dreq(&dma, pio_get_dreq(pio2, 0, false));
    dma_channel_configure(channel, &dma, samples, &pio2->rxf[0], SAMPLE_WORDS, false);

    for (;;)
    {
        watchdog_update();
        sleep_ms(1500);
        printf("RP2350 HSTX pins, clk_sys %lu Hz, clk_hstx %lu Hz\n", (unsigned long)clock_get_hz(clk_sys),
               (unsigned long)clock_get_hz(clk_hstx));
        if (!pins_free())
        {
            printf("GPIO 12 to 19 are not free: nothing driven\n== end\n");
            continue;
        }
        for (int pin = FIRST_PIN; FIRST_PIN + PINS > pin; ++pin)
        {
            gpio_disable_pulls(pin);
            gpio_set_drive_strength(pin, GPIO_DRIVE_STRENGTH_2MA);
            gpio_set_function(pin, GPIO_FUNC_HSTX);
        }
        watchdog_update();
        for (unsigned i = 0; TESTS > i; ++i)
        {
            run_test(&tests[i]);
            watchdog_update();
        }
        run_coupled();
        printf("== end\n");
        for (int pin = FIRST_PIN; FIRST_PIN + PINS > pin; ++pin) gpio_deinit(pin);
    }
}
