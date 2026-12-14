// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// GAPS.md E1, measured on a Seeed Studio XIAO ESP32C3 with nothing wired: the performance counter CSRs at 0x7E0 to
// 0x7E2 against 0x800 to 0x802, instruction cycle counts from IRAM, byte and halfword writes to a peripheral
// register, GPIO_STRAP, the eFuse MAC words at 0x60008800 (and, last, at 0x6001A000, which may fault), a LEDC wave
// read back through its own pad, and a light sleep on the RTC timer. Flash it with esptool and read its console on
// USB Serial/JTAG; it measures once and repeats the printout every 5 seconds. The simulator's tests run the same
// program.

#include <stdio.h>
#include <string.h>
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "driver/gpio.h"
#include "driver/ledc.h"
#include "esp_sleep.h"
#include "esp_timer.h"
#include "esp_attr.h"
#include "soc/gpio_reg.h"
#include "soc/rtc_cntl_reg.h"

static char report[4096];
static int length;

#define PRINT(...) (length += snprintf(report + length, sizeof report - length, __VA_ARGS__))
#define CSR_READ(csr) ({ uint32_t v; __asm__ volatile("csrr %0, " #csr : "=r"(v)); v; })
#define CSR_WRITE(csr, value) __asm__ volatile("csrw " #csr ", %0" ::"r"(value))

static void counters(void)
{
    CSR_WRITE(0x7E0, 1);
    CSR_WRITE(0x7E1, 1);
    uint32_t a = CSR_READ(0x7E2), b = CSR_READ(0x802), c = CSR_READ(0x7E2);
    PRINT("E1 counters: mpcer 0x%08lx/0x%08lx mpcmr 0x%08lx/0x%08lx mpccr %lu %lu %lu\n", CSR_READ(0x7E0),
          CSR_READ(0x800), CSR_READ(0x7E1), CSR_READ(0x801), a, b, c);
}

static volatile uint32_t word_in_dram = 5;

// 100 copies of an instruction between two reads of mpccr, from IRAM with interrupts off; the result less the empty
// sequence's count, over 100.
#define TIMED(name, setup, body)                                                                                       \
    static IRAM_ATTR uint32_t name(void)                                                                               \
    {                                                                                                                  \
        uint32_t start, end, scratch = 7, pointer = (uint32_t)&word_in_dram;                                           \
        (void)scratch;                                                                                                 \
        (void)pointer;                                                                                                 \
        __asm__ volatile(setup "\n csrr %[start], 0x7E2\n .rept 100\n " body "\n .endr\n csrr %[end], 0x7E2"           \
                         : [start] "=&r"(start), [end] "=&r"(end), [scratch] "+&r"(scratch)                            \
                         : [pointer] "r"(pointer)                                                                      \
                         : "t0", "t1", "memory");                                                              \
        return end - start;                                                                                            \
    }

TIMED(time_empty, "", "")
TIMED(time_nop, "", "nop")
TIMED(time_add, "li t0, 3", "add t1, t0, t0")
TIMED(time_mul, "li t0, 3", "mul t1, t0, t0")
TIMED(time_div, "li t0, 1000\n li t1, 7", "div t1, t0, t1\n li t1, 7")
TIMED(time_load, "", "lw t0, 0(%[pointer])")
TIMED(time_load_use, "", "lw t0, 0(%[pointer])\n add t1, t0, t0")
TIMED(time_store, "", "sw t0, 0(%[pointer])")
TIMED(time_branch_taken, "", "beq zero, zero, 1f\n 1:")
TIMED(time_branch_not_taken, "", "bne zero, zero, 1f\n 1:")
TIMED(time_jal, "", "jal t0, 1f\n 1:")

static void timing(void)
{
    uint32_t (*tests[])(void) = {time_nop, time_add, time_mul, time_div, time_load, time_load_use, time_store,
                                 time_branch_taken, time_branch_not_taken, time_jal};
    const char *names[] = {"nop", "add", "mul", "div+li", "lw", "lw+add", "sw", "beq taken", "bne not taken", "jal"};
    portDISABLE_INTERRUPTS();
    uint32_t empty = time_empty();
    uint32_t results[10];
    for (int i = 0; 10 > i; ++i) {
        tests[i]();
        results[i] = tests[i]();
    }
    portENABLE_INTERRUPTS();
    PRINT("E1 cycles per 100 from IRAM (empty %lu):", empty);
    for (int i = 0; 10 > i; ++i) PRINT(" %s %lu;", names[i], results[i] - empty);
    PRINT("\n");
}

static void narrow_writes(void)
{
    volatile uint32_t *store = (volatile uint32_t *)RTC_CNTL_STORE0_REG;
    *store = 0x11223344;
    ((volatile uint8_t *)store)[1] = 0xAA;
    uint32_t after_byte = *store;
    ((volatile uint16_t *)store)[1] = 0xBBCC;
    uint32_t after_half = *store;
    uint8_t byte_read = ((volatile uint8_t *)store)[2];
    uint16_t half_read = ((volatile uint16_t *)store)[1];
    PRINT("E1 RTC_CNTL_STORE0 0x11223344, byte 0xAA at +1: 0x%08lx; halfword 0xBBCC at +2: 0x%08lx; byte at +2 0x%02x, "
          "halfword at +2 0x%04x\n", after_byte, after_half, byte_read, half_read);
    *store = 0;
}

// LEDC timer 0 at 1 kHz, 13 bits, channel 0 at a quarter duty on GPIO 2 (the XIAO's D0), read back through the pad.
static void ledc_loopback(void)
{
    ledc_timer_config_t timer = {.speed_mode = LEDC_LOW_SPEED_MODE, .duty_resolution = LEDC_TIMER_13_BIT,
                                 .timer_num = LEDC_TIMER_0, .freq_hz = 1000, .clk_cfg = LEDC_AUTO_CLK};
    ESP_ERROR_CHECK(ledc_timer_config(&timer));
    ledc_channel_config_t channel = {.gpio_num = 2, .speed_mode = LEDC_LOW_SPEED_MODE, .channel = LEDC_CHANNEL_0,
                                     .timer_sel = LEDC_TIMER_0, .duty = 2048, .hpoint = 0};
    ESP_ERROR_CHECK(ledc_channel_config(&channel));
    gpio_input_enable(2);
    // Rising edges over 100 ms by the microsecond timer, and the time high.
    int64_t start = esp_timer_get_time(), last_rise = 0, first_rise = 0, high_us = 0, rise_at = 0;
    int rises = 0, previous = (REG_READ(GPIO_IN_REG) >> 2) & 1;
    while (100000 > esp_timer_get_time() - start) {
        int level = (REG_READ(GPIO_IN_REG) >> 2) & 1;
        int64_t now = esp_timer_get_time();
        if (level && !previous) {
            if (0 == rises) first_rise = now;
            last_rise = now;
            rise_at = now;
            ++rises;
        }
        if (!level && previous && rises) high_us += now - rise_at;
        previous = level;
    }
    PRINT("E1 LEDC 1 kHz, duty 2048 of 8192 on GPIO 2 read back: %d rises, %lld us from first to last, %lld us high\n",
          rises, last_rise - first_rise, high_us);
    ledc_stop(LEDC_LOW_SPEED_MODE, LEDC_CHANNEL_0, 0);
}

static void light_sleep(void)
{
    esp_sleep_enable_timer_wakeup(100000);
    int64_t before = esp_timer_get_time();
    esp_err_t result = esp_light_sleep_start();
    int64_t after = esp_timer_get_time();
    PRINT("E1 light sleep 100000 us: result %d, %lld us of esp_timer, wakeup cause %d\n", (int)result, after - before,
          (int)esp_sleep_get_wakeup_cause());
}

void app_main(void)
{
    vTaskDelay(pdMS_TO_TICKS(3000));
    PRINT("ESP32-C3 audit\n");
    counters();
    timing();
    narrow_writes();
    PRINT("E1 GPIO_STRAP 0x%08lx\n", REG_READ(GPIO_STRAP_REG));
    PRINT("E1 eFuse MAC words at 0x60008844: 0x%08lx 0x%08lx\n", REG_READ(0x60008844), REG_READ(0x60008848));
    ledc_loopback();
    light_sleep();
    PRINT("E1 eFuse MAC words at 0x6001A044: 0x%08lx 0x%08lx\n", REG_READ(0x6001A044), REG_READ(0x6001A048));
    PRINT("done\n");
    while (true) {
        printf("%s", report);
        vTaskDelay(pdMS_TO_TICKS(5000));
    }
}
