// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// The ESP32-S3's SD/MMC host controller, card number 0, by its registers. The pins have nothing wired to them: the CPU reads the pads that the
// host drives, and plays the card on other pads, from which the GPIO matrix takes the host's inputs. The card's clock is 200 kHz.
// Times are in the card's clocks from the first rising edge at which the command's start bit is there.
#include "esp_private/periph_ctrl.h"
#include "esp_rom_gpio.h"
#include "driver/gpio.h"
#include "soc/gpio_reg.h"
#include "soc/gpio_sig_map.h"
#include "soc/sdmmc_reg.h"

static const int clockPin = 17, commandPin = 16, replyPin = 15, hostData[4] = { 5, 6, 9, 10 }, cardData[4] = { 11, 12, 13, 18 };
static const uint32_t START = 1u << 31, HOLD = 1u << 29, INIT = 1u << 15, WAIT = 1u << 13, AUTO_STOP = 1u << 12, WRITES = 1u << 10, DATA = 1u << 9,
    CHECK = 1u << 8, LONG = 1u << 7, REPLY = 1u << 6, UPDATE = 1u << 21, FIFO = DR_REG_SDMMC_BASE + 0x200;

struct Note { uint32_t clock, raw, status, dma; };
static Note notes[60];
static int noteCount;
static uint8_t onCommand[2600], onData[2600];     // the lines after each rising edge
static int clocks, commandStart;
static uint32_t cardLines[2600];                  // the card's levels, by clocks after the command's last bit: bit 0 CMD, bits 1 to 4 the data
static uint32_t allCard;
static DMA_ATTR uint8_t buffer[64];
static DMA_ATTR uint32_t descriptor[4];

static uint8_t crc7(const uint8_t *bytes, int count)
{
    uint8_t crc = 0;
    for (int n = 0; n < 8 * count; ++n)
    {
        uint8_t in = (bytes[n / 8] >> (7 - n % 8) & 1) ^ (crc >> 6 & 1);
        crc = (crc << 1 & 0x7F) ^ (in ? 0x09 : 0);
    }
    return crc;
}

static uint16_t crc16(const uint8_t *bits, int count)
{
    uint16_t crc = 0;
    for (int n = 0; n < count; ++n) { bool in = bits[n] ^ (crc >> 15); crc = crc << 1 ^ (in ? 0x1021 : 0); }
    return crc;
}

static void quiet(void) { for (auto &c : cardLines) c = 0x1F; }

static void put(int line, int at, int level)
{
    if (0 <= at && 2600 > at) cardLines[at] = level ? cardLines[at] | 1u << line : cardLines[at] & ~(1u << line);
}

// A reply of 6 or 17 bytes that begins some clocks after the command's end bit. The fault: 1 a wrong CRC, 2 another index, 3 an end bit of 0,
// 4 a transmission bit of 1.
static void reply(int at, uint8_t index, uint32_t argument, bool isLong, int fault)
{
    uint8_t bytes[17];
    int count = isLong ? 17 : 6;
    if (isLong)
    {
        bytes[0] = 0x3F;
        for (int n = 1; n < 16; ++n) bytes[n] = 0x10 + n;
        bytes[16] = crc7(bytes + 1, 15) << 1 | 1;
    }
    else
    {
        bytes[0] = 2 == fault ? index ^ 1 : index;
        if (4 == fault) bytes[0] |= 0x40;
        for (int n = 0; n < 4; ++n) bytes[1 + n] = argument >> (24 - 8 * n);
        bytes[5] = crc7(bytes, 5) << 1 | 1;
    }
    if (1 == fault) bytes[count - 1] ^= 0x10;
    if (3 == fault) bytes[count - 1] &= ~1;
    for (int n = 0; n < 8 * count; ++n) put(0, at + n, bytes[n / 8] >> (7 - n % 8) & 1);
}

// A block on 1 or 4 lines. The fault: 1 a wrong CRC, 2 an end bit of 0. Returns the clock after the end bit.
static int block(int at, int first, int length, int lines, int fault)
{
    int bits = 8 * length / lines;
    static uint8_t line[512];
    for (int d = 0; d < lines; ++d)
    {
        for (int n = 0; n < bits; ++n)
        {
            int bit = n * lines + (lines - 1 - d);
            line[n] = (uint8_t)(first + bit / 8) >> (7 - bit % 8) & 1;
        }
        uint16_t crc = crc16(line, bits) ^ (1 == fault ? 1 : 0);
        put(1 + d, at, 0);
        for (int n = 0; n < bits; ++n) put(1 + d, at + 1 + n, line[n]);
        for (int n = 0; n < 16; ++n) put(1 + d, at + 1 + bits + n, crc >> (15 - n) & 1);
        put(1 + d, at + 17 + bits, 2 == fault ? 0 : 1);
    }
    return at + 18 + bits;
}

// The card's answer to a written block: a start bit, the status, an end bit, and busy.
static void token(int at, int status, int busy)
{
    put(1, at, 0);
    for (int n = 0; n < 3; ++n) put(1, at + 1 + n, status >> (2 - n) & 1);
    put(1, at + 4, 1);
    for (int n = 0; n < busy; ++n) put(1, at + 5 + n, 0);
}

static void card(uint32_t lines)
{
    uint32_t set = (lines & 1) << replyPin;
    for (int d = 0; d < 4; ++d) set |= (lines >> (1 + d) & 1) << cardData[d];
    REG_WRITE(GPIO_OUT_W1TS_REG, set);
    REG_WRITE(GPIO_OUT_W1TC_REG, allCard & ~set);
}

// Sends a command and follows it for some clocks. The card's script begins after the command's 48 bits.
static void IRAM_ATTR run(uint32_t command, uint32_t argument, int length)
{
    REG_WRITE(SDMMC_RINTSTS_REG, ~0u);
    REG_WRITE(SDMMC_IDSTS_REG, ~0u);
    REG_WRITE(SDMMC_CMDARG_REG, argument);
    card(0x1F);
    clocks = noteCount = 0;
    commandStart = -1;
    uint32_t raw = 0, status = 0, dma = 0, limit = esp_cpu_get_cycle_count();
    bool clock = REG_READ(GPIO_IN_REG) >> clockPin & 1, first = true;
    portDISABLE_INTERRUPTS();
    REG_WRITE(SDMMC_CMD_REG, command | START | HOLD);
    while (clocks < length && 2600 > clocks && esp_cpu_get_cycle_count() - limit < 6000000)
    {
        uint32_t pins = REG_READ(GPIO_IN_REG);
        bool now = pins >> clockPin & 1;
        if (now != clock)
        {
            clock = now;
            if (now) ++clocks;
            else if (clocks)
            {
                // The host changes its lines at the rising edge, and the card changes its own at the falling one.
                int at = clocks - 1;
                onCommand[at] = pins >> commandPin & 1;
                uint32_t data = 0;
                for (int d = 0; d < 4; ++d) data |= (pins >> hostData[d] & 1) << d;
                onData[at] = data;
                if (0 > commandStart && !onCommand[at]) commandStart = at;
                if (0 <= commandStart && at - commandStart >= 47 && 2600 > at - commandStart - 47) card(cardLines[at - commandStart - 47]);
            }
        }
        uint32_t r = REG_READ(SDMMC_RINTSTS_REG) & 0xFFFF, s = REG_READ(SDMMC_STATUS_REG), i = REG_READ(SDMMC_IDSTS_REG);
        if (first || r != raw || s != status || i != dma)
        {
            first = false;
            if (60 > noteCount) notes[noteCount++] = { (uint32_t)clocks, r, s, i };
            raw = r; status = s; dma = i;
        }
    }
    portENABLE_INTERRUPTS();
    if (clocks && clock) --clocks; // the last clock's lines were not read
    card(0x1F);
}

static void show(const char *name, uint32_t command, bool data)
{
    Serial.printf("%s: CMD %08x\n  command", name, (unsigned)command);
    if (0 > commandStart) Serial.print(" none");
    else
    {
        for (int n = 0; n < 6; ++n)
        {
            unsigned byte = 0;
            for (int bit = 0; bit < 8; ++bit) byte = byte << 1 | onCommand[commandStart + 8 * n + bit];
            Serial.printf(" %02x", byte);
        }
        Serial.printf(" after %d clocks", commandStart);
        int again = -1;
        for (int n = commandStart + 48; n < clocks; ++n) if (!onCommand[n]) { again = n; break; }
        if (0 <= again)
        {
            Serial.printf("; at %d", again - commandStart);
            for (int n = 0; n < 6; ++n)
            {
                unsigned byte = 0;
                for (int bit = 0; bit < 8; ++bit) byte = byte << 1 | (again + 8 * n + bit < clocks ? onCommand[again + 8 * n + bit] : 1);
                Serial.printf(" %02x", byte);
            }
        }
    }
    Serial.printf("\n  clocks %d, RESP %08x %08x %08x %08x\n  events", clocks, (unsigned)REG_READ(SDMMC_RESP0_REG), (unsigned)REG_READ(SDMMC_RESP1_REG),
        (unsigned)REG_READ(SDMMC_RESP2_REG), (unsigned)REG_READ(SDMMC_RESP3_REG));
    int from = 0 > commandStart ? 0 : commandStart;
    for (int n = 0; n < noteCount; ++n) Serial.printf(" %d:%04x/%08x/%x", (int)notes[n].clock - from, (unsigned)notes[n].raw, (unsigned)notes[n].status, (unsigned)notes[n].dma);
    Serial.println();
    if (data)
    {
        int at = -1, last = -1;
        for (int n = 0; n < clocks; ++n) if (0xF != onData[n]) { if (0 > at) at = n; last = n; }
        Serial.printf("  data out");
        if (0 > at) Serial.print(" none");
        else { Serial.printf(" at %d:", at - from); for (int n = at; n <= last && 300 > n - at; ++n) Serial.printf("%s%x", (n - at) % 8 ? "" : " ", onData[n]); }
        Serial.printf("\n  TCBCNT %u TBBCNT %u\n", (unsigned)REG_READ(SDMMC_TCBCNT_REG), (unsigned)REG_READ(SDMMC_TBBCNT_REG));
    }
}

static bool update(void)
{
    REG_WRITE(SDMMC_CMD_REG, START | UPDATE | WAIT);
    for (int n = 0; n < 20000; ++n) if (!(REG_READ(SDMMC_CMD_REG) >> 31)) return true; else delayMicroseconds(1);
    Serial.println("  the clock's update does not end");
    return false;
}

static void bus(uint32_t clockRegister, uint32_t divider, uint32_t enable)
{
    REG_WRITE(SDMMC_CLKENA_REG, 0);
    update();
    REG_WRITE(SDMMC_CLOCK_REG, clockRegister);
    REG_WRITE(SDMMC_CLKDIV_REG, divider);
    REG_WRITE(SDMMC_CLKSRC_REG, 0);
    update();
    REG_WRITE(SDMMC_CLKENA_REG, enable);
    update();
}

// 160 MHz / 16 = 10 MHz.
static const uint32_t SLOW = 1u << 23 | 15u << 17 | 15u << 13 | 7u << 9 | 1;

static void clocksOut(const char *name, uint32_t clockRegister, uint32_t divider, uint32_t enable)
{
    bus(clockRegister, divider, enable);
    uint32_t highs = 0, edges = 0, reads = 0, from = esp_cpu_get_cycle_count(), firstEdge = 0, lastEdge = 0;
    bool level = REG_READ(GPIO_IN_REG) >> clockPin & 1;
    portDISABLE_INTERRUPTS();
    while (esp_cpu_get_cycle_count() - from < 2400000)
    {
        bool now = REG_READ(GPIO_IN_REG) >> clockPin & 1;
        ++reads;
        highs += now;
        if (now && !level) { lastEdge = esp_cpu_get_cycle_count(); if (!edges++) firstEdge = lastEdge; }
        level = now;
    }
    portENABLE_INTERRUPTS();
    Serial.printf("clock, %s: CLOCK %08x CLKDIV %u CLKENA %x: ", name, (unsigned)clockRegister, (unsigned)divider, (unsigned)enable);
    if (2 > edges) Serial.printf("none, %d\n", level);
    else Serial.printf("%.1f cycles, high %.2f\n", (float)(lastEdge - firstEdge) / (edges - 1), (float)highs / reads);
}

static void registers(const char *when)
{
    Serial.printf("registers %s:", when);
    for (uint32_t offset = 0; offset <= 0x110; offset += 4)
    {
        uint32_t value = REG_READ(DR_REG_SDMMC_BASE + offset);
        if (value) Serial.printf(" %x=%x", (unsigned)offset, (unsigned)value);
    }
    Serial.printf(" 800=%x\n", (unsigned)REG_READ(SDMMC_CLOCK_REG));
}

static uint32_t clockEnable = 1;

static void resetAll(void)
{
    REG_WRITE(SDMMC_CTRL_REG, 7);
    for (int n = 0; n < 1000 && (REG_READ(SDMMC_CTRL_REG) & 7); ++n) delayMicroseconds(10);
    bus(SLOW, 25, clockEnable); // the reset stops the clock
}

static void prepare(uint32_t control, uint32_t busMode, uint32_t blockSize, uint32_t bytes, bool wide)
{
    resetAll();
    REG_WRITE(SDMMC_CTRL_REG, control);
    REG_WRITE(SDMMC_BMOD_REG, busMode);
    REG_WRITE(SDMMC_BLKSIZ_REG, blockSize);
    REG_WRITE(SDMMC_BYTCNT_REG, bytes);
    REG_WRITE(SDMMC_CTYPE_REG, wide ? 1 : 0);
    REG_WRITE(SDMMC_FIFOTH_REG, 0u << 28 | 1u << 16 | 2);
    quiet();
}

static void contents(void)
{
    int words = REG_READ(SDMMC_STATUS_REG) >> 17 & 0x1FFF;
    Serial.printf("  FIFO");
    for (int n = 0; n < words && 16 > n; ++n) Serial.printf(" %08x", (unsigned)REG_READ(FIFO));
    Serial.printf(", STATUS %08x\n", (unsigned)REG_READ(SDMMC_STATUS_REG));
}

static void commands(void)
{
    prepare(0, 0, 512, 0, false);
    REG_WRITE(SDMMC_TMOUT_REG, 400u << 8 | 100);
    run(INIT | 0, 0, 220); show("CMD0 after 80 clocks", INIT, false);
    run(0, 0x12345678, 120); show("CMD0", 0, false);
    run(REPLY | CHECK | 8, 0x1AA, 260); show("CMD8, no reply", REPLY | CHECK | 8, false);
    for (int delay : { 0, 2, 5, 60, 99, 100, 101, 110 }) { quiet(); reply(delay, 8, 0x1AA, false, 0); run(REPLY | CHECK | 8, 0x1AA, 280); Serial.printf("reply after %d. ", delay); show("CMD8", REPLY | CHECK | 8, false); }
    const char *faults[] = { "", "wrong CRC", "another index", "end bit 0", "transmission bit 1" };
    for (int fault = 1; fault < 5; ++fault) { quiet(); reply(5, 8, 0x1AA, false, fault); run(REPLY | CHECK | 8, 0x1AA, 200); show(faults[fault], REPLY | CHECK | 8, false); }
    for (int fault = 1; fault < 5; ++fault) { quiet(); reply(5, 8, 0x1AA, false, fault); run(REPLY | 8, 0x1AA, 200); Serial.print("CRC not checked, "); show(faults[fault], REPLY | 8, false); }
    quiet(); reply(5, 0, 0, true, 0); run(REPLY | LONG | CHECK | 2, 0, 300); show("CMD2, long reply", REPLY | LONG | CHECK | 2, false);
    quiet(); reply(5, 0, 0, true, 1); run(REPLY | LONG | CHECK | 2, 0, 300); show("CMD2, long reply, wrong CRC", REPLY | LONG | CHECK | 2, false);
}

static void reads(void)
{
    const uint32_t read = REPLY | CHECK | DATA | WAIT | 17;
    for (int fault = 0; fault < 3; ++fault)
    {
        prepare(0, 0, 16, 16, false); reply(5, 17, 0x900, false, 0); block(70, 0x30, 16, 1, fault);
        run(read, 0, 400); show(0 == fault ? "read 16 bytes" : 1 == fault ? "read, wrong CRC" : "read, end bit 0", read, true); contents();
    }
    prepare(0, 0, 16, 16, false); reply(20, 17, 0x900, false, 0); block(5, 0x30, 16, 1, 0); run(read, 0, 400); show("read, data before the reply", read, true); contents();
    prepare(0, 0, 16, 16, true); reply(5, 17, 0x900, false, 0); block(70, 0x30, 16, 4, 0); run(read, 0, 300); show("read on 4 lines", read, true); contents();
    prepare(0, 0, 16, 16, false); reply(5, 17, 0x900, false, 0); run(read, 0, 700); show("read, no data", read, true); contents();
    prepare(0, 0, 16, 16, false); run(read, 0, 700); show("read, no reply", read, true); contents();
    prepare(0, 0, 16, 32, false); reply(5, 18, 0x900, false, 0); { int next = block(70, 0x30, 16, 1, 0); block(next + 4, 0x40, 16, 1, 0); reply(next + 230, 12, 0xB00, false, 0); }
    run(read + 1 | AUTO_STOP, 0, 620); show("read 2 blocks, CMD12 by itself", read + 1 | AUTO_STOP, true); contents();
    prepare(0, 0, 8, 6, false); reply(5, 17, 0x900, false, 0); block(70, 0x30, 8, 1, 0); run(read, 0, 300); show("read 6 bytes of a block of 8", read, true); contents();
}

static void writes(void)
{
    const uint32_t write = REPLY | CHECK | DATA | WRITES | WAIT | 24;
    struct { const char *name; int status, busy; bool wide; } list[] = { { "write 8 bytes", 2, 20, false }, { "write, CRC refused", 5, 0, false },
        { "write, no answer", -1, 0, false }, { "write on 4 lines", 2, 0, true } };
    for (auto &t : list)
    {
        prepare(0, 0, 8, 8, t.wide); reply(5, 24, 0x900, false, 0);
        // The block begins some clocks after the reply; the first run shows when, for the card's answer.
        int start = 0;
        for (int pass = 0; pass < 2; ++pass)
        {
            if (pass) { resetAll(); REG_WRITE(SDMMC_CTRL_REG, 0); if (0 <= t.status) token(start + (t.wide ? 16 : 64) + 18 + 2, t.status, t.busy); }
            REG_WRITE(FIFO, 0x44332211); REG_WRITE(FIFO, 0x88776655);
            run(write, 0, 700);
            if (!pass) { for (int n = commandStart + 48; n < clocks; ++n) if (0xF != onData[n]) { start = n - commandStart - 48; break; } }
        }
        show(t.name, write, true);
    }
    prepare(0, 0, 8, 8, false); reply(5, 24, 0x900, false, 0); run(write, 0, 700); show("write, empty FIFO", write, true);
}

static void dma(void)
{
    const uint32_t read = REPLY | CHECK | DATA | WAIT | 17, use = 1u << 25 | 1u << 5;
    for (int owned = 1; owned >= 0; --owned)
    {
        memset(buffer, 0xEE, sizeof buffer);
        prepare(use, 1u << 7 | 1u << 1, 16, 16, false);
        descriptor[0] = (uint32_t)owned << 31 | 1u << 4 | 1u << 3 | 1u << 2; descriptor[1] = 16; descriptor[2] = (uint32_t)buffer; descriptor[3] = 0;
        REG_WRITE(SDMMC_DBADDR_REG, (uint32_t)descriptor);
        reply(5, 17, 0x900, false, 0); block(70, 0x30, 16, 1, 0);
        run(read, 0, 400); show(owned ? "read by DMA" : "read by DMA, the CPU's descriptor", read, true);
        Serial.printf("  descriptor %08x, memory", (unsigned)descriptor[0]);
        for (int n = 0; n < 18; ++n) Serial.printf(" %02x", buffer[n]);
        Serial.println();
    }
}

void setup()
{
    Serial.begin(115200);
    delay(1500);
}

void loop()
{
    periph_module_enable(PERIPH_SDMMC_MODULE);
    periph_module_reset(PERIPH_SDMMC_MODULE);
    Serial.println("\nESP32-S3 SD/MMC host");
    registers("after a reset");
    auto out = [](int pin, int signal) { gpio_set_direction((gpio_num_t)pin, GPIO_MODE_INPUT); gpio_pullup_en((gpio_num_t)pin); esp_rom_gpio_connect_out_signal(pin, signal, false, false); };
    out(clockPin, SDHOST_CCLK_OUT_1_IDX);
    out(commandPin, SDHOST_CCMD_OUT_1_IDX);
    int outs[] = { SDHOST_CDATA_OUT_10_IDX, SDHOST_CDATA_OUT_11_IDX, SDHOST_CDATA_OUT_12_IDX, SDHOST_CDATA_OUT_13_IDX };
    allCard = 1u << replyPin;
    gpio_set_direction((gpio_num_t)replyPin, GPIO_MODE_INPUT_OUTPUT);
    esp_rom_gpio_connect_in_signal(replyPin, SDHOST_CCMD_IN_1_IDX, false);
    for (int d = 0; d < 4; ++d)
    {
        out(hostData[d], outs[d]);
        allCard |= 1u << cardData[d];
        gpio_set_direction((gpio_num_t)cardData[d], GPIO_MODE_INPUT_OUTPUT);
        esp_rom_gpio_connect_in_signal(cardData[d], outs[d], false);
    }
    card(0x1F);
    esp_rom_gpio_connect_in_signal(GPIO_MATRIX_CONST_ZERO_INPUT, SDHOST_CARD_DETECT_N_1_IDX, false);
    esp_rom_gpio_connect_in_signal(GPIO_MATRIX_CONST_ZERO_INPUT, SDHOST_CARD_WRITE_PRT_1_IDX, false);
    resetAll();
    registers("with a card's switches low");
    esp_rom_gpio_connect_in_signal(GPIO_MATRIX_CONST_ONE_INPUT, SDHOST_CARD_DETECT_N_1_IDX, false);
    esp_rom_gpio_connect_in_signal(GPIO_MATRIX_CONST_ONE_INPUT, SDHOST_CARD_WRITE_PRT_1_IDX, false);
    delay(100);
    registers("with them high");
    clocksOut("200 kHz", SLOW, 25, 1);
    clocksOut("divider 1", SLOW, 1, 1);
    clocksOut("divider 0", SLOW, 0, 1);
    clocksOut("divider 255", SLOW, 255, 1);
    clocksOut("crystal", SLOW & ~(1u << 23), 25, 1);
    clocksOut("160 MHz / 10", 1u << 23 | 9u << 17 | 9u << 13 | 4u << 9, 25, 1);
    clocksOut("high for 4 of 16", 1u << 23 | 15u << 17 | 15u << 13 | 11u << 9, 1, 1);
    clocksOut("low power", SLOW, 25, 0x10001);
    clocksOut("off", SLOW, 25, 0);
    bus(SLOW, 25, 1);
    commands();
    reads();
    writes();
    dma();
    clockEnable = 0x10001;
    prepare(0, 0, 512, 0, false); reply(5, 8, 0x1AA, false, 0); run(REPLY | CHECK | 8, 0x1AA, 280); show("low power, CMD8", REPLY | CHECK | 8, false);
    clockEnable = 1;
    registers("at the end");
    Serial.println("done");
    delay(3000);
}
