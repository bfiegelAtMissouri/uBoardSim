// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// Two boards on one I2S bus with ESP-IDF's driver, both sending and receiving at once: the one whose role pin is wired to ground is the
// device (a slave), which follows the other's bit clock and word select. Each looks for the other's frames in what it receives, and from
// the first on every frame must follow the one before. Wired as SpiBoards is: clock to clock, word select to word select, and each data
// line and the ready line straight across; the controller sends on the first data line and the device on the second.
// The device changes the ready line's level each time it is ready for the next stream.

#include "driver/gpio.h"
#include "driver/i2s_std.h"

#if CONFIG_IDF_TARGET_ESP32S3
static const int clockPin = 12, firstPin = 11, secondPin = 13, selectPin = 10, readyPin = 9, rolePin = 6;   // a Feather's D12, D11, D13, D10, D9, D6
#else
static const int clockPin = D4, firstPin = D5, secondPin = D0, selectPin = D10, readyPin = D1, rolePin = D2;   // a XIAO
#endif

static const int rates[] = {16000, 44100, 48000}, block = 64, wanted = 1000;
static bool isDevice;
static int streams;
static uint8_t out[8 * block], in[8 * block];

// The left word of a frame; the right one has its bits the other way.
static uint32_t word(int frame, int bits) { return 16 == bits ? (uint16_t)(frame * 0x1F35) : frame * 0x1F351235u; }

static uint32_t at(const uint8_t *data, int n, int bits) { return 16 == bits ? ((const uint16_t *)data)[n] : ((const uint32_t *)data)[n]; }

static void put(uint8_t *data, int n, int bits, uint32_t value)
{
  if (16 == bits) ((uint16_t *)data)[n] = value;
  else ((uint32_t *)data)[n] = value;
}

static void fill(int &frame, int bits)
{
  for (int n = 0; block > n; ++n, ++frame) put(out, 2 * n, bits, word(frame, bits)), put(out, 2 * n + 1, bits, ~word(frame, bits));
}

static bool stream(bool msb, int bits, int rate)
{
  i2s_chan_handle_t tx, rx;
  i2s_chan_config_t channel = I2S_CHANNEL_DEFAULT_CONFIG(I2S_NUM_0, isDevice ? I2S_ROLE_SLAVE : I2S_ROLE_MASTER);
  channel.dma_frame_num = block;
  ESP_ERROR_CHECK(i2s_new_channel(&channel, &tx, &rx));
  i2s_std_config_t settings = {};
  settings.clk_cfg = I2S_STD_CLK_DEFAULT_CONFIG((uint32_t)rate);
  i2s_data_bit_width_t width = (i2s_data_bit_width_t)bits;
  if (msb) settings.slot_cfg = I2S_STD_MSB_SLOT_DEFAULT_CONFIG(width, I2S_SLOT_MODE_STEREO);
  else settings.slot_cfg = I2S_STD_PHILIPS_SLOT_DEFAULT_CONFIG(width, I2S_SLOT_MODE_STEREO);
  settings.gpio_cfg = {.mclk = I2S_GPIO_UNUSED, .bclk = (gpio_num_t)clockPin, .ws = (gpio_num_t)selectPin,
    .dout = (gpio_num_t)(isDevice ? secondPin : firstPin), .din = (gpio_num_t)(isDevice ? firstPin : secondPin), .invert_flags = {}};
  ESP_ERROR_CHECK(i2s_channel_init_std_mode(tx, &settings));
  ESP_ERROR_CHECK(i2s_channel_init_std_mode(rx, &settings));
  size_t size = block * bits / 4, moved;
  int sent = 1, expected = 0, right = 0, wrong = 0;
  for (int n = 0; 4 > n; ++n) {
    fill(sent, bits);
    i2s_channel_preload_data(tx, out, size, &moved);
  }
  ESP_ERROR_CHECK(i2s_channel_enable(tx));
  ESP_ERROR_CHECK(i2s_channel_enable(rx));
  if (isDevice) digitalWrite(readyPin, ++streams & 1);
  // The controller goes on for a while so that the device, which stops when the clock does, has enough.
  for (int n = 0; isDevice || (wanted + 800) / block > n; ++n) {
    fill(sent, bits);
    int patience = 0 == n ? 3000 : 100;   // the controller begins some time after the device
    if (ESP_OK != i2s_channel_write(tx, out, size, &moved, patience) || ESP_OK != i2s_channel_read(rx, in, size, &moved, patience)) break;
    for (int f = 0; block > f && wanted > right + wrong; ++f) {
      uint32_t left = at(in, 2 * f, bits), other = at(in, 2 * f + 1, bits);
      if (0 == expected) {
        for (int c = 1; 400 > c && 0 == expected; ++c) if (word(c, bits) == left && at((uint8_t *)&left, 0, bits) == (16 == bits ? (uint16_t)~other : ~other)) expected = c;
        if (0 == expected) continue;
      }
      uint32_t mask = 16 == bits ? 0xFFFF : 0xFFFFFFFF;
      if (word(expected, bits) == left && (~left & mask) == other) ++right;
      else if (0 == wrong++) Serial.printf("frame %d: %08x %08x, not %08x\n", right, (unsigned)left, (unsigned)other, (unsigned)word(expected, bits));
      ++expected;
    }
  }
  i2s_channel_disable(tx), i2s_channel_disable(rx);
  i2s_del_channel(tx), i2s_del_channel(rx);
  if (wanted == right) return true;
  Serial.printf("%s, %d bits, %d Hz: %d right, %d wrong\n", msb ? "MSB" : "Philips", bits, rate, right, wrong);
  return false;
}

void setup()
{
  Serial.begin(115200);
  pinMode(rolePin, INPUT_PULLUP);
  delay(20);
  isDevice = 0 == digitalRead(rolePin);
  pinMode(readyPin, isDevice ? OUTPUT : INPUT_PULLDOWN);
  delay(500);
  int good = 0, step = 0;
  for (int msb = 0; 2 > msb; ++msb) for (int bits = 16; 32 >= bits; bits += 16) for (int rate : rates) {
    ++step;
    while (!isDevice && (step & 1) != digitalRead(readyPin)) delay(1);
    good += stream(msb, bits, rate);
  }
  Serial.printf("%s: %d of %d streams right\n", isDevice ? "device" : "controller", good, step);
}

void loop() { delay(1000); }
