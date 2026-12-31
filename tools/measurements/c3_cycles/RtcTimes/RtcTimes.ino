// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// The cycles that an ESP32-C3's RTC fast memory costs: instructions that run in it, and data in it for code there and in SRAM.
// Each line gives the cycles of all the repeats and of reading the counter.
#include <Arduino.h>

static RTC_DATA_ATTR uint32_t rtcWords[64];
static DRAM_ATTR uint32_t sramWords[64];

// The code starts at a word's address, or, with SHIFT, 2 bytes after it.
#define TIMED(name, where, shift, before, body, repeats) \
  static uint32_t where __attribute__((noinline, aligned(16))) name(uint32_t *data) { \
    uint32_t start, end; \
    asm volatile(".option push\n.option norelax\n.option norvc\n" before "\n j 9f\n" shift "9: csrr %0,0x7e2\n .rept " #repeats "\n" body "\n .endr\n csrr %1,0x7e2\n.option pop" \
      : "=&r"(start), "=&r"(end) : "r"(data) : "t0", "t1", "t2", "t3", "t4", "a4", "a5", "memory"); \
    return end - start; \
  }
#define SHIFT ".half 1\n"
#define BOTH(name, before, body, repeats) TIMED(name##Rtc, RTC_IRAM_ATTR, "", before, body, repeats) TIMED(name##Sram, IRAM_ATTR, "", before, body, repeats) \
  TIMED(name##RtcOdd, RTC_IRAM_ATTR, SHIFT, before, body, repeats) TIMED(name##SramOdd, IRAM_ATTR, SHIFT, before, body, repeats)

BOTH(Empty, "", "", 1)
BOTH(Nop2, "", ".option rvc\n c.nop", 32)
BOTH(Nop4, "", ".option norvc\n nop", 32)
BOTH(Mixed, "", ".option rvc\n c.nop\n.option norvc\n nop", 16)
BOTH(Jump2, "", ".option rvc\n c.j 1f\n1:", 16)
BOTH(Jump4, "", ".option norvc\n j 1f\n1:", 16)
BOTH(JumpOver, "", ".option norvc\n j 1f\n nop\n nop\n nop\n1:", 16)
BOTH(JumpTo2, "", ".option norvc\n j 1f\n.option rvc\n1: c.nop\n c.nop", 16)
BOTH(Taken, "", ".option norvc\n beqz x0,1f\n1:", 16)
BOTH(NotTaken, "", ".option norvc\n bnez x0,1f\n1:", 16)
BOTH(Load, "", ".option norvc\n lw t0,0(%2)", 16)
BOTH(LoadC, "mv a5,%2", ".option rvc\n lw a4,0(a5)", 16)
BOTH(LoadUse, "", ".option norvc\n lw t0,0(%2)\n add t1,t0,t0", 16)
BOTH(LoadNops, "", ".option norvc\n lw t0,0(%2)\n nop\n nop\n nop", 16)
BOTH(Store, "", ".option norvc\n sw t0,0(%2)", 16)
BOTH(StoreNops, "", ".option norvc\n sw t0,0(%2)\n nop\n nop\n nop", 16)
BOTH(StoreLoad, "", ".option norvc\n sw t0,0(%2)\n lw t1,0(%2)", 16)
BOTH(Byte, "", ".option norvc\n lbu t0,1(%2)", 16)
BOTH(StoreByte, "", ".option norvc\n sb t0,1(%2)", 16)
BOTH(Divide, "li t1,1000\n li t2,7", ".option norvc\n divu t0,t1,t2", 16)
BOTH(Multiply, "li t1,1000\n li t2,7", ".option norvc\n mul t0,t1,t2", 16)

struct Row { const char *name; uint32_t (*run[4])(uint32_t *); int repeats; };
#define ROW(name, repeats) {#name, {name##Rtc, name##RtcOdd, name##Sram, name##SramOdd}, repeats}
static const Row rows[] = {ROW(Empty, 1), ROW(Nop2, 32), ROW(Nop4, 32), ROW(Mixed, 16), ROW(Jump2, 16), ROW(Jump4, 16), ROW(JumpOver, 16), ROW(JumpTo2, 16), ROW(Taken, 16), ROW(NotTaken, 16),
  ROW(Load, 16), ROW(LoadC, 16), ROW(LoadUse, 16), ROW(LoadNops, 16), ROW(Store, 16), ROW(StoreNops, 16), ROW(StoreLoad, 16), ROW(Byte, 16), ROW(StoreByte, 16), ROW(Divide, 16), ROW(Multiply, 16)};
static portMUX_TYPE lock = portMUX_INITIALIZER_UNLOCKED;

static uint32_t IRAM_ATTR __attribute__((noinline)) Least(uint32_t (*run)(uint32_t *), uint32_t *data) {
  uint32_t least = UINT32_MAX;
  portENTER_CRITICAL(&lock);
  for (int i = 0; 5 > i; ++i) {
    uint32_t cycles = run(data);
    if (least > cycles) least = cycles;
  }
  portEXIT_CRITICAL(&lock);
  return least;
}

void setup() { Serial.begin(115200); }

void loop() {
  delay(2000);
  Serial.printf("RtcTimes at %lu MHz: code in RTC memory, there half a word on, in SRAM, there half a word on; each with its data in RTC memory and in SRAM\n", (unsigned long)getCpuFrequencyMhz());
  for (const Row &row : rows) {
    Serial.printf("%s for %d:", row.name, row.repeats);
    for (auto run : row.run) Serial.printf(" %lu %lu", (unsigned long)Least(run, rtcWords), (unsigned long)Least(run, sramWords));
    Serial.println();
    delay(3);
  }
  Serial.println("end");
}
