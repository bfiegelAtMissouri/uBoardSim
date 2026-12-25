// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// GAPS.md S3-1: the two cores of an ESP32-S3 at work together, with nothing wired. It prints its lines every few seconds:
//
//   pingpong    cycles for a word to go to the other core and come back, each core polling the word it waits for
//   lock        cycles in which both cores raise one counter 1000 times under a spinlock, the counter, and the refused attempts
//   interrupt   cycles from the write that interrupts the other core to the first instruction of its handler's answer
//   loads       cycles of 256 loads by one core, alone and while the other core loads from the same or another block of SRAM
//   both        cycles of a loop of additions on core 0, alone and while core 1 runs the same loop
//
// Each line gives the least, the median, and the most of its runs. Interrupts are off on both cores during a run.

#include <algorithm>
#include "esp_intr_alloc.h"
#include "esp_task_wdt.h"
#include "soc/system_reg.h"
#include "soc/interrupts.h"

static const int Runs = 33;

typedef uint32_t (*Work)(void);

DRAM_ATTR static volatile uint32_t ping, pong, ready, go, attempts, counter, lockWord, answered, stopLoads;
DRAM_ATTR static volatile Work otherWork;
DRAM_ATTR static volatile uint32_t otherDone;
DRAM_ATTR static uint32_t near[64] __attribute__((aligned(64)));
static uint32_t *far;
DRAM_ATTR static uint32_t *volatile otherWords;

static inline uint32_t cycles() { uint32_t c; __asm__ volatile("rsr.ccount %0" : "=a"(c)); return c; }
static inline uint32_t mask() { uint32_t ps; __asm__ volatile("rsil %0, 3" : "=a"(ps)); return ps; }
static inline void unmask(uint32_t ps) { __asm__ volatile("wsr.ps %0\nrsync" :: "a"(ps)); }
static inline bool swapIf(volatile uint32_t *word, uint32_t expected, uint32_t value)
{
  __asm__ volatile("wsr.scompare1 %1\ns32c1i %0, %2, 0" : "+a"(value) : "a"(expected), "a"(word) : "memory");
  return value == expected;
}

// Core 1 waits here for its part of a run.
static void IRAM_ATTR otherTask(void *)
{
  while (true) {
    while (NULL == otherWork) vTaskDelay(1);
    uint32_t ps = mask();
    otherWork();
    otherWork = NULL;
    otherDone = 1;
    unmask(ps);
  }
}

static uint32_t IRAM_ATTR answerPings()
{
  ready = 1;
  for (uint32_t n = 1; 16 >= n; ++n) {
    while (n != ping) { }
    pong = n;
  }
  return 0;
}

static uint32_t IRAM_ATTR sendPings()
{
  uint32_t began = cycles();
  for (uint32_t n = 1; 16 >= n; ++n) {
    ping = n;
    while (n != pong) { }
  }
  return (cycles() - began) / 16;
}

static uint32_t IRAM_ATTR raiseCounter()
{
  uint32_t refused = 0;
  ready = 1;
  while (0 == go) { }
  for (int i = 0; 1000 > i; ++i) {
    while (!swapIf(&lockWord, 0, 1)) ++refused;
    counter = counter + 1;
    __asm__ volatile("memw");
    lockWord = 0;
  }
  return refused;
}

static uint32_t IRAM_ATTR raiseCounterToo()
{
  attempts = raiseCounter();
  return 0;
}

static uint32_t IRAM_ATTR loadUntilStopped()
{
  volatile uint32_t *words = otherWords;
  ready = 1;
  while (0 == stopLoads) {
    words[0]; words[1]; words[2]; words[3]; words[4]; words[5]; words[6]; words[7];
    words[0]; words[1]; words[2]; words[3]; words[4]; words[5]; words[6]; words[7];
  }
  return 0;
}

static uint32_t IRAM_ATTR loads()
{
  volatile uint32_t *words = near;
  uint32_t began = cycles();
  for (int i = 0; 16 > i; ++i) {
    words[0]; words[1]; words[2]; words[3]; words[4]; words[5]; words[6]; words[7];
    words[0]; words[1]; words[2]; words[3]; words[4]; words[5]; words[6]; words[7];
  }
  return cycles() - began;
}

static uint32_t IRAM_ATTR additions()
{
  uint32_t sum = 0;
  ready = 1;
  uint32_t began = cycles();
  for (int i = 0; 1000 > i; ++i) __asm__ volatile("addi %0, %0, 1\naddi %0, %0, 1\naddi %0, %0, 1\naddi %0, %0, 1" : "+a"(sum));
  return cycles() - began;
}

static uint32_t IRAM_ATTR addUntilStopped()
{
  while (0 == stopLoads) additions();
  return 0;
}

static void IRAM_ATTR answerInterrupt(void *)
{
  answered = 1;
  REG_WRITE(SYSTEM_CPU_INTR_FROM_CPU_2_REG, 0);
}

static void attachInterrupt1(void *)
{
  esp_intr_alloc(ETS_FROM_CPU_INTR2_SOURCE, ESP_INTR_FLAG_IRAM | ESP_INTR_FLAG_LEVEL3, answerInterrupt, NULL, NULL);
  ready = 1;
  vTaskDelete(NULL);
}

static uint32_t IRAM_ATTR interruptOther()
{
  uint32_t began = cycles();
  REG_WRITE(SYSTEM_CPU_INTR_FROM_CPU_2_REG, SYSTEM_CPU_INTR_FROM_CPU_2);
  while (0 == answered) { }
  return cycles() - began;
}

static void startOther(Work work)
{
  ready = otherDone = stopLoads = go = 0;
  if (NULL == work) return;
  otherWork = work;
  while (0 == ready) { }
}

static void finishOther(Work work)
{
  stopLoads = 1;
  if (NULL != work) while (0 == otherDone) { }
}

static uint32_t results[Runs];

static void printResults(const char *name)
{
  std::sort(results, results + Runs);
  Serial.printf("%-32s %5lu %5lu %5lu\n", name, (unsigned long)results[0], (unsigned long)results[Runs / 2], (unsigned long)results[Runs - 1]);
}

static void measure(const char *name, Work own, Work other)
{
  for (int run = 0; Runs > run; ++run) {
    ping = pong = answered = 0;
    startOther(other);
    uint32_t ps = mask();
    results[run] = own();
    unmask(ps);
    finishOther(other);
    delay(1);
  }
  printResults(name);
}

static void measureLock()
{
  uint32_t refused = 0, wrong = 0;
  for (int run = 0; Runs > run; ++run) {
    counter = lockWord = 0;
    startOther(raiseCounterToo);
    uint32_t ps = mask();
    uint32_t began = cycles();
    go = 1;
    refused += raiseCounter();
    while (0 == otherDone) { }
    results[run] = cycles() - began;
    unmask(ps);
    refused += attempts;
    if (2000 != counter) ++wrong;
    delay(1);
  }
  printResults("lock, 2 x 1000 turns");
  Serial.printf("lock, refused attempts a run      %5lu, wrong counts %lu\n", (unsigned long)(refused / Runs), (unsigned long)wrong);
}

void setup()
{
  Serial.begin(115200);
  far = (uint32_t *)heap_caps_aligned_alloc(64, 256, MALLOC_CAP_INTERNAL | MALLOC_CAP_8BIT);
  xTaskCreatePinnedToCore(otherTask, "other", 4096, NULL, 5, NULL, 0 == xPortGetCoreID() ? 1 : 0);
  ready = 0;
  xTaskCreatePinnedToCore(attachInterrupt1, "attach", 4096, NULL, 5, NULL, 0 == xPortGetCoreID() ? 1 : 0);
  while (0 == ready) delay(1);
}

void loop()
{
  delay(1000);
  Serial.println("TwoCores");
  Serial.printf("on core %d, words at %p and %p\n", xPortGetCoreID(), near, far);
  measure("pingpong", sendPings, answerPings);
  measureLock();
  measure("interrupt, the other waits", interruptOther, NULL);
  measure("loads alone", loads, NULL);
  otherWords = near;
  measure("loads, same words", loads, loadUntilStopped);
  otherWords = near + 32;
  measure("loads, words 128 bytes away", loads, loadUntilStopped);
  otherWords = far;
  measure("loads, words in the heap", loads, loadUntilStopped);
  measure("loads, the other adds", loads, addUntilStopped);
  measure("additions alone", additions, NULL);
  measure("additions on both", additions, addUntilStopped);
  Serial.println("end");
}
