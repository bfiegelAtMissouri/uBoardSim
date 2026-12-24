// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// The RMT's fractional group clock, and what its receiver makes of short levels, on an ESP32-S3. The RMT's transmit channel 0
// drives a pin that nothing is wired to, and receive channel 0 listens to it.
#include "driver/gpio.h"
#include "esp_private/periph_ctrl.h"
#include "esp_rom_gpio.h"
#include "soc/gpio_reg.h"
#include "soc/gpio_sig_map.h"
#include "soc/rmt_reg.h"

static const int linePin = 9;
static const uint32_t apbClock = 1u << 24, fastClock = 2u << 24, crystal = 3u << 24;
static volatile uint32_t *const transmitRam = (volatile uint32_t *)(DR_REG_RMT_BASE + 0x800);
static volatile uint32_t *const receiveRam = (volatile uint32_t *)(DR_REG_RMT_BASE + 0x800 + 4 * 48 * 4);

static void group(uint32_t source, uint32_t divider, uint32_t a = 0, uint32_t b = 0)
{
    REG_WRITE(RMT_SYS_CONF_REG, 1u << 26 | source | b << 18 | a << 12 | (divider - 1) << 4 | 1);
}

static uint32_t pulse(uint32_t high, uint32_t low) { return 1u << 15 | high | low << 16; }

// Starts the symbols in the transmit channel's memory.
static void start(uint32_t divider, uint32_t more = 0)
{
    uint32_t conf = 1u << 16 | divider << 8 | 1u << 6 | more;
    REG_WRITE(RMT_INT_CLR_REG, 0xFFFFFFFF);
    REG_WRITE(RMT_CH0CONF0_REG, conf | 1u << 1 | 1u << 2 | 1u << 23);
    REG_WRITE(RMT_CH0CONF0_REG, conf | 1u << 24);
    REG_WRITE(RMT_CH0CONF0_REG, conf | 1);
}

static bool finish(void)
{
    uint32_t from = millis();
    while (0 == (REG_READ(RMT_INT_RAW_REG) & 1))
        if (100 < millis() - from) return false;
    return true;
}

static void pulses(int count, uint32_t high, uint32_t low)
{
    for (int n = 0; n < count; ++n) transmitRam[n] = pulse(high, low);
    transmitRam[count] = 0;
}

static bool level(void) { return 0 != (REG_READ(GPIO_IN_REG) & 1u << linePin); }

// The CPU cycles for which the next high lasts.
static uint32_t IRAM_ATTR highCycles(void)
{
    uint32_t from = esp_cpu_get_cycle_count();
    while (!level())
        if (24000000 < esp_cpu_get_cycle_count() - from) return 0;
    uint32_t rose = esp_cpu_get_cycle_count();
    while (level())
        if (24000000 < esp_cpu_get_cycle_count() - rose) return 0;
    return esp_cpu_get_cycle_count() - rose;
}

static void fractions(void)
{
    Serial.println("Group clock APB / (2 + A/B): CPU cycles of a high of 5040 ticks");
    group(apbClock, 2); // APB_FIFO_MASK, which the memory's direct writes need
    transmitRam[0] = 1000 | (0x8000u | 5040) << 16; // a low first, so that the CPU sees the rise
    transmitRam[1] = 0;
    struct { int a, b; } fractions[] = { { 0, 0 }, { 0, 5 }, { 1, 0 }, { 1, 1 }, { 1, 2 }, { 1, 3 }, { 2, 3 }, { 3, 4 }, { 3, 10 }, { 1, 63 }, { 62, 63 }, { 2, 1 }, { 5, 3 }, { 10, 3 } };
    for (auto &f : fractions)
    {
        group(apbClock, 2, f.a, f.b);
        start(1);
        uint32_t cycles = highCycles();
        Serial.printf("  A %d, B %d: %u\n", f.a, f.b, (unsigned)cycles);
        finish();
    }
}

static void listen(uint32_t divider, uint32_t idle, uint32_t filter)
{
    for (int n = 0; n < 48; ++n) receiveRam[n] = 0;
    REG_WRITE(RMT_CH4CONF0_REG, 1u << 24 | idle << 8 | divider);
    uint32_t conf = 1u << 3 | filter;
    REG_WRITE(RMT_CH4CONF1_REG, conf | 1u << 1 | 1u << 2 | 1u << 14);
    REG_WRITE(RMT_CH4CONF1_REG, conf | 1u << 15);
    REG_WRITE(RMT_CH4CONF1_REG, conf | 1u << 15 | 1);
}

static void heard(int words)
{
    uint32_t from = millis();
    while (0 == (REG_READ(RMT_INT_RAW_REG) & 1u << 16) && 50 > millis() - from) { }
    Serial.print((REG_READ(RMT_INT_RAW_REG) & 1u << 16) ? "" : " no end;");
    REG_WRITE(RMT_CH4CONF1_REG, 1u << 15);
    for (int n = 0; n < words; ++n)
    {
        uint32_t word = receiveRam[n];
        Serial.printf(" %u:%u %u:%u", (unsigned)(word >> 15 & 1), (unsigned)(word & 0x7FFF), (unsigned)(word >> 31), (unsigned)(word >> 16 & 0x7FFF));
        if (0 == word) break;
    }
    Serial.println();
}

static void shortLevels(void)
{
    Serial.println("Receiver without its filter: a pulse of 40, a high and a low of some length, and a pulse of 60");
    group(apbClock, 1);
    for (int divider : { 1, 2, 4 })
        for (int length : { 1, 2, 3, 4, 5, 6, 7, 8, 9 })
        {
            transmitRam[0] = pulse(40, 80);
            transmitRam[1] = pulse(length, length);
            transmitRam[2] = pulse(60, 100);
            transmitRam[3] = 0;
            listen(divider, 4000 / divider, 0);
            start(1);
            finish();
            Serial.printf("  DIV_CNT %d, %d:", divider, length);
            heard(4);
        }
}

void setup()
{
    Serial.begin(115200);
    delay(6000);
    Serial.println("S3RmtMore");
    periph_module_enable(PERIPH_RMT_MODULE);
    gpio_reset_pin((gpio_num_t)linePin);
    gpio_set_direction((gpio_num_t)linePin, GPIO_MODE_INPUT_OUTPUT);
    esp_rom_gpio_connect_out_signal(linePin, RMT_SIG_OUT0_IDX, false, false);
    esp_rom_gpio_connect_in_signal(linePin, RMT_SIG_IN0_IDX, false);
    fractions();
    shortLevels();
    Serial.println("end");
}

void loop() { delay(1000); }
