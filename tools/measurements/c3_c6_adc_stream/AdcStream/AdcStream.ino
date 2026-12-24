// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// The SAR ADC's digital controller on an ESP32-C3 or ESP32-C6: the words of continuous conversions, their rate, the
// filters' arithmetic, what raises the threshold monitors' interrupts, and the curves that ESP-IDF makes of the factory's calibration. Nothing is wired: GPIO3 and GPIO4 (channels 3
// and 4 of unit 1) take their levels from their own pull resistors, which read 4095 and 0. Every register written is in the
// chip's technical reference manual.
#include "esp_adc/adc_cali.h"
#include "esp_adc/adc_cali_scheme.h"
#include "esp_adc/adc_continuous.h"
#include "esp_task_wdt.h"
#include "driver/gpio.h"
#include "soc/apb_saradc_reg.h"

#define ADC_REGISTER(offset) (*(volatile uint32_t *)(DR_REG_APB_SARADC_BASE + (offset)))
#define CONTROL2 ADC_REGISTER(0x04)
#define FILTER_FACTORS ADC_REGISTER(0x08)
#define FILTER_CHANNELS ADC_REGISTER(0x28)
#define UNIT1_DATA ADC_REGISTER(0x2C)
#define THRESHOLD0 ADC_REGISTER(0x34)
#define THRESHOLD1 ADC_REGISTER(0x38)
#define THRESHOLD_ENABLES ADC_REGISTER(0x3C)
#define INTERRUPT_RAW ADC_REGISTER(0x44)
#define INTERRUPT_CLEAR ADC_REGISTER(0x4C)
#define DMA_CONFIGURATION ADC_REGISTER(0x50)
#define CLOCK_CONFIGURATION ADC_REGISTER(0x54)

static const uint32_t NoChannel = 13u << 22 | 13u << 18, FilterReset = 1u << 31;
static const int FrameSamples = 64, MostSamples = 1536;
static adc_continuous_handle_t adc;
static uint32_t samples[MostSamples];
static volatile uint32_t frameTimes[8];
static volatile int frames;

static bool IRAM_ATTR frameDone(adc_continuous_handle_t, const adc_continuous_evt_data_t *, void *)
{
    if (8 > frames) frameTimes[frames] = micros();
    ++frames;
    return false;
}

static void level(int pin, bool high)
{
    gpio_set_pull_mode((gpio_num_t)pin, high ? GPIO_PULLUP_ONLY : GPIO_PULLDOWN_ONLY);
}

static void open(uint32_t rate, int channels)
{
    adc_continuous_handle_cfg_t memory = {};
    memory.max_store_buf_size = 4 * MostSamples;
    memory.conv_frame_size = 4 * FrameSamples;
    ESP_ERROR_CHECK(adc_continuous_new_handle(&memory, &adc));
    adc_digi_pattern_config_t pattern[2] = {};
    for (int n = 0; n < channels; ++n)
    {
        pattern[n].atten = ADC_ATTEN_DB_12;
        pattern[n].channel = 3 + n;
        pattern[n].unit = ADC_UNIT_1;
        pattern[n].bit_width = 12;
    }
    adc_continuous_config_t setting = {};
    setting.pattern_num = channels;
    setting.adc_pattern = pattern;
    setting.sample_freq_hz = rate;
    setting.conv_mode = ADC_CONV_SINGLE_UNIT_1;
    setting.format = ADC_DIGI_OUTPUT_FORMAT_TYPE2;
    ESP_ERROR_CHECK(adc_continuous_config(adc, &setting));
    adc_continuous_evt_cbs_t events = {};
    events.on_conv_done = frameDone;
    ESP_ERROR_CHECK(adc_continuous_register_event_callbacks(adc, &events, nullptr));
    frames = 0;
    level(3, false);
    level(4, true);
    delay(2);
}

static void shut()
{
    adc_continuous_stop(adc);
    adc_continuous_deinit(adc);
    FILTER_FACTORS = 0;
    FILTER_CHANNELS = NoChannel;
    THRESHOLD_ENABLES = 0;
    THRESHOLD0 = 0x1FFFu << 5 | 13;
    THRESHOLD1 = 0x1FFFu << 5 | 13;
    INTERRUPT_CLEAR = 0x3Fu << 26;
}

/// The samples stored since the start, whole frames only.
static int drain()
{
    int count = 0;
    uint32_t bytes = 0;
    while (MostSamples > count && ESP_OK == adc_continuous_read(adc, (uint8_t *)&samples[count], 4 * FrameSamples, &bytes, 0))
        count += bytes / 4;
    return count;
}

static void printRuns(int from, int count, int most)
{
    int last = -1, run = 0;
    for (int n = from; n < count && 0 < most; ++n)
    {
        int value = samples[n] & 0xFFF;
        if (value == last) { ++run; continue; }
        if (1 < run) Serial.printf("x%d", run);
        Serial.printf(" %d", value);
        last = value;
        run = 1;
        --most;
    }
    if (1 < run) Serial.printf("x%d", run);
    Serial.println();
}

static void words()
{
    open(20000, 2);
    adc_continuous_start(adc);
    Serial.printf("registers: %08x %08x %08x %08x %08x %08x %08x\n", (unsigned)ADC_REGISTER(0), (unsigned)CONTROL2, (unsigned)ADC_REGISTER(0x18),
        (unsigned)ADC_REGISTER(0x1C), (unsigned)DMA_CONFIGURATION, (unsigned)CLOCK_CONFIGURATION, (unsigned)ADC_REGISTER(0x0C));
    delay(10);
    uint32_t raw = INTERRUPT_RAW, data = UNIT1_DATA;
    int count = drain();
    Serial.printf("words: %d or more, raw %08x, data %08x:", 0 < count ? 1 : 0, (unsigned)raw, (unsigned)data);
    for (int n = 0; n < 8 && n < count; ++n) Serial.printf(" %08x", (unsigned)samples[n]);
    Serial.println();
    shut();
}

static void rate(uint32_t frequency)
{
    open(frequency, 1);
    uint32_t from = micros();
    adc_continuous_start(adc);
    uint32_t started = micros();
    delay(8 * FrameSamples * 1000 / frequency + 3);
    Serial.printf("rate %u: ctrl2 %08x, start took %u us, first frame at %u, then", (unsigned)frequency, (unsigned)CONTROL2, (unsigned)(started - from),
        (unsigned)(frameTimes[0] - started));
    for (int n = 1; n < 8 && n < frames; ++n) Serial.printf(" %u", (unsigned)(frameTimes[n] - frameTimes[n - 1]));
    Serial.println();
    shut();
}

/// A filter's values while its pin steps up and then down.
static void filter(int factor, uint32_t channels, const char *name)
{
    open(40000, 1);
    adc_continuous_start(adc);
    FILTER_CHANNELS = channels;
    FILTER_FACTORS = (uint32_t)factor << 29 | (uint32_t)factor << 26;
    delay(3);
    level(3, true);
    delay(15);
    level(3, false);
    delay(17);
    int count = drain();
    Serial.printf("filter %d %s:", factor, name);
    printRuns(0, count, factor < 4 ? 120 : 400);
    shut();
}

/// What the filter holds after FILTER_RESET, and after it starts on a pin that is high already.
static void filterStart()
{
    open(40000, 1);
    level(3, true);
    delay(1);
    adc_continuous_start(adc);
    FILTER_CHANNELS = 3u << 22 | 13u << 18;
    FILTER_FACTORS = 4u << 29;
    delay(10);
    Serial.print("filter on a high pin:");
    printRuns(0, drain(), 60);
    FILTER_CHANNELS = FilterReset | 3u << 22 | 13u << 18;
    delay(5);
    Serial.print("reset held:");
    printRuns(0, drain(), 60);
    FILTER_CHANNELS = 3u << 22 | 13u << 18;
    delay(10);
    Serial.print("reset over:");
    printRuns(0, drain(), 60);
    shut();
}

static uint32_t threshold(int channel, uint32_t high, uint32_t low)
{
    return low << 18 | high << 5 | channel;
}

/// The interrupts that a level raises against limits, whether they come back after a clear, and with the monitor off.
static void monitors()
{
    static const struct { bool pin; uint32_t high, low; } cases[] =
        { { true, 4095, 0 }, { true, 4094, 0 }, { true, 8191, 4095 }, { true, 8191, 4096 }, { false, 0, 0 }, { false, 1, 0 }, { false, 8191, 1 } };
    for (auto &c : cases)
    {
        open(40000, 1);
        level(3, c.pin);
        delay(1);
        adc_continuous_start(adc);
        delay(1);
        INTERRUPT_CLEAR = 0x3Fu << 26;
        THRESHOLD0 = threshold(3, c.high, c.low);
        THRESHOLD1 = threshold(4, 0, 4095);
        delay(1);
        uint32_t off = INTERRUPT_RAW;
        THRESHOLD_ENABLES = 3u << 30;
        delay(1);
        uint32_t on = INTERRUPT_RAW;
        INTERRUPT_CLEAR = 0x3Fu << 26;
        uint32_t cleared = INTERRUPT_RAW;
        delay(1);
        Serial.printf("monitor pin %d high %u low %u: off %02x on %02x cleared %02x again %02x\n", c.pin, (unsigned)c.high, (unsigned)c.low,
            (unsigned)(off >> 26), (unsigned)(on >> 26), (unsigned)(cleared >> 26), (unsigned)(INTERRUPT_RAW >> 26));
        shut();
    }
}

/// Whether a monitor sees the filtered values or the ADC's own.
static void monitorOfFilter(int factor)
{
    open(40000, 1);
    adc_continuous_start(adc);
    FILTER_CHANNELS = 3u << 22 | 13u << 18;
    FILTER_FACTORS = (uint32_t)factor << 29;
    THRESHOLD0 = threshold(3, 3000, 0);
    THRESHOLD_ENABLES = 1u << 31;
    delay(3);
    INTERRUPT_CLEAR = 0x3Fu << 26;
    uint32_t from = micros();
    level(3, true);
    while (0 == (INTERRUPT_RAW & 1u << 29) && 20000 > micros() - from) { }
    Serial.printf("monitor behind filter %d: %u us, data %08x\n", factor, (unsigned)(micros() - from), (unsigned)UNIT1_DATA);
    shut();
}

/// Conversions without DMA, the limit on their number, and SAR1_INV.
static void limits()
{
    open(20000, 1);
    adc_continuous_start(adc);
    DMA_CONFIGURATION &= ~(1u << 31);
    delay(1);
    INTERRUPT_CLEAR = 0x3Fu << 26;
    delay(1);
    Serial.printf("without DMA: raw %02x\n", (unsigned)(INTERRUPT_RAW >> 26));
    shut();
    open(20000, 1);
    adc_continuous_start(adc); // which sets CTRL2
    CONTROL2 = CONTROL2 & ~(0xFFu << 1) | 200u << 1 | 1;
    delay(30);
    Serial.printf("limit of 200: ctrl2 %08x, frames %d\n", (unsigned)CONTROL2, frames);
    shut();
    open(20000, 2);
    adc_continuous_start(adc);
    CONTROL2 |= 1u << 9;
    delay(10);
    int count = drain();
    Serial.printf("unit 1 inverted: ctrl2 %08x, data %08x:", (unsigned)CONTROL2, (unsigned)UNIT1_DATA);
    for (int n = 0; n < 20 && n < count; ++n) Serial.printf(" %08x", (unsigned)samples[n]);
    Serial.println();
    CONTROL2 &= ~(1u << 9);
    shut();
}

/// The calibrated millivolts at some codes.
static void curves()
{
    for (int attenuation = 0; attenuation < 4; ++attenuation)
    {
        adc_cali_curve_fitting_config_t setting = {};
        setting.unit_id = ADC_UNIT_1;
        setting.atten = (adc_atten_t)attenuation;
        setting.bitwidth = ADC_BITWIDTH_12;
        adc_cali_handle_t curve;
        Serial.printf("attenuation %d:", attenuation);
        if (ESP_OK == adc_cali_create_scheme_curve_fitting(&setting, &curve))
        {
            for (int code : { 0, 500, 1000, 1500, 2000, 2500, 3000, 3500, 4095 })
            {
                int millivolts = -1;
                adc_cali_raw_to_voltage(curve, code, &millivolts);
                Serial.printf(" %d", millivolts);
            }
            adc_cali_delete_scheme_curve_fitting(curve);
        }
        Serial.println();
    }
}

void setup()
{
    Serial.begin(115200);
    esp_task_wdt_config_t watchdog = { .timeout_ms = 8000, .idle_core_mask = 0, .trigger_panic = true };
    esp_task_wdt_reconfigure(&watchdog);
    esp_task_wdt_add(nullptr);
}

void loop()
{
    delay(1000);
    Serial.println("AdcStream");
    words();
    for (uint32_t frequency : { 1000, 20000, 50000, 83333 }) { rate(frequency); esp_task_wdt_reset(); }
    for (int factor = 1; factor < 7; ++factor) { filter(factor, 3u << 22 | 13u << 18, "0"); esp_task_wdt_reset(); }
    filter(2, 13u << 22 | 3u << 18, "1");
    filter(2, 3u << 22 | 3u << 18, "0 and 1");
    filter(2, 4u << 22 | 13u << 18, "of channel 4");
    filterStart();
    monitors();
    monitorOfFilter(0);
    monitorOfFilter(3);
    monitorOfFilter(6);
    limits();
    curves();
    Serial.println("end");
    Serial.flush();
    esp_task_wdt_reset();
}
