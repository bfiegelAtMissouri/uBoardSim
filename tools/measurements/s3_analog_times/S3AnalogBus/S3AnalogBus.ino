// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// How long the ESP32-S3's ROM takes to read a register of the SAR ADC over the analog I2C bus, as analogRead does to set its
// calibration, in CPU cycles at 240 MHz.

#include "esp_rom_regi2c.h"

static portMUX_TYPE lock = portMUX_INITIALIZER_UNLOCKED;

void setup()
{
    Serial.begin(115200);
    delay(6000);
    Serial.println("S3AnalogBus");
    static volatile uint32_t sink;
    sink = analogRead(A5);
    for (int n = 0; 6 > n; ++n)
    {
        portENTER_CRITICAL(&lock);
        uint32_t from = ESP.getCycleCount();
        uint8_t value = esp_rom_regi2c_read(0x69, 1, n);
        uint32_t took = ESP.getCycleCount() - from;
        portEXIT_CRITICAL(&lock);
        Serial.printf("register %d: %02x after %u cycles\n", n, value, (unsigned)took);
    }
    Serial.println("end");
}

void loop() { delay(1000); }
