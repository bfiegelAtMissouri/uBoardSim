// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// How long an ESP32-C3's or ESP32-C6's one-shot ADC conversions and temperature readings take: Arduino's functions in microseconds, and a
// conversion of the controller alone (ONETIME_SAMPLE's START to ADC1_DONE) in CPU cycles at 160 MHz, by the controller clock's divider, the
// SAR clock's divider, the waits of FSM_WAIT, and the clock's source; and the ROM's read of an analog register over the analog I2C bus.
// The pin is not connected: only times count.
// Registers: ESP32-C3 Technical Reference Manual, chapter 34; ESP32-C6 Technical Reference Manual, chapters 8 and 39.

#include <functional>
#include "esp_rom_regi2c.h"
#include "esp_private/regi2c_ctrl.h"

static volatile uint32_t& Reg(uint32_t address) { return *(volatile uint32_t*)address; }
static portMUX_TYPE lock = portMUX_INITIALIZER_UNLOCKED;
static inline uint32_t cycles() { return ESP.getCycleCount(); }
static volatile uint32_t sink;

#if CONFIG_IDF_TARGET_ESP32C6
// The divider's whole part in bits 12 to 19, the source in bits 20 and 21 (0 the crystal, 1 80 MHz), EN in bit 22.
static const uint32_t Adc = 0x6000E000, ClockConf = 0x60096084;
static uint32_t clocked(uint32_t divider, bool crystal) { return (crystal ? 0u : 1u) << 20 | 1u << 22 | divider << 12; }
#else
// The divider's whole part in bits 0 to 7, EN in bit 20, the source in bits 21 and 22 (1 160 MHz / 2, 2 APB).
static const uint32_t Adc = 0x60040000, ClockConf = Adc + 0x54;
static uint32_t clocked(uint32_t divider, bool other) { return (other ? 1u : 2u) << 21 | 1u << 20 | divider; }
#endif
static const uint32_t Ctrl = Adc, FsmWait = Adc + 0x0C, OneTime = Adc + 0x20, Raw = Adc + 0x44, Clear = Adc + 0x4C;
static const uint32_t Start = 1u << 29, Done1 = 1u << 31;

static void say(const char* name, uint32_t least, uint32_t most, uint32_t mean)
{
    delay(10); // the USB interrupts that the measurement held back
    Serial.printf("%s: %u to %u, %u on average\n", name, (unsigned)least, (unsigned)most, (unsigned)mean);
    Serial.flush(); delay(5);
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

static void IRAM_ATTR converted(uint32_t& least, uint32_t& most, uint32_t& total)
{
    volatile uint32_t &go = Reg(OneTime), &state = Reg(Raw);
    uint32_t idle = go & ~(Start | 3u << 30) | 1u << 31;
    for (int k = 0; 16 > k; ++k)
    {
        portENTER_CRITICAL(&lock);
        go = idle; Reg(Clear) = Done1;
        delayMicroseconds(20);
        uint32_t from = cycles();
        go = idle | Start;
        while (!(state & Done1) && 1600000 > cycles() - from) { }
        uint32_t took = cycles() - from;
        portEXIT_CRITICAL(&lock);
        least = min(least, took); most = max(most, took); total += took;
    }
    go = idle; Reg(Clear) = Done1;
}

static void conversion(const char* name, uint32_t n)
{
    uint32_t least = UINT32_MAX, most = 0, total = 0;
    converted(least, most, total);
    char line[64];
    snprintf(line, sizeof line, "%s %u, cycles", name, (unsigned)n);
    say(line, least, most, total / 16);
}

void setup()
{
    Serial.begin(115200);
    delay(5000);
    Serial.println("AnalogTimes");
    uint32_t from = micros(); sink = analogRead(2); from = micros() - from;
    Serial.printf("the first analogRead(2) took %u us\n", (unsigned)from);
    timed("analogRead(2)", [] { sink = analogRead(2); }, 50);
    timed("analogReadMilliVolts(2)", [] { sink = analogReadMilliVolts(2); }, 50);
    uint32_t control = Reg(Ctrl), waits = Reg(FsmWait), clock = Reg(ClockConf);
    Serial.printf("CTRL %x, FSM_WAIT %x, ONETIME_SAMPLE %x, CLKM_CONF %x\n", (unsigned)control, (unsigned)waits, (unsigned)Reg(OneTime), (unsigned)clock);
    // The power of the ADC stays on for the register's own conversions: XPD_SAR_FORCE = 3.
    Reg(Ctrl) = control = control | 3u << 27;
    conversion("as analogRead leaves the controller", 0);
    for (uint32_t divider : { 1, 3, 7, 15, 31, 63 }) { Reg(ClockConf) = clocked(divider, false); conversion("clock divider", divider); }
    for (uint32_t divider : { 3, 15 }) { Reg(ClockConf) = clocked(divider, true); conversion("other source, clock divider", divider); }
    Reg(ClockConf) = clocked(15, false);
    for (uint32_t divider : { 2, 4, 8 }) { Reg(Ctrl) = control & ~(0xFFu << 7) | divider << 7; conversion("SAR clock divider", divider); }
    Reg(Ctrl) = control;
    for (uint32_t wait : { 1, 40 })
    {
        Reg(FsmWait) = waits & ~0xFFu | wait; conversion("XPD_WAIT", wait);
        Reg(FsmWait) = waits & ~0xFF00u | wait << 8; conversion("RSTB_WAIT", wait);
        Reg(FsmWait) = waits & ~0xFF0000u | wait << 16; conversion("STANDBY_WAIT", wait);
    }
    Reg(FsmWait) = waits; Reg(ClockConf) = clock; Reg(Ctrl) = control & ~(3u << 27);
    conversion("without XPD_SAR_FORCE", 0);
    from = micros(); sink = temperatureRead(); from = micros() - from;
    Serial.printf("the first temperatureRead() took %u us\n", (unsigned)from);
    timed("temperatureRead()", [] { sink = temperatureRead(); }, 20);
    ANALOG_CLOCK_ENABLE();
    for (int n = 0; 6 > n; ++n)
    {
        portENTER_CRITICAL(&lock);
        from = cycles();
        uint8_t value = esp_rom_regi2c_read(0x69, 0, n);
        uint32_t took = cycles() - from;
        portEXIT_CRITICAL(&lock);
        Serial.printf("analog register %d: %02x after %u cycles\n", n, value, (unsigned)took);
    }
    ANALOG_CLOCK_DISABLE();
    Serial.println("end");
}

void loop() { delay(1000); }
