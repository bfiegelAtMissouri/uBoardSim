// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// What the ESP32-S3's I2S0 makes of PDM lines of known densities, which its sigma-delta modulator drives inside the chip.
#include "driver/gpio.h"
#include "driver/i2s_pdm.h"
#include "driver/sdm.h"
#include "esp_rom_gpio.h"
#include "soc/gpio_sig_map.h"

static const gpio_num_t otherPin = GPIO_NUM_11, inPin = GPIO_NUM_12;
static i2s_chan_handle_t receiver;
static int16_t samples[512];

static void openReceiver(uint32_t rate, bool stereo, i2s_pdm_dsr_t down)
{
    i2s_chan_config_t channel = I2S_CHANNEL_DEFAULT_CONFIG(I2S_NUM_0, I2S_ROLE_MASTER);
    i2s_new_channel(&channel, NULL, &receiver);
    i2s_pdm_rx_config_t config = { .clk_cfg = I2S_PDM_RX_CLK_DEFAULT_CONFIG(rate), .slot_cfg = I2S_PDM_RX_SLOT_DEFAULT_CONFIG(I2S_DATA_BIT_WIDTH_16BIT, stereo ? I2S_SLOT_MODE_STEREO : I2S_SLOT_MODE_MONO),
        .gpio_cfg = { .clk = otherPin, .din = inPin } };
    config.clk_cfg.dn_sample_mode = down;
    esp_err_t error = i2s_channel_init_pdm_rx_mode(receiver, &config);
    if (error) Serial.printf("  init_pdm_rx: %x\n", error);
}

static void average(int skip)
{
    size_t got;
    for (int n = 0; n < skip; ++n) i2s_channel_read(receiver, samples, sizeof samples, &got, 200);
    int64_t sum = 0;
    int low = 32767, high = -32768;
    for (int block = 0; block < 4; ++block)
    {
        i2s_channel_read(receiver, samples, sizeof samples, &got, 200);
        for (int n = 0; n < 512; ++n) sum += samples[n], low = min<int>(low, samples[n]), high = max<int>(high, samples[n]);
    }
    Serial.printf(" %d (%d to %d)", (int)(sum / 2048), low, high);
}

void setup()
{
    Serial.begin(115200);
    delay(6000);
    Serial.println("S3PdmIn");
    sdm_channel_handle_t modulator;
    sdm_config_t config = { .gpio_num = inPin, .clk_src = SDM_CLK_SRC_DEFAULT, .sample_rate_hz = 1000000 };
    sdm_new_channel(&config, &modulator);
    sdm_channel_enable(modulator);
    Serial.println("Mean sample (and range) by density in 256ths, down-sampling 8S and 16S");
    for (int density : { 8, 32, 64, 96, 112, 128, 144, 160, 192, 224, 248 })
    {
        sdm_channel_set_pulse_density(modulator, density - 128);
        Serial.printf("  %d:", density);
        for (i2s_pdm_dsr_t down : { I2S_PDM_DSR_8S, I2S_PDM_DSR_16S })
        {
            openReceiver(16000, false, down);
            gpio_input_enable(inPin);
            esp_rom_gpio_connect_in_signal(inPin, I2S0I_SD_IN_IDX, false);
            i2s_channel_enable(receiver);
            average(2);
            i2s_channel_disable(receiver);
            i2s_del_channel(receiver);
        }
        Serial.println();
    }
    Serial.println("Samples after the density changes from 64 to 192, 8S");
    sdm_channel_set_pulse_density(modulator, -64);
    openReceiver(16000, false, I2S_PDM_DSR_8S);
    gpio_input_enable(inPin);
    esp_rom_gpio_connect_in_signal(inPin, I2S0I_SD_IN_IDX, false);
    i2s_channel_enable(receiver);
    size_t got;
    for (int n = 0; n < 8; ++n) i2s_channel_read(receiver, samples, sizeof samples, &got, 200);
    sdm_channel_set_pulse_density(modulator, 64);
    for (int block = 0; block < 6; ++block)
    {
        i2s_channel_read(receiver, samples, sizeof samples, &got, 200);
        for (int n = 1; n < 500; ++n)
            if (2000 < samples[n] - samples[n - 1])
            {
                for (int k = max(0, n - 4); k < n + 12; ++k) Serial.printf(" %d", samples[k]);
                block = 6;
                break;
            }
    }
    Serial.println("\nend");
}

void loop() { delay(1000); }
