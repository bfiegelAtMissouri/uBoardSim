// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// GAPS.md S3-1: what a jump costs an ESP32-S3's core while the other core runs code in the same block of internal memory, with nothing
// wired. The loops are of 1, 2, 4, 8, and 16 additions of two or three bytes, and begin 0 to 3 bytes past a multiple of 32. Each line gives the median cycles of a
// 1000 turns, of seven runs: alone, beside the same loop, beside a loop of 16 additions, beside one of 1, and beside a core without jumps.

#include <algorithm>

typedef uint32_t (*Loop)(uint32_t turns);

#define HEAD(name) ".align 32\n.global " name "\n.type " name ", @function\n" name ":\nentry a1, 32\nrsr.ccount a8\n"
#define TAIL "addi.n a2, a2, -1\nbnez a2, 1b\nrsr.ccount a10\nsub a2, a10, a8\nretw\n"
#define PAST0 "j 1f\n.align 32\n1:\n"
#define PAST1 "j 1f\n.align 32\n.byte 0\n1:\n"
#define PAST2 "j 1f\n.align 32\n.byte 0, 0\n1:\n"
#define PAST3 "j 1f\n.align 32\n.byte 0, 0, 0\n1:\n"
#define WIDE(count) ".rept " #count "\n_addi a9, a9, 1\n.endr\n"
#define NARROW(count) ".rept " #count "\naddi.n a9, a9, 1\n.endr\n"
#define FOUR(name, body) HEAD(name "_0") PAST0 body TAIL HEAD(name "_1") PAST1 body TAIL HEAD(name "_2") PAST2 body TAIL HEAD(name "_3") PAST3 body TAIL

__asm__(".section .iram1.contest, \"ax\"\n.align 4096\n"
  FOUR("wide1", WIDE(1))
  FOUR("wide2", WIDE(2))
  FOUR("wide4", WIDE(4))
  FOUR("wide8", WIDE(8))
  FOUR("wide16", WIDE(16))
  FOUR("narrow1", NARROW(1))
  FOUR("narrow2", NARROW(2))
  FOUR("narrow4", NARROW(4))
  FOUR("narrow8", NARROW(8))
  FOUR("narrow16", NARROW(16))
  HEAD("straight") "1:\n.rept 1200\n_addi a9, a9, 1\n.endr\n" TAIL
  ".text\n");

extern "C" uint32_t straight(uint32_t),
  wide1_0(uint32_t),
  wide1_1(uint32_t),
  wide1_2(uint32_t),
  wide1_3(uint32_t),
  wide2_0(uint32_t),
  wide2_1(uint32_t),
  wide2_2(uint32_t),
  wide2_3(uint32_t),
  wide4_0(uint32_t),
  wide4_1(uint32_t),
  wide4_2(uint32_t),
  wide4_3(uint32_t),
  wide8_0(uint32_t),
  wide8_1(uint32_t),
  wide8_2(uint32_t),
  wide8_3(uint32_t),
  wide16_0(uint32_t),
  wide16_1(uint32_t),
  wide16_2(uint32_t),
  wide16_3(uint32_t),
  narrow1_0(uint32_t),
  narrow1_1(uint32_t),
  narrow1_2(uint32_t),
  narrow1_3(uint32_t),
  narrow2_0(uint32_t),
  narrow2_1(uint32_t),
  narrow2_2(uint32_t),
  narrow2_3(uint32_t),
  narrow4_0(uint32_t),
  narrow4_1(uint32_t),
  narrow4_2(uint32_t),
  narrow4_3(uint32_t),
  narrow8_0(uint32_t),
  narrow8_1(uint32_t),
  narrow8_2(uint32_t),
  narrow8_3(uint32_t),
  narrow16_0(uint32_t),
  narrow16_1(uint32_t),
  narrow16_2(uint32_t),
  narrow16_3(uint32_t);

static const struct { const char *name; Loop loop; } loops[] = {
  {"wide1_0", wide1_0},
  {"wide1_1", wide1_1},
  {"wide1_2", wide1_2},
  {"wide1_3", wide1_3},
  {"wide2_0", wide2_0},
  {"wide2_1", wide2_1},
  {"wide2_2", wide2_2},
  {"wide2_3", wide2_3},
  {"wide4_0", wide4_0},
  {"wide4_1", wide4_1},
  {"wide4_2", wide4_2},
  {"wide4_3", wide4_3},
  {"wide8_0", wide8_0},
  {"wide8_1", wide8_1},
  {"wide8_2", wide8_2},
  {"wide8_3", wide8_3},
  {"wide16_0", wide16_0},
  {"wide16_1", wide16_1},
  {"wide16_2", wide16_2},
  {"wide16_3", wide16_3},
  {"narrow1_0", narrow1_0},
  {"narrow1_1", narrow1_1},
  {"narrow1_2", narrow1_2},
  {"narrow1_3", narrow1_3},
  {"narrow2_0", narrow2_0},
  {"narrow2_1", narrow2_1},
  {"narrow2_2", narrow2_2},
  {"narrow2_3", narrow2_3},
  {"narrow4_0", narrow4_0},
  {"narrow4_1", narrow4_1},
  {"narrow4_2", narrow4_2},
  {"narrow4_3", narrow4_3},
  {"narrow8_0", narrow8_0},
  {"narrow8_1", narrow8_1},
  {"narrow8_2", narrow8_2},
  {"narrow8_3", narrow8_3},
  {"narrow16_0", narrow16_0},
  {"narrow16_1", narrow16_1},
  {"narrow16_2", narrow16_2},
  {"narrow16_3", narrow16_3},
};

DRAM_ATTR static volatile Loop otherLoop;
DRAM_ATTR static volatile uint32_t otherTurns, started, finished;

static inline uint32_t mask() { uint32_t ps; __asm__ volatile("rsil %0, 3" : "=a"(ps)); return ps; }
static inline void unmask(uint32_t ps) { __asm__ volatile("wsr.ps %0\nrsync" :: "a"(ps)); }

static void IRAM_ATTR otherTask(void *)
{
  while (true) {
    while (NULL == otherLoop) vTaskDelay(1);
    uint32_t ps = mask();
    started = 1;
    otherLoop(otherTurns);
    otherLoop = NULL;
    finished = 1;
    unmask(ps);
  }
}

static uint32_t beside(Loop own, Loop other, uint32_t turns)
{
  uint32_t results[7];
  for (uint32_t &result : results) {
    started = finished = 0;
    otherTurns = turns;
    if (NULL != other) {
      otherLoop = other;
      while (0 == started) { }
      delayMicroseconds(2);
    }
    uint32_t ps = mask();
    result = own(1000);
    unmask(ps);
    if (NULL != other) while (0 == finished) { }
    delay(1);
  }
  std::sort(results, results + 7);
  return results[3];
}

void setup()
{
  Serial.begin(115200);
  xTaskCreatePinnedToCore(otherTask, "other", 4096, NULL, 5, NULL, 0 == xPortGetCoreID() ? 1 : 0);
}

void loop()
{
  delay(1000);
  Serial.println("JumpContest");
  Serial.printf("code %p to %p\nloop         alone  same  wide16 wide1 straight\n", loops[0].loop, straight);
  for (auto &one : loops)
    Serial.printf("%-10s %6lu %6lu %6lu %6lu %6lu\n", one.name, (unsigned long)beside(one.loop, NULL, 0), (unsigned long)beside(one.loop, one.loop, 6000),
      (unsigned long)beside(one.loop, wide16_0, 6000), (unsigned long)beside(one.loop, wide1_0, 12000), (unsigned long)beside(one.loop, straight, 60));
  Serial.println("end");
}
