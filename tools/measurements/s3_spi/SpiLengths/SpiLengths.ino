// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// What an ESP32-S3's SPI2 sends in full duplex for each length of data and each bit order, read back from its own MOSI pad
// (GPIO6); nothing is wired. Each line has the length, the order, W0 to W2 before, and W0 to W2 after.

#include "esp_rom_gpio.h"
#include "soc/spi_reg.h"
#include "soc/system_reg.h"
#include "soc/gpio_sig_map.h"

#define REG(name) SPI_##name##_REG(2)

static const uint32_t words[][3] = { { 0x0000C5B2, 0, 0 }, { 0x4D3A5E71, 0x8E24B7C6, 0x135792AC }, { 0xB2C5A18E, 0x71DB4839, 0xECA86D53 }, { 0xFFFFFFFF, 0xFFFFFFFF, 0xFFFFFFFF }, { 0, 0, 0 },
    { 0x01010101, 0x01010101, 0x01010101 }, { 0x80808080, 0x80808080, 0x80808080 } };

static void run(int bits, int order, const uint32_t *word, uint32_t clock)
{
    REG_WRITE(REG(CLOCK), clock);
    REG_WRITE(REG(CTRL), order << SPI_WR_BIT_ORDER_S | order << SPI_RD_BIT_ORDER_S);
    REG_WRITE(REG(MS_DLEN), bits - 1);
    for (int n = 0; 3 > n; ++n) REG_WRITE(REG(W0) + 4 * n, word[n]);
    REG_WRITE(REG(CMD), SPI_UPDATE);
    while (REG_READ(REG(CMD)) & SPI_UPDATE) { }
    REG_WRITE(REG(CMD), SPI_USR);
    while (REG_READ(REG(CMD)) & SPI_USR) { }
    Serial.printf("%d %d: %08x %08x %08x > %08x %08x %08x\n", bits, order, (unsigned)word[0], (unsigned)word[1], (unsigned)word[2],
        (unsigned)REG_READ(REG(W0)), (unsigned)REG_READ(REG(W0) + 4), (unsigned)REG_READ(REG(W0) + 8));
}

void setup()
{
    Serial.begin(115200);
    delay(5000);
    Serial.println("SpiLengths");
    REG_SET_BIT(SYSTEM_PERIP_CLK_EN0_REG, SYSTEM_SPI2_CLK_EN);
    REG_SET_BIT(SYSTEM_PERIP_RST_EN0_REG, SYSTEM_SPI2_RST);
    REG_CLR_BIT(SYSTEM_PERIP_RST_EN0_REG, SYSTEM_SPI2_RST);
    gpio_reset_pin(GPIO_NUM_6);
    gpio_set_direction(GPIO_NUM_6, GPIO_MODE_INPUT_OUTPUT);
    esp_rom_gpio_connect_out_signal(6, FSPID_OUT_IDX, false, false);
    esp_rom_gpio_connect_in_signal(6, FSPIQ_IN_IDX, false);
    REG_WRITE(REG(CLK_GATE), 7);
    REG_WRITE(REG(USER), SPI_USR_MOSI | SPI_USR_MISO | SPI_DOUTDIN | SPI_CS_SETUP | SPI_CS_HOLD);
    REG_WRITE(REG(USER1), 1 << 22);
    REG_WRITE(REG(MISC), 0x3E);
    const uint32_t slow = 15 << 18 | 49 << 12 | 24 << 6 | 49;
    for (int bits : { 1, 2, 3, 7, 8, 9, 10, 17, 25, 33, 41, 65 })
        for (int order = 0; 2 > order; ++order)
            for (auto &word : words) run(bits, order, word, slow);
    // A length of 1 after transactions that end in other levels, and a faster clock (1 MHz).
    const uint32_t quick = 3 << 18 | 19 << 12 | 9 << 6 | 19;
    for (int bits : { 1, 9, 17 })
        for (int order = 0; 2 > order; ++order)
            for (int first = 0; 7 > first; ++first)
            {
                run(8, 0, words[first], quick);
                run(bits, order, words[1], quick);
            }
    Serial.println("end");
}

void loop() { }
