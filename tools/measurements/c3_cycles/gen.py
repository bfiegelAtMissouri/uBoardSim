# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
#
# Writes InstructionTimes.ino: python3 gen.py InstructionTimes/InstructionTimes.ino
import sys
# name, setup, body, repeats. %2 is memory, %3 is 5, and %4 is 3.
T=[("empty","","",1),
("c.nop","","c.nop",64),("nop","",".option push\\n.option norvc\\n nop\\n.option pop",64),("add","",".option push\\n.option norvc\\n add %3,%3,%4\\n.option pop",64),
("mul chained","","mul %3,%3,%4",64),("mul, use","","mul t0,%3,%4\\n add %3,t0,%4",32),("mulh","","mulh t0,%3,%4",64),("mulhu, use","","mulhu t0,%3,%4\\n add %3,t0,%4",32),
("lw apart","","lw t0,0(%2)\\n lw t1,4(%2)",32),("lw, use","","lw t0,0(%2)\\n add t1,t0,t0",32),("lw, nop, use","","lw t0,0(%2)\\n nop\\n add t1,t0,t0",32),
("lw, 2 nops, use","","lw t0,0(%2)\\n nop\\n nop\\n add t1,t0,t0",32),("lw, nop","","lw t0,0(%2)\\n nop",32),("lw, 2 nops","","lw t0,0(%2)\\n nop\\n nop",32),("lw, 3 nops","","lw t0,0(%2)\\n nop\\n nop\\n nop",32),
("lw 32-bit","",".option push\\n.option norvc\\n lw t0,0(%2)\\n.option pop",64),("lw 32-bit, nop","",".option push\\n.option norvc\\n lw t0,0(%2)\\n nop\\n.option pop",32),
("lw, use as address","sw %2,0(%2)\\n mv t0,%2\\n","lw t0,0(t0)",64),("lbu","","lbu t0,1(%2)",64),("lbu, use","","lbu t0,1(%2)\\n add t1,t0,t0",32),
("sw","","sw %4,0(%2)",64),("sw 32-bit","",".option push\\n.option norvc\\n sw %4,0(%2)\\n.option pop",64),("sb","","sb %4,1(%2)",64),("sw, nop","","sw %4,0(%2)\\n nop",32),("sw, lw same","","sw %4,0(%2)\\n lw t0,0(%2)",32),("sw, lw other","","sw %4,0(%2)\\n lw t0,8(%2)",32),
("lw, sw","","lw t0,0(%2)\\n sw %4,8(%2)",32),("lw, sw its value","","lw t0,0(%2)\\n sw t0,8(%2)",32),
("beq not taken","li t0,1\\n","beqz t0,1f\\n1:",64),("bne taken, next","li t0,1\\n","bnez t0,1f\\n1:",64),("bne taken to aligned","li t0,1\\n","bnez t0,1f\\n nop\\n.balign 4\\n1:",64),
("bne taken to a 32-bit half way","li t0,1\\n",".balign 4\\n c.bnez a5,1f\\n1: .option push\\n.option norvc\\n nop\\n.option pop\\n c.nop",32),
("addi, bnez back 100","li t0,100\\n","1: addi t0,t0,-1\\n bnez t0,1b\\n li t0,100",4),("addi, bnez not taken","li t0,0\\n","addi t1,t0,0\\n bnez t1,1f\\n1:",32),
("lw, beqz not taken","sw %4,0(%2)\\n","lw t0,0(%2)\\n beqz t0,1f\\n1:",32),
("j","","j 1f\\n1:",64),("j aligned","","j 1f\\n.balign 4\\n1:",64),("jal, ret","","jal t0,Leaf",32),("jalr, ret","la t1,Leaf\\n","jalr t0,0(t1)",32),
("csrr mpccr","","csrr t0,0x7e2",64),("csrr mstatus","","csrr t0,mstatus",64),("csrsi mstatus","","csrsi mstatus,0",64),("csrw mscratch","csrr t1,mscratch\\n","csrw mscratch,t1",64),("fence","","fence",64),("fence.i","","fence.i",32),
("ecall and mret","csrr t3,mtvec\\n la t4,Trap\\n csrw mtvec,t4\\n csrr t5,mepc\\n csrr t6,mstatus\\n","ecall",16,"csrw mtvec,t3\\n csrw mepc,t5\\n csrw mstatus,t6\\n"),
]
for a,b in [(0,3),(1,3),(3,3),(16,3),(255,3),(1000,3),(65535,3),(16777215,3),(2147483647,3),(1000,1),(1000,7),(1000,100),(1000,1000),(7,0)]:
    T.append((f"divu {a}/{b}",f"li t1,{a}\\n li t2,{b}\\n","divu t0,t1,t2",32))
T+=[("divu 0xffffffff/3","li t1,-1\\n li t2,3\\n","divu t0,t1,t2",32),("divu 0xffffffff/0xffff","li t1,-1\\n li t2,65535\\n","divu t0,t1,t2",32),
("div 1000/7","li t1,1000\\n li t2,7\\n","div t0,t1,t2",32),("div -1000/7","li t1,-1000\\n li t2,7\\n","div t0,t1,t2",32),("div 1000/-7","li t1,1000\\n li t2,-7\\n","div t0,t1,t2",32),("div -1000/-7","li t1,-1000\\n li t2,-7\\n","div t0,t1,t2",32),
("remu 1000/7","li t1,1000\\n li t2,7\\n","remu t0,t1,t2",32),("divu, use","li t1,1000\\n li t2,7\\n","divu t0,t1,t2\\n add t4,t0,t0",32)]
for name,address in [("GPIO_IN",0x6000403C),("SYSTIMER",0x60023000),("TIMG0",0x6001F000),("INTERRUPT",0x600C2100),("EXTMEM",0x600C4000),("SYSTEM",0x600C0060),("RTC_CNTL",0x60008050),("RTC fast memory",0x50001F00),("USB_SERIAL_JTAG",0x60043014),("SENSITIVE",0x600C1000)]:
    T.append((f"read {name}",f"li t1,{address:#x}\\n","lw t0,0(t1)",32))
T+=[("read GPIO_IN, use","li t1,0x6000403C\\n","lw t0,0(t1)\\n add t2,t0,t0",32),("write GPIO_OUT_W1TC","li t1,0x6000400C\\n","sw zero,0(t1)",32),("write GPIO_OUT_W1TC, 4 nops","li t1,0x6000400C\\n","sw zero,0(t1)\\n nop\\n nop\\n nop\\n nop",32),("write INTERRUPT","li t1,0x600C2194\\n lw t2,0(t1)\\n","sw t2,0(t1)",32),("write RTC_CNTL_STORE1","li t1,0x60008054\\n lw t2,0(t1)\\n","sw t2,0(t1)",32),
("lw table in flash","la t1,CachedTable\\n","lw t0,0(t1)\\n lw t2,4(t1)",32),("lw table in flash, use","la t1,CachedTable\\n","lw t0,0(t1)\\n add t2,t0,t0",32),("lw IRAM","la t1,Leaf\\n","lw t0,0(t1)",32)]
out='''// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// The cycles an ESP32-C3's instructions take from internal memory, by the cycle counter, and the time of cache misses in the
// flash. Each line gives the cycles of all the repeats less those of an empty measurement.
#include <esp_heap_caps.h>
#include <soc/spi_mem_reg.h>
extern "C" void Cache_Invalidate_ICache_All(void);

asm(".section .iram1.leaves,\\"ax\\"\\n.balign 4\\n.global Leaf\\nLeaf: jr t0\\n.balign 256\\n.global Trap\\nTrap: csrr t2,mepc\\n addi t2,t2,4\\n csrw mepc,t2\\n mret\\n.text");

// 64 KB of the flash: four times the cache.
extern "C" { extern const uint32_t CachedTable[16384]; const uint32_t __attribute__((aligned(4096))) CachedTable[16384] = {1, 2, 3}; }

typedef uint32_t (*Measurement)(uint32_t *memory);
struct Row { const char *name; Measurement run; int repeats; };
static uint32_t DRAM_ATTR memory[16];

#define MEASURE(NAME, SETUP, BODY, REPEATS, END) \\
  static uint32_t IRAM_ATTR __attribute__((noinline)) NAME(uint32_t *p) { \\
    uint32_t start, end, x = 5, y = 3; \\
    asm volatile("li a5,1\\n" SETUP " fence\\n j 9f\\n .balign 16\\n9: csrr %0,0x7e2\\n .rept " #REPEATS "\\n" BODY "\\n .endr\\n csrr %1,0x7e2\\n" END \\
      : "=&r"(start), "=&r"(end), "+r"(p), "+r"(x), "+r"(y) : : "a5", "t0", "t1", "t2", "t3", "t4", "t5", "t6", "memory"); \\
    return end - start; }

'''
for i,t in enumerate(T): out+=f'MEASURE(m{i}, "{t[1]}", "{t[2]}", {t[3]}, "{t[4] if 4<len(t) else ""}")\n'
out+='\nstatic const Row rows[] = {\n'+''.join(f'  {{"{t[0]}", m{i}, {t[3]}}},\n' for i,t in enumerate(T))+'};\n'
out+='''
// Code in the flash: 256 cache lines of 32 bytes, half the cache.
static uint32_t __attribute__((noinline, aligned(4096))) FlashCode() {
  uint32_t start, end;
  asm volatile("csrr %0,0x7e2\\n j 2f\\n .balign 32\\n2: .option push\\n.option norvc\\n .rept 2048\\n nop\\n .endr\\n .option pop\\n csrr %1,0x7e2" : "=&r"(start), "=&r"(end));
  return end - start;
}
// 128 jumps, each to the start of the third line from its own.
static uint32_t __attribute__((noinline, aligned(4096))) FlashJumps() {
  uint32_t start, end;
  asm volatile("csrr %0,0x7e2\\n j 2f\\n .balign 32\\n2: .rept 128\\n j 1f\\n .balign 32\\n .skip 64\\n1:\\n .endr\\n csrr %1,0x7e2" : "=&r"(start), "=&r"(end));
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
    Serial.printf("%s: %lu for %d\\n", row.name, (unsigned long)(&row == rows ? least : least - empty), row.repeats);
    delay(3);
  }
  Serial.printf("CPU %lu MHz, SPI_MEM_CTRL %08lx, SPI_MEM_CLOCK %08lx, SPI_MEM_USER %08lx, SPI_MEM_USER1 %08lx, SPI_MEM_USER2 %08lx, ICACHE_CTRL %08lx\\n", (unsigned long)getCpuFrequencyMhz(),
                (unsigned long)REG_READ(SPI_MEM_CTRL_REG(0)), (unsigned long)REG_READ(SPI_MEM_CLOCK_REG(0)), (unsigned long)REG_READ(SPI_MEM_USER_REG(0)), (unsigned long)REG_READ(SPI_MEM_USER1_REG(0)),
                (unsigned long)REG_READ(SPI_MEM_USER2_REG(0)), (unsigned long)REG_READ(0x600C4000));
  uint32_t cold = Code(FlashCode, true), warm = Code(FlashCode, false);
  Serial.printf("code in flash, 2048 nops: cold %lu, warm %lu\\n", (unsigned long)cold, (unsigned long)warm);
  cold = Code(FlashJumps, true), warm = Code(FlashJumps, false);
  Serial.printf("code in flash, 128 jumps over 2 lines: cold %lu, warm %lu\\n", (unsigned long)cold, (unsigned long)warm);
  cold = ColdWalk(CachedTable, 2048, 1);
  warm = Walk(CachedTable, 2048, 1);
  Serial.printf("flash, 2048 words in order: cold %lu, warm %lu\\n", (unsigned long)cold, (unsigned long)warm);
  Serial.printf("flash, 16384 words in order: %lu\\n", (unsigned long)ColdWalk(CachedTable, 16384, 1));
  for (int step : {8, 16, 24, 32, 64}) Serial.printf("flash, a word of each %d bytes: cold %lu for 128\\n", 4 * step, (unsigned long)ColdWalk(CachedTable, 128 * step, step));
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
'''
open(sys.argv[1],'w').write(out)
