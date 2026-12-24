// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// How long an ESP32-C3's and ESP32-C6's RSA clears its memory after a reset and after its memory's power comes back; and on the ESP32-C6,
// what its peripherals do without the function clocks that the PCR gives them (PCR_x_SCLK_CONF_REG and the like, bit 22): whether registers
// read and take writes, and whether timers count; and the registers of those that need the function clock, after a reset. In CPU cycles
// at 160 MHz.

struct Function { const char* name; uint32_t conf, clock, address, first, second, base, last; };

static volatile uint32_t& Reg(uint32_t address) { return *(volatile uint32_t*)address; }
static portMUX_TYPE lock = portMUX_INITIALIZER_UNLOCKED;
static inline uint32_t cycles() { return ESP.getCycleCount(); }
static void say(const char* text) { delay(10); Serial.println(text); Serial.flush(); delay(5); }
static void set(uint32_t address, int bit, bool on) { Reg(address) = Reg(address) & ~(1u << bit) | (uint32_t)on << bit; }

#if CONFIG_IDF_TARGET_ESP32C6
static const uint32_t Rsa = 0x6008A000, RsaClock = 0x600960D0, RsaReset = 0x600960D0, RsaPower = 0x600960D4, PowerOn = 2, DsReset = 0x600960E0;
static const int RsaClockBit = 0, RsaResetBit = 1, DsBit = 1;
#else
static const uint32_t Rsa = 0x6003C000, RsaClock = 0x600C0014, RsaReset = 0x600C001C, RsaPower = 0x600C0038, PowerOn = 0, DsReset = 0x600C001C;
static const int RsaClockBit = 3, RsaResetBit = 3, DsBit = 4;
#endif

static void IRAM_ATTR clearing(const char* name, bool reset, bool power)
{
    portENTER_CRITICAL(&lock);
    if (power) Reg(RsaPower) = 1;
    if (reset) set(RsaReset, RsaResetBit, true);
    uint32_t start = cycles(); while (1600 > cycles() - start) { }
    volatile uint32_t &clean = Reg(Rsa + 0x808), &m = Reg(Rsa + 0x800);
    if (power) Reg(RsaPower) = PowerOn;
    if (reset) set(RsaReset, RsaResetBit, false);
    uint32_t from = cycles();
    m = 0x1111; uint32_t early = m;
    while (!(clean & 1) && 100000 > cycles() - from) { }
    uint32_t took = cycles() - from;
    m = 0x2222; uint32_t late = m;
    portEXIT_CRITICAL(&lock);
    char text[120]; snprintf(text, sizeof text, "RSA after %s, M' written at once %x and later %x; memory cleared: %u", name, (unsigned)early, (unsigned)late, (unsigned)took); say(text);
}

#if CONFIG_IDF_TARGET_ESP32C6
static const Function functions[] = {
    { "UART0", 0x60096000, 0x60096004, 0x60000014, 0x123, 0x345, 0, 0 }, { "UART1", 0x6009600C, 0x60096010, 0x60001014, 0x123, 0x345, 0, 0 },
    { "I2C0", 0x60096020, 0x60096024, 0x60004000, 0x55, 0xAA, 0, 0 }, { "RMT", 0x6009602C, 0x60096030, 0x60006048, 0x400040, 0x120034, 0, 0 },
    { "LEDC", 0x60096034, 0x60096038, 0x60007004, 0x123, 0x321, 0x60007000, 0xFC }, { "TIMG1", 0x60096048, 0x6009604C, 0x60009010, 0x1111, 0x2222, 0, 0 },
    { "TWAI0", 0x6009605C, 0x60096060, 0x6000B018, 0x5, 0xA, 0x6000B000, 0x7C }, { "TWAI1", 0x60096064, 0x60096068, 0x6000D018, 0x5, 0xA, 0x6000D000, 0x7C },
    { "I2S0", 0x6009606C, 0x60096070, 0x6000C064, 0x123, 0x321, 0, 0 }, { "MCPWM0", 0x6009609C, 0x600960A0, 0x60014004, 0x1234, 0x4321, 0x60014000, 0x12C },
    { "SPI2", 0x600960C0, 0x600960C4, 0x60081004, 0x12345678, 0x9ABCDEF0, 0, 0 } };
static uint32_t kept[128];

static void IRAM_ATTR function(const Function& f)
{
    char text[160]; int count = 0;
    portENTER_CRITICAL(&lock);
    uint32_t conf = Reg(f.conf), clock = Reg(f.clock);
    Reg(f.conf) = 1; Reg(f.clock) = clock | 1 << 22 | (0x600960A0 == f.clock) << 20; // MCPWM's clock 0 is none
    Reg(f.address) = f.first; uint32_t on = Reg(f.address);
    set(f.conf, 0, false); uint32_t bus = Reg(f.address); Reg(f.address) = f.second; set(f.conf, 0, true); uint32_t kept0 = Reg(f.address);
    Reg(f.address) = f.first;
    set(f.clock, 22, false); uint32_t off = Reg(f.address); Reg(f.address) = f.second; uint32_t written = Reg(f.address);
    set(f.conf, 0, false); uint32_t both = Reg(f.address); set(f.conf, 0, true);
    set(f.clock, 22, true); uint32_t again = Reg(f.address);
    if (f.base)
    {
        set(f.conf, 1, true); set(f.conf, 1, false);
        for (uint32_t offset = 0; f.last >= offset; offset += 4) kept[count++] = Reg(f.base + offset);
    }
    Reg(f.conf) = conf; Reg(f.clock) = clock;
    portEXIT_CRITICAL(&lock);
    snprintf(text, sizeof text, "%s (%x): on %x, bus clock off %x, kept %x; function clock off %x, written %x, bus clock off too %x, on again %x", f.name, (unsigned)clock, (unsigned)on,
        (unsigned)bus, (unsigned)kept0, (unsigned)off, (unsigned)written, (unsigned)both, (unsigned)again);
    say(text);
    if (0 == count) return;
    int length = snprintf(text, sizeof text, "%s after its reset:", f.name);
    for (int n = 0; count > n; ++n)
        if (kept[n])
        {
            length += snprintf(text + length, sizeof text - length, " %x=%x", 4 * n, (unsigned)kept[n]);
            if (120 < length) { say(text); length = snprintf(text, sizeof text, "%s and:", f.name); }
        }
    say(text);
}

static uint32_t timer1() { Reg(0x6000900C) = 1; for (int k = 0; 100 > k && Reg(0x6000900C) >> 31; ++k) { } return Reg(0x60009004); }
static uint32_t systimer() { Reg(0x6000A004) = 1u << 30; for (int k = 0; 100 > k && !(Reg(0x6000A004) >> 29 & 1); ++k) { } return Reg(0x6000A044); }
static uint32_t ledc() { return Reg(0x600070A4); }

static void IRAM_ATTR counter(const char* name, uint32_t gate, int bit, uint32_t (*count)())
{
    portENTER_CRITICAL(&lock);
    uint32_t c0 = count(), from = cycles(); while (160000 > cycles() - from) { } uint32_t c1 = count();
    set(gate, bit, false);
    from = cycles(); while (160000 > cycles() - from) { }
    set(gate, bit, true);
    uint32_t c2 = count(); from = cycles(); while (160000 > cycles() - from) { } uint32_t c3 = count();
    portEXIT_CRITICAL(&lock);
    char text[120]; snprintf(text, sizeof text, "%s counts in 1 ms: %u, with the clock off: %u, after: %u", name, (unsigned)(c1 - c0), (unsigned)(c2 - c1), (unsigned)(c3 - c2));
    say(text);
}

static void counters()
{
    Reg(0x60096048) = 1; Reg(0x60096034) = 1;
    // Timer group 1's timer at 80 MHz / 80, and LEDC's timer 0 of 14 bits (DUTY_RES, bits 0 to 4) at 80 MHz / 80 (CLK_DIV, bits 5 to 22, with 8 fraction bits).
    Reg(0x6009604C) = 1 << 22 | 1 << 20; Reg(0x60096038) = 1 << 22 | 1 << 20;
    Reg(0x60009000) = 0; Reg(0x60009018) = 0; Reg(0x6000901C) = 0; Reg(0x60009020) = 1; Reg(0x60009000) = 1u << 31 | 1u << 30 | 80 << 13 | 1 << 12;
    Reg(0x600070A0) = 1u << 24; Reg(0x600070A0) = 14 | 80 << 13; Reg(0x600070A0) = 14 | 80 << 13 | 1 << 26;
    delay(1);
    counter("TIMG1, bus clock", 0x60096048, 0, timer1); counter("TIMG1, timer clock", 0x6009604C, 22, timer1);
    counter("LEDC, bus clock", 0x60096034, 0, ledc); counter("LEDC, function clock", 0x60096038, 22, ledc);
    counter("SYSTIMER, bus clock", 0x60096054, 0, systimer); counter("SYSTIMER, function clock", 0x60096058, 22, systimer);
}
#endif

void setup()
{
    Serial.begin(115200); Serial.setTxTimeoutMs(2000);
    delay(6000);
    Serial.println("ClockMore");
    set(DsReset, DsBit, false); set(RsaClock, RsaClockBit, true); set(RsaReset, RsaResetBit, false); Reg(RsaPower) = PowerOn; delay(1);
    for (int k = 0; 2 > k; ++k) { clearing("its reset", true, false); clearing("its power", false, true); clearing("both", true, true); }
#if CONFIG_IDF_TARGET_ESP32C6
    for (const Function& f : functions) function(f);
    counters();
#endif
    Serial.println("end");
}

void loop() { delay(1000); }
