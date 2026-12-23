// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// What an ESP32-S3 does with accesses and jumps that it refuses: the cause and address of each exception, taken by a handler
// that goes on after the access. Then four starts end in ESP-IDF's panic message: a store watchpoint, a load watchpoint, an
// instruction breakpoint, and a stack that overflows into the watchpoint at its end.

#include "esp_cpu.h"
#include "soc/system_reg.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "xtensa/xtensa_api.h"
#include "xtensa/xtruntime-frames.h"
#include "freertos/xtensa_context.h"

// The attempts begun are counted, so that after one that ends in a panic the next start goes on with the one after it.
RTC_NOINIT_ATTR uint32_t startMagic, startNumber, attemptsBegun;

static volatile uint32_t resumeAt, cause, address, faultPc, faults;

static void IRAM_ATTR fault(void *stackFrame)
{
    XtExcFrame *frame = (XtExcFrame *)stackFrame;
    cause = frame->exccause;
    address = frame->excvaddr;
    faultPc = frame->pc;
    ++faults;
    frame->pc = resumeAt;
}

enum Kind { Load8, Load16, Load32, Store8, Store16, Store32, Swap32, Jump };
static const char *const kindNames[] = { "load8", "load16", "load32", "store8", "store16", "store32", "swap32", "jump" };

static uint32_t IRAM_ATTR __attribute__((noinline)) access(Kind kind, uint32_t at, uint32_t value)
{
    uint32_t scratch;
#define ACCESS(instruction) \
    asm volatile("movi %1, 1f\n s32i %1, %3, 0\n memw\n" instruction "\n memw\n 1: nop\n" \
        : "+a"(value), "=&a"(scratch) : "a"(at), "a"(&resumeAt) : "memory")
    switch (kind)
    {
        case Load8: ACCESS("_l8ui %0, %2, 0"); break;
        case Load16: ACCESS("_l16ui %0, %2, 0"); break;
        case Load32: ACCESS("_l32i %0, %2, 0"); break;
        case Store8: ACCESS("_s8i %0, %2, 0"); break;
        case Store16: ACCESS("_s16i %0, %2, 0"); break;
        case Store32: ACCESS("_s32i %0, %2, 0"); break;
        case Swap32: ACCESS("s32c1i %0, %2, 0"); break;
        case Jump: ACCESS("jx %2"); break;
    }
    return value;
}

// One word of code to jump to and to load from, and data beside it.
static uint32_t IRAM_ATTR codeInRam(void) { return 7; }
static const uint32_t inFlash = 0x12345678;
static uint32_t inRam[4] = { 0x33221100, 0x77665544, 0xBBAA9988, 0xFFEEDDCC };
IRAM_DATA_ATTR static volatile uint32_t codeWord[2];
RTC_DATA_ATTR static uint32_t inRtc[2] = { 0x33221100, 0x77665544 };

static uint32_t attemptNumber;

static bool attempt(const char *what, Kind kind, uint32_t at, bool show = true)
{
    if (++attemptNumber <= attemptsBegun) return false;
    attemptsBegun = attemptNumber;
    uint32_t before = faults;
    uint32_t got = access(kind, at, 0xA5A5A5A5);
    if (before != faults)
        Serial.printf("%s, %s at %08x: cause %u, address %08x%s\n", what, kindNames[kind], (unsigned)at, (unsigned)cause, (unsigned)address,
            Jump == kind ? (faultPc == at ? ", PC there" : ", PC elsewhere") : "");
    else if (show && Store8 > kind) Serial.printf("%s, %s at %08x: %08x\n", what, kindNames[kind], (unsigned)at, (unsigned)got);
    else Serial.printf("%s, %s at %08x: done\n", what, kindNames[kind], (unsigned)at);
    Serial.flush();
    return true;
}

static void allLoads(const char *what, uint32_t at, bool show = true)
{
    attempt(what, Load8, at, show);
    attempt(what, Load16, at, show);
    attempt(what, Load32, at, show);
}

static void allStores(const char *what, uint32_t at)
{
    attempt(what, Store8, at);
    attempt(what, Store16, at);
    attempt(what, Store32, at);
}

// Loads and stores of parts of a register that a program can use as storage.
static void narrow(const char *what, uint32_t at, uint32_t value = 0x81223344)
{
    volatile uint32_t *whole = (volatile uint32_t *)at;
    uint32_t kept = *whole;
    *whole = value;
    for (Kind kind : { Load8, Load16, Load32 })
        for (uint32_t offset = 0; 4 > offset; ++offset) attempt(what, kind, at + offset);
    for (Kind kind : { Store8, Store16, Store32, Swap32 })
        for (uint32_t offset = 0; 4 > offset; ++offset)
        {
            // A 32-bit store that is not aligned would reach the next register.
            if (Store16 < kind && 0 != offset || Store16 == kind && 3 == offset) continue;
            *whole = value;
            if (attempt(what, kind, at + offset)) Serial.printf("  holds %08x\n", (unsigned)*whole);
        }
    *whole = kept;
}

static volatile uint32_t watched;
static void __attribute__((noinline)) stopHere(void) { watched = watched + 1; }

static void overflow(void *)
{
    volatile uint32_t hole[1200];
    for (int i = 1199; 0 <= i; --i) hole[i] = i;
    Serial.println("the stack overflowed unseen");
    for (;;) delay(1000);
}

static void faultList(void)
{
    static const int causes[] = { 0, 2, 3, 6, 7, 9, 12, 13, 14, 15, 16, 17, 18, 20, 24, 25, 26, 28, 29 };
    for (int number : causes) xt_set_exception_handler(number, (xt_exc_handler)fault);
    for (int region = 0; 8 > region && 0 == attemptsBegun; ++region)
    {
        uint32_t at = (uint32_t)region << 29, i, d;
        asm volatile("ritlb1 %0, %1" : "=a"(i) : "a"(at));
        asm volatile("rdtlb1 %0, %1" : "=a"(d) : "a"(at));
        Serial.printf("region %08x: instruction mode %x, data mode %x\n", (unsigned)at, (unsigned)i & 0xF, (unsigned)d & 0xF);
    }
    attempt("null", Load32, 0);
    attempt("null", Store32, 0);
    attempt("null", Jump, 0);
    attempt("a small address", Load8, 5);
    for (uint32_t at : { 0x20000000u, 0x3B000000u, 0x3FC00000u, 0x3FD00000u, 0x3FF80000u, 0x40060000u, 0x40300000u, 0x403E0000u, 0x44000000u,
        0x50002000u, 0x600FE000u, 0x600FF000u, 0x60100000u, 0x61000000u, 0x70000000u, 0x80000000u, 0xC0000000u, 0xFFFFFFF0u })
    {
        attempt("nothing", Load32, at);
        // Not a store where registers could be.
        if (0x50000000 > at || 0x70000000 <= at) attempt("nothing", Store32, at);
        // Not a jump to what could be registers, whose values would run as code.
        if (0x600FE000 != at && 0x600FF000 != at) attempt("nothing", Jump, at);
    }
    uint32_t code = (uint32_t)codeInRam & ~3u;
    allLoads("code in SRAM", code, false);
    attempt("code in SRAM, unaligned", Load32, code + 1, false);
    allLoads("SRAM0", 0x40374000, false);
    allLoads("the ROM's code", 0x40000400);
    allStores("the ROM's code", 0x40000400);
    allLoads("the ROM's data", 0x3FF00000);
    allStores("the ROM's data", 0x3FF00000);
    allLoads("code in flash", (uint32_t)setup & ~3u, false);
    attempt("constant in flash, unaligned", Load32, (uint32_t)&inFlash + 1);
    attempt("data in SRAM, unaligned", Load16, (uint32_t)inRam + 1);
    attempt("data in SRAM, unaligned", Load16, (uint32_t)inRam + 3);
    attempt("data in SRAM, unaligned", Load32, (uint32_t)inRam + 2);
    attempt("data in SRAM, unaligned", Store32, (uint32_t)inRam + 2);
    allLoads("RTC slow memory", (uint32_t)inRtc);
    attempt("RTC slow memory, unaligned", Load32, (uint32_t)inRtc + 1);
    attempt("data in SRAM", Jump, (uint32_t)inRam);
    attempt("constant in flash", Jump, (uint32_t)&inFlash);
    attempt("nothing", Load8, 0x44000000);
    attempt("nothing", Load8, 0x40060000);
    attempt("nothing", Store8, 0x44000000);
    attempt("nothing", Store8, 0x20000000);
    attempt("code in SRAM, unaligned", Load16, code + 1, false);
    attempt("code in SRAM, unaligned", Load16, code + 3, false);
    attempt("code in flash, unaligned", Load32, ((uint32_t)setup & ~3u) + 1, false);
    attempt("the ROM's code, unaligned", Store32, 0x40000401);
    attempt("the peripherals", Jump, 0x60100000);
    attempt("a jump to data that is no address of the flash", Jump, 0x3E000000);
    attempt("the unmapped end of the flash's data window", Jump, 0x3DFF0000);
    attempt("nothing", Load8, 0x61000000);
    allLoads("RTC fast memory", 0x600FE000, false);
    // The same SRAM as the instruction bus sees it.
    uint32_t inIram = (uint32_t)codeWord + 0x6F0000;
    for (Kind kind : { Store8, Store16, Store32, Swap32 })
        for (uint32_t offset = 0; 2 > offset; ++offset)
        {
            codeWord[0] = codeWord[1] = 0x11223344;
            if (attempt("a word in IRAM", kind, inIram + offset)) Serial.printf("  holds %08x %08x\n", (unsigned)codeWord[0], (unsigned)codeWord[1]);
        }
    attempt("data in SRAM", Swap32, (uint32_t)inRam);
    attempt("data in SRAM, unaligned", Swap32, (uint32_t)inRam + 2);
    attempt("RTC slow memory", Swap32, (uint32_t)inRtc);
    attempt("constant in flash", Swap32, (uint32_t)&inFlash);
    narrow("RTC_CNTL_STORE1", 0x60008054);
    narrow("GPIO_FUNC47_OUT_SEL_CFG", 0x60004610, 0x101);
    narrow("GPSPI3_W0", 0x60025098);
    narrow("RMT_CH0CARRIER_DUTY", 0x60016080);
    narrow("AES_TEXT_IN_0", 0x6003A020);
    narrow("SHA_M_0", 0x6003B080);
    if (++attemptNumber <= attemptsBegun) return;
    uint32_t zero = 0, before = faults, scratch, quotient = 1;
    asm volatile("movi %1, 1f\n s32i %1, %3, 0\n memw\n quos %0, %0, %2\n 1: nop\n" : "+a"(quotient), "=&a"(scratch) : "a"(zero), "a"(&resumeAt));
    Serial.printf("division by zero: %u fault, cause %u\n", (unsigned)(faults - before), (unsigned)cause);
    before = faults;
    asm volatile("movi %0, 1f\n s32i %0, %1, 0\n memw\n ill\n 1: nop\n" : "=&a"(scratch) : "a"(&resumeAt));
    Serial.printf("ILL: %u fault, cause %u\n", (unsigned)(faults - before), (unsigned)cause);
}

void setup()
{
    // SPI3, AES, and SHA have their clocks, out of reset.
    REG_SET_BIT(SYSTEM_PERIP_CLK_EN0_REG, SYSTEM_SPI3_CLK_EN | SYSTEM_RMT_CLK_EN);
    REG_CLR_BIT(SYSTEM_PERIP_RST_EN0_REG, SYSTEM_SPI3_RST | SYSTEM_RMT_RST);
    REG_SET_BIT(SYSTEM_PERIP_CLK_EN1_REG, SYSTEM_CRYPTO_AES_CLK_EN | SYSTEM_CRYPTO_SHA_CLK_EN);
    REG_CLR_BIT(SYSTEM_PERIP_RST_EN1_REG, SYSTEM_CRYPTO_AES_RST | SYSTEM_CRYPTO_SHA_RST | SYSTEM_CRYPTO_DS_RST | SYSTEM_CRYPTO_HMAC_RST);
    if (0x5A0FFA17 != startMagic || ESP_RST_PANIC != esp_reset_reason()) startNumber = attemptsBegun = 0;
    startMagic = 0x5A0FFA17;
    Serial.begin(115200);
    delay(0 == startNumber && 0 == attemptsBegun ? 7000 : 1500);
    Serial.printf("start %u\n", (unsigned)startNumber);
    Serial.flush();
    switch (startNumber)
    {
        case 0:
            faultList();
            ++startNumber;
            Serial.println("a store watchpoint");
            Serial.flush();
            delay(100);
            esp_cpu_set_watchpoint(0, (const void *)&watched, 4, ESP_CPU_WATCHPOINT_STORE);
            { uint32_t read = watched; asm volatile("" :: "a"(read)); }
            stopHere();
            Serial.println("the watchpoint did not stop it");
            break;
        case 1:
            ++startNumber;
            Serial.println("a load watchpoint");
            Serial.flush();
            delay(100);
            esp_cpu_set_watchpoint(1, (const void *)&watched, 4, ESP_CPU_WATCHPOINT_LOAD);
            watched = 1;
            stopHere();
            Serial.println("the watchpoint did not stop it");
            break;
        case 2:
            ++startNumber;
            Serial.println("a breakpoint");
            Serial.flush();
            delay(100);
            esp_cpu_set_breakpoint(0, (const void *)stopHere);
            stopHere();
            Serial.println("the breakpoint did not stop it");
            break;
        case 3:
            ++startNumber;
            Serial.println("a stack that overflows");
            Serial.flush();
            delay(100);
            xTaskCreatePinnedToCore(overflow, "overflow", 4096, nullptr, 1, nullptr, 1);
            delay(1000);
            break;
        default:
            Serial.println("end");
            return;
    }
    Serial.println("no panic");
}

void loop() { delay(1000); }
