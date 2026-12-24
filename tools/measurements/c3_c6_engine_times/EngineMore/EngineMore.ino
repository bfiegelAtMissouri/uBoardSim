// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// What an ESP32-C3's or ESP32-C6's AES shows while it works by DMA, RSA's memory without its power, and memory-to-memory GDMA in
// bursts on one side only; and on the ESP32-C6, the engines' times at each level of its protection against power analysis
// (HP_SYSTEM_SEC_DPA_CONF_REG) and the ECC's by the scalar's length. In CPU cycles at 160 MHz, each time from the write that starts
// an engine to the first read that finds it done. Registers: as in EngineTimes.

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


// The cycles until a register's bits read as told.
static uint32_t IRAM_ATTR polled(uint32_t start, uint32_t value, uint32_t status, uint32_t mask, uint32_t done)
{
    portENTER_CRITICAL(&lock);
    volatile uint32_t &go = Reg(start), &state = Reg(status);
    go = value;
    uint32_t from = cycles();
    while (done != (state & mask) && 20000000 > cycles() - from) { }
    uint32_t took = cycles() - from;
    portEXIT_CRITICAL(&lock);
    return took;
}

static void prepareAes(int mode, int cipher, int blocks)
{
    Reg(Aes + 0xB8) = 1; linkOut(16 * blocks, 6, true); linkIn(16 * blocks, 6, true, false);
    Reg(Aes + 0x90) = 1; Reg(Aes + 0x40) = mode; Reg(Aes + 0x94) = cipher; Reg(Aes + 0x98) = blocks; Reg(Aes + 0x9C) = 0;
    Reg(InLink) = at(descriptors + 4) | 1 << 22; Reg(OutLink) = at(descriptors) | 1 << 21; delayMicroseconds(20);
}

static void aes(int cipher, int blocks)
{
    prepareAes(0, cipher, blocks);
    static uint32_t when[16], what[16]; int n = 0;
    portENTER_CRITICAL(&lock);
    Reg(Aes + 0x48) = 1;
    uint32_t from = cycles(), last = 0xFFFFFFFF;
    while (30000 > cycles() - from && 16 > n)
    {
#if CONFIG_IDF_TARGET_ESP32C6
        uint32_t now = Reg(Aes + 0x4C) | (Reg(InRaw) & 3) << 4 | (Reg(InRaw + 0x30) & 0xF) << 8;
#else
        uint32_t raw = Reg(InRaw), now = Reg(Aes + 0x4C) | (raw & 3) << 4 | (raw >> 3 & 3 | raw >> 4 & 4 | raw >> 5 & 8) << 8;
#endif
        if (now != last) { when[n] = cycles() - from; what[n++] = last = now; }
    }
    portEXIT_CRITICAL(&lock);
    delay(10);
    Serial.printf("AES state, IN raw, OUT raw, cipher %d, blocks %d:", cipher, blocks);
    for (int k = 0; n > k; ++k) Serial.printf(" %x at %u", (unsigned)what[k], (unsigned)when[k]);
    Serial.println(); Serial.flush(); delay(10);
    Reg(Aes + 0xB8) = 1; Reg(Aes + 0x90) = 0;
}

#if CONFIG_IDF_TARGET_ESP32C6
static const uint32_t RsaPower = 0x600960D4, PowerOn = 2, PowerOff = 1;
#else
static const uint32_t RsaPower = 0x600C0038, PowerOn = 0, PowerOff = 1;
#endif

static uint32_t cleared()
{
    Reg(RsaPower) = PowerOff; delay(1);
    portENTER_CRITICAL(&lock);
    Reg(RsaPower) = PowerOn;
    uint32_t from = cycles(); while (!(Reg(Rsa + 0x808) & 1) && 20000000 > cycles() - from) { }
    uint32_t took = cycles() - from;
    portEXIT_CRITICAL(&lock);
    return took;
}

static void rsaPower()
{
    say("RSA memory cleared, power back", 0, cleared()); say("RSA memory cleared, power back", 1, cleared());
    delay(1);
    Reg(Rsa) = 0x1234; Reg(Rsa + 0x800) = 0x5678;
    uint32_t before = Reg(Rsa), prime = Reg(Rsa + 0x800);
    Reg(RsaPower) = PowerOff; uint32_t off = Reg(Rsa), primeOff = Reg(Rsa + 0x800); Reg(RsaPower) = PowerOn; delay(1);
    Serial.printf("RSA M %x, M' %x, without power %x %x, after %x %x\n", (unsigned)before, (unsigned)prime, (unsigned)off, (unsigned)primeOff, (unsigned)Reg(Rsa), (unsigned)Reg(Rsa + 0x800));
}

static void copies()
{
    for (int side : { 1, 2 }) for (int bytes : { 256, 4092 })
    {
        linkOut(bytes, 0, 1 == side); linkIn(bytes, 0, 2 == side, true);
        Reg(InLink) = at(descriptors + 4) | 1 << 22; delayMicroseconds(5);
        say(1 == side ? "memory to memory, bursts reading, bytes" : "memory to memory, bursts writing, bytes", bytes, polled(OutLink, at(descriptors) | 1 << 21, InRaw, 2, 2));
    }
}

#if CONFIG_IDF_TARGET_ESP32C6
// The curves' generators, least significant word first, and a point that is on neither curve.
static const uint32_t G192[] = { 0x82FF1012, 0xF4FF0AFD, 0x43A18800, 0x7CBF20EB, 0xB03090F6, 0x188DA80E,
                                 0x1E794811, 0x73F977A1, 0x6B24CDD5, 0x631011ED, 0xFFC8DA78, 0x07192B95 };
static const uint32_t G256[] = { 0xD898C296, 0xF4A13945, 0x2DEB33A0, 0x77037D81, 0x63A440F2, 0xF8BCE6E5, 0xE12C4247, 0x6B17D1F2,
                                 0x37BF51F5, 0xCBB64068, 0x6B315ECE, 0x2BCE3357, 0x7C0F9E16, 0x8EE7EB4A, 0xFE1A7F9B, 0x4FE342E2 };


static void prepareEcc(int curve, int bits, uint32_t fill)
{
    int words = curve ? 8 : 6;
    const uint32_t* point = curve ? G256 : G192;
    for (int k = 0; 8 > k; ++k)
    {
        // The scalar's highest 1 is its bit bits - 1, and the bits below it are the fill's.
        int left = bits - 32 * k;
        Reg(Ecc + 0x100 + 4 * k) = 0 >= left ? 0 : 32 < left ? fill : 1u << (left - 1) | (fill & ((1u << (left - 1)) - 1));
        Reg(Ecc + 0x120 + 4 * k) = words > k ? point[k] : 0;
        Reg(Ecc + 0x140 + 4 * k) = words > k ? point[words + k] : 0;
    }
    Reg(Ecc + 0x18) = 1;
}

static uint32_t eccConf(int curve, int mode) { return 1u << 31 | mode << 5 | curve << 2 | 1; }

static void eccLengths()
{
    for (int curve : { 0, 1 }) for (uint32_t fill : { 0u, 0xFFFFFFFFu }) for (int bits : { 1, 2, 3, 4, 5, 8, 16, 17, 32, 64, 100, 128, 190, 191, 192, 224, 255, 256 })
    {
        if (0 == curve && 192 < bits) continue;
        prepareEcc(curve, bits, fill);
        char name[48]; snprintf(name, sizeof name, "ECC P-%d, scalar of %s, bits", curve ? 256 : 192, fill ? "ones" : "one 1");
        say(name, bits, polled(Ecc + 0x1C, eccConf(curve, 0), Ecc + 0x0C, 1, 1));
    }
}

static void prepareRsa()
{
    uint32_t state = 12345;
    auto next = [&] { return state = state * 1664525 + 1013904223; };
    for (int k = 0; 32 > k; ++k)
    {
        Reg(Rsa + 4 * k) = next() | (0 == k) | (31 == k ? 1u << 31 : 0); Reg(Rsa + 0x200 + 4 * k) = next() >> 1;
        Reg(Rsa + 0x600 + 4 * k) = next() >> 1; Reg(Rsa + 0x400 + 4 * k) = next();
    }
    Reg(Rsa + 0x800) = 0x12345677; Reg(Rsa + 0x804) = 31; Reg(Rsa + 0x820) = 1; Reg(Rsa + 0x824) = 1; Reg(Rsa + 0x828) = 63; Reg(Rsa + 0x81C) = 1;
}

static void levels()
{
    volatile uint32_t& level = Reg(0x60095008);
    Serial.printf("HP_SYSTEM_SEC_DPA_CONF_REG %x\n", (unsigned)level);
    uint32_t was = level;
    for (int n : { 0, 1, 2, 3 })
    {
        level = 1 << 2 | n;
        for (int what = 0; 7 > what; ++what)
        {
            static const char* names[] = { "RSA power", "SHA by DMA", "AES by DMA, AES-256", "AES by DMA, AES-128", "ECC P-256", "ECC verification", "SHA-1 by DMA" };
            uint32_t least = UINT32_MAX, most = 0, total = 0;
            for (int k = 0; 8 > k; ++k)
            {
                uint32_t took;
                if (0 == what) { prepareRsa(); took = polled(Rsa + 0x80C, 1, Rsa + 0x818, 1, 1); }
                else if (1 == what || 6 == what)
                {
                    linkOut(30 * 64, 7, true); Reg(Sha) = 1 == what ? 2 : 0; Reg(Sha + 0x0C) = 30; Reg(OutLink) = at(descriptors) | 1 << 21; delayMicroseconds(20);
                    took = polled(Sha + 0x1C, 1, Sha + 0x18, 1, 0);
                }
                else if (4 > what) { prepareAes(2 == what ? 2 : 0, 1, 64); took = polled(Aes + 0x48, 1, Aes + 0x4C, 3, 2); Reg(Aes + 0xB8) = 1; Reg(Aes + 0x90) = 0; }
                else { prepareEcc(1, 256, 0x5A5A5A5A); took = polled(Ecc + 0x1C, eccConf(1, 4 == what ? 0 : 2), Ecc + 0x0C, 1, 1); }
                least = min(least, took); most = max(most, took); total += took;
                delay(1);
            }
            delay(10);
            Serial.printf("level %d, %s: %u to %u, %u on average\n", n, names[what], (unsigned)least, (unsigned)most, (unsigned)(total / 8));
            Serial.flush(); delay(5);
        }
    }
    level = 1 << 2;
    eccLengths();
    level = was;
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
    Serial.println("EngineMore");
    clocksOn();
    for (int k = 0; 4096 > k; ++k) source[k] = k;
    for (int cipher : { 0, 1, 3 }) for (int blocks : { 16, 32, 64, 128 }) aes(cipher, blocks);
    rsaPower(); copies();
#if CONFIG_IDF_TARGET_ESP32C6
    levels();
#endif
    Serial.println("end");
}

void loop() { delay(1000); }
