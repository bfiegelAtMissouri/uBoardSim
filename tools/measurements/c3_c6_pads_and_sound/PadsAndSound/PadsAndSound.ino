// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// The pads' input enable, inversions, pulls, and hold, the sigma-delta modulator, and the I2S controller of an ESP32-C3 or ESP32-C6, on
// GPIO3, 4, and 5 with nothing wired to them, read back by the CPU. Built with the Arduino-ESP32 core. Registers: ESP32-C3 Technical Reference Manual, chapters 5 and 29; ESP32-C6 Technical
// Reference Manual, chapters 7, 8, and 30. It prints its results every few seconds.
#include <driver/gpio.h>
#include <driver/i2s_pdm.h>
#include <driver/i2s_std.h>
#include <esp_cpu.h>
#include <esp_rom_gpio.h>
#include <esp_task_wdt.h>
#include <soc/gpio_sig_map.h>
#include <soc/gpio_struct.h>

#if CONFIG_IDF_TARGET_ESP32C6
static const uint32_t GpioBase = 0x60091000;
#else
static const uint32_t GpioBase = 0x60004000;
#endif
static const int Clock = 3, Select = 4, Data = 5;
static const int Capacity = 600;

static volatile uint32_t &Gpio(uint32_t offset) { return *(volatile uint32_t *)(GpioBase + offset); }
static inline uint32_t Now() { return esp_cpu_get_cycle_count(); }

static uint8_t bits[1280];
static uint32_t at[Capacity];
static uint8_t levels[Capacity];

static int Level(int pin) {
  delayMicroseconds(20);
  return Gpio(0x3C) >> pin & 1;
}

static void Pads() {
#if CONFIG_IDF_TARGET_ESP32C6
  volatile uint32_t *mux = (volatile uint32_t *)0x60090004;
#else
  volatile uint32_t *mux = (volatile uint32_t *)0x60009004;
#endif
  const gpio_num_t pin = (gpio_num_t)Data;
  gpio_reset_pin(pin);
  gpio_set_direction(pin, GPIO_MODE_INPUT_OUTPUT);
  gpio_set_pull_mode(pin, GPIO_FLOATING);
  for (int k = 0; 4 > k; ++k) {
    mux[Data] = (mux[Data] & ~(1u << 9)) | (uint32_t)(k >> 1) << 9;
    gpio_set_level(pin, k & 1);
    Serial.printf("FUN_IE %d out %d: GPIO_IN %d\n", k >> 1, k & 1, Level(Data));
  }
  Serial.print("GPIO_OUT through the matrix, out 0 then 1, by OUT_INV, OEN_SEL, OEN_INV, pulled down then up:");
  for (int k = 0; 16 > k; ++k) {
    gpio_set_pull_mode(pin, 8 > k ? GPIO_PULLDOWN_ONLY : GPIO_PULLUP_ONLY);
    Gpio(0x554 + 4 * Data) = 128 | (k & 7) << 8;
    gpio_set_level(pin, 0);
    int low = Level(Data);
    gpio_set_level(pin, 1);
    Serial.printf(" %d%d", low, Level(Data));
  }
  Serial.println();
  Gpio(0x554 + 4 * Data) = 128;
  gpio_set_direction(pin, GPIO_MODE_INPUT);
  Serial.print("pulled up, both ways, down, both ways:");
  for (auto pull : {GPIO_PULLUP_ONLY, GPIO_PULLUP_PULLDOWN, GPIO_PULLDOWN_ONLY, GPIO_PULLUP_PULLDOWN}) {
    gpio_set_pull_mode(pin, pull);
    Serial.printf(" %d", Level(Data));
  }
  gpio_set_direction(pin, GPIO_MODE_INPUT_OUTPUT);
  gpio_set_level(pin, 1);
  gpio_hold_en(pin);
  Serial.printf("\nhold: %d", Level(Data));
  gpio_set_level(pin, 0);
  Serial.printf(" out 0 %d", Level(Data));
  gpio_set_direction(pin, GPIO_MODE_INPUT);
  gpio_set_pull_mode(pin, GPIO_PULLDOWN_ONLY);
  Serial.printf(" input pulled down %d", Level(Data));
  gpio_hold_dis(pin);
  Serial.printf(" released %d", Level(Data));
  gpio_set_pull_mode(pin, GPIO_PULLUP_ONLY);
  Serial.printf(" pulled up %d", Level(Data));
  gpio_hold_en(pin);
  gpio_set_pull_mode(pin, GPIO_PULLDOWN_ONLY);
  Serial.printf(" held, pulled down %d", Level(Data));
  gpio_hold_dis(pin);
  Serial.printf(" released %d\n", Level(Data));
}

// The modulator's bits, one for each of its clocks (or each 256 / 80 MHz) from the one after the duty was written.
static void IRAM_ATTR Modulate(const char *title, int from, int to) {
  uint32_t each = 256 * (getCpuFrequencyMhz() / 80);
  noInterrupts();
  Gpio(0xF00) = 255 << 8 | (from & 0xFF);
  delayMicroseconds(4000);
  Gpio(0xF00) = 255 << 8 | (to & 0xFF);
  uint32_t start = Now();
  for (int k = 0; 1280 > k; ++k) {
    while (each * k > Now() - start) {}
    bits[k] = Gpio(0x3C) >> Data & 1;
  }
  interrupts();
  int high = 0;
  for (int k = 256; 1280 > k; ++k) high += bits[k];
  Serial.printf("%s%d to %d: %d of 1024 high;", title, from, to, high);
  for (int k = 0; 256 > k; k += 32) {
    uint32_t word = 0;
    for (int b = 0; 32 > b; ++b) word = word << 1 | bits[k + b];
    Serial.printf(" %08lx", word);
  }
  Serial.println();
}

static void SigmaDelta() {
  gpio_reset_pin((gpio_num_t)Data);
  gpio_set_direction((gpio_num_t)Data, GPIO_MODE_INPUT_OUTPUT);
  Gpio(0xF24) = 1u << 30;
  esp_rom_gpio_connect_out_signal(Data, GPIO_SD0_OUT_IDX, false, false);
#if CONFIG_IDF_TARGET_ESP32C6
  volatile uint32_t &pcr = *(volatile uint32_t *)0x600960EC;  // PCR_IOMUX_CLK_CONF: SEL in bits 20 and 21
  uint32_t before = pcr;
  Serial.printf("PCR_IOMUX_CLK_CONF %08lx\n", before);
  Modulate("crystal, ", -128, 0);
  pcr = (before & ~(3u << 20)) | 1u << 20;
#endif
  for (int duty : {-127, -64, -1, 0, 1, 90, 127}) Modulate("", -128, duty);
  for (int k = 0; 4 > k; ++k) {
    Gpio(0xF20) = 0x80000001u * (k & 1);
    Gpio(0xF24) = (uint32_t)(k >> 1) << 30;
    Gpio(0xF00) = 0;
    delay(1);
    int edges = 0, last = Gpio(0x3C) >> Data & 1;
    for (int n = 0; 2000 > n; ++n) {
      int now = Gpio(0x3C) >> Data & 1;
      edges += now != last;
      last = now;
    }
    Serial.printf("CLK_EN %d FUNCTION_CLK_EN %d: %s\n", k & 1, k >> 1, 100 < edges ? "runs" : "still");
  }
#if CONFIG_IDF_TARGET_ESP32C6
  pcr = before;
#endif
  gpio_reset_pin((gpio_num_t)Data);
}

static void Listen() {
  for (int pin : {Clock, Select, Data}) gpio_input_enable((gpio_num_t)pin);
}

// The three lines' changes, with interrupts off.
static void IRAM_ATTR Watch() {
  uint32_t last = Gpio(0x3C) >> Clock & 7;
  noInterrupts();
  uint32_t start = Now();
  for (int n = 0; Capacity > n && 40000000 > Now() - start;) {
    uint32_t now = Gpio(0x3C) >> Clock & 7;
    if (now == last) continue;
    at[n] = Now();
    levels[n++] = last = now;
  }
  interrupts();
}

// 16-bit stereo at 1000 frames a second, sent and read back on the data pin.
static void Standard(const char *title, i2s_std_slot_config_t slots) {
  i2s_chan_handle_t sender, receiver;
  i2s_chan_config_t config = I2S_CHANNEL_DEFAULT_CONFIG(I2S_NUM_0, I2S_ROLE_MASTER);
  config.dma_frame_num = 16;
  config.dma_desc_num = 4;
  ESP_ERROR_CHECK(i2s_new_channel(&config, &sender, &receiver));
  i2s_std_config_t standard = {};
  standard.clk_cfg = I2S_STD_CLK_DEFAULT_CONFIG(1000);
  standard.clk_cfg.mclk_multiple = I2S_MCLK_MULTIPLE_1152;
  standard.slot_cfg = slots;
  standard.gpio_cfg = {I2S_GPIO_UNUSED, (gpio_num_t)Clock, (gpio_num_t)Select, (gpio_num_t)Data, (gpio_num_t)Data, {}};
  ESP_ERROR_CHECK(i2s_channel_init_std_mode(sender, &standard));
  ESP_ERROR_CHECK(i2s_channel_init_std_mode(receiver, &standard));
  Listen();
  static uint16_t samples[32], heard[96];
  for (int i = 0; 32 > i; i += 2) {
    samples[i] = 0x8421;
    samples[i + 1] = 0xF00D;
  }
  size_t moved;
  for (int i = 0; 4 > i; ++i) i2s_channel_preload_data(sender, samples, sizeof samples, &moved);
  ESP_ERROR_CHECK(i2s_channel_enable(receiver));
  ESP_ERROR_CHECK(i2s_channel_enable(sender));
  int got = 0;
  for (int i = 0; 6 > i; ++i) {
    i2s_channel_write(sender, samples, sizeof samples, &moved, 100);
    if (3 <= i) {
      i2s_channel_read(receiver, (uint8_t *)heard + got, sizeof samples, &moved, 100);
      got += moved;
    }
  }
  Watch();
  // From the first change of WS that begins a frame.
  int clocks = -1, rises = 0;
  uint32_t first = 0, last = 0;
  String word, data;
  for (int i = 1; Capacity > i; ++i) {
    int changed = levels[i] ^ levels[i - 1], level = levels[i];
    if (changed & 2 && 0 > clocks && slots.ws_pol == (level >> 1 & 1)) clocks = 0;
    if (!(changed & 1) || !(level & 1)) continue;
    if (0 == rises++) first = at[i];
    last = at[i];
    if (0 > clocks || 40 <= clocks) continue;
    word += level >> 1 & 1;
    data += level >> 2 & 1;
    ++clocks;
  }
  Serial.printf("%s: %.1f us a clock\n  WS   %s\n  data %s\n  heard", title, (double)(last - first) / (rises - 1) / getCpuFrequencyMhz(), word.c_str(), data.c_str());
  for (int i = 0; 6 > i; ++i) Serial.printf(" %04x", heard[64 + i]);
  Serial.println();
  i2s_channel_disable(sender);
  i2s_channel_disable(receiver);
  i2s_del_channel(sender);
  i2s_del_channel(receiver);
}

// PDM at 16000 samples a second: how much of the time the clock and the data are high for a constant sample.
static void Converted(int sample) {
  i2s_chan_handle_t sender;
  i2s_chan_config_t config = I2S_CHANNEL_DEFAULT_CONFIG(I2S_NUM_0, I2S_ROLE_MASTER);
  ESP_ERROR_CHECK(i2s_new_channel(&config, &sender, NULL));
  i2s_pdm_tx_config_t pdm = {};
  pdm.clk_cfg = I2S_PDM_TX_CLK_DEFAULT_CONFIG(16000);
  pdm.slot_cfg = I2S_PDM_TX_SLOT_PCM_FMT_DEFAULT_CONFIG(I2S_DATA_BIT_WIDTH_16BIT, I2S_SLOT_MODE_MONO);
  pdm.slot_cfg.hp_en = false;
  pdm.gpio_cfg.clk = (gpio_num_t)Select;
  pdm.gpio_cfg.dout = (gpio_num_t)Data;
  pdm.gpio_cfg.dout2 = I2S_GPIO_UNUSED;
  ESP_ERROR_CHECK(i2s_channel_init_pdm_tx_mode(sender, &pdm));
  Listen();
  static int16_t samples[512];
  for (auto &one : samples) one = sample;
  size_t moved;
  ESP_ERROR_CHECK(i2s_channel_enable(sender));
  for (int i = 0; 8 > i; ++i) i2s_channel_write(sender, samples, sizeof samples, &moved, 100);
  int clock = 0, data = 0;
  uint32_t random = 1;
  for (int n = 0; 200000 > n; ++n) {
    if (0 == n % 2000) i2s_channel_write(sender, samples, sizeof samples, &moved, 0);
    uint32_t level = Gpio(0x3C);
    clock += level >> Select & 1;
    data += level >> Data & 1;
    random = random * 1664525 + 1013904223;
    for (volatile uint32_t wait = random >> 29; wait;) wait = wait - 1;
  }
  Serial.printf("PDM of %d: clock high %.1f %%, data %.1f %%\n", sample, clock / 2000.0, data / 2000.0);
  i2s_channel_disable(sender);
  i2s_del_channel(sender);
}

// PDM without the converters: words sent as they are and read back, and a line held high and low.
static void Raw(i2s_slot_mode_t mode, bool send, bool level) {
  i2s_chan_handle_t sender = NULL, receiver;
  i2s_chan_config_t config = I2S_CHANNEL_DEFAULT_CONFIG(I2S_NUM_0, I2S_ROLE_MASTER);
  config.dma_frame_num = 64;
  config.dma_desc_num = 4;
  ESP_ERROR_CHECK(i2s_new_channel(&config, send ? &sender : NULL, &receiver));
  if (send) {
    i2s_pdm_tx_config_t out = {};
    out.clk_cfg = I2S_PDM_TX_CLK_DEFAULT_CONFIG(512000);
    out.slot_cfg = I2S_PDM_TX_SLOT_RAW_FMT_DEFAULT_CONFIG(I2S_DATA_BIT_WIDTH_16BIT, mode);
    out.gpio_cfg.clk = (gpio_num_t)Select;
    out.gpio_cfg.dout = (gpio_num_t)Data;
    out.gpio_cfg.dout2 = I2S_GPIO_UNUSED;
    ESP_ERROR_CHECK(i2s_channel_init_pdm_tx_mode(sender, &out));
  }
  i2s_pdm_rx_config_t in = {};
  in.clk_cfg = I2S_PDM_RX_CLK_DEFAULT_CONFIG(512000);
  in.slot_cfg = I2S_PDM_RX_SLOT_RAW_FMT_DEFAULT_CONFIG(I2S_DATA_BIT_WIDTH_16BIT, mode);
  in.gpio_cfg.clk = (gpio_num_t)(send ? Select : Clock);
  in.gpio_cfg.din = (gpio_num_t)Data;
  ESP_ERROR_CHECK(i2s_channel_init_pdm_rx_mode(receiver, &in));
  Listen();
  static uint16_t samples[128], heard[128];
  for (int i = 0; 128 > i; i += 2) {
    samples[i] = 0x8421;
    samples[i + 1] = 0xF00D;
  }
  size_t moved = 0;
  if (!send) gpio_set_pull_mode((gpio_num_t)Data, level ? GPIO_PULLUP_ONLY : GPIO_PULLDOWN_ONLY);
  if (send) for (int i = 0; 4 > i; ++i) i2s_channel_preload_data(sender, samples, sizeof samples, &moved);
  ESP_ERROR_CHECK(i2s_channel_enable(receiver));
  if (send) ESP_ERROR_CHECK(i2s_channel_enable(sender));
  for (int i = 0; 6 > i; ++i) {
    if (send) i2s_channel_write(sender, samples, sizeof samples, &moved, 100);
    i2s_channel_read(receiver, heard, sizeof samples, &moved, 100);
  }
  Serial.printf("raw PDM, %s, %s:", I2S_SLOT_MODE_MONO == mode ? "mono" : "stereo", send ? "looped back" : level ? "high" : "low");
  for (int i = 0; 8 > i; ++i) Serial.printf(" %04x", heard[i]);
  Serial.println();
  if (send) i2s_channel_disable(sender);
  i2s_channel_disable(receiver);
  if (send) i2s_del_channel(sender);
  i2s_del_channel(receiver);
  gpio_reset_pin((gpio_num_t)Data);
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
  Serial.println("PadsAndSound");
  Pads();
  SigmaDelta();
  Standard("Philips", (i2s_std_slot_config_t)I2S_STD_PHILIPS_SLOT_DEFAULT_CONFIG(I2S_DATA_BIT_WIDTH_16BIT, I2S_SLOT_MODE_STEREO));
  Standard("MSB", (i2s_std_slot_config_t)I2S_STD_MSB_SLOT_DEFAULT_CONFIG(I2S_DATA_BIT_WIDTH_16BIT, I2S_SLOT_MODE_STEREO));
  Standard("PCM", (i2s_std_slot_config_t)I2S_STD_PCM_SLOT_DEFAULT_CONFIG(I2S_DATA_BIT_WIDTH_16BIT, I2S_SLOT_MODE_STEREO));
  for (int sample : {0, 8192, 24576, -24576}) Converted(sample);
  for (bool level : {false, true}) Raw(I2S_SLOT_MODE_MONO, false, level);
  for (auto mode : {I2S_SLOT_MODE_MONO, I2S_SLOT_MODE_STEREO}) Raw(mode, true, false);
  Serial.println("end");
}
