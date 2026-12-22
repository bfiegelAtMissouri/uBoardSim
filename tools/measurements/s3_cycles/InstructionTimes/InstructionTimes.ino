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

extern "C" { extern const uint32_t CachedTable[4096]; const uint32_t __attribute__((aligned(32))) CachedTable[4096] = {1, 2, 3}; }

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
MEASURE(m76, "", "l32i.n a8,%2,0\n s32i.n a8,%2,8", 32)
MEASURE(m77, "", "l32i.n a8,%2,0\n beqz a8,1f\n1:", 32)
MEASURE(m78, "s32i %2,%2,0\n", "l32i.n a8,%2,0\n s32i.n %4,a8,8", 32)
MEASURE(m79, "movi a8,0\n", "addi.n a9,a8,0\n bnez a9,1f\n1:", 32)
MEASURE(m80, "", "ssl %4\n l32i.n a8,%2,0", 32)
MEASURE(m81, "", "mov.n a9,%2\n l32i.n a8,a9,0", 32)
MEASURE(m82, "", "mull a8,%3,%4\n s32i.n a8,%2,0", 32)
MEASURE(m83, "", "mul16u a8,%3,%4\n _add %3,a8,%4", 32)
MEASURE(m84, "", "muluh a8,%3,%4\n _add %3,a8,%4", 32)
MEASURE(m85, "", "mull a8,%3,%4\n mull a9,a8,%4", 32)
MEASURE(m86, "movi a10,1000\n movi a11,3\n", "quou a8,a10,a11\n add.n a9,a8,a8", 32)
MEASURE(m87, "movi a10,1000\n movi a11,3\n", "remu a8,a10,a11\n add.n a9,a8,a8", 32)
MEASURE(m88, "", "movi a8,0x12345678\n _nop\n _nop\n _nop", 16)
MEASURE(m89, "", "movi a8,0x12345678\n nop.n\n nop.n", 32)
MEASURE(m90, "", "movi a8,0x12345678\n nop.n\n nop.n\n nop.n\n nop.n", 32)
MEASURE(m91, "", "movi a8,0x12345678\n add.n a9,a8,a8\n nop.n", 32)
MEASURE(m92, "", "moveqz.s f2,f1,%4", 64)
MEASURE(m93, "", "mov.s f2,f1\n add.s f3,f2,f1", 32)
MEASURE(m94, "", "abs.s f2,f1\n add.s f3,f2,f1", 32)
MEASURE(m95, "", "add.s f2,f0,f1\n mov.s f3,f2", 32)
MEASURE(m96, "", "add.s f2,f0,f1\n olt.s b0,f2,f1", 32)
MEASURE(m97, "", "add.s f2,f0,f1\n trunc.s a8,f2,0", 32)
MEASURE(m98, "", "madd.s f0,f1,f1", 32)
MEASURE(m99, "", "madd.s f0,f0,f1", 32)
MEASURE(m100, "", "add.s f0,f2,f1\n madd.s f0,f2,f1", 32)
MEASURE(m101, "", "wfr f2,%4\n add.s f3,f2,f1", 32)
MEASURE(m102, "", "float.s f2,%4,0\n nop.n\n nop.n\n add.s f3,f2,f1", 32)
MEASURE(m103, "", "trunc.s a8,f1,0\n nop.n\n add.n a9,a8,a8", 32)
MEASURE(m104, "", "olt.s b0,f0,f1\n movf a8,%3,b0", 32)
MEASURE(m105, "", "divn.s f2,f1,f0", 32)
MEASURE(m106, "", "maddn.s f0,f1,f1", 32)
MEASURE(m107, "", "s32i.n %4,%2,0\n memw\n l32i.n a8,%2,0", 32)
MEASURE(m108, "", "s32i.n %4,%2,0\n nop.n\n nop.n\n nop.n\n nop.n\n memw", 32)
MEASURE(m109, "", "l32ai a8,%2,0", 32)
MEASURE(m110, "", "s32ri %4,%2,0", 32)
MEASURE(m111, "", "esync", 32)
MEASURE(m112, "", "dsync", 32)
MEASURE(m113, "", "extw", 32)
MEASURE(m114, "rsr a8,ps\n", "wsr a8,ps\n rsync", 32)
MEASURE(m115, "", "call4 LeafWindowed", 32)
MEASURE(m116, "", "call12 LeafWindowed", 32)
MEASURE(m117, "", "movi a8,1f\n jx a8\n .align 4\n1:", 16)
MEASURE(m118, "movi a8,1\n", "bnez a8,1f\n _nop\n _nop\n _nop\n1:", 32)
MEASURE(m119, "movi a8,100\n", "loop a8,1f\n _nop\n1:", 4)
MEASURE(m120, "movi a8,100\n", "loop a8,1f\n nop.n\n _nop\n _nop\n1:", 4)
MEASURE(m121, "movi a10,CachedTable\n", "l32i.n a8,a10,0\n l32i.n a9,a10,4", 32)
MEASURE(m122, "movi a10,CachedTable\n", "l32i.n a8,a10,0\n add.n a9,a8,a8", 32)
MEASURE(m123, "movi a10,CachedTable\n", "l32i.n a8,a10,0\n nop.n\n add.n a9,a8,a8", 32)
MEASURE(m124, "movi a10,CachedTable\n", "l32i.n a8,a10,0\n nop.n\n nop.n\n nop.n\n add.n a9,a8,a8", 32)
MEASURE(m125, "movi a10,CachedTable\n", "l8ui a8,a10,1", 32)
MEASURE(m126, "movi a10,LeafWindowed\n", "l32i.n a8,a10,0", 32)
MEASURE(m127, "movi a10,LeafWindowed\n", "l32i.n a8,a10,0\n add.n a9,a8,a8", 32)
MEASURE(m128, "movi a10,0\n movi a11,3\n", "quou a8,a10,a11", 32)
MEASURE(m129, "movi a10,1\n movi a11,3\n", "quou a8,a10,a11", 32)
MEASURE(m130, "movi a10,3\n movi a11,3\n", "quou a8,a10,a11", 32)
MEASURE(m131, "movi a10,16\n movi a11,3\n", "quou a8,a10,a11", 32)
MEASURE(m132, "movi a10,255\n movi a11,3\n", "quou a8,a10,a11", 32)
MEASURE(m133, "movi a10,65535\n movi a11,3\n", "quou a8,a10,a11", 32)
MEASURE(m134, "movi a10,16777215\n movi a11,3\n", "quou a8,a10,a11", 32)
MEASURE(m135, "movi a10,4294967295\n movi a11,3\n", "quou a8,a10,a11", 32)
MEASURE(m136, "movi a10,4294967295\n movi a11,1\n", "quou a8,a10,a11", 32)
MEASURE(m137, "movi a10,4294967295\n movi a11,65535\n", "quou a8,a10,a11", 32)
MEASURE(m138, "movi a10,4294967295\n movi a11,2147483647\n", "quou a8,a10,a11", 32)
MEASURE(m139, "movi a10,1000\n movi a11,1000\n", "quou a8,a10,a11", 32)
MEASURE(m140, "movi a10,1000\n movi a11,7\n", "quou a8,a10,a11", 32)
MEASURE(m141, "movi a10,1000\n movi a11,100\n", "quou a8,a10,a11", 32)
MEASURE(m142, "movi a10,1000\n movi a11,7\n", "quos a8,a10,a11", 32)
MEASURE(m143, "movi a10,-1000\n movi a11,7\n", "quos a8,a10,a11", 32)
MEASURE(m144, "movi a10,1000\n movi a11,-7\n", "quos a8,a10,a11", 32)
MEASURE(m145, "movi a10,-1000\n movi a11,-7\n", "quos a8,a10,a11", 32)
MEASURE(m146, "movi a10,0x6000403C\n movi a11,0\n", "l32i a8,a10,0", 32)
MEASURE(m147, "movi a10,0x6000400C\n movi a11,0\n", "s32i a11,a10,0", 32)
MEASURE(m148, "movi a10,0x6000400C\n movi a11,0\n", "memw\n s32i a11,a10,0", 32)
MEASURE(m149, "movi a10,0x60023000\n movi a11,0\n", "l32i a8,a10,0", 32)
MEASURE(m150, "movi a10,0x60008010\n movi a11,0\n", "l32i a8,a10,0", 32)
MEASURE(m151, "movi a10,0x6000001C\n movi a11,0\n", "l32i a8,a10,0", 32)
MEASURE(m152, "movi a10,0x600C0060\n movi a11,0\n", "l32i a8,a10,0", 32)
MEASURE(m153, "movi a10,0x600FE010\n movi a11,0\n", "l32i a8,a10,0", 32)
MEASURE(m154, "movi a10,0x50000010\n movi a11,0\n", "l32i a8,a10,0", 32)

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
  {"l32i, s32i its value", m76, 32},
  {"l32i, beqz", m77, 32},
  {"l32i, s32i at it", m78, 32},
  {"addi, bnez not taken", m79, 32},
  {"ssl, l32i", m80, 32},
  {"addi, l32i at it", m81, 32},
  {"mull, s32i its value", m82, 32},
  {"mul16u, use", m83, 32},
  {"muluh, use", m84, 32},
  {"mull, mull", m85, 32},
  {"quou, use", m86, 32},
  {"remu, use", m87, 32},
  {"l32r, 3 nops", m88, 16},
  {"l32r, 2 narrow", m89, 32},
  {"l32r, 4 narrow", m90, 32},
  {"l32r, use", m91, 32},
  {"moveqz.s", m92, 64},
  {"mov.s, use", m93, 32},
  {"abs.s, use", m94, 32},
  {"add.s, mov.s", m95, 32},
  {"add.s, olt.s", m96, 32},
  {"add.s, trunc.s", m97, 32},
  {"madd.s accumulator only", m98, 32},
  {"madd.s its product", m99, 32},
  {"add.s, madd.s accumulator", m100, 32},
  {"wfr, use", m101, 32},
  {"float.s 2 nops use", m102, 32},
  {"trunc.s, nop, use", m103, 32},
  {"olt.s, movf", m104, 32},
  {"divn.s", m105, 32},
  {"maddn.s chained", m106, 32},
  {"s32i, memw, l32i", m107, 32},
  {"s32i, 4 nops, memw", m108, 32},
  {"l32ai", m109, 32},
  {"s32ri", m110, 32},
  {"esync", m111, 32},
  {"dsync", m112, 32},
  {"extw", m113, 32},
  {"wsr ps", m114, 32},
  {"call4, entry, retw", m115, 32},
  {"call12, entry, retw", m116, 32},
  {"jx", m117, 16},
  {"branch 2 past a nop", m118, 32},
  {"loop of 1, 100 times", m119, 4},
  {"loop of 8 bytes, 100 times", m120, 4},
  {"flash hit, l32i apart", m121, 32},
  {"flash hit, use", m122, 32},
  {"flash hit, nop, use", m123, 32},
  {"flash hit, 3 nops, use", m124, 32},
  {"flash hit, l8ui", m125, 32},
  {"IRAM as data, l32i", m126, 32},
  {"IRAM as data, use", m127, 32},
  {"quou 0x0 by 0x3", m128, 32},
  {"quou 0x1 by 0x3", m129, 32},
  {"quou 0x3 by 0x3", m130, 32},
  {"quou 0x10 by 0x3", m131, 32},
  {"quou 0xff by 0x3", m132, 32},
  {"quou 0xffff by 0x3", m133, 32},
  {"quou 0xffffff by 0x3", m134, 32},
  {"quou 0xffffffff by 0x3", m135, 32},
  {"quou 0xffffffff by 0x1", m136, 32},
  {"quou 0xffffffff by 0xffff", m137, 32},
  {"quou 0xffffffff by 0x7fffffff", m138, 32},
  {"quou 0x3e8 by 0x3e8", m139, 32},
  {"quou 0x3e8 by 0x7", m140, 32},
  {"quou 0x3e8 by 0x64", m141, 32},
  {"quos 1000 by 7", m142, 32},
  {"quos -1000 by 7", m143, 32},
  {"quos 1000 by -7", m144, 32},
  {"quos -1000 by -7", m145, 32},
  {"GPIO_IN read", m146, 32},
  {"GPIO_OUT_W1TC write", m147, 32},
  {"GPIO_OUT_W1TC write, memw", m148, 32},
  {"SYSTIMER read", m149, 32},
  {"RTC_CNTL read", m150, 32},
  {"UART0 status read", m151, 32},
  {"SYSTEM read", m152, 32},
  {"RTC fast memory read", m153, 32},
  {"RTC slow memory read", m154, 32},
};

// 16 KB of code in the flash: 512 cache lines of 32 bytes.
static uint32_t __attribute__((noinline, aligned(32))) FlashCode() {
  uint32_t start, end;
  asm volatile("rsr %0,ccount\n j 2f\n .align 32\n2: .rept 2720\n _nop\n .endr\n rsr %1,ccount" : "=&a"(start), "=&a"(end));
  return end - start;
}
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
  volatile uint32_t *flash = const_cast<uint32_t *>(CachedTable);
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
