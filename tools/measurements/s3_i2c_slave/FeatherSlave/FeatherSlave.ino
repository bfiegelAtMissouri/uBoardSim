// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// A Feather ESP32-S3 TFT as Arduino's Wire slave at 0x29: it answers a read with the sum and count of the bytes last written, 0x5A,
// and 0xC3. s prints the I2C's registers, r restarts it. See pair.py.

#include <Wire.h>
#include "soc/i2c_reg.h"
#define DR_REG_I2C_BASE DR_REG_I2C_EXT_BASE

static volatile int received = 0, sum = 0;
static void onReceive(int count) { received = count; int total = 0; while (Wire.available()) total += Wire.read(); sum = total; }
static void onRequest() { const uint8_t reply[] = { (uint8_t)sum, (uint8_t)received, 0x5A, 0xC3 }; Wire.write(reply, sizeof reply); }
static volatile int receives = 0, requests = 0;
static void countReceive(int count) { ++receives; onReceive(count); }
static void countRequest() { ++requests; onRequest(); }

static void report(const char* when)
{
    Serial.printf("%s: SDA %d SCL %d SR %08x FIFO_ST %08x INT_RAW %08x INT_ENA %08x STRETCH %08x CTR %08x receives %d requests %d\n", when, digitalRead(SDA), digitalRead(SCL), (unsigned)REG_READ(I2C_SR_REG),
        (unsigned)REG_READ(I2C_FIFO_ST_REG), (unsigned)REG_READ(I2C_INT_RAW_REG), (unsigned)REG_READ(I2C_INT_ENA_REG), (unsigned)REG_READ(I2C_SCL_STRETCH_CONF_REG), (unsigned)REG_READ(I2C_CTR_REG), receives, requests);
}

void setup()
{
    Serial.begin(115200);
    Wire.onReceive(countReceive);
    Wire.onRequest(countRequest);
    Wire.begin((uint8_t)0x29);
}

// s reports, r restarts the I2C.
void loop()
{
    int c = Serial.read();
    if ('s' == c) report("state");
    if ('r' == c)
    {
        report("before");
        Wire.end();
        pinMode(SDA, INPUT);
        pinMode(SCL, INPUT);
        delay(5);
        Serial.printf("released: SDA %d SCL %d\n", digitalRead(SDA), digitalRead(SCL));
        receives = requests = 0;
        Wire.begin((uint8_t)0x29);
        report("after");
    }
}
