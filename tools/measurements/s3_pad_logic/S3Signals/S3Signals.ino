// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// What the ESP32-S3's pads carry when no peripheral is in use: each of the GPIO matrix's 512 output signals on GPIO5, enabled by
// GPIO_ENABLE and by the peripheral, and each IO MUX function of the pins of a Feather's headers. 0 and 1 are driven levels, z is a
// pad that follows its pull, and ~ one that changes. Registers: ESP32-S3 Technical Reference Manual, chapter 6.

#include "driver/gpio.h"

static volatile uint32_t& Gpio(uint32_t offset) { return *(volatile uint32_t*)(0x60004000 + offset); }
static volatile uint32_t& Mux(int pin) { return *(volatile uint32_t*)(0x60009004 + 4 * pin); }

static int samples(int pin)
{
    delayMicroseconds(3);
    int high = 0;
    for (int k = 0; 16 > k; ++k) { high += (32 > pin ? Gpio(0x3C) >> pin : Gpio(0x40) >> (pin - 32)) & 1; delayMicroseconds(k & 3); }
    return high;
}

static char state(int pin)
{
    uint32_t mux = Mux(pin) & ~(3u << 7);
    Mux(pin) = mux | 1 << 8; int up = samples(pin);
    Mux(pin) = mux | 1 << 7; int down = samples(pin);
    if (16 == up && 0 == down) return 'z';
    if (0 == up && 0 == down) return '0';
    return 16 == up && 16 == down ? '1' : '~';
}

void setup()
{
    Serial.begin(115200);
    delay(6000);
    Serial.println("S3Signals");
    gpio_reset_pin(GPIO_NUM_5);
    gpio_set_direction(GPIO_NUM_5, GPIO_MODE_INPUT_OUTPUT);
    for (int select : { 1, 0 })
    {
        Serial.printf("OEN_SEL %d\n", select);
        for (int first = 0; 512 > first; first += 64)
        {
            char text[65] = {};
            for (int k = 0; 64 > k; ++k)
            {
                Gpio(0x554 + 4 * 5) = (first + k) | select << 10;
                if (select) Gpio(0x24) = 1 << 5; else Gpio(0x28) = 1 << 5;
                text[k] = state(5);
            }
            Serial.printf("%3d %s\n", first, text);
        }
    }
    gpio_reset_pin(GPIO_NUM_5);
    for (int pin : { 1, 2, 5, 6, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 35, 36, 37 })
    {
        gpio_reset_pin((gpio_num_t)pin);
        gpio_set_direction((gpio_num_t)pin, GPIO_MODE_INPUT);
        uint32_t mux = Mux(pin);
        char text[9] = {};
        for (int function = 0; 8 > function; ++function)
        {
            Mux(pin) = (mux & ~(7u << 12)) | function << 12;
            text[function] = state(pin);
        }
        Mux(pin) = mux;
        Serial.printf("GPIO%d %s\n", pin, text);
        gpio_reset_pin((gpio_num_t)pin);
    }
    Serial.println("end");
}
void loop() { delay(1000); }
