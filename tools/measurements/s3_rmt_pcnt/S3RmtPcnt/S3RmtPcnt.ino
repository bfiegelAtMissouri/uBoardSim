// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// The pulse counter's glitch filter, and the RMT's group clock, clock dividers of 0, receive filter, and carrier on an ESP32-S3. The
// RMT's transmit channel 0 drives a pin that nothing is wired to, and the counter and receive channel 0 listen to it.
#include "driver/gpio.h"
#include "esp_private/periph_ctrl.h"
#include "esp_rom_gpio.h"
#include "soc/gpio_reg.h"
#include "soc/gpio_sig_map.h"
#include "soc/pcnt_reg.h"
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

static void counter(uint32_t conf)
{
    // Channel 0 counts rising edges and channel 1, on the same line, falling ones downward would cancel: only rising edges count.
    REG_WRITE(PCNT_U0_CONF0_REG, conf | 1u << 18);
    REG_WRITE(PCNT_CTRL_REG, 0x55);
    REG_WRITE(PCNT_CTRL_REG, 0x54);
}

static int counted(void) { return (int16_t)(REG_READ(PCNT_U0_CNT_REG) & 0xFFFF); }

static void counterFilter(void)
{
    Serial.println("Counter filter: of 8 pulses, those counted by length in APB cycles");
    group(apbClock, 1);
    for (int threshold : { 0, 1, 2, 10, 100, 1023 })
        for (int low : { 0, 1 })
        {
            Serial.printf("  FILTER_THRES %d, %s pulses:", threshold, low ? "low" : "high");
            for (int length = max(1, threshold - 2); length <= threshold + 3; ++length)
            {
                if (low) pulses(8, 3000, length);
                else pulses(8, length, 3000);
                counter(1u << 10 | threshold);
                start(1);
                finish();
                delayMicroseconds(50);
                Serial.printf(" %d:%d", length, counted());
            }
            Serial.println();
        }
}

static void clocks(void)
{
    Serial.println("Transmit clock: CPU cycles of a high of 2000 ticks");
    struct { const char *name; uint32_t source, divider, a, b; } groups[] = {
        { "APB / 1", apbClock, 1, 0, 0 }, { "APB / 2", apbClock, 2, 0, 0 }, { "APB / 5", apbClock, 5, 0, 0 }, { "APB / (2 + 1/2)", apbClock, 2, 2, 1 },
        { "XTAL / 1", crystal, 1, 0, 0 }, { "XTAL / 4", crystal, 4, 0, 0 }, { "RC_FAST / 1", fastClock, 1, 0, 0 },
    };
    transmitRam[0] = 1000 | (0x8000u | 2000) << 16; // a low first, so that the CPU sees the rise
    transmitRam[1] = 0;
    for (auto &g : groups)
        for (int divider : { 1, 3 })
        {
            group(g.source, g.divider, g.a, g.b);
            start(divider);
            uint32_t cycles = highCycles();
            Serial.printf("  %s, DIV_CNT %d: %u\n", g.name, divider, (unsigned)cycles);
            finish();
        }
    group(apbClock, 1);
    transmitRam[0] = 100 | (0x8000u | 200) << 16;
    start(0);
    uint32_t cycles = highCycles();
    Serial.printf("  APB / 1, DIV_CNT 0, 200 ticks: %u\n", (unsigned)cycles);
    finish();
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
        if (0 == (word & 0x7FFF) || 0 == (word >> 16 & 0x7FFF)) break;
    }
    Serial.println();
}

static void receiver(void)
{
    Serial.println("Receiver: levels and ticks of pulses of 1000 and 3000 APB cycles");
    group(apbClock, 1);
    for (int divider : { 1, 2, 80, 0 })
    {
        transmitRam[0] = pulse(1000, 3000);
        transmitRam[1] = pulse(30000, 3000);
        transmitRam[2] = 0;
        listen(divider, divider ? 32000 / divider : 200, 0);
        start(1);
        finish();
        Serial.printf("  DIV_CNT %d:", divider);
        heard(4);
    }
    Serial.println("Receive filter: a pulse of 500, one of some length, and one of 700, 1000 apart");
    for (int groupDivider : { 1, 2 })
        for (int divider : { 1, 4 })
            for (int threshold : { 1, 10, 100, 255 })
                for (int length : { threshold / 2, threshold - 1, threshold, threshold + 1, threshold + 2, 2 * threshold - 1, 2 * threshold + 2 })
                {
                    if (1 > length || (1 < threshold && threshold / 2 == length && 1 < divider)) continue;
                    group(apbClock, groupDivider);
                    transmitRam[0] = pulse(500, 1000);
                    transmitRam[1] = pulse(length, 1000);
                    transmitRam[2] = pulse(700, 1000);
                    transmitRam[3] = 0;
                    listen(divider, 8000 / divider, 1u << 4 | threshold << 5);
                    start(1);
                    finish();
                    Serial.printf("  group %d, DIV_CNT %d, FILTER_THRES %d, %d:", groupDivider, divider, threshold, length);
                    heard(4);
                }
}

static void carrier(void)
{
    Serial.println("Carrier of 40 + 60 ticks: rising edges in the frame and in 100 us after it");
    group(apbClock, 1);
    REG_WRITE(RMT_CH0CARRIER_DUTY_REG, 40u << 16 | 60);
    for (int divider : { 1, 2 })
        for (int always : { 0, 1 })
            for (int idle : { 0, 1 })
                for (int onHigh : { 0, 1 })
                {
                    pulses(1, 8000, 4000);
                    counter(0);
                    start(divider, 1u << 21 | (always ? 0u : 1u << 20) | (unsigned)idle << 5 | (unsigned)onHigh << 22);
                    finish();
                    int in = counted();
                    delayMicroseconds(100);
                    int after = counted();
                    Serial.printf("  DIV_CNT %d, CARRIER_EFF_EN %d, IDLE_OUT_LV %d, CARRIER_OUT_LV %d: %d, %s\n", divider, !always, idle, onHigh, in, 20 < after - in ? "goes on" : "stops");
                }
}

void setup()
{
    Serial.begin(115200);
    delay(6000);
    Serial.println("S3RmtPcnt");
    periph_module_enable(PERIPH_RMT_MODULE);
    periph_module_enable(PERIPH_PCNT_MODULE);
    gpio_reset_pin((gpio_num_t)linePin);
    gpio_set_direction((gpio_num_t)linePin, GPIO_MODE_INPUT_OUTPUT);
    esp_rom_gpio_connect_out_signal(linePin, RMT_SIG_OUT0_IDX, false, false);
    esp_rom_gpio_connect_in_signal(linePin, PCNT_SIG_CH0_IN0_IDX, false);
    esp_rom_gpio_connect_in_signal(linePin, RMT_SIG_IN0_IDX, false);
    counterFilter();
    clocks();
    receiver();
    carrier();
    Serial.println("end");
}

void loop() { delay(1000); }
