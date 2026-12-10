// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// GAPS.md RP-2, RP-5, RP-11, RP-15, and RP-17: timing the RP2040 audit found unmodeled, measured with nothing wired.
// Drag rp_audit.uf2 onto the RPI-RP2 drive (hold BOOTSEL while plugging the board in), open the board's serial port at
// any baud rate, and copy what it prints. It repeats the results every 2 seconds. It drives GPIO4 (UART1 TX) and
// GPIO6, and erases and rewrites the last 4 KB sector of the first 2 MB of flash.

#include <stdio.h>
#include <string.h>
#include "pico/stdlib.h"
#include "hardware/clocks.h"
#include "hardware/flash.h"
#include "hardware/pio.h"
#include "hardware/pwm.h"
#include "hardware/sync.h"
#include "hardware/uart.h"
#include "hardware/structs/systick.h"
#include "rp_audit.pio.h"

#define MEASURE_PIN 6

static void systick_start(uint32_t clksource)
{
    systick_hw->csr = 0;
    systick_hw->rvr = 0x00FFFFFF;
    systick_hw->cvr = 0;
    systick_hw->csr = (clksource << 2) | 1;
}

// Cycles (or reference ticks) between two SysTick readings; SysTick counts down.
static uint32_t systick_elapsed(uint32_t start, uint32_t end)
{
    return (start - end) & 0x00FFFFFF;
}

static uint32_t uart_one_byte, uart_fr_after_32, uart_fr_after_33;
static uint32_t pwm_phase_correct, pwm_normal;
static uint32_t pio_counts[2][3];
static uint32_t systick_calib, systick_ref_per_ms;
static uint32_t flash_erase_us, flash_program_us;

static void measure_uart(void)
{
    uart_init(uart1, 115200);
    gpio_set_function(4, GPIO_FUNC_UART);
    sleep_ms(5);
    uint32_t irq = save_and_disable_interrupts();
    systick_start(1);
    uint32_t start = systick_hw->cvr;
    uart_get_hw(uart1)->dr = 0x55;
    while (0 != (uart_get_hw(uart1)->fr & UART_UARTFR_BUSY_BITS))
    {
    }
    uart_one_byte = systick_elapsed(start, systick_hw->cvr);
    for (int i = 0; 32 > i; ++i)
    {
        uart_get_hw(uart1)->dr = 0x55;
    }
    uart_fr_after_32 = uart_get_hw(uart1)->fr;
    while (0 != (uart_get_hw(uart1)->fr & UART_UARTFR_TXFF_BITS))
    {
    }
    uart_get_hw(uart1)->dr = 0x55;
    uart_get_hw(uart1)->dr = 0x55;
    uart_fr_after_33 = uart_get_hw(uart1)->fr;
    restore_interrupts(irq);
    sleep_ms(20);
}

// System clock cycles for 1000 wraps of a slice with TOP 99 at divider 1.
static uint32_t pwm_wraps(bool phase_correct)
{
    uint slice = 1;
    pwm_config config = pwm_get_default_config();
    pwm_config_set_phase_correct(&config, phase_correct);
    pwm_config_set_clkdiv_int(&config, 1);
    pwm_config_set_wrap(&config, 99);
    pwm_init(slice, &config, false);
    uint32_t irq = save_and_disable_interrupts();
    systick_start(1);
    pwm_clear_irq(slice);
    pwm_set_enabled(slice, true);
    while (0 == (pwm_hw->intr & (1u << slice)))
    {
    }
    pwm_clear_irq(slice);
    uint32_t start = systick_hw->cvr;
    for (int i = 0; 1000 > i; ++i)
    {
        while (0 == (pwm_hw->intr & (1u << slice)))
        {
        }
        pwm_clear_irq(slice);
    }
    uint32_t cycles = systick_elapsed(start, systick_hw->cvr);
    pwm_set_enabled(slice, false);
    restore_interrupts(irq);
    return cycles;
}

static void measure_pio(void)
{
    PIO pio = pio0;
    uint sm = 0;
    uint offset = pio_add_program(pio, &pincount_program);
    gpio_init(MEASURE_PIN);
    gpio_set_dir(MEASURE_PIN, GPIO_OUT);
    for (int bypass = 0; 2 > bypass; ++bypass)
    {
        if (bypass)
        {
            pio->input_sync_bypass |= 1u << MEASURE_PIN;
        }
        else
        {
            pio->input_sync_bypass &= ~(1u << MEASURE_PIN);
        }
        for (int run = 0; 3 > run; ++run)
        {
            gpio_put(MEASURE_PIN, 0);
            pio_sm_config config = pincount_program_get_default_config(offset);
            sm_config_set_jmp_pin(&config, MEASURE_PIN);
            pio_sm_init(pio, sm, offset, &config);
            sleep_us(10);
            uint32_t irq = save_and_disable_interrupts();
            uint32_t enable = pio->ctrl | (1u << sm);
            uint32_t pin = 1u << MEASURE_PIN;
            __asm volatile(
                "str %[enable], [%[ctrl]]\n"
                "nop\n nop\n nop\n nop\n nop\n nop\n nop\n nop\n nop\n nop\n"
                "nop\n nop\n nop\n nop\n nop\n nop\n nop\n nop\n nop\n nop\n"
                "str %[pin], [%[set]]\n"
                :
                : [enable] "l"(enable), [ctrl] "l"(&pio->ctrl), [pin] "l"(pin), [set] "l"(&sio_hw->gpio_set)
                : "memory");
            restore_interrupts(irq);
            uint32_t x = pio_sm_get_blocking(pio, sm);
            pio_counts[bypass][run] = ~x;
            pio_sm_set_enabled(pio, sm, false);
        }
    }
    pio->input_sync_bypass &= ~(1u << MEASURE_PIN);
    gpio_put(MEASURE_PIN, 0);
}

static void measure_systick(void)
{
    systick_calib = systick_hw->calib;
    uint32_t irq = save_and_disable_interrupts();
    systick_start(0);
    uint32_t start = systick_hw->cvr;
    uint32_t t0 = time_us_32();
    while (1000 > time_us_32() - t0)
    {
    }
    systick_ref_per_ms = systick_elapsed(start, systick_hw->cvr);
    restore_interrupts(irq);
}

static void measure_flash(void)
{
    static uint8_t page[FLASH_PAGE_SIZE];
    memset(page, 0xA5, sizeof page);
    uint32_t offset = 2 * 1024 * 1024 - FLASH_SECTOR_SIZE;
    uint32_t irq = save_and_disable_interrupts();
    uint64_t t0 = time_us_64();
    flash_range_erase(offset, FLASH_SECTOR_SIZE);
    uint64_t t1 = time_us_64();
    flash_range_program(offset, page, sizeof page);
    uint64_t t2 = time_us_64();
    restore_interrupts(irq);
    flash_erase_us = (uint32_t)(t1 - t0);
    flash_program_us = (uint32_t)(t2 - t1);
}

int main(void)
{
    stdio_init_all();
    sleep_ms(500);
    measure_uart();
    pwm_phase_correct = pwm_wraps(true);
    pwm_normal = pwm_wraps(false);
    measure_pio();
    measure_systick();
    measure_flash();
    for (;;)
    {
        printf("RP2040 audit measurements, clk_sys %lu Hz\n", (unsigned long)clock_get_hz(clk_sys));
        printf("RP-11 UART1 115200: one byte, write to BUSY clear: %lu cycles; FR after 32 writes 0x%03lx, after 33 0x%03lx\n",
            (unsigned long)uart_one_byte, (unsigned long)uart_fr_after_32, (unsigned long)uart_fr_after_33);
        printf("RP-15 PWM TOP 99 div 1, cycles for 1000 wraps: phase-correct %lu, normal %lu\n",
            (unsigned long)pwm_phase_correct, (unsigned long)pwm_normal);
        printf("RP-17 PIO counts (2 cycles each) until GPIO6 reads 1: synchronized %lu %lu %lu, bypassed %lu %lu %lu\n",
            (unsigned long)pio_counts[0][0], (unsigned long)pio_counts[0][1], (unsigned long)pio_counts[0][2],
            (unsigned long)pio_counts[1][0], (unsigned long)pio_counts[1][1], (unsigned long)pio_counts[1][2]);
        printf("RP-5 SysTick: SYST_CALIB 0x%08lx, reference ticks in 1000 us %lu\n",
            (unsigned long)systick_calib, (unsigned long)systick_ref_per_ms);
        printf("RP-2 flash: 4 KB sector erase %lu us, 256-byte page program %lu us\n",
            (unsigned long)flash_erase_us, (unsigned long)flash_program_us);
        printf("done\n\n");
        sleep_ms(2000);
    }
}
