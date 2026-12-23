// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// Two boards on one I2C bus, both with this program: the one with D5 wired to GND is the slave at address 0x29 and the other the
// master, which writes three bytes, reads four back (the sum of what the slave got, how many, and two constants), and prints what
// it got at 100 and 400 kHz, and what an address with no slave answers.

#include <Wire.h>

static volatile int received = 0, sum = 0;

static void onReceive(int count)
{
    received = count;
    sum = 0;
    while (Wire.available()) sum += Wire.read();
}

static void onRequest()
{
    const uint8_t reply[] = { (uint8_t)sum, (uint8_t)received, 0x5A, 0xC3 };
    Wire.write(reply, sizeof reply);
}

void setup()
{
    Serial.begin(115200);
    pinMode(5, INPUT_PULLUP);
    delay(10);
    if (LOW == digitalRead(5))
    {
        Wire.onReceive(onReceive);
        Wire.onRequest(onRequest);
        Wire.begin((uint8_t)0x29);
        return;
    }
    Wire.begin();
    delay(500);
    for (uint32_t clock : { 100000, 400000 })
    {
        Wire.setClock(clock);
        for (int pass = 0; 2 > pass; ++pass)
        {
            Wire.beginTransmission(0x29);
            for (int n = 0; 3 > n; ++n) Wire.write(10 * (pass + 1) + n);
            int wrote = Wire.endTransmission();
            delay(5);
            int got = Wire.requestFrom(0x29, 4);
            Serial.printf("%u Hz: write %d, read %d:", (unsigned)clock, wrote, got);
            while (Wire.available()) Serial.printf(" %02x", Wire.read());
            Serial.println();
            delay(5);
        }
    }
    Wire.beginTransmission(0x2A);
    Serial.printf("another address: %d\n", Wire.endTransmission());
    Serial.println("end");
}

void loop() { delay(100); }
