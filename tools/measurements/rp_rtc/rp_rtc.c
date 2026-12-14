// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// GAPS.md RP-10: the RP2040's RTC, measured with nothing wired. Drag rp_rtc.uf2 onto the RPI-RP2 drive, open the
// board's serial port, and copy what it prints; it measures once and then repeats the printout every 5 seconds.
// Cycle counts are clk_sys cycles (125 MHz) from SysTick; clk_rtc runs at pico-sdk's 46875 Hz (12 MHz / 256), so one
// clk_rtc cycle is about 2667 clk_sys cycles.

#include <stdio.h>
#include "pico/stdlib.h"
#include "hardware/clocks.h"
#include "hardware/resets.h"
#include "hardware/structs/rtc.h"
#include "hardware/structs/systick.h"

#define CTRL_ENABLE 0x1u
#define CTRL_ACTIVE 0x2u
#define CTRL_LOAD 0x10u
#define CTRL_FORCE_NOTLEAPYEAR 0x100u
#define MATCH_ENA (1u << 28)
#define MATCH_ACTIVE (1u << 29)
#define TIMEOUT 0x00F00000u

static char report[4096];
static int length;

#define PRINT(...) (length += snprintf(report + length, sizeof report - length, __VA_ARGS__))

static void systick_start(void)
{
    systick_hw->csr = 0;
    systick_hw->rvr = 0x00FFFFFF;
    systick_hw->cvr = 0;
    systick_hw->csr = 5;
}

static uint32_t now(void)
{
    return systick_hw->cvr;
}

static uint32_t since(uint32_t start)
{
    return (start - systick_hw->cvr) & 0x00FFFFFF;
}

static uint32_t setup0(int year, int month, int day)
{
    return (uint32_t)year << 12 | (uint32_t)month << 8 | (uint32_t)day;
}

static uint32_t setup1(int dotw, int hour, int min, int sec)
{
    return (uint32_t)dotw << 24 | (uint32_t)hour << 16 | (uint32_t)min << 8 | (uint32_t)sec;
}

// Cycles until (register & mask) == want, or TIMEOUT.
static uint32_t wait_for(volatile uint32_t *reg, uint32_t mask, uint32_t want)
{
    uint32_t start = now();
    uint32_t elapsed;
    while (want != (*reg & mask))
        if (TIMEOUT <= (elapsed = since(start))) return TIMEOUT;
    return since(start);
}

static void stop(void)
{
    rtc_hw->ctrl = 0;
    wait_for(&rtc_hw->ctrl, CTRL_ACTIVE, 0);
}

static void print_time(const char *label)
{
    uint32_t time = rtc_hw->rtc_0;
    uint32_t date = rtc_hw->rtc_1;
    PRINT("%s %04lu-%02lu-%02lu dotw %lu %02lu:%02lu:%02lu\n", label, (date >> 12) & 0xFFF, (date >> 8) & 0xF,
          date & 0x1F, (time >> 24) & 7, (time >> 16) & 0x1F, (time >> 8) & 0x3F, time & 0x3F);
}

// Loads a time with the clock stopped, then starts it.
static void start_at(uint32_t date, uint32_t time, uint32_t extra)
{
    stop();
    rtc_hw->setup_0 = date;
    rtc_hw->setup_1 = time;
    rtc_hw->ctrl = CTRL_LOAD | extra;
    rtc_hw->ctrl = CTRL_ENABLE | extra;
    wait_for(&rtc_hw->ctrl, CTRL_ACTIVE, CTRL_ACTIVE);
}

static void measure(void)
{
    uint32_t rtc_hz = clock_get_hz(clk_rtc);
    PRINT("RP-10 RTC, clk_sys %lu Hz, clk_rtc %lu Hz\n", clock_get_hz(clk_sys), rtc_hz);

    // Reset values.
    reset_block(RESETS_RESET_RTC_BITS);
    unreset_block_wait(RESETS_RESET_RTC_BITS);
    PRINT("reset values:");
    for (int i = 0; 12 > i; ++i) PRINT(" %08lx", ((volatile uint32_t *)rtc_hw)[i]);
    PRINT("\n");

    rtc_hw->clkdiv_m1 = rtc_hz - 1;

    // LOAD with the clock stopped: cycles until RTC_0 shows the loaded time.
    rtc_hw->setup_0 = setup0(2024, 2, 28);
    rtc_hw->setup_1 = setup1(3, 23, 59, 58);
    uint32_t start = now();
    rtc_hw->ctrl = CTRL_LOAD;
    uint32_t load_cycles = TIMEOUT;
    while (TIMEOUT > since(start))
        if (setup1(3, 23, 59, 58) == rtc_hw->rtc_0) {
            load_cycles = since(start);
            break;
        }
    PRINT("LOAD to RTC_0 showing the time: %lu cycles; CTRL after LOAD 0x%08lx\n", load_cycles, rtc_hw->ctrl);
    print_time("loaded:");

    // RTC_ENABLE to RTC_ACTIVE, and RTC_ACTIVE's fall.
    start = now();
    rtc_hw->ctrl = CTRL_ENABLE;
    uint32_t on = wait_for(&rtc_hw->ctrl, CTRL_ACTIVE, CTRL_ACTIVE);
    PRINT("RTC_ENABLE to RTC_ACTIVE: %lu cycles\n", on);

    // The first second after the start, in microseconds.
    uint64_t t0 = time_us_64();
    while (setup1(3, 23, 59, 58) == rtc_hw->rtc_0 && 3000000 > time_us_64() - t0) tight_loop_contents();
    uint64_t t1 = time_us_64();
    while (setup1(3, 23, 59, 59) == rtc_hw->rtc_0 && 3000000 > time_us_64() - t1) tight_loop_contents();
    uint64_t t2 = time_us_64();
    PRINT("enable to first second: %llu us; second to second: %llu us\n", t1 - t0, t2 - t1);
    print_time("after 23:59:59 on 2024-02-28:");

    start = now();
    rtc_hw->ctrl = 0;
    uint32_t off = wait_for(&rtc_hw->ctrl, CTRL_ACTIVE, 0);
    PRINT("clearing RTC_ENABLE to RTC_ACTIVE clear: %lu cycles\n", off);

    // Leap years.
    start_at(setup0(2024, 2, 28), setup1(3, 23, 59, 59), CTRL_FORCE_NOTLEAPYEAR);
    sleep_ms(1500);
    print_time("2024-02-28 23:59:59 + 1.5 s, FORCE_NOTLEAPYEAR:");
    start_at(setup0(2100, 2, 28), setup1(0, 23, 59, 59), 0);
    sleep_ms(1500);
    print_time("2100-02-28 23:59:59 + 1.5 s:");
    start_at(setup0(2023, 2, 28), setup1(2, 23, 59, 59), 0);
    sleep_ms(1500);
    print_time("2023-02-28 23:59:59 + 1.5 s:");
    start_at(setup0(4095, 12, 31), setup1(6, 23, 59, 59), 0);
    sleep_ms(1500);
    print_time("4095-12-31 23:59:59 + 1.5 s:");
    start_at(setup0(2024, 4, 30), setup1(6, 23, 59, 59), 0);
    sleep_ms(1500);
    print_time("2024-04-30 dotw 6 23:59:59 + 1.5 s:");

    // RTC_1 without a read of RTC_0 first: the date read at 23:59:59.5, then RTC_1 alone 1 s later.
    start_at(setup0(2024, 6, 10), setup1(1, 23, 59, 59), 0);
    sleep_ms(500);
    uint32_t time_before = rtc_hw->rtc_0;
    uint32_t date_before = rtc_hw->rtc_1;
    sleep_ms(1000);
    uint32_t date_alone = rtc_hw->rtc_1;
    uint32_t time_after = rtc_hw->rtc_0;
    uint32_t date_after = rtc_hw->rtc_1;
    PRINT("RTC_1 latch: RTC_0 0x%08lx RTC_1 0x%08lx; 1 s later RTC_1 alone 0x%08lx; then RTC_0 0x%08lx RTC_1 0x%08lx\n",
          time_before, date_before, date_alone, time_after, date_after);

    // The alarm: SEC_ENA with SEC 5, starting at 00:00:03.
    start_at(setup0(2024, 6, 10), setup1(1, 0, 0, 3), 0);
    rtc_hw->irq_setup_0 = 0;
    rtc_hw->irq_setup_1 = (1u << 28) | 5;
    start = now();
    rtc_hw->irq_setup_0 = MATCH_ENA;
    uint32_t match_on = wait_for(&rtc_hw->irq_setup_0, MATCH_ACTIVE, MATCH_ACTIVE);
    PRINT("MATCH_ENA to MATCH_ACTIVE: %lu cycles; INTR at 00:00:03 %lu\n", match_on, rtc_hw->intr);
    // Microseconds from the second turning 5 to INTR rising, and how long INTR stays raised.
    while (5 != (rtc_hw->rtc_0 & 0x3F)) tight_loop_contents();
    uint64_t second_at = time_us_64();
    while (0 == rtc_hw->intr && 2000000 > time_us_64() - second_at) tight_loop_contents();
    uint64_t rise_at = time_us_64();
    uint32_t sec_at_rise = rtc_hw->rtc_0 & 0x3F;
    while (0 != rtc_hw->intr && 3000000 > time_us_64() - rise_at) tight_loop_contents();
    uint64_t fall_at = time_us_64();
    uint32_t sec_at_fall = rtc_hw->rtc_0 & 0x3F;
    PRINT("second 5 to INTR: %llu us (second %lu); INTR raised for %llu us, falling at second %lu\n",
          rise_at - second_at, sec_at_rise, fall_at - rise_at, sec_at_fall);
    // INTF forces the interrupt; INTS with INTE.
    rtc_hw->inte = 1;
    rtc_hw->intf = 1;
    uint32_t forced_intr = rtc_hw->intr, forced_ints = rtc_hw->ints;
    rtc_hw->intf = 0;
    rtc_hw->inte = 0;
    PRINT("INTF set: INTR %lu INTS %lu\n", forced_intr, forced_ints);
    start = now();
    rtc_hw->irq_setup_0 = 0;
    uint32_t match_off = wait_for(&rtc_hw->irq_setup_0, MATCH_ACTIVE, 0);
    PRINT("clearing MATCH_ENA to MATCH_ACTIVE clear: %lu cycles\n", match_off);

    // CLKDIV_M1 of a tenth: ten seconds a second.
    rtc_hw->clkdiv_m1 = rtc_hz / 10 - 1;
    start_at(setup0(2024, 6, 10), setup1(1, 0, 0, 0), 0);
    sleep_ms(1000);
    print_time("CLKDIV_M1 = clk_rtc / 10 - 1, after 1 s:");
    stop();
    PRINT("done\n");
}

int main(void)
{
    stdio_init_all();
    systick_start();
    sleep_ms(3000);
    measure();
    while (true) {
        printf("%s", report);
        sleep_ms(5000);
    }
}
