// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// The ESP32-S3's touch sensor scan by scan: its wait before a measurement, and the benchmark, the smoothed reading, and the
// active state after a step of the reading, which a change of the charge cycles makes (a pad reads about 31 for each).
#include "soc/rtc_cntl_reg.h"
#include "soc/sens_reg.h"

static const uint32_t scanDone = 1u << 4, active = 1u << 7, inactive = 1u << 8;
static uint32_t sleepCycles;

static void await(uint32_t bit)
{
    REG_WRITE(RTC_CNTL_INT_CLR_REG, bit);
    uint32_t from = micros();
    while (!(REG_READ(RTC_CNTL_INT_RAW_REG) & bit) && micros() - from < 200000) { }
}

static int data(int select)
{
    REG_SET_FIELD(SENS_SAR_TOUCH_CONF_REG, SENS_TOUCH_DATA_SEL, select);
    delayMicroseconds(20);
    return REG_READ(SENS_SAR_TOUCH_STATUS5_REG) & 0x3FFFFF;
}

static void charges(uint32_t count) { REG_WRITE(RTC_CNTL_TOUCH_CTRL1_REG, count << 16 | sleepCycles); }

// The raw reading, benchmark, and smoothed reading after each of some scans, with + and - for the active and inactive interrupts
// and * while the pad is active.
static void follow(const char *what, int scans)
{
    REG_WRITE(RTC_CNTL_INT_ENA_W1TC_REG, scanDone | 1u << 6 | 1u << 7 | 1u << 8); // the driver's handler clears what is awaited here
    static int seen[24][5];
    for (int n = 0; n < scans; ++n)
    {
        await(scanDone);
        seen[n][0] = data(0), seen[n][1] = data(2), seen[n][2] = data(3);
        seen[n][3] = REG_READ(RTC_CNTL_INT_RAW_REG) & (active | inactive);
        REG_WRITE(RTC_CNTL_INT_CLR_REG, active | inactive);
        seen[n][4] = REG_READ(SENS_SAR_TOUCH_CHN_ST_REG) >> 5 & 1;
    }
    Serial.printf("  %s:", what);
    for (int n = 0; n < scans; ++n)
        Serial.printf(" %d/%d/%d%s%s%s", seen[n][0], seen[n][1], seen[n][2], seen[n][3] & active ? "+" : "", seen[n][3] & inactive ? "-" : "", seen[n][4] ? "*" : "");
    Serial.println();
}

static void clear(void)
{
    REG_WRITE(SENS_SAR_TOUCH_CHN_ST_REG, 1u << 5 << SENS_TOUCH_CHANNEL_CLR_S);
}

static void steps(void)
{
    for (int to : { 503, 505, 510, 520, 700, 497, 495, 480, 450, 300 })
    {
        charges(500);
        delay(10);
        clear();
        delay(50);
        charges(to);
        char what[24];
        snprintf(what, sizeof what, "500 to %d charges", to);
        follow(what, 20);
        if (520 != to && 480 != to) continue;
        charges(500);
        follow("  and back", 12);
    }
}

void setup()
{
    Serial.begin(115200);
    delay(6000);
    Serial.println("S3TouchFilter");
    touchRead(5);
    sleepCycles = 40; // about 280 us, in which the three values are read
    charges(500);
    Serial.println("raw/benchmark/smoothed after each scan, + and - the interrupts, * active");
    follow("since touchRead", 16);
    clear();
    follow("since the channel's clear", 8);
    steps();
    uint32_t filter = REG_READ(RTC_CNTL_TOUCH_FILTER_CTRL_REG);
    for (uint32_t debounce : { 0, 5 })
    {
        Serial.printf("Debounce %u\n", (unsigned)debounce);
        REG_WRITE(RTC_CNTL_TOUCH_FILTER_CTRL_REG, (filter & ~(7u << RTC_CNTL_TOUCH_DEBOUNCE_S)) | debounce << RTC_CNTL_TOUCH_DEBOUNCE_S);
        charges(500), delay(10), clear(), delay(50), charges(520);
        follow("500 to 520 charges", 12);
        charges(500);
        follow("  and back", 12);
    }
    for (uint32_t level : { 0, 2, 3 })
    {
        Serial.printf("Smoothing %u\n", (unsigned)level);
        REG_WRITE(RTC_CNTL_TOUCH_FILTER_CTRL_REG, (filter & ~(3u << RTC_CNTL_TOUCH_SMOOTH_LVL_S)) | level << RTC_CNTL_TOUCH_SMOOTH_LVL_S);
        charges(500), delay(10), clear(), delay(50), charges(503);
        follow("500 to 503 charges", 16);
    }
    for (uint32_t mode : { 1, 2, 3, 4, 5, 6, 7 })
    {
        Serial.printf("Filter mode %u\n", (unsigned)mode);
        REG_WRITE(RTC_CNTL_TOUCH_FILTER_CTRL_REG, (filter & ~(7u << RTC_CNTL_TOUCH_FILTER_MODE_S)) | mode << RTC_CNTL_TOUCH_FILTER_MODE_S);
        charges(500), delay(10), clear(), delay(50), charges(503);
        follow("500 to 503 charges", 16);
    }
    REG_WRITE(RTC_CNTL_TOUCH_FILTER_CTRL_REG, filter);
    charges(500);
    Serial.println("Eight scans' mean time by XPD_WAIT:");
    for (uint32_t wait : { 1, 4, 100, 200, 255 })
    {
        REG_SET_FIELD(RTC_CNTL_TOUCH_CTRL2_REG, RTC_CNTL_TOUCH_XPD_WAIT, wait);
        await(scanDone), await(scanDone);
        uint32_t from = micros();
        for (int n = 0; n < 8; ++n) await(scanDone);
        Serial.printf("  %u: %u us, raw %d\n", (unsigned)wait, (unsigned)((micros() - from) / 8), data(0));
    }
    Serial.println("Readings of the other pads:");
    for (int pin : { 8, 9, 10, 11, 12, 13, 14 })
    {
        touchRead(pin);
        delay(20);
        Serial.printf("  %d: %u\n", pin, (unsigned)touchRead(pin));
    }
    Serial.println("end");
}

void loop() { delay(1000); }
