// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// What an ESP32-C3's and ESP32-C6's peripherals do while their clock is off (the C3's SYSTEM_PERIP_CLK_EN0 and 1, the C6's CLK_EN in each
// PCR_x_CONF_REG) and while their reset is held: whether a register reads and takes writes, whether timers go on, what the registers read
// after the reset, and which resets hold the cryptographic engines. Registers: each chip's Technical Reference Manual and ESP-IDF's
// components/soc.

// A peripheral: its enable register and bit, its reset register and bit, a register to try, two values for it, and the block and the last
// offset of its registers (0: they are not listed).
struct Block { const char* name; uint32_t enable; int enableBit; uint32_t reset; int resetBit; uint32_t address, first, second, base, last; };

static volatile uint32_t& Reg(uint32_t address) { return *(volatile uint32_t*)address; }
static portMUX_TYPE lock = portMUX_INITIALIZER_UNLOCKED;
static inline uint32_t cycles() { return ESP.getCycleCount(); }

#if CONFIG_IDF_TARGET_ESP32C6
#define PCR(offset) 0x60096000 + offset, 0, 0x60096000 + offset, 1
static const Block blocks[] = {
    { "UART0", PCR(0x00), 0x60000014, 0x123, 0x345, 0x60000000, 0x9C }, { "UART1", PCR(0x0C), 0x60001014, 0x123, 0x345, 0x60001000, 0x9C },
    { "I2C0", PCR(0x20), 0x60004000, 0x55, 0xAA, 0x60004000, 0xF8 }, { "UHCI0", PCR(0x28), 0x60005000, 0x20, 0x40, 0x60005000, 0x80 },
    { "RMT", PCR(0x2C), 0x60006048, 0x400040, 0x120034, 0x60006000, 0xCC }, { "LEDC", PCR(0x34), 0x60007004, 0x123, 0x321, 0x60007000, 0xFC },
    { "TIMG0", PCR(0x3C), 0x60008010, 0x1111, 0x2222, 0x60008000, 0xFC }, { "TIMG1", PCR(0x48), 0x60009010, 0x1111, 0x2222, 0x60009000, 0xFC },
    { "SYSTIMER", PCR(0x54), 0x6000A030, 0x1111, 0x2222, 0, 0 },
    { "TWAI0", PCR(0x5C), 0x6000B018, 0x5, 0xA, 0x6000B000, 0x7C }, { "TWAI1", PCR(0x64), 0x6000D018, 0x5, 0xA, 0x6000D000, 0x7C },
    { "I2S0", PCR(0x6C), 0x6000C064, 0x123, 0x321, 0x6000C000, 0x80 }, { "SARADC", 0x60096080, 2, 0x60096080, 3, 0x6000E018, 0x1111, 0x2222, 0x6000E000, 0x78 },
    { "PCNT", PCR(0x94), 0x60012004, 0x1234, 0x4321, 0x60012000, 0xFC }, { "ETM", PCR(0x98), 0x60013018, 0x5, 0xA, 0, 0 },
    { "MCPWM0", PCR(0x9C), 0x60014004, 0x1234, 0x4321, 0x60014000, 0x12C },
    { "GDMA", PCR(0xBC), 0x60080220, 0x5, 0xA, 0x60080000, 0xD0 }, { "SPI2", PCR(0xC0), 0x60081004, 0x12345678, 0x9ABCDEF0, 0x60081000, 0xF0 },
    { "AES", PCR(0xC8), 0x60088000, 0x1111, 0x2222, 0x60088000, 0xB8 }, { "SHA", PCR(0xCC), 0x60089040, 0x1111, 0x2222, 0x60089000, 0x7C },
    { "RSA", PCR(0xD0), 0x6008A800, 0x1111, 0x2222, 0x6008A800, 0x30 }, { "ECC", PCR(0xD8), 0x6008B100, 0x1111, 0x2222, 0x6008B000, 0xFC } };
static const uint32_t DsReset = 0x600960E0, HmacReset = 0x600960E4, EccReset = 0x600960D8;
static const int DsBit = 1, HmacBit = 1;
static const uint32_t Aes = 0x60088000, Sha = 0x60089000, Rsa = 0x6008A000, Timg1 = 0x60009000, Systimer = 0x6000A000, Ledc = 0x60007000;
static const uint32_t RsaPower = 0x600960D4, PowerOn = 2;
#else
#define CLOCK0(bit) 0x600C0010, bit, 0x600C0018, bit
#define CLOCK1(bit) 0x600C0014, bit, 0x600C001C, bit
static const Block blocks[] = {
    { "UART0", CLOCK0(2), 0x60000014, 0x123, 0x345, 0x60000000, 0x80 }, { "UART1", CLOCK0(5), 0x60010014, 0x123, 0x345, 0x60010000, 0x80 },
    { "I2C0", CLOCK0(7), 0x60013000, 0x55, 0xAA, 0x60013000, 0xF8 }, { "UHCI0", CLOCK0(8), 0x60014000, 0x20, 0x40, 0x60014000, 0x80 },
    { "RMT", CLOCK0(9), 0x60016048, 0x400040, 0x120034, 0x60016000, 0xCC }, { "LEDC", CLOCK0(11), 0x60019004, 0x123, 0x321, 0x60019000, 0xFC },
    { "TIMG0", CLOCK0(13), 0x6001F010, 0x1111, 0x2222, 0x6001F000, 0xFC }, { "TIMG1", CLOCK0(15), 0x60020010, 0x1111, 0x2222, 0x60020000, 0xFC },
    { "SYSTIMER", CLOCK0(29), 0x60023030, 0x1111, 0x2222, 0, 0 }, { "TWAI0", CLOCK0(19), 0x6002B018, 0x5, 0xA, 0x6002B000, 0x7C },
    { "I2S0", CLOCK0(21), 0x6002D064, 0x123, 0x321, 0x6002D000, 0x80 }, { "SARADC", CLOCK0(28), 0x60040018, 0x1111, 0x2222, 0x60040000, 0x78 },
    { "GDMA", CLOCK1(6), 0x6003F220, 0x5, 0xA, 0x6003F000, 0x130 }, { "SPI2", CLOCK0(6), 0x60024004, 0x12345678, 0x9ABCDEF0, 0x60024000, 0xF0 },
    { "AES", CLOCK1(1), 0x6003A000, 0x1111, 0x2222, 0x6003A000, 0xB8 }, { "SHA", CLOCK1(2), 0x6003B040, 0x1111, 0x2222, 0x6003B000, 0x7C },
    { "RSA", CLOCK1(3), 0x6003C800, 0x1111, 0x2222, 0x6003C800, 0x30 } };
static const uint32_t DsReset = 0x600C001C, HmacReset = 0x600C001C;
static const int DsBit = 4, HmacBit = 5;
static const uint32_t Aes = 0x6003A000, Sha = 0x6003B000, Rsa = 0x6003C000, Timg1 = 0x60020000, Systimer = 0x60023000, Ledc = 0x60019000;
static const uint32_t RsaPower = 0x600C0038, PowerOn = 0;
#endif

static void set(uint32_t address, int bit, bool on) { Reg(address) = Reg(address) & ~(1u << bit) | (uint32_t)on << bit; }

static void say(const char* text)
{
    delay(10); Serial.println(text); Serial.flush(); delay(5);
}

static uint32_t kept[128];

static void IRAM_ATTR gate(const Block& b)
{
    char text[160];
    bool timers = !strncmp(b.name, "TIMG", 4), ticks = !strcmp(b.name, "SYSTIMER");
    portENTER_CRITICAL(&lock);
    uint32_t wasOn = Reg(b.enable), wasHeld = Reg(b.reset), before = Reg(b.address);
    set(b.enable, b.enableBit, true); set(b.reset, b.resetBit, false);
    uint32_t from = cycles(); while (1600 > cycles() - from) { } // RSA clears its memory
    Reg(b.address) = b.first; uint32_t on = Reg(b.address);
    set(b.enable, b.enableBit, false);
    uint32_t off = Reg(b.address);
    Reg(b.address) = b.second; uint32_t written = Reg(b.address);
    set(b.enable, b.enableBit, true);
    uint32_t back = Reg(b.address);
    uint32_t held = 0, taken = 0, after = 0; int count = 0;
    if (!ticks)
    {
        Reg(b.address) = b.first;
        set(b.reset, b.resetBit, true);
        held = Reg(b.address); Reg(b.address) = b.second; taken = Reg(b.address);
        set(b.reset, b.resetBit, false);
        after = Reg(b.address);
        if (b.base) for (uint32_t offset = 0; b.last >= offset; offset += 4) kept[count++] = Reg(b.base + offset);
        // A timer group's reset turns its flash boot watchdog on.
        if (timers) { Reg(b.base + 0x64) = 0x50D83AA1; Reg(b.base + 0x48) = 0; Reg(b.base + 0x64) = 0; }
    }
    else Reg(b.address) = before;
    Reg(b.enable) = wasOn; Reg(b.reset) = wasHeld;
    portEXIT_CRITICAL(&lock);
    snprintf(text, sizeof text, "%s without its clock: on %x, off %x, written %x, on again %x", b.name, (unsigned)on, (unsigned)off, (unsigned)written, (unsigned)back);
    say(text);
    if (ticks) return;
    snprintf(text, sizeof text, "%s in reset: held %x, written %x, after %x", b.name, (unsigned)held, (unsigned)taken, (unsigned)after);
    say(text);
    if (0 == count) return;
    int length = snprintf(text, sizeof text, "%s after its reset:", b.name);
    for (int n = 0; count > n; ++n)
        if (kept[n])
        {
            length += snprintf(text + length, sizeof text - length, " %x=%x", 4 * n, (unsigned)kept[n]);
            if (120 < length) { say(text); length = snprintf(text, sizeof text, "%s and:", b.name); }
        }
    say(text);
}

static uint32_t timer1() { Reg(Timg1 + 0x0C) = 1; for (int k = 0; 100 > k && Reg(Timg1 + 0x0C) >> 31; ++k) { } return Reg(Timg1 + 0x04); }
static uint32_t systimer() { Reg(Systimer + 0x04) = 1u << 30; for (int k = 0; 100 > k && !(Reg(Systimer + 0x04) >> 29 & 1); ++k) { } return Reg(Systimer + 0x44); }
static uint32_t ledc() { return Reg(Ledc + 0xA4); }

static const Block& named(const char* name)
{
    for (const Block& b : blocks) if (!strcmp(b.name, name)) return b;
    return blocks[0];
}

static void IRAM_ATTR counter(const char* name, uint32_t (*count)())
{
    const Block& b = named(name);
    portENTER_CRITICAL(&lock);
    uint32_t c0 = count(), from = cycles(); while (160000 > cycles() - from) { } uint32_t c1 = count();
    set(b.enable, b.enableBit, false);
    from = cycles(); while (160000 > cycles() - from) { }
    set(b.enable, b.enableBit, true);
    uint32_t c2 = count(); from = cycles(); while (160000 > cycles() - from) { } uint32_t c3 = count();
    portEXIT_CRITICAL(&lock);
    char text[120]; snprintf(text, sizeof text, "%s counts in 1 ms: %u, with its clock off: %u, after: %u", name, (unsigned)(c1 - c0), (unsigned)(c2 - c1), (unsigned)(c3 - c2));
    say(text);
}

static void counters()
{
    for (const char* name : { "TIMG1", "LEDC" }) { const Block& b = named(name); set(b.enable, b.enableBit, true); set(b.reset, b.resetBit, false); }
#if CONFIG_IDF_TARGET_ESP32C6
    Reg(0x60096038) = 1 << 22 | 1 << 20; Reg(0x6009604C) = 1 << 22 | 1 << 20; // the function clocks, from the 80 MHz PLL output
#endif
    Reg(Timg1) = 0; Reg(Timg1 + 0x18) = 0; Reg(Timg1 + 0x1C) = 0; Reg(Timg1 + 0x20) = 1; Reg(Timg1) = 1u << 31 | 1u << 30 | 80 << 13 | 1 << 12;
    // LEDC's timer 0: 14 bits at 80 MHz / 80 (CLK_DIV has 8 fraction bits).
#if CONFIG_IDF_TARGET_ESP32C6
    Reg(Ledc + 0xA0) = 1u << 24; Reg(Ledc + 0xA0) = 14 | 80 << 13; Reg(Ledc + 0xA0) = 14 | 80 << 13 | 1 << 26;
#else
    Reg(Ledc + 0xD0) = 1u << 31 | 1; Reg(Ledc + 0xA0) = 1u << 23; Reg(Ledc + 0xA0) = 14 | 80 << 12; Reg(Ledc + 0xA0) = 14 | 80 << 12 | 1 << 25;
#endif
    delay(1);
    counter("TIMG1", timer1); counter("LEDC", ledc); counter("SYSTIMER", systimer);
}

// The engines' registers while another's reset is held: written before it, then written in it.
static void IRAM_ATTR holds(const char* name, uint32_t reset, int bit)
{
    const uint32_t registers[] = { Aes, Sha + 0x40, Rsa + 0x800 };
    uint32_t held[3], taken[3], after[3];
    portENTER_CRITICAL(&lock);
    for (int n = 0; 3 > n; ++n) Reg(registers[n]) = 0x1111 * (n + 1);
    set(reset, bit, true);
    for (int n = 0; 3 > n; ++n) held[n] = Reg(registers[n]);
    for (int n = 0; 3 > n; ++n) { Reg(registers[n]) = 0x5555; taken[n] = Reg(registers[n]); }
    set(reset, bit, false);
    for (int n = 0; 3 > n; ++n) after[n] = Reg(registers[n]);
    portEXIT_CRITICAL(&lock);
    char text[160];
    snprintf(text, sizeof text, "%s's reset: AES %x, written %x, after %x; SHA %x, %x, %x; RSA %x, %x, %x", name, (unsigned)held[0], (unsigned)taken[0], (unsigned)after[0],
        (unsigned)held[1], (unsigned)taken[1], (unsigned)after[1], (unsigned)held[2], (unsigned)taken[2], (unsigned)after[2]);
    say(text);
}

void setup()
{
    Serial.begin(115200); Serial.setTxTimeoutMs(2000);
    delay(6000);
    Serial.println("ClockGates");
#if CONFIG_IDF_TARGET_ESP32C6
    char text[80]; snprintf(text, sizeof text, "PCR DS %x, HMAC %x, ECC %x", (unsigned)Reg(DsReset), (unsigned)Reg(HmacReset), (unsigned)Reg(EccReset)); say(text);
#else
    char text[80]; snprintf(text, sizeof text, "SYSTEM clocks %x %x, resets %x %x", (unsigned)Reg(0x600C0010), (unsigned)Reg(0x600C0014), (unsigned)Reg(0x600C0018), (unsigned)Reg(0x600C001C)); say(text);
#endif
    uint32_t dsWas = Reg(DsReset), hmacWas = Reg(HmacReset);
    set(DsReset, DsBit, false); set(HmacReset, HmacBit, false); Reg(RsaPower) = PowerOn;
    for (const Block& b : blocks) gate(b);
    counters();
    for (const char* name : { "AES", "SHA", "RSA" }) { const Block& b = named(name); set(b.enable, b.enableBit, true); set(b.reset, b.resetBit, false); }
    holds("DS", DsReset, DsBit); holds("HMAC", HmacReset, HmacBit);
    for (const char* name : { "AES", "SHA", "RSA" }) holds(name, named(name).reset, named(name).resetBit);
#if CONFIG_IDF_TARGET_ESP32C6
    set(EccReset, 0, true); holds("ECC", EccReset, 1);
#endif
    Reg(DsReset) = dsWas; Reg(HmacReset) = hmacWas;
    Serial.println("end");
}

void loop() { delay(1000); }
