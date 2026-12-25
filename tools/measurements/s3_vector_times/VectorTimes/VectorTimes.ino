// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// The cycles an ESP32-S3's vector instructions take from internal memory, alone and where one waits for another's result
// (Rows.h, written by gen.py), and what an access to internal memory waits for the other core and for the DMA.
#include <esp_async_memcpy.h>
#include <esp_heap_caps.h>
#include <esp_task_wdt.h>

typedef uint32_t (*Measurement)(uint32_t *memory);
struct Row { const char *name; Measurement run; int repeats; };
static uint32_t DRAM_ATTR __attribute__((aligned(16))) memory[64];

#define MEASURE(NAME, SETUP, BODY, REPEATS) \
  static uint32_t IRAM_ATTR __attribute__((noinline)) NAME(uint32_t *p) { \
    uint32_t start, end, x = 5, y = 3; \
    asm volatile("wfr f0,%4\n wfr f1,%4\n ee.zero.q q0\n wsr.sar %4\n movi a8,0\n movi a9,0\n" SETUP "memw\n isync\n j 9f\n .align 4\n9: rsr %0,ccount\n .rept " #REPEATS "\n" BODY "\n .endr\n rsr %1,ccount" \
      : "=&a"(start), "=&a"(end), "+a"(p), "+a"(x), "+a"(y) : : "a8", "a9", "f0", "f1", "f2", "f3", "f4", "f5", "memory"); \
    return end - start; }

#include "Rows.h"

MEASURE(Loads, "", "l32i.n a8,%2,0", 64)
MEASURE(Stores, "", "s32i.n %4,%2,0", 64)
MEASURE(Vectors, "", "ee.vld.128.ip q0,%2,0", 64)
MEASURE(Nops, "", "nop.n", 64)

static portMUX_TYPE lock = portMUX_INITIALIZER_UNLOCKED;

// What the other core does until it is told to stop: nothing but instructions, loads, stores, or vector loads, all at one address.
enum Work { Resting, Reading, Writing, ReadingVectors, Works };
static const char *const workNames[] = {"nops", "loads", "stores", "vector loads"};
static volatile int work = Resting, begun = -1;
static uint32_t *volatile workAddress;

#define KEEP_ON(BODY) asm volatile(".rept 64\n" BODY "\n .endr" : "+a"(p) : : "a8", "memory")

static void IRAM_ATTR Other(void *) {
  while (true) {
    int now = work;
    uint32_t *p = workAddress;
    if (0 > now) { begun = -1; vTaskDelay(1); continue; }
    begun = now;
    portENTER_CRITICAL(&lock);
    for (int n = 1; now == work && p == workAddress; ++n) {
      if (0 == n % 2000) { portEXIT_CRITICAL(&lock); portENTER_CRITICAL(&lock); } // the interrupt watchdog
      switch (now) {
        case Resting: KEEP_ON("nop.n"); break;
        case Reading: KEEP_ON("l32i.n a8,%0,0"); break;
        case Writing: KEEP_ON("s32i.n a8,%0,0"); break;
        case ReadingVectors: KEEP_ON("ee.vld.128.ip q0,%0,0"); break;
      }
    }
    portEXIT_CRITICAL(&lock);
  }
}

static portMUX_TYPE own = portMUX_INITIALIZER_UNLOCKED;

static void Print(const char *title, Measurement run, uint32_t *at) {
  constexpr int Runs = 32;
  uint32_t least = UINT32_MAX, most = 0, sum = 0;
  for (int i = 0; Runs > i; ++i) {
    portENTER_CRITICAL(&own);
    uint32_t cycles = run(at);
    portEXIT_CRITICAL(&own);
    least = min(least, cycles);
    most = max(most, cycles);
    sum += cycles;
  }
  Serial.printf(" %s %lu (%lu to %lu)", title, (unsigned long)(sum / Runs), (unsigned long)least, (unsigned long)most);
}

static void Shared(uint32_t *area, size_t size) {
  static const struct { const char *name; Measurement run; } measured[] = {{"nops", Nops}, {"loads", Loads}, {"stores", Stores}, {"vector loads", Vectors}};
  static const uint32_t apart[] = {0, 4, 16, 32, 256, 4096, 0x4000, 0x8000, 0x1'0000, 0x1'8000, 0x2'0000};
  Serial.printf("64 at once, core 0's memory at %p, its code at %p, core 1's at %p\n", area, (void *)Loads, (void *)Other);
  for (int kind = Resting; Works > kind; ++kind)
    for (uint32_t distance : apart) {
      if (size <= distance || (Resting == kind && 0 != distance)) continue;
      workAddress = area + distance / 4;
      work = kind;
      while (begun != kind) {}
      delay(2);
      Serial.printf("core 1's %s %lx away:", workNames[kind], (unsigned long)distance);
      for (auto &row : measured) Print(row.name, row.run, area);
      Serial.println();
    }
  work = -1;
  while (0 <= begun) delay(1);
}

static volatile bool copied;
static bool IRAM_ATTR Copied(async_memcpy_handle_t, async_memcpy_event_t *, void *) { copied = true; return false; }

// Core 0's accesses while the DMA copies, in the memory it copies from and out of it.
static void WhileCopying(uint32_t *area, size_t size) {
  async_memcpy_config_t config = ASYNC_MEMCPY_DEFAULT_CONFIG();
  async_memcpy_handle_t copier;
  if (ESP_OK != esp_async_memcpy_install(&config, &copier)) { Serial.println("no DMA"); return; }
  constexpr size_t Bytes = 16384;
  static const struct { const char *name; Measurement run; } measured[] = {{"nops", Nops}, {"loads", Loads}, {"stores", Stores}};
  for (uint32_t distance : {0u, 0x8000u, 0x1'0000u, 0x1'8000u}) {
    if (size < distance + 4) continue;
    Serial.printf("copy from 0 to 4000, core 0 at %lx:", (unsigned long)distance);
    for (auto &row : measured) {
      uint32_t least = UINT32_MAX, most = 0, sum = 0;
      copied = false;
      esp_async_memcpy(copier, area + Bytes / 4, area, Bytes, Copied, nullptr);
      constexpr int Runs = 32;
      int during = 0;
      for (int i = 0; Runs > i; ++i) {
        uint32_t cycles = row.run(area + distance / 4);
        if (copied) break;
        ++during;
        least = min(least, cycles);
        most = max(most, cycles);
        sum += cycles;
      }
      while (!copied) delay(1);
      Serial.printf(" %s %lu (%lu to %lu)", row.name, (unsigned long)(0 < during ? sum / during : 0), (unsigned long)least, (unsigned long)most);
    }
    Serial.println();
  }
  esp_async_memcpy_uninstall(copier);
}

void setup() {
  Serial.begin(115200);
  work = -1;
  esp_task_wdt_config_t watchdog = {.timeout_ms = 20000, .idle_core_mask = 0, .trigger_panic = true};
  esp_task_wdt_reconfigure(&watchdog);
}

// On core 0, with nothing else to do there: Arduino's loop is on core 1.
static void Measure(void *) {
  esp_task_wdt_add(NULL);
  size_t size = min((size_t)0x2'1000, heap_caps_get_largest_free_block(MALLOC_CAP_INTERNAL | MALLOC_CAP_DMA) - 4096);
  uint32_t *area = (uint32_t *)heap_caps_aligned_alloc(64, size, MALLOC_CAP_INTERNAL | MALLOC_CAP_DMA);
  while (true) {
    delay(2000);
    esp_task_wdt_reset();
    Serial.println("VectorTimes");
    uint32_t empty = 0;
    for (const Row &row : rows) {
      uint32_t least = UINT32_MAX;
      for (int i = 0; 5 > i; ++i) {
        portENTER_CRITICAL(&own);
        uint32_t cycles = row.run(memory);
        portEXIT_CRITICAL(&own);
        least = min(least, cycles);
      }
      if (rows == &row) empty = least;
      Serial.printf("%s: %lu for %d\n", row.name, (unsigned long)(&row == rows ? least : least - empty), row.repeats);
      delay(2);
    }
    if (nullptr != area) {
      Shared(area, size);
      WhileCopying(area, size);
    }
    Serial.println("end");
  }
}

void loop() {
  xTaskCreatePinnedToCore(Measure, "measure", 8192, NULL, 5, NULL, 0);
  xTaskCreatePinnedToCore(Other, "other", 4096, NULL, 5, NULL, 1);
  vTaskDelete(NULL);
}
