// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Accesses that an ESP32-S3's cache controller refuses, one after each reset: a store to a string constant in flash, a
// load from an address the MMU has no page for, and a call of a function in flash while the caches are off. Each one ends
// in ESP-IDF's panic, which resets the chip.

#include <esp_private/cache_utils.h>
#include <esp_system.h>

RTC_NOINIT_ATTR static uint32_t mark, step;
static const uint32_t started = 0x5CAC4E01;

static const char text[] = "a constant in flash";

__attribute__((noinline)) void inFlash() { Serial0.println("not reached"); }

IRAM_ATTR __attribute__((noinline)) void callWithCachesOff(void (*volatile function)()) {
  spi_flash_disable_interrupts_caches_and_other_cpu();
  function();
}

void setup() {
  Serial0.begin(115200);
  if (ESP_RST_POWERON == esp_reset_reason() || started != mark) {
    mark = started;
    step = 0;
  }
  uint32_t now = step++;
  Serial0.printf("step %u, reset reason %d\n", (unsigned)now, (int)esp_reset_reason());
  Serial0.flush();
  if (0 == now) {
    *(volatile char *)text = 'A';
  } else if (1 == now) {
    Serial0.printf("read %02X\n", *(volatile uint8_t *)0x3DF00010);
  } else if (2 == now) {
    callWithCachesOff(inFlash);
  } else {
    Serial0.println("done");
    return;
  }
  delay(10);
  Serial0.println("went on");
}

void loop() { delay(1000); }
