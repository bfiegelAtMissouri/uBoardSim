// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// The LCD side of the ESP32-S3's LCD and camera controller, by its registers. The pins have nothing wired to them: the CPU reads the pads that the LCD
// drives. LCD_PCLK is 160 kHz (LCD_CLK 640 kHz) for the
// waveforms, so that the CPU's loop sees each edge within a few hundredths of a clock. Times are in LCD_PCLK cycles from LCD_START.
#include "esp_private/gdma.h"
#include "esp_private/periph_ctrl.h"
#include "esp_rom_gpio.h"
#include "driver/gpio.h"
#include "soc/gpio_reg.h"
#include "soc/gpio_sig_map.h"
#include "soc/lcd_cam_reg.h"

static const int dataPins[8] = { 5, 6, 9, 10, 11, 12, 13, 18 };
static const int clockPin = 17, dcPin = 16, csPin = 15, hsyncPin = 14;

struct Descriptor { uint32_t head; uint8_t *buffer; Descriptor *next; };
static DMA_ATTR uint8_t sent[256];
static DMA_ATTR Descriptor outList[2];
static gdma_channel_handle_t outChannel;

struct Sample { uint32_t time, pins, status; };
static Sample samples[1500];
static int sampleCount;
static uint32_t startTime;
static const float cycles = 1500; // the CPU's in an LCD_PCLK at 160 kHz

// The state of the pads, LCD_START (bit 0), and the raw interrupts (LCD_VSYNC, LCD_TRANS_DONE).
static void IRAM_ATTR record(uint32_t start, float clocks)
{
    uint32_t last = ~0u, lastStatus = ~0u, length = (uint32_t)(clocks * cycles);
    int count = 0;
    portDISABLE_INTERRUPTS();
    REG_WRITE(LCD_CAM_LC_DMA_INT_CLR_REG, 0xF);
    samples[count++] = { 0, REG_READ(GPIO_IN_REG), 0 };
    last = samples[0].pins;
    uint32_t from = esp_cpu_get_cycle_count();
    if (start) REG_WRITE(LCD_CAM_LCD_USER_REG, start);
    startTime = from;
    uint32_t now;
    do
    {
        now = esp_cpu_get_cycle_count();
        uint32_t pins = REG_READ(GPIO_IN_REG), status = REG_READ(LCD_CAM_LC_DMA_INT_RAW_REG) << 1 | (REG_READ(LCD_CAM_LCD_USER_REG) >> 27 & 1);
        if (pins != last || status != lastStatus)
        {
            samples[count++] = { now - from, pins, status };
            last = pins;
            lastStatus = status;
        }
    } while (now - from < length && count < 1500);
    portENABLE_INTERRUPTS();
    sampleCount = count;
}

static void wave(const char *name, int pin, bool status)
{
    uint32_t level = 2;
    Serial.printf("  %s", name);
    int shown = 0;
    for (int n = 0; n < sampleCount && 60 > shown; ++n)
    {
        uint32_t now = (status ? samples[n].status : samples[n].pins) >> pin & 1;
        if (2 == level) Serial.printf(" %u:", (unsigned)now);
        else if (now != level) { Serial.printf(" %.2f", samples[n].time / cycles); ++shown; }
        level = now;
    }
    Serial.println();
}

static void waves(bool rgb)
{
    wave("PCLK", clockPin, false);
    if (rgb) { wave("HSYNC", hsyncPin, false); wave("VSYNC", csPin, false); wave("DE", dcPin, false); }
    else { wave("DC", dcPin, false); wave("CS", csPin, false); }
    // The data at the middle of the time between two changes.
    Serial.print("  data");
    uint32_t last = ~0u;
    int shown = 0;
    for (int n = 0; n < sampleCount && 60 > shown; ++n)
    {
        uint32_t value = 0;
        for (int bit = 0; bit < 8; ++bit) value |= (samples[n].pins >> dataPins[bit] & 1) << bit;
        // The pads change in one LCD_CLK edge, which a read can fall into: a value that lasts less than 0.05 clocks is not shown.
        bool brief = n + 1 < sampleCount && samples[n + 1].time - samples[n].time < 75 && samples[n + 1].pins != samples[n].pins;
        if (value != last && !brief) { Serial.printf(" %02x@%.2f", (unsigned)value, samples[n].time / cycles); last = value; ++shown; }
    }
    Serial.println();
    wave("START", 0, true); wave("LCD_VSYNC", 1, true); wave("TRANS_DONE", 2, true);
}

static void pad(int pin, int signal)
{
    gpio_set_direction((gpio_num_t)pin, GPIO_MODE_INPUT_OUTPUT); // LCD_DC and LCD_CS do not enable their pads themselves
    esp_rom_gpio_connect_out_signal(pin, signal, false, false);
    gpio_input_enable((gpio_num_t)pin);
}

static void link(Descriptor *d, uint8_t *buffer, int size, int length, bool eof, Descriptor *next)
{
    d->head = 1u << 31 | (eof ? 1u << 30 : 0) | length << 12 | size;
    d->buffer = buffer;
    d->next = next;
}

// Hands bytes to the LCD's channel, after LCD_RESET and the FIFO's.
static void feed(int length)
{
    gdma_stop(outChannel);
    gdma_reset(outChannel);
    REG_SET_BIT(LCD_CAM_LCD_USER_REG, LCD_CAM_LCD_RESET);
    REG_SET_BIT(LCD_CAM_LCD_MISC_REG, LCD_CAM_LCD_AFIFO_RESET);
    link(&outList[0], sent, length, length, true, NULL);
    if (length) gdma_start(outChannel, (intptr_t)&outList[0]);
    delayMicroseconds(20);
}

static const uint32_t CMD = LCD_CAM_LCD_CMD, DUMMY = LCD_CAM_LCD_DUMMY, DOUT = LCD_CAM_LCD_DOUT, GO = LCD_CAM_LCD_START, UPDATE = LCD_CAM_LCD_UPDATE,
    CMD2 = LCD_CAM_LCD_CMD_2_CYCLE_EN, ALWAYS = LCD_CAM_LCD_ALWAYS_OUT_EN, WIDE = LCD_CAM_LCD_2BYTE_EN;
static const uint32_t SLOW = 1u << 31 | 3u << 29 | 250u << 9 | 3, OUT_HIGH = LCD_CAM_LCD_CK_OUT_EDGE, IDLE_HIGH = LCD_CAM_LCD_CK_IDLE_EDGE;

struct Transaction { const char *name; uint32_t clock, user, misc, command; int bytes; uint32_t delays, dataDelays; };

static void i80(const struct Transaction &t)
{
    REG_WRITE(LCD_CAM_LCD_CTRL_REG, 0);
    REG_WRITE(LCD_CAM_LCD_CLOCK_REG, SLOW | t.clock);
    REG_WRITE(LCD_CAM_LCD_MISC_REG, t.misc | 17u << 1);
    REG_WRITE(LCD_CAM_LCD_CMD_VAL_REG, t.command);
    REG_WRITE(LCD_CAM_LCD_DLY_MODE_REG, t.delays);
    REG_WRITE(LCD_CAM_LCD_DATA_DOUT_MODE_REG, t.dataDelays);
    uint32_t user = t.user & ~GO;
    REG_WRITE(LCD_CAM_LCD_USER_REG, user | UPDATE);
    feed(t.bytes);
    REG_WRITE(LCD_CAM_LCD_USER_REG, user | UPDATE); // LCD_RESET drops an update under way
    delayMicroseconds(50);
    record(user | UPDATE | GO, 16 < t.bytes ? 44 : 26);
    Serial.printf("i80, %s: USER %08x MISC %08x\n", t.name, (unsigned)t.user, (unsigned)t.misc);
    waves(false);
    REG_WRITE(LCD_CAM_LCD_USER_REG, user | LCD_CAM_LCD_RESET);
}

static void transactions(void)
{
    const uint32_t blanks = LCD_CAM_LCD_BK_EN, dcCommand = LCD_CAM_LCD_CD_CMD_SET, dcDummy = LCD_CAM_LCD_CD_DUMMY_SET, dcData = LCD_CAM_LCD_CD_DATA_SET;
    const Transaction list[] = {
        { "a command", 0, CMD, 0, 0x2C, 0 },
        { "a command, clock high first", OUT_HIGH, CMD, 0, 0x2C, 0 },
        { "a command, clock idle high", IDLE_HIGH, CMD, 0, 0x2C, 0 },
        { "a command of 2 cycles", 0, CMD | CMD2, dcCommand, 0xA55A3C2C, 0 },
        { "a dummy", 0, DUMMY, dcDummy, 0x2C, 0 },
        { "4 bytes", 0, DOUT | 3, 0, 0, 4 },
        { "command, 3 dummies, 4 bytes", 0, CMD | DUMMY | 2u << 29 | DOUT | 3, dcData, 0x2C, 4 },
        { "command, dummy, bytes, all with DC, idle high", IDLE_HIGH | OUT_HIGH, CMD | DUMMY | DOUT | 3, dcCommand | dcDummy | dcData, 0x2C, 4 },
        { "DC idle high", 0, CMD | DOUT | 1, 1u << 31 | dcData, 0x2C, 2 },
        { "blanks of 1 and 1", 0, CMD | DOUT | 1, blanks, 0x2C, 2 },
        { "blanks of 4 and 3", 0, CMD | DOUT | 1, blanks | 3u << 6 | 2u << 12 | dcCommand, 0x2C, 2 },
        { "blanks of 4 and 3 without BK_EN", 0, CMD | DOUT | 1, 3u << 6 | 2u << 12, 0x2C, 2 },
        { "ALWAYS_OUT, 6 bytes, an EOF", 0, CMD | DOUT | ALWAYS, dcData, 0x2C, 6 },
        { "4 cycles, 2 bytes in the list", 0, DOUT | 3, 0, 0, 2 },
        { "2 cycles, 6 bytes in the list", 0, DOUT | 1, 0, 0, 6 },
        { "bits reversed", 0, CMD | DOUT | 3 | LCD_CAM_LCD_BIT_ORDER, 0, 0x2C, 4 },
        { "8BITS_ORDER", 0, CMD | DOUT | 3 | LCD_CAM_LCD_8BITS_ORDER, 0, 0x2C, 4 },
        { "8BITS_ORDER, 3 bytes", 0, DOUT | 2 | LCD_CAM_LCD_8BITS_ORDER, 0, 0, 4 },
        { "16 bits", 0, CMD | DOUT | 1 | WIDE, 0, 0x1234, 4 },
        { "16 bits, BYTE_ORDER", 0, CMD | DOUT | 1 | WIDE | LCD_CAM_LCD_BYTE_ORDER, 0, 0x1234, 4 },
        { "16 bits, BIT_ORDER", 0, CMD | DOUT | 1 | WIDE | LCD_CAM_LCD_BIT_ORDER, 0, 0x1234, 4 },
        { "16 bits, 8BITS_ORDER", 0, CMD | DOUT | 1 | WIDE | LCD_CAM_LCD_8BITS_ORDER, 0, 0x1234, 4 },
        { "delays by the rising edge", 0, CMD | DOUT | 1, dcData, 0x2C, 2, 0x55, 0x55555555 },
        { "delays by the falling edge", 0, CMD | DOUT | 1, dcData, 0x2C, 2, 0xAA, 0xAAAAAAAA },
        { "no phase at all", 0, 0, 0, 0, 0 },
    };
    for (auto &t : list) i80(t);
    REG_WRITE(LCD_CAM_LCD_DLY_MODE_REG, 0);
    REG_WRITE(LCD_CAM_LCD_DATA_DOUT_MODE_REG, 0);
}

// RGB mode: 4 by 3 pixels in 9 by 6, 8 bits.
static void rgb(const char *name, uint32_t clock, uint32_t misc, uint32_t control2, int frames, bool stop)
{
    REG_WRITE(LCD_CAM_LCD_CLOCK_REG, SLOW | clock);
    REG_WRITE(LCD_CAM_LCD_MISC_REG, misc | 17u << 1);
    REG_WRITE(LCD_CAM_LCD_CTRL_REG, 1u << 31 | 5u << 21 | 2u << 11 | 2);  // VT 6, VA 3, HB_FRONT 2
    REG_WRITE(LCD_CAM_LCD_CTRL1_REG, 8u << 20 | 3u << 8 | 1);            // HT 9, HA 4, VB_FRONT 1
    REG_WRITE(LCD_CAM_LCD_CTRL2_REG, control2);
    uint32_t user = DOUT | ALWAYS;
    REG_WRITE(LCD_CAM_LCD_USER_REG, user | UPDATE);
    feed(12 * frames);
    REG_WRITE(LCD_CAM_LCD_USER_REG, user | UPDATE);
    delayMicroseconds(50);
    record(user | UPDATE | GO, stop ? 80 : 130);
    Serial.printf("RGB, %s: CTRL2 %08x MISC %08x, %d frames of data\n", name, (unsigned)control2, (unsigned)misc, frames);
    waves(true);
    if (stop)
    {
        record(user | UPDATE, 80);
        Serial.println("  after LCD_START is cleared:");
        waves(true);
    }
    REG_WRITE(LCD_CAM_LCD_USER_REG, user | LCD_CAM_LCD_RESET);
}

static void frames(void)
{
    pad(hsyncPin, LCD_H_SYNC_IDX); pad(csPin, LCD_V_SYNC_IDX); pad(dcPin, LCD_H_ENABLE_IDX);
    const uint32_t next = LCD_CAM_LCD_NEXT_FRAME_EN, blanks = LCD_CAM_LCD_BK_EN, idleHigh = 1u << 7 | 1u << 23, hsyncAll = 1u << 9;
    rgb("one frame", 0, blanks, idleHigh | hsyncAll, 1, false);
    rgb("one frame, no BK_EN", 0, 0, idleHigh | hsyncAll, 1, false);
    rgb("HSYNC 2 wide at 3, VSYNC 2 lines, only in active lines", 0, blanks, 1 | 1u << 16 | 3u << 24, 1, false);
    rgb("DE idle high, clock high first", OUT_HIGH, blanks, idleHigh | hsyncAll | 1u << 8, 1, false);
    rgb("frame after frame", 0, blanks | next, idleHigh | hsyncAll, 3, true);
    rgb("frame after frame, data for one", 0, blanks | next, idleHigh | hsyncAll, 1, false);
    REG_WRITE(LCD_CAM_LCD_CTRL_REG, 0);
    pad(dcPin, LCD_DC_IDX); pad(csPin, LCD_CS_IDX);
}

static void ramp(void) { for (int n = 0; n < 256; ++n) sent[n] = n + 1; }

// Two pixels of each color, RGB565 with the low byte first.
static const uint16_t colors[] = { 0xF800, 0x07E0, 0x001F, 0xFFFF, 0x0000, 0xFFE0, 0x8410, 0x3A5C };
static int rgbColors(void)
{
    int at = 0;
    for (uint16_t c : colors) for (int twice = 0; twice < 2; ++twice) { sent[at++] = c; sent[at++] = c >> 8; }
    return at;
}
// Pairs of pixels in YUV422 (U Y V Y).
static int yuvColors(void)
{
    static const uint8_t pairs[][4] = { { 90, 81, 240, 81 }, { 54, 145, 34, 145 }, { 240, 41, 110, 41 }, { 128, 235, 128, 235 }, { 128, 16, 128, 16 },
        { 128, 126, 128, 100 }, { 0, 0, 0, 0 }, { 255, 255, 255, 255 } };
    memcpy(sent, pairs, sizeof pairs);
    return sizeof pairs;
}

// Conversions, 8 bits: the bytes on the lines from a list of colors.
static void conversions(void)
{
    const uint32_t on = 1u << 31, toYuv = 1u << 30, eight = 1u << 29, fullIn = 1u << 28, fullOut = 1u << 27, none = 3u << 22;
    struct { const char *name; bool rgb; uint32_t convert; } list[] = {
        { "RGB to YUV422", true, on | toYuv | eight | none | fullIn | fullOut }, { "RGB to YUV420", true, on | toYuv | eight | none | fullIn | fullOut | 1u << 24 },
        { "RGB to YUV411", true, on | toYuv | eight | none | fullIn | fullOut | 2u << 24 }, { "RGB to YUV422, 8BITS_DATA_INV", true, on | toYuv | eight | none | fullIn | fullOut | 1u << 20 },
        { "YUV422 to RGB", false, on | eight | none | fullIn | fullOut }, { "YUV422 to YUV420", false, on | toYuv | eight | 1u << 22 | fullIn | fullOut },
        { "YUV422 to YUV411", false, on | toYuv | eight | 2u << 22 | fullIn | fullOut }, { "none, 8BITS_DATA_INV", false, none | 1u << 20 },
    };
    for (auto &c : list)
    {
        int length = c.rgb ? rgbColors() : yuvColors();
        REG_WRITE(LCD_CAM_LCD_RGB_YUV_REG, c.convert);
        struct Transaction t = { c.name, 0, DOUT | (uint32_t)(length - 1), 0, 0, length };
        i80(t);
    }
    REG_WRITE(LCD_CAM_LCD_RGB_YUV_REG, 3u << 22);
}

void setup()
{
    Serial.begin(115200);
    delay(1500);
}

void loop()
{
    static bool open;
    if (!open)
    {
        open = true;
        periph_module_enable(PERIPH_LCD_CAM_MODULE);
        periph_module_reset(PERIPH_LCD_CAM_MODULE);
        gdma_channel_alloc_config_t out = { };
        out.direction = GDMA_CHANNEL_DIRECTION_TX;
        gdma_new_ahb_channel(&out, &outChannel);
        gdma_connect(outChannel, GDMA_MAKE_TRIGGER(GDMA_TRIG_PERIPH_LCD, 0));
        for (int bit = 0; bit < 8; ++bit) pad(dataPins[bit], LCD_DATA_OUT0_IDX + bit);
        pad(clockPin, LCD_PCLK_IDX);
        pad(dcPin, LCD_DC_IDX);
        pad(csPin, LCD_CS_IDX);
        pad(hsyncPin, LCD_H_SYNC_IDX);
        REG_WRITE(LCD_CAM_LCD_RGB_YUV_REG, 3u << 22);
    }
    Serial.println("\nESP32-S3 LCD controller");
    ramp();
    transactions();
    frames();
    conversions();
    Serial.println("done");
    delay(4000);
}
