// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// What an ESP32-S3's peripherals do while SYSTEM_PERIP_CLK_EN0 or 1 stops their clock: whether a register reads and takes writes, and
// whether timers go on; and how fast timers count while the CPU runs from the crystal. Registers: ESP32-S3 Technical Reference
// Manual, chapter 17 and each peripheral's.

static volatile uint32_t& Reg(uint32_t address) { return *(volatile uint32_t*)address; }
static portMUX_TYPE lock = portMUX_INITIALIZER_UNLOCKED;
static inline uint32_t cycles() { return ESP.getCycleCount(); }

struct Block { const char* name; int enable, bit; uint32_t address, first, second; };
static const Block blocks[] = {
    { "UART1", 0, 5, 0x60010014, 0x123, 0x345 }, { "SPI2", 0, 6, 0x60024004, 0x12345678, 0x9ABCDEF0 }, { "I2C0", 0, 7, 0x60013000, 0x55, 0xAA },
    { "RMT", 0, 9, 0x60016080, 0x400040, 0x120034 }, { "PCNT", 0, 10, 0x60017004, 0x1234, 0x4321 }, { "LEDC", 0, 11, 0x60019004, 0x123, 0x321 },
    { "TIMG1", 0, 15, 0x60020010, 0x1111, 0x2222 }, { "SPI3", 0, 16, 0x60025004, 0x12345678, 0x9ABCDEF0 }, { "MCPWM0", 0, 17, 0x6001E004, 0x1234, 0x4321 },
    { "I2C1", 0, 18, 0x60027000, 0x55, 0xAA }, { "MCPWM1", 0, 20, 0x6002C004, 0x1234, 0x4321 }, { "I2S0", 0, 4, 0x6000F064, 0x123, 0x321 },
    { "I2S1", 0, 21, 0x6002D064, 0x123, 0x321 }, { "SYSTIMER", 0, 29, 0x60023030, 0x1111, 0x2222 },
    { "AES", 1, 1, 0x6003A000, 0x1111, 0x2222 }, { "SHA", 1, 2, 0x6003B040, 0x1111, 0x2222 }, { "RSA", 1, 3, 0x6003C800, 0x1111, 0x2222 },
    { "SDHOST", 1, 7, 0x6002801C, 0x200, 0x100 }, { "UART2", 1, 9, 0x6002E014, 0x123, 0x345 } };

static void gate(int index)
{
    const Block& b = blocks[index];
    volatile uint32_t &enable = Reg(0x600C0018 + 4 * b.enable), &reset = Reg(0x600C0020 + 4 * b.enable);
    uint32_t bit = 1u << b.bit;
    portENTER_CRITICAL(&lock);
    uint32_t was = enable, held = reset;
    enable = was | bit; reset = held & ~bit;
    if (0x6001E004 == b.address || 0x6002C004 == b.address) Reg(b.address - 4 + 0x128) = 1; // CLK_EN of the registers
    Reg(b.address) = b.first; uint32_t on = Reg(b.address);
    enable = was & ~bit;
    uint32_t off = Reg(b.address);
    Reg(b.address) = b.second; uint32_t written = Reg(b.address);
    enable = was | bit;
    uint32_t back = Reg(b.address);
    enable = was; reset = held;
    portEXIT_CRITICAL(&lock);
    Serial.printf("%s: on %x, off %x, written %x, on again %x\n", b.name, (unsigned)on, (unsigned)off, (unsigned)written, (unsigned)back);
    Serial.flush(); delay(20);
}

static uint32_t timer1() { Reg(0x6002000C) = 1; for (int k = 0; 100 > k && Reg(0x6002000C) >> 31; ++k) { } return Reg(0x60020004); }
static uint32_t systimer() { Reg(0x60023004) = 1u << 30; for (int k = 0; 100 > k && !(Reg(0x60023004) >> 29 & 1); ++k) { } return Reg(0x60023044); }
static uint32_t ledc() { return Reg(0x600190A4); }

static void counters()
{
    volatile uint32_t& enable = Reg(0x600C0018);
    enable = enable | 1 << 15 | 1 << 11; Reg(0x600C0020) = Reg(0x600C0020) & ~(1u << 15 | 1u << 11);
    Reg(0x60020000) = 0; Reg(0x60020018) = 0; Reg(0x6002001C) = 0; Reg(0x60020020) = 1; Reg(0x60020000) = 1u << 31 | 1u << 30 | 80 << 13;
    // LEDC's timer 0: 14 bits at 80 MHz / 80.
    Reg(0x600190D0) = 1u << 31 | 1; Reg(0x600190A0) = 1u << 23; Reg(0x600190A0) = 14 | 80 << 12; Reg(0x600190A0) = 14 | 80 << 12 | 1 << 25;
    delay(1);
    for (uint32_t bit : { 15, 11, 29 })
    {
        portENTER_CRITICAL(&lock);
        auto count = [&] { return 15 == bit ? timer1() : 11 == bit ? ledc() : systimer(); };
        uint32_t a = count(); uint32_t from = cycles(); while (240000 > cycles() - from) { } uint32_t b = count();
        enable = enable & ~(1u << bit);
        from = cycles(); while (240000 > cycles() - from) { }
        enable = enable | 1u << bit;
        uint32_t c = count(); from = cycles(); while (240000 > cycles() - from) { } uint32_t d = count();
        portEXIT_CRITICAL(&lock);
        Serial.printf("bit %u: counts %u in 1 ms, %u with its clock off, %u after\n", (unsigned)bit, (unsigned)(b - a), (unsigned)(c - b), (unsigned)(d - c));
        Serial.flush(); delay(20);
    }
    // The CPU from the crystal, and from it over 2 and 4, and the timer groups', LEDC's, and system timer's counts in 40,000 cycles.
    for (uint32_t divider : { 1, 2, 4 })
    {
        portENTER_CRITICAL(&lock);
        volatile uint32_t& clock = Reg(0x600C0060); uint32_t was = clock;
        clock = divider - 1;
        uint32_t t = timer1(), l = ledc(), s = systimer(), from = cycles(); while (40000 > cycles() - from) { }
        uint32_t t1 = timer1(), l1 = ledc(), s1 = systimer();
        Reg(0x60020000) = Reg(0x60020000) | 1 << 9; uint32_t x = timer1(); from = cycles(); while (40000 > cycles() - from) { } uint32_t x1 = timer1();
        Reg(0x60020000) = Reg(0x60020000) & ~(1u << 9);
        clock = was;
        portEXIT_CRITICAL(&lock);
        Serial.printf("CPU at 40 MHz / %u, 40000 cycles: timer %u, on the crystal %u, LEDC %u, system timer %u\n", (unsigned)divider, (unsigned)(t1 - t), (unsigned)(x1 - x), (unsigned)(l1 - l), (unsigned)(s1 - s));
        Serial.flush(); delay(20);
    }
}

void setup()
{
    Serial.begin(115200);
    delay(6000);
    Serial.println("S3ClockGates");
    counters();
    for (int n = 0; sizeof blocks / sizeof *blocks > n; ++n) gate(n);
    Serial.println("end");
}

void loop() { delay(1000); }
