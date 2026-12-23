// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// The ESP32-S3's timer group 0 (its timer 0 and its watchdog's interrupt stages) and system timer (comparator 2 and both units) in
// the cases the manual leaves open. Times are in the CPU's cycles at 240 MHz; one timer tick is 1 us unless a line says so.
// Registers: ESP32-S3 Technical Reference Manual, chapters 11 to 13.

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

static void rates()
{
    for (uint32_t crystal : { (uint32_t)0, (uint32_t)Xtal })
        for (uint32_t d : { 0, 1, 2, 3, 4, 5, 7, 80, 40000, 65535 })
        {
            Tg(0) = 0; load(0);
            uint32_t length = 0 == d || 1000 < d ? 30000 : 1000;
            portENTER_CRITICAL(&lock);
            Tg(0) = Up | crystal | divided(d) | En;
            uint64_t a = count(); uint32_t from = cycles();
            waitUs(length);
            uint64_t b = count(); uint32_t to = cycles();
            Tg(0) = Tg(0) & ~En;
            portEXIT_CRITICAL(&lock);
            Serial.printf("rate %s divider %u: %u ticks in %u cycles\n", crystal ? "crystal" : "APB", (unsigned)d, (unsigned)(b - a), (unsigned)(to - from));
        }
}

static void alarms()
{
    for (uint32_t up : { (uint32_t)Up, (uint32_t)0 })
        for (uint32_t reload : { (uint32_t)0, (uint32_t)Reload })
            for (int distance : { 50, 1, 0, -1, -10 })
            {
                Tg(0) = 0; Tg(0x7C) = 7;
                int sign = up ? 1 : -1;
                load(1000 + 4000); uint64_t start = 1000 + 4000;
                setAlarm(start + sign * distance);
                Tg(0) = up | reload | divided(80) | Alarm;
                Tg(0x18) = 3000;
                uint32_t stopped = Tg(0x74) & 7;
                portENTER_CRITICAL(&lock);
                Tg(0) = up | reload | divided(80) | Alarm | En;
                waitUs(20); uint32_t early = Tg(0x74) & 7;
                waitUs(80); uint64_t now = count();
                uint32_t raw = Tg(0x74) & 7, config = Tg(0);
                Tg(0x7C) = 1; waitUs(3); uint32_t again = Tg(0x74) & 7;
                portEXIT_CRITICAL(&lock);
                Serial.printf("alarm %s%s %+d ahead: raw stopped %u, 20 us %u, 100 us %u, cleared %u, alarm_en %u, count %d\n", up ? "up" : "down",
                    reload ? " reload" : "", distance, (unsigned)stopped, (unsigned)early, (unsigned)raw, (unsigned)again, (unsigned)(config >> 10 & 1), (int)now);
            }
    // Armed again after it passed, and an alarm moved behind the count.
    Tg(0) = 0; Tg(0x7C) = 7; load(0); setAlarm(10);
    portENTER_CRITICAL(&lock);
    Tg(0) = Up | divided(80) | Alarm | En; waitUs(30);
    uint32_t a = Tg(0x74) & 1; Tg(0x7C) = 1; Tg(0) = Up | divided(80) | Alarm | En; waitUs(3); uint32_t b = Tg(0x74) & 1, armed = Tg(0) >> 10 & 1;
    Tg(0x7C) = 1; setAlarm(1000); Tg(0) = Up | divided(80) | Alarm | En; waitUs(5); uint32_t c = Tg(0x74) & 1; setAlarm(20); waitUs(5); uint32_t d = Tg(0x74) & 1, e = Tg(0) >> 10 & 1;
    portEXIT_CRITICAL(&lock);
    Serial.printf("alarm passed %u, armed behind %u (alarm_en %u), ahead %u, moved behind %u (alarm_en %u)\n", a, b, armed, c, d, e);
    Tg(0x7C) = 1; Tg(0x70) = 0; Tg(0) = Up | divided(80) | En; load(100); setAlarm(50); waitUs(3); a = Tg(0x74) & 1; Tg(0) = Tg(0) | Alarm; waitUs(3);
    Serial.printf("alarm off %u, on %u, INT_ST with INT_ENA 0: %u\n", a, (unsigned)(Tg(0x74) & 1), (unsigned)(Tg(0x78) & 1));
}

static void prescaler()
{
    const uint32_t on = Up | divided(8000) | En; // 100 us a tick
    auto run = [&](const char* name, auto between)
    {
        Tg(0) = Up | divided(8000) | 1 << 12; load(0);
        portENTER_CRITICAL(&lock);
        Tg(0) = on; waitUs(60); between(); waitUs(60); uint64_t n = count();
        waitUs(50); uint64_t m = count();
        portEXIT_CRITICAL(&lock);
        Serial.printf("prescaler %s: %u at 120 us, %u at 170 us\n", name, (unsigned)n, (unsigned)m);
    };
    run("alone", [] { });
    run("stopped and started", [&] { Tg(0) = on & ~En; Tg(0) = on; });
    run("DIVCNT_RST running", [&] { Tg(0) = on | 1 << 12; });
    run("DIVCNT_RST stopped", [&] { Tg(0) = on & ~En; Tg(0) = (on & ~En) | 1 << 12; Tg(0) = on; });
    run("loaded", [] { Tg(0x20) = 1; });
    run("divider 4000", [&] { Tg(0) = Up | divided(4000) | En; });
    run("divider 16000", [&] { Tg(0) = Up | divided(16000) | En; });
    Tg(0) = 0; load(0); Tg(0) = Up | divided(80) | En;
    portENTER_CRITICAL(&lock);
    count(); waitUs(20); uint32_t held = Tg(4); Tg(0xC) = 0; uint32_t r = Tg(0xC); waitUs(1); uint32_t zero = Tg(4); waitUs(20);
    Tg(0xC) = 1u << 31; uint32_t busy[4]; for (auto& x : busy) x = Tg(0xC); waitUs(1); uint32_t high = Tg(4);
    portEXIT_CRITICAL(&lock);
    Serial.printf("latch held %u, UPDATE 0 gives %u (reads %x), bit 31 gives %u (reads %x %x %x %x)\n", (unsigned)held, (unsigned)zero, (unsigned)r, (unsigned)high,
        (unsigned)busy[0], (unsigned)busy[1], (unsigned)busy[2], (unsigned)busy[3]);
    for (uint32_t up : { (uint32_t)Up, (uint32_t)0 })
    {
        Tg(0) = 0; load(up ? (1ull << 54) - 5 : 5); Tg(0) = up | divided(80) | En; waitUs(20); uint64_t n = count();
        Serial.printf("wraps %s: %x %08x\n", up ? "up" : "down", (unsigned)(n >> 32), (unsigned)n);
    }
    Tg(0) = 0;
    for (uint32_t o : { 0x10, 0x14, 0x18, 0x1C, 0x4, 0x8, 0x20 }) { Tg(o) = ~0u; Serial.printf("register %02x written ffffffff reads %08x\n", (unsigned)o, (unsigned)Tg(o)); }
    Tg(0) = 0x7FFFFFFF; Serial.printf("T0CONFIG written 7fffffff reads %08x\n", (unsigned)Tg(0)); Tg(0) = 0; Tg(0x7C) = 7;
}

static void watchdog()
{
    esp_task_wdt_deinit();
    const uint32_t Key = 0x50D83AA1, Update = 1u << 22;
    Serial.printf("watchdog registers %08x %08x %08x %08x %08x %08x %08x\n", (unsigned)Tg(0x48), (unsigned)Tg(0x4C), (unsigned)Tg(0x50), (unsigned)Tg(0x54), (unsigned)Tg(0x58), (unsigned)Tg(0x5C), (unsigned)Tg(0x64));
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
    times("stages 100 200 300 50", 1500, [] { });
    times("fed at 60", 500, [&] { waitUs(60); set(0x60, 1); });
    times("fed at 60 with 0", 500, [&] { waitUs(60); set(0x60, 0); });
    times("fed at 60 without the key", 500, [&] { waitUs(60); Tg(0x60) = 1; });
    times("fed at 150", 600, [&] { waitUs(150); set(0x60, 1); });
    times("stage 0 to 200 at 60", 600, [&] { waitUs(60); set(0x50, 200); });
    times("stage 0 to 200 at 60 and updated", 600, [&] { waitUs(60); set(0x50, 200); set(0x48, config | Update); });
    times("stage 0 to 30 at 60", 600, [&] { waitUs(60); set(0x50, 30); });
    times("prescaler 160 at 60", 1100, [&] { waitUs(60); set(0x4C, 160u << 16); });
    times("prescaler 160 at 60 and updated", 1100, [&] { waitUs(60); set(0x4C, 160u << 16); set(0x48, config | Update); });
    times("prescaler 160 and DIVCNT_RST at 60", 1100, [&] { waitUs(60); set(0x4C, 160u << 16 | 1); });
    times("crystal at 60 and updated", 1100, [&] { waitUs(60); set(0x48, config | Update | 1u << 21); });
    times("stopped at 60 to 200", 900, [&] { waitUs(60); set(0x48, (config & ~(1u << 31)) | Update); waitUs(140); set(0x48, config | Update); });
    times("stopped without update at 60", 500, [&] { waitUs(60); set(0x48, config & ~(1u << 31)); });
    times("actions off without update at 60", 500, [&] { waitUs(60); set(0x48, 1u << 31); });
    times("stage 1 of 0 ticks", 900, [&] { set(0x54, 0); set(0x48, config | Update); });
    times("prescaler 0", 900, [&] { set(0x4C, 0); set(0x50, 60000); set(0x54, 1000); set(0x48, config | Update); set(0x60, 1); });
    Tg(0x64) = Key; for (uint32_t o : { 0x4C, 0x50, 0x54, 0x58, 0x5C, 0x60, 0x64 }) { uint32_t was = Tg(o); Tg(o) = 0xFFFFFFFE; uint32_t r = Tg(o); Tg(0x64) = Key; Tg(o) = was; Tg(0x64) = Key; Serial.printf("register %02x written fffffffe reads %08x\n", (unsigned)o, (unsigned)r); }
    Tg(0x64) = 0;
}

static uint64_t IRAM_ATTR unit(int u) { Sys(4 + 4 * u) = 1u << 30; while (!(Sys(4 + 4 * u) >> 29 & 1)) { } uint32_t high = Sys(0x40 + 8 * u); return (uint64_t)high << 32 | Sys(0x44 + 8 * u); }
static void target(uint64_t t) { Sys(0x2C) = t >> 32; Sys(0x30) = t; }
static uint32_t raw() { return Sys(0x68) >> 2 & 1; }

static void systemTimer()
{
    Serial.printf("systimer conf %08x, target confs %08x %08x %08x, ena %x\n", (unsigned)Sys(0), (unsigned)Sys(0x34), (unsigned)Sys(0x38), (unsigned)Sys(0x3C), (unsigned)Sys(0x64));
    portENTER_CRITICAL(&lock);
    uint32_t ena = Sys(0x64), conf = Sys(0), op[8], after[4]; Sys(0x64) = ena & ~4u;
    uint32_t idle = Sys(4); Sys(4) = 1u << 30; for (auto& x : op) x = Sys(4); waitUs(1); for (auto& x : after) x = Sys(4);
    uint32_t low = Sys(0x44); waitUs(5); uint32_t same = Sys(0x44) == low; Sys(4) = 0; waitUs(1); uint32_t none = Sys(0x44) == low;
    portEXIT_CRITICAL(&lock);
    Serial.printf("UNIT0_OP idle %08x, after UPDATE", (unsigned)idle); for (auto x : op) Serial.printf(" %x", (unsigned)(x >> 28)); Serial.printf(", later"); for (auto x : after) Serial.printf(" %x", (unsigned)(x >> 28));
    Serial.printf("; value held %u, UPDATE 0 ignored %u\n", (unsigned)same, (unsigned)none);
    const uint32_t work = 1u << 22;
    auto shot = [&](const char* name, int distance, bool loadIt, bool stop, auto between)
    {
        portENTER_CRITICAL(&lock);
        Sys(0) = Sys(0) & ~work; Sys(0x3C) = 0; Sys(0x6C) = 4;
        if (!stop) Sys(0) = Sys(0) | work;
        uint64_t now = unit(0); target(now + distance * 16);
        if (loadIt) Sys(0x58) = 1;
        waitUs(3); uint32_t a = raw(); waitUs(30); uint32_t b = raw(); between(); waitUs(20); uint32_t c = raw();
        portEXIT_CRITICAL(&lock);
        Serial.printf("one-shot %s, %d us: 3 us %u, 33 us %u, then %u\n", name, distance, (unsigned)a, (unsigned)b, (unsigned)c);
    };
    for (int d : { 10, 0, -10, -100000 }) shot("loaded, cleared at 33", d, true, false, [] { Sys(0x6C) = 4; });
    shot("ahead by 2^51", 0, true, false, [&] { Sys(0x6C) = 4; target((unit(0) + (1ull << 51)) & ((1ull << 52) - 1)); Sys(0x58) = 1; });
    shot("ahead by 2^51 less 1 s", 0, true, false, [&] { Sys(0x6C) = 4; target((unit(0) + (1ull << 51) - 16000000) & ((1ull << 52) - 1)); Sys(0x58) = 1; });
    shot("ahead by 2^51 and 1 s", 0, true, false, [&] { Sys(0x6C) = 4; target((unit(0) + (1ull << 51) + 16000000) & ((1ull << 52) - 1)); Sys(0x58) = 1; });
    shot("not loaded", 10, false, false, [] { });
    shot("stopped, then started", 10, true, true, [&] { Sys(0) = Sys(0) | work; });
    shot("ahead, stopped at 33", 40, true, false, [&] { Sys(0) = Sys(0) & ~work; });
    shot("stopped and started again at 33", 40, true, false, [&] { Sys(0) = Sys(0) & ~work; Sys(0) = Sys(0) | work; });
    shot("fired, stopped and started again", 10, true, false, [&] { Sys(0x6C) = 4; Sys(0) = Sys(0) & ~work; waitUs(1); Sys(0) = Sys(0) | work; });
    auto periods = [&](const char* name, uint32_t period, uint32_t us, auto start, auto between)
    {
        uint32_t at[10]; int n = 0;
        portENTER_CRITICAL(&lock);
        Sys(0) = Sys(0) & ~work; Sys(0x3C) = period; Sys(0x58) = 1; Sys(0x6C) = 4;
        start(); uint32_t from = cycles(); bool changed = false;
        while (us * 240 > cycles() - from && 10 > n)
        {
            if (raw()) { at[n++] = (cycles() - from) / 240; Sys(0x6C) = 4; }
            if (!changed && 50 * 240 < cycles() - from) { changed = true; between(); }
        }
        uint32_t real = Sys(0x84); uint64_t now = unit(0); 
        portEXIT_CRITICAL(&lock);
        Serial.printf("period %s:", name); for (int k = 0; n > k; ++k) Serial.printf(" %u", (unsigned)at[k]); Serial.printf("; REAL_TARGET2 - unit %d\n", (int)(real - (uint32_t)now));
    };
    auto on = [&] { Sys(0x3C) = Sys(0x3C) | 1u << 30; Sys(0) = Sys(0) | work; };
    periods("of 30 us", 480, 200, on, [] { });
    periods("of 30 us, started 20 us after COMP2_LOAD", 480, 200, [&] { waitUs(20); on(); }, [] { });
    periods("of 30 us, enabled before the mode", 480, 200, [&] { Sys(0) = Sys(0) | work; waitUs(7); Sys(0x3C) = 480 | 1u << 30; }, [] { });
    periods("of 30 us, COMP2_LOAD at 50", 480, 200, on, [] { Sys(0x58) = 1; });
    periods("of 30 us, 45 us at 50", 480, 250, on, [] { Sys(0x3C) = 720 | 1u << 30; });
    periods("of 30 us, 45 us and COMP2_LOAD at 50", 480, 250, on, [] { Sys(0x3C) = 720 | 1u << 30; Sys(0x58) = 1; });
    periods("of 30 us, stopped and started at 50", 480, 200, on, [&] { Sys(0) = Sys(0) & ~work; Sys(0) = Sys(0) | work; });
    periods("of 0", 0, 100, on, [] { });
    portENTER_CRITICAL(&lock);
    Sys(0) = Sys(0) & ~work; Sys(0x3C) = 0; Sys(0x6C) = 4;
    uint64_t before = unit(1); Sys(0) = Sys(0) & ~(1u << 29); uint64_t x = unit(1); waitUs(20); uint64_t y = unit(1);
    Sys(0x14) = (before + 16000) >> 32; Sys(0x18) = before + 16000; uint64_t z = unit(1); Sys(0x60) = 1; waitUs(1); uint64_t w = unit(1); Sys(0) = conf; waitUs(10); uint64_t v = unit(1);
    portEXIT_CRITICAL(&lock);
    Serial.printf("unit 1 stopped %u, load alone %u, UNIT1_LOAD %u, runs %d us after 10\n", (unsigned)(y - x), (unsigned)(z - y), (unsigned)(w - before), (int)(v - w) / 16);
    for (uint32_t o : { 0x0C, 0x10, 0x2C, 0x30, 0x5C, 0x58, 0x74, 0x84, 0x88 }) { if (0x5C != o && 0x58 != o) Sys(o) = ~0u; Serial.printf("systimer register %02x written ffffffff reads %08x\n", (unsigned)o, (unsigned)Sys(o)); }
    Sys(0x3C) = 0x3FFFFFFF; Serial.printf("TARGET2_CONF written 3fffffff reads %08x\n", (unsigned)Sys(0x3C)); Sys(0x3C) = 0;
}

void setup()
{
    Serial.begin(115200);
    delay(6000);
    Serial.println("S3Timers");
    rates();
    alarms();
    prescaler();
    watchdog();
    systemTimer();
    Serial.println("end");
}

void loop() { delay(1000); }
