// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// What an ESP32-S3's SPI2 does on its lines as a master, watched through its own pads: each clock mode, chip select's setup and
// hold, the clock's duty, the bit order, short transactions, dual and quad phases, and which bits a read puts where in the
// buffer. Nothing is wired: the pads are free header pins with their own pulls. A clock period is 10 us.

#include "esp_rom_gpio.h"
#include "soc/spi_reg.h"
#include "soc/system_reg.h"
#include "soc/gpio_sig_map.h"
#include "soc/gpio_reg.h"

#define REG(name) SPI_##name##_REG(2)

static const int clkPin = 5, dPin = 6, qPin = 9, wpPin = 10, hdPin = 11, cs0Pin = 12, cs1Pin = 13;
static const int pins[] = { cs0Pin, cs1Pin, clkPin, dPin, qPin, wpPin, hdPin };
static const int outputs[] = { FSPICS0_OUT_IDX, FSPICS1_OUT_IDX, FSPICLK_OUT_IDX, FSPID_OUT_IDX, FSPIQ_OUT_IDX, FSPIWP_OUT_IDX, FSPIHD_OUT_IDX };
static const uint32_t slow = 15 << 18 | 49 << 12 | 24 << 6 | 49, early = SPI_CS_SETUP, late = SPI_CS_HOLD, out = SPI_USR_MOSI, in = SPI_USR_MISO, both = SPI_DOUTDIN;

struct Event { uint32_t at; uint32_t what; };
static Event events[200];

// The registers of one transaction; the initial values are one byte out in mode 0, chip select 1 period early and late.
struct Setting
{
    uint32_t user = early | late | out, user1 = 1 << 22, user2 = 0, control = 0, clock = slow, misc = 0x3E, address = 0, bits = 8, word = 0xA5, gate = 7;
};

static void apply(const Setting &s)
{
    REG_WRITE(REG(CLK_GATE), s.gate);
    REG_WRITE(REG(CLOCK), s.clock);
    REG_WRITE(REG(USER), s.user);
    REG_WRITE(REG(USER1), s.user1);
    REG_WRITE(REG(USER2), s.user2);
    REG_WRITE(REG(CTRL), s.control);
    REG_WRITE(REG(MISC), s.misc);
    REG_WRITE(REG(ADDR), s.address);
    REG_WRITE(REG(MS_DLEN), s.bits - 1);
    for (int n = 0; 16 > n; ++n) REG_WRITE(REG(W0) + 4 * n, 0 == n ? s.word : 0x11111111 * n);
    REG_WRITE(REG(DMA_INT_CLR), 0xFFFFFFFF);
    REG_WRITE(REG(CMD), SPI_UPDATE);
    while (REG_READ(REG(CMD)) & SPI_UPDATE) { }
}

static uint32_t lines()
{
    uint32_t level = REG_READ(GPIO_IN_REG), result = 0;
    for (int n = 0; 7 > n; ++n) result = result << 1 | (level >> pins[n] & 1);
    return result;
}

static void show(uint32_t what)
{
    for (int n = 6; 0 <= n; --n) Serial.print((char)('0' + (what >> n & 1)));
}

// Runs the transaction; each event is the time in us and the lines CS0, CS1, CLK, D, Q, WP, HD, "done" the raw TRANS_DONE, and
// "idle" the end of USR.
static void run(const char *name, const Setting &s, int limitUs = 400)
{
    uint32_t mask = 0;
    for (int pin : pins) mask |= 1 << pin;
    uint32_t earlier = REG_READ(GPIO_IN_REG) & mask, from = lines();
    apply(s);
    delayMicroseconds(50);
    uint32_t last = REG_READ(GPIO_IN_REG) & mask, before = lines();
    int count = 0;
    bool done = false, idle = false;
    portDISABLE_INTERRUPTS();
    REG_WRITE(REG(CMD), SPI_USR);
    uint32_t began = esp_cpu_get_cycle_count(), at, limit = limitUs * 240;
    while ((at = esp_cpu_get_cycle_count() - began) < limit)
    {
        uint32_t now = REG_READ(GPIO_IN_REG) & mask;
        if (now != last && 200 > count) events[count++] = { at, now };
        last = now;
        if (!done && REG_READ(REG(DMA_INT_RAW)) & SPI_TRANS_DONE_INT_RAW) { done = true; if (200 > count) events[count++] = { at, 1u << 30 }; }
        if (!idle && !(REG_READ(REG(CMD)) & SPI_USR)) { idle = true; if (200 > count) events[count++] = { at, 1u << 31 }; }
    }
    portENABLE_INTERRUPTS();
    Serial.printf("%s: ", name);
    show(from);
    Serial.print(">");
    show(before);
    for (int n = 0; count > n; ++n)
    {
        Serial.printf(" %.1f:", events[n].at / 240.0);
        if (events[n].what >> 31) Serial.print("idle");
        else if (events[n].what >> 30) Serial.print("done");
        else for (int pin : pins) Serial.print((char)('0' + (events[n].what >> pin & 1)));
    }
    Serial.printf("\n  W0 %08x W1 %08x W2 %08x W8 %08x W15 %08x INT_RAW %x\n", (unsigned)REG_READ(REG(W0)), (unsigned)REG_READ(REG(W0) + 4), (unsigned)REG_READ(REG(W0) + 8),
        (unsigned)REG_READ(REG(W0) + 32), (unsigned)REG_READ(REG(W0) + 60), (unsigned)REG_READ(REG(DMA_INT_RAW)));
    Serial.flush();
}

static void pull(bool up)
{
    for (int pin : pins) { gpio_pullup_dis((gpio_num_t)pin); gpio_pulldown_dis((gpio_num_t)pin); if (up) gpio_pullup_en((gpio_num_t)pin); else gpio_pulldown_en((gpio_num_t)pin); }
}

// The data lines' inputs at constant levels.
static void feed(bool d, bool q, bool wp, bool hd)
{
    const int inputs[] = { FSPID_IN_IDX, FSPIQ_IN_IDX, FSPIWP_IN_IDX, FSPIHD_IN_IDX };
    const bool levels[] = { d, q, wp, hd };
    for (int n = 0; 4 > n; ++n) esp_rom_gpio_connect_in_signal(levels[n] ? GPIO_MATRIX_CONST_ONE_INPUT : GPIO_MATRIX_CONST_ZERO_INPUT, inputs[n], false);
}

void setup()
{
    Serial.begin(115200);
    delay(7000);
    Serial.println("SpiLines");
    REG_SET_BIT(SYSTEM_PERIP_CLK_EN0_REG, SYSTEM_SPI2_CLK_EN);
    REG_SET_BIT(SYSTEM_PERIP_RST_EN0_REG, SYSTEM_SPI2_RST);
    REG_CLR_BIT(SYSTEM_PERIP_RST_EN0_REG, SYSTEM_SPI2_RST);
    for (int n = 0; 7 > n; ++n)
    {
        gpio_reset_pin((gpio_num_t)pins[n]);
        gpio_set_direction((gpio_num_t)pins[n], GPIO_MODE_INPUT_OUTPUT);
        esp_rom_gpio_connect_out_signal(pins[n], outputs[n], false, false);
        REG_CLR_BIT(GPIO_FUNC0_OUT_SEL_CFG_REG + 4 * pins[n], GPIO_FUNC0_OEN_SEL);
    }
    Serial.printf("after reset: USER %08x USER1 %08x USER2 %08x CTRL %08x CLOCK %08x MISC %08x DLEN %08x GATE %08x\n", (unsigned)REG_READ(REG(USER)), (unsigned)REG_READ(REG(USER1)), (unsigned)REG_READ(REG(USER2)),
        (unsigned)REG_READ(REG(CTRL)), (unsigned)REG_READ(REG(CLOCK)), (unsigned)REG_READ(REG(MISC)), (unsigned)REG_READ(REG(MS_DLEN)), (unsigned)REG_READ(REG(CLK_GATE)));
    pull(true);

    // The four modes, with D's pad as Q's input: full duplex reads what is sent.
    esp_rom_gpio_connect_in_signal(dPin, FSPIQ_IN_IDX, false);
    for (int mode = 0; 4 > mode; ++mode)
    {
        Setting s;
        s.user |= in | both | (mode & 1 ? SPI_CK_OUT_EDGE : 0);
        s.misc |= mode & 2 ? SPI_CK_IDLE_EDGE : 0;
        char name[40];
        snprintf(name, sizeof name, "idle %d, out edge %d", mode >> 1, mode & 1);
        run(name, s);
        run(name, s);
    }
    for (int time : { 0, 1, 2, 3, 31 })
        for (int which = 0; 4 > which; ++which)
        {
            Setting s;
            s.bits = 2;
            s.user = out | (which & 1 ? early : 0) | (which & 2 ? late : 0);
            s.user1 = time << 17 | time << 22;
            char name[40];
            snprintf(name, sizeof name, "time %d, setup %d, hold %d", time, which & 1, which >> 1);
            run(name, s, 800);
        }
    const uint8_t duties[][3] = { { 49, 9, 49 }, { 49, 0, 49 }, { 49, 40, 49 }, { 49, 49, 49 }, { 49, 24, 30 }, { 49, 9, 30 }, { 49, 24, 9 }, { 50, 24, 50 }, { 50, 25, 50 } };
    for (auto &duty : duties)
        for (int phase = 0; 2 > phase; ++phase)
        {
            Setting s;
            s.bits = 3;
            s.clock = 15 << 18 | duty[0] << 12 | duty[1] << 6 | duty[2];
            s.user |= in | both | (phase ? SPI_CK_OUT_EDGE : 0);
            char name[60];
            snprintf(name, sizeof name, "N %d, H %d, L %d, out edge %d", duty[0], duty[1], duty[2], phase);
            run(name, s);
        }
    for (int bits : { 1, 3, 8, 12, 17 })
        for (int order = 0; 4 > order; ++order)
        {
            Setting s;
            s.bits = bits;
            s.word = 0x00C5B2;
            s.user |= in | both;
            s.control = order << SPI_WR_BIT_ORDER_S | order << SPI_RD_BIT_ORDER_S;
            char name[40];
            snprintf(name, sizeof name, "%d bits, order %d", bits, order);
            run(name, s);
        }
    {
        Setting s;
        s.user |= SPI_USR_COMMAND | SPI_USR_ADDR | SPI_USR_DUMMY | in | both;
        s.user2 = 6 << 28 | 0x2C5;
        s.user1 |= 10 << 27 | 2;
        s.address = 0xB6500000;
        run("command 7, address 11, dummy 3, both 8", s);
        s.user &= ~both;
        run("command 7, address 11, dummy 3, out 8, in 8", s, 500);
        s.control = 1 << SPI_WR_BIT_ORDER_S | 1 << SPI_RD_BIT_ORDER_S;
        run("the same, least significant first", s, 500);
        s.control = 0;
        s.user |= SPI_USR_DUMMY_IDLE;
        run("the same, the clock idle in the dummy", s, 500);
        s.user &= ~(out | SPI_USR_DUMMY_IDLE);
        s.user |= SPI_SIO;
        esp_rom_gpio_connect_in_signal(GPIO_MATRIX_CONST_ZERO_INPUT, FSPIQ_IN_IDX, false);
        esp_rom_gpio_connect_in_signal(GPIO_MATRIX_CONST_ONE_INPUT, FSPID_IN_IDX, false);
        run("SIO, in 8", s, 500);
        s = Setting();
        s.user |= SPI_USR_MOSI_HIGHPART | in | SPI_USR_MISO_HIGHPART;
        s.bits = 16;
        run("high part, out 16, in 16", s, 500);
        s.user = early | late;
        run("no phase", s);
        s.user = early | late | SPI_USR_DUMMY;
        run("only a dummy", s);
    }
    // Dual and quad, with each pull, to tell a line driven high from one let go.
    for (int up = 0; 2 > up; ++up)
    {
        pull(up);
        const char *side = up ? "pulled up" : "pulled down";
        char name[90];
        for (int width = 0; 3 > width; ++width)
        {
            Setting s;
            s.user |= SPI_USR_COMMAND | SPI_USR_ADDR | SPI_USR_DUMMY | (0 == width ? 0 : 1 == width ? SPI_FWRITE_DUAL : SPI_FWRITE_QUAD);
            s.control = 0 == width ? 0 : 1 == width ? SPI_FCMD_DUAL | SPI_FADDR_DUAL : SPI_FCMD_QUAD | SPI_FADDR_QUAD;
            s.user2 = 7 << 28 | 0x9C;
            s.user1 |= 7 << 27 | 1;
            s.address = 0x6A000000;
            snprintf(name, sizeof name, "%d lines, command, address, dummy, out, %s", 1 << width, side);
            run(name, s);
            s.control = 0;
            snprintf(name, sizeof name, "%d lines, only the data out, %s", 1 << width, side);
            run(name, s, 500);
            for (int line = 0; 4 > line; ++line)
            {
                feed(0 == line, 1 == line, 2 == line, 3 == line);
                s.user = early | late | in;
                s.control = 0 == width ? 0 : 1 == width ? SPI_FREAD_DUAL : SPI_FREAD_QUAD;
                snprintf(name, sizeof name, "%d lines, in, line %d high, %s", 1 << width, line, side);
                run(name, s);
            }
            for (int order = 1; 4 > order; ++order)
            {
                feed(true, false, false, false);
                s = Setting();
                s.word = 0x1B;
                s.user |= in | (0 == width ? 0 : 1 == width ? SPI_FWRITE_DUAL : SPI_FWRITE_QUAD);
                s.control = (0 == width ? 0 : 1 == width ? SPI_FREAD_DUAL : SPI_FREAD_QUAD) | order << SPI_WR_BIT_ORDER_S | order << SPI_RD_BIT_ORDER_S;
                snprintf(name, sizeof name, "%d lines, order %d, %s", 1 << width, order, side);
                run(name, s);
            }
        }
        for (uint32_t polarity : { SPI_D_POL, SPI_Q_POL, SPI_WP_POL, SPI_HOLD_POL })
        {
            Setting s;
            s.control = polarity;
            snprintf(name, sizeof name, "CTRL %08x, %s", (unsigned)polarity, side);
            run(name, s);
            s.control |= SPI_DUMMY_OUT;
            s.user |= SPI_USR_DUMMY;
            s.user1 |= 1;
            snprintf(name, sizeof name, "CTRL %08x, a dummy driven, %s", (unsigned)polarity, side);
            run(name, s);
        }
    }
    {
        Setting s;
        s.misc = 0x3C;
        run("CS0 and CS1", s);
        s.misc = 0x3C | 1 << 7;
        run("CS0 and CS1, CS0 active high", s);
        s.misc = 0x3E | SPI_CS_KEEP_ACTIVE;
        run("CS kept", s);
        run("CS kept again", s);
        s.misc = 0x3E;
        run("CS no longer kept", s);
        run("CS after it", s);
        s.misc = 0x3E | SPI_CK_DIS;
        run("the clock off", s);
        s.misc = 0x3E;
        s.gate = 3;
        run("the crystal's clock", s, 800);
    }
    Serial.println("end");
}

void loop() { }
