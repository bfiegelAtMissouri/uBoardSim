// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// The CPU frequencies of an ESP32-S3: the cycles counted in delay() and delayMicroseconds(), a counted loop's time, and the
// clocks' registers, at each. It prints its results every 3 seconds.
#include <esp_timer.h>
#include <soc/system_reg.h>

static volatile uint32_t sink;

static uint32_t LoopMicroseconds() {
  int64_t start = esp_timer_get_time();
  for (uint32_t i = 0; 20000 > i; ++i) sink = i;
  return esp_timer_get_time() - start;
}

void setup() {
  Serial.begin(115200);
}

void loop() {
  delay(2000);
  Serial.println("CpuSpeeds");
  for (uint32_t mhz : {240, 160, 80, 40, 20, 10}) {
    setCpuFrequencyMhz(mhz);
    uint32_t cycles = ESP.getCycleCount();
    int64_t start = esp_timer_get_time();
    delay(50);
    cycles = ESP.getCycleCount() - cycles;
    uint32_t waited = esp_timer_get_time() - start;
    uint32_t shortCycles = ESP.getCycleCount();
    delayMicroseconds(1000);
    shortCycles = ESP.getCycleCount() - shortCycles;
    uint32_t loops = LoopMicroseconds();
    uint32_t clock = REG_READ(SYSTEM_SYSCLK_CONF_REG), period = REG_READ(SYSTEM_CPU_PER_CONF_REG), apb = getApbFrequency();
    setCpuFrequencyMhz(240);
    Serial.printf("%lu MHz: %.1f cycles/us in delay, %lu cycles in 1 ms, loop %lu us, APB %lu, SYSCLK_CONF %lx, CPU_PER_CONF %lx\n",
      (unsigned long)mhz, (double)cycles / waited, (unsigned long)shortCycles, (unsigned long)loops, (unsigned long)apb,
      (unsigned long)clock, (unsigned long)period);
    delay(20);
  }
  Serial.println("end");
}
