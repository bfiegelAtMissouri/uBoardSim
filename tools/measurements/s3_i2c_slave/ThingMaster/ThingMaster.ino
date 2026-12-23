// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// A SparkFun Thing Plus RP2040 (arduino-pico) as the master of a Feather ESP32-S3 TFT that runs FeatherSlave, over a Qwiic
// cable. A line with an SCL frequency runs 50 rounds of three bytes written and four read back: how many failed and how, the last
// bytes, and the I2C's low and high counts. pair.py drives both boards.

#include <Wire.h>
#include <hardware/i2c.h>
#include <hardware/clocks.h>

static void drive(int pin, bool high)
{
    pinMode(pin, high ? INPUT_PULLUP : OUTPUT);
    if (!high) digitalWrite(pin, LOW);
    delayMicroseconds(10);
}

// Clocks SCL until the slave lets SDA go, then makes a STOP. Returns the pulses it took, or 99.
static int freeBus()
{
    int pulses = 0;
    while (0 == digitalRead(PIN_WIRE1_SDA) && 40 > pulses)
    {
        drive(PIN_WIRE1_SCL, false);
        drive(PIN_WIRE1_SCL, true);
        ++pulses;
    }
    if (0 == digitalRead(PIN_WIRE1_SDA)) return 99;
    drive(PIN_WIRE1_SCL, false);
    drive(PIN_WIRE1_SDA, false);
    drive(PIN_WIRE1_SCL, true);
    drive(PIN_WIRE1_SDA, true);
    return pulses;
}

static void run(uint32_t clock)
{
    int writeErrors[6] = {}, shortReads = 0, wrong = 0;
    uint8_t last[4] = {};
    Wire1.end();
    pinMode(PIN_WIRE1_SDA, INPUT_PULLUP);
    pinMode(PIN_WIRE1_SCL, INPUT_PULLUP);
    delay(2);
    int sda = digitalRead(PIN_WIRE1_SDA), scl = digitalRead(PIN_WIRE1_SCL);
    int pulses = freeBus();
    Wire1.begin();
    Wire1.setTimeout(10);
    Wire1.setClock(clock);
    for (int pass = 0; 50 > pass; ++pass)
    {
        rp2040.wdt_reset();
        Wire1.beginTransmission(0x29);
        for (int n = 0; 3 > n; ++n) Wire1.write((uint8_t)(pass + n));
        int error = Wire1.endTransmission();
        ++writeErrors[5 < error ? 5 : error];
        delayMicroseconds(300);
        int got = Wire1.requestFrom(0x29, 4);
        for (int n = 0; Wire1.available(); ++n) { uint8_t value = Wire1.read(); if (4 > n) last[n] = value; }
        if (4 != got) ++shortReads;
        else if ((uint8_t)(3 * pass + 3) != last[0] || 3 != last[1] || 0x5A != last[2] || 0xC3 != last[3]) ++wrong;
        delayMicroseconds(300);
    }
    Serial.printf("low %u high %u of %u Hz; ", (unsigned)i2c1->hw->fs_scl_lcnt, (unsigned)i2c1->hw->fs_scl_hcnt, (unsigned)clock_get_hz(clk_sys));
    Serial.printf("%u Hz (SDA %d, SCL %d before, %d pulses): writes ok %d, errors 1 to 5: %d %d %d %d %d; short reads %d, wrong reads %d, last %02x %02x %02x %02x\n", (unsigned)clock, sda, scl, pulses, writeErrors[0], writeErrors[1],
        writeErrors[2], writeErrors[3], writeErrors[4], writeErrors[5], shortReads, wrong, last[0], last[1], last[2], last[3]);
}

void setup()
{
    Serial.begin(115200);
    rp2040.wdt_begin(8000);
    Wire1.begin();
    Wire1.setTimeout(10);
}

// A line with a frequency runs it.
void loop()
{
    rp2040.wdt_reset();
    static uint32_t clock = 0;
    while (Serial.available())
    {
        int c = Serial.read();
        if ('0' <= c && '9' >= c) clock = 10 * clock + (c - '0');
        else if ('\n' == c && 0 != clock)
        {
            run(clock);
            clock = 0;
        }
    }
}
