// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// The cycles an ESP32-C3's instructions take from internal memory, by the cycle counter, and the time of cache misses in the
// flash. Each line gives the cycles of all the repeats less those of an empty measurement.
#include <esp_heap_caps.h>
#include <soc/spi_mem_reg.h>
extern "C" void Cache_Invalidate_ICache_All(void);

asm(".section .iram1.leaves,\"ax\"\n.balign 4\n.global Leaf\nLeaf: jr t0\n.balign 256\n.global Trap\nTrap: csrr t2,mepc\n addi t2,t2,4\n csrw mepc,t2\n mret\n.text");

// 64 KB of the flash: four times the cache.
extern "C" { extern const uint32_t CachedTable[16384]; const uint32_t __attribute__((aligned(4096))) CachedTable[16384] = {1, 2, 3}; }

typedef uint32_t (*Measurement)(uint32_t *memory);
struct Row { const char *name; Measurement run; int repeats; };
static uint32_t DRAM_ATTR memory[16];

#define MEASURE(NAME, SETUP, BODY, REPEATS, END) \
  static uint32_t IRAM_ATTR __attribute__((noinline)) NAME(uint32_t *p) { \
    uint32_t start, end, x = 5, y = 3; \
    asm volatile("li a5,1\n" SETUP " fence\n j 9f\n .balign 16\n9: csrr %0,0x7e2\n .rept " #REPEATS "\n" BODY "\n .endr\n csrr %1,0x7e2\n" END \
      : "=&r"(start), "=&r"(end), "+r"(p), "+r"(x), "+r"(y) : : "a5", "t0", "t1", "t2", "t3", "t4", "t5", "t6", "memory"); \
    return end - start; }

MEASURE(m0, "", "", 1, "")
MEASURE(m1, "", "c.nop", 64, "")
MEASURE(m2, "", ".option push\n.option norvc\n nop\n.option pop", 64, "")
MEASURE(m3, "", ".option push\n.option norvc\n add %3,%3,%4\n.option pop", 64, "")
MEASURE(m4, "", "mul %3,%3,%4", 64, "")
MEASURE(m5, "", "mul t0,%3,%4\n add %3,t0,%4", 32, "")
MEASURE(m6, "", "mulh t0,%3,%4", 64, "")
MEASURE(m7, "", "mulhu t0,%3,%4\n add %3,t0,%4", 32, "")
MEASURE(m8, "", "lw t0,0(%2)\n lw t1,4(%2)", 32, "")
MEASURE(m9, "", "lw t0,0(%2)\n add t1,t0,t0", 32, "")
MEASURE(m10, "", "lw t0,0(%2)\n nop\n add t1,t0,t0", 32, "")
MEASURE(m11, "", "lw t0,0(%2)\n nop\n nop\n add t1,t0,t0", 32, "")
MEASURE(m12, "", "lw t0,0(%2)\n nop", 32, "")
MEASURE(m13, "", "lw t0,0(%2)\n nop\n nop", 32, "")
MEASURE(m14, "", "lw t0,0(%2)\n nop\n nop\n nop", 32, "")
MEASURE(m15, "", ".option push\n.option norvc\n lw t0,0(%2)\n.option pop", 64, "")
MEASURE(m16, "", ".option push\n.option norvc\n lw t0,0(%2)\n nop\n.option pop", 32, "")
MEASURE(m17, "sw %2,0(%2)\n mv t0,%2\n", "lw t0,0(t0)", 64, "")
MEASURE(m18, "", "lbu t0,1(%2)", 64, "")
MEASURE(m19, "", "lbu t0,1(%2)\n add t1,t0,t0", 32, "")
MEASURE(m20, "", "sw %4,0(%2)", 64, "")
MEASURE(m21, "", ".option push\n.option norvc\n sw %4,0(%2)\n.option pop", 64, "")
MEASURE(m22, "", "sb %4,1(%2)", 64, "")
MEASURE(m23, "", "sw %4,0(%2)\n nop", 32, "")
MEASURE(m24, "", "sw %4,0(%2)\n lw t0,0(%2)", 32, "")
MEASURE(m25, "", "sw %4,0(%2)\n lw t0,8(%2)", 32, "")
MEASURE(m26, "", "lw t0,0(%2)\n sw %4,8(%2)", 32, "")
MEASURE(m27, "", "lw t0,0(%2)\n sw t0,8(%2)", 32, "")
MEASURE(m28, "li t0,1\n", "beqz t0,1f\n1:", 64, "")
MEASURE(m29, "li t0,1\n", "bnez t0,1f\n1:", 64, "")
MEASURE(m30, "li t0,1\n", "bnez t0,1f\n nop\n.balign 4\n1:", 64, "")
MEASURE(m31, "li t0,1\n", ".balign 4\n c.bnez a5,1f\n1: .option push\n.option norvc\n nop\n.option pop\n c.nop", 32, "")
MEASURE(m32, "li t0,100\n", "1: addi t0,t0,-1\n bnez t0,1b\n li t0,100", 4, "")
MEASURE(m33, "li t0,0\n", "addi t1,t0,0\n bnez t1,1f\n1:", 32, "")
MEASURE(m34, "sw %4,0(%2)\n", "lw t0,0(%2)\n beqz t0,1f\n1:", 32, "")
MEASURE(m35, "", "j 1f\n1:", 64, "")
MEASURE(m36, "", "j 1f\n.balign 4\n1:", 64, "")
MEASURE(m37, "", "jal t0,Leaf", 32, "")
MEASURE(m38, "la t1,Leaf\n", "jalr t0,0(t1)", 32, "")
MEASURE(m39, "", "csrr t0,0x7e2", 64, "")
MEASURE(m40, "", "csrr t0,mstatus", 64, "")
MEASURE(m41, "", "csrsi mstatus,0", 64, "")
MEASURE(m42, "csrr t1,mscratch\n", "csrw mscratch,t1", 64, "")
MEASURE(m43, "", "fence", 64, "")
MEASURE(m44, "", "fence.i", 32, "")
MEASURE(m45, "csrr t3,mtvec\n la t4,Trap\n csrw mtvec,t4\n csrr t5,mepc\n csrr t6,mstatus\n", "ecall", 16, "csrw mtvec,t3\n csrw mepc,t5\n csrw mstatus,t6\n")
MEASURE(m46, "li t1,0\n li t2,3\n", "divu t0,t1,t2", 32, "")
MEASURE(m47, "li t1,1\n li t2,3\n", "divu t0,t1,t2", 32, "")
MEASURE(m48, "li t1,3\n li t2,3\n", "divu t0,t1,t2", 32, "")
MEASURE(m49, "li t1,16\n li t2,3\n", "divu t0,t1,t2", 32, "")
MEASURE(m50, "li t1,255\n li t2,3\n", "divu t0,t1,t2", 32, "")
MEASURE(m51, "li t1,1000\n li t2,3\n", "divu t0,t1,t2", 32, "")
MEASURE(m52, "li t1,65535\n li t2,3\n", "divu t0,t1,t2", 32, "")
MEASURE(m53, "li t1,16777215\n li t2,3\n", "divu t0,t1,t2", 32, "")
MEASURE(m54, "li t1,2147483647\n li t2,3\n", "divu t0,t1,t2", 32, "")
MEASURE(m55, "li t1,1000\n li t2,1\n", "divu t0,t1,t2", 32, "")
MEASURE(m56, "li t1,1000\n li t2,7\n", "divu t0,t1,t2", 32, "")
MEASURE(m57, "li t1,1000\n li t2,100\n", "divu t0,t1,t2", 32, "")
MEASURE(m58, "li t1,1000\n li t2,1000\n", "divu t0,t1,t2", 32, "")
MEASURE(m59, "li t1,7\n li t2,0\n", "divu t0,t1,t2", 32, "")
MEASURE(m60, "li t1,-1\n li t2,3\n", "divu t0,t1,t2", 32, "")
MEASURE(m61, "li t1,-1\n li t2,65535\n", "divu t0,t1,t2", 32, "")
MEASURE(m62, "li t1,1000\n li t2,7\n", "div t0,t1,t2", 32, "")
MEASURE(m63, "li t1,-1000\n li t2,7\n", "div t0,t1,t2", 32, "")
MEASURE(m64, "li t1,1000\n li t2,-7\n", "div t0,t1,t2", 32, "")
MEASURE(m65, "li t1,-1000\n li t2,-7\n", "div t0,t1,t2", 32, "")
MEASURE(m66, "li t1,1000\n li t2,7\n", "remu t0,t1,t2", 32, "")
MEASURE(m67, "li t1,1000\n li t2,7\n", "divu t0,t1,t2\n add t4,t0,t0", 32, "")
MEASURE(m68, "li t1,0x6000403c\n", "lw t0,0(t1)", 32, "")
MEASURE(m69, "li t1,0x60023000\n", "lw t0,0(t1)", 32, "")
MEASURE(m70, "li t1,0x6001f000\n", "lw t0,0(t1)", 32, "")
MEASURE(m71, "li t1,0x600c2100\n", "lw t0,0(t1)", 32, "")
MEASURE(m72, "li t1,0x600c4000\n", "lw t0,0(t1)", 32, "")
MEASURE(m73, "li t1,0x600c0060\n", "lw t0,0(t1)", 32, "")
MEASURE(m74, "li t1,0x60008050\n", "lw t0,0(t1)", 32, "")
MEASURE(m75, "li t1,0x50001f00\n", "lw t0,0(t1)", 32, "")
MEASURE(m76, "li t1,0x60043014\n", "lw t0,0(t1)", 32, "")
MEASURE(m77, "li t1,0x600c1000\n", "lw t0,0(t1)", 32, "")
MEASURE(m78, "li t1,0x6000403C\n", "lw t0,0(t1)\n add t2,t0,t0", 32, "")
MEASURE(m79, "li t1,0x6000400C\n", "sw zero,0(t1)", 32, "")
MEASURE(m80, "li t1,0x6000400C\n", "sw zero,0(t1)\n nop\n nop\n nop\n nop", 32, "")
MEASURE(m81, "li t1,0x600C2194\n lw t2,0(t1)\n", "sw t2,0(t1)", 32, "")
MEASURE(m82, "li t1,0x60008054\n lw t2,0(t1)\n", "sw t2,0(t1)", 32, "")
MEASURE(m83, "la t1,CachedTable\n", "lw t0,0(t1)\n lw t2,4(t1)", 32, "")
MEASURE(m84, "la t1,CachedTable\n", "lw t0,0(t1)\n add t2,t0,t0", 32, "")
MEASURE(m85, "la t1,Leaf\n", "lw t0,0(t1)", 32, "")

static const Row rows[] = {
  {"empty", m0, 1},
  {"c.nop", m1, 64},
  {"nop", m2, 64},
  {"add", m3, 64},
  {"mul chained", m4, 64},
  {"mul, use", m5, 32},
  {"mulh", m6, 64},
  {"mulhu, use", m7, 32},
  {"lw apart", m8, 32},
  {"lw, use", m9, 32},
  {"lw, nop, use", m10, 32},
  {"lw, 2 nops, use", m11, 32},
  {"lw, nop", m12, 32},
  {"lw, 2 nops", m13, 32},
  {"lw, 3 nops", m14, 32},
  {"lw 32-bit", m15, 64},
  {"lw 32-bit, nop", m16, 32},
  {"lw, use as address", m17, 64},
  {"lbu", m18, 64},
  {"lbu, use", m19, 32},
  {"sw", m20, 64},
  {"sw 32-bit", m21, 64},
  {"sb", m22, 64},
  {"sw, nop", m23, 32},
  {"sw, lw same", m24, 32},
  {"sw, lw other", m25, 32},
  {"lw, sw", m26, 32},
  {"lw, sw its value", m27, 32},
  {"beq not taken", m28, 64},
  {"bne taken, next", m29, 64},
  {"bne taken to aligned", m30, 64},
  {"bne taken to a 32-bit half way", m31, 32},
  {"addi, bnez back 100", m32, 4},
  {"addi, bnez not taken", m33, 32},
  {"lw, beqz not taken", m34, 32},
  {"j", m35, 64},
  {"j aligned", m36, 64},
  {"jal, ret", m37, 32},
  {"jalr, ret", m38, 32},
  {"csrr mpccr", m39, 64},
  {"csrr mstatus", m40, 64},
  {"csrsi mstatus", m41, 64},
  {"csrw mscratch", m42, 64},
  {"fence", m43, 64},
  {"fence.i", m44, 32},
  {"ecall and mret", m45, 16},
  {"divu 0/3", m46, 32},
  {"divu 1/3", m47, 32},
  {"divu 3/3", m48, 32},
  {"divu 16/3", m49, 32},
  {"divu 255/3", m50, 32},
  {"divu 1000/3", m51, 32},
  {"divu 65535/3", m52, 32},
  {"divu 16777215/3", m53, 32},
  {"divu 2147483647/3", m54, 32},
  {"divu 1000/1", m55, 32},
  {"divu 1000/7", m56, 32},
  {"divu 1000/100", m57, 32},
  {"divu 1000/1000", m58, 32},
  {"divu 7/0", m59, 32},
  {"divu 0xffffffff/3", m60, 32},
  {"divu 0xffffffff/0xffff", m61, 32},
  {"div 1000/7", m62, 32},
  {"div -1000/7", m63, 32},
  {"div 1000/-7", m64, 32},
  {"div -1000/-7", m65, 32},
  {"remu 1000/7", m66, 32},
  {"divu, use", m67, 32},
  {"read GPIO_IN", m68, 32},
  {"read SYSTIMER", m69, 32},
  {"read TIMG0", m70, 32},
  {"read INTERRUPT", m71, 32},
  {"read EXTMEM", m72, 32},
  {"read SYSTEM", m73, 32},
  {"read RTC_CNTL", m74, 32},
  {"read RTC fast memory", m75, 32},
  {"read USB_SERIAL_JTAG", m76, 32},
  {"read SENSITIVE", m77, 32},
  {"read GPIO_IN, use", m78, 32},
  {"write GPIO_OUT_W1TC", m79, 32},
  {"write GPIO_OUT_W1TC, 4 nops", m80, 32},
  {"write INTERRUPT", m81, 32},
  {"write RTC_CNTL_STORE1", m82, 32},
  {"lw table in flash", m83, 32},
  {"lw table in flash, use", m84, 32},
  {"lw IRAM", m85, 32},
};

// Code in the flash: 256 cache lines of 32 bytes, half the cache.
static uint32_t __attribute__((noinline, aligned(4096))) FlashCode() {
  uint32_t start, end;
  asm volatile("csrr %0,0x7e2\n j 2f\n .balign 32\n2: .option push\n.option norvc\n .rept 2048\n nop\n .endr\n .option pop\n csrr %1,0x7e2" : "=&r"(start), "=&r"(end));
  return end - start;
}
// 128 jumps, each to the start of the third line from its own.
static uint32_t __attribute__((noinline, aligned(4096))) FlashJumps() {
  uint32_t start, end;
  asm volatile("csrr %0,0x7e2\n j 2f\n .balign 32\n2: .rept 128\n j 1f\n .balign 32\n .skip 64\n1:\n .endr\n csrr %1,0x7e2" : "=&r"(start), "=&r"(end));
  return end - start;
}
static portMUX_TYPE lock = portMUX_INITIALIZER_UNLOCKED;

static uint32_t IRAM_ATTR __attribute__((noinline)) Walk(volatile const uint32_t *from, int words, int step) {
  uint32_t start = ESP.getCycleCount();
  for (int i = 0; words > i; i += step) (void)from[i];
  return ESP.getCycleCount() - start;
}
static uint32_t IRAM_ATTR __attribute__((noinline)) Code(uint32_t (*run)(), bool cold) {
  portENTER_CRITICAL(&lock);
  if (cold) Cache_Invalidate_ICache_All();
  uint32_t cycles = run();
  portEXIT_CRITICAL(&lock);
  return cycles;
}
static uint32_t IRAM_ATTR __attribute__((noinline)) ColdWalk(volatile const uint32_t *from, int words, int step) {
  portENTER_CRITICAL(&lock);
  Cache_Invalidate_ICache_All();
  uint32_t cycles = Walk(from, words, step);
  portEXIT_CRITICAL(&lock);
  return cycles;
}
// Reads COUNT lines a given distance apart, in turn, six times; the cycles of each round.
static void IRAM_ATTR __attribute__((noinline)) Rounds(volatile const uint32_t *from, int count, int words, uint32_t *cycles) {
  portENTER_CRITICAL(&lock);
  Cache_Invalidate_ICache_All();
  for (int round = 0; 6 > round; ++round) cycles[round] = Walk(from, count * words, words);
  portEXIT_CRITICAL(&lock);
}
// The cycles of one read of a line that is not in the cache, and then of its other words.
static void IRAM_ATTR __attribute__((noinline)) OneLine(volatile const uint32_t *from, int first, uint32_t *cycles) {
  portENTER_CRITICAL(&lock);
  Cache_Invalidate_ICache_All();
  (void)from[1024];
  for (int i = 0; 8 > i; ++i) {
    uint32_t start = ESP.getCycleCount();
    (void)from[(first + i) & 7];
    cycles[i] = ESP.getCycleCount() - start;
  }
  portEXIT_CRITICAL(&lock);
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
  Serial.printf("CPU %lu MHz, SPI_MEM_CTRL %08lx, SPI_MEM_CLOCK %08lx, SPI_MEM_USER %08lx, SPI_MEM_USER1 %08lx, SPI_MEM_USER2 %08lx, ICACHE_CTRL %08lx\n", (unsigned long)getCpuFrequencyMhz(),
                (unsigned long)REG_READ(SPI_MEM_CTRL_REG(0)), (unsigned long)REG_READ(SPI_MEM_CLOCK_REG(0)), (unsigned long)REG_READ(SPI_MEM_USER_REG(0)), (unsigned long)REG_READ(SPI_MEM_USER1_REG(0)),
                (unsigned long)REG_READ(SPI_MEM_USER2_REG(0)), (unsigned long)REG_READ(0x600C4000));
  uint32_t cold = Code(FlashCode, true), warm = Code(FlashCode, false);
  Serial.printf("code in flash, 2048 nops: cold %lu, warm %lu\n", (unsigned long)cold, (unsigned long)warm);
  cold = Code(FlashJumps, true), warm = Code(FlashJumps, false);
  Serial.printf("code in flash, 128 jumps over 2 lines: cold %lu, warm %lu\n", (unsigned long)cold, (unsigned long)warm);
  cold = ColdWalk(CachedTable, 2048, 1);
  warm = Walk(CachedTable, 2048, 1);
  Serial.printf("flash, 2048 words in order: cold %lu, warm %lu\n", (unsigned long)cold, (unsigned long)warm);
  Serial.printf("flash, 16384 words in order: %lu\n", (unsigned long)ColdWalk(CachedTable, 16384, 1));
  for (int step : {8, 16, 24, 32, 64}) Serial.printf("flash, a word of each %d bytes: cold %lu for 128\n", 4 * step, (unsigned long)ColdWalk(CachedTable, 128 * step, step));
  for (int count : {4, 7, 8, 9, 10, 12, 16}) {
    uint32_t cycles[6];
    Rounds(CachedTable, count, 512, cycles);
    Serial.printf("flash, %d lines 2 KB apart, six rounds:", count);
    for (uint32_t c : cycles) Serial.printf(" %lu", (unsigned long)c);
    Serial.println();
  }
  for (int first : {0, 3, 7}) {
    uint32_t cycles[8];
    OneLine(CachedTable, first, cycles);
    Serial.printf("flash, one line from its word %d:", first);
    for (uint32_t c : cycles) Serial.printf(" %lu", (unsigned long)c);
    Serial.println();
  }
  Serial.println("end");
}
