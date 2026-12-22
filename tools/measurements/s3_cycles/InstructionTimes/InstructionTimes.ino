// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// The cycles an ESP32-S3's instructions take from internal memory, by the cycle counter, and the time of cache misses in the
// flash and the PSRAM. Each line gives the cycles of all the repeats less those of an empty measurement.
#include <esp_heap_caps.h>
#include <esp_timer.h>
extern "C" void Cache_Invalidate_ICache_All(void);
extern "C" int Cache_WriteBack_All(void);
extern "C" void Cache_Invalidate_DCache_All(void);

asm(".section .iram1.leaves,\"ax\"\n.align 4\n.global LeafWindowed\nLeafWindowed: entry a1,16\n retw.n\n.align 4\n.global LeafPlain\nLeafPlain: ret.n\n.text");

typedef uint32_t (*Measurement)(uint32_t *memory);
struct Row { const char *name; Measurement run; int repeats; };
static uint32_t DRAM_ATTR memory[16];

#define MEASURE(NAME, SETUP, BODY, REPEATS) \
  static uint32_t IRAM_ATTR __attribute__((noinline)) NAME(uint32_t *p) { \
    uint32_t start, end, x = 5, y = 3; \
    asm volatile("wfr f0,%4\n wfr f1,%4\n" SETUP "mov a15,a0\n memw\n isync\n j 9f\n .align 4\n9: rsr %0,ccount\n .rept " #REPEATS "\n" BODY "\n .endr\n rsr %1,ccount\n mov a0,a15" \
      : "=&a"(start), "=&a"(end), "+a"(p), "+a"(x), "+a"(y) : : "a0", "a8", "a9", "a10", "a11", "a12", "a13", "a14", "a15", "f0", "f1", "f2", "f3", "f4", "f5", "b0", "memory"); \
    return end - start; }

MEASURE(m0, "", "", 1)
MEASURE(m1, "", "_nop.n", 64)
MEASURE(m2, "", "_nop", 64)
MEASURE(m3, "", "_add.n %3,%3,%4", 64)
MEASURE(m4, "", "_add %3,%3,%4", 64)
MEASURE(m5, "", "extui %3,%4,3,8", 64)
MEASURE(m6, "", "_movi %3,100", 64)
MEASURE(m7, "", "movi %3,0x12345678", 64)
MEASURE(m8, "", "ssl %4\n sll %3,%4", 64)
MEASURE(m9, "", "mull %3,%3,%4", 64)
MEASURE(m10, "", "mull a8,%3,%4\n mull a9,%3,%4", 32)
MEASURE(m11, "", "mull a8,%3,%4\n _add %3,a8,%4", 32)
MEASURE(m12, "", "mulsh a8,%3,%4\n _add %3,a8,%4", 32)
MEASURE(m13, "movi a10,0x7fffffff\n movi a11,3\n", "quos a8,a10,a11", 64)
MEASURE(m14, "movi a10,7\n movi a11,3\n", "quos a8,a10,a11", 64)
MEASURE(m15, "movi a10,0x7fffffff\n movi a11,3\n", "remu a8,a10,a11", 64)
MEASURE(m16, "", "l32i.n a8,%2,0\n l32i.n a9,%2,4", 32)
MEASURE(m17, "", "l32i.n a8,%2,0\n add.n a9,a8,a8", 32)
MEASURE(m18, "", "l32i.n a8,%2,0\n nop.n\n add.n a9,a8,a8", 32)
MEASURE(m19, "s32i %2,%2,0\n mov a8,%2\n", "l32i.n a8,a8,0", 64)
MEASURE(m20, "", "l8ui a8,%2,1", 64)
MEASURE(m21, "", "s32i.n %4,%2,0", 64)
MEASURE(m22, "", "s8i %4,%2,1", 64)
MEASURE(m23, "", "s32i.n %4,%2,0\n l32i.n a8,%2,0", 32)
MEASURE(m24, "", "s32i.n %4,%2,0\n l32i.n a8,%2,8", 32)
MEASURE(m25, "", "l32i.n a8,%2,0\n s32i.n %4,%2,8", 32)
MEASURE(m26, "", "s32i.n %4,%2,0\n memw", 32)
MEASURE(m27, "", "memw", 64)
MEASURE(m28, "", "memw\n l32i.n a8,%2,0", 32)
MEASURE(m29, "movi a8,1\n", "beqz a8,1f\n1:", 64)
MEASURE(m30, "movi a8,1\n", "bnez a8,1f\n1:", 64)
MEASURE(m31, "movi a8,1\n", "bnez a8,1f\n _nop\n _nop\n1:", 64)
MEASURE(m32, "movi a8,1\n", "bnez a8,1f\n _nop\n.align 4\n1:", 64)
MEASURE(m33, "movi a8,100\n", "1: addi.n a8,a8,-1\n bnez a8,1b\n movi a8,100", 4)
MEASURE(m34, "", "j 1f\n1:", 64)
MEASURE(m35, "", "j 1f\n.align 4\n1:", 64)
MEASURE(m36, "movi a8,100\n", "loop a8,1f\n nop.n\n1:", 4)
MEASURE(m37, "movi a8,100\n", "loop a8,1f\n _nop\n _nop\n _nop\n1:", 4)
MEASURE(m38, "", "call8 LeafWindowed", 32)
MEASURE(m39, "movi a10,LeafWindowed\n", "callx8 a10", 32)
MEASURE(m40, "", "call0 LeafPlain", 32)
MEASURE(m41, "", "moveqz %3,%4,%4", 64)
MEASURE(m42, "", "min %3,%3,%4", 64)
MEASURE(m43, "", "nsau %3,%4", 64)
MEASURE(m44, "", "rsr a8,ccount", 64)
MEASURE(m45, "", "rsil a8,3", 64)
MEASURE(m46, "", "rsr a8,sar", 64)
MEASURE(m47, "", "wsr %4,sar", 64)
MEASURE(m48, "", "rur.fcr a8", 64)
MEASURE(m49, "", "isync", 64)
MEASURE(m50, "", "rsync", 64)
MEASURE(m51, "wsr %4,scompare1\n", "s32c1i %4,%2,0", 32)
MEASURE(m52, "", "add.s f0,f0,f1", 64)
MEASURE(m53, "", "add.s f2,f0,f1\n add.s f3,f0,f1\n add.s f4,f0,f1\n add.s f5,f0,f1", 16)
MEASURE(m54, "", "mul.s f0,f0,f1", 64)
MEASURE(m55, "", "mul.s f2,f0,f1\n mul.s f3,f0,f1", 32)
MEASURE(m56, "", "madd.s f0,f1,f1", 64)
MEASURE(m57, "", "add.s f0,f0,f1\n nop.n", 32)
MEASURE(m58, "", "add.s f0,f0,f1\n nop.n\n nop.n", 32)
MEASURE(m59, "", "add.s f0,f0,f1\n nop.n\n nop.n\n nop.n", 32)
MEASURE(m60, "", "lsi f2,%2,16", 64)
MEASURE(m61, "", "lsi f2,%2,16\n add.s f3,f2,f1", 32)
MEASURE(m62, "", "ssi f1,%2,16", 64)
MEASURE(m63, "", "add.s f2,f0,f1\n ssi f2,%2,16", 32)
MEASURE(m64, "", "float.s f2,%4,0", 64)
MEASURE(m65, "", "float.s f2,%4,0\n add.s f3,f2,f1", 32)
MEASURE(m66, "", "trunc.s a8,f1,0", 64)
MEASURE(m67, "", "trunc.s a8,f1,0\n add.n a9,a8,a8", 32)
MEASURE(m68, "", "wfr f2,%4", 64)
MEASURE(m69, "", "rfr a8,f1", 64)
MEASURE(m70, "", "rfr a8,f1\n add.n a9,a8,a8", 32)
MEASURE(m71, "", "add.s f2,f0,f1\n rfr a8,f2", 32)
MEASURE(m72, "", "olt.s b0,f0,f1", 64)
MEASURE(m73, "", "olt.s b0,f0,f1\n bt b0,1f\n1:", 32)
MEASURE(m74, "", "mov.s f2,f1", 64)
MEASURE(m75, "", "div0.s f2,f1", 64)
MEASURE(m76, "movi a10,0x6000403C\n movi a11,0\n", "l32i a8,a10,0", 32)
MEASURE(m77, "movi a10,0x6000400C\n movi a11,0\n", "s32i a11,a10,0", 32)
MEASURE(m78, "movi a10,0x6000400C\n movi a11,0\n", "memw\n s32i a11,a10,0", 32)
MEASURE(m79, "movi a10,0x60023000\n movi a11,0\n", "l32i a8,a10,0", 32)
MEASURE(m80, "movi a10,0x60008010\n movi a11,0\n", "l32i a8,a10,0", 32)
MEASURE(m81, "movi a10,0x6000001C\n movi a11,0\n", "l32i a8,a10,0", 32)
MEASURE(m82, "movi a10,0x600C0060\n movi a11,0\n", "l32i a8,a10,0", 32)
MEASURE(m83, "movi a10,0x600FE010\n movi a11,0\n", "l32i a8,a10,0", 32)
MEASURE(m84, "movi a10,0x50000010\n movi a11,0\n", "l32i a8,a10,0", 32)

static const Row rows[] = {
  {"empty", m0, 1},
  {"nop.n", m1, 64},
  {"nop", m2, 64},
  {"add.n", m3, 64},
  {"add", m4, 64},
  {"extui", m5, 64},
  {"movi", m6, 64},
  {"l32r", m7, 64},
  {"ssl+sll", m8, 64},
  {"mull chained", m9, 64},
  {"mull apart", m10, 32},
  {"mull, use", m11, 32},
  {"mulsh, use", m12, 32},
  {"quos big", m13, 64},
  {"quos small", m14, 64},
  {"remu big", m15, 64},
  {"l32i apart", m16, 32},
  {"l32i, use", m17, 32},
  {"l32i, nop, use", m18, 32},
  {"l32i, use as address", m19, 64},
  {"l8ui", m20, 64},
  {"s32i", m21, 64},
  {"s8i", m22, 64},
  {"s32i, l32i same", m23, 32},
  {"s32i, l32i other", m24, 32},
  {"l32i, s32i", m25, 32},
  {"s32i+memw", m26, 32},
  {"memw", m27, 64},
  {"memw+l32i", m28, 32},
  {"branch not taken", m29, 64},
  {"branch taken, next", m30, 64},
  {"branch taken, over 2", m31, 64},
  {"branch taken to aligned", m32, 64},
  {"bnez.n back 100", m33, 4},
  {"j", m34, 64},
  {"j aligned", m35, 64},
  {"loop 100 of a nop.n", m36, 4},
  {"loop 100 of 3 nops", m37, 4},
  {"call8, entry, retw", m38, 32},
  {"callx8, entry, retw", m39, 32},
  {"call0, ret", m40, 32},
  {"moveqz", m41, 64},
  {"min", m42, 64},
  {"nsau", m43, 64},
  {"rsr ccount", m44, 64},
  {"rsil", m45, 64},
  {"rsr sar", m46, 64},
  {"wsr sar", m47, 64},
  {"rur", m48, 64},
  {"isync", m49, 64},
  {"rsync", m50, 64},
  {"s32c1i", m51, 32},
  {"add.s chained", m52, 64},
  {"add.s apart", m53, 16},
  {"mul.s chained", m54, 64},
  {"mul.s apart", m55, 32},
  {"madd.s chained", m56, 64},
  {"add.s, nop, use", m57, 32},
  {"add.s, 2 nops, use", m58, 32},
  {"add.s, 3 nops, use", m59, 32},
  {"lsi", m60, 64},
  {"lsi, use", m61, 32},
  {"ssi", m62, 64},
  {"add.s, ssi", m63, 32},
  {"float.s", m64, 64},
  {"float.s, use", m65, 32},
  {"trunc.s", m66, 64},
  {"trunc.s, use", m67, 32},
  {"wfr", m68, 64},
  {"rfr", m69, 64},
  {"rfr, use", m70, 32},
  {"add.s, rfr", m71, 32},
  {"olt.s", m72, 64},
  {"olt.s, bt", m73, 32},
  {"mov.s", m74, 64},
  {"div0.s", m75, 64},
  {"GPIO_IN read", m76, 32},
  {"GPIO_OUT_W1TC write", m77, 32},
  {"GPIO_OUT_W1TC write, memw", m78, 32},
  {"SYSTIMER read", m79, 32},
  {"RTC_CNTL read", m80, 32},
  {"UART0 status read", m81, 32},
  {"SYSTEM read", m82, 32},
  {"RTC fast memory read", m83, 32},
  {"RTC slow memory read", m84, 32},
};

// 16 KB of code in the flash: 512 cache lines of 32 bytes.
static uint32_t __attribute__((noinline, aligned(32))) FlashCode() {
  uint32_t start, end;
  asm volatile("rsr %0,ccount\n j 2f\n .align 32\n2: .rept 2720\n _nop\n .endr\n rsr %1,ccount" : "=&a"(start), "=&a"(end));
  return end - start;
}
static const uint32_t __attribute__((aligned(32))) table[4096] = {1, 2, 3};
static portMUX_TYPE lock = portMUX_INITIALIZER_UNLOCKED;

static uint32_t IRAM_ATTR __attribute__((noinline)) Walk(volatile uint32_t *from, int words, int step, bool store) {
  uint32_t start = ESP.getCycleCount();
  if (store) for (int i = 0; words > i; i += step) from[i] = i;
  else for (int i = 0; words > i; i += step) (void)from[i];
  return ESP.getCycleCount() - start;
}
static uint32_t IRAM_ATTR __attribute__((noinline)) ColdCode(bool cold) {
  portENTER_CRITICAL(&lock);
  if (cold) Cache_Invalidate_ICache_All();
  uint32_t cycles = FlashCode();
  portEXIT_CRITICAL(&lock);
  return cycles;
}
static uint32_t IRAM_ATTR __attribute__((noinline)) ColdWalk(volatile uint32_t *from, int words, int step, bool store) {
  portENTER_CRITICAL(&lock);
  Cache_WriteBack_All();
  Cache_Invalidate_DCache_All();
  uint32_t cycles = Walk(from, words, step, store);
  portEXIT_CRITICAL(&lock);
  return cycles;
}

void setup() { Serial.begin(115200); }

void loop() {
  delay(2000);
  Serial.println("InstructionTimes");
  uint32_t empty = 0;
  for (const Row &row : rows) {
    uint32_t least = UINT32_MAX;
    for (int i = 0; 5 > i; ++i) {
      portENTER_CRITICAL(&lock);
      uint32_t cycles = row.run(memory);
      portEXIT_CRITICAL(&lock);
      if (least > cycles) least = cycles;
    }
    if (rows == &row) empty = least;
    Serial.printf("%s: %lu for %d\n", row.name, (unsigned long)(&row == rows ? least : least - empty), row.repeats);
    delay(3);
  }
  uint32_t cold = ColdCode(true), warm = ColdCode(false);
  Serial.printf("code in flash, 2720 nops: cold %lu, warm %lu\n", (unsigned long)cold, (unsigned long)warm);
  volatile uint32_t *flash = const_cast<uint32_t *>(table);
  cold = ColdWalk(flash, 4096, 1, false);
  warm = Walk(flash, 4096, 1, false);
  Serial.printf("flash, 4096 words in order: cold %lu, warm %lu\n", (unsigned long)cold, (unsigned long)warm);
  Serial.printf("flash, a word of each 128 bytes: cold %lu for 128\n", (unsigned long)ColdWalk(flash, 4096, 32, false));
  volatile uint32_t *ps = (uint32_t *)heap_caps_aligned_alloc(32, 65536, MALLOC_CAP_SPIRAM);
  if (nullptr != ps) {
    cold = ColdWalk(ps, 4096, 1, false);
    warm = Walk(ps, 4096, 1, false);
    Serial.printf("PSRAM, 4096 words in order: cold read %lu, warm read %lu, cold write %lu\n", (unsigned long)cold, (unsigned long)warm, (unsigned long)ColdWalk(ps, 4096, 1, true));
    Serial.printf("PSRAM, a word of each 128 bytes: cold read %lu, cold write %lu for 128\n", (unsigned long)ColdWalk(ps, 4096, 32, false), (unsigned long)ColdWalk(ps, 4096, 32, true));
    Serial.printf("PSRAM, 16384 words written in order: %lu\n", (unsigned long)ColdWalk(ps, 16384, 1, true));
    heap_caps_free((void *)ps);
  }
  Serial.println("end");
}
