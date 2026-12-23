// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// The ESP32-S3's Processor Instruction Extensions: every instruction eight times, with random operands (PieCases.h, written by
// gen_pie_cases.py) and random registers and memory, and what each changed. In the first four rounds the addresses are multiples
// of 16; in the others they are any. a4 to a7 are addresses in the memory m, and a8 to a15 any numbers.
// PieCases.h is not kept here; from the repository's root:
// python3 tools/measurements/s3_pie/gen_pie_cases.py src/UBoardSim.Xtensa/XtensaPie.cs tools/measurements/s3_pie/S3Pie/PieCases.h

#include "PieCases.h"

struct __attribute__((aligned(16))) State { uint32_t q[32], f[16], user[19], sar, a[12]; };
extern "C" void pie_run(State* state, const void* instruction);
extern "C" const void* const pie_cases[];

constexpr int MemoryWords = 96;
static State state, before;
static uint32_t memory[MemoryWords] __attribute__((aligned(16))), memoryBefore[MemoryWords];
static const char* const userNames[] = { "accx0", "accx1", "qh0", "qh1", "qh2", "qh3", "qh4", "ql0", "ql1", "ql2", "ql3", "ql4", "gpio", "sarb", "fftw", "ua0", "ua1", "ua2", "ua3" };

static uint32_t seed = 0x2545F491;
static uint32_t next() { seed ^= seed << 13; seed ^= seed >> 17; seed ^= seed << 5; return seed; }

// A word of any bits, or of halves or bytes at the ends of their ranges.
static uint32_t word()
{
    static const uint16_t ends[] = { 0x7FFF, 0x8000, 0x0000, 0xFFFF, 0x7F80, 0x807F, 0x0001, 0x8001 };
    uint32_t kind = next() >> 28;
    if (4 > kind) return (uint32_t)ends[next() >> 29] << 16 | ends[next() >> 29];
    if (6 > kind) return (next() & 0x001F001F) - 0x00080008;
    return next();
}

static uint32_t place(uint32_t value) { return value - (uint32_t)memory; }

void setup()
{
    Serial.begin(115200);
    delay(6000);
    Serial.println("S3Pie");
    static String line;
    line.reserve(1000);
    for (int n = 0; CASES > n; ++n)
    {
        const char* name = pieNames[n % DISTINCT];
        for (int k = 0; 32 > k; ++k) state.q[k] = word();
        // These take an index into the memory from a QR register.
        if (0 == strncmp(name, "ldxq", 4) || 0 == strncmp(name, "stxq", 4)) for (auto& value : state.q) value &= 0x000F000F;
        for (auto& value : state.f) value = next();
        for (auto& value : state.user) value = word();
        state.user[13] &= 15;
        state.user[14] &= 15;
        state.sar = next() & 63;
        for (int k = 0; 12 > k; ++k) state.a[k] = 4 > k ? (uint32_t)memory + 128 + (next() & (4 * DISTINCT > n ? 0x70 : 0x7F)) : 0 == (next() & 3) ? next() & 63 : word();
        for (auto& value : memory) value = word();
        before = state;
        memcpy(memoryBefore, memory, sizeof memory);
        pie_run(&state, pie_cases[n]);
        char text[40];
        snprintf(text, sizeof text, "%d %s:", n, name);
        line = text;
        for (int k = 0; 32 > k; ++k) if (before.q[k] != state.q[k]) { snprintf(text, sizeof text, " q%d.%d=%lx", k / 4, k % 4, (unsigned long)state.q[k]); line += text; }
        for (int k = 0; 16 > k; ++k) if (before.f[k] != state.f[k]) { snprintf(text, sizeof text, " f%d=%lx", k, (unsigned long)state.f[k]); line += text; }
        for (int k = 0; 19 > k; ++k) if (before.user[k] != state.user[k]) { snprintf(text, sizeof text, " %s=%lx", userNames[k], (unsigned long)state.user[k]); line += text; }
        if (before.sar != state.sar) { snprintf(text, sizeof text, " sar=%lx", (unsigned long)state.sar); line += text; }
        for (int k = 0; 12 > k; ++k)
            if (before.a[k] != state.a[k]) { snprintf(text, sizeof text, 4 > k ? " a%d=m%+ld" : " a%d=%lx", k + 4, 4 > k ? (long)(int32_t)place(state.a[k]) : (long)state.a[k]); line += text; }
        for (int k = 0; MemoryWords > k; ++k) if (memoryBefore[k] != memory[k]) { snprintf(text, sizeof text, " m%d=%lx", 4 * k, (unsigned long)memory[k]); line += text; }
        Serial.println(line);
        Serial.flush();
        if (0 == n % 8) delay(1);
    }
    Serial.println("end");
}
void loop() { delay(1000); }
