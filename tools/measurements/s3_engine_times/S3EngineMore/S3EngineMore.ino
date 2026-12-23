// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// What an ESP32-S3's AES shows while it works by DMA, how long RSA's memory takes to clear, and memory-to-memory GDMA in bursts on one
// side only, in CPU cycles at 240 MHz. Registers: ESP32-S3 Technical Reference Manual, chapters 3 (GDMA), 19 (SHA), 20 (AES), and 21 (RSA).

#include <functional>

static volatile uint32_t& Reg(uint32_t address) { return *(volatile uint32_t*)address; }
static portMUX_TYPE lock = portMUX_INITIALIZER_UNLOCKED;
static inline uint32_t cycles() { return ESP.getCycleCount(); }

static const uint32_t Sha = 0x6003B000, Aes = 0x6003A000, Rsa = 0x6003C000, Dma = 0x6003F000 + 4 * 0xC0;
static uint32_t descriptors[24] __attribute__((aligned(4)));
static uint8_t source[4096] __attribute__((aligned(64))), target[4096] __attribute__((aligned(64)));

// Whether the engine is done when a read is made some cycles after the write that starts it.
static bool IRAM_ATTR doneAfter(uint32_t delay, uint32_t start, uint32_t value, uint32_t status, uint32_t mask, uint32_t done)
{
    portENTER_CRITICAL(&lock);
    volatile uint32_t &go = Reg(start), &state = Reg(status);
    (void)state;
    go = value;
    uint32_t from = cycles();
    while (delay > cycles() - from) { }
    bool is = done == (state & mask);
    // The engine is left to finish.
    while (done != (state & mask) && 20000000 > cycles() - from) { }
    portEXIT_CRITICAL(&lock);
    return is;
}

// The least number of cycles after which a read finds the engine done, by halving.
static uint32_t timed(const std::function<void()>& prepare, uint32_t start, uint32_t value, uint32_t status, uint32_t mask, uint32_t done)
{
    prepare(); doneAfter(0, start, value, status, mask, done);
    uint32_t low = 0, high = 64;
    for (; 20000000 > high; high *= 2)
    {
        prepare();
        if (doneAfter(high, start, value, status, mask, done)) break;
        low = high;
    }
    // Within 1/1000 of a long time.
    while (high - low > 1 + high / 1000)
    {
        uint32_t middle = (low + high) / 2;
        prepare();
        (doneAfter(middle, start, value, status, mask, done) ? high : low) = middle;
    }
    return high;
}

static void say(const char* name, int n, uint32_t took)
{
    Serial.printf("%s %d: %u\n", name, n, (unsigned)took);
    Serial.flush(); delay(5);
}

static void linkOut(int bytes, int peripheral, bool burst)
{
    Reg(Dma + 0x60) = 1; Reg(Dma + 0x60) = burst ? 1 << 4 | 1 << 5 : 0; Reg(Dma + 0x74) = 0xFFFFFFFF; Reg(Dma + 0xA8) = peripheral;
    descriptors[0] = 1u << 31 | 1u << 30 | bytes << 12 | bytes; descriptors[1] = (uint32_t)source; descriptors[2] = 0;
}

static void linkIn(int bytes, int peripheral, bool burst, bool memory)
{
    uint32_t conf = (burst ? 1 << 2 | 1 << 3 : 0) | (memory ? 1 << 4 : 0);
    Reg(Dma) = 1; Reg(Dma) = conf; Reg(Dma + 0x14) = 0xFFFFFFFF; Reg(Dma + 0x48) = peripheral;
    descriptors[4] = 1u << 31 | (bytes + 3 & ~3); descriptors[5] = (uint32_t)target; descriptors[6] = 0;
}

static uint32_t at(uint32_t* link) { return (uint32_t)link & 0xFFFFF; }

static void aes(int cipher, int blocks)
{
    Reg(Aes + 0xB8) = 1; linkOut(16 * blocks, 6, true); linkIn(16 * blocks, 6, true, false);
    Reg(Aes + 0x90) = 1; Reg(Aes + 0x40) = 0; Reg(Aes + 0x94) = cipher; Reg(Aes + 0x98) = blocks; Reg(Aes + 0x9C) = 0;
    Reg(Dma + 0x20) = at(descriptors + 4) | 1 << 22; Reg(Dma + 0x80) = at(descriptors) | 1 << 21; delayMicroseconds(20);
    static uint32_t when[16], what[16]; int n = 0;
    portENTER_CRITICAL(&lock);
    Reg(Aes + 0x48) = 1;
    uint32_t from = cycles(), last = 0xFF;
    while (30000 > cycles() - from && 16 > n)
    {
        uint32_t now = Reg(Aes + 0x4C) | (Reg(Dma + 0x08) & 3) << 4 | (Reg(Dma + 0x68) & 0xF) << 8;
        if (now != last) { when[n] = cycles() - from; what[n++] = last = now; }
    }
    portEXIT_CRITICAL(&lock);
    Serial.printf("AES state, IN raw, OUT raw, cipher %d, blocks %d:", cipher, blocks);
    for (int k = 0; n > k; ++k) Serial.printf(" %x at %u", (unsigned)what[k], (unsigned)when[k]);
    Serial.println(); Serial.flush(); delay(10);
    Reg(Aes + 0xB8) = 1; Reg(Aes + 0x90) = 0;
}

static uint32_t cleared()
{
    Reg(0x600C0040) = 1; delay(1);
    portENTER_CRITICAL(&lock);
    Reg(0x600C0040) = 0;
    uint32_t from = cycles(); while (!(Reg(Rsa + 0x808) & 1) && 24000000 > cycles() - from) { }
    uint32_t took = cycles() - from;
    portEXIT_CRITICAL(&lock);
    return took;
}

void setup()
{
    Serial.begin(115200);
    delay(6000);
    Serial.println("S3EngineMore");
    uint32_t bits = 1 << 1 | 1 << 2 | 1 << 3 | 1 << 6;
    Reg(0x600C001C) = Reg(0x600C001C) | bits; Reg(0x600C0024) = Reg(0x600C0024) & ~(bits | 1 << 4 | 1 << 5);
    Reg(0x6003F3C8) = 1 << 4;
    for (int k = 0; 4096 > k; ++k) source[k] = k;
    for (int cipher : { 0, 1, 3 }) for (int blocks : { 16, 32, 64, 128 }) aes(cipher, blocks);
    say("RSA memory cleared, power back", 0, cleared()); say("RSA memory cleared, power back", 1, cleared());
    Reg(0x600C0040) = 0; delay(1);
    Reg(Rsa) = 0x1234; Reg(Rsa + 0x800) = 0x5678;
    uint32_t before = Reg(Rsa), prime = Reg(Rsa + 0x800);
    Reg(0x600C0040) = 1; uint32_t off = Reg(Rsa), primeOff = Reg(Rsa + 0x800); Reg(0x600C0040) = 0; delay(1);
    Serial.printf("RSA M %x, M' %x, without power %x %x, after %x %x\n", (unsigned)before, (unsigned)prime, (unsigned)off, (unsigned)primeOff, (unsigned)Reg(Rsa), (unsigned)Reg(Rsa + 0x800));
    Reg(0x600C0040) = 1;
    for (int side : { 1, 2 }) for (int bytes : { 256, 4092 })
    {
        auto fill = [&]
        {
            linkOut(bytes, 0, 1 == side); linkIn(bytes, 0, 2 == side, true);
            Reg(Dma + 0x20) = at(descriptors + 4) | 1 << 22; delayMicroseconds(5);
        };
        say(1 == side ? "memory to memory, bursts reading, bytes" : "memory to memory, bursts writing, bytes", bytes, timed(fill, Dma + 0x80, at(descriptors) | 1 << 21, Dma + 0x08, 2, 2));
    }
    Serial.println("end");
}

void loop() { delay(1000); }
