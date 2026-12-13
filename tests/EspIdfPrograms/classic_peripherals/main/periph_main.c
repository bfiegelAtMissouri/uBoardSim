// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// The classic ESP32's ADC, AES, RSA, I2C, RMT, and sleep, through ESP-IDF's drivers: the simulator's tests run it, with
// a BME280 on I2C0, and compare what it prints with the models.

#include <stdio.h>
#include <string.h>
#include "esp_adc/adc_oneshot.h"
#include "esp_adc/adc_cali.h"
#include "esp_adc/adc_cali_scheme.h"
#include "aes/esp_aes.h"
#include "mbedtls/bignum.h"
#include "esp_sleep.h"
#include "esp_timer.h"
#include "esp_system.h"
#include "driver/i2c_master.h"
#include "driver/rmt_tx.h"

static RTC_DATA_ATTR int boots;

static void print_mpi(const char *name, const mbedtls_mpi *value)
{
    char text[1100];
    size_t length = 0;
    mbedtls_mpi_write_string(value, 16, text, sizeof text, &length);
    printf("%s %s\n", name, text);
}

static void adc(void)
{
    adc_oneshot_unit_handle_t adc1, adc2;
    adc_oneshot_unit_init_cfg_t unit1 = {.unit_id = ADC_UNIT_1};
    adc_oneshot_unit_init_cfg_t unit2 = {.unit_id = ADC_UNIT_2};
    adc_oneshot_new_unit(&unit1, &adc1);
    adc_oneshot_new_unit(&unit2, &adc2);
    adc_oneshot_chan_cfg_t wide = {.atten = ADC_ATTEN_DB_12, .bitwidth = ADC_BITWIDTH_12};
    adc_oneshot_chan_cfg_t narrow = {.atten = ADC_ATTEN_DB_0, .bitwidth = ADC_BITWIDTH_10};
    adc_oneshot_config_channel(adc1, ADC_CHANNEL_0, &wide);    // GPIO 36
    adc_oneshot_config_channel(adc1, ADC_CHANNEL_6, &narrow);  // GPIO 34
    adc_oneshot_config_channel(adc2, ADC_CHANNEL_8, &wide);    // GPIO 25
    adc_cali_handle_t cali1, cali2;
    adc_cali_line_fitting_config_t line1 = {.unit_id = ADC_UNIT_1, .atten = ADC_ATTEN_DB_12,
        .bitwidth = ADC_BITWIDTH_12, .default_vref = 1100};
    adc_cali_line_fitting_config_t line2 = line1;
    line2.unit_id = ADC_UNIT_2;
    adc_cali_create_scheme_line_fitting(&line1, &cali1);
    adc_cali_create_scheme_line_fitting(&line2, &cali2);
    int raw, millivolts;
    int64_t before = esp_timer_get_time();
    adc_oneshot_read(adc1, ADC_CHANNEL_0, &raw);
    int64_t after = esp_timer_get_time();
    adc_cali_raw_to_voltage(cali1, raw, &millivolts);
    printf("adc1 ch0 raw %d mV %d us %d\n", raw, millivolts, (int)(after - before));
    adc_oneshot_read(adc1, ADC_CHANNEL_6, &raw);
    printf("adc1 ch6 raw %d\n", raw);
    adc_oneshot_read(adc2, ADC_CHANNEL_8, &raw);
    adc_cali_raw_to_voltage(cali2, raw, &millivolts);
    printf("adc2 ch8 raw %d mV %d\n", raw, millivolts);
}

static void aes(void)
{
    // FIPS-197 appendix C.1 and C.3.
    unsigned char key[32], plain[16], cipher[16], back[16];
    for (int i = 0; 32 > i; ++i) key[i] = (unsigned char)i;
    for (int i = 0; 16 > i; ++i) plain[i] = (unsigned char)(0x11 * i);
    for (int bits = 128; 256 >= bits; bits += 128) {
        esp_aes_context context;
        esp_aes_init(&context);
        esp_aes_setkey(&context, key, bits);
        esp_aes_crypt_ecb(&context, ESP_AES_ENCRYPT, plain, cipher);
        esp_aes_crypt_ecb(&context, ESP_AES_DECRYPT, cipher, back);
        esp_aes_free(&context);
        printf("aes%d ", bits);
        for (int i = 0; 16 > i; ++i) printf("%02x", cipher[i]);
        printf(" %s\n", 0 == memcmp(plain, back, 16) ? "back" : "wrong");
    }
}

static void rsa(void)
{
    mbedtls_mpi x, y, m, z, rr;
    mbedtls_mpi_init(&x); mbedtls_mpi_init(&y); mbedtls_mpi_init(&m); mbedtls_mpi_init(&z); mbedtls_mpi_init(&rr);
    // M = 2 ** 1023 + 1155 (odd), X = 3 ** 300, Y = 65537.
    mbedtls_mpi_lset(&m, 1);
    mbedtls_mpi_shift_l(&m, 1023);
    mbedtls_mpi_add_int(&m, &m, 1155);
    mbedtls_mpi_lset(&x, 3);
    mbedtls_mpi_lset(&y, 300);
    mbedtls_mpi_lset(&z, 3);
    mbedtls_mpi_exp_mod(&x, &z, &y, &m, &rr);   // X = 3 ** 300 mod M
    print_mpi("rsa x", &x);
    mbedtls_mpi_lset(&y, 65537);
    mbedtls_mpi_exp_mod(&z, &x, &y, &m, &rr);
    print_mpi("rsa exp", &z);
    mbedtls_mpi_mul_mpi(&z, &x, &x);
    print_mpi("rsa mul", &z);
    mbedtls_mpi_mod_mpi(&z, &z, &m);
    print_mpi("rsa mod", &z);
    mbedtls_mpi_free(&x); mbedtls_mpi_free(&y); mbedtls_mpi_free(&m); mbedtls_mpi_free(&z); mbedtls_mpi_free(&rr);
}

static void i2c(void)
{
    i2c_master_bus_config_t bus_config = {.i2c_port = 0, .sda_io_num = 21, .scl_io_num = 22,
        .clk_source = I2C_CLK_SRC_DEFAULT, .glitch_ignore_cnt = 7, .flags.enable_internal_pullup = true};
    i2c_master_bus_handle_t bus;
    ESP_ERROR_CHECK(i2c_new_master_bus(&bus_config, &bus));
    printf("i2c probe 0x76 %d 0x50 %d\n", (int)i2c_master_probe(bus, 0x76, 100), (int)i2c_master_probe(bus, 0x50, 100));
    i2c_device_config_t device_config = {.dev_addr_length = I2C_ADDR_BIT_LEN_7, .device_address = 0x76,
        .scl_speed_hz = 100000};
    i2c_master_dev_handle_t device;
    ESP_ERROR_CHECK(i2c_master_bus_add_device(bus, &device_config, &device));
    uint8_t reg = 0xD0, id = 0;
    int64_t before = esp_timer_get_time();
    esp_err_t err = i2c_master_transmit_receive(device, &reg, 1, &id, 1, 100);
    int64_t after = esp_timer_get_time();
    printf("i2c id %d 0x%02x us %d\n", (int)err, id, (int)(after - before));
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
    int64_t before = esp_timer_get_time();
    ESP_ERROR_CHECK(rmt_transmit(channel, encoder, pixels, sizeof pixels, &transmit));
    esp_err_t err = rmt_tx_wait_all_done(channel, 1000);
    int64_t after = esp_timer_get_time();
    printf("rmt %d us %d\n", (int)err, (int)(after - before));
}

void app_main(void)
{
    ++boots;
    printf("boot %d reset %d wakeup %d\n", boots, (int)esp_reset_reason(), (int)esp_sleep_get_wakeup_cause());
    if (1 < boots) {
        printf("done\n");
        return;
    }
    adc();
    aes();
    rsa();
    i2c();
    rmt();
    esp_sleep_enable_timer_wakeup(200000);
    int64_t before = esp_timer_get_time();
    esp_light_sleep_start();
    int64_t after = esp_timer_get_time();
    printf("light sleep wakeup %d us %d\n", (int)esp_sleep_get_wakeup_cause(), (int)(after - before));
    esp_sleep_enable_timer_wakeup(300000);
    printf("deep sleep\n");
    fflush(stdout);
    esp_deep_sleep_start();
}
