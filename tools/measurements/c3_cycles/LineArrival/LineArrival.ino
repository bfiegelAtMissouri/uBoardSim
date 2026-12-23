// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// When the words of a flash cache line reach an ESP32-C3's core after a miss, for data and for code, and the cycles of
// entering and leaving a trap. Each line gives the cycles between two reads of the cycle counter, less 1.
#include <Arduino.h>
extern "C" void Cache_Invalidate_ICache_All(void);
extern "C" { extern const uint32_t CachedTable[4096]; const uint32_t __attribute__((aligned(4096))) CachedTable[4096] = {1, 2, 3}; }
extern "C" { extern const char Stubs[]; }
// Eight returns with the time, one from each word of a line, 256 bytes apart; then a line of seven nops before one.
asm(".section .text.stubs,\"ax\"\n.balign 4096\n.global Stubs\nStubs:\n .option push\n .option norvc\n"
    ".macro stub word\n .balign 256\n .rept \\word\n nop\n .endr\n csrr t1,0x7e2\n jr t0\n .endm\n"
    "stub 0\n stub 1\n stub 2\n stub 3\n stub 4\n stub 5\n stub 6\n stub 7\n .option pop\n .text");
asm(".section .iram1.trap,\"ax\"\n.balign 256\n.global Trap\nTrap: csrr t1,0x7e2\n csrr t2,mepc\n addi t2,t2,4\n csrw mepc,t2\n csrr a5,0x7e2\n mret\n.text");
static portMUX_TYPE lock = portMUX_INITIALIZER_UNLOCKED;

static uint32_t IRAM_ATTR __attribute__((noinline)) Load(const uint32_t *p) {
  uint32_t a, b;
  asm volatile("fence\n csrr %0,0x7e2\n lw t0,0(%2)\n add t1,t0,t0\n csrr %1,0x7e2" : "=&r"(a), "=&r"(b) : "r"(p) : "t0", "t1");
  return b - a - 1;
}
static uint32_t IRAM_ATTR __attribute__((noinline)) LoadUnused(const uint32_t *p) {
  uint32_t a, b;
  asm volatile("fence\n csrr %0,0x7e2\n lw t0,0(%2)\n csrr %1,0x7e2" : "=&r"(a), "=&r"(b) : "r"(p) : "t0");
  return b - a - 1;
}
static uint32_t IRAM_ATTR __attribute__((noinline)) LoadTwo(const uint32_t *p, const uint32_t *q) {
  uint32_t a, b;
  asm volatile("fence\n csrr %0,0x7e2\n lw t0,0(%2)\n add t1,t0,t0\n lw t0,0(%3)\n add t1,t0,t0\n csrr %1,0x7e2" : "=&r"(a), "=&r"(b) : "r"(p), "r"(q) : "t0", "t1");
  return b - a - 1;
}
// Reads a line, works in internal memory for a while, and reads another line.
static uint32_t IRAM_ATTR __attribute__((noinline)) LoadLater(const uint32_t *p, const uint32_t *q, int turns) {
  uint32_t a, b;
  asm volatile("fence\n lw t0,0(%2)\n add t1,t0,t0\n1: addi %4,%4,-1\n bnez %4,1b\n csrr %0,0x7e2\n lw t0,0(%3)\n add t1,t0,t0\n csrr %1,0x7e2" : "=&r"(a), "=&r"(b), "+r"(p), "+r"(q), "+r"(turns) : : "t0", "t1");
  return b - a - 1;
}
static uint32_t IRAM_ATTR __attribute__((noinline)) Call(const char *stub) {
  uint32_t a, b;
  asm volatile("fence\n csrr %0,0x7e2\n jalr t0,0(%2)\n mv %1,t1" : "=&r"(a), "=&r"(b) : "r"(stub) : "t0", "t1");
  return b - a - 1;
}
static void IRAM_ATTR __attribute__((noinline)) TrapTimes(uint32_t *in, uint32_t *out) {
  uint32_t a, b, c, d;
  asm volatile("csrr t3,mtvec\n la t4,Trap\n csrw mtvec,t4\n csrr t5,mepc\n csrr t6,mstatus\n fence\n csrr %0,0x7e2\n ecall\n csrr %3,0x7e2\n mv %1,t1\n mv %2,a5\n csrw mtvec,t3\n csrw mepc,t5\n csrw mstatus,t6"
               : "=&r"(a), "=&r"(b), "=&r"(c), "=&r"(d) : : "a5", "t1", "t2", "t3", "t4", "t5", "t6");
  *in = b - a - 1; *out = d - c - 1;
}
#define COLD(CALL) ([&]() IRAM_ATTR __attribute__((noinline)) { portENTER_CRITICAL(&lock); Cache_Invalidate_ICache_All(); uint32_t c = CALL; portEXIT_CRITICAL(&lock); return c; }())

void setup() { Serial.begin(115200); }
static uint32_t v[8];
static void Line(const char *name, int n) { Serial.print(name); for (int i = 0; n > i; ++i) Serial.printf(" %lu", (unsigned long)v[i]); Serial.println(); delay(3); }
void IRAM_ATTR Measure() {
  const uint32_t *t = CachedTable;
  for (int i = 0; 8 > i; ++i) v[i] = COLD(Load(t + i)); Line("load of word 0 to 7, and use:", 8);
  for (int i = 0; 8 > i; ++i) v[i] = COLD(LoadUnused(t + i)); Line("load of word 0 to 7, not used:", 8);
  for (int i = 0; 8 > i; ++i) v[i] = COLD(LoadTwo(t, t + i)); Line("load of word 0, then of word 0 to 7:", 8);
  for (int i = 0; 8 > i; ++i) v[i] = COLD(LoadTwo(t + 5, t + i)); Line("load of word 5, then of word 0 to 7:", 8);
  for (int i = 0; 8 > i; ++i) v[i] = COLD(LoadTwo(t, t + 64 + i)); Line("load of word 0, then of word 0 to 7 of another line:", 8);
  for (int i = 0; 8 > i; ++i) v[i] = COLD(LoadLater(t, t + 64, 1 + 10 * i)); Line("load of another line 4, 44, 84 ... cycles after a line's first word:", 8);
  for (int i = 0; 8 > i; ++i) v[i] = COLD(Call(Stubs + 256 * i + 4 * i)); Line("code from word 0 to 7:", 8);
  for (int i = 0; 8 > i; ++i) v[i] = COLD(Call(Stubs + 256 * i)); Line("code from word 0, to word 0 to 7:", 8);
  for (int i = 0; 8 > i; ++i) v[i] = Call(Stubs + 256 * i + 4 * i); Line("code from word 0 to 7, in the cache:", 8);
  portENTER_CRITICAL(&lock); TrapTimes(v, v + 1); TrapTimes(v, v + 1); portEXIT_CRITICAL(&lock); Line("into a trap, and out:", 2);
}
void loop() { delay(2000); Serial.println("InstructionTimes"); Measure(); Serial.println("end"); }
