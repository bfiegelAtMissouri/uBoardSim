// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// What an ESP32-S3's peripherals do while SYSTEM_PERIP_CLK_EN0 or 1 stops their clock: whether a register reads and takes writes, and
// whether timers go on; and how fast timers count while the CPU runs from the crystal. Registers: ESP32-S3 Technical Reference
// Manual, chapter 17 and each peripheral's.

#include "esp_cpu.h"

static volatile uint32_t& Reg(uint32_t address) { return *(volatile uint32_t*)address; }
static portMUX_TYPE lock = portMUX_INITIALIZER_UNLOCKED;
static inline uint32_t cycles() { return ESP.getCycleCount(); }

struct Block { const char* name; int enable, bit; uint32_t address, first, second; };
static const Block blocks[] = {
    { "UART0", 0, 2, 0x60000014, 0x123, 0x345 }, { "UHCI0", 0, 8, 0x60014000, 0x20, 0x40 }, { "TWAI", 0, 19, 0x6002B018, 0x5, 0xA },
    { "APB_SARADC", 0, 28, 0x60040008, 0x1111, 0x2222 }, { "GDMA", 1, 6, 0x6003F004, 0x5, 0xA }, { "LCD_CAM", 1, 8, 0x60041010, 0x1111, 0x2222 } };

static void gate(int index)
{
    const Block& b = blocks[index];
    volatile uint32_t &enable = Reg(0x600C0018 + 4 * b.enable), &reset = Reg(0x600C0020 + 4 * b.enable);
    uint32_t bit = 1u << b.bit;
    portENTER_CRITICAL(&lock);
    uint32_t was = enable, held = reset;
    enable = was | bit; reset = held & ~bit;
    if (0x6001E004 == b.address || 0x6002C004 == b.address) Reg(b.address - 4 + 0x128) = 1; // CLK_EN of the registers
    Reg(b.address) = b.first; uint32_t on = Reg(b.address);
    enable = was & ~bit;
    uint32_t off = Reg(b.address);
    Reg(b.address) = b.second; uint32_t written = Reg(b.address);
    enable = was | bit;
    uint32_t back = Reg(b.address);
    enable = was; reset = held;
    portEXIT_CRITICAL(&lock);
    Serial.printf("%s: on %x, off %x, written %x, on again %x\n", b.name, (unsigned)on, (unsigned)off, (unsigned)written, (unsigned)back);
    Serial.flush(); delay(20);
}

// Timer group 0's watchdog: whether a stage of 3 ms ends while the clock is off for 2 ms of it, seen by the time it takes in all.
static void watchdog(bool off)
{
    volatile uint32_t& enable = Reg(0x600C0018);
    portENTER_CRITICAL(&lock);
    esp_cpu_stall(0); // its idle task feeds this watchdog
    enable = enable | 1 << 13; Reg(0x600C0020) = Reg(0x600C0020) & ~(1u << 13);
    Reg(0x6001F064) = 0x50D83AA1;
    uint32_t kept[] = { Reg(0x6001F048), Reg(0x6001F04C), Reg(0x6001F050), Reg(0x6001F054), Reg(0x6001F070) };
    Reg(0x6001F070) = 0;
    Reg(0x6001F048) = 0; Reg(0x6001F04C) = 80 << 16; Reg(0x6001F050) = 3000; Reg(0x6001F054) = 1000000;
    Reg(0x6001F07C) = 4;
    Reg(0x6001F048) = 1u << 31 | 1u << 29 | 1u << 22; Reg(0x6001F060) = 1;
    uint32_t from = cycles();
    while (240000 > cycles() - from) { }
    if (off) enable = enable & ~(1u << 13);
    while (3 * 240000 > cycles() - from) { }
    enable = enable | 1 << 13;
    while (0 == (Reg(0x6001F074) & 4) && 10 * 240000 > cycles() - from) { }
    uint32_t took = (cycles() - from) / 240;
    Reg(0x6001F07C) = 4; Reg(0x6001F04C) = kept[1]; Reg(0x6001F050) = kept[2]; Reg(0x6001F054) = kept[3]; Reg(0x6001F070) = kept[4];
    Reg(0x6001F048) = kept[0] | 1u << 22; Reg(0x6001F060) = 1; Reg(0x6001F064) = 0;
    esp_cpu_unstall(0);
    portEXIT_CRITICAL(&lock);
    Serial.printf("watchdog, clock %s for 2 ms: the stage of 3000 us ended after %u us\n", off ? "off" : "on", (unsigned)took);
    Serial.flush(); delay(20);
}

void setup()
{
    Serial.begin(115200);
    delay(6000);
    Serial.println("S3ClockMore");
    watchdog(false); watchdog(true);
    for (int n = 0; sizeof blocks / sizeof *blocks > n; ++n) gate(n);
    Serial.println("end");
}

void loop() { delay(1000); }
