// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// Whether an ESP32-S3's timers go on while core 0 is stalled (RTC_CNTL_SW_STALL, as esp_cpu_stall sets it): the system timer's two
// counters, with and without SYSTIMER_CONF's stall bits, and a timer group's. Registers: ESP32-S3 Technical Reference Manual,
// chapters 10, 11, and 12.

#include "esp_cpu.h"

static volatile uint32_t& Reg(uint32_t address) { return *(volatile uint32_t*)address; }
static portMUX_TYPE lock = portMUX_INITIALIZER_UNLOCKED;
static inline uint32_t cycles() { return ESP.getCycleCount(); }

static uint32_t unit(int n)
{
    Reg(0x60023004 + 4 * n) = 1u << 30;
    for (int k = 0; 100 > k && !(Reg(0x60023004 + 4 * n) >> 29 & 1); ++k) { }
    return Reg(0x60023044 + 8 * n);
}

static uint32_t timer1() { Reg(0x6002000C) = 1; for (int k = 0; 100 > k && Reg(0x6002000C) >> 31; ++k) { } return Reg(0x60020004); }

static void stall(const char* name, uint32_t bits, bool stalls)
{
    portENTER_CRITICAL(&lock);
    uint32_t kept = Reg(0x60023000);
    Reg(0x60023000) = kept & ~(0xFu << 25) | bits << 25;
    if (stalls) esp_cpu_stall(0);
    uint32_t a = unit(0), b = unit(1), t = timer1(), from = cycles();
    while (2 * 240000 > cycles() - from) { }
    uint32_t a1 = unit(0), b1 = unit(1), t1 = timer1();
    if (stalls) esp_cpu_unstall(0);
    Reg(0x60023000) = kept;
    portEXIT_CRITICAL(&lock);
    Serial.printf("%s, conf %x: unit 0 %u, unit 1 %u, timer %u\n", name, (unsigned)kept, (unsigned)(a1 - a), (unsigned)(b1 - b), (unsigned)(t1 - t));
    Serial.flush(); delay(20);
}

void setup()
{
    Serial.begin(115200);
    delay(6000);
    Serial.println("S3StallTimer");
    Reg(0x600C0018) = Reg(0x600C0018) | 1 << 15; Reg(0x600C0020) = Reg(0x600C0020) & ~(1u << 15);
    Reg(0x60020000) = 1u << 31 | 1u << 30 | 80 << 13;
    stall("runs, no bits", 0, false); stall("runs, all bits", 0xF, false); stall("stalled, no bits", 0, true);
    for (uint32_t bit : { 1, 2, 4, 8, 15 }) { char name[24]; snprintf(name, sizeof name, "stalled, bits %x", (unsigned)bit); stall(name, bit, true); }
    Serial.println("end");
}

void loop() { delay(1000); }
