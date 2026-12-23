// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// Behavior of blocks that the RP2040 and the RP2350 share, on GPIO 12 to 19, which nothing may drive or load: the GPIO
// interrupt override and the bus keeper, a paused DMA channel and its DREQ counter, the PWM's phase-correct count and B
// input, the ADC's start and fractional pacing, the SPI's frames and receive timeout, and PIO's OUT_STICKY. A PIO program
// samples the 8 pins each cycle of clk_sys (150 MHz, as clk_peri is); a waveform prints as value*samples, GPIO 12 in bit 0.

#include <stdio.h>
#include "hardware/adc.h"
#include "hardware/clocks.h"
#include "hardware/dma.h"
#include "hardware/pio.h"
#include "hardware/pwm.h"
#include "hardware/spi.h"
#include "hardware/structs/systick.h"
#include "hardware/sync.h"
#include "hardware/watchdog.h"
#include "pico/stdlib.h"

#define FIRST_PIN 12
#define PINS 8
#define SAMPLE_WORDS 200
#define RAM(name) __no_inline_not_in_flash_func(name)

static uint32_t samples[SAMPLE_WORDS];
static uint sampler_offset;
static int sampler_channel;

static void RAM(start_sampling)(void)
{
    pio_sm_set_enabled(pio2, 0, false);
    pio_sm_clear_fifos(pio2, 0);
    pio_sm_restart(pio2, 0);
    pio_sm_exec(pio2, 0, pio_encode_jmp(sampler_offset));
    dma_channel_set_write_addr(sampler_channel, samples, false);
    dma_channel_set_trans_count(sampler_channel, SAMPLE_WORDS, true);
    pio_sm_set_enabled(pio2, 0, true);
}

static void print_samples(const char *name, uint8_t mask, int most_runs)
{
    dma_channel_wait_for_finish_blocking(sampler_channel);
    const uint8_t *bytes = (const uint8_t *)samples;
    printf("%s:", name);
    int start = 0;
    for (int i = 1, runs = 0; 4 * SAMPLE_WORDS >= i && most_runs > runs; ++i)
    {
        if (4 * SAMPLE_WORDS > i && (bytes[i] & mask) == (bytes[start] & mask)) continue;
        if (0 == start || 4 * SAMPLE_WORDS == i) printf(" %02x*", bytes[start] & mask);
        else printf(" %02x*%d", bytes[start] & mask, i - start);
        start = i;
        ++runs;
    }
    printf("\n");
    stdio_flush();
}

static void setup_sampler(void)
{
    static const uint16_t sample[] = {0x4008}; // in pins, 8
    const pio_program_t program = {.instructions = sample, .length = 1, .origin = -1};
    sampler_offset = pio_add_program(pio2, &program);
    pio_sm_config config = pio_get_default_sm_config();
    sm_config_set_wrap(&config, sampler_offset, sampler_offset);
    sm_config_set_in_pins(&config, FIRST_PIN);
    sm_config_set_in_shift(&config, true, true, 32);
    sm_config_set_fifo_join(&config, PIO_FIFO_JOIN_RX);
    pio_sm_init(pio2, 0, sampler_offset, &config);
    sampler_channel = dma_claim_unused_channel(true);
    dma_channel_config dma = dma_channel_get_default_config(sampler_channel);
    channel_config_set_read_increment(&dma, false);
    channel_config_set_write_increment(&dma, true);
    channel_config_set_dreq(&dma, pio_get_dreq(pio2, 0, false));
    dma_channel_configure(sampler_channel, &dma, samples, &pio2->rxf[0], SAMPLE_WORDS, false);
}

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
        gpio_set_drive_strength(pin, GPIO_DRIVE_STRENGTH_2MA);
    }
    printf("GPIO 12 to 19 read 0x%02lx pulled up and 0x%02lx pulled down\n", (unsigned long)with_pull_up,
           (unsigned long)with_pull_down);
    return 0xFF == with_pull_up && 0 == with_pull_down;
}

// --- GPIO: IRQOVER's effect on STATUS and on INTR, whose nibble for GPIO 14 is bits 24 to 27 of INTR1.
static void run_irqover(void)
{
    const uint pin = 14;
    gpio_init(pin);
    gpio_set_dir(pin, true);
    for (uint32_t override = 0; 4 > override; ++override)
    {
        gpio_put(pin, false);
        hw_write_masked(&io_bank0_hw->io[pin].ctrl, override << 28, 3u << 28);
        busy_wait_us(1);
        printf("irqover %lu:", (unsigned long)override);
        for (int level = 0; 2 > level; ++level)
        {
            gpio_put(pin, level);
            busy_wait_us(1);
            printf(" pin %d STATUS 0x%08lx INTR %lx,", level, (unsigned long)io_bank0_hw->io[pin].status,
                   (unsigned long)(io_bank0_hw->intr[1] >> 24 & 0xF));
            io_bank0_hw->intr[1] = 0xCu << 24;
            printf(" cleared %lx,", (unsigned long)(io_bank0_hw->intr[1] >> 24 & 0xF));
        }
        gpio_put(pin, false);
        busy_wait_us(1);
        printf(" pin 0 again INTR %lx", (unsigned long)(io_bank0_hw->intr[1] >> 24 & 0xF));
        io_bank0_hw->intr[1] = 0xCu << 24;
        // The override itself taken away.
        hw_write_masked(&io_bank0_hw->io[pin].ctrl, 0, 3u << 28);
        busy_wait_us(1);
        printf(", override cleared INTR %lx\n", (unsigned long)(io_bank0_hw->intr[1] >> 24 & 0xF));
        io_bank0_hw->intr[1] = 0xCu << 24;
    }
    // The input override and the pad's input enable, which feed the peripherals.
    for (uint32_t inover = 0; 4 > inover; ++inover)
    {
        hw_write_masked(&io_bank0_hw->io[pin].ctrl, inover << 16, 3u << 16);
        printf("inover %lu:", (unsigned long)inover);
        for (int level = 0; 2 > level; ++level)
        {
            gpio_put(pin, level);
            busy_wait_us(1);
            io_bank0_hw->intr[1] = 0xCu << 24;
            printf(" pin %d INTR %lx GPIO_IN %d,", level, (unsigned long)(io_bank0_hw->intr[1] >> 24 & 0xF), gpio_get(pin));
        }
        printf("\n");
    }
    hw_write_masked(&io_bank0_hw->io[pin].ctrl, 0, 3u << 16);
    gpio_set_input_enabled(pin, false);
    busy_wait_us(1);
    printf("pin 1, input disabled: INTR %lx", (unsigned long)(io_bank0_hw->intr[1] >> 24 & 0xF));
    gpio_set_input_enabled(pin, true);
    io_bank0_hw->intr[1] = 0xCu << 24;
    printf(", enabled and cleared %lx\n", (unsigned long)(io_bank0_hw->intr[1] >> 24 & 0xF));
    // IRQTOPROC with an interrupt enabled for core 0, with the NVIC's interrupt off.
    io_bank0_hw->proc0_irq_ctrl.inte[1] = 2u << 24; // LEVEL_HIGH
    gpio_put(pin, true);
    busy_wait_us(1);
    printf("LEVEL_HIGH enabled, pin 1: STATUS 0x%08lx INTS %lx\n", (unsigned long)io_bank0_hw->io[pin].status,
           (unsigned long)(io_bank0_hw->proc0_irq_ctrl.ints[1] >> 24 & 0xF));
    io_bank0_hw->proc0_irq_ctrl.inte[1] = 0;
    gpio_deinit(pin);
}

static void run_bus_keeper(void)
{
    const uint pin = 15;
    for (int level = 0; 2 > level; ++level)
    {
        gpio_init(pin);
        gpio_set_pulls(pin, true, true);
        gpio_put(pin, level);
        gpio_set_dir(pin, true);
        busy_wait_us(10);
        gpio_set_dir(pin, false);
        printf("bus keeper, pin left at %d: after 0 us %d", level, gpio_get(pin));
        busy_wait_us(100);
        printf(", 100 us %d", gpio_get(pin));
        sleep_ms(10);
        printf(", 10 ms %d\n", gpio_get(pin));
    }
    gpio_deinit(pin);
}

// --- DMA: a channel paced by timer 0 (one transfer each 1500 cycles), paused by clearing EN.
static uint32_t dma_source[16], dma_target[16];

static void run_dma(void)
{
    int channel = dma_claim_unused_channel(true);
    dma_channel_hw_t *hw = &dma_hw->ch[channel];
    dma_timer_claim(0);
    dma_timer_set_fraction(0, 1, 1500);
    dma_channel_config config = dma_channel_get_default_config(channel);
    channel_config_set_read_increment(&config, true);
    channel_config_set_write_increment(&config, true);
    channel_config_set_dreq(&config, dma_get_timer_dreq(0));
    dma_hw->intr = 1u << channel;
    dma_channel_configure(channel, &config, dma_target, dma_source, 10, true);
    busy_wait_us(35);
    hw_clear_bits(&hw->al1_ctrl, DMA_CH0_CTRL_TRIG_EN_BITS);
    uint32_t count = hw->transfer_count;
    busy_wait_us(200);
    printf("DMA EN cleared: count %lu, 200 us later %lu, BUSY %d, INTR %d, CTDREQ %lu\n", (unsigned long)count,
           (unsigned long)hw->transfer_count, dma_channel_is_busy(channel), 0 != (dma_hw->intr & 1u << channel),
           (unsigned long)dma_debug_hw->ch[channel].dbg_ctdreq);
    hw_set_bits(&hw->al1_ctrl, DMA_CH0_CTRL_TRIG_EN_BITS);
    busy_wait_us(1);
    count = hw->transfer_count;
    printf("EN set: 1 us later count %lu, CTDREQ %lu", (unsigned long)count,
           (unsigned long)dma_debug_hw->ch[channel].dbg_ctdreq);
    busy_wait_us(200);
    printf(", 200 us later %lu, BUSY %d, INTR %d\n", (unsigned long)hw->transfer_count, dma_channel_is_busy(channel),
           0 != (dma_hw->intr & 1u << channel));
    // Paused for 20 requests with 60 transfers left.
    dma_channel_config repeated = config;
    channel_config_set_read_increment(&repeated, false);
    channel_config_set_write_increment(&repeated, false);
    dma_channel_configure(channel, &repeated, dma_target, dma_source, 60, true);
    hw_clear_bits(&hw->al1_ctrl, DMA_CH0_CTRL_TRIG_EN_BITS);
    busy_wait_us(200);
    uint32_t requests = dma_debug_hw->ch[channel].dbg_ctdreq;
    hw_set_bits(&hw->al1_ctrl, DMA_CH0_CTRL_TRIG_EN_BITS);
    busy_wait_us(1);
    count = hw->transfer_count;
    uint32_t left = dma_debug_hw->ch[channel].dbg_ctdreq;
    busy_wait_us(100);
    printf("60 transfers paused 200 us: CTDREQ %lu; EN set, 1 us later count %lu, CTDREQ %lu; 100 us later %lu, CTDREQ %lu\n",
           (unsigned long)requests, (unsigned long)count, (unsigned long)left, (unsigned long)hw->transfer_count,
           (unsigned long)dma_debug_hw->ch[channel].dbg_ctdreq);
    dma_channel_abort(channel);
    // DREQs while the channel is idle, and then a start.
    dma_debug_hw->ch[channel].dbg_ctdreq = 0;
    busy_wait_us(105);
    uint32_t idle = dma_debug_hw->ch[channel].dbg_ctdreq;
    dma_channel_configure(channel, &config, dma_target, dma_source, 12, true);
    busy_wait_us(2);
    printf("idle 105 us: CTDREQ %lu; started, 2 us later count %lu, CTDREQ %lu\n", (unsigned long)idle,
           (unsigned long)hw->transfer_count, (unsigned long)dma_debug_hw->ch[channel].dbg_ctdreq);
    dma_channel_abort(channel);
    printf("aborted: count %lu, CTDREQ %lu\n", (unsigned long)hw->transfer_count,
           (unsigned long)dma_debug_hw->ch[channel].dbg_ctdreq);
    // A trigger with EN clear, and a write of the count while paused.
    channel_config_set_enable(&config, false);
    dma_channel_configure(channel, &config, dma_target, dma_source, 12, true);
    printf("triggered with EN clear: BUSY %d, count %lu, TCR %lu\n", dma_channel_is_busy(channel),
           (unsigned long)hw->transfer_count, (unsigned long)dma_debug_hw->ch[channel].dbg_tcr);
    // A transmit FIFO's DREQ, with 4 entries and nothing taking them.
    pio_sm_clear_fifos(pio1, 0);
    config = dma_channel_get_default_config(channel);
    channel_config_set_dreq(&config, pio_get_dreq(pio1, 0, true));
    dma_channel_configure(channel, &config, &pio1->txf[0], dma_source, 10, true);
    busy_wait_us(5);
    printf("DMA into a full PIO FIFO: count %lu, CTDREQ %lu, level %u", (unsigned long)hw->transfer_count,
           (unsigned long)dma_debug_hw->ch[channel].dbg_ctdreq, pio_sm_get_tx_fifo_level(pio1, 0));
    hw_clear_bits(&hw->al1_ctrl, DMA_CH0_CTRL_TRIG_EN_BITS);
    pio_sm_clear_fifos(pio1, 0);
    busy_wait_us(5);
    printf("; paused, FIFO cleared: count %lu, CTDREQ %lu, level %u\n", (unsigned long)hw->transfer_count,
           (unsigned long)dma_debug_hw->ch[channel].dbg_ctdreq, pio_sm_get_tx_fifo_level(pio1, 0));
    dma_channel_abort(channel);
    pio_sm_clear_fifos(pio1, 0);
    dma_timer_unclaim(0);
    dma_channel_unclaim(channel);
}

// --- PWM slice 6 on GPIO 12 and 13.
static void run_pwm(void)
{
    const uint slice = 6;
    static const struct { uint32_t csr, top, a, b, div; } waves[] = {
        {1, 3, 1, 3, 16}, {3, 3, 1, 3, 16}, {3, 3, 2, 4, 16}, {3, 3, 0, 4, 16}, {3, 0, 1, 0, 16}, {3, 5, 1, 5, 24}};
    gpio_set_function(12, GPIO_FUNC_PWM);
    gpio_set_function(13, GPIO_FUNC_PWM);
    for (int i = 0; 6 > i; ++i)
    {
        pwm_hw->slice[slice].csr = 0;
        pwm_hw->slice[slice].div = waves[i].div;
        pwm_hw->slice[slice].ctr = 0;
        pwm_hw->slice[slice].top = waves[i].top;
        pwm_hw->slice[slice].cc = waves[i].b << 16 | waves[i].a;
        busy_wait_us(1);
        start_sampling();
        pwm_hw->slice[slice].csr = waves[i].csr;
        char name[64];
        snprintf(name, sizeof name, "PWM CSR %lu TOP %lu A %lu B %lu DIV %lu/16", (unsigned long)waves[i].csr,
                 (unsigned long)waves[i].top, (unsigned long)waves[i].a, (unsigned long)waves[i].b,
                 (unsigned long)waves[i].div);
        print_samples(name, 0x03, 26);
    }
    // The counter's values, phase-correct at a slow count.
    pwm_hw->slice[slice].csr = 0;
    pwm_hw->slice[slice].div = 200 << 4;
    pwm_hw->slice[slice].top = 4;
    pwm_hw->slice[slice].ctr = 0;
    pwm_hw->slice[slice].csr = 3;
    printf("PWM phase-correct TOP 4 counter each 200 cycles:");
    uint8_t values[24];
    uint32_t saved = save_and_disable_interrupts();
    busy_wait_at_least_cycles(100);
    uint32_t start = systick_hw->cvr;
    for (int i = 0; 24 > i; ++i)
    {
        while (((start - systick_hw->cvr) & 0xFFFFFF) < 200u * i) {}
        values[i] = (uint8_t)pwm_hw->slice[slice].ctr;
    }
    restore_interrupts(saved);
    for (int i = 0; 24 > i; ++i) printf(" %u", values[i]);
    printf("\n");
    // PH_ADV and PH_RET on a slow slice: whether the bit still reads 1 at once and later, and the counts.
    for (uint32_t bit = 0x40; 0x80 >= bit; bit <<= 1)
    {
        pwm_hw->slice[slice].csr = 0;
        pwm_hw->slice[slice].div = 250 << 4;
        pwm_hw->slice[slice].top = 0xFFFF;
        pwm_hw->slice[slice].ctr = 0;
        saved = save_and_disable_interrupts();
        pwm_hw->slice[slice].csr = 1;
        busy_wait_at_least_cycles(1000);
        pwm_hw->slice[slice].csr = 1 | bit;
        uint32_t csr = pwm_hw->slice[slice].csr, at_once = pwm_hw->slice[slice].ctr;
        busy_wait_at_least_cycles(500);
        uint32_t later = pwm_hw->slice[slice].csr;
        busy_wait_at_least_cycles(24000);
        uint32_t end = pwm_hw->slice[slice].ctr;
        restore_interrupts(saved);
        printf("PWM %s: CSR 0x%lx, counter %lu, 500 cycles later CSR 0x%lx, about 25500 cycles after the start counter %lu\n",
               0x40 == bit ? "PH_RET" : "PH_ADV", (unsigned long)csr, (unsigned long)at_once, (unsigned long)later,
               (unsigned long)end);
    }
    pwm_hw->slice[slice].csr = 0;
    // B as an input: slice 1's is GPIO 3 or GPIO 19. The pad's OUTOVER makes the rising edges.
    const uint input = 19, counting = 1;
    gpio_set_function(input, GPIO_FUNC_PWM);
    gpio_set_oeover(input, GPIO_OVERRIDE_HIGH);
    gpio_set_outover(input, GPIO_OVERRIDE_LOW);
    pwm_hw->slice[counting].div = 16;
    pwm_hw->slice[counting].top = 0xFFFF;
    pwm_hw->slice[counting].ctr = 0;
    pwm_hw->slice[counting].csr = 1 | PWM_DIV_B_RISING << 4;
    for (int i = 0; 10 > i; ++i)
    {
        gpio_set_outover(input, GPIO_OVERRIDE_HIGH);
        gpio_set_outover(input, GPIO_OVERRIDE_LOW);
    }
    printf("PWM slice 1 counting rising edges on GPIO 19: 10 edges, counter %lu\n",
           (unsigned long)pwm_hw->slice[counting].ctr);
    pwm_hw->slice[counting].csr = 0;
    gpio_set_oeover(input, GPIO_OVERRIDE_NORMAL);
    gpio_set_outover(input, GPIO_OVERRIDE_NORMAL);
    gpio_deinit(input);
    for (int pin = 12; 14 > pin; ++pin) gpio_deinit(pin);
}

static uint32_t RAM(cycles_until_ready)(void)
{
    uint32_t start = systick_hw->cvr;
    adc_hw->cs = ADC_CS_EN_BITS;
    while (0 == (adc_hw->cs & ADC_CS_READY_BITS)) {}
    return (start - systick_hw->cvr) & 0xFFFFFF;
}

static uint32_t RAM(cycles_of_conversion)(void)
{
    uint32_t start = systick_hw->cvr;
    adc_hw->cs = ADC_CS_EN_BITS | ADC_CS_START_ONCE_BITS;
    while (0 == (adc_hw->cs & ADC_CS_READY_BITS)) {}
    return (start - systick_hw->cvr) & 0xFFFFFF;
}

static uint32_t RAM(cycles_of_samples)(uint32_t div, int count)
{
    adc_hw->div = div;
    adc_hw->fcs = ADC_FCS_EN_BITS | ADC_FCS_OVER_BITS | ADC_FCS_UNDER_BITS;
    while (0 != (adc_hw->fcs & ADC_FCS_LEVEL_BITS)) (void)adc_hw->fifo;
    adc_hw->cs = ADC_CS_EN_BITS | ADC_CS_START_MANY_BITS;
    while (0 != (adc_hw->fcs & ADC_FCS_EMPTY_BITS)) {}
    (void)adc_hw->fifo;
    uint32_t start = systick_hw->cvr;
    for (int i = 0; count > i; ++i)
    {
        while (0 != (adc_hw->fcs & ADC_FCS_EMPTY_BITS)) {}
        (void)adc_hw->fifo;
    }
    uint32_t cycles = (start - systick_hw->cvr) & 0xFFFFFF;
    adc_hw->cs = ADC_CS_EN_BITS;
    return cycles;
}

static void run_adc(void)
{
    reset_block_num(RESET_ADC);
    unreset_block_num_wait_blocking(RESET_ADC);
    uint32_t ready = cycles_until_ready(), first = cycles_of_conversion(), second = cycles_of_conversion();
    printf("ADC: READY %lu cycles after EN, a conversion %lu, %lu cycles (clk_adc %lu Hz)\n", (unsigned long)ready,
           (unsigned long)first, (unsigned long)second, (unsigned long)clock_get_hz(clk_adc));
    static const uint32_t divs[] = {0, 95 << 8, 96 << 8, 99 << 8, 99 << 8 | 128, 99 << 8 | 64, 100 << 8, 50 << 8};
    for (int i = 0; 8 > i; ++i)
    {
        uint32_t cycles = cycles_of_samples(divs[i], 64);
        printf("ADC DIV %lu + %lu/256: 64 samples in %lu cycles\n", (unsigned long)(divs[i] >> 8),
               (unsigned long)(divs[i] & 0xFF), (unsigned long)cycles);
    }
    adc_hw->cs = 0;
}

// --- SPI0 on GPIO 16 to 19 (RX, CSn, SCK, TX), looped back inside.
static void run_spi(void)
{
    static const struct { const char *name; uint32_t cr0; } formats[] = {
        {"SPI mode 0", 0x0007}, {"SPI mode 1", 0x0087}, {"SPI mode 2", 0x0047}, {"SPI mode 3", 0x00C7},
        {"SPI TI", 0x0017}, {"SPI Microwire", 0x0027}};
    spi_init(spi0, 1000000);
    for (int pin = 16; 20 > pin; ++pin) gpio_set_function(pin, GPIO_FUNC_SPI);
    spi_hw_t *hw = spi0_hw;
    for (int i = 0; 6 > i; ++i)
    {
        hw->cr1 = 0;
        hw->cr0 = formats[i].cr0;
        hw->cpsr = 4;
        hw->cr1 = 1;
        hw->cr1 = 3;
        busy_wait_us(2);
        uint32_t saved = save_and_disable_interrupts();
        start_sampling();
        hw->dr = 0xA5;
        hw->dr = 0x3C;
        restore_interrupts(saved);
        print_samples(formats[i].name, 0xE0, 80);
        while (hw->sr & SPI_SSPSR_RNE_BITS) (void)hw->dr;
    }
    // One frame of ones, for what TX holds before and after the bits.
    for (int i = 0; 6 > i; ++i)
    {
        hw->cr1 = 0;
        hw->cr0 = formats[i].cr0;
        hw->cr1 = 3;
        busy_wait_us(2);
        start_sampling();
        hw->dr = 0xFF;
        char name[40];
        snprintf(name, sizeof name, "%s, 0xFF", formats[i].name);
        print_samples(name, 0xE0, 80);
        while (hw->sr & SPI_SSPSR_RNE_BITS) (void)hw->dr;
    }
    // The receive timeout, raw, after one frame of 8 bits at several bit rates; then after another is read.
    for (uint32_t prescale = 4; 64 >= prescale; prescale *= 4)
    {
        hw->cr1 = 0;
        hw->cr0 = 0x0007;
        hw->cpsr = prescale;
        hw->cr1 = 3;
        hw->icr = 3;
        uint32_t saved = save_and_disable_interrupts();
        uint32_t start = systick_hw->cvr;
        hw->dr = 0x55;
        while (0 == (hw->sr & SPI_SSPSR_RNE_BITS)) {}
        uint32_t received = (start - systick_hw->cvr) & 0xFFFFFF;
        while (0 == (hw->ris & SPI_SSPRIS_RTRIS_BITS) && 0x400000 > ((start - systick_hw->cvr) & 0xFFFFFF)) {}
        uint32_t timeout = (start - systick_hw->cvr) & 0xFFFFFF;
        hw->icr = 2;
        busy_wait_at_least_cycles(4);
        uint32_t cleared = hw->ris;
        busy_wait_at_least_cycles(200 * prescale);
        uint32_t later = hw->ris;
        (void)hw->dr;
        restore_interrupts(saved);
        printf("SPI prescale %lu: RNE after %lu cycles, RTRIS after %lu; RIS after ICR 0x%lx, 200 bits later 0x%lx, read 0x%lx\n",
               (unsigned long)prescale, (unsigned long)received, (unsigned long)timeout, (unsigned long)cleared,
               (unsigned long)later, (unsigned long)hw->ris);
    }
    spi_deinit(spi0);
    for (int pin = 16; 20 > pin; ++pin) gpio_deinit(pin);
}

// --- PIO OUT_STICKY: state machine 0 writes GPIO 12 once and stops writing; state machine 1 pulses it.
static void run_sticky(void)
{
    static const uint16_t code[] = {
        0xE001, // 0: set pins, 1
        0x0001, // 1: jmp 1
        0xE700, // 2: set pins, 0 [7]
        0xA042, // 3: nop
        0x0003, // 4: jmp 3
    };
    const pio_program_t program = {.instructions = code, .length = 5, .origin = 0};
    pio_add_program_at_offset(pio1, &program, 0);
    gpio_set_function(12, GPIO_FUNC_PIO1);
    for (int variant = 0; 3 > variant; ++variant)
    {
        // Which state machine writes 1, and whether it is sticky.
        uint high = 2 == variant ? 1 : 0, low = 1 - high;
        for (uint sm = 0; 2 > sm; ++sm)
        {
            pio_sm_config config = pio_get_default_sm_config();
            sm_config_set_set_pins(&config, 12, 1);
            sm_config_set_out_special(&config, high == sm && 0 != variant, false, 0);
            pio_sm_set_pins_with_mask(pio1, sm, 0, 1u << 12);
            pio_sm_set_consecutive_pindirs(pio1, sm, 12, 1, true);
            pio_sm_init(pio1, sm, high == sm ? 0 : 2, &config);
        }
        start_sampling();
        pio_sm_set_enabled(pio1, high, true);
        busy_wait_us(1);
        pio_sm_set_enabled(pio1, low, true);
        busy_wait_us(1);
        pio_sm_restart(pio1, high);
        pio_sm_exec(pio1, low, 0xE000);
        char name[64];
        snprintf(name, sizeof name, "PIO SM%u sets 1 %s, SM%u sets 0, SM%u restarted, SM%u sets 0", high,
                 0 == variant ? "once" : "sticky", low, high, low);
        print_samples(name, 0x01, 20);
        pio_set_sm_mask_enabled(pio1, 3, false);
        pio_sm_restart(pio1, 0);
        pio_sm_restart(pio1, 1);
    }
    pio_clear_instruction_memory(pio1);
    gpio_deinit(12);
}

int main(void)
{
    stdio_init_all();
    watchdog_enable(8000, true);
    systick_hw->rvr = 0xFFFFFF;
    systick_hw->cvr = 0;
    systick_hw->csr = 5;
    setup_sampler();
    adc_init();
    sleep_ms(3000);
    for (;;)
    {
        watchdog_update();
        sleep_ms(1500);
        printf("RP2350 shared blocks, clk_sys %lu Hz, clk_peri %lu Hz\n", (unsigned long)clock_get_hz(clk_sys),
               (unsigned long)clock_get_hz(clk_peri));
        if (pins_free())
        {
            run_irqover();
            run_bus_keeper();
            run_dma();
            run_pwm();
            watchdog_update();
            run_adc();
            run_spi();
            run_sticky();
        }
        printf("== end\n");
    }
}
