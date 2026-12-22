# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
#
# Writes InstructionTimes.ino: python3 gen.py InstructionTimes/InstructionTimes.ino
import sys
# name, setup, body, repeats
T=[("empty","","",1),
("nop.n","","_nop.n",64),("nop","","_nop",64),("add.n","","_add.n %3,%3,%4",64),("add","","_add %3,%3,%4",64),
("extui","","extui %3,%4,3,8",64),("movi","","_movi %3,100",64),("l32r","","movi %3,0x12345678",64),
("ssl+sll","","ssl %4\\n sll %3,%4",64),
("mull chained","","mull %3,%3,%4",64),("mull apart","","mull a8,%3,%4\\n mull a9,%3,%4",32),("mull, use","","mull a8,%3,%4\\n _add %3,a8,%4",32),
("mulsh, use","","mulsh a8,%3,%4\\n _add %3,a8,%4",32),
("quos big","movi a10,0x7fffffff\\n movi a11,3\\n","quos a8,a10,a11",64),("quos small","movi a10,7\\n movi a11,3\\n","quos a8,a10,a11",64),("remu big","movi a10,0x7fffffff\\n movi a11,3\\n","remu a8,a10,a11",64),
("l32i apart","","l32i.n a8,%2,0\\n l32i.n a9,%2,4",32),("l32i, use","","l32i.n a8,%2,0\\n add.n a9,a8,a8",32),("l32i, nop, use","","l32i.n a8,%2,0\\n nop.n\\n add.n a9,a8,a8",32),
("l32i, use as address","s32i %2,%2,0\\n mov a8,%2\\n","l32i.n a8,a8,0",64),
("l8ui","","l8ui a8,%2,1",64),("s32i","","s32i.n %4,%2,0",64),("s8i","","s8i %4,%2,1",64),("s32i, l32i same","","s32i.n %4,%2,0\\n l32i.n a8,%2,0",32),("s32i, l32i other","","s32i.n %4,%2,0\\n l32i.n a8,%2,8",32),("l32i, s32i","","l32i.n a8,%2,0\\n s32i.n %4,%2,8",32),
("s32i+memw","","s32i.n %4,%2,0\\n memw",32),("memw","","memw",64),("memw+l32i","","memw\\n l32i.n a8,%2,0",32),
("branch not taken","movi a8,1\\n","beqz a8,1f\\n1:",64),("branch taken, next","movi a8,1\\n","bnez a8,1f\\n1:",64),("branch taken, over 2","movi a8,1\\n","bnez a8,1f\\n _nop\\n _nop\\n1:",64),
("branch taken to aligned","movi a8,1\\n","bnez a8,1f\\n _nop\\n.align 4\\n1:",64),("bnez.n back 100","movi a8,100\\n","1: addi.n a8,a8,-1\\n bnez a8,1b\\n movi a8,100",4),
("j","","j 1f\\n1:",64),("j aligned","","j 1f\\n.align 4\\n1:",64),("loop 100 of a nop.n","movi a8,100\\n","loop a8,1f\\n nop.n\\n1:",4),("loop 100 of 3 nops","movi a8,100\\n","loop a8,1f\\n _nop\\n _nop\\n _nop\\n1:",4),
("call8, entry, retw","","call8 LeafWindowed",32),("callx8, entry, retw","movi a10,LeafWindowed\\n","callx8 a10",32),("call0, ret","","call0 LeafPlain",32),
("moveqz","","moveqz %3,%4,%4",64),("min","","min %3,%3,%4",64),("nsau","","nsau %3,%4",64),
("rsr ccount","","rsr a8,ccount",64),("rsil","","rsil a8,3",64),("rsr sar","","rsr a8,sar",64),("wsr sar","","wsr %4,sar",64),("rur","","rur.fcr a8",64),("isync","","isync",64),("rsync","","rsync",64),("s32c1i","wsr %4,scompare1\\n","s32c1i %4,%2,0",32),
("add.s chained","","add.s f0,f0,f1",64),("add.s apart","","add.s f2,f0,f1\\n add.s f3,f0,f1\\n add.s f4,f0,f1\\n add.s f5,f0,f1",16),
("mul.s chained","","mul.s f0,f0,f1",64),("mul.s apart","","mul.s f2,f0,f1\\n mul.s f3,f0,f1",32),("madd.s chained","","madd.s f0,f1,f1",64),
("add.s, nop, use","","add.s f0,f0,f1\\n nop.n",32),("add.s, 2 nops, use","","add.s f0,f0,f1\\n nop.n\\n nop.n",32),("add.s, 3 nops, use","","add.s f0,f0,f1\\n nop.n\\n nop.n\\n nop.n",32),
("lsi","","lsi f2,%2,16",64),("lsi, use","","lsi f2,%2,16\\n add.s f3,f2,f1",32),("ssi","","ssi f1,%2,16",64),("add.s, ssi","","add.s f2,f0,f1\\n ssi f2,%2,16",32),
("float.s","","float.s f2,%4,0",64),("float.s, use","","float.s f2,%4,0\\n add.s f3,f2,f1",32),("trunc.s","","trunc.s a8,f1,0",64),("trunc.s, use","","trunc.s a8,f1,0\\n add.n a9,a8,a8",32),
("wfr","","wfr f2,%4",64),("rfr","","rfr a8,f1",64),("rfr, use","","rfr a8,f1\\n add.n a9,a8,a8",32),("add.s, rfr","","add.s f2,f0,f1\\n rfr a8,f2",32),
("olt.s","","olt.s b0,f0,f1",64),("olt.s, bt","","olt.s b0,f0,f1\\n bt b0,1f\\n1:",32),("mov.s","","mov.s f2,f1",64),("div0.s","","div0.s f2,f1",64),
]
# the same load from other memories, and stores
MEM=[("GPIO_IN read","0x6000403C","l32i a8,a10,0",32),("GPIO_OUT_W1TC write","0x6000400C","s32i a11,a10,0",32),("GPIO_OUT_W1TC write, memw","0x6000400C","memw\\n s32i a11,a10,0",32),("SYSTIMER read","0x60023000","l32i a8,a10,0",32),("RTC_CNTL read","0x60008010","l32i a8,a10,0",32),("UART0 status read","0x6000001C","l32i a8,a10,0",32),("SYSTEM read","0x600C0060","l32i a8,a10,0",32),("RTC fast memory read","0x600FE010","l32i a8,a10,0",32),("RTC slow memory read","0x50000010","l32i a8,a10,0",32)]
for n,a,b,r in MEM: T.append((n,f"movi a10,{a}\\n movi a11,0\\n",b,r))
o=open(sys.argv[1],'w')
o.write('''// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// The cycles an ESP32-S3's instructions take from internal memory, by the cycle counter, and the time of cache misses in the
// flash and the PSRAM. Each line gives the cycles of all the repeats less those of an empty measurement.
#include <esp_heap_caps.h>
#include <esp_timer.h>
extern "C" void Cache_Invalidate_ICache_All(void);
extern "C" int Cache_WriteBack_All(void);
extern "C" void Cache_Invalidate_DCache_All(void);

asm(".section .iram1.leaves,\\"ax\\"\\n.align 4\\n.global LeafWindowed\\nLeafWindowed: entry a1,16\\n retw.n\\n.align 4\\n.global LeafPlain\\nLeafPlain: ret.n\\n.text");

typedef uint32_t (*Measurement)(uint32_t *memory);
struct Row { const char *name; Measurement run; int repeats; };
static uint32_t DRAM_ATTR memory[16];

#define MEASURE(NAME, SETUP, BODY, REPEATS) \\
  static uint32_t IRAM_ATTR __attribute__((noinline)) NAME(uint32_t *p) { \\
    uint32_t start, end, x = 5, y = 3; \\
    asm volatile("wfr f0,%4\\n wfr f1,%4\\n" SETUP "mov a15,a0\\n memw\\n isync\\n j 9f\\n .align 4\\n9: rsr %0,ccount\\n .rept " #REPEATS "\\n" BODY "\\n .endr\\n rsr %1,ccount\\n mov a0,a15" \\
      : "=&a"(start), "=&a"(end), "+a"(p), "+a"(x), "+a"(y) : : "a0", "a8", "a9", "a10", "a11", "a12", "a13", "a14", "a15", "f0", "f1", "f2", "f3", "f4", "f5", "b0", "memory"); \\
    return end - start; }

''')
for i,(n,s,b,r) in enumerate(T): o.write(f'MEASURE(m{i}, "{s}", "{b}", {r})\n')
o.write('\nstatic const Row rows[] = {\n'+''.join(f'  {{"{n}", m{i}, {r}}},\n' for i,(n,s,b,r) in enumerate(T))+'};\n')
o.write(r'''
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
''')
