// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// How an ESP32-C6's core predicts branches, by the cycles of loops and of single branches from internal memory. Each line gives
// the cycles of eight runs one after another, the first after a FENCE.I, less those of an empty measurement.
#include <Arduino.h>

asm(".section .iram1.leaf,\"ax\"\n.balign 4\n.global Leaf\nLeaf: ret\n.text");
typedef uint32_t (*Measurement)();
struct Row { const char *name; Measurement run; };

#define MEASURE(NAME, SETUP, BODY) \
  static uint32_t IRAM_ATTR __attribute__((noinline)) NAME() { \
    uint32_t start, end; \
    asm volatile(".option push\n .option norvc\n li a5,1\n li a4,0\n" SETUP " fence\n j 9f\n .balign 16\n9: csrr %0,0x7e2\n" BODY "\n csrr %1,0x7e2\n .option pop" \
      : "=&r"(start), "=&r"(end) : : "a4", "a5", "t0", "t1", "t2", "t3", "t4", "t5", "t6", "ra", "memory"); \
    return end - start; }

MEASURE(empty, "", "")
MEASURE(loop1, "li t0,1\n", "1: addi t0,t0,-1\n bnez t0,1b")
MEASURE(loop2, "li t0,2\n", "1: addi t0,t0,-1\n bnez t0,1b")
MEASURE(loop3, "li t0,3\n", "1: addi t0,t0,-1\n bnez t0,1b")
MEASURE(loop4, "li t0,4\n", "1: addi t0,t0,-1\n bnez t0,1b")
MEASURE(loop8, "li t0,8\n", "1: addi t0,t0,-1\n bnez t0,1b")
MEASURE(loop100, "li t0,100\n", "1: addi t0,t0,-1\n bnez t0,1b")
MEASURE(loop4long, "li t0,4\n", "1: addi t0,t0,-1\n nop\n nop\n nop\n nop\n bnez t0,1b")
MEASURE(nested, "li t1,10\n", "2: li t0,10\n1: addi t0,t0,-1\n bnez t0,1b\n addi t1,t1,-1\n bnez t1,2b")
MEASURE(forwardTaken, "li t0,20\n", "1: beqz a4,2f\n nop\n2: addi t0,t0,-1\n bnez t0,1b")
MEASURE(forwardNotTaken, "li t0,20\n", "1: bnez a4,2f\n nop\n2: addi t0,t0,-1\n bnez t0,1b")
MEASURE(forwardAlternate, "li t0,20\n", "1: andi t1,t0,1\n beqz t1,2f\n nop\n2: addi t0,t0,-1\n bnez t0,1b")
MEASURE(forwardFourth, "li t0,20\n", "1: andi t1,t0,3\n beqz t1,2f\n nop\n2: addi t0,t0,-1\n bnez t0,1b")
MEASURE(backwardNotTaken, "li t0,20\n", "j 1f\n3: nop\n1: bnez a4,3b\n nop\n2: addi t0,t0,-1\n bnez t0,1b")
MEASURE(onceBackward, "", ".rept 32\n j 2f\n1: j 3f\n2: beqz a4,1b\n3:\n .endr")
MEASURE(onceForward, "", ".rept 32\n beqz a4,1f\n nop\n1:\n .endr")
MEASURE(onceBackwardNotTaken, "", ".rept 32\n1: bnez a4,1b\n .endr")
MEASURE(sixteenApart, "li t0,20\n", "1: beqz a4,2f\n .skip 60\n2: beqz a4,3f\n .skip 60\n3: addi t0,t0,-1\n bnez t0,1b")
MEASURE(jumps, "", ".rept 32\n j 1f\n nop\n1:\n .endr")
MEASURE(calls, "", ".rept 32\n jal ra,Leaf\n .endr")
MEASURE(callsBesideRa, "la t1,Leaf\n", ".rept 32\n jalr ra,0(t1)\n .endr")
MEASURE(indirect, "la t1,2f\n li t0,20\n", "1: jr t1\n nop\n2: addi t0,t0,-1\n bnez t0,1b")
// Targets that are 32-bit instructions 2 bytes past a multiple of 4.
#define HALF ".balign 4\n .option push\n .option rvc\n c.nop\n .option pop\n"
MEASURE(loopHalf, "li t0,100\n", HALF "1: addi t0,t0,-1\n bnez t0,1b")
MEASURE(jumpHalf, "li t0,100\n", "1: addi t0,t0,-1\n j 2f\n" HALF "2: nop\n bnez t0,1b")
MEASURE(jumpWhole, "li t0,100\n", "1: addi t0,t0,-1\n j 2f\n .balign 4\n nop\n2: nop\n bnez t0,1b")
MEASURE(registerHalf, "la t1,2f\n li t0,100\n", "1: addi t0,t0,-1\n jr t1\n" HALF "2: nop\n bnez t0,1b")
MEASURE(branchHalf, "li t0,100\n", "1: addi t0,t0,-1\n beqz a4,2f\n" HALF "2: nop\n bnez t0,1b")
MEASURE(jumpHalfTwice, "li t0,100\n", "1: addi t0,t0,-1\n j 2f\n" HALF "2: nop\n nop\n nop\n bnez t0,1b")

// How many jumps the core remembers: so many jumps, 8 bytes apart, each run.
MEASURE(jumps1x8, "", ".rept 1\n j 1f\n .skip 4\n1:\n .endr")
MEASURE(jumps2x8, "", ".rept 2\n j 1f\n .skip 4\n1:\n .endr")
MEASURE(jumps3x8, "", ".rept 3\n j 1f\n .skip 4\n1:\n .endr")
MEASURE(jumps4x8, "", ".rept 4\n j 1f\n .skip 4\n1:\n .endr")
MEASURE(jumps8x8, "", ".rept 8\n j 1f\n .skip 4\n1:\n .endr")
MEASURE(calls4, "", ".rept 4\n jal ra,Leaf\n .endr")
MEASURE(calls1, "", "jal ra,Leaf")
MEASURE(notTaken1, "", "j 1f\n3: nop\n1: bnez a4,3b")
MEASURE(notTaken4, "", ".rept 4\n j 1f\n3: nop\n1: bnez a4,3b\n .endr")
MEASURE(taken1, "", "j 2f\n1: j 3f\n2: beqz a4,1b\n3:")
MEASURE(forward4, "", ".rept 4\n beqz a4,1f\n nop\n1:\n .endr")

// The same in a loop, whose own branch is one more.
MEASURE(loopJumps1, "li t0,100\n", "1: .rept 1\n j 2f\n nop\n2:\n .endr\n addi t0,t0,-1\n bnez t0,1b")
MEASURE(loopJumps2, "li t0,100\n", "1: .rept 2\n j 2f\n nop\n2:\n .endr\n addi t0,t0,-1\n bnez t0,1b")
MEASURE(loopJumps3, "li t0,100\n", "1: .rept 3\n j 2f\n nop\n2:\n .endr\n addi t0,t0,-1\n bnez t0,1b")
MEASURE(loopJumps4, "li t0,100\n", "1: .rept 4\n j 2f\n nop\n2:\n .endr\n addi t0,t0,-1\n bnez t0,1b")
MEASURE(loopJumps5, "li t0,100\n", "1: .rept 5\n j 2f\n nop\n2:\n .endr\n addi t0,t0,-1\n bnez t0,1b")
MEASURE(loopJumps6, "li t0,100\n", "1: .rept 6\n j 2f\n nop\n2:\n .endr\n addi t0,t0,-1\n bnez t0,1b")
MEASURE(loopJumps8, "li t0,100\n", "1: .rept 8\n j 2f\n nop\n2:\n .endr\n addi t0,t0,-1\n bnez t0,1b")
MEASURE(loopJumps16, "li t0,100\n", "1: .rept 16\n j 2f\n nop\n2:\n .endr\n addi t0,t0,-1\n bnez t0,1b")
MEASURE(loopCalls1, "li t0,100\n", "1: jal ra,Leaf\n addi t0,t0,-1\n bnez t0,1b")
MEASURE(loopCalls3, "li t0,100\n", "1: .rept 3\n jal ra,Leaf\n .endr\n addi t0,t0,-1\n bnez t0,1b")

static const Row rows[] = {{"empty", empty}, {"loop of 1", loop1}, {"loop of 2", loop2}, {"loop of 3", loop3}, {"loop of 4", loop4}, {"loop of 8", loop8},
  {"loop of 100", loop100}, {"loop of 4, 6 instructions", loop4long}, {"loop of 10 in a loop of 10", nested}, {"20 times: a forward branch taken", forwardTaken},
  {"20 times: a forward branch not taken", forwardNotTaken}, {"20 times: a forward branch taken every second time", forwardAlternate},
  {"20 times: a forward branch taken every fourth time", forwardFourth}, {"20 times: a backward branch not taken", backwardNotTaken},
  {"32 backward branches taken", onceBackward}, {"32 forward branches taken", onceForward}, {"32 backward branches not taken", onceBackwardNotTaken},
  {"20 times: two forward branches taken, 64 bytes apart", sixteenApart}, {"32 jumps", jumps}, {"32 calls and returns", calls},
  {"32 calls by register and returns", callsBesideRa}, {"20 times: a jump by register", indirect},
  {"loop of 100 to a 32-bit half way", loopHalf}, {"100 times: a jump to a 32-bit half way", jumpHalf}, {"100 times: a jump to a whole one", jumpWhole},
  {"100 times: a jump by register to a 32-bit half way", registerHalf}, {"100 times: a forward branch to a 32-bit half way", branchHalf},
  {"100 times: a jump to a 32-bit half way and three", jumpHalfTwice},
  {"1 jumps, 8 bytes apart", jumps1x8},
  {"2 jumps, 8 bytes apart", jumps2x8},
  {"3 jumps, 8 bytes apart", jumps3x8},
  {"4 jumps, 8 bytes apart", jumps4x8},
  {"8 jumps, 8 bytes apart", jumps8x8},
  {"4 calls and returns", calls4}, {"a call and return", calls1}, {"a backward branch not taken, after a jump", notTaken1}, {"4 backward branches not taken, after jumps", notTaken4},
  {"a jump, a backward branch taken, and a jump", taken1}, {"4 forward branches taken", forward4},
  {"100 times: 1 jumps", loopJumps1},
  {"100 times: 2 jumps", loopJumps2},
  {"100 times: 3 jumps", loopJumps3},
  {"100 times: 4 jumps", loopJumps4},
  {"100 times: 5 jumps", loopJumps5},
  {"100 times: 6 jumps", loopJumps6},
  {"100 times: 8 jumps", loopJumps8},
  {"100 times: 16 jumps", loopJumps16},
  {"100 times: a call and return", loopCalls1}, {"100 times: 3 calls and returns", loopCalls3},};
static portMUX_TYPE lock = portMUX_INITIALIZER_UNLOCKED;

static void IRAM_ATTR __attribute__((noinline)) Eight(Measurement run, uint32_t *cycles) {
  portENTER_CRITICAL(&lock);
  asm volatile("fence.i");
  for (int i = 0; 8 > i; ++i) cycles[i] = run();
  portEXIT_CRITICAL(&lock);
}

void setup() { Serial.begin(115200); }

void loop() {
  delay(2000);
  Serial.println("InstructionTimes");
  for (const Row &row : rows) {
    uint32_t cycles[8];
    Eight(row.run, cycles);
    Serial.printf("%s:", row.name);
    for (uint32_t c : cycles) Serial.printf(" %ld", (long)c - (&row == rows ? 0 : 1));
    Serial.println();
    delay(3);
  }
  Serial.println("end");
}
