// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// More of what an ESP32-S3's I2C0 does as a master: a line that never falls, the bus clear (SCL_SP_CONF), a lost arbitration,
// a transmit FIFO that runs out, a receive FIFO that fills, restarts after END, and LSB-first bytes. Wired as I2cBus: SCL is
// GPIO5 and SDA GPIO6, with nothing on them.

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

static void clearBus(const char *name, int pulses)
{
    uint32_t mask = 1 << sclPin | 1 << sdaPin, last = REG_READ(GPIO_IN_REG) & mask;
    count = 0;
    REG_WRITE(REG(INT_CLR), 0x3FFFF);
    uint32_t finished = 0;
    portDISABLE_INTERRUPTS();
    REG_WRITE(REG(SCL_SP_CONF), pulses << I2C_SCL_RST_SLV_NUM_S | I2C_SCL_RST_SLV_EN);
    REG_SET_BIT(REG(CTR), I2C_CONF_UPGATE);
    uint32_t began = esp_cpu_get_cycle_count(), at;
    while ((at = esp_cpu_get_cycle_count() - began) < 400 * 240)
    {
        uint32_t now = REG_READ(GPIO_IN_REG) & mask;
        if (now != last && 120 > count) events[count++] = { at, now };
        last = now;
        if (!finished && !(REG_READ(REG(SCL_SP_CONF)) & I2C_SCL_RST_SLV_EN)) finished = at;
    }
    portENABLE_INTERRUPTS();
    Serial.printf("%s:", name);
    for (int n = 0; count > n; ++n) Serial.printf(" %.1f:%d%d", events[n].at / 240.0, (int)(events[n].what >> sclPin) & 1, (int)(events[n].what >> sdaPin) & 1);
    Serial.printf("\n  done at %.1f, SCL_SP_CONF %x, INT_RAW %05x, SR %08x\n", finished / 240.0, (unsigned)REG_READ(REG(SCL_SP_CONF)), (unsigned)REG_READ(REG(INT_RAW)), (unsigned)REG_READ(REG(SR)));
    REG_WRITE(REG(SCL_SP_CONF), 0);
    REG_SET_BIT(REG(CTR), I2C_CONF_UPGATE);
}

static void quick(const char *name, const uint32_t *commands, int length, const uint8_t *bytes, int size, int waitUs)
{
    REG_SET_BIT(REG(CTR), I2C_FSM_RST);
    REG_SET_BIT(REG(FIFO_CONF), I2C_TX_FIFO_RST | I2C_RX_FIFO_RST);
    REG_CLR_BIT(REG(FIFO_CONF), I2C_TX_FIFO_RST | I2C_RX_FIFO_RST);
    for (int n = 0; length > n; ++n) REG_WRITE(REG(COMD0) + 4 * n, commands[n]);
    REG_WRITE(REG(INT_CLR), 0x3FFFF);
    for (int n = 0; size > n; ++n) REG_WRITE(REG(DATA), bytes[n]);
    REG_SET_BIT(REG(CTR), I2C_CONF_UPGATE);
    REG_SET_BIT(REG(CTR), I2C_TRANS_START);
    delayMicroseconds(waitUs);
    Serial.printf("%s: INT_RAW %05x, SR %08x, FIFO_ST %x, lines %x, COMD %08x %08x %08x %08x\n  received", name, (unsigned)REG_READ(REG(INT_RAW)), (unsigned)REG_READ(REG(SR)), (unsigned)REG_READ(REG(FIFO_ST)),
        (unsigned)(REG_READ(GPIO_IN_REG) >> sclPin) & 3, (unsigned)REG_READ(REG(COMD0)), (unsigned)REG_READ(REG(COMD1)), (unsigned)REG_READ(REG(COMD2)), (unsigned)REG_READ(REG(COMD3)));
    for (int n = 0; 34 > n && (REG_READ(REG(SR)) >> 8 & 0x3F); ++n) Serial.printf(" %02x", (unsigned)REG_READ(REG(DATA)) & 0xFF);
    Serial.printf(", SR %08x, INT_RAW %05x\n", (unsigned)REG_READ(REG(SR)), (unsigned)REG_READ(REG(INT_RAW)));
}

void setup()
{
    Serial.begin(115200);
    delay(7000);
    Serial.println("I2cMore");
    esp_log_level_set("*", ESP_LOG_NONE);
    Wire.begin(sdaPin, sclPin, 100000);
    Wire.beginTransmission(0x29);
    Wire.endTransmission();
    const uint32_t unchecked[] = { start, writes | 2, stops }, ending[] = { start, writes | 1, ends }, four[] = { start, writes | 4, stops }, full[] = { start, writes | 1, reads | 40, stops };
    const uint8_t bytes[] = { 0x52, 0xA5, 0x3C, 0x0F };
    // GPIO_OUT is 1 here: a pad given to it stays high.
    gpio_set_level((gpio_num_t)sclPin, 1);
    gpio_set_level((gpio_num_t)sdaPin, 1);
    run("SCL high for good", unchecked, 3, bytes, 2, 5000, sclPin, 0, 1000000);
    run("SDA high for good", unchecked, 3, bytes, 2, 100, sdaPin, 0, 1000000);
    run("SDA high from bit 1", unchecked, 3, bytes, 2, 300, sdaPin, 12, 1000000);
    REG_SET_BIT(REG(CTR), I2C_FSM_RST);
    delay(1);
    clearBus("clear of 9", 9);
    clearBus("clear of 3", 3);
    hold(sclPin, true);
    clearBus("clear with SCL high", 9);
    hold(sclPin, false);
    delay(1);
    clearBus("clear after it", 9);
    gpio_set_level((gpio_num_t)sclPin, 0);
    gpio_set_level((gpio_num_t)sdaPin, 0);
    hold(sclPin, true);
    clearBus("clear with SCL low", 9);
    hold(sclPin, false);
    delay(1);
    clearBus("clear after SCL low", 9);
    hold(sdaPin, true);
    clearBus("clear with SDA low", 9);
    hold(sdaPin, false);
    delay(1);
    run("after the clears", unchecked, 3, bytes, 2, 300);
    REG_SET_BIT(REG(CTR), I2C_ARBITRATION_EN);
    run("arbitration, SDA low from bit 3", unchecked, 3, bytes, 2, 300, sdaPin, 36, 60);
    run("arbitration, nothing on the bus", unchecked, 3, bytes, 2, 300);
    REG_CLR_BIT(REG(CTR), I2C_ARBITRATION_EN);
    quick("two bytes of four", four, 3, bytes, 2, 800);
    for (int n = 0; 2 > n; ++n) REG_WRITE(REG(DATA), 0x77);
    delayMicroseconds(400);
    Serial.printf("  two more: INT_RAW %05x, SR %08x\n", (unsigned)REG_READ(REG(INT_RAW)), (unsigned)REG_READ(REG(SR)));
    quick("a read of 40", full, 4, bytes, 1, 5000);
    REG_SET_BIT(REG(CTR), I2C_TX_LSB_FIRST | I2C_RX_LSB_FIRST);
    run("LSB first", unchecked, 3, bytes, 2, 300);
    REG_CLR_BIT(REG(CTR), I2C_TX_LSB_FIRST | I2C_RX_LSB_FIRST);
    // A transaction in two parts, as a driver sends one longer than the FIFO or a repeated START.
    quick("first part, END", ending, 3, bytes, 1, 200);
    REG_WRITE(REG(COMD0), start);
    REG_WRITE(REG(COMD1), writes | 1);
    REG_WRITE(REG(COMD2), stops);
    REG_WRITE(REG(INT_CLR), 0x3FFFF);
    REG_WRITE(REG(DATA), 0x53);
    uint32_t mask = 1 << sclPin | 1 << sdaPin, last = REG_READ(GPIO_IN_REG) & mask;
    count = 0;
    portDISABLE_INTERRUPTS();
    REG_SET_BIT(REG(CTR), I2C_CONF_UPGATE);
    REG_SET_BIT(REG(CTR), I2C_TRANS_START);
    uint32_t began = esp_cpu_get_cycle_count(), at;
    while ((at = esp_cpu_get_cycle_count() - began) < 200 * 240)
    {
        uint32_t now = REG_READ(GPIO_IN_REG) & mask;
        if (now != last && 120 > count) events[count++] = { at, now };
        last = now;
    }
    portENABLE_INTERRUPTS();
    Serial.print("second part:");
    for (int n = 0; count > n; ++n) Serial.printf(" %.1f:%d%d", events[n].at / 240.0, (int)(events[n].what >> sclPin) & 1, (int)(events[n].what >> sdaPin) & 1);
    Serial.printf("\n  INT_RAW %05x, SR %08x\n", (unsigned)REG_READ(REG(INT_RAW)), (unsigned)REG_READ(REG(SR)));
    Serial.println("end");
}

void loop() { delay(1000); }
