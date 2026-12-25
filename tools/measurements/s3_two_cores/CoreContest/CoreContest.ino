// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// GAPS.md S3-1: what the two cores of an ESP32-S3 cost each other in internal memory, with nothing wired. Core 1 runs a loop of eight
// instructions of one kind 1000 times while core 0 runs another for longer. The code of each loop is there four times, 32 KB apart (A to
// D), and the data words are at chosen distances. Each line gives the least, the median, and the most cycles of nine runs.

#include <algorithm>
#include "esp_heap_caps.h"

typedef uint32_t (*Loop)(uint32_t turns, uint32_t *words);

#define LOOP(name, eight) \
  ".align 32\n.global " name "\n.type " name ", @function\n" name ":\nentry a1, 32\nrsr.ccount a8\nj 1f\n.align 32\n1:\n" eight \
  "addi a2, a2, -1\nbnez a2, 1b\nrsr.ccount a10\nsub a2, a10, a8\nretw\n"
#define ADDS "addi a9, a9, 1\naddi a9, a9, 1\naddi a9, a9, 1\naddi a9, a9, 1\naddi a9, a9, 1\naddi a9, a9, 1\naddi a9, a9, 1\naddi a9, a9, 1\n"
#define LOADS "l32i a9, a3, 0\nl32i a9, a3, 4\nl32i a9, a3, 8\nl32i a9, a3, 12\nl32i a9, a3, 16\nl32i a9, a3, 20\nl32i a9, a3, 24\nl32i a9, a3, 28\n"
#define STORES "s32i a9, a3, 0\ns32i a9, a3, 4\ns32i a9, a3, 8\ns32i a9, a3, 12\ns32i a9, a3, 16\ns32i a9, a3, 20\ns32i a9, a3, 24\ns32i a9, a3, 28\n"
#define SPARSE "l32i a9, a3, 0\naddi a9, a9, 1\naddi a9, a9, 1\naddi a9, a9, 1\nl32i a9, a3, 4\naddi a9, a9, 1\naddi a9, a9, 1\naddi a9, a9, 1\n"
#define NARROW "addi.n a9, a9, 1\naddi.n a9, a9, 1\naddi.n a9, a9, 1\naddi.n a9, a9, 1\naddi.n a9, a9, 1\naddi.n a9, a9, 1\naddi.n a9, a9, 1\naddi.n a9, a9, 1\n"
#define COPY(letter) LOOP("add" letter, ADDS) LOOP("load" letter, LOADS) LOOP("store" letter, STORES) LOOP("sparse" letter, SPARSE) LOOP("narrow" letter, NARROW)

__asm__(".section .iram1.contest, \"ax\"\n" COPY("A") ".space 32256\n" COPY("B") ".space 32256\n" COPY("C") ".space 32256\n" COPY("D") ".text\n");

extern "C" {
uint32_t addA(uint32_t, uint32_t *), addB(uint32_t, uint32_t *), addC(uint32_t, uint32_t *), addD(uint32_t, uint32_t *);
uint32_t loadA(uint32_t, uint32_t *), loadB(uint32_t, uint32_t *), loadC(uint32_t, uint32_t *);
uint32_t storeA(uint32_t, uint32_t *), storeB(uint32_t, uint32_t *), storeC(uint32_t, uint32_t *);
uint32_t sparseA(uint32_t, uint32_t *), sparseC(uint32_t, uint32_t *);
uint32_t narrowA(uint32_t, uint32_t *), narrowC(uint32_t, uint32_t *);
}

DRAM_ATTR static volatile Loop otherLoop;
DRAM_ATTR static uint32_t *volatile otherWords;
DRAM_ATTR static volatile uint32_t started, finished;

static inline uint32_t mask() { uint32_t ps; __asm__ volatile("rsil %0, 3" : "=a"(ps)); return ps; }
static inline void unmask(uint32_t ps) { __asm__ volatile("wsr.ps %0\nrsync" :: "a"(ps)); }

static void IRAM_ATTR otherTask(void *)
{
  while (true) {
    while (NULL == otherLoop) vTaskDelay(1);
    uint32_t ps = mask();
    started = 1;
    otherLoop(4000, otherWords);
    otherLoop = NULL;
    finished = 1;
    unmask(ps);
  }
}

static uint32_t *words[4];
static const char *const wordNames[4] = {"0", "1", "2", "3"};

static void contest(const char *name, Loop own, int ownWords, const char *otherName, Loop other, int otherAt)
{
  uint32_t results[9];
  for (uint32_t &result : results) {
    started = finished = 0;
    otherWords = words[otherAt];
    if (NULL != other) {
      otherLoop = other;
      while (0 == started) { }
      delayMicroseconds(2);
    }
    uint32_t ps = mask();
    result = own(1000, words[ownWords]);
    unmask(ps);
    if (NULL != other) while (0 == finished) { }
    delay(2);
  }
  std::sort(results, results + 9);
  char line[40];
  snprintf(line, sizeof line, "%s %s, %s %s", name, wordNames[ownWords], otherName, NULL == other ? "" : wordNames[otherAt]);
  Serial.printf("%-30s %6lu %6lu %6lu\n", line, (unsigned long)results[0], (unsigned long)results[4], (unsigned long)results[8]);
}

void setup()
{
  Serial.begin(115200);
  // Words 0 and 1 share a block of 32 KB; 2 and 3 are 32 KB and 64 KB on.
  uint8_t *block = (uint8_t *)heap_caps_aligned_alloc(1024, 70000, MALLOC_CAP_INTERNAL | MALLOC_CAP_8BIT);
  words[0] = (uint32_t *)block;
  words[1] = (uint32_t *)(block + 1024);
  words[2] = (uint32_t *)(block + 32768);
  words[3] = (uint32_t *)(block + 65536);
  xTaskCreatePinnedToCore(otherTask, "other", 4096, NULL, 5, NULL, 0 == xPortGetCoreID() ? 1 : 0);
}

void loop()
{
  delay(1000);
  Serial.println("CoreContest");
  Serial.printf("code %p %p %p %p, words %p %p %p %p\n", addA, addB, addC, addD, words[0], words[1], words[2], words[3]);
  struct Own { const char *name; Loop loop; };
  static const Own owns[] = {{"add A", addA}, {"narrow A", narrowA}, {"load A", loadA}, {"store A", storeA}, {"sparse A", sparseA}};
  static const Own others[] = {{"alone", NULL}, {"add A", addA}, {"add B", addB}, {"add C", addC}, {"narrow A", narrowA}, {"narrow C", narrowC}, {"load C", loadC}, {"store C", storeC}, {"sparse C", sparseC}};
  for (auto &own : owns) for (auto &other : others) contest(own.name, own.loop, 0, other.name, other.loop, 0);
  static const Own kinds[] = {{"load C", loadC}, {"store C", storeC}};
  for (auto &own : owns) for (auto &other : kinds) for (int at = 1; 4 > at; ++at) contest(own.name, own.loop, 0, other.name, other.loop, at);
  Serial.println("end");
}
