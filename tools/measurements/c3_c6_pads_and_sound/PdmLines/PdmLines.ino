// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// The PDM lines of an ESP32-C3's, ESP32-C6's, or ESP32-S3's I2S controller at a slow clock, on GPIO4 (the clock) and GPIO5 (the data), or
// on a Feather ESP32-S3's GPIO5 and GPIO6 (D5 and D6), with nothing wired to them, recorded by the CPU: with the converter from PCM, and with words sent as they are, which are read back. Built with the
// Arduino-ESP32 core. Registers: ESP32-C3 Technical Reference Manual, chapter 29. It prints its results every few seconds.
#include <driver/gpio.h>
#include <driver/i2s_pdm.h>
#include <esp_cpu.h>
#include <esp_task_wdt.h>

#if CONFIG_IDF_TARGET_ESP32C6
static const uint32_t InputRegister = 0x6009103C, I2sBase = 0x6000C000;
#elif CONFIG_IDF_TARGET_ESP32S3
static const uint32_t InputRegister = 0x6000403C, I2sBase = 0x6000F000;
#else
static const uint32_t InputRegister = 0x6000403C, I2sBase = 0x6002D000;
#endif
#if CONFIG_IDF_TARGET_ESP32S3
static const int Clock = 5, Data = 6;
#else
static const int Clock = 4, Data = 5;
#endif
static const int Capacity = 4000;

static uint32_t at[Capacity];
static uint8_t levels[Capacity];
static uint16_t samples[128], heard[128];

static uint32_t I2s(uint32_t offset) { return *(volatile uint32_t *)(I2sBase + offset); }
static inline uint32_t Pins() { return *(volatile uint32_t *)InputRegister >> Clock & 3; }

static int IRAM_ATTR Watch() {
  int n = 0;
  uint32_t last = Pins();
  noInterrupts();
  uint32_t start = esp_cpu_get_cycle_count();
  while (Capacity > n && 16000000 > esp_cpu_get_cycle_count() - start) {
    uint32_t now = Pins();
    if (now == last) continue;
    at[n] = esp_cpu_get_cycle_count();
    levels[n++] = last = now;
  }
  interrupts();
  return n;
}

static void Report(const char *title, int count) {
  int rises = 0, falls = 0, highAtRise = 0, highAtFall = 0, afterRise = 0, afterFall = 0;
  uint32_t first = 0, last = 0, high = 0, edge = 0, delays[2][2] = {{UINT32_MAX, 0}, {UINT32_MAX, 0}};
  String early, late;
  for (int i = 1; count > i; ++i) {
    int changed = levels[i] ^ levels[i - 1], before = levels[i - 1] >> 1 & 1;
    if (changed & 1) {
      if (levels[i] & 1) {
        if (0 == rises++) first = at[i];
        last = at[i];
        highAtRise += before;
        if (1 < rises && 48 >= early.length()) early += before;
      } else {
        if (0 < rises) high += at[i] - last;
        if (0 < rises) ++falls;
        highAtFall += before;
        if (0 < rises && 48 >= late.length()) late += before;
      }
      edge = at[i];
    }
    if (changed & 2 && 0 != edge) {
      bool rise = levels[i] & 1;
      ++(rise ? afterRise : afterFall);
      delays[rise][0] = min(delays[rise][0], at[i] - edge);
      delays[rise][1] = max(delays[rise][1], at[i] - edge);
    }
  }
  double period = 1 < rises ? (double)(last - first) / (rises - 1) : 0;
  Serial.printf("%s: TX_CONF %lx, RX_CONF %lx, TDM %lx %lx, PCM2PDM %lx, CONF1 %lx\n", title, I2s(0x24), I2s(0x20), I2s(0x54), I2s(0x50), I2s(0x40), I2s(0x2C));
  Serial.printf("  %.2f us a clock, high %.0f %%; data changes", period / getCpuFrequencyMhz(), 0 < falls ? 100.0 * high / falls / period : 0);
  for (int rise : {1, 0}) {
    Serial.printf("%s after its %s %d", rise ? "" : ",", rise ? "rise" : "fall", rise ? afterRise : afterFall);
    if (rise ? afterRise : afterFall) Serial.printf(" (%.1f to %.1f eighths)", delays[rise][0] / period * 8, delays[rise][1] / period * 8);
  }
  Serial.println();
  Serial.printf("  ones %.0f %% at the rise, %.0f %% at the fall\n", 100.0 * highAtRise / max(1, rises), 100.0 * highAtFall / max(1, rises));
  Serial.printf("  at the rise %s\n  at the fall %s\n", early.c_str(), late.c_str());
}

static void Lines(const char *title, bool raw, i2s_slot_mode_t mode) {
  i2s_chan_handle_t sender, receiver = NULL;
  i2s_chan_config_t config = I2S_CHANNEL_DEFAULT_CONFIG(I2S_NUM_0, I2S_ROLE_MASTER);
  config.dma_frame_num = 64;
  config.dma_desc_num = 4;
  config.auto_clear = false;
  ESP_ERROR_CHECK(i2s_new_channel(&config, &sender, raw ? &receiver : NULL));
  i2s_pdm_tx_config_t out = {};
  if (raw) {
    out.clk_cfg = I2S_PDM_TX_CLK_DEFAULT_CONFIG(64000);
    out.slot_cfg = I2S_PDM_TX_SLOT_RAW_FMT_DEFAULT_CONFIG(I2S_DATA_BIT_WIDTH_16BIT, mode);
  } else {
    out.clk_cfg = I2S_PDM_TX_CLK_DEFAULT_CONFIG(1000);
    out.slot_cfg = I2S_PDM_TX_SLOT_PCM_FMT_DEFAULT_CONFIG(I2S_DATA_BIT_WIDTH_16BIT, mode);
    out.slot_cfg.hp_en = false;
  }
  out.gpio_cfg.clk = (gpio_num_t)Clock;
  out.gpio_cfg.dout = (gpio_num_t)Data;
  out.gpio_cfg.dout2 = I2S_GPIO_UNUSED;
  esp_err_t error = i2s_channel_init_pdm_tx_mode(sender, &out);
  if (ESP_OK == error && raw) {
    i2s_pdm_rx_config_t in = {};
    in.clk_cfg = I2S_PDM_RX_CLK_DEFAULT_CONFIG(64000);
    in.slot_cfg = I2S_PDM_RX_SLOT_RAW_FMT_DEFAULT_CONFIG(I2S_DATA_BIT_WIDTH_16BIT, mode);
    in.gpio_cfg.clk = (gpio_num_t)Clock;
    in.gpio_cfg.din = (gpio_num_t)Data;
    error = i2s_channel_init_pdm_rx_mode(receiver, &in);
  }
  if (ESP_OK != error) Serial.printf("%s: error %x\n", title, error);
  else {
    gpio_input_enable((gpio_num_t)Clock);
    gpio_input_enable((gpio_num_t)Data);
    for (int i = 0; 128 > i; i += 2) {
      samples[i] = raw ? 0x8421 : 16384;
      samples[i + 1] = raw ? 0xF00D : I2S_SLOT_MODE_MONO == mode ? 16384 : (uint16_t)-8192;
    }
    size_t moved;
    for (int i = 0; 4 > i; ++i) i2s_channel_preload_data(sender, samples, sizeof samples, &moved);
    if (raw) ESP_ERROR_CHECK(i2s_channel_enable(receiver));
    ESP_ERROR_CHECK(i2s_channel_enable(sender));
    memset(heard, 0, sizeof heard);
    for (int i = 0; 5 > i; ++i) {
      i2s_channel_write(sender, samples, sizeof samples, &moved, 300);
      if (raw) i2s_channel_read(receiver, heard, sizeof heard, &moved, 300);
    }
    Report(title, Watch());
#if CONFIG_IDF_TARGET_ESP32S3
    // TX_CLKM_CONF's TX_CLK_SEL (bits 27 and 28) at 1, a source of 240 MHz by the manual.
    if (!raw && I2S_SLOT_MODE_MONO == mode) {
      volatile uint32_t &clocks = *(volatile uint32_t *)(I2sBase + 0x34);
      uint32_t before = clocks;
      clocks = (before & ~(3u << 27)) | 1u << 27;
      delay(20);
      Report("source 1", Watch());
      clocks = before;
    }
#endif
    if (raw) {
      Serial.print("  heard");
      for (int i = 0; 8 > i; ++i) Serial.printf(" %04x", heard[i]);
      Serial.println();
      i2s_channel_disable(receiver);
    }
    i2s_channel_disable(sender);
  }
  i2s_del_channel(sender);
  if (raw) i2s_del_channel(receiver);
}

void setup() {
  Serial.begin(115200);
  esp_task_wdt_config_t watchdog = {.timeout_ms = 20000, .idle_core_mask = 0, .trigger_panic = true};
  esp_task_wdt_reconfigure(&watchdog);
  esp_task_wdt_add(NULL);
}

void loop() {
  delay(3000);
  esp_task_wdt_reset();
  Serial.println("PdmLines");
  Lines("converted, mono", false, I2S_SLOT_MODE_MONO);
  Lines("converted, stereo", false, I2S_SLOT_MODE_STEREO);
  Lines("raw, mono", true, I2S_SLOT_MODE_MONO);
  Lines("raw, stereo", true, I2S_SLOT_MODE_STEREO);
  Serial.println("end");
}
