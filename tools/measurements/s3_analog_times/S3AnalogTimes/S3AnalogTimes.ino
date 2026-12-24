// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// How long an ESP32-S3's one-shot ADC conversions, touch readings, and temperature readings take: Arduino's functions in microseconds, and
// a conversion of the RTC controller alone (SENS_SAR_MEAS1_CTRL2, 2 for ADC2) in CPU cycles at 240 MHz.
// Registers: ESP32-S3 Technical Reference Manual, chapter 39.

#include <functional>

static volatile uint32_t& Reg(uint32_t address) { return *(volatile uint32_t*)address; }
static portMUX_TYPE lock = portMUX_INITIALIZER_UNLOCKED;
static inline uint32_t cycles() { return ESP.getCycleCount(); }
static volatile uint32_t sink;

static void say(const char* name, uint32_t least, uint32_t most, uint32_t mean)
{
    Serial.printf("%s: %u to %u, %u on average\n", name, (unsigned)least, (unsigned)most, (unsigned)mean);
    Serial.flush(); delay(10);
}

static void timed(const char* name, const std::function<void()>& work, int times)
{
    uint32_t least = UINT32_MAX, most = 0, total = 0;
    work();
    for (int k = 0; times > k; ++k)
    {
        uint32_t from = micros(); work(); uint32_t took = micros() - from;
        least = min(least, took); most = max(most, took); total += took;
    }
    say(name, least, most, total / times);
}

// A conversion by the registers that analogRead leaves: MEASn_START_SAR cleared and set, and MEASn_DONE_SAR waited for.
static void conversion(const char* name, uint32_t control)
{
    uint32_t least = UINT32_MAX, most = 0, total = 0;
    for (int k = 0; 16 > k; ++k)
    {
        portENTER_CRITICAL(&lock);
        Reg(control) = Reg(control) & ~(1u << 17);
        uint32_t from = cycles();
        Reg(control) = Reg(control) | 1u << 17;
        while (!(Reg(control) >> 16 & 1) && 2400000 > cycles() - from) { }
        uint32_t took = cycles() - from;
        portEXIT_CRITICAL(&lock);
        least = min(least, took); most = max(most, took); total += took;
    }
    say(name, least, most, total / 16);
}

void setup()
{
    Serial.begin(115200);
    delay(6000);
    Serial.println("S3AnalogTimes");
    Serial.printf("the first analogRead(A5) took %u us\n", [] { uint32_t from = micros(); sink = analogRead(A5); return (unsigned)(micros() - from); }());
    Serial.flush();
    timed("analogRead(A5)", [] { sink = analogRead(A5); }, 50);
    timed("analogReadMilliVolts(A5)", [] { sink = analogReadMilliVolts(A5); }, 50);
    timed("analogRead(A0), ADC2", [] { sink = analogRead(A0); }, 50);
    uint32_t clock1 = Reg(0x60008800), wait1 = Reg(0x6000880C), clock2 = Reg(0x60008824);
    Serial.printf("SAR_READER1_CTRL %x, SAR_MEAS1_CTRL2 %x, SAR_READER2_CTRL %x\n", (unsigned)clock1, (unsigned)wait1, (unsigned)clock2);
    sink = analogRead(A5);
    // The power of the ADC stays on for the register's own conversions: SENS_SAR_POWER_XPD_SAR's FORCE_XPD_SAR = 3.
    uint32_t power = Reg(0x6000883C);
    Serial.printf("SAR_POWER_XPD_SAR %x\n", (unsigned)power);
    for (uint32_t divider : { 1, 2, 3, 4, 8 })
    {
        char name[48];
        Reg(0x60008800) = clock1 & ~0xFFu | divider; Reg(0x60008824) = clock2 & ~0xFFu | divider;
        snprintf(name, sizeof name, "ADC1 alone, clock divider %u, cycles", (unsigned)divider); conversion(name, 0x6000880C);
        snprintf(name, sizeof name, "ADC2 alone, clock divider %u, cycles", (unsigned)divider); conversion(name, 0x60008830);
    }
    Reg(0x60008800) = clock1; Reg(0x60008824) = clock2;
    Serial.printf("the first touchRead(T5) took %u us\n", [] { uint32_t from = micros(); sink = touchRead(T5); return (unsigned)(micros() - from); }());
    Serial.flush();
    timed("touchRead(T5)", [] { sink = touchRead(T5); }, 20);
    timed("temperatureRead()", [] { sink = temperatureRead(); }, 20);
    timed("digitalRead(5) 100 times", [] { for (int k = 0; 100 > k; ++k) sink = digitalRead(5); }, 20);
    timed("digitalWrite(5) 100 times", [] { for (int k = 0; 100 > k; ++k) digitalWrite(5, k & 1); }, 20);
    timed("analogWrite(5)", [] { analogWrite(5, sink & 255); }, 20);
    timed("tone(5)", [] { tone(5, 440); }, 5);
    Serial.println("end");
}

void loop() { delay(1000); }
