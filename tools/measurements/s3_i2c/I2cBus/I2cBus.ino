// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// What an ESP32-S3's I2C0 does as a master when a line is not as it left it: SCL held low by a device for a while or for good,
// SDA held low, and no pull-ups; the raw interrupts of each and their times, and what Arduino's Wire returns. SCL is GPIO5 and
// SDA is GPIO6, with the pads' own pull-ups, so nothing is wired: a line is held by giving its pad to GPIO_OUT.

#include <Wire.h>
#include "esp_rom_gpio.h"
#include "soc/i2c_reg.h"
#include "soc/gpio_sig_map.h"
#include "soc/gpio_reg.h"

#define DR_REG_I2C_BASE DR_REG_I2C_EXT_BASE
#define REG(name) I2C_##name##_REG

static const int sclPin = 5, sdaPin = 6;
static const uint32_t start = 6 << 11, writes = 1 << 11, reads = 3 << 11, stops = 2 << 11, ends = 4 << 11, check = 1 << 8;

static void hold(int pin, bool low)
{
    if (low) esp_rom_gpio_connect_out_signal(pin, SIG_GPIO_OUT_IDX, false, false);
    else esp_rom_gpio_connect_out_signal(pin, sclPin == pin ? I2CEXT0_SCL_OUT_IDX : I2CEXT0_SDA_OUT_IDX, false, false);
}

struct Event { uint32_t at; uint32_t what; };
static Event events[120];
static int count;

// Runs the commands in COMD0 and on, noting the lines' edges and the raw interrupts; from heldFrom to heldTo (us) the pin is low.
static void run(const char *name, const uint32_t *commands, int length, const uint8_t *bytes, int size, int limitUs, int pin = -1, int heldFrom = 0, int heldTo = 0)
{
    REG_SET_BIT(REG(CTR), I2C_FSM_RST);
    REG_SET_BIT(REG(FIFO_CONF), I2C_TX_FIFO_RST | I2C_RX_FIFO_RST);
    REG_CLR_BIT(REG(FIFO_CONF), I2C_TX_FIFO_RST | I2C_RX_FIFO_RST);
    REG_WRITE(REG(INT_ENA), 0);
    for (int n = 0; length > n; ++n) REG_WRITE(REG(COMD0) + 4 * n, commands[n]);
    for (int n = 0; size > n; ++n) REG_WRITE(REG(DATA), bytes[n]);
    if (0 <= pin && 0 == heldFrom) hold(pin, true);
    delayMicroseconds(100);
    REG_WRITE(REG(INT_CLR), 0x3FFFF);
    REG_SET_BIT(REG(CTR), I2C_CONF_UPGATE);
    count = 0;
    uint32_t mask = 1 << sclPin | 1 << sdaPin, last = REG_READ(GPIO_IN_REG) & mask, raised = REG_READ(REG(INT_RAW));
    uint32_t limit = limitUs * 240, from = heldFrom * 240, to = heldTo * 240;
    bool holding = 0 <= pin && 0 == heldFrom, done = 0 > pin;
    Serial.printf("%s: lines %d%d, SR %08x, INT_RAW %05x\n", name, (int)(last >> sclPin) & 1, (int)(last >> sdaPin) & 1, (unsigned)REG_READ(REG(SR)), (unsigned)raised);
    Serial.flush();
    portDISABLE_INTERRUPTS();
    REG_SET_BIT(REG(CTR), I2C_TRANS_START);
    uint32_t began = esp_cpu_get_cycle_count(), at;
    while ((at = esp_cpu_get_cycle_count() - began) < limit)
    {
        uint32_t now = REG_READ(GPIO_IN_REG) & mask, raw = REG_READ(REG(INT_RAW));
        if (now != last && 120 > count) events[count++] = { at, now };
        if (raw & ~raised && 120 > count) events[count++] = { at, 0x80000000 | (raw & ~raised) };
        last = now;
        raised |= raw;
        if (done) continue;
        if (!holding && at >= from) { hold(pin, true); holding = true; }
        if (holding && at >= to) { hold(pin, false); done = true; }
    }
    portENABLE_INTERRUPTS();
    for (int n = 0; count > n; ++n)
    {
        if (events[n].what >> 31) Serial.printf(" %.1f:[%05x]", events[n].at / 240.0, (unsigned)(events[n].what & 0x3FFFF));
        else Serial.printf(" %.1f:%d%d", events[n].at / 240.0, (int)(events[n].what >> sclPin) & 1, (int)(events[n].what >> sdaPin) & 1);
        if (15 == n % 16) Serial.println();
    }
    Serial.printf("\n  after: INT_RAW %05x, SR %08x, CTR %08x, COMD %08x %08x %08x %08x\n", (unsigned)REG_READ(REG(INT_RAW)), (unsigned)REG_READ(REG(SR)), (unsigned)REG_READ(REG(CTR)),
        (unsigned)REG_READ(REG(COMD0)), (unsigned)REG_READ(REG(COMD1)), (unsigned)REG_READ(REG(COMD2)), (unsigned)REG_READ(REG(COMD3)));
    if (0 <= pin) hold(pin, false);
}

static void wire(const char *name)
{
    Wire.beginTransmission(0x29);
    Wire.write(0x55);
    uint32_t began = micros();
    int error = Wire.endTransmission();
    uint32_t wrote = micros() - began;
    began = micros();
    int got = Wire.requestFrom(0x29, 2);
    Serial.printf("  Wire, %s (outputs %d%d): endTransmission %d after %u us, requestFrom %d after %u us\n", name, (int)(REG_READ(GPIO_OUT_REG) >> sclPin) & 1, (int)(REG_READ(GPIO_OUT_REG) >> sdaPin) & 1, error, (unsigned)wrote, got, (unsigned)(micros() - began));
}

void setup()
{
    Serial.begin(115200);
    delay(7000);
    Serial.println("I2cBus");
    esp_log_level_set("*", ESP_LOG_NONE);
    for (int clock : { 100000, 400000 })
    {
        Wire.begin(sdaPin, sclPin, clock);
        gpio_set_level((gpio_num_t)sclPin, 0);
        gpio_set_level((gpio_num_t)sdaPin, 0);
        Serial.printf("%d Hz: ", clock);
        Wire.beginTransmission(0x29);
        Serial.printf("endTransmission %d\n  registers", Wire.endTransmission());
        for (int offset = 0; 0x84 > offset; offset += 4) if (0x1C != offset) Serial.printf(" %02x=%x", offset, (unsigned)REG_READ(DR_REG_I2C_BASE + offset));
        Serial.println();
        const uint32_t probe[] = { start, writes | check | 1, stops }, unchecked[] = { start, writes | 2, stops }, read[] = { start, writes | 1, reads | 1 << 10 | 1, stops }, ending[] = { start, writes | 1, ends };
        const uint8_t bytes[] = { 0x52, 0xA5 };
        int bit = 1000000 / clock, whole = 24 * bit + 60;
        run("address, no answer", probe, 3, bytes, 1, whole);
        run("two bytes unchecked", unchecked, 3, bytes, 2, whole);
        run("a read", read, 4, bytes, 1, whole);
        run("END", ending, 3, bytes, 1, whole);
        run("STOP after END", &probe[2], 1, bytes, 0, whole);
        run("SCL low for 30 us of a high time", unchecked, 3, bytes, 2, whole + 40, sclPin, 5 * bit + 6, 5 * bit + 36);
        run("SCL low 25 us from a low time", unchecked, 3, bytes, 2, whole + 40, sclPin, 5 * bit + 1, 5 * bit + 26);
        run("SDA low from bit 3 to 6", unchecked, 3, bytes, 2, whole, sdaPin, 3 * bit, 6 * bit);
        run("SDA low at the start", unchecked, 3, bytes, 2, whole, sdaPin, 0, 60);
        run("SCL low at the start", unchecked, 3, bytes, 2, whole + 100, sclPin, 0, 60);
        run("SCL low for good", unchecked, 3, bytes, 2, 60000, sclPin, 0, 1000000);
        run("SCL low from bit 5", unchecked, 3, bytes, 2, 60000, sclPin, 5 * bit, 1000000);
        run("SDA low for good", unchecked, 3, bytes, 2, 60000, sdaPin, 0, 1000000);
        Wire.end();
        Wire.begin(sdaPin, sclPin, clock);
        wire("no device");
        hold(sclPin, true);
        wire("SCL low");
        wire("SCL low again");
        hold(sclPin, false);
        wire("SCL released");
        hold(sdaPin, true);
        wire("SDA low");
        hold(sdaPin, false);
        wire("SDA released");
        gpio_set_pull_mode((gpio_num_t)sclPin, GPIO_PULLDOWN_ONLY);
        gpio_set_pull_mode((gpio_num_t)sdaPin, GPIO_PULLDOWN_ONLY);
        wire("both pulled down");
        gpio_set_pull_mode((gpio_num_t)sclPin, GPIO_PULLUP_ONLY);
        gpio_set_pull_mode((gpio_num_t)sdaPin, GPIO_PULLUP_ONLY);
        wire("pulled up");
        Wire.end();
    }
    Serial.println("end");
}

void loop() { delay(1000); }
