// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// More cases of the ESP32-S3's timer group 0 and system timer, after S3Timers: the watchdog's prescaler and clock, and what makes
// comparator 2 of the system timer fire. Times are in us. Registers: ESP32-S3 Technical Reference Manual, chapters 11 to 13.

#include "esp_task_wdt.h"

static volatile uint32_t& Tg(uint32_t offset) { return *(volatile uint32_t*)(0x6001F000 + offset); }
static volatile uint32_t& Sys(uint32_t offset) { return *(volatile uint32_t*)(0x60023000 + offset); }
static portMUX_TYPE lock = portMUX_INITIALIZER_UNLOCKED;
static inline uint32_t cycles() { return ESP.getCycleCount(); }
static void IRAM_ATTR waitUs(uint32_t us) { uint32_t start = cycles(); while (us * 240 > cycles() - start) { } }

static const uint32_t En = 1u << 31, Up = 1u << 30, Reload = 1u << 29, Alarm = 1u << 10, Xtal = 1u << 9;
static uint32_t divided(uint32_t d) { return (d & 0xFFFF) << 13; }
static uint64_t IRAM_ATTR count() { Tg(0xC) = 1; while (Tg(0xC) >> 31) { } return (uint64_t)Tg(8) << 32 | Tg(4); }
static void load(uint64_t v) { Tg(0x18) = v; Tg(0x1C) = v >> 32; Tg(0x20) = 1; }
static void setAlarm(uint64_t v) { Tg(0x10) = v; Tg(0x14) = v >> 32; }

static void watchdog()
{
    esp_task_wdt_deinit();
    const uint32_t Key = 0x50D83AA1, Update = 1u << 22;
    auto set = [&](uint32_t offset, uint32_t value) { Tg(0x64) = Key; Tg(offset) = value; Tg(0x64) = 0; };
    // Stages 0, 1, and 3 interrupt, and stage 2 does nothing.
    const uint32_t config = 1u << 31 | 1u << 29 | 1u << 27 | 1u << 23;
    auto times = [&](const char* name, uint32_t us, auto start)
    {
        set(0x48, Update); Tg(0x7C) = 4;
        set(0x4C, 80u << 16 | 1); set(0x50, 100); set(0x54, 200); set(0x58, 300); set(0x5C, 50); set(0x48, Update);
        uint32_t at[12]; int n = 0;
        portENTER_CRITICAL(&lock);
        Tg(0x64) = Key; Tg(0x60) = 1; Tg(0x48) = config | Update; Tg(0x64) = 0;
        uint32_t from = cycles();
        start();
        while (us * 240 > cycles() - from && 12 > n) if (Tg(0x74) & 4) { at[n++] = (cycles() - from) / 240; Tg(0x7C) = 4; }
        portEXIT_CRITICAL(&lock);
        set(0x48, Update); Tg(0x7C) = 4;
        Serial.printf("watchdog %s:", name); for (int k = 0; n > k; ++k) Serial.printf(" %u", (unsigned)at[k]); Serial.println();
    };
    times("crystal from the start", 1100, [&] { set(0x48, Update); set(0x48, config | Update | 1u << 21); set(0x60, 1); });
    times("crystal from the start without update", 1100, [&] { set(0x48, 0); set(0x48, config | 1u << 21); set(0x60, 1); });
    times("prescaler 0, stages of 3", 9000, [&] { set(0x48, Update); set(0x4C, 0); set(0x50, 3); set(0x54, 3); set(0x5C, 3); set(0x48, config | Update); });
    times("prescaler 1, stages of 8000", 900, [&] { set(0x48, Update); set(0x4C, 1u << 16); set(0x50, 8000); set(0x54, 8000); set(0x5C, 8000); set(0x48, config | Update); });
    times("prescaler 8000, stages of 2, prescaler 4000 at 60", 3000, [&] { set(0x48, Update); set(0x4C, 8000u << 16 | 1); set(0x50, 2); set(0x54, 2); set(0x5C, 2); set(0x48, config | Update); waitUs(60); set(0x4C, 4000u << 16); });
    times("prescaler 8000, stages of 2, fed at 60", 1500, [&] { set(0x48, Update); set(0x4C, 8000u << 16 | 1); set(0x50, 2); set(0x54, 2); set(0x5C, 2); set(0x48, config | Update); waitUs(60); set(0x60, 1); });
    times("prescaler 8000, stages of 2, DIVCNT_RST at 60", 1500, [&] { set(0x48, Update); set(0x4C, 8000u << 16 | 1); set(0x50, 2); set(0x54, 2); set(0x5C, 2); set(0x48, config | Update); waitUs(60); set(0x4C, 8000u << 16 | 1); });
    times("prescaler 8000, stages of 2, stopped and started at 60", 1500, [&] { set(0x48, Update); set(0x4C, 8000u << 16 | 1); set(0x50, 2); set(0x54, 2); set(0x5C, 2); set(0x48, config | Update); waitUs(60); set(0x48, Update); set(0x48, config | Update); });
    times("no stage acts", 900, [&] { set(0x48, 1u << 31 | Update); waitUs(150); set(0x48, config | Update); });
    times("stage 0 off", 900, [&] { set(0x48, (config & ~(3u << 29)) | Update); });
}

static uint64_t IRAM_ATTR unit(int u) { Sys(4 + 4 * u) = 1u << 30; while (!(Sys(4 + 4 * u) >> 29 & 1)) { } uint32_t high = Sys(0x40 + 8 * u); return (uint64_t)high << 32 | Sys(0x44 + 8 * u); }
static void target(uint64_t t) { Sys(0x2C) = t >> 32; Sys(0x30) = t; }
static uint32_t raw() { return Sys(0x68) >> 2 & 1; }

static const uint32_t work = 1u << 22;
static void off() { Sys(0) = Sys(0) & ~work; waitUs(2); }
static void on() { Sys(0) = Sys(0) | work; }
static int real() { uint32_t t = Sys(0x84), h = Sys(0x88); int64_t d = (int64_t)((uint64_t)h << 32 | t) - (int64_t)unit(0); return d > 2000000000 ? 2000000000 : d < -2000000000 ? -2000000000 : (int)(d / 16); }

// A comparison that has been true and is cleared, then something, then whether it fires at once and by 60 us later.
static void after(const char* name, void (*action)())
{
    portENTER_CRITICAL(&lock);
    off(); Sys(0x3C) = 0; target(unit(0) + 16 * 1000000); Sys(0x58) = 1; waitUs(2); on(); waitUs(2);
    Sys(0x6C) = 4; target(unit(0) - 16); Sys(0x58) = 1; waitUs(3); uint32_t fired = raw(); int first = real(); Sys(0x6C) = 4; waitUs(1); uint32_t still = raw();
    action(); waitUs(2); uint32_t a = raw(); int r = real(); waitUs(60); uint32_t b = raw(); int e = real();
    portEXIT_CRITICAL(&lock);
    Serial.printf("fired %u (REAL_TARGET2 %d us ahead), cleared %u, %s: at once %u (%d), after 60 us %u (%d)\n", (unsigned)fired, first, (unsigned)still, name, (unsigned)a, r, (unsigned)b, e);
}

static void comparator()
{
    Sys(0x64) = Sys(0x64) & ~4u; // or esp_timer's handler on the other CPU clears the interrupt
    after("nothing", [] { });
    after("loaded behind", [] { target(unit(0) - 32); Sys(0x58) = 1; });
    after("loaded 20 us ahead", [] { target(unit(0) + 320); Sys(0x58) = 1; });
    after("loaded 2^51 ahead", [] { target((unit(0) + (1ull << 51)) & ((1ull << 52) - 1)); Sys(0x58) = 1; });
    after("work off for 2 us", [] { off(); on(); });
    after("work off for an instant", [] { Sys(0) = Sys(0) & ~work; on(); });
    after("work off", [] { off(); });
    after("off, loaded 2^51 less 1 s ahead, on", [] { off(); target((unit(0) + (1ull << 51) - 16000000) & ((1ull << 52) - 1)); Sys(0x58) = 1; on(); });
    after("off, loaded 2^51 and 1 s ahead, on", [] { off(); target((unit(0) + (1ull << 51) + 16000000) & ((1ull << 52) - 1)); Sys(0x58) = 1; on(); });
    after("off, loaded 2^52 less 1 s ahead, on", [] { off(); target((unit(0) - 16000000) & ((1ull << 52) - 1)); Sys(0x58) = 1; on(); });
    after("period of 30 us with COMP2_LOAD", [] { Sys(0x3C) = 480; Sys(0x58) = 1; Sys(0x3C) = 480 | 1u << 30; });
    after("period of 40 us without COMP2_LOAD", [] { Sys(0x3C) = 640 | 1u << 30; });
    after("off, period of 40 us without COMP2_LOAD, on", [] { off(); Sys(0x3C) = 640 | 1u << 30; on(); });
    after("off, period of 50 us, then COMP2_LOAD, on", [] { off(); Sys(0x3C) = 800 | 1u << 30; Sys(0x58) = 1; on(); });
    after("off, period of 50 us, COMP2_LOAD before the mode, on", [] { off(); Sys(0x3C) = 800; Sys(0x58) = 1; Sys(0x3C) = 800 | 1u << 30; on(); });
    after("unit 1", [] { Sys(0x3C) = 1u << 31; });
    auto periods = [](const char* name, uint32_t us, auto between)
    {
        uint32_t at[10]; int n = 0;
        portENTER_CRITICAL(&lock);
        off(); Sys(0x3C) = 480; Sys(0x58) = 1; waitUs(2); Sys(0x3C) = 480 | 1u << 30; Sys(0x6C) = 4; on();
        uint32_t from = cycles(); bool changed = false;
        while (us * 240 > cycles() - from && 10 > n)
        {
            if (raw()) { at[n++] = (cycles() - from) / 240; Sys(0x6C) = 4; }
            if (!changed && 50 * 240 < cycles() - from) { changed = true; between(); }
        }
        portEXIT_CRITICAL(&lock);
        Serial.printf("period of 30 us, %s at 50:", name); for (int k = 0; n > k; ++k) Serial.printf(" %u", (unsigned)at[k]); Serial.println();
    };
    periods("work off for 2 us", 200, [] { off(); on(); });
    periods("mode off and on", 200, [] { Sys(0x3C) = 480; waitUs(2); Sys(0x3C) = 480 | 1u << 30; });
    periods("target loaded 10 us ahead", 200, [] { target(unit(0) + 160); Sys(0x58) = 1; });
    periods("unit's update", 200, [] { unit(0); });
    periods("unit 0 moved 100 us on", 200, [] { uint64_t t = unit(0) + 1600; Sys(0x0C) = t >> 32; Sys(0x10) = t; Sys(0x5C) = 1; });
    periods("unit 0 moved 65 us back", 200, [] { uint64_t t = unit(0) - 1040; Sys(0x0C) = t >> 32; Sys(0x10) = t; Sys(0x5C) = 1; });
    off(); Sys(0x6C) = 4;
}

void setup()
{
    Serial.begin(115200);
    delay(6000);
    Serial.println("S3TimersMore");
    watchdog();
    comparator();
    Serial.println("end");
}

void loop() { delay(1000); }
