// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// An ESP32-C6's pads as an Arduino sketch finds them (IO_MUX_GPIO0 to IO_MUX_GPIO30), and what INPUT, INPUT_PULLUP, INPUT_PULLDOWN,
// and OUTPUT make of the pads that a XIAO ESP32C6's header has. Nothing is wired.

#include "soc/io_mux_reg.h"
#include "soc/gpio_reg.h"

static uint32_t atStart[31];

static uint32_t pad(int pin) { return REG_READ(DR_REG_IO_MUX_BASE + 4 + 4 * pin); }

void setup(void)
{
    for (int pin = 0; 31 > pin; ++pin) atStart[pin] = pad(pin);
    uint32_t enabled = REG_READ(GPIO_ENABLE_REG);
    Serial.begin(115200);
    delay(2500);
    Serial.println("C6Pads");
    Serial.printf("GPIO_ENABLE %08x\n", (unsigned)enabled);
    for (int pin = 0; 31 > pin; ++pin) Serial.printf("start GPIO%d %04x\n", pin, (unsigned)atStart[pin]);
    for (int pin : { 0, 1, 2, 16, 17, 18, 19, 20, 21, 22, 23 })
    {
        Serial.printf("GPIO%d", pin);
        for (int mode : { INPUT, INPUT_PULLUP, INPUT_PULLDOWN, OUTPUT })
        {
            pinMode(pin, mode);
            delay(1);
            if (OUTPUT == mode) digitalWrite(pin, HIGH);
            Serial.printf(" %04x reads %d", (unsigned)pad(pin), INPUT == mode ? -1 : digitalRead(pin));
        }
        pinMode(pin, INPUT);
        Serial.println();
    }
    Serial.println("end");
}

void loop(void) { delay(1000); }
