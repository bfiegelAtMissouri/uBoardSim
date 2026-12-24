// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// How long an ESP32-C3's or ESP32-C6's SHA, AES, RSA, and memory-to-memory GDMA take, and the ESP32-C6's ECC, in CPU cycles at 160
// MHz from the write that starts them to the read that finds them done. Registers: ESP-IDF components/soc/esp32c3 and esp32c6
// (hwcrypto_reg.h, gdma_reg.h, ecc_mult_reg.h, system_reg.h, and pcr_reg.h).

#include <functional>

static volatile uint32_t& Reg(uint32_t address) { return *(volatile uint32_t*)address; }
static portMUX_TYPE lock = portMUX_INITIALIZER_UNLOCKED;
static inline uint32_t cycles() { return ESP.getCycleCount(); }

#if CONFIG_IDF_TARGET_ESP32C6
static const uint32_t Sha = 0x60089000, Aes = 0x60088000, Rsa = 0x6008A000, Ecc = 0x6008B000, Gdma = 0x60080000, DmaMisc = Gdma + 0x64;
static const uint32_t InRaw = Gdma + 0x20, InClear = Gdma + 0x2C, OutClear = Gdma + 0x5C;
#else
static const uint32_t Sha = 0x6003B000, Aes = 0x6003A000, Rsa = 0x6003C000, Gdma = 0x6003F000, DmaMisc = Gdma + 0x44;
static const uint32_t InRaw = Gdma + 0x20, InClear = Gdma + 0x2C, OutClear = InClear;
#endif
// GDMA channel 2: IN_CONF0, and from it IN_LINK (0x10), IN_PERI_SEL (0x30), OUT_CONF0 (0x60), OUT_LINK (0x70), and OUT_PERI_SEL (0x90).
static const uint32_t Dma = Gdma + 0x1F0, InLink = Dma + 0x10, InSelect = Dma + 0x30, OutLink = Dma + 0x70, OutSelect = Dma + 0x90;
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
    delay(10); // the USB interrupts that the measurement held back
    Serial.printf("%s %d: %u\n", name, n, (unsigned)took);
    Serial.flush(); delay(5);
}

static void linkOut(int bytes, int peripheral, bool burst)
{
    Reg(Dma + 0x60) = 1; Reg(Dma + 0x60) = burst ? 1 << 4 | 1 << 5 : 0; Reg(OutClear) = 0xFFFFFFFF; Reg(OutSelect) = peripheral;
    descriptors[0] = 1u << 31 | 1u << 30 | bytes << 12 | bytes; descriptors[1] = (uint32_t)source; descriptors[2] = 0;
}

static void linkIn(int bytes, int peripheral, bool burst, bool memory)
{
    uint32_t conf = (burst ? 1 << 2 | 1 << 3 : 0) | (memory ? 1 << 4 : 0);
    Reg(Dma) = 1; Reg(Dma) = conf; Reg(InClear) = 0xFFFFFFFF; Reg(InSelect) = peripheral;
    descriptors[4] = 1u << 31 | (bytes + 3 & ~3); descriptors[5] = (uint32_t)target; descriptors[6] = 0;
}

static uint32_t at(uint32_t* link) { return (uint32_t)link & 0xFFFFF; }

static void sha()
{
    for (int mode = 0; 3 > mode; ++mode)
    {
        auto fill = [&] { Reg(Sha) = mode; for (int k = 0; 16 > k; ++k) Reg(Sha + 0x80 + 4 * k) = k; };
        say("SHA start, mode", mode, timed(fill, Sha + 0x10, 1, Sha + 0x18, 1, 0));
        say("SHA continue, mode", mode, timed(fill, Sha + 0x14, 1, Sha + 0x18, 1, 0));
    }
    for (int mode : { 0, 2 }) for (int blocks : { 1, 2, 3, 4, 8, 16, 30 })
    {
        int bytes = blocks * 64;
        auto fill = [&] { linkOut(bytes, 7, true); Reg(Sha) = mode; Reg(Sha + 0x0C) = blocks; Reg(OutLink) = at(descriptors) | 1 << 21; delayMicroseconds(20); };
        char name[32]; snprintf(name, sizeof name, "SHA by DMA, mode %d, blocks", mode);
        say(name, blocks, timed(fill, Sha + 0x1C, 1, Sha + 0x18, 1, 0));
    }
}

static void aes()
{
    for (int mode : { 0, 2, 4, 6 })
    {
        auto fill = [&] { Reg(Aes + 0x90) = 0; Reg(Aes + 0x40) = mode; for (int k = 0; 8 > k; ++k) Reg(Aes + 4 * k) = k; for (int k = 0; 4 > k; ++k) Reg(Aes + 0x20 + 4 * k) = k; };
        say("AES block, mode", mode, timed(fill, Aes + 0x48, 1, Aes + 0x4C, 3, 0));
        auto again = [&] { for (int k = 0; 4 > k; ++k) Reg(Aes + 0x20 + 4 * k) = k; };
        say("AES block with the same key, mode", mode, timed(again, Aes + 0x48, 1, Aes + 0x4C, 3, 0));
    }
    // ECB 0, CBC 1, CTR 3.
    for (int mode : { 0, 2, 4, 6 }) for (int cipher : { 0, 1, 3 }) for (int blocks : { 1, 2, 3, 16, 128 })
    {
        if (1 != cipher && 0 != mode) continue;
        auto fill = [&]
        {
            Reg(Aes + 0xB8) = 1; linkOut(16 * blocks, 6, true); linkIn(16 * blocks, 6, true, false);
            Reg(Aes + 0x90) = 1; Reg(Aes + 0x40) = mode; Reg(Aes + 0x94) = cipher; Reg(Aes + 0x98) = blocks; Reg(Aes + 0x9C) = 0;
            for (int k = 0; 8 > k; ++k) Reg(Aes + 4 * k) = k;
            for (int k = 0; 4 > k; ++k) Reg(Aes + 0x50 + 4 * k) = k;
            Reg(InLink) = at(descriptors + 4) | 1 << 22; Reg(OutLink) = at(descriptors) | 1 << 21; delayMicroseconds(20);
        };
        char name[40]; snprintf(name, sizeof name, "AES by DMA, mode %d, cipher %d, blocks", mode, cipher);
        say(name, blocks, timed(fill, Aes + 0x48, 1, Aes + 0x4C, 3, 2));
        Reg(Aes + 0xB8) = 1; Reg(Aes + 0x90) = 0;
    }
}

// An odd modulus with all bits random, the exponent with the bits given, and an M' that need not be right for the time.
static void operands(int words, int exponentBits, uint32_t exponent)
{
    uint32_t state = 12345;
    auto next = [&] { return state = state * 1664525 + 1013904223; };
    for (int k = 0; words > k; ++k)
    {
        Reg(Rsa + 4 * k) = next() | (0 == k) | (words - 1 == k ? 1u << 31 : 0); Reg(Rsa + 0x200 + 4 * k) = next() >> (words - 1 == k);
        Reg(Rsa + 0x600 + 4 * k) = next() >> (words - 1 == k); Reg(Rsa + 0x400 + 4 * k) = 32 * k < exponentBits ? exponent : 0;
    }
    Reg(Rsa + 0x800) = 0x12345677; Reg(Rsa + 0x804) = words - 1; Reg(Rsa + 0x81C) = 1;
}

static void rsa()
{
    Serial.printf("RSA_QUERY_CLEAN %x, RSA_QUERY_INTERRUPT (IDLE on the ESP32-C6) %x", (unsigned)Reg(Rsa + 0x808), (unsigned)Reg(Rsa + 0x818));
    Reg(Rsa + 0x81C) = 1;
    Serial.printf(", cleared %x\n", (unsigned)Reg(Rsa + 0x818));
    Reg(Rsa + 0x82C) = 0;
    for (int words : { 1, 2, 4, 6, 8, 12, 16, 24, 32, 48, 64, 96 })
    {
        Reg(Rsa + 0x820) = 1; Reg(Rsa + 0x824) = 0;
        say("RSA modular product, words", words, timed([&] { operands(words, 32, 1); }, Rsa + 0x810, 1, Rsa + 0x818, 1, 1));
        if (48 >= words)
        {
            // The product of n words is done in 2n.
            auto product = [&] { operands(words, 32, 1); Reg(Rsa + 0x804) = 2 * words - 1; };
            say("RSA product, words", words, timed(product, Rsa + 0x814, 1, Rsa + 0x818, 1, 1));
        }
        if (16 < words) continue;
        for (int constant : { 1, 0 }) for (int search : { 0, 1 }) for (uint32_t exponent : { 0x10001u, 0x80000001u, 0xFFFFFFFFu })
        {
            auto fill = [&] { operands(words, 32, exponent); Reg(Rsa + 0x820) = constant; Reg(Rsa + 0x824) = search; Reg(Rsa + 0x828) = 0x10001 < exponent ? 31 : 16; };
            char name[64]; snprintf(name, sizeof name, "RSA power %x, constant time %d, search %d, words", (unsigned)exponent, constant, search);
            say(name, words, timed(fill, Rsa + 0x80C, 1, Rsa + 0x818, 1, 1));
        }
    }
}

static void dma()
{
    for (int burst : { 0, 1 }) for (int bytes : { 1, 4, 8, 16, 32, 64, 128, 256, 1024, 4092 })
    {
        auto fill = [&] { linkOut(bytes, 0, burst); linkIn(bytes, 0, burst, true); Reg(InLink) = at(descriptors + 4) | 1 << 22; delayMicroseconds(5); };
        say(burst ? "memory to memory in bursts, bytes" : "memory to memory, bytes", bytes, timed(fill, OutLink, at(descriptors) | 1 << 21, InRaw, 2, 2));
    }
}

#if CONFIG_IDF_TARGET_ESP32C6
// The curves' generators, least significant word first, and a point that is on neither curve.
static const uint32_t G192[] = { 0x82FF1012, 0xF4FF0AFD, 0x43A18800, 0x7CBF20EB, 0xB03090F6, 0x188DA80E,
                                 0x1E794811, 0x73F977A1, 0x6B24CDD5, 0x631011ED, 0xFFC8DA78, 0x07192B95 };
static const uint32_t G256[] = { 0xD898C296, 0xF4A13945, 0x2DEB33A0, 0x77037D81, 0x63A440F2, 0xF8BCE6E5, 0xE12C4247, 0x6B17D1F2,
                                 0x37BF51F5, 0xCBB64068, 0x6B315ECE, 0x2BCE3357, 0x7C0F9E16, 0x8EE7EB4A, 0xFE1A7F9B, 0x4FE342E2 };

static void ecc()
{
    for (int curve : { 0, 1 }) for (int mode : { 0, 2, 3 }) for (int scalar = 0; (2 == mode ? 2 : 6) > scalar; ++scalar)
    {
        int words = curve ? 8 : 6;
        const uint32_t* point = curve ? G256 : G192;
        // 1, 2, 65537, the top bit alone, all bits, and a mix; for a verification, a point on the curve and one off it.
        auto fill = [&]
        {
            for (int k = 0; 8 > k; ++k)
            {
                bool top = words - 1 == k;
                uint32_t part = 0 == scalar ? 0 == k : 1 == scalar ? 2 * (0 == k) : 2 == scalar ? 65537 * (0 == k) : 3 == scalar ? (uint32_t)top << 31
                    : 4 == scalar ? (top ? 0x7FFFFFFF : 0xFFFFFFFF) : 0x5A5A1234 + 0x01020304 * k;
                Reg(Ecc + 0x100 + 4 * k) = words > k ? part : 0;
                Reg(Ecc + 0x120 + 4 * k) = words > k ? point[k] : 0;
                Reg(Ecc + 0x140 + 4 * k) = words > k ? point[words + k] ^ (2 == mode && 1 == scalar && 0 == k) : 0;
            }
            Reg(Ecc + 0x18) = 1;
        };
        uint32_t conf = 1u << 31 | mode << 5 | curve << 2;
        char name[48]; snprintf(name, sizeof name, "ECC P-%d, mode %d, case", curve ? 256 : 192, mode);
        say(name, scalar, timed(fill, Ecc + 0x1C, conf | 1, Ecc + 0x0C, 1, 1));
        Serial.printf("  CONF %x, X", (unsigned)Reg(Ecc + 0x1C));
        for (int k = words - 1; 0 <= k; --k) Serial.printf(" %08x", (unsigned)Reg(Ecc + 0x120 + 4 * k));
        Serial.print(", Y");
        for (int k = words - 1; 0 <= k; --k) Serial.printf(" %08x", (unsigned)Reg(Ecc + 0x140 + 4 * k));
        Serial.println(); Serial.flush(); delay(5);
    }
}
#endif

static void clocksOn()
{
#if CONFIG_IDF_TARGET_ESP32C6
    // PCR_GDMA_CONF, PCR_AES_CONF, PCR_SHA_CONF, PCR_RSA_CONF, and PCR_ECC_CONF: the clock on, no reset.
    for (uint32_t conf : { 0x600960BC, 0x600960C8, 0x600960CC, 0x600960D0, 0x600960D8 }) Reg(conf) = 1;
    // PCR_DS_CONF and PCR_HMAC_CONF: their resets, in which ESP-IDF's start leaves them, hold the other engines too.
    Reg(0x600960E0) = Reg(0x600960E0) & ~2u; Reg(0x600960E4) = Reg(0x600960E4) & ~2u;
    Reg(0x600960D4) = 2; Reg(0x600960DC) = 2; // the memories' power
#else
    uint32_t bits = 1 << 1 | 1 << 2 | 1 << 3 | 1 << 6; // SYSTEM_PERIP_CLK_EN1 and SYSTEM_PERIP_RST_EN1
    Reg(0x600C0014) = Reg(0x600C0014) | bits; Reg(0x600C001C) = Reg(0x600C001C) & ~(bits | 1 << 4 | 1 << 5);
    Reg(0x600C0038) = 0; // RSA's memory's power
#endif
    Reg(DmaMisc) = 1 << 3; // GDMA_CLK_EN
    delay(1);
}

void setup()
{
    Serial.begin(115200); Serial.setTxTimeoutMs(2000);
    delay(6000);
    Serial.println("EngineTimes");
    clocksOn();
    for (int k = 0; 4096 > k; ++k) source[k] = k;
    sha(); aes(); dma(); rsa();
#if CONFIG_IDF_TARGET_ESP32C6
    ecc();
#endif
    Serial.println("end");
}

void loop() { delay(1000); }
