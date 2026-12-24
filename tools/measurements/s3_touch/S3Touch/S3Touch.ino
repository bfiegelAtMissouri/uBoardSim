// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// The ESP32-S3's touch sensor as Arduino's touchRead() sets it up, on pins with nothing wired to them: the time of a scan by the
// pads in it, the charge cycles, and the sleep between scans, and what the pads read.
#include "soc/rtc_cntl_reg.h"
#include "soc/rtc_io_reg.h"
#include "soc/sens_reg.h"
#include "soc/rtc.h"

static const uint32_t scanDone = 1u << 4, measured = 1u << 6;

static void await(uint32_t bit)
{
    REG_WRITE(RTC_CNTL_INT_CLR_REG, bit);
    uint32_t from = micros();
    while (!(REG_READ(RTC_CNTL_INT_RAW_REG) & bit) && micros() - from < 200000) { }
}

// Eight scans' mean time in us, and that between two pads' measurements in a scan.
static void scans(const char *what)
{
    REG_WRITE(RTC_CNTL_INT_ENA_W1TC_REG, scanDone | 1u << 6 | 1u << 7 | 1u << 8); // the driver's handler clears what is awaited here
    await(scanDone);
    uint32_t from = micros();
    for (int n = 0; n < 8; ++n) await(scanDone);
    uint32_t scan = (micros() - from) / 8;
    int pads = 0;
    from = micros();
    while (micros() - from < scan * 8)
        if (REG_READ(RTC_CNTL_INT_RAW_REG) & measured)
        {
            REG_WRITE(RTC_CNTL_INT_CLR_REG, measured);
            ++pads;
        }
    Serial.printf("  %s: %u us, %d measurements in 8 scans; MAP %x, CTRL1 %x\n", what, (unsigned)scan, pads, (unsigned)REG_GET_FIELD(RTC_CNTL_TOUCH_SCAN_CTRL_REG, RTC_CNTL_TOUCH_SCAN_PAD_MAP),
        (unsigned)REG_READ(RTC_CNTL_TOUCH_CTRL1_REG));
}

static uint32_t data(int pad, int select)
{
    REG_SET_FIELD(SENS_SAR_TOUCH_CONF_REG, SENS_TOUCH_DATA_SEL, select);
    delayMicroseconds(50);
    return REG_READ(SENS_SAR_TOUCH_STATUS1_REG + 4 * (pad - 1)) & 0x3FFFFF;
}

static void values(int pad)
{
    int raw = data(pad, 0), benchmark = data(pad, 2), smooth = data(pad, 3);
    Serial.printf("  pad %d: raw %d, benchmark %d, smooth %d\n", pad, raw, benchmark, smooth);
}

void setup()
{
    Serial.begin(115200);
    delay(6000);
    Serial.println("S3Touch");
    uint32_t from = micros();
    uint32_t value = touchRead(5);
    uint32_t took = micros() - from;
    Serial.printf("The first touchRead(5) took %u us and gave %u\n", (unsigned)took, (unsigned)value);
    Serial.printf("  SCAN_CTRL %x, CTRL1 %x, CTRL2 %x, FILTER %x, SLP_THRES %x, APPROACH %x, TIMEOUT %x, DAC %x %x, threshold %u\n", (unsigned)REG_READ(RTC_CNTL_TOUCH_SCAN_CTRL_REG),
        (unsigned)REG_READ(RTC_CNTL_TOUCH_CTRL1_REG), (unsigned)REG_READ(RTC_CNTL_TOUCH_CTRL2_REG), (unsigned)REG_READ(RTC_CNTL_TOUCH_FILTER_CTRL_REG),
        (unsigned)REG_READ(RTC_CNTL_TOUCH_SLP_THRES_REG), (unsigned)REG_READ(RTC_CNTL_TOUCH_APPROACH_REG), (unsigned)REG_READ(RTC_CNTL_TOUCH_TIMEOUT_CTRL_REG),
        (unsigned)REG_READ(RTC_CNTL_TOUCH_DAC_REG), (unsigned)REG_READ(RTC_CNTL_TOUCH_DAC1_REG), (unsigned)REG_READ(SENS_SAR_TOUCH_THRES5_REG));
    values(5);
    scans("one pad");
    from = micros();
    value = touchRead(6);
    took = micros() - from;
    Serial.printf("The first touchRead(6) took %u us and gave %u\n", (unsigned)took, (unsigned)value);
    values(5);
    values(6);
    scans("two pads");
    for (int pin : { 9, 10, 11, 12 }) touchRead(pin);
    scans("six pads");
    for (int pad : { 5, 6, 9, 10, 11, 12 }) values(pad);
    uint32_t control = REG_READ(RTC_CNTL_TOUCH_CTRL1_REG);
    for (uint32_t charges : { 100, 1000, 2000 })
    {
        REG_WRITE(RTC_CNTL_TOUCH_CTRL1_REG, charges << 16 | (control & 0xFFFF));
        delay(100);
        char what[32];
        snprintf(what, sizeof what, "six pads, %u charges", (unsigned)charges);
        scans(what);
        values(5);
        values(10);
    }
    for (uint32_t sleep : { 1, 100, 1000 })
    {
        REG_WRITE(RTC_CNTL_TOUCH_CTRL1_REG, (control & 0xFFFF0000) | sleep);
        delay(100);
        char what[32];
        snprintf(what, sizeof what, "six pads, %u sleep", (unsigned)sleep);
        scans(what);
    }
    REG_WRITE(RTC_CNTL_TOUCH_CTRL1_REG, control);
    delay(50);
    Serial.printf("RTC slow clock %u Hz; fifty readings of pad 5:", (unsigned)rtc_clk_slow_freq_get_hz());
    uint32_t low = ~0u, high = 0;
    for (int n = 0; n < 50; ++n)
    {
        delay(3);
        uint32_t now = data(5, 0);
        low = min(low, now), high = max(high, now);
    }
    Serial.printf(" %u to %u\n", (unsigned)low, (unsigned)high);
    from = micros();
    int calls = 0;
    while (micros() - from < 1000) touchRead(5), ++calls;
    Serial.printf("touchRead(5) %d times in 1000 us\n", calls);
    Serial.println("end");
}

void loop() { delay(1000); }
