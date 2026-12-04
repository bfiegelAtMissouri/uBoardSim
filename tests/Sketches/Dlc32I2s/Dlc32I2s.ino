// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// Drives an MKS DLC32 V2.1's 74HC595 (I2SO.0 to I2SO.7) through ESP-IDF's I2S driver with DMA, the way a student's
// own firmware would, to compare the board with uBoardSim. Board: "ESP32 Dev Module". Builds with Arduino-ESP32 3.x
// (ESP-IDF 5, driver/i2s_std.h) or 2.x (ESP-IDF 4.4, the legacy driver/i2s.h).
//
// The 595 shifts DATA (GPIO21) in at each rising edge of BCK (GPIO16) and latches its last 8 bits at each rising
// edge of WS (GPIO17), which comes once per frame, between the left and right slots. Each phase sends the same
// stereo frame over and over for PhaseMilliseconds (3 seconds) and prints what uBoardSim's model predicts:
//   Phase 1: Philips format, left word 0x80. The Philips one-bit delay latches bits 8..1 of the left word, so the
//            outputs are 0x40 (Y DIR high) and the beeper (I2SO.7) is silent.
//   Phase 2: MSB-aligned format, left word 0x80. The outputs are 0x80: the beeper sounds.
//   Phase 3: Philips format, left word 0x100, which the delay brings to 0x80: the beeper sounds.
//   Phase 4: MSB-aligned format, 400 X steps with DIR high, then 400 with DIR low (drivers enabled: I2SO.0 low).
// Listen for the beeper in phases 2 and 3 only; a motor on X turns one way, then back. Then the outputs are 0x01
// (drivers disabled) for 100 ms, and after that the driver sends zeros.

#include <Arduino.h>
#include "esp_idf_version.h"

static const int BckPin = 16, WsPin = 17, DataPin = 21;
static const uint32_t FrameRate = 8000;  // frames per second: BCK = 64 * 8000 = 512 kHz with 32-bit stereo
static const int FramesPerHalfStep = 4;  // 1000 steps per second
static const uint32_t XStep = 0x02, XDir = 0x04, Beeper = 0x80;
static const int FramesPerWrite = 64;
static const uint32_t PhaseMilliseconds = 3000;  // 20000 gives time to read a meter on a driver socket's DIR pin
static uint32_t frames[FramesPerWrite * 2];  // left, right pairs

#if ESP_IDF_VERSION_MAJOR >= 5
#include "driver/i2s_std.h"
static i2s_chan_handle_t tx = nullptr;

static void startI2s(bool philips) {
  if (nullptr != tx) {
    i2s_channel_disable(tx);
    i2s_del_channel(tx);
    tx = nullptr;
  }
  i2s_chan_config_t channel = I2S_CHANNEL_DEFAULT_CONFIG(I2S_NUM_0, I2S_ROLE_MASTER);
  // Without auto_clear, the DMA ring repeats its old contents when the program stops writing, which here would
  // replay the last steps forever.
  channel.auto_clear = true;
  ESP_ERROR_CHECK(i2s_new_channel(&channel, &tx, nullptr));
  i2s_std_config_t config = {};
  config.clk_cfg = (i2s_std_clk_config_t)I2S_STD_CLK_DEFAULT_CONFIG(FrameRate);
  if (philips) {
    config.slot_cfg = (i2s_std_slot_config_t)I2S_STD_PHILIPS_SLOT_DEFAULT_CONFIG(I2S_DATA_BIT_WIDTH_32BIT, I2S_SLOT_MODE_STEREO);
  } else {
    config.slot_cfg = (i2s_std_slot_config_t)I2S_STD_MSB_SLOT_DEFAULT_CONFIG(I2S_DATA_BIT_WIDTH_32BIT, I2S_SLOT_MODE_STEREO);
  }
  config.gpio_cfg.mclk = I2S_GPIO_UNUSED;
  config.gpio_cfg.bclk = (gpio_num_t)BckPin;
  config.gpio_cfg.ws = (gpio_num_t)WsPin;
  config.gpio_cfg.dout = (gpio_num_t)DataPin;
  config.gpio_cfg.din = I2S_GPIO_UNUSED;
  ESP_ERROR_CHECK(i2s_channel_init_std_mode(tx, &config));
  ESP_ERROR_CHECK(i2s_channel_enable(tx));
}

static void writeFrames(int count) {
  size_t written = 0;
  i2s_channel_write(tx, frames, count * 2 * sizeof(uint32_t), &written, portMAX_DELAY);
}
#else
#include "driver/i2s.h"
static bool installed = false;

static void startI2s(bool philips) {
  if (installed) {
    i2s_driver_uninstall(I2S_NUM_0);
  }
  i2s_config_t config = {};
  config.mode = (i2s_mode_t)(I2S_MODE_MASTER | I2S_MODE_TX);
  config.sample_rate = FrameRate;
  config.bits_per_sample = I2S_BITS_PER_SAMPLE_32BIT;
  config.channel_format = I2S_CHANNEL_FMT_RIGHT_LEFT;
  config.communication_format = philips ? I2S_COMM_FORMAT_STAND_I2S : I2S_COMM_FORMAT_STAND_MSB;
  config.dma_buf_count = 4;
  config.dma_buf_len = FramesPerWrite;
  config.use_apll = false;
  config.tx_desc_auto_clear = true;  // send zeros, not the old buffers, when the program stops writing
  ESP_ERROR_CHECK(i2s_driver_install(I2S_NUM_0, &config, 0, nullptr));
  i2s_pin_config_t pins = {};
  pins.mck_io_num = I2S_PIN_NO_CHANGE;
  pins.bck_io_num = BckPin;
  pins.ws_io_num = WsPin;
  pins.data_out_num = DataPin;
  pins.data_in_num = I2S_PIN_NO_CHANGE;
  ESP_ERROR_CHECK(i2s_set_pin(I2S_NUM_0, &pins));
  installed = true;
}

static void writeFrames(int count) {
  size_t written = 0;
  i2s_write(I2S_NUM_0, frames, count * 2 * sizeof(uint32_t), &written, portMAX_DELAY);
}
#endif

// Sends the frame (left, right) for the given time.
static void hold(uint32_t left, uint32_t right, uint32_t milliseconds) {
  for (int i = 0; FramesPerWrite > i; ++i) {
    frames[2 * i] = left;
    frames[2 * i + 1] = right;
  }
  uint32_t total = FrameRate * milliseconds / 1000;
  for (uint32_t sent = 0; total > sent; sent += FramesPerWrite) {
    writeFrames(FramesPerWrite);
  }
}

// Sends steps on X: each step is FramesPerHalfStep frames with STEP high, then as many with STEP low.
static void stepX(int steps, bool directionHigh) {
  uint32_t direction = directionHigh ? XDir : 0;
  const int framesPerStep = 2 * FramesPerHalfStep, stepsPerWrite = FramesPerWrite / framesPerStep;
  int done = 0;
  while (steps > done) {
    int count = 0;
    for (; stepsPerWrite > count && steps > done + count; ++count) {
      for (int f = 0; framesPerStep > f; ++f) {
        uint32_t word = direction | (FramesPerHalfStep > f ? XStep : 0);
        int frame = count * framesPerStep + f;
        frames[2 * frame] = frames[2 * frame + 1] = word;
      }
    }
    writeFrames(count * framesPerStep);
    done += count;
  }
}

void setup() {
  Serial.begin(115200);
  delay(500);
  Serial.printf("Dlc32I2s: ESP-IDF %d.%d.%d\n", ESP_IDF_VERSION_MAJOR, ESP_IDF_VERSION_MINOR, ESP_IDF_VERSION_PATCH);

  Serial.println("Phase 1: Philips, left 0x80: expect outputs 0x40, beeper silent");
  startI2s(true);
  hold(Beeper, 0, PhaseMilliseconds);

  Serial.println("Phase 2: MSB-aligned, left 0x80: expect outputs 0x80, beeper sounds");
  startI2s(false);
  hold(Beeper, 0, PhaseMilliseconds);

  Serial.println("Phase 3: Philips, left 0x100: expect outputs 0x80, beeper sounds");
  startI2s(true);
  hold(Beeper << 1, 0, PhaseMilliseconds);

  Serial.println("Phase 4: MSB-aligned, 400 X steps with DIR high, then 400 with DIR low");
  startI2s(false);
  hold(XDir, XDir, 100);
  stepX(400, true);
  hold(0, 0, 100);
  stepX(400, false);
  hold(0x01, 0x01, 100);  // drivers disabled
  Serial.println("Done");
}

void loop() {
  delay(1000);
}
