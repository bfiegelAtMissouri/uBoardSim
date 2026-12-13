// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// The ESP32-S2's I2C, SPI, RMT, LEDC, and I2S through ESP-IDF's drivers: the simulator's tests run it, with a BME280 on I2C0 and
// a device on SPI2 that answers each byte with its complement, and compare what it prints with the models.

#include <stdio.h>
#include <string.h>
#include "driver/i2c_master.h"
#include "driver/spi_master.h"
#include "driver/rmt_tx.h"
#include "driver/ledc.h"
#include "driver/i2s_std.h"
#include "esp_heap_caps.h"
#include "esp_adc/adc_oneshot.h"
#include "esp_adc/adc_cali_scheme.h"

static void i2c(void)
{
    i2c_master_bus_config_t bus_config = {.i2c_port = 0, .sda_io_num = 8, .scl_io_num = 9,
        .clk_source = I2C_CLK_SRC_DEFAULT, .glitch_ignore_cnt = 7, .flags.enable_internal_pullup = true};
    i2c_master_bus_handle_t bus;
    ESP_ERROR_CHECK(i2c_new_master_bus(&bus_config, &bus));
    printf("i2c probe 0x76 %d 0x50 %d\n", (int)i2c_master_probe(bus, 0x76, 100), (int)i2c_master_probe(bus, 0x50, 100));
    i2c_device_config_t device_config = {.dev_addr_length = I2C_ADDR_BIT_LEN_7, .device_address = 0x76,
        .scl_speed_hz = 100000};
    i2c_master_dev_handle_t device;
    ESP_ERROR_CHECK(i2c_master_bus_add_device(bus, &device_config, &device));
    uint8_t reg = 0xD0, id = 0;
    esp_err_t err = i2c_master_transmit_receive(device, &reg, 1, &id, 1, 100);
    printf("i2c id %d 0x%02x\n", (int)err, id);
}

static void spi(void)
{
    spi_bus_config_t bus_config = {.mosi_io_num = 35, .miso_io_num = 37, .sclk_io_num = 36, .quadwp_io_num = -1,
        .quadhd_io_num = -1, .max_transfer_sz = 256};
    ESP_ERROR_CHECK(spi_bus_initialize(SPI2_HOST, &bus_config, SPI_DMA_CH_AUTO));
    spi_device_interface_config_t device_config = {.clock_speed_hz = 1000000, .mode = 0, .spics_io_num = 34,
        .queue_size = 1};
    spi_device_handle_t device;
    ESP_ERROR_CHECK(spi_bus_add_device(SPI2_HOST, &device_config, &device));
    // Four bytes through the buffer words, then 200 through DMA.
    for (int length = 4; 200 >= length; length += 196) {
        uint8_t *sent = heap_caps_malloc(length, MALLOC_CAP_DMA), *received = heap_caps_malloc(length, MALLOC_CAP_DMA);
        for (int i = 0; length > i; ++i) sent[i] = (uint8_t)i;
        spi_transaction_t transaction = {.length = 8 * length, .tx_buffer = sent, .rx_buffer = received};
        esp_err_t err = spi_device_transmit(device, &transaction);
        int right = 0;
        for (int i = 0; length > i; ++i) right += (uint8_t)~i == received[i];
        printf("spi %d bytes %d right %d\n", length, (int)err, right);
        free(sent);
        free(received);
    }
}

static void rmt(void)
{
    rmt_channel_handle_t channel;
    rmt_tx_channel_config_t config = {.gpio_num = 18, .clk_src = RMT_CLK_SRC_DEFAULT, .resolution_hz = 10000000,
        .mem_block_symbols = 64, .trans_queue_depth = 1};
    ESP_ERROR_CHECK(rmt_new_tx_channel(&config, &channel));
    rmt_encoder_handle_t encoder;
    rmt_bytes_encoder_config_t bytes = {.bit0 = {.level0 = 1, .duration0 = 3, .level1 = 0, .duration1 = 9},
        .bit1 = {.level0 = 1, .duration0 = 9, .level1 = 0, .duration1 = 3}, .flags.msb_first = 1};
    ESP_ERROR_CHECK(rmt_new_bytes_encoder(&bytes, &encoder));
    ESP_ERROR_CHECK(rmt_enable(channel));
    // 30 pixels: more symbols than the channel's 64-word block holds, so the driver refills it at the threshold.
    uint8_t pixels[90];
    for (int i = 0; 90 > i; ++i) pixels[i] = (uint8_t)(3 * i);
    rmt_transmit_config_t transmit = {.loop_count = 0};
    ESP_ERROR_CHECK(rmt_transmit(channel, encoder, pixels, sizeof pixels, &transmit));
    printf("rmt %d\n", (int)rmt_tx_wait_all_done(channel, 1000));
}

static void ledc(void)
{
    // 5 kHz at 10 bits from the APB clock on GPIO 17, 25 percent; 100 Hz at 10 bits from REF_TICK on GPIO 16, half.
    ledc_timer_config_t fast = {.speed_mode = LEDC_LOW_SPEED_MODE, .duty_resolution = LEDC_TIMER_10_BIT,
        .timer_num = LEDC_TIMER_0, .freq_hz = 5000, .clk_cfg = LEDC_USE_APB_CLK};
    ledc_timer_config_t slow = {.speed_mode = LEDC_LOW_SPEED_MODE, .duty_resolution = LEDC_TIMER_10_BIT,
        .timer_num = LEDC_TIMER_1, .freq_hz = 100, .clk_cfg = LEDC_USE_REF_TICK};
    printf("ledc timers %d %d\n", (int)ledc_timer_config(&fast), (int)ledc_timer_config(&slow));
    ledc_channel_config_t first = {.gpio_num = 17, .speed_mode = LEDC_LOW_SPEED_MODE, .channel = LEDC_CHANNEL_0,
        .timer_sel = LEDC_TIMER_0, .duty = 256};
    ledc_channel_config_t second = {.gpio_num = 16, .speed_mode = LEDC_LOW_SPEED_MODE, .channel = LEDC_CHANNEL_1,
        .timer_sel = LEDC_TIMER_1, .duty = 512};
    printf("ledc channels %d %d\n", (int)ledc_channel_config(&first), (int)ledc_channel_config(&second));
}

static void i2s(void)
{
    // 16-bit stereo at 8 kHz in the Philips format: left 0x1234, right 0x5678.
    i2s_chan_handle_t channel;
    i2s_chan_config_t channel_config = I2S_CHANNEL_DEFAULT_CONFIG(I2S_NUM_0, I2S_ROLE_MASTER);
    ESP_ERROR_CHECK(i2s_new_channel(&channel_config, &channel, NULL));
    i2s_std_config_t config = {.clk_cfg = I2S_STD_CLK_DEFAULT_CONFIG(8000),
        .slot_cfg = I2S_STD_PHILIPS_SLOT_DEFAULT_CONFIG(I2S_DATA_BIT_WIDTH_16BIT, I2S_SLOT_MODE_STEREO),
        .gpio_cfg = {.mclk = I2S_GPIO_UNUSED, .bclk = 4, .ws = 5, .dout = 6, .din = I2S_GPIO_UNUSED}};
    ESP_ERROR_CHECK(i2s_channel_init_std_mode(channel, &config));
    ESP_ERROR_CHECK(i2s_channel_enable(channel));
    static int16_t samples[512];
    for (int i = 0; 512 > i; i += 2) {
        samples[i] = 0x1234;
        samples[i + 1] = 0x5678;
    }
    size_t written = 0;
    esp_err_t err = i2s_channel_write(channel, samples, sizeof samples, &written, 1000);
    printf("i2s %d wrote %d\n", (int)err, (int)written);
}

static void adc(void)
{
    // ADC1 channel 2 is GPIO3; the test puts 1.5 V on it. 12 dB, the 13-bit one-shot width, and line-fitting
    // calibration from the eFuse.
    adc_oneshot_unit_handle_t unit;
    adc_oneshot_unit_init_cfg_t unit_config = { .unit_id = ADC_UNIT_1 };
    esp_err_t err = adc_oneshot_new_unit(&unit_config, &unit);
    adc_oneshot_chan_cfg_t channel_config = { .atten = ADC_ATTEN_DB_12, .bitwidth = ADC_BITWIDTH_13 };
    if (ESP_OK == err) err = adc_oneshot_config_channel(unit, ADC_CHANNEL_2, &channel_config);
    int raw = -1;
    if (ESP_OK == err) err = adc_oneshot_read(unit, ADC_CHANNEL_2, &raw);
    adc_cali_handle_t calibration;
    adc_cali_line_fitting_config_t calibration_config = { .unit_id = ADC_UNIT_1, .atten = ADC_ATTEN_DB_12, .bitwidth = ADC_BITWIDTH_13 };
    esp_err_t cali_err = adc_cali_create_scheme_line_fitting(&calibration_config, &calibration);
    int millivolts = -1;
    if (ESP_OK == cali_err) cali_err = adc_cali_raw_to_voltage(calibration, raw, &millivolts);
    printf("adc %d raw %d cali %d mv %d\n", (int)err, raw, (int)cali_err, millivolts);
}

void app_main(void)
{
    i2c();
    spi();
    rmt();
    ledc();
    i2s();
    adc();
    printf("done\n");
}
