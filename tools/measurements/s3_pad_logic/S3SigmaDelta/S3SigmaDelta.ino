// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// The bits of the ESP32-S3's sigma-delta modulator on GPIO5: channel 0 at 80 MHz / 256, sampled once for each of its clocks from the
// one after its duty was written (duty -128 before), 32 bits a word, the first the highest. Registers: ESP32-S3 Technical Reference
// Manual, chapter 6.

#include "driver/gpio.h"

static volatile uint32_t& Gpio(uint32_t offset) { return *(volatile uint32_t*)(0x60004000 + offset); }

static uint8_t bits[1280];

static void IRAM_ATTR sample(int from, int to)
{
    portDISABLE_INTERRUPTS();
    Gpio(0xF00) = 255 << 8 | (from & 0xFF);
    delayMicroseconds(4000);
    Gpio(0xF00) = 255 << 8 | (to & 0xFF);
    uint32_t start = ESP.getCycleCount();
    for (int k = 0; 1280 > k; ++k)
    {
        while (768u * k > ESP.getCycleCount() - start) { }
        bits[k] = Gpio(0x3C) >> 5 & 1;
    }
    portENABLE_INTERRUPTS();
    Serial.printf("%d to %d:", from, to);
    for (int k = 0; 1280 > k; k += 32)
    {
        uint32_t word = 0;
        for (int b = 0; 32 > b; ++b) word = word << 1 | bits[k + b];
        Serial.printf(" %08lx", word);
    }
    Serial.println();
}

void setup()
{
    Serial.begin(115200);
    delay(6000);
    Serial.println("S3SigmaDelta");
    gpio_reset_pin(GPIO_NUM_5);
    gpio_set_direction(GPIO_NUM_5, GPIO_MODE_INPUT_OUTPUT);
    Gpio(0xF20) = 1u << 31; Gpio(0xF24) = 1u << 30;
    Gpio(0x554 + 4 * 5) = 93 | 1 << 10;
    for (int duty : { -127, -126, -100, -64, -1, 0, 1, 2, 37, 90, 126, 127 }) sample(-128, duty);
    sample(127, -128); sample(0, -64); sample(0, -128); sample(-100, 100);
    for (int k = 0; 4 > k; ++k)
    {
        Gpio(0xF20) = (uint32_t)(k & 1) << 31; Gpio(0xF24) = (uint32_t)(k >> 1) << 30;
        Gpio(0xF00) = 0;
        delay(1);
        int high = 0, edges = 0, last = Gpio(0x3C) >> 5 & 1;
        for (int n = 0; 2000 > n; ++n) { int now = Gpio(0x3C) >> 5 & 1; edges += now != last; high += now; last = now; }
        Serial.printf("CLK_EN %d FUNCTION_CLK_EN %d: %s\n", k & 1, k >> 1, 100 < edges ? "runs" : 2000 == high || 0 == high ? "still" : "?");
    }
    gpio_reset_pin(GPIO_NUM_5);
    Serial.println("end");
}
void loop() { delay(1000); }
