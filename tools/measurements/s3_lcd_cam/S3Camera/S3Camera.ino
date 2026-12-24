// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// The camera side of the ESP32-S3's LCD and camera controller. The pins have nothing wired to them: the CPU drives the pads, one clock of
// CAM_PCLK at a time, and the camera takes its signals from the same pads.
#include "esp_private/gdma.h"
#include "esp_private/periph_ctrl.h"
#include "esp_rom_gpio.h"
#include "driver/gpio.h"
#include "soc/gdma_reg.h"
#include "soc/gpio_reg.h"
#include "soc/gpio_sig_map.h"
#include "soc/lcd_cam_reg.h"

static const int dataPins[8] = { 5, 6, 9, 10, 11, 12, 13, 18 };
static const int clockPin = 17, dePin = 16, vsyncPin = 15, hsyncPin = 14;
static const uint32_t CLOCK = 1u << 17, DE = 1u << 16, VSYNC = 1u << 15, HSYNC = 1u << 14, ALL = 0x7FE60;

struct Descriptor { uint32_t head; uint8_t *buffer; Descriptor *next; };
static DMA_ATTR uint8_t taken[256];
static DMA_ATTR Descriptor lists[4];
static uint8_t script[256];
static int shown = 160;
static gdma_channel_handle_t channel;
static int channelNumber, clocks, events;
static uint32_t lastRaw, lastDma, idle;

static void IRAM_ATTR look(void)
{
    uint32_t raw = REG_READ(LCD_CAM_LC_DMA_INT_RAW_REG) >> 2 & 3, dma = REG_READ(GDMA_IN_INT_RAW_CH0_REG + 0xC0 * channelNumber) & 0x3;
    if ((raw != lastRaw || dma != lastDma) && 12 > events++) Serial.printf(" [%d: %s%s%s%s]", clocks, raw & 1 ? "VSYNC " : "", raw & 2 ? "HS " : "", dma & 1 ? "DONE " : "", dma & 2 ? "EOF" : "");
    lastRaw = raw;
    lastDma = dma;
}

// One clock: the signals change with its fall.
static void IRAM_ATTR tick(uint8_t value, uint32_t signals)
{
    uint32_t pins = signals ^ idle;
    for (int bit = 0; bit < 8; ++bit) pins |= (uint32_t)(value >> bit & 1) << dataPins[bit];
    REG_WRITE(GPIO_OUT_W1TC_REG, ALL & ~pins);
    REG_WRITE(GPIO_OUT_W1TS_REG, pins);
    delayMicroseconds(1);
    REG_WRITE(GPIO_OUT_W1TS_REG, CLOCK);
    delayMicroseconds(1);
    ++clocks;
    look();
}

struct Setting { const char *name; uint32_t control, control1, convert; int width, height, frames, vsync, gap; };

static void run(const struct Setting &c, const uint8_t *data, uint32_t inverted, bool startLate, bool hsyncMode, bool endPulse)
{
    gdma_stop(channel);
    gdma_reset(channel);
    memset(taken, 0xEE, sizeof taken);
    for (int n = 0; n < 4; ++n) lists[n] = { 1u << 31 | 64, taken + 64 * n, n < 3 ? &lists[n + 1] : NULL };
    idle = inverted;
    clocks = events = 0;
    lastRaw = lastDma = 0;
    REG_WRITE(GPIO_OUT_W1TC_REG, ALL);
    REG_WRITE(GPIO_OUT_W1TS_REG, idle);
    REG_WRITE(LCD_CAM_CAM_CTRL_REG, 3u << 29 | 2u << 9 | c.control);
    REG_WRITE(LCD_CAM_CAM_RGB_YUV_REG, c.convert ? c.convert : 3u << 22);
    REG_WRITE(LCD_CAM_CAM_CTRL1_REG, c.control1 | LCD_CAM_CAM_RESET);
    REG_WRITE(LCD_CAM_CAM_CTRL1_REG, c.control1 | LCD_CAM_CAM_AFIFO_RESET);
    REG_WRITE(LCD_CAM_LC_DMA_INT_CLR_REG, 0xF);
    REG_WRITE(GDMA_IN_INT_CLR_CH0_REG + 0xC0 * channelNumber, 0x3FF);
    gdma_start(channel, (intptr_t)&lists[0]);
    Serial.printf("%s: CTRL %x CTRL1 %x RGB_YUV %x, %d by %d\n ", c.name, (unsigned)c.control, (unsigned)c.control1, (unsigned)c.convert, c.width, c.height);
    auto start = [&]() {
        REG_WRITE(LCD_CAM_CAM_CTRL_REG, 3u << 29 | 2u << 9 | c.control | LCD_CAM_CAM_UPDATE);
        REG_WRITE(LCD_CAM_CAM_CTRL1_REG, c.control1 | LCD_CAM_CAM_START);
        delayMicroseconds(5);
    };
    if (!startLate) start();
    // The camera needs some clocks after its start before it sees a VSYNC; the events count from here.
    for (int n = 0; n < 8; ++n) tick(0xA0 + n, 0);
    clocks = 0;
    for (int frame = 0; frame < c.frames; ++frame)
    {
        for (int n = 0; n < c.vsync; ++n) tick(0xF0 + n, VSYNC);
        for (int n = 0; n < 3; ++n) tick(0xE0 + n, 0);
        for (int y = 0; y < c.height; ++y)
        {
            if (startLate && 0 == frame && 1 == y) start();
            for (int x = 0; x < c.width; ++x)
            {
                tick(data[(y * c.width + x) % 256], DE | (hsyncMode ? HSYNC : 0));
                if (3 == x && c.gap) for (int n = 0; n < c.gap; ++n) tick(0xD0 + n, HSYNC);
            }
            for (int n = 0; n < 3; ++n) tick(0xC0 + n, 0);
        }
    }
    if (endPulse) for (int n = 0; n < c.vsync; ++n) tick(0xF8 + n, VSYNC);
    for (int n = 0; n < 6; ++n) tick(0xB0 + n, 0);
    delay(1);
    look();
    Serial.print("\n  lists");
    for (auto &d : lists) Serial.printf(" %u/%u/%u", (unsigned)(d.head >> 31), (unsigned)(d.head >> 30 & 1), (unsigned)(d.head >> 12 & 0xFFF));
    Serial.print("\n ");
    int last = sizeof taken;
    while (last && 0xEE == taken[last - 1]) --last;
    for (int n = 0; n < last && shown > n; ++n) Serial.printf(" %02x", taken[n]);
    Serial.println();
    REG_WRITE(LCD_CAM_CAM_CTRL1_REG, c.control1);
}

static void ramp(void) { for (int n = 0; n < 256; ++n) script[n] = n + 1; }

// Two pixels of each color, RGB565 with the low byte first.
static const uint16_t colors[] = { 0xF800, 0x07E0, 0x001F, 0xFFFF, 0x0000, 0xFFE0, 0x8410, 0x3A5C };
static int rgbColors(void)
{
    int at = 0;
    for (uint16_t c : colors) for (int twice = 0; twice < 2; ++twice) { script[at++] = c; script[at++] = c >> 8; }
    return at;
}
// Pairs of pixels in YUV422 (U Y V Y).
static int yuvColors(void)
{
    static const uint8_t pairs[][4] = { { 90, 81, 240, 81 }, { 54, 145, 34, 145 }, { 240, 41, 110, 41 }, { 128, 235, 128, 235 }, { 128, 16, 128, 16 },
        { 128, 126, 128, 100 }, { 0, 0, 0, 0 }, { 255, 255, 255, 255 } };
    memcpy(script, pairs, sizeof pairs);
    return sizeof pairs;
}

static void frames(void)
{
    const uint32_t eof = LCD_CAM_CAM_VS_EOF_EN, line = LCD_CAM_CAM_LINE_INT_EN;
    ramp();
    struct Setting plain = { "one frame", eof, 0, 0, 8, 3, 1, 2, 0 }, c;
    run(plain, script, 0, false, false, false);
    c = plain; c.name = "one frame and a VSYNC"; run(c, script, 0, false, false, true);
    c.name = "two frames and a VSYNC"; c.frames = 2; run(c, script, 0, false, false, true);
    c = plain; c.name = "started in the frame's second line"; c.frames = 2; run(c, script, 0, true, false, true);
    c = plain; c.name = "EOF by length 10"; c.control = 0; c.control1 = 9; run(c, script, 0, false, false, true);
    for (int n = 0; n < 4; ++n) { c = plain; c.name = "line interrupt"; c.control = eof | line; c.control1 = (uint32_t)n << 16; c.frames = 2; run(c, script, 0, false, false, true); }
    c = plain; c.name = "CLK_INV"; c.control1 = LCD_CAM_CAM_CLK_INV; run(c, script, 0, false, false, true);
    c = plain; c.name = "BIT_ORDER"; c.control = eof | LCD_CAM_CAM_BIT_ORDER; run(c, script, 0, false, false, true);
    c = plain; c.name = "BYTE_ORDER"; c.control = eof | LCD_CAM_CAM_BYTE_ORDER; run(c, script, 0, false, false, true);
    c = plain; c.name = "DE_INV, DE low"; c.control1 = LCD_CAM_CAM_DE_INV; run(c, script, DE, false, false, true);
    c = plain; c.name = "VSYNC_INV, VSYNC low"; c.control1 = LCD_CAM_CAM_VSYNC_INV; run(c, script, VSYNC, false, false, true);
    c = plain; c.name = "VSYNC low, not inverted"; run(c, script, VSYNC, false, false, true);
    c = plain; c.name = "2BYTE_EN"; c.control1 = LCD_CAM_CAM_2BYTE_EN; run(c, script, 0, false, false, true);
    c = plain; c.name = "2BYTE_EN, BYTE_ORDER"; c.control = eof | LCD_CAM_CAM_BYTE_ORDER; c.control1 = LCD_CAM_CAM_2BYTE_EN; run(c, script, 0, false, false, true);
    c = plain; c.name = "2BYTE_EN, BIT_ORDER"; c.control = eof | LCD_CAM_CAM_BIT_ORDER; c.control1 = LCD_CAM_CAM_2BYTE_EN; run(c, script, 0, false, false, true);
    c = plain; c.name = "DE low within a line, HSYNC high"; c.gap = 2; run(c, script, 0, false, false, true);
    c.name = "VH_DE_MODE, HSYNC over the line"; c.control1 = LCD_CAM_CAM_VH_DE_MODE_EN; run(c, script, 0, false, true, true);
    c = plain; c.name = "VH_DE_MODE, HSYNC low"; c.control1 = LCD_CAM_CAM_VH_DE_MODE_EN; run(c, script, 0, false, false, true);
    for (int threshold = 0; threshold < 8; threshold += 1)
        for (int width : { threshold, threshold + 1, threshold + 2 })
        {
            c = plain; c.name = "VSYNC filter"; c.height = 1; c.vsync = width;
            c.control = eof | (uint32_t)threshold << 1; c.control1 = LCD_CAM_CAM_VSYNC_FILTER_EN;
            Serial.printf("THRES %d, VSYNC %d clocks. ", threshold, width);
            run(c, script, 0, false, false, true);
        }
    c = plain; c.name = "more than the lists hold"; c.width = 100; c.height = 3; run(c, script, 0, false, false, true);
    c.name = "more than the lists hold, STOP_EN"; c.control = eof | LCD_CAM_CAM_STOP_EN; run(c, script, 0, false, false, true);
}

static void conversions(void)
{
    const uint32_t eof = LCD_CAM_CAM_VS_EOF_EN;
    const uint32_t on = 1u << 31, toYuv = 1u << 30, eight = 1u << 29, fullIn = 1u << 28, fullOut = 1u << 27, bt709 = 1u << 26, none = 3u << 22;
    for (int toRgb = 0; toRgb < 2; ++toRgb)
    {
        int length = toRgb ? yuvColors() : rgbColors();
        for (uint32_t range : { (uint32_t)0, fullIn, fullOut, fullIn | fullOut })
            for (uint32_t standard : { (uint32_t)0, bt709 })
            {
                struct Setting c = { toRgb ? "YUV422 to RGB" : "RGB to YUV422", eof, 0, on | (toRgb ? 0 : toYuv) | eight | none | range | standard, length, 1, 1, 2, 0 };
                Serial.printf("BT%d, %s in, %s out. ", standard ? 709 : 601, range & fullIn ? "full" : "limited", range & fullOut ? "full" : "limited");
                run(c, script, 0, false, false, true);
            }
    }
    int length = rgbColors();
    const uint32_t base = on | eight | fullIn | fullOut;
    struct Setting c = { "RGB to YUV420", eof, 0, base | toYuv | none | 1u << 24, length / 2, 2, 1, 2, 0 };
    run(c, script, 0, false, false, true);
    c.name = "RGB to YUV411"; c.convert = base | toYuv | none | 2u << 24; c.width = length; c.height = 1; run(c, script, 0, false, false, true);
    c.name = "RGB to YUV422, 8BITS_DATA_INV"; c.convert = base | toYuv | none | 1u << 21; run(c, script, 0, false, false, true);
    ramp();
    c = { "YUV422 to YUV420", eof, 0, base | toYuv | 1u << 22, 16, 2, 1, 2, 0 }; run(c, script, 0, false, false, true);
    c.name = "YUV422 to YUV411"; c.convert = base | toYuv | 2u << 22; run(c, script, 0, false, false, true);
    c.name = "YUV420 to YUV422"; c.convert = base | toYuv | 1u << 24; run(c, script, 0, false, false, true);
    c.name = "YUV420 to RGB"; c.convert = base | none | 1u << 24; run(c, script, 0, false, false, true);
    c.name = "YUV411 to YUV422"; c.convert = base | toYuv | 2u << 24; run(c, script, 0, false, false, true);
    c.name = "YUV411 to RGB"; c.convert = base | none | 2u << 24; run(c, script, 0, false, false, true);
    c.name = "8BITS_DATA_INV alone"; c.convert = none | 1u << 21; run(c, script, 0, false, false, true);
}

// 256 bytes from a generator (x = 1103515245 x + 12345, bits 16 to 23) through each conversion: YUV as it comes, and RGB565 as it comes and
// with every pixel twice.
static void tables(void)
{
    const uint32_t eof = LCD_CAM_CAM_VS_EOF_EN;
    const uint32_t on = 1u << 31, toYuv = 1u << 30, eight = 1u << 29, fullIn = 1u << 28, fullOut = 1u << 27, bt709 = 1u << 26, none = 3u << 22;
    shown = 256;
    for (int kind = 0; kind < 3; ++kind)
    {
        uint32_t x = 1;
        for (int n = 0; n < 256; ++n)
        {
            if (1 == kind && (n & 2)) { script[n] = script[n - 2]; continue; }
            x = 1103515245 * x + 12345;
            script[n] = x >> 16;
        }
        for (uint32_t range : { (uint32_t)0, fullIn, fullOut, fullIn | fullOut })
            for (uint32_t standard : { (uint32_t)0, bt709 })
            {
                struct Setting c = { 0 == kind ? "table YUV422 to RGB" : 1 == kind ? "table RGB twice to YUV422" : "table RGB to YUV422", eof, 0,
                    on | (0 == kind ? 0 : toYuv) | eight | none | range | standard, 256, 1, 1, 2, 0 };
                run(c, script, 0, false, false, true);
            }
    }
    shown = 160;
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
        gdma_channel_alloc_config_t in = { };
        in.direction = GDMA_CHANNEL_DIRECTION_RX;
        gdma_new_ahb_channel(&in, &channel);
        gdma_connect(channel, GDMA_MAKE_TRIGGER(GDMA_TRIG_PERIPH_CAM, 0));
        int group;
        gdma_get_group_channel_id(channel, &group, &channelNumber);
        int pins[] = { 5, 6, 9, 10, 11, 12, 13, 18, clockPin, dePin, vsyncPin, hsyncPin };
        int signals[] = { CAM_DATA_IN0_IDX, CAM_DATA_IN1_IDX, CAM_DATA_IN2_IDX, CAM_DATA_IN3_IDX, CAM_DATA_IN4_IDX, CAM_DATA_IN5_IDX, CAM_DATA_IN6_IDX, CAM_DATA_IN7_IDX,
            CAM_PCLK_IDX, CAM_H_ENABLE_IDX, CAM_V_SYNC_IDX, CAM_H_SYNC_IDX };
        for (int n = 0; n < 12; ++n)
        {
            gpio_set_direction((gpio_num_t)pins[n], GPIO_MODE_INPUT_OUTPUT);
            esp_rom_gpio_connect_in_signal(pins[n], signals[n], false);
        }
        // The high byte of 16 bits is the low byte's lines, inverted.
        for (int bit = 0; bit < 8; ++bit) esp_rom_gpio_connect_in_signal(dataPins[bit], CAM_DATA_IN8_IDX + bit, true);
    }
    Serial.println("\nESP32-S3 camera controller");
    frames();
    conversions();
    tables();
    Serial.println("done");
    delay(3000);
}
