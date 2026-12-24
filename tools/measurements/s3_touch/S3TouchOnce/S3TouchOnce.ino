// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// The time of an ESP32-S3's touch scan that software starts, from TOUCH_START_EN to SENS_TOUCH_MEAS_DONE and to the interrupts'
// raw bits, by the pads in it and the sleep cycles.
#include "soc/rtc_cntl_reg.h"
#include "soc/sens_reg.h"

static uint32_t since;
static uint32_t us(void) { return (esp_cpu_get_cycle_count() - since) / 240; }

static void once(const char *what, bool force = true)
{
    REG_CLR_BIT(RTC_CNTL_TOUCH_CTRL2_REG, RTC_CNTL_TOUCH_SLP_TIMER_EN | RTC_CNTL_TOUCH_START_EN);
    if (force) REG_SET_BIT(RTC_CNTL_TOUCH_CTRL2_REG, RTC_CNTL_TOUCH_START_FORCE);
    delay(20);
    REG_WRITE(RTC_CNTL_INT_CLR_REG, 1u << 6 | 1u << 4);
    int before = REG_READ(SENS_SAR_TOUCH_CHN_ST_REG) >> 31;
    since = esp_cpu_get_cycle_count();
    REG_SET_BIT(RTC_CNTL_TOUCH_CTRL2_REG, RTC_CNTL_TOUCH_START_EN);
    REG_CLR_BIT(RTC_CNTL_TOUCH_CTRL2_REG, RTC_CNTL_TOUCH_START_EN);
    int after = REG_READ(SENS_SAR_TOUCH_CHN_ST_REG) >> 31;
    uint32_t fell = 0, done = 0, pad = 0, scan = 0;
    while (us() < 30000)
    {
        uint32_t now = us(), raw = REG_READ(RTC_CNTL_INT_RAW_REG);
        bool high = REG_READ(SENS_SAR_TOUCH_CHN_ST_REG) >> 31;
        if (!fell && !high) fell = now + 1;
        if (!done && fell && high) done = now;
        if (!pad && raw & 1u << 6) pad = now;
        if (!scan && raw & 1u << 4) scan = now;
    }
    Serial.printf("  %s: MEAS_DONE %d before, %d after the start, low from %u us, set after %u us; TOUCH_DONE %u us, TOUCH_SCAN_DONE %u us\n", what, before, after, (unsigned)fell, (unsigned)done, (unsigned)pad, (unsigned)scan);
}

void setup()
{
    Serial.begin(115200);
    delay(6000);
    Serial.println("S3TouchOnce");
    uint32_t control;
    touchRead(5);
    delay(50);
    once("one pad, without TOUCH_START_FORCE", false);
    once("one pad");
    control = REG_READ(RTC_CNTL_TOUCH_CTRL1_REG);
    REG_WRITE(RTC_CNTL_TOUCH_CTRL1_REG, (control & 0xFFFF0000) | 100);
    once("one pad, 100 sleep");
    REG_WRITE(RTC_CNTL_TOUCH_CTRL1_REG, (control & 0xFFFF) | 100u << 16);
    once("one pad, 100 charges");
    REG_WRITE(RTC_CNTL_TOUCH_CTRL1_REG, control);
    REG_CLR_BIT(RTC_CNTL_TOUCH_CTRL2_REG, RTC_CNTL_TOUCH_START_FORCE);
    touchRead(6);
    delay(50);
    once("two pads");
    REG_WRITE(RTC_CNTL_TOUCH_CTRL1_REG, (control & 0xFFFF0000) | 100);
    once("two pads, 100 sleep");
    Serial.println("end");
}

void loop() { delay(1000); }
